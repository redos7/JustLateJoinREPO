using System;
using System.Collections.Generic;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // E-P8: RPC_UpdateItemState is All and not buffered (acs/ItemEquippable.cs:234, sent :224), so the joiner sees
    // other players' equipped items as Idle world objects. The receiver accepts the master (MasterAndOwnerOnlyRPC
    // against the owner avatar, :241). On the joiner inventorySpot resolves to null for someone else's item, so only
    // currentState/ownerPlayerId and the visuals change; PlayerInventoryUpdate returns early on non-masters.
    internal sealed class EquippedItemsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 120;
        public string Name => "Players.EquippedItems";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var items = UnityEngine.Object.FindObjectsByType<ItemEquippable>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var item in items) yield return () => Send(item, e);
        }

        private static void Send(ItemEquippable item, JoinEntry e)
        {
            if (item == null || item.currentState != ItemEquippable.ItemState.Equipped) return;
            int owner = item.ownerPlayerId;
            if (owner <= 0) return;
            var av = SemiFunc.PlayerAvatarGetFromPhotonID(owner);
            // The joiner's own items: its own client is authoritative for its inventory.
            if (av == null || PlayerLinks.OwnedBy(av, e.Player)) return;
            // Same argument types as the game's send (int literal 2, spot index, owner avatar view id).
            Net.Rpc(item.photonView, "RPC_UpdateItemState", e.Player, 2, item.inventorySpotIndex, owner);
        }
    }
}
