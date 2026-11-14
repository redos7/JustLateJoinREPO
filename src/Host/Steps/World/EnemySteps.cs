using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // W11: the prefab default is Spawned=true, so parked (despawned) enemies show up on the joiner.
    // DespawnRPC only clears the flag and hides EnableObject. SpawnRPC is never replayed (spawn effects, timers).
    internal sealed class WorldEnemyDespawnStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 203; // early: see World.ValuableValues
        public string Name => "World.EnemyDespawn";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var ed = EnemyDirector.instance;
            if (ed == null || ed.enemiesSpawned == null) yield break;
            foreach (var ep in ed.enemiesSpawned.ToList())
            {
                if (ep == null || ep.Spawned) continue;
                yield return () => Net.Rpc(ep, "DespawnRPC", e.Player);
            }
        }
    }
}
