using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Client
{
    // Audit 3/29: PlayerController.LateStart reads stamina, extra jump and sprint speed once, at Generated + 0.2 s, and
    // ADDS stamina and speed to EnergyStart/SprintSpeed. On a late join (a) the host's stats can still be missing then,
    // and (b) an upgrade delta that landed first (a SharedUpgradesPlus share, TesterUpgradeCommandRPC) already raised
    // both the level and the live value (PunManager UpdateEnergy/SprintSpeedRightAway), so it counts twice. The original
    // runs as vanilla (it also sets the speed/gravity originals); once the host's full stats are in, the values are
    // moved to the base captured at Start plus the levels, the way the RightAway helpers move them. Only gaps of whole
    // upgrade steps are corrected, so another mod's own change to these fields is left alone. When nothing landed early
    // and the stats were in time, that is exactly what vanilla computed.
    // Audit [15]: the wait is ClientState.StatsWait (30 s on a LateJoin host, 3 s on a host that never pushes the stats).
    [ClientFix]
    [HarmonyPatch(typeof(PlayerController), "LateStart")]
    internal static class ControllerUpgradeRead
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerController __instance, ref IEnumerator __result)
        {
            try
            {
                if (__result == null || __instance == null || Net.IsHost || !ClientState.MaybeLate) return;
                __result = Run(__instance, __result, __instance.EnergyStart, __instance.SprintSpeedUpgrades);
            }
            catch (Exception e) { Log.Debug("client: controller upgrade read setup failed: " + e.Message); }
        }

        private static IEnumerator Run(PlayerController pc, IEnumerator original, float energyBase, float sprintUpgradesBase)
        {
            while (original.MoveNext()) yield return original.Current;
            // Audit 29 (review): wait after the original, not before, so the speed/gravity originals are set on time.
            bool waited = false;
            float since = Time.realtimeSinceStartup;
            while (ClientState.MaybeLate && !ClientState.StatsReceived && Time.realtimeSinceStartup < since + ClientState.StatsWait)
            {
                waited = true;
                yield return new WaitForSeconds(0.2f);
            }
            try { Settle(pc, energyBase, sprintUpgradesBase, waited); }
            catch (Exception e) { Log.Debug("client: controller upgrade check failed: " + e.Message); }
        }

        private static void Settle(PlayerController pc, float energyBase, float sprintUpgradesBase, bool waited)
        {
            if (pc == null || pc.playerAvatarScript == null || !ClientState.MaybeLate || SemiFunc.MenuLevel()) return;
            var sm = StatsManager.instance;
            string key = SemiFunc.PlayerGetSteamID(pc.playerAvatarScript);
            if (sm == null || string.IsNullOrEmpty(key)) return;
            float energyGap = energyBase + (float)sm.playerUpgradeStamina.GetValueOrDefault(key, 0) * 10f - pc.EnergyStart;
            float sprintGap = sprintUpgradesBase + (float)sm.playerUpgradeSpeed.GetValueOrDefault(key, 0) - pc.SprintSpeedUpgrades;
            int jump = sm.playerUpgradeExtraJump.GetValueOrDefault(key, 0);
            bool fixEnergy = UpgradeSteps.Whole(energyGap, 10f);
            bool fixSprint = UpgradeSteps.Whole(sprintGap, 1f);
            bool fixJump = waited && pc.JumpExtra != jump; // absolute read; only stale when it ran before the stats
            if (!fixEnergy && !fixSprint && !fixJump)
            {
                if (energyGap != 0f || sprintGap != 0f) Log.Debug($"client: stamina/sprint differ by a non-upgrade amount ({energyGap}, {sprintGap}); left alone");
                return;
            }
            Log.Info($"client: stamina/sprint upgrades {(waited ? "were read before the host's stats" : "were counted twice")} (energy {pc.EnergyStart} {energyGap:+0.##;-0.##;0}, sprint {pc.SprintSpeedUpgrades} {sprintGap:+0.##;-0.##;0}, jump {pc.JumpExtra} -> {jump}); fixed");
            if (fixEnergy)
            {
                pc.EnergyStart += energyGap;
                pc.EnergyCurrent = Mathf.Clamp(pc.EnergyCurrent + energyGap, 0f, pc.EnergyStart);
            }
            if (fixSprint)
            {
                // As UpdateSprintSpeedRightAway: a speed override recomputes SprintSpeed from the original.
                pc.SprintSpeed += sprintGap;
                pc.SprintSpeedUpgrades += sprintGap;
                pc.playerOriginalSprintSpeed += sprintGap;
            }
            if (fixJump) pc.JumpExtra = jump;
        }
    }

    internal static class UpgradeSteps
    {
        /// <summary>The gap is a non-zero whole number of upgrade steps (what a doubled or missed level leaves).</summary>
        internal static bool Whole(float gap, float step)
        {
            float k = gap / step;
            int r = Mathf.RoundToInt(k);
            return r != 0 && Mathf.Abs(k - r) < 0.01f;
        }
    }
}
