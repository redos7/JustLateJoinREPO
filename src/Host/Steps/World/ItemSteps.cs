using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // W14: shop prices and item values come only from GetValueRPC (Others, unbuffered).
    internal sealed class WorldItemValueStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 204; // early: see World.ValuableValues
        public string Name => "World.ItemValues";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var ia in WorldSync.All<ItemAttributes>())
            {
                if (ia == null || ia.value == 0) continue;
                yield return () => Net.Rpc(ia, "GetValueRPC", e.Player, ia.value);
            }
        }
    }

    // W14: mirrors the host's own send (acs/ItemBattery.cs:667) with all 4 args; _playSound=false.
    // The bar count goes in batteryLifeInt and the exact percentage in the snapshot float (never swapped).
    internal sealed class WorldBatteryStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 205;
        public string Name => "World.Batteries";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var b in WorldSync.All<ItemBattery>())
            {
                if (b == null) continue;
                yield return () =>
                {
                    if (b == null) return;
                    SendColours(b, e); // first: it also sets the joiner's level to 100, which the next send corrects
                    Net.Rpc(b, "BatteryFullPercentChangeRPC", e.Player, b.batteryLifeInt, false, b.batteryLife, false);
                };
                // Only a bool assignment on the receiver; the prefab default is unknown, so always send it.
                yield return () => Net.Rpc(b, "BatteryToggleRPC", e.Player, b.batteryActive);
            }
        }

        // The bar and border colours are set only by ItemBattery.SetBatteryLife, reached only through PunManager.SetItemNameLOGIC
        // (SetItemNameRPC and AddingItemRPC: All, unbuffered, sent once from the host's ItemAttributes.LateStart). A late joiner
        // keeps the prefab's (0,0,0,0) on everything but drones and orbs: an invisible battery. The name is empty on purpose: with the real one the joiner's
        // SetItemNameLOGIC also equips an item whose hash is in its own stored inventory spots, which could pull it out of
        // someone's hands. No spot ever holds the hash of "" (PlayerInventoryUpdate stores -1 for it). A joiner that was already
        // in the scene when the host named the items has the real name, and this replaces it. That changes nothing on a client:
        // everything that reads instanceName there ends in a master-only check. Only a host uses it, and a hand-over
        // (SharePermissions) reloads the level, which names every item again.
        private static void SendColours(ItemBattery b, JoinEntry e)
        {
            var ia = b.GetComponent<ItemAttributes>();
            if (ia == null || ia.colorPreset == null || b.photonView == null || b.photonView.ViewID == 0) return;
            Net.Rpc(PunManager.instance, "SetItemNameRPC", e.Player, "", b.photonView.ViewID);
        }
    }

    // W14 sticky item states. Melee broken is X12 (other module). ItemToggle.ToggleItemRPC has no sender check and
    // fires the item's onToggle UnityEvent (e.g. ItemUpgrade.PlayerUpgrade), so it is replayed only for the item
    // types and onToggle wiring that ItemToggleReplay allows (audit [5]).
    internal sealed class WorldItemStickyStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 206;
        public string Name => "World.ItemSticky";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // Armed is stable until the host sends Disarming/Triggering; the client side only drives lights and beeps.
            foreach (var m in WorldSync.All<ItemMine>())
            {
                if (m == null || m.state != ItemMine.States.Armed) continue;
                yield return () => Net.Rpc(m, "StateSetRPC", e.Player, (int)ItemMine.States.Armed);
            }

            // OutOfAmmo is held until the battery refills (the host then sends Idle). Batteries went first (Order 205).
            foreach (var g in WorldSync.All<ItemGun>())
            {
                if (g == null || g.stateCurrent != ItemGun.State.OutOfAmmo) continue;
                yield return () => Net.Rpc(g, "StateSetRPC", e.Player, (int)ItemGun.State.OutOfAmmo);
            }

            // The final destruction stage spawns an explosion on the receiver when it is a step up
            // (acs/ItemVehicle.cs:6614-6618), so cap the replay one stage below it.
            foreach (var v in WorldSync.All<ItemVehicle>())
            {
                if (v == null || v.destructionStates == null) continue;
                int last = v.destructionStates.Length - 1;
                int idx = Math.Min(v.currentDestructionStateIndex, last - 1);
                if (idx <= 0) continue;
                // A wreck the joiner already got live (it loaded while the vehicle blew up): last-1 would be a step down
                // and repair it (acs/ItemVehicle.cs:6637-6675). Valuables.Vehicles re-wrecks only modded joiners.
                // Item 12: a wreck World.VehicleWreckRebuild re-created for this joiner already shows the last stage; last-1
                // would repair it the same way.
                if (WreckShown(v, e)) continue;
                yield return () =>
                {
                    if (v == null || WreckShown(v, e)) return;
                    Net.Rpc(v, "ChangeDestructionStateRPC", e.Player, idx);
                };
            }

            // Audit [5]: toggleState defaults to false on the joiner, so its orbs stay off and its first press repeats the
            // host's value. Batteries went first (Order 205): the orb's Off->Appearing also needs batteryLife > 0.
            // The toggling player's view id goes along, as in the game's own send; ItemDrone reads it for droneOwner.
            foreach (var t in WorldSync.All<ItemToggle>())
            {
                if (t == null || !t.toggleState || StickyUtil.SeenLive(e, t, "toggle") || !ItemToggleReplay.Allowed(t)) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(t) && t.toggleState && !StickyUtil.SeenLive(e, t, "toggle") && ItemToggleReplay.Allowed(t))
                        Net.Rpc(t, "ToggleItemRPC", e.Player, true, t.playerTogglePhotonID);
                };
            }

            foreach (var box in WorldSync.All<ItemValuableBox>())
            {
                if (box == null) continue;
                if (box.CurrentValue > 0f)
                    yield return () => Net.Rpc(box, "UpdateValueRPC", e.Player, box.CurrentValue);
                var s = box.currentState;
                if (s == ItemValuableBox.State.Full || s == ItemValuableBox.State.ExtractReady)
                    yield return () => Net.Rpc(box, "StateSetRPC", e.Player, (int)s);
            }
        }

        private static bool WreckShown(ItemVehicle v, JoinEntry e) =>
            ValuableItemSync.Wrecked(v) && (StickyUtil.SeenLive(e, v, VehicleWreckRecord.Key) || VehicleWreckRebuildStep.Handled(e, v));
    }

    // W13: hinge layer/tag state lives only in these unbuffered RPCs. Each plays a hinge sound and a distance shake.
    internal sealed class WorldHingeStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 207;
        public string Name => "World.Hinges";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var h in WorldSync.All<PhysGrabHinge>())
            {
                if (h == null) continue;
                if (h.dead)
                {
                    yield return () => Net.Rpc(h, "DestroyHingeRPC", e.Player);
                    continue;
                }
                if (h.broken)
                {
                    yield return () => Net.Rpc(h, "HingeBreakRPC", e.Player);
                    continue;
                }
                if (!h.closed)
                    yield return () => Net.Rpc(h, "OpenImpulseRPC", e.Player);
            }
        }
    }

    // When the host's vehicle reached its last (wrecked) stage; the RPC goes to All, so the host runs it too.
    [HarmonyPatch(typeof(ItemVehicle), "ChangeDestructionStateRPC")]
    internal static class VehicleWreckRecord
    {
        internal const string Key = "vehicle:wreck";

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ItemVehicle __instance, int _stateIndex)
        {
            if (Net.IsHost && __instance != null && __instance.destructionStates != null && _stateIndex == __instance.destructionStates.Length - 1)
                StickyUtil.MarkBroadcast(__instance, Key);
        }
    }
}
