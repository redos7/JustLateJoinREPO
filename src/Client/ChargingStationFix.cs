using System;
using System.Collections;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // Audit 24/28: ChargingStation.Start builds the crystal list once, from the local itemsPurchased["Item Power Crystal"]
    // and runStats chargingStationChargeTotal, and Object.Destroys every crystal above that; nothing re-creates them.
    // On a late join the start room comes from the room cache, so Start runs on the RunStartStats defaults (1 crystal,
    // ~10 % bar) before the host's stats (E1) arrive. Defer Start until they are in; the component stays disabled
    // meanwhile (Update uses the material Start creates; the class has no OnEnable/OnDisable). RPCs that reach the
    // station first (Start/StopCharge, SegmentChanged, CrystalBroken) only touch timers, chargeInt and local stats
    // (replaced by the sync) and the still empty crystal list.
    // Accepted side effect: no "Enjoy the ride" truck text for a deferred joiner (MissionText).
    // Audit [15]: the wait is ClientState.StatsWait (30 s on a LateJoin host, 3 s on a host that never pushes the stats).
    [ClientFix]
    [HarmonyPatch(typeof(ChargingStation), "Start")]
    internal static class ChargingStationDeferStart
    {
        private static ChargingStation _releasing;

        [HarmonyPrefix]
        private static bool Prefix(ChargingStation __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            bool deferred = false;
            try
            {
                if (__instance == null || __instance == _releasing) return true;
                if (Net.IsHost || PhotonNetwork.IsMasterClient || !ClientState.MaybeLate || ClientState.StatsReceived) return true;
                __instance.StartCoroutine(Release(__instance)); // coroutines keep running on a disabled component
                deferred = true;
                __instance.enabled = false;
                Log.Debug("client: charging station setup waits for the host's stats");
                return false;
            }
            catch (Exception e)
            {
                Log.Debug("client: charging station defer failed: " + e.Message);
                return !deferred; // Release already owns Start: never run it twice
            }
        }

        private static IEnumerator Release(ChargingStation cs)
        {
            float since = Time.realtimeSinceStartup;
            while (cs != null && ClientState.MaybeLate && !ClientState.StatsReceived && Time.realtimeSinceStartup < since + ClientState.StatsWait)
                yield return new WaitForSeconds(0.2f);
            if (cs == null) yield break;
            _releasing = cs;
            try { cs.Start(); }
            catch (Exception e) { Log.Debug("client: deferred charging station setup failed: " + e.Message); }
            finally
            {
                _releasing = null;
                cs.enabled = true;
            }
        }
    }
}
