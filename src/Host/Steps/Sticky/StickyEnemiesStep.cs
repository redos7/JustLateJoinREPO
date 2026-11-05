using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // §11.4: per-enemy state the Enemy serializer does not carry. Runs after World.EnemyDespawn (400), and only for
    // spawned enemies (Banger heads: all of them). All receivers are MasterOnlyRPC and mostly set colliders, flags or timers
    // on the joiner. Exceptions: [23] can spawn the Spewer jaw (SpawnPlayerJaw skips a victim that already has one) and
    // [33] SetHeadRPC Destroys the non-chosen heads (idempotent).
    internal sealed class StickyEnemiesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 730;
        public string Name => "Sticky.Enemies";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // X27: the form colliders. Small is sent without its animation trigger; big replays the transform trigger once.
            foreach (var el in StickyUtil.All<EnemyElsa>())
            {
                if (!StickyUtil.EnemyLive(el)) continue;
                yield return () =>
                {
                    if (!StickyUtil.EnemyLive(el)) return;
                    if (!el.IsBig()) Net.Rpc(el, "TransformBigToSmallRPC", e.Player, false);
                    else if (!StickyUtil.SeenLive(e, el, "big")) Net.Rpc(el, "TransformSmallToBigRPC", e.Player);
                };
            }

            // X28: headGrown defaults to true; the head respawn branch of the receiver is host-only.
            foreach (var bt in StickyUtil.All<EnemyBombThrower>())
            {
                if (!StickyUtil.EnemyLive(bt) || bt.headGrown) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(bt) && !bt.headGrown) Net.Rpc(bt, "HeadGrownSetRPC", e.Player, false);
                };
            }

            // X29: the head must be set before the active flag (the receiver dereferences headTarget.playerAvatar).
            foreach (var hg in StickyUtil.All<EnemyHeadGrabber>())
            {
                if (!StickyUtil.EnemyLive(hg) || !hg.headTargetActive) continue;
                bool sent = false;
                yield return () =>
                {
                    var h = hg.headTarget;
                    if (!StickyUtil.EnemyLive(hg) || !hg.headTargetActive || h == null || h.photonView == null) return;
                    // Another pending joiner's head may not be linked on this joiner yet.
                    var owner = h.playerAvatar;
                    if (owner == null || owner.photonView == null || owner.photonView.Owner == e.Player || JoinTracker.IsPending(owner)) return;
                    sent = Net.Rpc(hg, "UpdateHeadTargetRPC", e.Player, h.photonView.ViewID);
                };
                yield return () =>
                {
                    if (sent && StickyUtil.EnemyLive(hg) && hg.headTargetActive && hg.headTarget != null)
                        Net.Rpc(hg, "UpdateHeadTargetActiveRPC", e.Player, true);
                };
            }

            // X30
            foreach (var rb in StickyUtil.All<EnemyRigidbody>())
            {
                if (!StickyUtil.EnemyLive(rb) || !rb.grabbed) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(rb) && rb.grabbed) Net.Rpc(rb, "GrabbedSetRPC", e.Player, true);
                };
            }

            // X31: plain assignments, so the host's current values are always safe to send.
            foreach (var t in StickyUtil.All<EnemyTick>())
            {
                if (!StickyUtil.EnemyLive(t)) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(t)) Net.Rpc(t, "UpdateSyncedHealthRPC", e.Player, t.syncedHealth);
                };
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(t)) Net.Rpc(t, "UpdateBloatColliderRPC", e.Player, t.bloatColliderActive);
                };
            }

            // Audit [23]: the Spewer's target and Attached/Puke travel only in UpdatePlayerTargetRPC/UpdateStateRPC. The
            // jaw is spawned only on entering Attached from another state, so leave Attached first in case the joiner
            // already got a live Attached; SpawnPlayerJaw ignores a victim that already has one. Attached then hides
            // the body and collider on the joiner. Noticing/chasing/attacking: only the target (sent once, at Notice), so
            // a later live Attack/Attached aims the attach and the jaw at the right player.
            foreach (var sm in StickyUtil.All<EnemySlowMouth>())
            {
                if (!StickyUtil.EnemyLive(sm)) continue;
                var s0 = sm.currentState;
                if (SlowMouthAttachedState(s0)) yield return () => SlowMouthAttached(sm, e);
                else if (SlowMouthChaseState(s0))
                    yield return () =>
                    {
                        if (StickyUtil.EnemyLive(sm) && SlowMouthChaseState(sm.currentState)) SlowMouthTarget(sm, e);
                    };
            }

            // X32: the remaining freeze time.
            foreach (var en in StickyUtil.All<Enemy>())
            {
                if (!StickyUtil.EnemyLive(en) || en.FreezeTimer <= 0f) continue;
                yield return () =>
                {
                    if (StickyUtil.EnemyLive(en) && en.FreezeTimer > 0f) Net.Rpc(en, "FreezeRPC", e.Player, en.FreezeTimer);
                };
            }

            // Audit [33]: the head and voice pitch are sent once at level setup (EnemyBangDirector.SetupSingle). Despawned
            // Bangers too: they keep their head. The kept head is the only one the host has not Destroyed; skip when
            // setup has not run yet (more than one left).
            foreach (var bang in StickyUtil.AllIncludingInactive<EnemyBang>())
            {
                if (bang == null) continue;
                yield return () => BangHead(bang, e);
                yield return () =>
                {
                    var snd = bang != null && bang.anim != null ? bang.anim.soundIdleBreaker : null;
                    if (snd != null) Net.Rpc(bang, "SetVoicePitchRPC", e.Player, snd.Pitch);
                };
            }
        }

        private static bool SlowMouthAttachedState(EnemySlowMouth.State s) =>
            s == EnemySlowMouth.State.Attached || s == EnemySlowMouth.State.Puke;

        private static bool SlowMouthChaseState(EnemySlowMouth.State s) =>
            s == EnemySlowMouth.State.Notice || s == EnemySlowMouth.State.GoToPlayer || s == EnemySlowMouth.State.GoToPlayerOver
            || s == EnemySlowMouth.State.GoToPlayerUnder || s == EnemySlowMouth.State.Attack;

        // UpdatePlayerTargetRPC only assigns playerTarget/currentTarget, so it is idempotent.
        private static bool SlowMouthTarget(EnemySlowMouth sm, JoinEntry e)
        {
            // Another pending joiner's avatar may not exist on this joiner yet (the receiver searches PlayerGetList).
            var pt = sm.playerTarget;
            if (pt == null || pt.isDisabled || pt.photonView == null || pt.photonView.Owner == e.Player || JoinTracker.IsPending(pt)) return false;
            return Net.Rpc(sm, "UpdatePlayerTargetRPC", e.Player, pt.photonView.ViewID);
        }

        private static void SlowMouthAttached(EnemySlowMouth sm, JoinEntry e)
        {
            if (!StickyUtil.EnemyLive(sm)) return;
            var st = sm.currentState;
            if (!SlowMouthAttachedState(st) || !SlowMouthTarget(sm, e)) return;
            Net.Rpc(sm, "UpdateStateRPC", e.Player, EnemySlowMouth.State.Puke);
            Net.Rpc(sm, "UpdateStateRPC", e.Player, EnemySlowMouth.State.Attached);
            if (st == EnemySlowMouth.State.Puke) Net.Rpc(sm, "UpdateStateRPC", e.Player, EnemySlowMouth.State.Puke);
        }

        private static void BangHead(EnemyBang bang, JoinEntry e)
        {
            if (bang == null || bang.headObjects == null || StickyUtil.SeenLive(e, bang, "head")) return;
            int idx = -1, left = 0;
            for (int i = 0; i < bang.headObjects.Length; i++)
            {
                if (bang.headObjects[i] == null) continue;
                idx = i;
                left++;
            }
            if (left == 1) Net.Rpc(bang, "SetHeadRPC", e.Player, idx);
        }
    }
}
