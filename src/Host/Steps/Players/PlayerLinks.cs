using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // A joiner links another player's death head / tumble only through the host's buffered SetupRPC(steamID),
    // which it matches against PlayerList. A null or stale steamID makes the joiner SetActive(false) the object,
    // and then PlayerDeathRPC (E-P1) throws in PlayerDeathDone and TumbleSetRPC (E-P3) throws on a null playerAvatar.
    // The host cannot ask the joiner, so it records the steamID it actually sent: Setup() sends SetupRPC and calls
    // SetupDone() in the same frame (acs/PlayerDeathHead.cs:409-412, acs/PlayerTumble.cs:142-145).
    // The joiner always has the avatar's steamID first: the host only knows a steamID after the owner's
    // AddToStatsManagerRPC (AllBuffered) reached the server, so it sits earlier in the room cache.
    internal static class PlayerLinks
    {
        private static readonly Dictionary<int, string> HeadSteamId = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> TumbleSteamId = new Dictionary<int, string>();
        private static readonly Dictionary<int, float> DeathSentAt = new Dictionary<int, float>();
        /// <summary>Item 10: head instance id -> realtime the host re-buffered a corrected SetupRPC for it (this level).</summary>
        private static readonly Dictionary<int, float> RepairedAt = new Dictionary<int, float>();

        static PlayerLinks()
        {
            JoinTracker.NewLevel += Clear;
        }

        private static void Clear()
        {
            HeadSteamId.Clear();
            TumbleSteamId.Clear();
            DeathSentAt.Clear();
            RepairedAt.Clear();
        }

        internal static void RecordHead(PlayerDeathHead h)
        {
            if (h == null || h.playerAvatar == null) return;
            HeadSteamId[h.GetInstanceID()] = h.playerAvatar.steamID;
        }

        internal static void RecordTumble(PlayerTumble t)
        {
            if (t == null || t.playerAvatar == null) return;
            TumbleSteamId[t.GetInstanceID()] = t.playerAvatar.steamID;
        }

        private static bool? _headHooked, _tumbleHooked;

        private static bool Hooked(Type target, Type patchClass, ref bool? cache)
        {
            if (cache.HasValue) return cache.Value;
            try
            {
                MethodBase m = AccessTools.Method(target, "SetupDone");
                var info = m == null ? null : Harmony.GetPatchInfo(m);
                cache = info != null && info.Postfixes.Any(p => p.PatchMethod != null && p.PatchMethod.DeclaringType == patchClass);
            }
            catch { cache = false; }
            if (!cache.Value) Log.Warn($"{target.Name}.SetupDone hook is off; falling back to the host's setup flag for {target.Name} links");
            return cache.Value;
        }

        /// <summary>The joiner has this avatar's death head linked (so PlayerDeathDone will not throw there).</summary>
        internal static bool HeadLinked(PlayerAvatar a)
        {
            if (a == null || string.IsNullOrEmpty(a.steamID)) return false;
            var h = a.playerDeathHead;
            if (h == null || h.photonView == null || h.playerAvatar != a) return false;
            if (!Hooked(typeof(PlayerDeathHead), typeof(RecordDeathHeadSetup), ref _headHooked)) return h.setup;
            return HeadSteamId.TryGetValue(h.GetInstanceID(), out var sent) && sent == a.steamID;
        }

        /// <summary>
        /// Item 10: <see cref="HeadLinked(PlayerAvatar)"/> for one joiner. After a repair (<see cref="TryRepairHead"/>) only a
        /// joiner whose room cache already held the corrected SetupRPC has the head: one that was in the room before got the
        /// bad copy (live or cached), which SetActive(false)s the head there (acs/PlayerDeathHead.cs:1795-1807), and the
        /// corrected live copy cannot set an inactive head up again (StartCoroutine on an inactive object does nothing).
        /// The server snapshots the cache when the joiner joins, which the host learns half a round trip later; the repair
        /// reached the server half a round trip after RepairedAt. So EnteredAt must be later than RepairedAt plus one round
        /// trip (2x margin, at least 0.5 s). A carried-over joiner entered in an earlier level and fails the test, as it should.
        /// Only for sends targeted at <paramref name="e"/>; broadcasts (RejoinDeath) keep the global test.
        /// </summary>
        internal static bool HeadLinked(PlayerAvatar a, JoinEntry e)
        {
            if (!HeadLinked(a)) return false;
            if (e == null || !RepairedAt.TryGetValue(a.playerDeathHead.GetInstanceID(), out float at)) return true;
            float margin = 0.5f;
            try { margin = Mathf.Max(0.5f, 2f * PhotonNetwork.GetPing() / 1000f); } catch { }
            return e.EnteredAt > at + margin;
        }

        /// <summary>
        /// Item 10 repair (Cfg.HeadSetupRepair): the host's buffered SetupRPC for <paramref name="a"/>'s head carried another
        /// id than the avatar has now (SteamIdWait let a death through without an id, or the switch was off then). Replaces the
        /// host's cached copy by one with the real id, so every later joiner links the head (it sits behind the owner's
        /// AddToStatsManagerRPC in the cache). Players in the room get the corrected copy live. They all got the bad one, so
        /// their head is either inactive (no avatar matched; this links the avatar to it, Unity refuses the coroutine, nothing
        /// throws, and a later PlayerDeathDone/ReviveRPC there finds a head instead of throwing/refusing) or was linked by a
        /// null id to an avatar without an id (this links the right one). Normal games never get here: the recorded id equals
        /// the avatar's id unless a SetupRPC went out before the owner's AddToStatsManagerRPC.
        /// Deviation from the plan: no make-before-break re-instantiate for living players. A new head would lose its owner's
        /// cosmetics (the owner sends them once, from its own setup) and the destroy reaches every client; this re-buffer
        /// gives later joiners the same result for living and dead players alike.
        /// </summary>
        internal static void TryRepairHead(PlayerAvatar a)
        {
            try
            {
                if (!Net.IsHost || Cfg.HeadSetupRepair == null || !Cfg.HeadSetupRepair.Value || a == null || string.IsNullOrEmpty(a.steamID)) return;
                var h = a.playerDeathHead;
                if (h == null || h.playerAvatar != a) return;
                var pv = h.photonView;
                if (pv == null || pv.ViewID == 0 || !pv.IsMine) return;
                int id = h.GetInstanceID();
                // No record: vanilla has not sent SetupRPC for this head yet (it will carry the right id), or the hook is off.
                if (!HeadSteamId.TryGetValue(id, out var sent) || sent == a.steamID) return;
                // Host copies only: the head's 202 and other senders' entries stay.
                Net.RemoveHostBuffered(pv.ViewID, "SetupRPC");
                if (!Net.RpcBufferedOthers(pv, "SetupRPC", a.steamID)) return;
                HeadSteamId[id] = a.steamID;
                RepairedAt[id] = Time.realtimeSinceStartup;
                Log.Info($"re-sent {a.playerName}'s death head link with their player id (the cached one had \"{sent ?? "null"}\"); later joiners get it");
            }
            catch (Exception e) { Log.Warn("death head link repair failed: " + e.GetBaseException().Message); }
        }

        /// <summary>The joiner has this avatar's tumble linked (tumble.playerAvatar set there).</summary>
        internal static bool TumbleLinked(PlayerAvatar a)
        {
            if (a == null || string.IsNullOrEmpty(a.steamID)) return false;
            var t = a.tumble;
            if (t == null || t.photonView == null || t.playerAvatar != a) return false;
            if (!Hooked(typeof(PlayerTumble), typeof(RecordTumbleSetup), ref _tumbleHooked)) return t.setup;
            return TumbleSteamId.TryGetValue(t.GetInstanceID(), out var sent) && sent == a.steamID;
        }

        internal static void MarkDeathSent(int actor) => DeathSentAt[actor] = Time.realtimeSinceStartup;

        internal static bool LastDeathSent(int actor, out float t) => DeathSentAt.TryGetValue(actor, out t);

        /// <summary>Seconds a step waits for an owner's voice link before it gives up on lending that avatar's view ([44]).</summary>
        internal const float LendWait = 5f;

        /// <summary>
        /// [44] Frames to wait before lending <paramref name="a"/>'s view: until the host has its owner's voice link
        /// (Net.LendSafe) or <paramref name="until"/>. An owner that is still joining is not waited for: everything it
        /// sends itself reaches the joiner live, and the lend helpers refuse its view until it has joined.
        /// </summary>
        internal static IEnumerable<Action> AwaitLendable(PlayerAvatar a, float until)
        {
            while (a != null && a.photonView != null && !Net.LendSafe(a.photonView) && !JoinTracker.IsPending(a.photonView.Owner)
                   && Time.realtimeSinceStartup < until)
                yield return null;
        }

        /// <summary>
        /// Like Net.RpcAsOwner, but for receivers that check OwnerOnlyRPC against a different view than the one the
        /// RPC travels on (e.g. a head RPC checked against the avatar view). Lends <paramref name="ownerView"/> to the
        /// host on the joiner only, sends on <paramref name="sendView"/>, then restores the real owner there.
        /// </summary>
        internal static bool RpcAsOwnerOf(PhotonView ownerView, PhotonView sendView, string method, Player target, params object[] args)
        {
            if (!Net.IsHost || ownerView == null || ownerView.ViewID == 0 || sendView == null || !Net.InRoom(target)) return false;
            var owner = ownerView.Owner;
            int hostActor = PhotonNetwork.LocalPlayer.ActorNumber;
            if (owner == null || owner.ActorNumber == hostActor) return Net.Rpc(sendView, method, target, args);
            if (owner.ActorNumber == target.ActorNumber) return false; // the joiner's own view: it sends that itself
            if (!Net.LendSafe(ownerView)) // [44]: never across the owner's voice link (callers wait with AwaitLendable)
            {
                Log.Info($"not lending {ownerView.name} to {target.ActorNumber} for {method}: the host has not seen its owner's voice link yet");
                return false;
            }
            try
            {
                PhotonNetwork.OwnershipUpdate(new[] { ownerView.ViewID, hostActor }, target.ActorNumber);
                return Net.Rpc(sendView, method, target, args);
            }
            catch (Exception e)
            {
                Log.Warn($"owner-send {method} on {sendView.name} failed: {e.GetBaseException().Message}");
                return false;
            }
            finally
            {
                // Always hand the view back on the joiner, also when the send was refused.
                try { PhotonNetwork.OwnershipUpdate(new[] { ownerView.ViewID, owner.ActorNumber }, target.ActorNumber); }
                catch (Exception e) { Log.Warn($"restoring owner of {ownerView.name} failed: {e.GetBaseException().Message}"); }
            }
        }

        internal static bool OwnedBy(PlayerAvatar a, Player p)
        {
            if (a == null || p == null) return false;
            var pv = a.photonView;
            return pv != null && pv.Owner != null && pv.Owner.ActorNumber == p.ActorNumber;
        }

        /// <summary>Snapshot of every avatar except the joiner's own (its state is the joiner's to send).</summary>
        internal static List<PlayerAvatar> Others(JoinEntry e)
        {
            var gd = GameDirector.instance;
            if (gd == null || gd.PlayerList == null) return new List<PlayerAvatar>();
            return gd.PlayerList.Where(a => a != null && a.photonView != null && a.photonView.Owner != null && !OwnedBy(a, e.Player)).ToList();
        }
    }

    [HarmonyPatch(typeof(PlayerDeathHead), "SetupDone")]
    internal static class RecordDeathHeadSetup
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerDeathHead __instance)
        {
            if (Net.IsHost) PlayerLinks.RecordHead(__instance);
        }
    }

    // Item 10: the owner's id arrives (AddToStatsManagerRPC -> AddToStatsManagerForced, acs/PlayerAvatar.cs:573-605) after a
    // SetupRPC already went out without it. (No repair call in RecordDeathHeadSetup: SetupRPC and SetupDone run in one
    // frame with the same steamID, so the record there always matches.)
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.AddToStatsManagerForced))]
    internal static class RepairDeathHeadOnId
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (Net.IsHost) PlayerLinks.TryRepairHead(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerTumble), "SetupDone")]
    internal static class RecordTumbleSetup
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerTumble __instance)
        {
            if (Net.IsHost) PlayerLinks.RecordTumble(__instance);
        }
    }
}
