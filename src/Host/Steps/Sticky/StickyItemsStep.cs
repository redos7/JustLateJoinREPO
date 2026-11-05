using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // §11.1 item states. Every receiver here is MasterOnlyRPC and only sets flags, visuals or sounds on the joiner;
    // physics, damage and spawning stay on the host. Ladder extension is replayed step by step in StickySequencesStep.
    internal sealed class StickyItemsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 700;
        public string Name => "Sticky.Items";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // X2: Grabbed and OutOfBattery are held; Denied (0.25 s) and Flickering (battery-out countdown) are transient.
            foreach (var l in StickyUtil.All<ItemLadder>())
            {
                if (l == null) continue;
                var s = l.currentState;
                if (s != ItemLadder.States.Grabbed && s != ItemLadder.States.OutOfBattery) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(l) && l.currentState == s) Net.Rpc(l, "StateChangeRPC", e.Player, s);
                };
            }

            // X3: NoBattery is a 1.5 s countdown to Off. The beam target is replayed so the joiner draws the line.
            foreach (var d in StickyUtil.All<ItemDrone>())
            {
                if (d == null) continue;
                var s = d.currentState;
                if (s != ItemDrone.State.Searching && s != ItemDrone.State.BeamDeployed && s != ItemDrone.State.Attached) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(d) && d.currentState == s) Net.Rpc(d, "StateSetRPC", e.Player, (int)s);
                };
                if (s == ItemDrone.State.Searching) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(d) && d.magnetActive) Net.Rpc(d, "MagnetActiveToggleRPC", e.Player, true);
                };
                yield return () => DroneTarget(d, e);
            }

            // X4: buildup/shooting/goingBack last under a second and end in active; the joiner only needs "on".
            foreach (var c in StickyUtil.All<ItemCartCannonMain>())
            {
                if (c == null || c.stateCurrent == ItemCartCannonMain.state.inactive) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(c) && c.stateCurrent != ItemCartCannonMain.state.inactive)
                        Net.Rpc(c, "StateSetRPC", e.Player, (int)ItemCartCannonMain.state.active);
                };
            }

            // X5
            foreach (var t in StickyUtil.All<ItemToggle>())
            {
                if (t == null || !t.disabled) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(t) && t.disabled) Net.Rpc(t, "ToggleDisableRPC", e.Player, true);
                };
            }

            // X7
            foreach (var h in StickyUtil.All<ItemHealthPack>())
            {
                if (h == null || !h.used || StickyUtil.SeenLive(e, h, "used")) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(h) && h.used && !StickyUtil.SeenLive(e, h, "used")) Net.Rpc(h, "UsedRPC", e.Player);
                };
            }

            // X8: the joiner keeps the prefab colours/physic materials until the next switch. Plays one state sound.
            foreach (var cart in StickyUtil.All<PhysGrabCart>())
            {
                if (cart == null) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(cart)) Net.Rpc(cart, "StateSwitchRPC", e.Player, cart.currentState);
                };
            }

            // X9: vanilla sends it to Others only on change.
            foreach (var d in StickyUtil.All<PhysGrabObjectImpactDetector>())
            {
                if (d == null || !d.inCart) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(d) && d.inCart) Net.Rpc(d, "InCartRPC", e.Player, true);
                };
            }

            // X11: TickStartRPC only starts the blink and tick loop on a client; the fuse and TickEndRPC stay with the host.
            // ItemMine.SetActivatorRPC is not replayed: the activator is only read on the host.
            foreach (var g in StickyUtil.All<ItemGrenade>())
            {
                if (g == null || !g.isActive) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(g) && g.isActive && g.itemEquippable != null && !g.itemEquippable.isEquipped)
                        Net.Rpc(g, "TickStartRPC", e.Player);
                };
            }

            // X12: a joiner's melee stays in Spawn (no swing feedback, acs/ItemMelee.cs:1245) until the host's one-off
            // Spawn->Idle. Swinging/Unequipped return to Idle on their own, and the host re-sends each later change.
            // Broken: World.ItemSticky leaves MeleeBreakRPC to this module; its receiver ignores a second copy.
            foreach (var m in StickyUtil.All<ItemMelee>())
            {
                if (m == null) continue;
                var s = m.currentState;
                if (s == ItemMelee.State.Spawn) continue;
                if (s == ItemMelee.State.Broken)
                {
                    yield return () =>
                    {
                        if (StickyUtil.Live(m) && m.currentState == ItemMelee.State.Broken) Net.Rpc(m, "MeleeBreakRPC", e.Player);
                    };
                    continue;
                }
                yield return () =>
                {
                    if (StickyUtil.Live(m) && m.currentState != ItemMelee.State.Spawn && m.currentState != ItemMelee.State.Broken)
                        Net.Rpc(m, "StateSetRPC", e.Player, (int)ItemMelee.State.Idle);
                };
            }
        }

        // Mirrors the host's own NewRayHitPoint send: (world point, view of the target's rigidbody root, collider id or -1 for a player).
        private static void DroneTarget(ItemDrone d, JoinEntry e)
        {
            if (!StickyUtil.Live(d) || !d.magnetActive || d.magnetTarget == null) return;
            if (d.currentState != ItemDrone.State.BeamDeployed && d.currentState != ItemDrone.State.Attached) return;
            var point = d.magnetTarget.TransformPoint(d.rayHitPosition);
            if (d.targetIsPlayer)
            {
                var p = d.playerAvatarTarget;
                if (p == null || p.photonView == null) return;
                Net.Rpc(d, "NewRayHitPointRPC", e.Player, point, p.photonView.ViewID, -1);
                return;
            }
            var pgo = d.magnetTargetPhysGrabObject;
            var col = d.magnetTarget.GetComponent<PhysGrabObjectCollider>();
            if (pgo == null || pgo.photonView == null || col == null) return;
            // The receiver resolves the collider through FindColliderFromID; skip anything it would not find.
            if (pgo.FindColliderFromID(col.colliderID) != d.magnetTarget) return;
            Net.Rpc(d, "NewRayHitPointRPC", e.Player, point, pgo.photonView.ViewID, col.colliderID);
        }
    }
}
