using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

namespace LateJoin.Host.Steps
{
    // [17]: a player who left mid-level with items in their inventory and rejoins the same level. Only the owner's own
    // client ever unequips (ForceUnequip at death, acs/PlayerAvatar.cs:1629-1641), and leaving cleans up only the head
    // and tumble (acs/NetworkManager.cs:250-281). The items stay Equipped everywhere, parked at physDisabledPosition with
    // the gone avatar as owner, until the next level re-equips them by steamID (acs/PunManager.cs:262-303). The
    // rejoiner finds empty slots and nobody can reach the items. Vanilla has no mid-level rejoin, so this only acts on
    // one: items still Equipped to an avatar that no longer exists whose instanceName is in the rejoiner's own stored
    // inventory spots (StatsManager keeps them by steamID across the leave). A plain leave changes nothing.
    // The host drops them at the rejoiner the way ItemEquippable.ForceUnequip -> RPC_CompleteUnequip does on the master
    // (acs/ItemEquippable.cs:405-430, :536-561); the rejoiner can pick them up and equip them again.
    internal sealed class RejoinerItemsStep : ICatchUpStep
    {
        private const float SpawnWait = 10f;

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 125;
        public string Name => "Players.RejoinerItems";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || StatsManager.instance == null) yield break;
            var gd = GameDirector.instance;
            var a = gd == null || gd.PlayerList == null ? null : gd.PlayerList.FirstOrDefault(x => PlayerLinks.OwnedBy(x, e.Player));
            if (a == null) yield break;

            // The steamID comes with the owner's AddToStatsManagerRPC, the drop point with its SpawnRPC; both normally long before.
            float until = Time.realtimeSinceStartup + SpawnWait;
            while (a != null && (string.IsNullOrEmpty(a.steamID) || !a.spawned) && Time.realtimeSinceStartup < until) yield return null;
            if (a == null || string.IsNullOrEmpty(a.steamID)) yield break;

            var sm = StatsManager.instance;
            var spots = new[]
            {
                sm.playerInventorySpot1.GetValueOrDefault(a.steamID, -1),
                sm.playerInventorySpot2.GetValueOrDefault(a.steamID, -1),
                sm.playerInventorySpot3.GetValueOrDefault(a.steamID, -1),
            };
            if (spots.All(s => s == -1)) yield break;

            int level = JoinTracker.LevelSerial;
            foreach (var item in Object.FindObjectsByType<ItemEquippable>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                yield return () => Drop(item, a, spots, e, level);
        }

        private static void Drop(ItemEquippable item, PlayerAvatar a, int[] spots, JoinEntry e, int level)
        {
            if (item == null || a == null || item.currentState != ItemEquippable.ItemState.Equipped || item.ownerPlayerId <= 0) return;
            // Owner still here (anyone's, the rejoiner's new avatar included): a normal equipped item.
            var ownerView = PhotonView.Find(item.ownerPlayerId);
            if (ownerView != null && ownerView.GetComponent<PlayerAvatar>() != null) return;
            var attrs = item.GetComponent<ItemAttributes>();
            if (attrs == null || string.IsNullOrEmpty(attrs.instanceName)) return;
            int spot = Array.IndexOf(spots, attrs.instanceName.GetHashCode()); // the hash PlayerInventoryUpdate stores
            if (spot < 0) return;
            var pv = item.photonView;
            var pgo = item.GetComponent<PhysGrabObject>();
            var host = PlayerAvatar.instance;
            if (pv == null || pv.ViewID == 0 || pgo == null || host == null || host.photonView == null || host.photonView.ViewID == 0) return;
            if (!e.Once($"RJI:{level}:{pv.ViewID}")) return;

            // As RPC_CompleteUnequip: the slot is free (the rejoiner fills it again when they equip it).
            StatsManager.instance.PlayerInventoryUpdate(a.steamID, "", spot);

            // As ForceUnequip: no forced re-grab when the unequip animation ends (AnimateUnequip arms forceGrabTimer
            // otherwise, and the owner id below is the host's), and the master keeps it at the drop point for 0.1 s.
            var vision = a.PlayerVisionTarget != null ? a.PlayerVisionTarget.VisionTransform : null;
            Vector3 pos = (vision != null ? vision.position : a.transform.position + Vector3.up) + Random.insideUnitSphere * 0.2f;
            item.isForceUnequipping = true;
            item.teleportPosition = pos;
            item.teleportPositionForcedTimer = 0.1f;
            pgo.Teleport(pos, Quaternion.identity);
            var rb = item.GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = false;

            // RPC_UpdateItemState(int, int, int): MasterAndOwnerOnlyRPC against the avatar named by ownerId, which must
            // exist on every receiver: the leaver's is gone, so the host's avatar stands in. State 3 (Unequipping), spot
            // -1: no inventory spot anywhere; the item turns Idle on the next Update. A world correction everybody needs
            // (the item is Equipped for them too), not a catch-up: sent like the game's RpcTarget.All (:426), but per
            // player, others first.
            int owner = host.photonView.ViewID;
            foreach (var p in PhotonNetwork.PlayerListOthers) Net.Rpc(pv, "RPC_UpdateItemState", p, 3, -1, owner);
            // Outside Net.* (it refuses the local player): a targeted RPC to ourselves runs at once and sends nothing.
            pv.RPC("RPC_UpdateItemState", PhotonNetwork.LocalPlayer, 3, -1, owner);
            Log.Info($"{e.Name} rejoined; dropped their stranded {item.name} (spot {spot + 1}) next to them");
        }
    }
}
