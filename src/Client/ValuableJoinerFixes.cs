using System;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Steps;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // Client side of Host/Steps/Objects/ValuableItemSyncSteps: valuable and item state that a late joiner cannot get from
    // a vanilla RPC without an explosion. Every fix acts only while this machine joined late (ClientState.MaybeLate).
    internal static class ValuableJoinerFixes
    {
        // The NetworkConnect.Start postfix below runs on every connect; registering again only replaces the handler.
        internal static void Init() => ModChannel.Register(ValuableItemSync.WreckedVehicles, OnWreckedVehicles);

        // [7] The host's vehicles at their last destruction stage. Its catch-up stops one stage below (that RPC explodes on
        // the receiver). SetDestructionStateLocal (acs/ItemVehicle.cs:6435-6512) is the game's own explosion-free path, also
        // used at spawn: other stages' meshes off, grab handle and valuable box hidden, lights off, isFullyDestroyed set.
        private static void OnWreckedVehicles(object payload)
        {
            if (!ClientState.MaybeLate || !(payload is int[] ids)) return;
            int set = 0;
            foreach (int id in ids)
            {
                var pv = PhotonView.Find(id);
                var v = pv != null ? pv.GetComponent<ItemVehicle>() : null;
                if (v == null || v.destructionStates == null || v.destructionStates.Length == 0) continue;
                int last = v.destructionStates.Length - 1;
                if (v.currentDestructionStateIndex == last) continue;
                try
                {
                    v.SetDestructionStateLocal(last);
                    set++;
                }
                catch (Exception e) { Log.Debug($"client: wreck state for {v.name} failed: {e.Message}"); }
            }
            if (set > 0) Log.Info($"client: set {set} vehicle(s) to the host's wrecked state");
        }
    }


    // [4] A blender that popped before we joined: Pop hid the cap, cap collider and money soup on every client
    // (acs/BlenderValuable.cs:319-337), and the Active branch of Update hid the money (:231-233) and shrank the bottom
    // money (:208-214). The host sends IdleEmpty/ActiveEmpty; an empty state arriving here with the cap still on means we
    // missed the Pop. In a normal game Pop always comes first, so this finds the cap gone. Item 13: behind a held loading
    // screen the host may send Pop first (Host/Steps/Objects/BlenderPopStep), which hides the cap but not the money, so the
    // money still showing also means we missed the Active phase.
    [ClientFix]
    [HarmonyPatch(typeof(BlenderValuable), nameof(BlenderValuable.SetStateRPC))]
    internal static class ValuableJoinerBlenderEmpty
    {
        private static readonly Vector3 EmptyMoneyScale = new Vector3(0.7f, 0.2f, 0.7f); // targetMoneyScale (:94)

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(BlenderValuable __instance, BlenderValuable.States state, PhotonMessageInfo _info)
        {
            if (__instance == null || PhotonNetwork.IsMasterClient || !ClientState.MaybeLate) return;
            if (state != BlenderValuable.States.IdleEmpty && state != BlenderValuable.States.ActiveEmpty) return;
            if (!SemiFunc.MasterOnlyRPC(_info) || __instance.cap == null) return;
            bool moneyOn = __instance.money != null && __instance.money.gameObject.activeSelf;
            if (!__instance.cap.gameObject.activeSelf && !moneyOn) return;
            __instance.cap.gameObject.SetActive(false);
            if (__instance.capCollider != null) __instance.capCollider.SetActive(false);
            if (__instance.billSoup != null) __instance.billSoup.gameObject.SetActive(false);
            if (__instance.money != null) __instance.money.gameObject.SetActive(false);
            if (__instance.moneyBot != null) __instance.moneyBot.localScale = EmptyMoneyScale;
            Log.Debug($"client: {__instance.name} shows the host's popped (empty) state");
        }
    }

    // [28] A dynamite stick spawned before we joined: the master set its fuse speed in Awake and sent it once, unbuffered
    // (acs/EnemyBangFuse.cs:85-89, ValuableDesertExplosiveTowerDynamite.cs:16-35). At speed 0 the lerp (:128-131) becomes
    // +Infinity on the first frame and the fuse jumps to its end pose. Until the host's catch-up sends the real speed,
    // burn at the middle of the game's own range. The explosion stays the master's.
    [ClientFix]
    [HarmonyPatch(typeof(EnemyBangFuse), "Update")]
    internal static class ValuableJoinerFuseSpeed
    {
        private const float DefaultSpeed = 12.5f; // Random.Range(10f, 15f)

        [HarmonyPrefix]
        private static void Prefix(EnemyBangFuse __instance, bool __runOriginal)
        {
            if (!__runOriginal) return;
            try
            {
                if (__instance == null || !__instance.standalone || __instance.standaloneFuseSpeed > 0f) return;
                if (PhotonNetwork.IsMasterClient || !SemiFunc.IsMultiplayer() || !ClientState.MaybeLate) return;
                __instance.standaloneFuseSpeed = DefaultSpeed;
                if (float.IsNaN(__instance.standaloneFuseLerp) || float.IsInfinity(__instance.standaloneFuseLerp)) __instance.standaloneFuseLerp = 0f;
            }
            catch (Exception e) { Log.Debug("client: fuse speed fix failed: " + e.Message); }
        }
    }
}
