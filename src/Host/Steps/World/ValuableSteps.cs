using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // W5: DollarValueSetRPC is Others and unbuffered; the joiner keeps the $100 field default.
    // It sets original and current to one value. We send the current value: BreakRPC carries an absolute
    // valueLost, so the joiner's later losses then match the host's exactly and haul totals agree.
    internal sealed class WorldValuableValueStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        // Before World.Extraction (220), Valuables.BlenderPop (351) and the other steps that wait: steps run one after
        // another, and a joiner must not look at $100 valuables, parked enemies or unpriced items while one of them waits.
        public int Order => 201;
        public string Name => "World.ValuableValues";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var v in WorldSync.All<ValuableObject>())
            {
                if (v == null || !v.dollarValueSet) continue;
                yield return () => Net.Rpc(v, "DollarValueSetRPC", e.Player, v.dollarValueCurrent);
            }
        }
    }

    // W6: DiscoverRPC has no sender check and adds a map icon each call, so send it once per discovered valuable.
    internal sealed class WorldValuableDiscoverStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 202;
        public string Name => "World.ValuableDiscover";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var v in WorldSync.All<ValuableObject>())
            {
                if (v == null || !v.discovered || WorldSync.SeenLive(e, v, "discover")) continue;
                yield return () => Net.Rpc(v, "DiscoverRPC", e.Player);
            }
            foreach (var c in WorldSync.All<ValuableDiscoverCustom>())
            {
                if (c == null || !c.discovered || WorldSync.SeenLive(e, c, "discover")) continue;
                yield return () => Net.Rpc(c, "DiscoverRPC", e.Player);
            }
        }
    }
}
