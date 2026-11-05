using System.Collections;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // #9: PlayerHealth.Awake starts Fetch only if !RunIsLobbyMenu() (acs/PlayerHealth.cs:127-130). A late joiner's own
    // avatar wakes in NetworkManager.Start, before its cached UpdateLevelRPC, so levelCurrent still says lobby menu and
    // Fetch never runs: max-health upgrades and saved health are ignored and its first UpdateHealthRPC is never sent.
    // Start the vanilla Fetch ourselves in exactly that case (it waits for Generated itself), once the level turned out
    // not to be the lobby menu. Inert in vanilla flow: there Awake either started Fetch or the level is the lobby menu.
    [ClientFix]
    [HarmonyPatch(typeof(PlayerHealth), "Awake")]
    internal static class JoinerHealthFetch
    {
        private const float StatsWait = 5f;

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerHealth __instance)
        {
            if (__instance == null || __instance.isMenuAvatar || !GameManager.Multiplayer() || AssetManager.instance == null) return;
            if (Net.IsHost || PhotonNetwork.IsMasterClient || !ClientState.InJoinSession) return;
            if (__instance.photonView == null || !__instance.photonView.IsMine) return;
            if (RunManager.instance == null || !SemiFunc.RunIsLobbyMenu()) return; // vanilla started Fetch
            __instance.StartCoroutine(FetchLate(__instance, LevelGenerator.Instance));
        }

        private static IEnumerator FetchLate(PlayerHealth h, LevelGenerator lg)
        {
            if (lg == null) yield break;
            while (lg != null && !lg.Generated) yield return new WaitForSeconds(0.1f);
            if (h == null || lg == null || LevelGenerator.Instance != lg || RunManager.instance == null) yield break;
            if (SemiFunc.MenuLevel()) yield break; // a real lobby-menu join: vanilla skips Fetch there on purpose
            // Read the upgrades the host sends at InScene (P10), not a fresh joiner's empty stats.
            // Audit [15]: no longer than the shorter ClientState.StatsWait on a host that never pushes the stats.
            float since = Time.realtimeSinceStartup;
            while (!ClientState.StatsReceived && ClientState.InJoinSession && Time.realtimeSinceStartup < since + Mathf.Min(StatsWait, ClientState.StatsWait)) yield return null;
            // The host already pushed this player's health (Players.OwnHealth): nothing left to do.
            if (h == null || h.healthSet) yield break;
            Log.Info("client: late join skipped PlayerHealth.Fetch; running it now");
            yield return h.Fetch();
        }
    }
}
