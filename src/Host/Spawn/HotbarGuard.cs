using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Host.Spawn
{
    // Vanilla half of P12 (Client/PlayerFixes.cs InventorySpotReRegister is the modded half). A client registers its three
    // hotbar slots one frame after InventorySpot.Start, and only if the level is not a menu level by then
    // (acs/InventorySpot.cs:61-68, the only caller of Inventory.InventorySpotAddAtIndex). A late joiner still has the
    // lobby menu as levelCurrent until the cached UpdateLevelRPC is dispatched, and that sits behind every earlier
    // player's persistent Voice instantiate in the room cache, under the 4 ms per-frame dispatch budget
    // (acs/LevelGenerator.cs:442). In a busy room the joiner loses that race, and nothing registers the slots later.
    // With an unregistered slot the slot key still asks the master to equip the held item (RPC_RequestEquip), the master
    // answers RPC_UpdateItemState(2) to everyone, and on the joiner the item becomes Equipped with equippedSpot null
    // (acs/ItemEquippable.cs:234-289): hidden for everybody, the slot never counts as occupied (acs/InventorySpot.cs:176-191),
    // so the key can never take it out again, death does not drop it (Inventory.ForceUnequip skips null slots,
    // acs/Inventory.cs:149-175) and it only returns in the next level. The host cannot see whether a joiner's slots
    // registered and no RPC re-runs the registration, so it does not answer equip requests from a joiner without the mod
    // in the level it joined into: the item simply stays in the hand. From the next level on their hotbar is normal.
    // Only the request is dropped; nothing is sent, nobody else is affected. Cfg.HotbarGuard.
    [HarmonyPatch(typeof(ItemEquippable), "RPC_RequestEquip")]
    internal static class HotbarGuard
    {
        private static readonly HashSet<int> Told = new HashSet<int>();

        static HotbarGuard()
        {
            JoinTracker.NewLevel += () => Told.Clear();
        }

        // No [HarmonyWrapSafe] on an acting prefix (docs/DESIGN.md): its own try/catch fails open instead.
        [HarmonyPrefix]
        private static bool Prefix(bool __runOriginal, PhotonMessageInfo _info)
        {
            if (!__runOriginal) return false;
            try
            {
                if (!Net.IsHost || Cfg.HotbarGuard == null || !Cfg.HotbarGuard.Value) return true;
                var sender = _info.Sender;
                if (sender == null || sender.IsLocal) return true; // the master's own equips (acs/PunManager.cs:305) pass
                // Only a joiner whose scene for THIS level started from the menu: one carried into the next level (and
                // everyone from then on) starts its scene with the right level id and registers its slots.
                if (!JoinTracker.ArrivedFromMenu(sender.ActorNumber)) return true;
                var e = JoinTracker.Get(sender.ActorNumber);
                if (ModChannel.ModdedActors.Contains(sender.ActorNumber) || (e != null && e.Modded)) return true;
                if (Told.Add(sender.ActorNumber))
                    Log.Info($"{sender.NickName} joined this level late without the mod: their hotbar requests are not answered until the next level (unregistered slots would swallow the item)");
                return false;
            }
            catch (System.Exception ex)
            {
                Log.Debug("hotbar guard failed: " + ex.GetBaseException().Message);
                return true; // vanilla behaviour
            }
        }
    }
}
