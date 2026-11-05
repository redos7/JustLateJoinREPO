using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // S0c: the buffered UpdateLevelRPC is the joiner's only source of levelCurrent; re-send it targeted.
    // Receiver: RunManagerPUN.UpdateLevelRPC(string, int, bool) [MasterOnlyRPC] -> RunManager.UpdateLevel -> OnSceneSwitch.
    // A second delivery after the cached one is benign on a client (only local resets; save/stat writes are master-gated),
    // except that OnSceneSwitch -> SyncAllDictionaries sets statsSynced=false on a client. The stats step (Order 100) runs
    // after this one and its final chunk sets it back, so this must stay before it. When the early stats send (audit 29)
    // already used the chunks, the stats step still sends an empty final chunk for that (audit [4]).
    internal sealed class UpdateLevelStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 0;
        public string Name => "Level.UpdateLevel";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            int level = JoinTracker.LevelSerial;
            yield return () =>
            {
                var rm = RunManager.instance;
                if (rm == null || rm.levelCurrent == null || rm.runManagerPUN == null || rm.runManagerPUN.photonView == null) return;
                if (!e.Once($"S0c:{level}")) return;
                // Same argument types as RunManager.ChangeLevel's send (string, int, bool).
                Net.Rpc(rm.runManagerPUN.photonView, "UpdateLevelRPC", e.Player, rm.levelCurrent.name, rm.levelsCompleted, rm.gameOver);
            };
        }
    }
}
