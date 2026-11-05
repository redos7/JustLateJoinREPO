using System;
using System.Collections;
using System.Collections.Generic;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // [10]: TrapStartRPC/TrapActivateSyncRPC (All, unbuffered) are the only trigger, and trapTriggered stops the host from
    // ever sending one again, so a joiner kept the untriggered look: a corked bottle, a closed and chained chomp book, a
    // boxed broom. Replayed per subclass, only where the replay was checked:
    //  BottleTrap: TrapStartRPC. The joiner's Update runs TrapActivate (acs/BottleTrap.cs:113-126): one pop with particles,
    //    the cork comes off for good, and the bottle wobbles with FlyLoop until its local bottleTimer ends. The forces are
    //    isLocal-only and GrabRelease is master-only.
    //  ChompBookTrap: TrapStartRPC (book opens: one lock-break sound and particle), then TrapStopRPC once the host's book is
    //    done (acs/ChompBookTrap.cs:156-163, 176-192). Attack and the physics are master-only.
    //  WizardBroomValuable ignores trapStart (acs/WizardBroomValuable.cs:221-235). Modded joiners swap box for broom
    //    silently (Client/GimmickJoinerFixes). Item 2 (Cfg.BroomBreak): then a targeted BreakRPC(0, centerPoint,
    //    breakLevelHeavy, true) for every joiner. BreakRPC is MasterOnlyRPC and with _loseValue invokes the valuable's
    //    onBreakHeavy (acs/PhysGrabObjectImpactDetector.cs:979-1055), whose one persistent listener on both broom prefabs
    //    is TrapActivate (prefab data, docs/vanilla-sync-research.md item 2): box off, broom on, trapTriggered set. Its
    //    movement and GrabRelease are master-only (:78-116, 243-293). valueLost 0 changes no value (the value step at 300
    //    already gave the joiner the host's current value, so the < 15 % test cannot pass, and DestroyObject is
    //    master-only anyway, :725-730). The joiner sees and hears one box break (smoke, sound, "-$0" within 10 m); it sends
    //    nothing back. A repeat is only that effect again (TrapActivate's trapTriggered guard). Modded joiners drop this
    //    one BreakRPC after their silent swap (Client/GimmickJoinerFixes).
    // Every other Trap subclass is skipped (e.g. PropaneTank's replay would turn on its hurt collider).
    // Both receivers are gated by the joiner's trapTriggered, so a trap it already set off ignores the replay.
    internal sealed class GimmickSyncTrapsStep : ICatchUpStep
    {
        // TrapStartRPC only sets trapStart (acs/Trap.cs:160-171); TrapActivate runs in the joiner's next Update
        // (acs/ChompBookTrap.cs:56-62). A TrapStopRPC dispatched in the same loop would run before it and be undone
        // (trapActive set again, lock particle never cleaned up), so the stop goes out this much later, on its own.
        private const float BookStopDelay = 1.5f;

        public GimmickSyncTrapsStep() => GimmickSync.Init();

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 770;
        public string Name => "Gimmick.Traps";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            int level = JoinTracker.LevelSerial;
            int attempt = e.Attempt;

            foreach (var b in StickyUtil.All<BottleTrap>())
            {
                if (b == null || !b.trapTriggered || Live(e, b)) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(b) && b.trapTriggered) Net.Rpc(b, "TrapStartRPC", e.Player);
                };
            }

            foreach (var c in StickyUtil.All<ChompBookTrap>())
            {
                if (c == null || !c.trapTriggered || Live(e, c)) continue;
                yield return () =>
                {
                    if (!StickyUtil.Live(c) || !c.trapTriggered) return;
                    if (!Net.Rpc(c, "TrapStartRPC", e.Player)) return;
                    if (!c.trapActive && Plugin.Instance != null) Plugin.Instance.StartCoroutine(StopBookLater(e, c, level, attempt));
                };
            }

            yield return () =>
            {
                var views = new List<int>();
                foreach (var w in StickyUtil.All<WizardBroomValuable>())
                {
                    if (w == null || !w.trapTriggered) continue;
                    var pv = w.GetComponent<PhotonView>();
                    if (pv != null && pv.ViewID != 0) views.Add(pv.ViewID);
                }
                if (views.Count == 0 || !e.Once($"GimmickBrooms:{level}:{attempt}")) return;
                if (ModChannel.Send(GimmickSync.ChannelKind, new object[] { GimmickSync.SubBrooms, GimmickSync.LevelName(), views.ToArray() }, e.Player))
                    Log.Debug($"[10] sent {views.Count} triggered brooms to {e.Name}");
            };

            // Item 2: after the mod channel message above (same reliable channel), so a modded joiner has swapped already.
            if (!Cfg.BroomBreak.Value) yield break;
            foreach (var w in StickyUtil.All<WizardBroomValuable>())
            {
                // A trigger the joiner's generated level ran itself already showed the broom there.
                if (w == null || !w.trapTriggered || GimmickSync.ReachedGenerated(e, WorldClock.At(w, "broomTrigger"))) continue;
                yield return () => SendBroomBreak(e, w, level, attempt);
            }
        }

        private static void SendBroomBreak(JoinEntry e, WizardBroomValuable w, int level, int attempt)
        {
            if (!Cfg.BroomBreak.Value || !StickyUtil.Live(w) || !w.trapTriggered) return;
            var impact = w.GetComponent<PhysGrabObjectImpactDetector>();
            var pgo = w.GetComponent<PhysGrabObject>();
            var pv = w.GetComponent<PhotonView>();
            if (impact == null || pgo == null || pv == null || pv.ViewID == 0) return;
            if (!e.Once($"BroomBreak:{level}:{attempt}:{pv.ViewID}")) return;
            // Same argument types as the game's own send (acs/PhysGrabObjectImpactDetector.cs:894): float, Vector3, int, bool.
            if (Net.Rpc(impact, "BreakRPC", e.Player, 0f, pgo.centerPoint, impact.breakLevelHeavy, true))
                Log.Debug($"[10] broom {w.name} opened for {e.Name}");
        }

        // A trigger the joiner's generated level handled itself; the replay would only repeat the trigger effects.
        private static bool Live(JoinEntry e, Trap t) => GimmickSync.ReachedGenerated(e, WorldClock.At(t, "trapStart"));

        private static IEnumerator StopBookLater(JoinEntry e, ChompBookTrap c, int level, int attempt)
        {
            yield return new WaitForSecondsRealtime(BookStopDelay);
            SendBookStop(e, c, level, attempt);
        }

        private static void SendBookStop(JoinEntry e, ChompBookTrap c, int level, int attempt)
        {
            try
            {
                if (!Net.IsHost || !Net.InRoom(e.Player) || JoinTracker.LevelSerial != level || e.Attempt != attempt) return;
                if (!StickyUtil.Live(c) || !c.trapTriggered || c.trapActive) return;
                if (Net.Rpc(c, "TrapStopRPC", e.Player)) Log.Debug($"[10] chomp book stop to {e.Name} ({c.name})");
            }
            catch (Exception ex) { Log.Debug("[10] chomp book stop: " + ex.GetBaseException().Message); }
        }
    }
}
