using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // P6: in level, shop and arena the joiner's LoadingUI.LateUpdate waits until every PlayerList avatar has
    // levelAnimationCompleted, which only PlayerAvatar.LoadingLevelAnimationCompletedRPC sets (RpcTarget.All, not buffered,
    // OwnerOnlyRPC). The flag is never reset on an avatar, so one delivery per avatar is enough.
    // Host avatar: plain targeted RPC (the host is the owner). Other avatars: ownership lend (Net.RpcAsOwner).
    // The joiner's own avatar is skipped: it finishes its own animation and sends that itself.
    // The host avatar's send can be taken over by HostHold (S2, vanilla joiners), which sends it later.
    internal sealed class LoadingReleaseStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 900;
        public string Name => "Level.LoadingRelease";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var lg = LevelGenerator.Instance;
            var gd = GameDirector.instance;
            if (lg == null || gd == null || RunManager.instance == null) yield break;
            var lvl = lg.Level;
            // Same condition as LoadingUI.LevelAnimationStart: anywhere else (truck) the joiner does not wait.
            if (lvl == null || !(SemiFunc.RunIsLevel(lvl) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl))) yield break;
            int level = JoinTracker.LevelSerial;
            int hostActor = PhotonNetwork.LocalPlayer.ActorNumber;

            var avatars = gd.PlayerList.Where(a => a != null).ToList();
            // Audit [3]: InScene can now run during the host's Start (#0). There an avatar's flag is only passed on once
            // the host's copy has it, so the joiner leaves loading with everyone else, as in vanilla. Until then the
            // owner's own RpcTarget.All send reaches the joiner live (it is in the room), and a stuck owner is covered by
            // JoinTracker.ReleaseHeldStart. One deadline for the whole step; Main sends as before.
            float until = Time.realtimeSinceStartup + Mathf.Max(0f, Cfg.GeneratedTimeout.Value);
            foreach (var avatar in avatars)
            {
                while (WaitForHostFlag(avatar, e) && Time.realtimeSinceStartup < until)
                    yield return null; // the runner waits a frame on a null action
                yield return () =>
                {
                    var pv = avatar != null ? avatar.photonView : null;
                    if (pv == null || pv.ViewID == 0 || pv.Owner == null) return;
                    if (pv.Owner.ActorNumber == e.Actor) return;
                    if (WaitForHostFlag(avatar, e)) return; // timed out in Start: leave the Once key for ReleaseHeldStart
                    // S2: HostHold may keep the host avatar's flag back while catch-up runs behind the screen; it then sends it
                    // under the same Once key (unspent here). False = nothing registered work: send as before.
                    if (pv.Owner.ActorNumber == hostActor && Barriers.HostHold.TryTake(e)) return;
                    if (!e.Once($"P6:{level}:{pv.ViewID}")) return;
                    if (pv.Owner.ActorNumber == hostActor) Net.Rpc(pv, "LoadingLevelAnimationCompletedRPC", e.Player);
                    else Net.RpcAsOwner(pv, "LoadingLevelAnimationCompletedRPC", e.Player);
                };
            }
        }

        /// <summary>The host is in its Start and its copy of this (other) avatar has not finished loading yet.</summary>
        internal static bool WaitForHostFlag(PlayerAvatar avatar, JoinEntry e)
        {
            if (avatar == null || avatar.levelAnimationCompleted) return false;
            var pv = avatar.photonView;
            if (pv == null || pv.Owner == null || (e != null && pv.Owner.ActorNumber == e.Actor)) return false;
            var gd = GameDirector.instance;
            return gd != null && gd.currentState == GameDirector.gameState.Start;
        }
    }
}
