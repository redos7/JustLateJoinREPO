using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // P13: a non-master whose RunManager.cosmeticWorldObjectCooldown (max(60, 60*loops) s from its own
    // GameDirectorStart) is still running when the result screen sees an extracted cosmetic is force-disconnected
    // (ResultScreenUI). Vanilla never hits it; a late joiner does. Keep the ExtractRPC away from such players
    // (they do not get that token) and send it to everyone else exactly as vanilla's RpcTarget.All would.
    [HarmonyPatch(typeof(CosmeticWorldObject), nameof(CosmeticWorldObject.Extract))]
    internal static class CosmeticExtractLateGuard
    {
        // The joiner's cooldown runs on scaled, frame-capped time while it loads, so allow generous slack.
        private const float Margin = 15f;

        [HarmonyPrefix]
        private static bool Prefix(CosmeticWorldObject __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            List<Player> skip;
            float cooldown;
            try
            {
                if (!Net.IsHost || __instance == null || __instance.photonView == null || ValuableDirector.instance == null) return true;
                cooldown = Mathf.Max(60f, 60f * ValuableDirector.instance.CosmeticWorldObjectLevelLoopsClampedGet());
                float now = Time.realtimeSinceStartup;
                skip = null;
                foreach (var p in PhotonNetwork.PlayerListOthers)
                {
                    bool recent = JoinTracker.Get(p) != null // still loading: its cooldown starts later
                        || (JoinTracker.LateArrivalTime(p.ActorNumber, out float t) && now - t < cooldown + Margin);
                    if (recent) (skip ??= new List<Player>()).Add(p);
                }
                if (skip == null) return true; // no recent late arrivals: exact vanilla
            }
            catch (Exception e)
            {
                Log.Warn("cosmetic extract guard: " + e.Message);
                return true;
            }

            try
            {
                var pv = __instance.photonView;
                foreach (var p in PhotonNetwork.PlayerListOthers)
                {
                    if (skip.Contains(p)) continue;
                    Net.Rpc(pv, "ExtractRPC", p);
                }
                // Targeted at the local player PUN executes immediately, like the local half of RpcTarget.All.
                pv.RPC("ExtractRPC", PhotonNetwork.LocalPlayer);
                foreach (var p in skip) Log.Info($"cosmetic box extracted: not giving it to {p.NickName}, who joined less than {cooldown + Margin:0}s ago (the game would disconnect them)");
            }
            catch (Exception e)
            {
                Log.Warn("cosmetic extract per-player send failed: " + e.Message);
            }
            try { __instance.physGrabObject.DestroyPhysGrabObject(); }
            catch (Exception e) { Log.Warn("cosmetic extract destroy failed: " + e.Message); }
            return false;
        }
    }
}
