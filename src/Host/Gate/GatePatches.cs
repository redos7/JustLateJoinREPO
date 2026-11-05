using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Gate
{
    [HarmonyPatch(typeof(RunManager), "Awake")]
    internal static class GateBootstrap
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix() => GateController.Ensure();
    }

    // D1: close before the transition sends UpdateLevelRPC and starts RestartScene. Void prefix: never
    // defers ChangeLevel itself (C13, LostValuables resets its ledgers in its own ChangeLevel prefix).
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
    internal static class GateCloseOnChangeLevel
    {
        [HarmonyPrefix]
        private static void Prefix(bool __runOriginal)
        {
            if (!__runOriginal) return;
            try
            {
                GateController.Ensure();
                GateController.OnChangeLevel();
            }
            catch (Exception e) { Log.Warn("gate close at ChangeLevel failed: " + e.GetBaseException().Message); }
        }
    }

    // G2: DestroyRunObjects only keeps the persistent Voice objects and the room cache when the server has
    // echoed a SetRoomOpen(false) close (pun/Photon.Pun/PhotonNetwork.cs:2115-2129, 3004-3031). RestartScene
    // runs every frame while restarting (acs/RunManager.cs:263-266), so skipping it only waits a frame.
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.RestartScene))]
    internal static class GateDeferDestroyRunObjects
    {
        private const float GiveUpSeconds = 3f;
        private static float _deferSince = -1f;
        private static bool _gaveUp;

        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(RunManager __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                // The first call (restarting still false) only starts the outro; it must run.
                if (!Net.IsHost || __instance == null || !__instance.restarting || __instance.restartingDone)
                {
                    _deferSince = -1f;
                    _gaveUp = false;
                    return true;
                }
                // The two DestroyRunObjects call sites (acs/RunManager.cs:467-472 and 487-490).
                bool destroys = __instance.gameOver || (!__instance.lobbyJoin && SemiFunc.RunIsLobbyMenu());
                if (!destroys || _gaveUp) return true;

                var room = PhotonNetwork.CurrentRoom;
                if (room == null || !PhotonNetwork.IsMessageQueueRunning || !PhotonNetwork.PersistentObjectsSupported()) return true;
                if (PhotonNetwork.persistentObjectsRoomClosed && !room.IsOpen) return true;

                float now = Time.realtimeSinceStartup;
                if (_deferSince < 0f)
                {
                    _deferSince = now;
                    if (room.IsOpen || PhotonNetwork.persistentObjectsCloseRequest == null)
                    {
                        // Open room, or a raw IsOpen=false close (SharePermissions' StartGame) that never made the request.
                        GateController.ReCloseForPersistence();
                        Log.Info("restart deferred: closing the room through SetRoomOpen so run objects are destroyed the persistent way");
                    }
                    else Log.Debug("restart deferred: waiting for the server to confirm the room close");
                }
                if (now - _deferSince > GiveUpSeconds)
                {
                    _gaveUp = true;
                    Log.Warn("the server did not confirm the room close in time; restarting anyway (voice objects will be re-created)");
                    return true;
                }
                return false;
            }
            catch (Exception e)
            {
                Log.Warn("restart deferral failed: " + e.GetBaseException().Message);
                return true;
            }
        }
    }

    // G7: vanilla only publishes the Discord join secret in the lobby menu (acs/DiscordManager.cs:114). Swap
    // that one RunIsLobbyMenu() call for "lobby menu, or the gate has the run open".
    [HarmonyPatch(typeof(DiscordManager), "RefreshDiscordRichPresence")]
    internal static class GateDiscordJoinSecret
    {
        private static readonly MethodInfo RunIsLobbyMenu = AccessTools.Method(typeof(SemiFunc), nameof(SemiFunc.RunIsLobbyMenu));
        private static readonly MethodInfo Replacement = AccessTools.Method(typeof(GateDiscordJoinSecret), nameof(JoinSecretAllowed));

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = new List<CodeInstruction>(instructions);
            var hits = new List<CodeInstruction>();
            foreach (var ins in list)
            {
                if (RunIsLobbyMenu != null && ins.Calls(RunIsLobbyMenu)) hits.Add(ins);
            }
            // Only the exact shape of this build; anything else stays vanilla.
            if (hits.Count == 1 && Replacement != null) hits[0].operand = Replacement;
            else Log.Warn($"Discord join secret: found {hits.Count} RunIsLobbyMenu calls (expected 1); the mid-run Discord Join button stays off");
            return list;
        }

        private static bool JoinSecretAllowed()
        {
            try { return SemiFunc.RunIsLobbyMenu() || (Net.IsHost && GateController.IsOpen); }
            catch { return false; }
        }
    }
}
