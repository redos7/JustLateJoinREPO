using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // Per-enemy targets and states sent only on a change (so a joiner that arrives later never gets them), after
    // World.EnemyDespawn (400) and Sticky.Enemies (730). Spawned enemies only: a respawn resends everything live. Every
    // receiver is MasterOnlyRPC and only assigns fields, except where noted; each action reads the host's value when it
    // runs, and a later live send on the same view arrives after it. Target avatars owned by the joiner (it got those
    // live) or by another pending joiner (maybe not on this joiner yet: the receivers would resolve null) are skipped.
    internal sealed class EnemySyncStatesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 745;
        public string Name => "EnemySync.States";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // Gap [5]: Update and EnemySpinnyAnim dereference playerTarget in GoToPlayer and the roulette states, so the
            // target goes first and the state only once the target is known there. The angle picks the result jingle.
            // RouletteEnd and RouletteEffect (0.5 s, 1 s) are not sent: the joiner's Update would replay the result jingle,
            // particles and camera shake the room already had (acs/EnemySpinny.cs:220-301). Target and angle still go, so
            // the live state change that follows finds them.
            foreach (var sp in StickyUtil.All<EnemySpinny>())
            {
                if (!StickyUtil.EnemyLive(sp)) continue;
                yield return () => Spinny(sp, e);
            }

            // Gaps [9] and [30]: the Enemy stream carries position only; the rotation comes from UpdatePositionRPC, sent once
            // per relocation (acs/EnemyCeilingEye.cs:258-261). A stare: target first, since EnemyCeilingEyeAnim reads
            // targetPlayer.isLocal in HasTarget (:181). TargetPlayerRPC aims the camera only when the target is local.
            foreach (var ce in StickyUtil.All<EnemyCeilingEye>())
            {
                if (!StickyUtil.EnemyLive(ce)) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(ce)) Net.Rpc(ce, "UpdatePositionRPC", e.Player, ce.transform.position, ce.transform.rotation);
                };
                if (ce.currentState != EnemyCeilingEye.State.HasTarget) continue;
                yield return () =>
                {
                    if (!StickyUtil.EnemyLive(ce) || ce.currentState != EnemyCeilingEye.State.HasTarget || !Sendable(ce.targetPlayer, e)) return;
                    if (Net.Rpc(ce, "TargetPlayerRPC", e.Player, ce.targetPlayer.photonView.ViewID))
                        Net.Rpc(ce, "UpdateStateRPC", e.Player, EnemyCeilingEye.State.HasTarget);
                };
            }

            // Gap [12]: the joiner's Oogly sits in Spawn with teleportTransform scaled to 0. Only the long-lived states: their
            // client-side start block (StateStartResets) restores the scale and needs nothing the joiner lacks. The receiver
            // ignores a state the joiner already has. No CeilingRoam once all points are done: its client start reads
            // currentLevelPoint (null on clients) while enemies head to the truck (acs/EnemyOogly.cs:1536). A Dive also gets
            // its target (SetTargetRPC: assignments only): the WrestlePlayer that follows live reads it in its client start
            // block (grabbedPlayer, acs/EnemyOogly.cs:1746).
            foreach (var o in StickyUtil.All<EnemyOogly>())
            {
                if (!StickyUtil.EnemyLive(o) || !OoglyStable(o.currentState)) continue;
                yield return () =>
                {
                    if (!StickyUtil.EnemyLive(o)) return;
                    var s = o.currentState;
                    if (!OoglyStable(s)) return;
                    if (s == EnemyOogly.State.CeilingRoam && RoundDirector.instance != null && RoundDirector.instance.allExtractionPointsCompleted) return;
                    if (s == EnemyOogly.State.Dive && Sendable(o.targetPlayer, e)) Net.Rpc(o, "SetTargetRPC", e.Player, o.targetPlayer.photonView.ViewID);
                    Net.Rpc(o, "StateSetRPC", e.Player, (int)s);
                };
            }

            // Gap [24]: skipTell=true always; with false, PlayerTargetTell would play the targeted sound for a Shadow that
            // picked the joiner's own (new) avatar before it arrived.
            foreach (var sh in StickyUtil.All<EnemyShadow>())
            {
                if (!StickyUtil.EnemyLive(sh) || sh.playerTarget == null) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(sh) && Sendable(sh.playerTarget, e))
                        Net.Rpc(sh, "UpdatePlayerTargetRPC", e.Player, sh.playerTarget.photonView.ViewID, true);
                };
            }

            // Gap [31]: on while a death head is held (acs/EnemyHeadGrabber.cs:996-1009); the receiver sets the flag and the
            // collider only. Independent of the head link Sticky.Enemies X29 replays.
            foreach (var hg in StickyUtil.All<EnemyHeadGrabber>())
            {
                if (!StickyUtil.EnemyLive(hg) || !hg.topColliderActive) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(hg) && hg.topColliderActive) Net.Rpc(hg, "ToggleTopColliderRPC", e.Player, true);
                };
            }

            // Gap [33]: anim.lookTarget, set at the start of a creepy stare (acs/EnemyBirthdayBoy.cs:618-631).
            foreach (var boy in StickyUtil.All<EnemyBirthdayBoy>())
            {
                if (!StickyUtil.EnemyLive(boy) || boy.anim == null || boy.anim.lookTarget == null) continue;
                yield return () =>
                {
                    var lt = boy != null && boy.anim != null ? boy.anim.lookTarget : null;
                    if (StickyUtil.EnemyLive(boy) && Sendable(lt, e)) Net.Rpc(boy, "UpdateLookTargetRPC", e.Player, lt.photonView.ViewID);
                };
            }

            // Gap [39]: networkTargetViewID is exactly what every other client last received (deduped send,
            // acs/EnemyHeartHugger.cs:469-477; -1 = nothing sent since OnEnable). The receiver sets currentTarget/hasTarget.
            foreach (var h in StickyUtil.All<EnemyHeartHugger>())
            {
                if (!StickyUtil.EnemyLive(h) || h.networkTargetViewID == -1) continue;
                yield return () =>
                {
                    if (!StickyUtil.EnemyLive(h)) return;
                    int id = h.networkTargetViewID;
                    if (id != -1 && Sendable(SemiFunc.PlayerAvatarGetFromPhotonID(id), e)) Net.Rpc(h, "UpdateCurrentTargetRPC", e.Player, id);
                };
            }
        }

        private static bool Sendable(PlayerAvatar a, JoinEntry e) =>
            a != null && !a.isDisabled && a.photonView != null && a.photonView.ViewID != 0 && a.photonView.Owner != e.Player && !JoinTracker.IsPending(a);

        private static bool SpinnyTargetState(EnemySpinny.State s) =>
            s == EnemySpinny.State.PlayerNotice || s == EnemySpinny.State.GoToPlayer || s == EnemySpinny.State.WaitForRoulette
            || s == EnemySpinny.State.Roulette || s == EnemySpinny.State.RouletteEndPause || s == EnemySpinny.State.RouletteEnd
            || s == EnemySpinny.State.RouletteEffect;

        private static void Spinny(EnemySpinny sp, JoinEntry e)
        {
            if (!StickyUtil.EnemyLive(sp)) return;
            var s = sp.currentState;
            if (SpinnyTargetState(s))
            {
                var pt = sp.playerTarget;
                // No target the joiner can resolve: leave its state alone rather than run a roulette with a null target.
                if (!Sendable(pt, e) || !Net.Rpc(sp, "UpdatePlayerTargetRPC", e.Player, pt.photonView.ViewID)) return;
                if (sp.RouletteGoingOn()) Net.Rpc(sp, "GetAndSyncRandomRotationRPC", e.Player, sp.extraSpins, sp.targetAngleDegrees);
                if (s == EnemySpinny.State.RouletteEnd || s == EnemySpinny.State.RouletteEffect) return;
            }
            Net.Rpc(sp, "UpdateStateRPC", e.Player, s);
        }

        private static bool OoglyStable(EnemyOogly.State s) =>
            s == EnemyOogly.State.CeilingRoam || s == EnemyOogly.State.Stunned || s == EnemyOogly.State.Dive;
    }
}
