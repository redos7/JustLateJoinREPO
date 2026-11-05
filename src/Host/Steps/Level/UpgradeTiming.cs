using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Audit 3: SharedUpgradesPlus starts its late-join share (NetworkCallbackService.LateSyncPlayer) from the host's
    // PlayerTumble.SetupDone of the joiner, which is about InScene. Its TesterUpgradeCommandRPC raises the joiner's
    // dictionary AND its live stamina/sprint/grab values (PunManager *RightAway), and the joiner's PlayerController and
    // PhysGrabber.LateStart then ADD the dictionary again at Generated: the share counts twice for that level (on the
    // host's copy of the joiner's grabber too). Hold SUP's whole per-joiner sync (level push, the host's own increment,
    // the deltas) until the joiner's LateStarts have read the pre-share levels StatsStep sent; each delta then lands once.
    // Players without a JoinTracker entry (normal joins) are not held. No new RPCs.
    [LatePatch]
    [HarmonyPatch]
    internal static class SharedUpgradesLateSyncDefer
    {
        private const float MaxWait = 150f;
        // Taken after the wait, not tied to the entry: the joiner reads at its Generated + 0.2 s, and the entry is
        // removed at Joined, which can follow Generated at once.
        private const float Margin = 1.5f;
        // A share re-queued over a level change runs for a player without an entry: wait for the host's level, then
        // this long for the joiner's own Generated + 0.2 s read.
        private const float RequeuedMargin = 3f;

        // Actors whose share Requeue handed back to SUP; their next LateSyncPlayer is held although the entry is gone.
        private static readonly HashSet<int> Requeued = new HashSet<int>();

        private static Type ServiceType => AccessTools.TypeByName("SharedUpgradesPlus.Services.NetworkCallbackService");

        private static MethodBase Target()
        {
            var t = ServiceType;
            return t == null ? null : AccessTools.Method(t, "LateSyncPlayer",
                new[] { typeof(PlayerAvatar), typeof(string), typeof(Dictionary<string, int>), typeof(bool) });
        }

        // Not keyed on LateJoinSync: SUP only starts LateSyncPlayer when that is on, and it can change at runtime.
        private static bool Prepare() => Compat.SharedUpgradesPlus && Target() != null;

        private static MethodBase TargetMethod() => Target();

        [HarmonyPostfix]
        private static void Postfix(PlayerAvatar avatar, string steamID, Dictionary<string, int> teamSnapshot, ref IEnumerator __result)
        {
            try
            {
                if (__result == null || avatar == null || !Net.IsHost) return;
                var owner = avatar.photonView != null ? avatar.photonView.Owner : null;
                if (owner == null || owner.IsLocal) return;
                bool requeued = Requeued.Remove(owner.ActorNumber);
                bool tracked = JoinTracker.Get(owner) != null;
                if (!tracked && !requeued) return;
                __result = Defer(__result, avatar, owner, tracked, steamID, teamSnapshot);
            }
            catch (Exception e) { Log.Warn("SharedUpgradesPlus late sync hold: " + e.Message); }
        }

        private static IEnumerator Defer(IEnumerator original, PlayerAvatar avatar, Player owner, bool tracked, string steamID, Dictionary<string, int> teamSnapshot)
        {
            float start = Time.realtimeSinceStartup;
            Log.Info($"holding the SharedUpgradesPlus late-join share for {owner.NickName} until its level is built");
            while (Alive(avatar) && Net.IsHost && Time.realtimeSinceStartup - start < MaxWait && !Ready(owner))
                yield return new WaitForSecondsRealtime(0.25f);

            // Review: a level change during the hold re-queues at once (the joiner's next SetupDone must find it), and is
            // checked again after the margin.
            for (int pass = 0; pass < 2; pass++)
            {
                if (!Net.IsHost || !Net.InRoom(owner)) yield break; // SUP dropped them on leave
                if (!Alive(avatar))
                {
                    // Level changed under the wait: SUP already took them off its queue (TryPlan), so let the next SetupDone plan again.
                    Requeue(owner.ActorNumber);
                    yield break;
                }
                if (pass == 0) yield return new WaitForSecondsRealtime(tracked ? Margin : RequeuedMargin);
            }
            Log.Debug($"releasing the SharedUpgradesPlus late-join share for {owner.NickName} after {Time.realtimeSinceStartup - start:0.0}s");

            // LateSyncPlayer only yields SyncService.ApplyTeamSnapshot: step nested iterators here so their exceptions
            // are caught too (Unity would run them as nested coroutines, outside this try).
            RefreshTeamSnapshot(steamID, teamSnapshot, owner);
            var stack = new Stack<IEnumerator>();
            stack.Push(original);
            while (stack.Count > 0)
            {
                object current = null;
                bool next;
                try
                {
                    next = stack.Peek().MoveNext();
                    if (next) current = stack.Peek().Current;
                }
                catch (Exception ex)
                {
                    Log.Warn($"SharedUpgradesPlus late sync for {owner.NickName} failed: {ex.GetBaseException().Message}");
                    yield break;
                }
                if (!next) { stack.Pop(); continue; }
                if (current is IEnumerator nested && !(current is CustomYieldInstruction)) { stack.Push(nested); continue; }
                yield return current;
            }
        }

        // Audit [5]: SUP took the team snapshot at SetupDone, and ApplyTeamSnapshot compares it with the joiner's LIVE level
        // (SyncService.cs:54-74). Upgrades a teammate bought during the hold already reached the joiner through
        // DistributeUpgrade, so a stale maximum would take them off the gap. Refresh the same dictionary in place: the
        // held iterator has not run yet and reads it on its first MoveNext, so the share is current team max - live level,
        // and nothing is applied twice. On any failure the original snapshot stays.
        private static void RefreshTeamSnapshot(string steamID, Dictionary<string, int> teamSnapshot, Player owner)
        {
            if (teamSnapshot == null || string.IsNullOrEmpty(steamID)) return;
            try
            {
                var t = AccessTools.TypeByName("SharedUpgradesPlus.Services.SnapshotService");
                var m = t == null ? null : AccessTools.Method(t, "SnapshotTeamMaxLevels", new[] { typeof(string) });
                if (m?.Invoke(null, new object[] { steamID }) is Dictionary<string, int> fresh)
                {
                    teamSnapshot.Clear();
                    foreach (var kv in fresh) teamSnapshot[kv.Key] = kv.Value;
                    Log.Debug($"SharedUpgradesPlus team snapshot for {owner.NickName} refreshed ({fresh.Count} upgrades)");
                }
            }
            catch (Exception e) { Log.Debug("SharedUpgradesPlus snapshot refresh failed: " + e.GetBaseException().Message); }
        }

        private static bool Alive(PlayerAvatar avatar) => avatar != null && avatar.photonView != null;

        // Tracked: until the joiner's level is built. Entry gone (Joined, or a re-queued share): until the host's level is.
        private static bool Ready(Player owner)
        {
            if (JoinTracker.Get(owner) is { } e) return Built(e);
            var lg = LevelGenerator.Instance;
            return lg != null && lg.Generated;
        }

        // Generated in this level and past ModulesReady, so an early own UpdateHealthRPC (audit 16) does not end the hold.
        private static bool Built(JoinEntry e) => e.Phase >= JoinPhase.Generated && e.ModulesReadyLevel == JoinTracker.LevelSerial;
        private static void Requeue(int actor)
        {
            try
            {
                var t = ServiceType;
                var svc = t == null ? null : AccessTools.Property(t, "Instance")?.GetValue(null);
                var queue = svc == null ? null : AccessTools.Field(t, "_queue")?.GetValue(svc);
                var joined = queue == null ? null : AccessTools.Method(queue.GetType(), "Joined", new[] { typeof(int) });
                if (joined == null) return;
                joined.Invoke(queue, new object[] { actor });
                Requeued.Add(actor);
                Log.Debug($"SharedUpgradesPlus late sync for actor {actor} re-queued for the next level");
            }
            catch (Exception e) { Log.Debug("SharedUpgradesPlus re-queue failed: " + e.GetBaseException().Message); }
        }
    }
}
