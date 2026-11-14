using System;
using System.Collections.Generic;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // W19 / D4: vanilla already snapshots these four in OnPlayerEnteredRoom, but that fires while the joiner is
    // still loading. Every RPC inside targets only the Player argument (acs/EnemySnatcher.cs:2373-2409 and its
    // *Snapshot helpers, acs/Larva.cs:569-575, acs/LarvaPimpleSpawner.cs:441-447, acs/SemiWorldTextSequence.cs:124-131),
    // and each is a state snapshot, so calling them again for the joiner is safe.
    internal sealed class WorldVanillaSnapshotStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 800;
        public string Name => "World.VanillaSnapshots";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            // Inactive behaviours are not callback targets in vanilla either (MonoBehaviourPunCallbacks registers in OnEnable).
            foreach (var s in WorldSync.All<EnemySnatcher>()) { var x = s; if (x != null) yield return () => Call(x, e); }
            foreach (var l in WorldSync.All<Larva>()) { var x = l; if (x != null) yield return () => Call(x, e); }
            foreach (var p in WorldSync.All<LarvaPimpleSpawner>()) { var x = p; if (x != null) yield return () => Call(x, e); }
            foreach (var t in WorldSync.All<SemiWorldTextSequence>()) { var x = t; if (x != null) yield return () => Call(x, e); }
        }

        private static void Call(MonoBehaviourPunCallbacks cb, JoinEntry e)
        {
            if (cb == null || !cb.isActiveAndEnabled || !Net.IsHost || !Net.InRoom(e.Player)) return;
            var pv = cb.GetComponent<PhotonView>();
            if (pv == null || pv.ViewID == 0) return;
            cb.OnPlayerEnteredRoom(e.Player);
        }
    }

    // W15: the join-time ResetPhotonViewsOnSerialize ran before the joiner had views, and sleeping objects
    // send nothing afterwards. One full resend per joiner, merged when joiners finish close together (R12).
    internal sealed class WorldSerializeResetStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        // Stays last: it is a broadcast (every view resends in full to everyone), so it runs once, after every replay
        // that could still change an object on the joiner.
        public int Order => 999;
        public string Name => "World.SerializeReset";

        private static float _lastReset = -100f;

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            yield return () =>
            {
                float now = Time.realtimeSinceStartup;
                if (now - _lastReset < 1f) return;
                _lastReset = now;
                PhotonNetwork.ResetPhotonViewsOnSerialize();
            };
        }
    }
}
