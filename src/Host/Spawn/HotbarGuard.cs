using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // Vanilla half of P12 (Client/PlayerFixes.cs InventorySpotReRegister is the modded half). A client registers its three
    // hotbar slots one frame after InventorySpot.Start, and only if the level is not a menu level by then
    // (acs/InventorySpot.cs:61-68, the only caller of Inventory.InventorySpotAddAtIndex). A late joiner still has the
    // lobby menu as levelCurrent until the cached UpdateLevelRPC is dispatched, and that sits behind every earlier
    // player's persistent Voice instantiate in the room cache, under the 4 ms per-frame dispatch budget
    // (acs/LevelGenerator.cs:442). In a busy room the joiner can lose that race, and nothing registers the slots later.
    // With an unregistered slot the slot key still asks the master to equip the held item (RPC_RequestEquip), the master
    // answers RPC_UpdateItemState(2) to everyone, and on the joiner the item becomes Equipped with equippedSpot null
    // (acs/ItemEquippable.cs:234-289): hidden, the slot never counts as occupied (acs/InventorySpot.cs:176-191), so the key
    // can never take it out again, and death does not drop it (Inventory.ForceUnequip skips null slots).
    //
    // The old guard refused every hotbar request from such a joiner for the whole level, which also took the hotbar from
    // every joiner that DID win the race (most of them in a room this mod hosts, since the per-level cache wipe keeps the
    // cache short). Now the host finds out which case it is from what the joiner's own game sends, and acts only on proof:
    //  - Registered (proof): the joiner sends RPC_StartUnequip for its own item (only InventorySpot.HandleInput on an
    //    OCCUPIED slot calls RequestUnequip, acs/InventorySpot.cs:182-185), or a forced RPC_CompleteUnequip (death drop,
    //    Inventory.ForceUnequip iterates registered, occupied slots only). From then on: vanilla.
    //  - Not registered (proof): the joiner asks to equip into slot N while the host has another of its items Equipped in
    //    slot N for more than a second. A registered client sees that slot occupied and sends an unequip instead
    //    (acs/InventorySpot.cs:182-189). The host then gives every hidden item back (RPC_StartUnequip to the joiner: its own
    //    PerformUnequip puts the item in front of it and completes through the master as a normal unequip,
    //    acs/ItemEquippable.cs:339-370) and answers no more equip requests from them in this level (item stays in hand).
    //  - Unknown (no proof yet): requests are answered as in vanilla.
    // So a joiner whose slots work has a normal hotbar; one whose slots failed loses at most the item(s) it stored before
    // the second press, and gets them back on that press (or with the next level, as in vanilla). Cfg.HotbarGuard.
    internal static class HotbarGuard
    {
        private enum SlotState { Unknown, Registered, Unregistered }

        private static readonly Dictionary<int, SlotState> States = new Dictionary<int, SlotState>();
        /// <summary>Item view id -> realtime the host passed its equip request (from an Unknown joiner).</summary>
        private static readonly Dictionary<int, float> EquippedAt = new Dictionary<int, float>();
        private static readonly HashSet<int> Told = new HashSet<int>();
        /// <summary>Seconds an item must have been Equipped before a second request for its slot counts as proof (latency, 0.2 s cooldown).</summary>
        private const float ProofAfterSeconds = 1f;

        static HotbarGuard()
        {
            JoinTracker.NewLevel += () =>
            {
                States.Clear();
                EquippedAt.Clear();
                Told.Clear();
            };
        }

        private static bool Active => Net.IsHost && Cfg.HotbarGuard != null && Cfg.HotbarGuard.Value;

        /// <summary>Joiner without the mod whose scene for THIS level started from the menu (the only ones that can miss the registration).</summary>
        private static bool Concerned(Player p)
        {
            if (p == null || p.IsLocal) return false;
            // One carried into the next level (and everyone from then on) starts its scene with the right level id.
            if (!JoinTracker.ArrivedFromMenu(p.ActorNumber)) return false;
            var e = JoinTracker.Get(p.ActorNumber);
            return !(ModChannel.ModdedActors.Contains(p.ActorNumber) || (e != null && e.Modded));
        }

        private static SlotState StateOf(int actor) => States.TryGetValue(actor, out var s) ? s : SlotState.Unknown;

        private static Player OwnerOfGrabber(int grabberViewId)
        {
            var pv = grabberViewId > 0 ? PhotonView.Find(grabberViewId) : null;
            return pv != null ? pv.Owner : null;
        }

        /// <summary>Proof that the joiner's slots registered (see the class comment).</summary>
        internal static void ProveRegistered(Player p, string how)
        {
            if (p == null || !Concerned(p) || StateOf(p.ActorNumber) == SlotState.Registered) return;
            var was = StateOf(p.ActorNumber);
            States[p.ActorNumber] = SlotState.Registered;
            Log.Info($"hotbar: {p.NickName}'s hotbar slots work ({how}){(was == SlotState.Unregistered ? "; their hotbar requests are answered again" : "")}");
        }

        private static bool OldEquipInSlot(int grabberViewId, int spotIndex, ItemEquippable except, float now)
        {
            foreach (var item in Object.FindObjectsByType<ItemEquippable>(FindObjectsSortMode.None))
            {
                if (item == null || item == except || item.photonView == null) continue;
                if (item.currentState != ItemEquippable.ItemState.Equipped || item.ownerPlayerId != grabberViewId || item.inventorySpotIndex != spotIndex) continue;
                // Unknown equip time = equipped before we watched (another level's restore): old enough.
                if (EquippedAt.TryGetValue(item.photonView.ViewID, out float at) && now - at < ProofAfterSeconds) continue;
                return true;
            }
            return false;
        }

        /// <summary>Gives every item this joiner has Equipped back into its hands (its own game runs the unequip).</summary>
        private static int Rescue(Player p, int grabberViewId)
        {
            int sent = 0;
            foreach (var item in Object.FindObjectsByType<ItemEquippable>(FindObjectsSortMode.None))
            {
                if (item == null || item.photonView == null) continue;
                if (item.currentState != ItemEquippable.ItemState.Equipped || item.ownerPlayerId != grabberViewId) continue;
                // RPC_StartUnequip has no sender check; the joiner runs PerformUnequip when the id is its own grabber.
                if (Net.Rpc(item.photonView, "RPC_StartUnequip", p, grabberViewId)) sent++;
            }
            return sent;
        }

        [HarmonyPatch(typeof(ItemEquippable), "RPC_RequestEquip")]
        internal static class RequestEquip
        {
            // No [HarmonyWrapSafe] on an acting prefix (docs/DESIGN.md): its own try/catch fails open instead.
            [HarmonyPrefix]
            private static bool Prefix(ItemEquippable __instance, bool __runOriginal, int spotIndex, int physGrabberPhotonViewID, PhotonMessageInfo _info)
            {
                if (!__runOriginal) return false;
                try
                {
                    if (!Active) return true;
                    var sender = _info.Sender;
                    if (sender == null || sender.IsLocal) return true; // the master's own equips (acs/PunManager.cs:305) pass
                    if (!Concerned(sender)) return true;
                    var owner = OwnerOfGrabber(physGrabberPhotonViewID);
                    if (owner == null || owner.ActorNumber != sender.ActorNumber) return true; // vanilla rejects it anyway

                    switch (StateOf(sender.ActorNumber))
                    {
                        case SlotState.Registered:
                            return true;
                        case SlotState.Unregistered:
                            if (Told.Add(sender.ActorNumber))
                                Log.Info($"hotbar: not answering {sender.NickName}'s hotbar requests until the next level (their slots did not register on the late join)");
                            return false;
                    }

                    float now = Time.realtimeSinceStartup;
                    if (OldEquipInSlot(physGrabberPhotonViewID, spotIndex, __instance, now))
                    {
                        States[sender.ActorNumber] = SlotState.Unregistered;
                        Told.Add(sender.ActorNumber);
                        int back = Rescue(sender, physGrabberPhotonViewID);
                        Log.Info($"hotbar: {sender.NickName} asked to store an item in slot {spotIndex + 1}, which already holds one of theirs: "
                                 + $"their slots did not register on the late join. Gave {back} stored item(s) back; their hotbar requests "
                                 + "are not answered until the next level (the item stays in their hand)");
                        return false;
                    }

                    if (__instance != null && __instance.photonView != null && __instance.currentState == ItemEquippable.ItemState.Idle)
                    {
                        EquippedAt[__instance.photonView.ViewID] = now;
                        Log.Debug($"hotbar: answering {sender.NickName}'s equip into slot {spotIndex + 1} (slots not proven either way yet)");
                    }
                    return true;
                }
                catch (System.Exception ex)
                {
                    Log.Debug("hotbar guard failed: " + ex.GetBaseException().Message);
                    return true; // vanilla behaviour
                }
            }
        }

        // Only an occupied, registered slot sends this (acs/InventorySpot.cs:182-185); RpcTarget.All, so the host runs it too.
        // The host's own rescue targets the joiner only and never runs here.
        [HarmonyPatch(typeof(ItemEquippable), "RPC_StartUnequip")]
        internal static class StartUnequip
        {
            [HarmonyPostfix]
            [HarmonyWrapSafe]
            private static void Postfix(int requestingPlayerId)
            {
                if (!Active) return;
                var owner = OwnerOfGrabber(requestingPlayerId);
                if (owner != null && !owner.IsLocal) ProveRegistered(owner, "they took an item out of a slot");
            }
        }

        // A forced unequip comes from Inventory.ForceUnequip on death, which walks registered, occupied slots only.
        [HarmonyPatch(typeof(ItemEquippable), "RPC_CompleteUnequip")]
        internal static class CompleteUnequip
        {
            [HarmonyPostfix]
            [HarmonyWrapSafe]
            private static void Postfix(bool isForceUnequip, PhotonMessageInfo _info)
            {
                if (!Active || !isForceUnequip || _info.Sender == null || _info.Sender.IsLocal) return;
                ProveRegistered(_info.Sender, "their death dropped a stored item");
            }
        }
    }
}
