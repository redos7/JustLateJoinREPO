using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // §11.3 level gimmicks and X35 shopkeeper. Not replayed: MuseumMegaSemiBot (X18) cycles its states every few
    // seconds and its grab states move players; MuseumPropMoneyHead (X19) has only <=3 s states around its resting
    // Open; ExtractionHalloweenTower (X21) and AnimatronicScene (X22) are handled by Objects/GimmickSync (Gimmick.Level,
    // stable states only); SyncedEventTimer (X25) fires
    // inspector-wired UnityEvents; VacuumSpot/CanvasHandler (X26) in-progress cleaning is transient.
    internal sealed class StickyGimmicksStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 720;
        public string Name => "Sticky.Gimmicks";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // X17: Active stays on while a player or grabbed valuable is near; Overloaded lasts up to 20 s with the
            // hurt collider off. PoweringUp/ShuttingDown are 0.6 s. On the joiner Active hurts only the joiner, as in vanilla.
            foreach (var l in StickyUtil.All<MuseumLaserLogic>())
            {
                if (l == null) continue;
                var s = l.currentState;
                if (s != MuseumLaserLogic.MuseumLaserState.Active && s != MuseumLaserLogic.MuseumLaserState.Overloaded) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(l) && l.currentState == s) Net.Rpc(l, "StateSetRPC", e.Player, (int)s);
                };
            }

            // X20: World.Gimmicks leaves the drive state here. DefaultDriveStateRPC carries both the default-drive
            // flag (Active/Cancelled) and currentState; state starts have no side effects (acs/MineCart.cs:834-868).
            foreach (var mc in StickyUtil.All<MineCart>())
            {
                if (mc == null) continue;
                yield return () => MineCartDrive(mc, e);
                if (mc.onTrackSynced)
                    yield return () =>
                    {
                        if (StickyUtil.Live(mc) && mc.onTrackSynced) Net.Rpc(mc, "SetOnTrackRPC", e.Player, true);
                    };
            }

            // X23: only starts the glow/particles on the joiner; the explosion and its hurt collider come from ExplosionRPC.
            foreach (var c in StickyUtil.All<Cauldron>())
            {
                if (c == null || !c.cauldronActive) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(c) && c.cauldronActive && c.explosionTimer <= 0f) Net.Rpc(c, "CookStartRPC", e.Player);
                };
            }

            // X24: countdown sound/particles only; the destroy happens on the host.
            foreach (var cw in StickyUtil.All<CosmeticWorldObject>())
            {
                if (cw == null || !cw.exploding) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(cw) && cw.exploding) Net.Rpc(cw, "ExplodingSetRPC", e.Player, true);
                };
            }

            // X35: the sleep/awake colliders are physical. Both receivers only set colliders, so sending the host's
            // current one is idempotent. Discount markers (W22) and the buffered main state are not ours.
            foreach (var sk in StickyUtil.All<ShopKeeper>())
            {
                if (sk == null) continue;
                yield return () =>
                {
                    if (!StickyUtil.Live(sk)) return;
                    Net.Rpc(sk, sk.sleepColliderActive ? "UpdateSleepColliderRPC" : "UpdateAwakeColliderRPC", e.Player);
                };
                if (sk.skeletonSkull != null && sk.skeletonSkull.activeSelf)
                    yield return () =>
                    {
                        if (StickyUtil.Live(sk) && sk.skeletonSkull != null && sk.skeletonSkull.activeSelf)
                            Net.Rpc(sk, "SetSkullActiveRPC", e.Player);
                    };
            }
        }

        private static void MineCartDrive(MineCart mc, JoinEntry e)
        {
            if (!StickyUtil.Live(mc)) return;
            var dd = mc.defaultDriveState;
            int st = (int)mc.currentState;
            if (dd == MineCart.DefaultDriveState.Active || dd == MineCart.DefaultDriveState.Cancelled)
                Net.Rpc(mc, "DefaultDriveStateRPC", e.Player, (int)dd, st);
            else if (mc.currentState != MineCart.State.Idle)
                Net.Rpc(mc, "SetStateRPC", e.Player, st, false);
        }
    }
}
