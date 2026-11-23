using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // Map tool held out by other players (docs/sync-coverage/coverage-map.md, "Map tool" note). MapToolController sends
    // SetActiveRPC(bool) to Others only on the owner's Active edge (acs/MapToolController.cs Update), never buffered, so a
    // joiner shows every player's map tool put away until they toggle it. The host's copy of Active is what its own
    // receiver applied. OwnerOnlyRPC on the tool's own view (a child view of the avatar), so it is lent for the send;
    // the tool view has no PlayerAvatar, so the [44] voice-link wait does not apply to it.
    // The receiver only assigns Active; the joiner's Update then plays the edge locally: VisualTransform on, a head-tilt
    // impulse and SoundStart at the tool. A joiner that saw the toggle live already has Active = true: no edge, no effect.
    // Only true is sent (false is what the joiner starts with). Accepted race: an owner who puts the map away while this
    // is in flight can leave it shown on the joiner until their next toggle (cosmetic).
    internal sealed class MapToolStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 190;
        public string Name => "Players.MapTool";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || Cfg.MapToolSync == null || !Cfg.MapToolSync.Value) yield break;
            int level = JoinTracker.LevelSerial;
            foreach (var a in PlayerLinks.Others(e))
            {
                if (!Out(a)) continue;
                var avatar = a;
                yield return () => Send(avatar, e, level);
            }
        }

        private static bool Out(PlayerAvatar a) =>
            a != null && !a.isDisabled && !a.deadSet && a.mapToolController != null && a.mapToolController.Active
            && a.mapToolController.photonView != null && a.mapToolController.photonView.ViewID != 0;

        private static void Send(PlayerAvatar a, JoinEntry e, int level)
        {
            if (!Out(a) || PlayerLinks.OwnedBy(a, e.Player)) return;
            var pv = a.mapToolController.photonView;
            if (!e.Once($"MAPTOOL:{level}:{e.Attempt}:{pv.ViewID}")) return;
            // (bool), as MapToolController sends it.
            Net.RpcAsOwner(pv, "SetActiveRPC", e.Player, true);
        }
    }
}
