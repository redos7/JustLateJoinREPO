using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // W1: Module.ModuleConnectionSet(Mega)RPC are RpcTarget.All, not buffered, and only they increment the joiner's
    // LevelGenerator.ModulesSpawned. Without them the joiner's Generate() waits at ModuleSpawnLocal forever.
    // Mirrors LevelGenerator's module spawn: vanilla sends exactly one connection RPC per module spawned by
    // ModuleGeneration (the Mega variant iff the module is Mega) and none for the start room (StartRoomGeneration).
    // On the host, Module.SetupDone is true exactly for the modules whose connection RPC ran, so it is the filter.
    // Each module goes out at most once per joiner per level: ModulePropSwitch.Setup rotates ConnectionSide on every
    // call, so a second delivery inverts walls and over-counts ModulesSpawned. That includes the live copy: a module whose
    // connection RPC the host sent after the joiner entered the room is never replayed (#2/#7, ModuleSentClock below).
    internal sealed class ModulesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 300;
        public string Name => "Level.Modules";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            if (e.SkipModuleReplay)
            {
                Log.Debug($"modules for {e.Name}: received live, not replayed");
                e.ModulesDoneAt = Time.realtimeSinceStartup;
                yield break;
            }
            var lg = LevelGenerator.Instance;
            if (lg == null || lg.PhotonView == null) yield break;
            int level = JoinTracker.LevelSerial;

            // ModuleAmountRPC is AllBuffered after the per-level wipe, so the joiner normally has it from the cache.
            // The receiver only assigns ModulesSpawnedTarget and moduleAmountReceived, so repeating it is idempotent and
            // covers a trimmed cache. Sent before the connections, like vanilla.
            yield return () =>
            {
                var gen = LevelGenerator.Instance;
                if (gen == null || gen.PhotonView == null || !gen.moduleAmountReceived) return;
                if (!e.Once($"W1amount:{level}")) return;
                Net.Rpc(gen.PhotonView, "ModuleAmountRPC", e.Player, gen.ModulesSpawnedTarget);
            };

            var modules = UnityEngine.Object.FindObjectsByType<Module>(FindObjectsSortMode.None)
                .Where(m => m != null && m.SetupDone)
                .Select(m => (module: m, view: m.GetComponent<PhotonView>()))
                .Where(x => x.view != null && x.view.ViewID != 0)
                .OrderBy(x => x.view.ViewID)
                .ToList();
            if (modules.Count != lg.ModulesSpawnedTarget)
                Log.Warn($"modules for {e.Name}: {modules.Count} set up on the host but ModulesSpawnedTarget is {lg.ModulesSpawnedTarget}");

            e.ModulesTarget = lg.ModulesSpawnedTarget;

            // #2/#7: a module whose live connection RPC went out after the joiner entered is already in its queue.
            int live = modules.RemoveAll(x => LevelStepState.ModuleSentLive(x.view.ViewID, level, e));
            e.ModulesLive = live;
            if (live > 0) Log.Debug($"modules for {e.Name}: {live} received live, {modules.Count} to replay");

            foreach (var (module, view) in modules)
            {
                int viewId = view.ViewID;
                yield return () =>
                {
                    if (e.SkipModuleReplay || module == null || view == null || view.ViewID != viewId || !module.SetupDone) return;
                    if (!e.Once($"W1:{level}:{viewId}")) return;
                    bool sent;
                    if (module.type == Module.Type.Mega)
                    {
                        // Parameter order of Module.ModuleConnectionSetMegaRPC (acs/Module.cs:306).
                        sent = Net.Rpc(view, "ModuleConnectionSetMegaRPC", e.Player,
                            module.ConnectingTopRight, module.ConnectingTopLeft, module.ConnectingRightTop, module.ConnectingRightBot,
                            module.ConnectingBottomRight, module.ConnectingBottomLeft, module.ConnectingLeftTop, module.ConnectingLeftBot,
                            module.First);
                    }
                    else
                    {
                        sent = Net.Rpc(view, "ModuleConnectionSetRPC", e.Player,
                            module.ConnectingTop, module.ConnectingBottom, module.ConnectingRight, module.ConnectingLeft, module.First);
                    }
                    if (!sent) { e.ModulesFailed++; return; }
                    e.ModulesSent++;
                    LevelStepState.MarkModulesReplayed(e.Actor, level);
                };
            }
            e.ModulesDoneAt = Time.realtimeSinceStartup;
        }
    }

    // #2/#7: when the host broadcast each module's connections. Only the master calls these, from SpawnModule
    // (acs/LevelGenerator.cs:2434/2459); the RpcTarget.All send reaches every player in the room at that moment.
    [HarmonyPatch(typeof(Module), nameof(Module.ModuleConnectionSet))]
    internal static class ModuleSentClock
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(Module __instance)
        {
            if (!Net.IsHost || __instance == null) return;
            var pv = __instance.GetComponent<PhotonView>();
            if (pv != null && pv.ViewID != 0) LevelStepState.RecordModuleSent(pv.ViewID);
        }
    }

    [HarmonyPatch(typeof(Module), nameof(Module.ModuleConnectionSetMega))]
    internal static class ModuleSentClockMega
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(Module __instance)
        {
            if (!Net.IsHost || __instance == null) return;
            var pv = __instance.GetComponent<PhotonView>();
            if (pv != null && pv.ViewID != 0) LevelStepState.RecordModuleSent(pv.ViewID);
        }
    }
}
