using System;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // X16: GumballValuable sizes playerInSight / previouslySeenList / hypnosisLines once in Awake. When PlayerList
    // grows past that, CheckForLeftPlayers -> UpdateHypnosisLinesList and ClientEffectsLoop index out of range every
    // frame. Grow the lists right before vanilla notices the new count (it runs on every machine).
    [HarmonyPatch(typeof(GumballValuable), "CheckForLeftPlayers")]
    internal static class GumballPlayerLists
    {
        [HarmonyPrefix]
        private static void Prefix(GumballValuable __instance)
        {
            try
            {
                if (__instance == null || !SemiFunc.IsMultiplayer()) return;
                if (!Net.IsHost && !(PhotonNetwork.InRoom && Cfg.ClientFixes.Value)) return;
                var players = SemiFunc.PlayerGetList();
                if (players == null) return;
                int want = players.Count;
                while (__instance.playerInSight.Count < want) __instance.playerInSight.Add(false);
                while (__instance.previouslySeenList.Count < want) __instance.previouslySeenList.Add(false);
                while (__instance.hypnosisLines.Count < want)
                {
                    var p = players[__instance.hypnosisLines.Count];
                    // Same as InstantiateHypnosisLines minus the camera parenting; UpdateHypnosisLinesList re-inits
                    // every line (target + local position) right after this prefix.
                    var go = UnityEngine.Object.Instantiate(__instance.hypnosisLine, __instance.transform.position, Quaternion.identity);
                    go.transform.SetParent(__instance.HypnosisLinesParenTransform);
                    var lines = go.GetComponent<EyeLines>();
                    if (lines != null && p != null) lines.InitializeLine(p);
                    go.SetActive(false);
                    __instance.hypnosisLines.Add(go);
                }
            }
            catch (Exception e) { Log.Debug("gumball list grow: " + e.Message); }
        }
    }
}
