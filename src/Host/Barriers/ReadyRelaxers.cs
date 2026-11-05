using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Realtime;

namespace LateJoin.Host.Barriers
{
    // Host wait-for-everyone checks. Each postfix only turns a vanilla false into true when every missing
    // player is a pending late joiner (JoinTracker.IsPending, which includes timed-out/excluded ones).
    // With no pending joiner the vanilla result is returned unchanged.

    // R2: ReloadScene.cs:643-658, gates PhotonNetwork.LoadLevel("Main") at :684.
    [HarmonyPatch(typeof(ReloadScene), "AllPlayersReady")]
    internal static class ReloadAllPlayersReady
    {
        [HarmonyPostfix]
        private static void Postfix(ReloadScene __instance, ref bool __result)
        {
            try
            {
                if (__result || __instance == null) return;
                if (Pending.OnlyPendingMissing(__instance.PlayersReadyList))
                {
                    __result = true;
                    Pending.Note("Reload ready check");
                }
            }
            catch (Exception e) { Log.Warn("R2 relax failed: " + e.GetBaseException().Message); }
        }
    }

    // R3: NetworkManager.cs:156-172, gates GameEventSetRPC/AllPlayerSpawnedRPC and LoadingDone at :180-185.
    // instantiatedPlayerAvatars (the serialized count) is left as vanilla computed it.
    [HarmonyPatch(typeof(NetworkManager), "PlayerAvatarsReady")]
    internal static class AvatarsReady
    {
        [HarmonyPostfix]
        private static void Postfix(NetworkManager __instance, ref bool __result)
        {
            try
            {
                if (__result || __instance == null) return;
                if (Pending.OnlyPendingMissing(__instance.instantiatedPlayerAvatarsList))
                {
                    __result = true;
                    Pending.Note("Avatar spawn check");
                }
            }
            catch (Exception e) { Log.Warn("R3 relax failed: " + e.GetBaseException().Message); }
        }
    }

    // R4: LevelGenerator.cs:2786-2802, used for ModulesReady (:514) and EnemyReady (:592) on the host.
    [HarmonyPatch(typeof(LevelGenerator), "PlayersReadyCheck")]
    internal static class LevelPlayersReady
    {
        [HarmonyPostfix]
        private static void Postfix(List<Player> _players, ref bool __result)
        {
            try
            {
                if (__result) return;
                if (Pending.OnlyPendingMissing(_players))
                {
                    __result = true;
                    Pending.Note("Level generation ready check");
                }
            }
            catch (Exception e) { Log.Warn("R4 relax failed: " + e.GetBaseException().Message); }
        }
    }

    // R4: LevelGenerator.cs:2804-2811 (:579). Patched on its own too because the JIT may inline the tiny
    // PlayersReadyCheck into it, which would bypass the patch above.
    [HarmonyPatch(typeof(LevelGenerator), "PlayerSpawnReadyCheck")]
    internal static class LevelPlayerSpawnReady
    {
        [HarmonyPostfix]
        private static void Postfix(LevelGenerator __instance, ref bool __result)
        {
            try
            {
                if (__result || __instance == null || !SemiFunc.IsMultiplayer()) return;
                if (Pending.OnlyPendingMissing(__instance.SpawnedReadyPlayerList))
                {
                    __result = true;
                    Pending.Note("Player spawn ready check");
                }
            }
            catch (Exception e) { Log.Warn("R4 spawn relax failed: " + e.GetBaseException().Message); }
        }
    }

    // R4: ValuableDirector.cs:788-807 (valuables :505, cosmetic objects :568, volumes/switches :783).
    // Vanilla skips the local player there, so the same is done here.
    [HarmonyPatch(typeof(ValuableDirector), "SetupPlayersReady")]
    internal static class ValuableSetupReady
    {
        [HarmonyPostfix]
        private static void Postfix(List<Player> _readyPlayers, ref bool __result)
        {
            try
            {
                if (__result || !SemiFunc.IsMultiplayer()) return;
                if (Pending.OnlyPendingMissing(_readyPlayers, skipLocal: true))
                {
                    __result = true;
                    Pending.Note("Valuable setup ready check");
                }
            }
            catch (Exception e) { Log.Warn("R4 valuable relax failed: " + e.GetBaseException().Message); }
        }
    }
}
