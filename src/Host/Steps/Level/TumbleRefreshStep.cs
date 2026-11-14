using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // Item 21 (cosmetic): PlayerTumble.SetupDone reads the owner's tumbleLaunch from StatsManager once
    // (acs/PlayerTumble.cs:150-167). On a joiner it runs from the host's cached SetupRPC (OthersBuffered, :144), which replays
    // before E1, so every tumble reads 0. Clients only use tumbleLaunch for the launch sound and jump effect (:852-858); the
    // launch force is applied on the master with the host's value. Re-send SetupRPC(int avatarViewID) [MasterOnlyRPC]
    // (this build: acs/PlayerTumble.cs:181-201, same argument vanilla sends at :144) to the joiner after E1 (Level.Stats, 100), before Level.LoadingRelease (900): it runs SetupDone again with
    // the stats now in place. SetupDone is a re-setup (colliders off, parent, sounds, hurt-collider owner, launch level):
    // skipped while the host sees that player tumbling, where turning the colliders off would be wrong.
    // Joiner only, once per view per level; the host's copy and everyone else's are untouched.
    internal sealed class TumbleRefreshStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 150;
        public string Name => "Players.TumbleRefresh";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || Cfg.TumbleRefresh == null || !Cfg.TumbleRefresh.Value) yield break;
            var gd = GameDirector.instance;
            if (gd == null) yield break;
            int level = JoinTracker.LevelSerial;

            foreach (var avatar in gd.PlayerList.Where(x => x != null).ToList())
            {
                yield return () =>
                {
                    var t = avatar != null ? avatar.tumble : null;
                    if (t == null || !t.setup || t.isTumbling || t.playerAvatar != avatar) return;
                    var pv = t.photonView;
                    var owner = avatar.photonView != null ? avatar.photonView.Owner : null;
                    if (pv == null || pv.ViewID == 0 || owner == null || !Net.InRoom(owner)) return; // SetupRPC deactivates a tumble whose owner left (:189-196)
                    int avatarView = avatar.photonView.ViewID;
                    // SetupDone's TumbleLaunchFetch waits for the steamID itself (:166-177), so no id is needed here.
                    if (avatarView == 0 || !e.Once($"tumble:{level}:{pv.ViewID}")) return;
                    Net.Rpc(pv, "SetupRPC", e.Player, avatarView);
                };
            }
        }
    }
}
