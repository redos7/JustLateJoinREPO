using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // Gap [1], host side (works for vanilla joiners): EnemyParent.Setup is the only caller of Enemy.PlayerAdded, and on a
    // client it waits for SetupDone, which only the EnemyParent serializer carries (acs/EnemyParent.cs:108-137, :468-481).
    // When that lands after the joiner's own GenerateDoneApply, Setup skips EnemiesSpawned++ and the cached
    // EnemySpawnTargetRPC(N) keeps EnemiesSpawned >= EnemiesSpawnTarget false, so nobody is ever registered: the joiner's
    // EnemyOnScreen.Logic waits on an empty OnScreenPlayer for the whole level and never reports its gaze to the host.
    //
    // 1. A targeted EnemySpawnTargetRPC(0) (MasterOnlyRPC; assigns the target, then EnemySpawnReady, a no-op for a target
    //    of 0, acs/LevelGenerator.cs:2813-2830). It lands after the cached EnemySpawnTargetRPC(N). From then on every Setup
    //    that completes on the joiner, before or after Generated, registers the whole PlayerList with every spawned enemy
    //    (PlayerAdded is a TryAdd). The target is not read anywhere else on a client.
    // 2. One resend of SetupDone: only the EnemyParent views are reset (not the whole room, unlike W15), so the joiner's
    //    waiting Setups complete now, behind the RPC (same channel, reliable copy follows). At Generated the joiner's
    //    PlayerList holds its own avatar (NetworkManager.Start) and every cached one, so Logic never meets a missing key.
    //    Other machines only re-assign a SetupDone they already have. The resend reaches every client, so each other
    //    pending joiner already in this level's scene gets the same RPC(0) first: one still short of its own 740 would
    //    otherwise complete its waiting Setups unregistered on this resend, with nothing left for its own step to re-run.
    // A Setup that already completed without registering cannot be re-run from the host; the modded joiner covers that
    // itself (Client/EnemyJoinerRegistration). Known cost on a vanilla joiner: an avatar that appears after its
    // registration (a later joiner's) is never added, so its EnemyOnScreen.Logic throws once and stops, and the host keeps
    // the last OnScreen it reported (possibly true) until the enemy respawns. Vanilla clients already have that on any
    // late join; before this step the joiner reported nothing (stuck false) instead.
    internal sealed class EnemySyncRegistrationStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 740;
        public string Name => "EnemySync.Registration";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var lg = LevelGenerator.Instance;
            var ed = EnemyDirector.instance;
            if (lg == null || ed == null || ed.enemiesSpawned == null || ed.enemiesSpawned.Count == 0) yield break;

            bool sent = false;
            yield return () => sent = lg != null && Net.Rpc(lg.PhotonView, "EnemySpawnTargetRPC", e.Player, 0);
            yield return () =>
            {
                if (!sent || EnemyDirector.instance == null) return;
                // Others in this level's scene have had the cached RPC(N) dispatched, so RPC(0) lands after it there too.
                foreach (var o in JoinTracker.Entries.ToList())
                {
                    if (o == e || o.Player == null || o.Phase < JoinPhase.InScene || o.LevelSerial != JoinTracker.LevelSerial) continue;
                    if (LevelGenerator.Instance != null) Net.Rpc(LevelGenerator.Instance.PhotonView, "EnemySpawnTargetRPC", o.Player, 0);
                }
                int n = 0;
                foreach (var ep in EnemyDirector.instance.enemiesSpawned.ToList())
                {
                    var pv = ep != null ? ep.photonView : null;
                    if (pv == null || pv.ViewID == 0 || !pv.IsMine) continue;
                    pv.lastOnSerializeDataSent = null; // what PhotonNetwork.ResetPhotonViewsOnSerialize does, for this view only
                    n++;
                }
                Log.Debug($"enemy registration for {e.Name}: SetupDone resent for {n} enemies");
            };
        }
    }
}
