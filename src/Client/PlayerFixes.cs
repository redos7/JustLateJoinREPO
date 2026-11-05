using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // P5: WorldSpaceUIParent.PlayerName copies playerName into the tag once, at the avatar's LateStart. When the
    // owner's AddToStatsManagerRPC lands later, the tag stays empty. Fill an empty tag once the name is known.
    // Only ever writes into an empty tag, so it is inert in the normal flow (host included).
    [ClientFix]
    [HarmonyPatch(typeof(WorldSpaceUIPlayerName), "Update")]
    internal static class NameTagLateFill
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(WorldSpaceUIPlayerName __instance)
        {
            if (__instance == null || __instance.text == null) return;
            var avatar = __instance.playerAvatar;
            if (avatar == null || string.IsNullOrEmpty(avatar.playerName)) return;
            if (!string.IsNullOrEmpty(__instance.text.text)) return;
            __instance.text.text = avatar.playerName;
        }
    }

    // P10: PhysGrabber.LateStart reads the grab upgrades ~0.4 s after Start and its stats wait exits at once because
    // statsSynced is already true on a fresh joiner (ResetAllStats). On a late join, hold it until the host's full
    // ReceiveSyncData has arrived. Fixes+ GrabberLateStartPatch also wraps this enumerator (waits for a steamID);
    // the two wrappers just nest, so no deferral.
    // Audit 3: the read ADDS the levels, so an upgrade delta whose RightAway already raised the live value before the
    // read (a SharedUpgradesPlus share, TesterUpgradeCommandRPC) counts twice. Afterwards, set the values from the base
    // captured at Start plus the levels; when nothing landed early that is exactly what vanilla computed.
    // Audit [15]: the wait is ClientState.StatsWait (30 s on a LateJoin host, 3 s on a host that never pushes the stats).
    [ClientFix]
    [HarmonyPatch(typeof(PhysGrabber), "LateStart")]
    internal static class GrabberWaitForStats
    {
        [HarmonyPostfix]
        private static void Postfix(PhysGrabber __instance, ref IEnumerator __result)
        {
            try
            {
                if (__result == null || __instance == null || Net.IsHost || !ClientState.MaybeLate) return;
                __result = Wait(__instance, __result, __instance.grabStrength, __instance.throwStrength, __instance.grabRange);
            }
            catch (Exception e) { Log.Debug("client: grabber wait setup failed: " + e.Message); }
        }

        private static IEnumerator Wait(PhysGrabber g, IEnumerator original, float strengthBase, float throwBase, float rangeBase)
        {
            float since = Time.realtimeSinceStartup;
            while (ClientState.MaybeLate && !ClientState.StatsReceived && Time.realtimeSinceStartup < since + ClientState.StatsWait)
                yield return new WaitForSeconds(0.2f);
            while (original.MoveNext()) yield return original.Current;
            try { Settle(g, strengthBase, throwBase, rangeBase); }
            catch (Exception e) { Log.Debug("client: grabber upgrade check failed: " + e.Message); }
        }

        private static void Settle(PhysGrabber g, float strengthBase, float throwBase, float rangeBase)
        {
            if (g == null || g.playerAvatar == null || !ClientState.MaybeLate || SemiFunc.MenuLevel()) return;
            var sm = StatsManager.instance;
            string key = SemiFunc.PlayerGetSteamID(g.playerAvatar);
            if (sm == null || string.IsNullOrEmpty(key)) return;
            float strength = strengthBase + (float)sm.playerUpgradeStrength.GetValueOrDefault(key, 0) * 0.2f;
            float throwStrength = throwBase + (float)sm.playerUpgradeThrow.GetValueOrDefault(key, 0) * 0.3f;
            float range = rangeBase + (float)sm.playerUpgradeRange.GetValueOrDefault(key, 0) * 1f;
            // Only whole upgrade steps (what a doubled level leaves); another mod's own change is left alone.
            bool fixStrength = UpgradeSteps.Whole(strength - g.grabStrength, 0.2f);
            bool fixThrow = UpgradeSteps.Whole(throwStrength - g.throwStrength, 0.3f);
            bool fixRange = UpgradeSteps.Whole(range - g.grabRange, 1f);
            if (!fixStrength && !fixThrow && !fixRange) return;
            Log.Info($"client: grab upgrades of {g.playerAvatar.playerName} were counted twice (strength {g.grabStrength} -> {strength}, throw {g.throwStrength} -> {throwStrength}, range {g.grabRange} -> {range}); fixed");
            if (fixStrength) g.grabStrength = strength;
            if (fixThrow) g.throwStrength = throwStrength;
            if (fixRange) g.grabRange = range;
        }
    }

    [ClientFix]
    [HarmonyPatch(typeof(PunManager), nameof(PunManager.ReceiveSyncData))]
    internal static class StatsReceivedFlag
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(bool finalChunk, PhotonMessageInfo _info)
        {
            if (!finalChunk || Net.IsHost) return;
            // Same acceptance rule as the method's own MasterOnlyRPC check.
            if (_info.Sender != null && _info.Sender == PhotonNetwork.MasterClient) ClientState.OnStatsSynced();
        }
    }

    // P12: Inventory.LateStart reads playerController.playerAvatarScript one frame after Start. If that is null the
    // coroutine throws and physGrabber/playerAvatar stay unset (used by ForceUnequip on death). Run the original
    // guarded, then link the live local avatar if the original failed (or, on a late join, left the fields empty).
    [ClientFix]
    [HarmonyPatch(typeof(Inventory), "LateStart")]
    internal static class InventoryRelink
    {
        private const float MaxWait = 120f;

        [HarmonyPostfix]
        private static void Postfix(Inventory __instance, ref IEnumerator __result)
        {
            try
            {
                if (__result == null || __instance == null) return;
                __result = Run(__instance, __result);
            }
            catch (Exception e) { Log.Debug("client: inventory relink setup failed: " + e.Message); }
        }

        private static IEnumerator Run(Inventory inv, IEnumerator original)
        {
            bool threw = false;
            while (true)
            {
                object cur;
                try
                {
                    if (!original.MoveNext()) break;
                    cur = original.Current;
                }
                catch (Exception ex)
                {
                    Log.Debug("client: Inventory.LateStart threw: " + ex.Message);
                    threw = true;
                    break;
                }
                yield return cur;
            }

            if (inv == null || (inv.physGrabber != null && inv.playerAvatar != null)) yield break;
            if (!threw && !ClientState.MaybeLate) yield break;

            float until = Time.realtimeSinceStartup + MaxWait;
            while (inv != null && Time.realtimeSinceStartup < until)
            {
                var pc = inv.playerController != null ? inv.playerController : inv.GetComponent<PlayerController>();
                var avatar = pc != null ? pc.playerAvatarScript : null;
                if (avatar != null && avatar.physGrabber != null)
                {
                    inv.playerController = pc;
                    inv.physGrabber = avatar.physGrabber;
                    inv.playerAvatar = avatar;
                    Log.Info("client: linked the inventory to the local player late");
                    yield break;
                }
                yield return new WaitForSeconds(0.25f);
            }
        }
    }

    // P12: InventorySpot.LateStart registers the hotbar slot one frame after Start, but skips it while MenuLevel()
    // is true. On a late join levelCurrent is still the menu level at that point (the cached UpdateLevelRPC is
    // dispatched after Start), so the slots are never registered and the hotbar cannot draw or holster.
    // Retry the vanilla registration once the level is known. Late joins only.
    [ClientFix]
    [HarmonyPatch(typeof(InventorySpot), "LateStart")]
    internal static class InventorySpotReRegister
    {
        private const float MaxWait = 120f;

        [HarmonyPostfix]
        private static void Postfix(InventorySpot __instance, ref IEnumerator __result)
        {
            try
            {
                if (__result == null || __instance == null || Net.IsHost || !ClientState.MaybeLate) return;
                __result = Run(__instance, __result);
            }
            catch (Exception e) { Log.Debug("client: slot re-register setup failed: " + e.Message); }
        }

        private static IEnumerator Run(InventorySpot spot, IEnumerator original)
        {
            while (true)
            {
                object cur;
                try
                {
                    if (!original.MoveNext()) break;
                    cur = original.Current;
                }
                catch (Exception e)
                {
                    Log.Debug("client: InventorySpot.LateStart threw: " + e.Message);
                    break;
                }
                yield return cur;
            }

            float until = Time.realtimeSinceStartup + MaxWait;
            while (spot != null && ClientState.MaybeLate && Time.realtimeSinceStartup < until)
            {
                bool done;
                try { done = TryRegister(spot); }
                catch (Exception e) { Log.Debug("client: slot re-register failed: " + e.Message); done = true; }
                if (done) yield break;
                yield return new WaitForSeconds(0.5f);
            }
        }

        // True when nothing is left to do.
        private static bool TryRegister(InventorySpot spot)
        {
            var inv = Inventory.instance;
            if (inv == null || RunManager.instance == null) return false;
            if (SemiFunc.MenuLevel() || SemiFunc.RunIsLobbyMenu() || SemiFunc.RunIsArena()) return false;
            var spots = inv.inventorySpots;
            int idx = spot.inventorySpotIndex;
            if (spots == null || idx < 0 || idx >= spots.Count) return true;
            var holder = spots[idx];
            if (holder == spot) return true;
            if (holder != null) return true; // another live slot owns this index
            inv.InventorySpotAddAtIndex(spot, idx);
            Log.Info($"client: registered hotbar slot {idx + 1} that the late join skipped");
            return true;
        }
    }
}
