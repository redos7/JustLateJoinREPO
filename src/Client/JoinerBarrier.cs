using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Client
{
    // #13: on a client, Generate() waits at PlayersReadyCheck(ModulesReadyPlayerList) for a ModulesReadyRPC from every
    // room player (acs/LevelGenerator.cs:514), and only then runs EnvironmentDirector/PostProcessing/LevelMusic/
    // ConstantMusic.Setup (:519-522). Generated still comes from the cached GenerateDone, so a stuck (excluded) joiner in
    // the room leaves this machine playing without fog, grading or music. generateDonePending/Generated are only set once
    // the master's GenerateDone passed MasterOnlyRPC (:2754-2774), i.e. the master already finished generating and
    // nothing else waits on this barrier. In vanilla flow the master never sends GenerateDone before every player's
    // ModulesReady, so this changes nothing there. The EnemyReady and SpawnedReady uses of the method are untouched.
    [ClientFix]
    [HarmonyPatch(typeof(LevelGenerator), "PlayersReadyCheck")]
    internal static class JoinerModulesBarrier
    {
        private static LevelGenerator _noted; // log once per level

        [HarmonyPostfix]
        private static void Postfix(LevelGenerator __instance, List<Player> _players, ref bool __result)
        {
            try
            {
                if (__result || __instance == null || _players == null || !PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient) return;
                if (!ReferenceEquals(_players, __instance.ModulesReadyPlayerList)) return;
                if (!__instance.Generated && !__instance.generateDonePending) return;
                __result = true;
                if (_noted == __instance) return;
                _noted = __instance;
                Log.Info("client: the host finished generating; not waiting for players that never reported their modules");
            }
            catch (Exception e) { Log.Warn("client modules barrier failed: " + e.GetBaseException().Message); }
        }
    }
}
