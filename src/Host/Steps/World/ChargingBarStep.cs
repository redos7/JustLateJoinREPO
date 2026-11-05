using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // Item 1, second half: the joiner's cached ChargingStationSegmentChangedRPC (AllBuffered, acs/ChargingStation.cs:565-571)
    // can dispatch before ChargingStation.Start, which then overwrites chargeTotal/chargeFloat from runStats
    // (acs/ChargingStation.cs:253-270): the bar shows the level-start charge, not the host's. Re-send the host's last segment
    // once the joiner's level exists. The receiver is MasterOnly and idempotent (acs/ChargingStation.cs:599-612); the byte
    // is the same value the host's own buffered send carries. Harmless for a modded joiner (its deferred Start, then this).
    // Skipped in the shop: there Start destroys the bar (acs/ChargingStation.cs:225-247).
    internal sealed class ChargingBarStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 605;
        public string Name => "World.ChargingBar";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || Cfg.StatsCache == null || !Cfg.StatsCache.Value) yield break;
            var rm = RunManager.instance;
            if (ChargingStation.instance == null || rm == null || rm.levelIsShop || SemiFunc.RunIsShop()) yield break;
            int level = JoinTracker.LevelSerial;

            yield return () =>
            {
                var cs = ChargingStation.instance;
                if (cs == null) return;
                int seg = cs.lastSentSegment;
                // -1 = never sent; as a byte it would become 255 and draw the bar about 6 times too long.
                if (seg < 0 || seg > cs.chargeSegments || seg > byte.MaxValue) return;
                if (!e.Once($"chargebar:{level}:{e.Attempt}")) return;
                Net.Rpc(cs, "ChargingStationSegmentChangedRPC", e.Player, (byte)seg);
            };
        }
    }
}
