using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // W2: the joiner ran the cached NavMeshSetupRPC before its module walls were corrected (W1), so rebuild after them.
    // The receiver, LevelGenerator.NavMeshSetupRPC() [MasterOnlyRPC], cancels any build in progress and starts a new one,
    // and does nothing once generation failed or was cancelled, so a second call is safe. Only sent when W1 replayed
    // modules this level; otherwise the cached build already saw the final walls.
    internal sealed class NavMeshStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 400;
        public string Name => "Level.NavMesh";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || e.SkipModuleReplay) yield break;
            int level = JoinTracker.LevelSerial;
            yield return () =>
            {
                if (!LevelStepState.ModulesReplayed(e.Actor, level)) return;
                var lg = LevelGenerator.Instance;
                if (lg == null || lg.PhotonView == null) return;
                if (!e.Once($"W2:{level}")) return;
                Net.Rpc(lg.PhotonView, "NavMeshSetupRPC", e.Player);
            };
        }
    }
}
