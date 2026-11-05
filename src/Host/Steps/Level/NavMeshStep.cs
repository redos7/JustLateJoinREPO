using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // W2: the joiner ran the cached NavMeshSetupRPC before its module walls were corrected (W1), so rebuild after them.
    // The receiver, LevelGenerator.NavMeshSetupRPC() [MasterOnlyRPC], cancels any build in progress and starts a new one,
    // and does nothing once generation failed or was cancelled, so a second call is safe. Only sent when W1 replayed
    // modules this level; otherwise the cached build already saw the final walls.
    // Audit [11]: sent once the joiner is Generated, not at InScene. A rebuild during gameState.Load restarts the build
    // that GenerateDone/SetStart waits for (LocalSetupReady needs NavMeshReady, acs/LevelGenerator.cs:390-399, 2754-2770),
    // and all of Load counts toward the joiner's 25 s "stuck in loading" prompt (acs/NetworkManager.cs:186-216). After
    // Generated the old navmesh stays installed until the new one is ready (NavMeshBuildInstall), and only the joiner's
    // local navmesh is affected (enemy AI runs on the host). Keyed per Attempt: a Generated stage started by a signal
    // from the joiner's previous scene is rerun (CatchUpRunner.OnSignalsReset) and must send again; the send itself
    // re-checks the Attempt, because a newer scene's PlayerSpawnedRPC can arrive between Build and the action (RunStage
    // only checks between steps), and an RPC for that stale stage would land in the new scene's Load.
    // Trade-offs of rebuilding on a joiner already in Start/Main: while the build runs, NavMeshReady is false and the
    // joiner's EnemyNavMeshAgents disable their agents until it is installed (EnemyNavMeshAgent.NavMeshReadyWait/Update,
    // purely local, enemy AI runs on the host). If the async build throws, NavMeshBuildStart falls back to a synchronous
    // NavMeshSurface.BuildNavMesh() (a hitch), and if that fails too, GenerationFailed makes the joiner leave the room
    // (TriggerLeavePhotonRoomForcedStuckInLoading) - the same failure vanilla's own build would hit in Load, now in Main.
    internal sealed class NavMeshStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 50;
        public string Name => "Level.NavMesh";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || e.SkipModuleReplay) yield break;
            int level = JoinTracker.LevelSerial;
            int attempt = e.Attempt;
            yield return () =>
            {
                if (e.Attempt != attempt || e.SceneLevel != level || e.Phase < JoinPhase.Generated || e.GeneratedAt < 0f) return;
                if (!LevelStepState.ModulesReplayed(e.Actor, level)) return;
                var lg = LevelGenerator.Instance;
                if (lg == null || lg.PhotonView == null) return;
                if (!e.Once($"W2:{level}:{attempt}")) return;
                Net.Rpc(lg.PhotonView, "NavMeshSetupRPC", e.Player);
            };
        }
    }
}
