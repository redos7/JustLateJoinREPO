using System;
using System.Collections;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Steps;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // Client side of the GimmickSync steps: gimmick state that no vanilla RPC sets without replaying its effects.
    //  [0]  ClownTrap.WarningCount: the host's count after its vanilla warning replays, written silently. The host only
    //       sends clowns idle on its side and never one counting down. A clown idle here takes the count as is (it is
    //       then in step with the host's); one in the middle of a cycle (trapTriggered) waits for that cycle to end and
    //       is then only raised, never lowered. Never starts a countdown: the blast is the host's to time.
    //  [10] WizardBroomValuable: the box is swapped for the broom without the break sound and particles, and trapTriggered
    //       is set so a later TrapActivate does nothing. Its movement is master-only. A newer host follows it with a
    //       targeted BreakRPC(0, ..., heavy, true) for vanilla joiners (item 2); that one copy is dropped here
    //       (GimmickBroomBreakReplayDrop), so the swap stays silent.
    // Only while this machine joined late, only from the master (ModChannel), and only in the level the host named.
    internal static class GimmickJoinerFixes
    {
        private static bool _registered;

        // Item 2: brooms swapped from the host's message -> realtime of the swap. One zero-value heavy BreakRPC each is dropped.
        private static readonly System.Collections.Generic.Dictionary<int, float> SwappedBrooms = new System.Collections.Generic.Dictionary<int, float>();
        private const float BroomReplayWindow = 15f;

        /// <summary>True (and forgotten) for the host's item-2 BreakRPC on a broom this machine already swapped silently.</summary>
        internal static bool TakeBroomReplay(int view)
        {
            if (!SwappedBrooms.TryGetValue(view, out float at)) return false;
            SwappedBrooms.Remove(view);
            return Time.realtimeSinceStartup - at <= BroomReplayWindow;
        }

        internal static void Init()
        {
            if (_registered) return;
            _registered = true;
            ModChannel.Register(GimmickSync.ChannelKind, OnMessage);
        }

        private static void OnMessage(object payload)
        {
            if (!ClientState.MaybeLate) return;
            if (!(payload is object[] d) || d.Length < 3 || !(d[0] is byte sub) || !(d[1] is string level)) return;
            var rm = RunManager.instance;
            if (rm == null || rm.levelCurrent == null || rm.levelCurrent.name != level) return;
            switch (sub)
            {
                case GimmickSync.SubClownCounts:
                    if (d.Length == 4 && d[2] is int[] views && d[3] is int[] counts && views.Length == counts.Length && Plugin.Instance != null)
                        Plugin.Instance.StartCoroutine(ApplyClowns(views, counts, LevelGenerator.Instance));
                    break;
                case GimmickSync.SubBrooms:
                    if (d.Length == 3 && d[2] is int[] brooms) ApplyBrooms(brooms);
                    break;
            }
        }

        private static T Find<T>(int view) where T : Component
        {
            var pv = PhotonView.Find(view);
            return pv != null ? pv.GetComponent<T>() : null;
        }

        private static IEnumerator ApplyClowns(int[] views, int[] counts, LevelGenerator lg)
        {
            float until = Time.realtimeSinceStartup + 15f;
            var done = new bool[views.Length];
            var waited = new bool[views.Length];
            int set = 0, left = views.Length;
            while (left > 0)
            {
                if (lg == null || LevelGenerator.Instance != lg || !ClientState.MaybeLate) yield break;
                for (int i = 0; i < views.Length; i++)
                {
                    if (done[i]) continue;
                    try
                    {
                        var c = Find<ClownTrap>(views[i]);
                        // Gone, counting down (trapTriggered stays set), or a bad value: nothing to do.
                        if (c == null || c.CountDownActive || counts[i] < 0 || counts[i] > 2) { done[i] = true; left--; continue; }
                        // Mid-cycle: its head spin is still to decrement. The host sent its count while its own clown was
                        // idle, and a host touch since then may be what this cycle is: the value may be stale, and a stale
                        // count can only be too high, so after waiting it is only ever raised (the safe side).
                        if (c.trapTriggered) { waited[i] = true; continue; }
                        if (waited[i] && counts[i] < c.WarningCount) { done[i] = true; left--; continue; }
                        if (c.WarningCount != counts[i])
                        {
                            Log.Debug($"client: clown {c.name} warning count {c.WarningCount} -> {counts[i]}");
                            c.WarningCount = counts[i];
                            set++;
                        }
                        done[i] = true;
                        left--;
                    }
                    catch (Exception e)
                    {
                        Log.Debug("client: clown count failed: " + e.Message);
                        done[i] = true;
                        left--;
                    }
                }
                if (left == 0 || Time.realtimeSinceStartup > until) break;
                yield return new WaitForSecondsRealtime(0.1f);
            }
            if (set > 0) Log.Info($"client: set {set} clown warning count(s) to the host's");
        }

        private static void ApplyBrooms(int[] views)
        {
            int set = 0;
            foreach (int v in views)
            {
                try
                {
                    var w = Find<WizardBroomValuable>(v);
                    if (w == null) continue;
                    SwappedBrooms[v] = Time.realtimeSinceStartup; // out of its box here either way: the replay would only repeat the break
                    if (w.trapTriggered) continue;
                    w.trapTriggered = true;
                    if (w.box != null) w.box.SetActive(false);
                    if (w.broom != null) w.broom.SetActive(true);
                    set++;
                }
                catch (Exception e) { Log.Debug("client: broom state failed: " + e.Message); }
            }
            if (set > 0) Log.Info($"client: showed {set} triggered broom(s) out of their box");
        }
    }

    // Item 2 (client side): the host's broom replay BreakRPC(0, contact, breakLevelHeavy, true) right after the mod channel
    // swap above. Dropped once per swapped broom, so the modded joiner gets no break sound, smoke or "-$0". Anything else
    // (another value, level or a real break later) runs as usual.
    [ClientFix]
    [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), "BreakRPC")]
    internal static class GimmickBroomBreakReplayDrop
    {
        [HarmonyPrefix]
        private static bool Prefix(PhysGrabObjectImpactDetector __instance, float valueLost, int breakLevel, bool _loseValue, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (__instance == null || valueLost != 0f || !_loseValue || PhotonNetwork.IsMasterClient || !ClientState.MaybeLate) return true;
                if (breakLevel != __instance.breakLevelHeavy || !SemiFunc.MasterOnlyRPC(_info)) return true;
                if (__instance.GetComponent<WizardBroomValuable>() == null) return true;
                var pv = __instance.GetComponent<PhotonView>();
                if (pv == null || !GimmickJoinerFixes.TakeBroomReplay(pv.ViewID)) return true;
                Log.Debug($"client: dropped the host's broom replay break for {__instance.name} (already shown out of its box)");
                return false;
            }
            catch (Exception e)
            {
                Log.Debug("client: broom replay check failed: " + e.Message);
                return true;
            }
        }
    }
}
