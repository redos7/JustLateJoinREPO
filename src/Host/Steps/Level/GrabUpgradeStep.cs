using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    /// <summary>
    /// Item 15 (P10, rejoiners): PhysGrabber.LateStart adds the owner's grab strength, throw and range levels once, about 0.4 s
    /// after Start (acs/PhysGrabber.cs:1346-1364), and the result is never networked back. On a late joiner the read races the
    /// host's stats: before the cached UpdateLevelRPC it reads nothing (MenuLevel), before E1 it reads an empty dictionary,
    /// after E1 the real levels. A first-time joiner has no levels, so only a player who rejoins the run loses upgrades.
    /// Make the start known instead: E1 (StatsStep) leaves the joiner's own steamID out of the three dictionaries, so the read
    /// always adds 0 (the wait, :1354, ends on E1's final chunk, which lacks the key), and later the host adds exactly the
    /// withheld levels with TesterUpgradeCommandRPC (MasterOnly in release, acs/PunManager.cs:1197-1252), which raises the
    /// dictionary and the live value by the same delta (UpdateGrab*RightAway, :954-1017).
    /// Only for a joiner that entered in this level (not carried over: its dictionary may already hold its key from an earlier
    /// level, and a read of that plus the add would count twice). Per dictionary, a vanilla sync that already carried the key
    /// to the joiner (another mod calling PunManager.SyncAllDictionaries) marks it "keyed": then nothing is withheld or added,
    /// as without this fix. A modded joiner ends the same: GrabberWaitForStats settles on base + 0 before the add arrives.
    /// The host's and other players' copies are never touched. Never "Health" or "TumbleWings" (local heal/hurt, colliders).
    /// </summary>
    internal static class GrabUpgrades
    {
        internal static readonly string[] Keys = { "playerUpgradeStrength", "playerUpgradeThrow", "playerUpgradeRange" };
        private static readonly string[] Commands = { "Strength", "Throw", "Range" };
        /// <summary>Most E1 waits for the joiner's steamID, only when a rejoiner's levels exist at all.</summary>
        internal const float SteamIdWait = 1f;
        /// <summary>The add goes out this long after both the joiner's Generated and E1's final chunk (the read is long done).</summary>
        private const float AfterRead = 2f;

        private sealed class State
        {
            internal string SteamId;
            internal readonly Dictionary<string, int> Withheld = new Dictionary<string, int>();
            internal readonly HashSet<string> Keyed = new HashSet<string>();
            internal float FinalSentAt = -1f;
        }

        // (actor, JoinTracker.LevelSerial) -> state. Cleared on every new level.
        private static readonly Dictionary<(int, int), State> States = new Dictionary<(int, int), State>();
        private static bool _hooked;

        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            JoinTracker.NewLevel += () => States.Clear();
        }

        private static State Get(JoinEntry e, bool create)
        {
            var k = (e.Actor, JoinTracker.LevelSerial);
            if (!States.TryGetValue(k, out var s) && create) States[k] = s = new State();
            return s;
        }

        /// <summary>The joiner's avatar steamID as the host knows it (from its own AddToStatsManagerRPC), or null.</summary>
        private static string JoinerSteamId(JoinEntry e)
        {
            var gd = GameDirector.instance;
            var a = gd == null ? null : gd.PlayerList.FirstOrDefault(x => PlayerLinks.OwnedBy(x, e.Player));
            return a == null || string.IsNullOrEmpty(a.steamID) ? null : a.steamID;
        }

        private static bool Eligible(JoinEntry e) => Tracked(e) && Cfg.GrabUpgrades != null && Cfg.GrabUpgrades.Value;

        // Without the option check: a key already withheld must still be marked keyed after the option was turned off.
        private static bool Tracked(JoinEntry e) => e != null && Net.IsHost && !e.CarriedOverLevel;

        /// <summary>
        /// E1 should wait a little for the joiner's steamID: eligible, id not known yet, and some steamID that belongs to no
        /// other current avatar has grab levels (otherwise a first-time joiner, nothing to withhold).
        /// </summary>
        internal static bool WaitForSteamId(JoinEntry e)
        {
            try
            {
                if (!Eligible(e) || JoinerSteamId(e) != null) return false;
                var sm = StatsManager.instance;
                var gd = GameDirector.instance;
                if (sm == null || gd == null) return false;
                var present = new HashSet<string>(gd.PlayerList.Where(a => a != null && !string.IsNullOrEmpty(a.steamID)).Select(a => a.steamID));
                foreach (var key in Keys)
                    if (sm.dictionaryOfDictionaries.TryGetValue(key, out var d) && d != null && d.Any(kv => kv.Value > 0 && kv.Key != null && !present.Contains(kv.Key)))
                        return true;
                return false;
            }
            catch (Exception ex)
            {
                Log.Debug("grab upgrade wait check failed: " + ex.GetBaseException().Message);
                return false;
            }
        }

        /// <summary>The steamID E1 leaves out of the grab dictionaries for this joiner, or null (send everything as before).</summary>
        internal static string WithholdId(JoinEntry e)
        {
            if (!Eligible(e)) return null;
            var sid = JoinerSteamId(e);
            if (sid == null) return null;
            var s = Get(e, create: false);
            // One id per joiner and level: a different one would mean an add for the wrong key.
            if (s != null && s.SteamId != null && s.SteamId != sid) return null;
            return sid;
        }

        /// <summary>
        /// Called by E1 for each dictionary entry. True = leave it out of this send (its value is recorded and added later).
        /// Only the joiner's own key in the three grab dictionaries, and only while that dictionary is not keyed.
        /// </summary>
        internal static bool Withhold(JoinEntry e, string withholdId, string dictKey, string entryKey, int value)
        {
            if (withholdId == null || entryKey != withholdId || Array.IndexOf(Keys, dictKey) < 0) return false;
            var s = Get(e, create: true);
            s.SteamId = withholdId;
            if (s.Keyed.Contains(dictKey)) return false;
            s.Withheld[dictKey] = value;
            return true;
        }

        /// <summary>E1's final chunk went out to the joiner (the read happens at most ~0.4 s after it lands).</summary>
        internal static void FinalSent(JoinEntry e)
        {
            var s = Get(e, create: false);
            if (s != null) s.FinalSentAt = Time.realtimeSinceStartup;
        }

        // ---- vanilla syncs that carried the key anyway ------------------------------------------------------------------

        /// <summary>
        /// A host SyncAllDictionaries replaced the shadow of a grab dictionary (it sent that dictionary to Others, stripped to
        /// the current players, acs/PunManager.cs:1040-1072): if the joiner's key was in it, the joiner has its real levels now.
        /// </summary>
        internal static void SyncSent(string dictKey, Dictionary<string, int> sent)
        {
            if (sent == null) return;
            // Every eligible entry, also before E1 ran: then E1 must not take the key out again.
            foreach (var e in JoinTracker.Entries.ToList())
            {
                if (!Tracked(e) || !Net.InRoom(e.Player)) continue;
                var s = Get(e, create: false);
                string sid = s?.SteamId ?? JoinerSteamId(e);
                if (sid == null || !sent.ContainsKey(sid)) continue;
                if (s == null) s = Get(e, create: true);
                if (s.SteamId == null) s.SteamId = sid;
                if (!s.Keyed.Add(dictKey)) continue;
                bool had = s.Withheld.Remove(dictKey);
                Log.Info($"{e.Name}: a stats sync carried their {dictKey}{(had ? "; not adding the withheld levels" : "")}");
            }
        }

        // ---- the add -------------------------------------------------------------------------------------------------

        internal static bool AnyWithheld(JoinEntry e)
        {
            var s = Get(e, create: false);
            return s != null && s.Withheld.Any(kv => kv.Value > 0);
        }

        internal static float AddAt(JoinEntry e)
        {
            var s = Get(e, create: false);
            float gen = e.GeneratedAt >= 0f ? e.GeneratedAt : Time.realtimeSinceStartup;
            float fin = s != null && s.FinalSentAt >= 0f ? s.FinalSentAt : gen;
            return Mathf.Max(gen, fin) + AfterRead;
        }

        /// <summary>Adds one withheld dictionary to the joiner, once per level.</summary>
        internal static void Add(JoinEntry e, int index)
        {
            if (index < 0 || index >= Keys.Length) return;
            var s = Get(e, create: false);
            string key = Keys[index];
            if (s == null || s.SteamId == null || s.Keyed.Contains(key) || !s.Withheld.TryGetValue(key, out int levels) || levels <= 0) return;
            if (JoinerSteamId(e) != s.SteamId) return;
            var pm = PunManager.instance;
            var pv = pm == null ? null : (pm.photonView != null ? pm.photonView : pm.GetComponent<PhotonView>());
            if (pv == null || !e.Once($"grabadd:{JoinTracker.LevelSerial}:{key}")) return;
            s.Withheld.Remove(key);
            // Same arguments as the game's own tester command: (string steamID, string upgradeName, int upgradeNum).
            if (Net.Rpc(pv, "TesterUpgradeCommandRPC", e.Player, s.SteamId, Commands[index], levels))
                Log.Info($"{e.Name}: added their {levels} {Commands[index]} upgrade level(s) after their grabber read none");
        }

        /// <summary>
        /// SharedUpgradesPlus (1.7) is about to send the joiner every player's upgrade levels, their own included, straight
        /// from its own code (no SyncAllDictionaries, so <see cref="SyncSent"/> never sees it). Added after that push, the
        /// withheld levels would land on a dictionary that already holds them. So they go out first, once the joiner's grabber
        /// has read; the push then only writes the same values again, and the later step finds nothing to add.
        /// The read follows E1's final chunk, not Generated. Without that chunk the push itself ends the grabber's wait, so it
        /// reads the real levels: they count as carried.
        /// </summary>
        internal static IEnumerator SettleBeforePush(JoinEntry e)
        {
            while (AnyWithheld(e) && e.GeneratedAt >= 0f && Time.realtimeSinceStartup < AddAt(e)) yield return null;
            if (!AnyWithheld(e)) yield break;
            var s = Get(e, create: false);
            if (e.GeneratedAt >= 0f || s.FinalSentAt >= 0f)
            {
                while (Time.realtimeSinceStartup < s.FinalSentAt + AfterRead) yield return null;
                for (int i = 0; i < Keys.Length; i++) Add(e, i);
                yield break;
            }
            foreach (var key in s.Withheld.Keys) s.Keyed.Add(key);
            s.Withheld.Clear();
        }
    }

    // Item 15: the add, late in the Generated stage (before HostHold's stage end), once the joiner's grabber has read.
    internal sealed class GrabUpgradeStep : ICatchUpStep
    {
        public GrabUpgradeStep() => GrabUpgrades.Hook();

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 9000;
        public string Name => "Players.GrabUpgrades";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            // Not gated on Cfg.GrabUpgrades: whatever E1 withheld must be added, even if the option was turned off since.
            if (!Net.IsHost || !GrabUpgrades.AnyWithheld(e)) yield break;
            while (Time.realtimeSinceStartup < GrabUpgrades.AddAt(e)) yield return null;
            for (int i = 0; i < GrabUpgrades.Keys.Length; i++)
            {
                int index = i;
                yield return () => GrabUpgrades.Add(e, index);
            }
        }
    }

    // Item 15, "keyed": compare the delta-sync shadow of the three grab dictionaries before and after. SyncAllDictionaries
    // assigns a new shadow dictionary exactly for each dictionary it sends (acs/PunManager.cs:1058-1062), so a changed
    // reference means "sent to Others now, with these keys". Master branch only (the shadow is untouched on clients).
    [HarmonyPatch(typeof(PunManager), "SyncAllDictionaries", typeof(bool))]
    internal static class GrabUpgradesSyncWatch
    {
        [HarmonyPrefix]
        private static void Prefix(out Dictionary<string, int>[] __state)
        {
            __state = null;
            try
            {
                var sm = StatsManager.instance;
                if (!Net.IsHost || sm == null || sm.networkSyncShadow == null) return;
                __state = new Dictionary<string, int>[GrabUpgrades.Keys.Length];
                for (int i = 0; i < GrabUpgrades.Keys.Length; i++)
                    __state[i] = sm.networkSyncShadow.TryGetValue(GrabUpgrades.Keys[i], out var d) ? d : null;
            }
            catch (Exception e) { Log.Debug("grab upgrade sync watch failed: " + e.GetBaseException().Message); __state = null; }
        }

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(Dictionary<string, int>[] __state)
        {
            var sm = StatsManager.instance;
            if (__state == null || sm == null || sm.networkSyncShadow == null) return;
            for (int i = 0; i < GrabUpgrades.Keys.Length; i++)
            {
                if (!sm.networkSyncShadow.TryGetValue(GrabUpgrades.Keys[i], out var now) || ReferenceEquals(now, __state[i])) continue;
                GrabUpgrades.SyncSent(GrabUpgrades.Keys[i], now);
            }
        }
    }
}
