using System;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    internal static class SpawnState
    {
        // >0 while LevelGenerator.PlayerSpawn() runs on this machine; the Spawn gate only acts inside it,
        // so other mods that call PlayerAvatar.Spawn directly (teleports) keep working.
        internal static int InPlayerSpawn;

        // The LevelGenerator whose PlayerSpawn() has already run once (this level).
        internal static LevelGenerator SpawnRanOn;

        internal static bool PlayerSpawnRan(LevelGenerator lg) => lg != null && SpawnRanOn == lg;

        internal static bool IsLateJoiner(PlayerAvatar av)
        {
            var owner = av != null && av.photonView != null ? av.photonView.Owner : null;
            if (owner == null || owner.IsLocal) return false;
            return JoinTracker.Get(owner) != null || JoinTracker.LateArrivalTime(owner.ActorNumber, out _);
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), nameof(LevelGenerator.PlayerSpawn))]
    internal static class PlayerSpawnScope
    {
        [HarmonyPrefix]
        private static void Prefix(LevelGenerator __instance, bool __runOriginal, out bool __state)
        {
            __state = false;
            try
            {
                if (!__runOriginal) return;
                SpawnState.InPlayerSpawn++;
                SpawnState.SpawnRanOn = __instance;
                __state = true;
            }
            catch (Exception e) { Log.Warn("PlayerSpawn scope: " + e.Message); }
        }

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state && SpawnState.InPlayerSpawn > 0) SpawnState.InPlayerSpawn--;
            return __exception; // unchanged: vanilla behaviour if PlayerSpawn itself throws
        }
    }

    // P1 / D6: a late avatar's Start calls PlayerSpawn(), which re-sends SpawnRPC to every avatar and teleports
    // the whole party. Skip avatars that are already spawned; PlayerSpawn() keeps running, so it still spawns the
    // joiner and creates the missing death head and tumble (P2).
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.Spawn), new[] { typeof(Vector3), typeof(Quaternion), typeof(bool) })]
    internal static class SpawnGate
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerAvatar __instance, ref Vector3 position, ref Quaternion rotation, bool _debug, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (!Net.IsHost || SpawnState.InPlayerSpawn <= 0 || __instance == null) return true;
                // The lobby menu is vanilla's business: it re-spawns everyone there by design.
                if (SemiFunc.MenuLevel()) return true;

                if (__instance.spawned)
                {
                    Log.Debug($"spawn gate: kept {__instance.playerName} in place");
                    return false;
                }

                var lg = LevelGenerator.Instance;
                if (!_debug && lg != null && lg.Generated && Cfg.Spawn.Value == SpawnLocation.NearHost
                    && (SemiFunc.RunIsLevel() || SemiFunc.RunIsShop()) && SpawnState.IsLateJoiner(__instance))
                {
                    if (NearHostSpawn.TryChoose(__instance, out var pos, out var rot))
                    {
                        position = pos;
                        rotation = rot;
                        Log.Info($"spawning late joiner {__instance.photonView.Owner?.NickName} next to the host");
                    }
                    else
                    {
                        Log.Info($"no safe spot next to the host for {__instance.photonView.Owner?.NickName}; using the level spawn point");
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warn("spawn gate failed, using vanilla spawn: " + e.Message);
            }
            return true;
        }
    }
}
