using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using LateJoin.Core;
using LateJoin.Shared;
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

        // Diagnostics for one outermost PlayerSpawn() run (host): who was spawned, how many were kept in place.
        internal static readonly List<string> SpawnedNames = new List<string>();
        internal static int Kept;
        /// <summary>This outermost run is not the level's first PlayerSpawn() (a late avatar's Start, R4, or the repair).</summary>
        internal static bool RepeatRun;
        /// <summary>The avatar whose out-of-PlayerSpawn re-spawn SpawnGate just noted (so SpawnRpcWatch does not note it twice).</summary>
        internal static PlayerAvatar GateNoted;

        /// <summary>A few managed frames above the patched method, skipping Harmony and this mod's patch classes.</summary>
        internal static string Caller(int max = 4)
        {
            try
            {
                var frames = new StackTrace(2, false).GetFrames() ?? Array.Empty<StackFrame>();
                var names = frames.Select(f => f.GetMethod()).Where(m => m != null)
                    .Where(m => m.DeclaringType != typeof(SpawnState) && m.DeclaringType != typeof(PlayerSpawnScope) && m.DeclaringType != typeof(SpawnGate))
                    .Where(m => m.DeclaringType == null || m.DeclaringType.Assembly != typeof(Harmony).Assembly)
                    .Select(m => (m.DeclaringType != null ? m.DeclaringType.Name + "." : "") + m.Name)
                    .Take(max);
                return string.Join(" < ", names);
            }
            catch { return "?"; }
        }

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
                if (SpawnState.InPlayerSpawn == 0) SpawnState.RepeatRun = SpawnState.PlayerSpawnRan(__instance);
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
            if (__state && SpawnState.InPlayerSpawn == 0)
            {
                try
                {
                    // Diagnostics only: one line per run while someone joins or when anyone was kept, so a report of
                    // "everyone got teleported" can be matched against what the gate actually did.
                    if (Net.IsHost && !SemiFunc.MenuLevel() && (SpawnState.Kept > 0 || SpawnState.RepeatRun || JoinTracker.AnyPending))
                    {
                        string spawned = SpawnState.SpawnedNames.Count == 0 ? "nobody" : string.Join(", ", SpawnState.SpawnedNames);
                        JoinDiagnostics.Note($"spawn gate: PlayerSpawn ran (from {SpawnState.Caller()}): spawned {spawned}, kept {SpawnState.Kept} in place");
                    }
                }
                catch { }
                SpawnState.SpawnedNames.Clear();
                SpawnState.Kept = 0;
                SpawnState.RepeatRun = false;
            }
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
                if (!Net.IsHost || __instance == null) return true;
                // The lobby menu is vanilla's business: it re-spawns everyone there by design (players cannot move there).
                if (SemiFunc.MenuLevel()) return true;
                if (SpawnState.InPlayerSpawn <= 0)
                {
                    // Not ours to stop (admin teleports, other mods), but a re-spawn of someone already in the level is
                    // exactly what a party-wide "teleport" looks like: name the caller.
                    if (__instance.spawned)
                    {
                        if (SpawnHold.IsNoOpRespawn(__instance, position))
                        {
                            Log.Debug($"spawn gate: ignored a re-spawn of {__instance.playerName} to where they already are (still loading)");
                            return false;
                        }
                        SpawnState.GateNoted = __instance;
                        JoinDiagnostics.Note($"spawn gate: {__instance.playerName} re-spawned outside PlayerSpawn (from {SpawnState.Caller(6)}){(JoinTracker.AnyPending ? " while a player is joining" : "")}");
                    }
                    return true;
                }

                if (__instance.spawned)
                {
                    SpawnState.Kept++;
                    return false;
                }
                SpawnState.SpawnedNames.Add(__instance.playerName ?? __instance.photonView?.Owner?.NickName ?? "?");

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
                if (SpawnHold.SendFirstSpawn(__instance, position, rotation, _debug)) return false;
            }
            catch (Exception e)
            {
                Log.Warn("spawn gate failed, using vanilla spawn: " + e.Message);
            }
            return true;
        }

        // Spawn() runs its All-send locally and synchronously (PUN), so the flag never needs to outlive the call.
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            SpawnState.GateNoted = null;
            return __exception;
        }
    }

    // Diagnostics (every machine): a SpawnRPC that moves an avatar that was already spawned. Vanilla sends SpawnRPC only from
    // PlayerAvatar.Spawn to All (acs/PlayerAvatar.cs:1518-1526), so on the host this only fires for a real re-spawn. On a
    // client only our own avatar is reported (the mod's targeted sends to a joiner move other avatars' copies on purpose).
    // Logging only; the RPC runs unchanged.
    [HarmonyPatch(typeof(PlayerAvatar), "SpawnRPC")]
    internal static class SpawnRpcWatch
    {
        private const float MinJump = 3f;

        [HarmonyPrefix]
        private static void Prefix(PlayerAvatar __instance, Vector3 position, PhotonMessageInfo _info)
        {
            try
            {
                if (__instance == null || !__instance.spawned || !SemiFunc.IsMultiplayer() || SemiFunc.MenuLevel()) return;
                bool host = Net.IsHost;
                var pv = __instance.photonView;
                if (!host && (pv == null || !pv.IsMine)) return;
                Vector3 from = pv != null && pv.IsMine && PlayerController.instance != null ? PlayerController.instance.transform.position : __instance.transform.position;
                float d = Vector3.Distance(from, position);
                if (d < MinJump) return;
                if (host && ReferenceEquals(SpawnState.GateNoted, __instance) && (_info.Sender == null || _info.Sender.IsLocal))
                {
                    SpawnState.GateNoted = null; // SpawnGate already noted this one, with its caller
                    return;
                }
                string sender = _info.Sender != null ? $"{_info.Sender.NickName} ({_info.Sender.ActorNumber})" : "local";
                // SpawnRPC is MasterOnlyRPC (acs/PlayerAvatar.cs:1529-1533): one from anybody else moves nobody. It is still
                // worth a line: a client sending it is running a teleport of its own (an admin or cheat menu).
                bool ignored = SemiFunc.IsMultiplayer() && _info.Sender != null && _info.Sender != PhotonNetwork.MasterClient;
                string line = ignored
                    ? $"spawn watch: {sender} sent a SpawnRPC to move {__instance.playerName} {d:0.0} m; the game ignores it (only the host may)"
                    : $"spawn watch: {__instance.playerName} moved {d:0.0} m by SpawnRPC from {sender}";
                if (host) JoinDiagnostics.Note(line + (JoinTracker.AnyPending ? " while a player is joining" : ""));
                else Log.Info("client: " + line);
            }
            catch { }
        }
    }
}
