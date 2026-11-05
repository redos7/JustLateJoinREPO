using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Shared bookkeeping for the GimmickSync steps (audit sync gaps [0] [10] [13] [15] [19] [26] [27] [34] [40] [41] [42]).
    internal static class GimmickSync
    {
        /// <summary>
        /// Mod channel kind for gimmick state that no vanilla RPC can set silently (Client/GimmickJoinerFixes). Outside the
        /// ModChannel.Kind list on purpose (this group may not edit Core); the integrator can move it there.
        /// </summary>
        internal const ModChannel.Kind ChannelKind = ModChannel.Kind.Gimmicks;
        /// <summary>Payload: { Sub, level name, int[] view ids, int[] values }.</summary>
        internal const byte SubClownCounts = 1;
        /// <summary>Payload: { Sub, level name, int[] view ids }.</summary>
        internal const byte SubBrooms = 2;

        // [0] (the clown warning count) lives in ClownFanout (item 11).

        // Kept as the steps' common entry point. The steps call it when CatchUpRunner builds them, before any join.
        internal static void Init() { }

        /// <summary>
        /// A host broadcast at realtime <paramref name="t"/> was handled by the joiner's generated level. One that only
        /// passed JoinTracker.SeenLive may have been dispatched with the joiner's cache, before the object's Start: these
        /// receivers then throw on fields Start sets (or Start resets them). Use only for replays that are idempotent.
        /// </summary>
        internal static bool ReachedGenerated(JoinEntry e, float t)
        {
            float g = WorldExtractionClock.GeneratedAt(e);
            return t >= 0f && g >= 0f && t >= g && JoinTracker.SeenLive(e, t);
        }

        internal static string LevelName()
        {
            var rm = RunManager.instance;
            return rm != null && rm.levelCurrent != null ? rm.levelCurrent.name : "";
        }
    }

    // [10]: when the host's trap was set off (both RPCs only set trapStart; the subclass Update activates it).
    [HarmonyPatch(typeof(Trap), nameof(Trap.TrapStartRPC))]
    internal static class GimmickTrapStartClock
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(Trap __instance) => WorldClock.Mark(__instance, "trapStart");
    }

    [HarmonyPatch(typeof(Trap), nameof(Trap.TrapActivateSyncRPC))]
    internal static class GimmickTrapActivateSyncClock
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(Trap __instance) => WorldClock.Mark(__instance, "trapStart");
    }

    // Item 2: when the host's wizard broom left its box. TrapActivate is the only place (it is the prefab's onBreakHeavy
    // listener, acs/WizardBroomValuable.cs:221-235) and the "trapStart" clock never fires for brooms.
    [HarmonyPatch(typeof(WizardBroomValuable), nameof(WizardBroomValuable.TrapActivate))]
    internal static class GimmickBroomTriggerClock
    {
        [HarmonyPrefix]
        private static void Prefix(WizardBroomValuable __instance, out bool __state)
        {
            __state = false;
            try { __state = __instance != null && Net.IsHost && !__instance.trapTriggered; }
            catch (Exception e) { Log.Debug("[10] broom trigger check failed: " + e.Message); }
        }

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(WizardBroomValuable __instance, bool __state)
        {
            if (__state && __instance != null && __instance.trapTriggered) WorldClock.Mark(__instance, "broomTrigger");
        }
    }

    // [19]: WakeUpRPC is the only thing that lights the shop power switch on clients (acs/ShopKeeper.cs:7005-7020).
    [HarmonyPatch(typeof(ShopKeeper), "WakeUpRPC")]
    internal static class GimmickShopKeeperWakeClock
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ShopKeeper __instance) => WorldClock.Mark(__instance, "wake");
    }

    // [26]: the radio's damage smoke and current clip come from the last PlayNewClipRPC (acs/ShopRadio.cs:185-200).
    [HarmonyPatch(typeof(ShopRadio), "PlayNewClipRPC")]
    internal static class GimmickShopRadioClipClock
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ShopRadio __instance) => WorldClock.Mark(__instance, "clip");
    }

    // [40]: the start of an animatronic show (acs/AnimatronicScene.cs:449-466).
    [HarmonyPatch(typeof(AnimatronicScene), "ActivateRPC")]
    internal static class GimmickAnimatronicActivateClock
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(AnimatronicScene __instance) => WorldClock.Mark(__instance, "activate");
    }

    // [15]: a staff/wand projectile that ends through DestroyRPC (an area hit or the 20 m AutoDestroy) is only
    // Object.Destroy'd (acs/SlowProjectile.cs:515-561); its cached 202 stayed in the room cache and re-created it on every
    // later joiner, frozen, glowing, looping and with a live hurt collider. Only the master sends DestroyRPC, and it owns
    // the projectile, so here the host removes the 202 and the view's buffered RPCs exactly as PhotonNetwork.Destroy would
    // (ServerCleanInstantiateAndDestroy + OpCleanRpcBuffer, pun PhotonNetwork.cs:3110-3175, same as ChildDestroyLog does
    // for W4 roots), without its 204: everyone in the room still gets the live DestroyRPC, a joiner still loading gets
    // the cached 202 first and that DestroyRPC right after it. ExplosionRPC already uses PhotonNetwork.Destroy.
    [HarmonyPatch(typeof(SlowProjectile), "DestroyLogic")]
    internal static class GimmickProjectileCacheClean
    {
        [HarmonyPrefix]
        private static void Prefix(SlowProjectile __instance, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost || PhotonNetwork.OfflineMode) return;
                if (__instance.destroyed) return; // DestroyLogic returns at once (:531-534)
                var pv = __instance.GetComponent<PhotonView>();
                if (pv == null || !pv.isRuntimeInstantiated || pv.InstantiationId <= 0 || pv.ViewID != pv.InstantiationId || !pv.IsMine) return;
                int inst = pv.InstantiationId;
                var opts = new RaiseEventOptions { CachingOption = EventCaching.RemoveFromRoomCache };
                PhotonNetwork.NetworkingClient.OpRaiseEvent(202, new Hashtable { { (byte)7, inst } }, opts, SendOptions.SendReliable);
                foreach (var v in __instance.GetComponentsInChildren<PhotonView>(true))
                {
                    if (v != null && v.ViewID != 0 && v.InstantiationId == inst) PhotonNetwork.OpCleanRpcBuffer(v);
                }
                Log.Debug($"[15] removed cache of ended projectile {inst} ({pv.name})");
            }
            catch (Exception e) { Log.Warn("[15] projectile cache clean failed: " + e.GetBaseException().Message); }
        }
    }

    // [42]: RewardCosmeticIntro builds the reward preview from interactingReward on every client (acs/CosmeticShopMachine.cs:
    // 416-430), which only RewardFetchMasterRPC sets (:1028-1039, All, unbuffered, sent at the fetch). A joiner that arrived
    // after the fetch would show cosmetic 0. This prefix runs before vanilla's UpdateStateRPC (All) on the same reliable
    // channel, so the pending joiners get the index (and the interacting player, which the Intro dereferences) first,
    // also those still loading. Both receivers only assign fields (the debug override is off outside the editor, :191-194).
    [HarmonyPatch(typeof(CosmeticShopMachine), "UpdateState")]
    internal static class GimmickCosmeticRewardBeforeIntro
    {
        [HarmonyPrefix]
        private static void Prefix(CosmeticShopMachine __instance, CosmeticShopMachine.State _state, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost) return;
                if (_state != CosmeticShopMachine.State.RewardCosmeticIntro || _state == __instance.stateCurrent) return;
                var ip = __instance.interactingPlayer;
                int ipView = ip != null && ip.photonView != null ? ip.photonView.ViewID : 0;
                int sent = 0;
                foreach (var e in JoinTracker.Entries)
                {
                    if (e == null) continue;
                    if (ipView != 0) Net.Rpc(__instance, "InteractingPlayerSetRPC", e.Player, ipView, (int)__instance.interactingRarity);
                    if (Net.Rpc(__instance, "RewardFetchMasterRPC", e.Player, __instance.interactingReward)) sent++;
                }
                if (sent > 0) Log.Debug($"[42] cosmetic reward {__instance.interactingReward} sent to {sent} pending joiner(s) before the intro");
            }
            catch (Exception e) { Log.Warn("[42] cosmetic reward send failed: " + e.GetBaseException().Message); }
        }
    }
}
