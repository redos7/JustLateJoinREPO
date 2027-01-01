using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Audit 3: SharedUpgradesPlus starts its late-join share (NetworkCallbackService.LateSyncPlayer) from the host's
    // PlayerTumble.SetupDone of the joiner, which is about InScene. Its TesterUpgradeCommandRPC raises the joiner's
    // dictionary AND its live stamina/sprint/grab values (PunManager *RightAway), and the joiner's PlayerController.LateStart
    // (at Generated) and PhysGrabber.LateStart (once its stats arrived) then ADD the dictionary again: the share counts twice
    // for that level (on the host's copy of the joiner's grabber too). Hold SUP's whole per-joiner sync (level push, the host's own increment,
    // the deltas) until the joiner's LateStarts have read the pre-share levels StatsStep sent; each delta then lands once.
    // Players without a JoinTracker entry (normal joins) are not held. The only RPCs of our own are a rejoiner's withheld
    // grab levels (item 15), which must reach the joiner before SUP's push does (GrabUpgrades.SettleBeforePush).
    [LatePatch]
    [HarmonyPatch]
    internal static class SharedUpgradesLateSyncDefer
    {
        // Only for a player without an entry (a re-queued share). A tracked joiner is held for as long as it is still building:
        // JoinTracker's timeouts decide how long that may take, and a share given up on mid-build would count twice anyway.
        private const float MaxWait = 150f;
        // Taken after the wait, not tied to the entry: the joiner reads at its Generated + 0.2 s, and the entry is
        // removed at Joined, which can follow Generated at once.
        private const float Margin = 1.5f;
        // The margin is host time: a joiner whose game still crawls may not have read by then. Its own loading-done message
        // (a 4 s animation later) or Joined (it is playing) shows that it has. A level without the animation has only Joined.
        private const float ReadProofWait = 15f;
        // A share re-queued over a level change runs for a player without an entry: wait for the host's level, then
        // this long for the joiner's own Generated + 0.2 s read.
        private const float RequeuedMargin = 3f;

        // Actors whose share Requeue handed back to SUP; their next LateSyncPlayer is held although the entry is gone.
        private static readonly HashSet<int> Requeued = new HashSet<int>();

        private static Type ServiceType => AccessTools.TypeByName("SharedUpgradesPlus.Services.NetworkCallbackService");

        private static bool _warnedNoTarget;

        // By name and the two leading parameters only; what follows them changes between SUP versions: 1.5 (snapshot),
        // 1.6 (snapshot, bool exact), 1.7 (bool exact; it takes its snapshot itself, after its own wait).
        private static MethodBase Target()
        {
            var t = ServiceType;
            return t == null ? null : AccessTools.GetDeclaredMethods(t).FirstOrDefault(m =>
            {
                if (m.Name != "LateSyncPlayer" || m.ReturnType != typeof(IEnumerator)) return false;
                var p = m.GetParameters();
                return p.Length >= 2 && p[0].ParameterType == typeof(PlayerAvatar) && p[1].ParameterType == typeof(string);
            });
        }

        // Not keyed on LateJoinSync: SUP only starts LateSyncPlayer when that is on, and it can change at runtime.
        private static bool Prepare()
        {
            if (!Compat.SharedUpgradesPlus) return false;
            if (Target() != null) return true;
            if (!_warnedNoTarget) Log.Warn("this SharedUpgradesPlus version starts its late-join share in a way this mod does not know; a late joiner's shared upgrades may count twice in the level they join");
            _warnedNoTarget = true;
            return false;
        }

        private static MethodBase TargetMethod() => Target();

        [HarmonyPostfix]
        private static void Postfix(object[] __args, ref IEnumerator __result)
        {
            try
            {
                var avatar = __args[0] as PlayerAvatar;
                if (__result == null || avatar == null || !Net.IsHost) return;
                var owner = avatar.photonView != null ? avatar.photonView.Owner : null;
                if (owner == null || owner.IsLocal) return;
                bool requeued = Requeued.Remove(owner.ActorNumber);
                var entry = JoinTracker.Get(owner);
                if (entry == null && !requeued) return;
                var teamSnapshot = __args.OfType<Dictionary<string, int>>().FirstOrDefault(); // null from SUP 1.7 on
                __result = Defer(__result, avatar, owner, entry, __args[1] as string, teamSnapshot);
            }
            catch (Exception e) { Log.Warn("SharedUpgradesPlus late sync hold: " + e.Message); }
        }

        // entry: the joiner's entry when the share started (null for a re-queued share). Kept, because it is removed at Joined.
        private static IEnumerator Defer(IEnumerator original, PlayerAvatar avatar, Player owner, JoinEntry entry, string steamID, Dictionary<string, int> teamSnapshot)
        {
            float start = Time.realtimeSinceStartup;
            Log.Info($"holding the SharedUpgradesPlus late-join share for {owner.NickName} until its level is built");
            while (Alive(avatar) && Net.IsHost && Net.InRoom(owner) && !Ready(owner)
                   && (JoinTracker.Get(owner) != null || Time.realtimeSinceStartup - start < MaxWait))
                yield return new WaitForSecondsRealtime(0.25f);

            // Review: a level change during the hold re-queues at once (the joiner's next SetupDone must find it), and is
            // checked again after the margin.
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1 && entry != null)
                {
                    float proofBy = Time.realtimeSinceStartup + ReadProofWait;
                    while (Alive(avatar) && Net.IsHost && Net.InRoom(owner) && entry.OwnLoadDoneAt < 0f
                           && JoinTracker.Get(owner) == entry && Time.realtimeSinceStartup < proofBy)
                        yield return new WaitForSecondsRealtime(0.25f);
                    var settle = GrabUpgrades.SettleBeforePush(entry);
                    while (settle.MoveNext()) yield return settle.Current;
                }
                if (!Net.IsHost || !Net.InRoom(owner)) yield break; // SUP dropped them on leave
                if (!Alive(avatar))
                {
                    // Level changed under the wait: SUP already took them off its queue (TryPlan), so let the next SetupDone plan again.
                    Requeue(owner.ActorNumber);
                    yield break;
                }
                if (pass == 0) yield return new WaitForSecondsRealtime(entry != null ? Margin : RequeuedMargin);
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
            // SUP 1.7 waits another 1.5 s between its push and the share, and drops the share when the level changed meanwhile.
            if (!Alive(avatar) && Net.IsHost && Net.InRoom(owner)) Requeue(owner.ActorNumber);
        }

        // Audit [5]: SUP took the team snapshot at SetupDone, and ApplyTeamSnapshot compares it with the joiner's LIVE level
        // (SyncService.cs:54-74). Upgrades a teammate bought during the hold already reached the joiner through
        // DistributeUpgrade, so a stale maximum would take them off the gap. Refresh the same dictionary in place: the
        // held iterator has not run yet and reads it on its first MoveNext, so the share is current team max - live level,
        // and nothing is applied twice. On any failure the original snapshot stays.
        // Known and accepted: a Stamina or Speed upgrade a teammate uses before the joiner's own LateStart read (its Generated
        // + 0.2 s) still counts twice on the joiner until the next level (+10 stamina or +1 sprint; the stored level is right).
        // Keeping the joiner out of DistributeUpgrade instead could cost a rejoiner at the team maximum that level for good.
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
                if (joined == null)
                {
                    // SUP 1.5 has no queue: it keeps the player pending until the share ran and starts it again by itself.
                    if (t != null && AccessTools.Field(t, "_pendingSync") != null) Requeued.Add(actor);
                    return;
                }
                joined.Invoke(queue, new object[] { actor });
                Requeued.Add(actor);
                Log.Debug($"SharedUpgradesPlus late sync for actor {actor} re-queued for the next level");
            }
            catch (Exception e) { Log.Debug("SharedUpgradesPlus re-queue failed: " + e.GetBaseException().Message); }
        }
    }
}
