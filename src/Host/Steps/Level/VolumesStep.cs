using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // W3: ValuableDirector.VolumesAndSwitchSetupRPC is RpcTarget.All and not buffered. Sent after W1 so the volumes inside
    // module prop switches are active, while the joiner's cached valuables still sit at their spawn points (lossy for
    // valuables taken since; a modded joiner gets the exact switch states from Map/PropSwitchStep, W3 (C)). The receiver [MasterOnlyRPC] only starts when volumeSetupState == Idle, so it
    // cannot double-apply. The joiner's VolumesAndSwitchReadyRPC reply is harmless on the host (setupComplete already).
    internal sealed class VolumesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 450;
        public string Name => "Level.Volumes";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || e.SkipModuleReplay) yield break;
            int level = JoinTracker.LevelSerial;
            yield return () =>
            {
                var vd = ValuableDirector.instance;
                // Mirror vanilla: the host sent it during its own setup, which finished before setupComplete.
                if (vd == null || !vd.setupComplete || vd.PhotonView == null) return;
                if (!e.Once($"W3:{level}")) return;
                Net.Rpc(vd.PhotonView, "VolumesAndSwitchSetupRPC", e.Player);
            };
        }
    }
}
