using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // [11]/[14]: a player already inside a walkie when the joiner arrives. UpdateInThisWalkiePlayerRPC(int) is the only
    // thing that sets inThisWalkie/someoneInThisWalkie on clients; the master sends it All, unbuffered, on enter and
    // leave only (acs/ItemWalkieTalkie.cs:211-251). Without it the joiner hears that player at their body, with no walkie
    // pitch/distortion, name, eye lines or interference (:386-560). MasterOnlyRPC; the receiver only sets those fields
    // and the text, and the joiner's next Update plays the tune-in edge once. A resend of the same occupant changes
    // nothing there (no edge), so a joiner that saw the enter live is unaffected. The host sends the leave to All.
    // Must run after World.Walkies (620) re-links the pair, hence 625 outside the players range: LinkWalkiesRPC calls
    // SetMaterial on both walkies (acs/ItemWalkieBox.cs:150-153), which resets the occupant-colour emission the edge
    // sets (acs/ItemWalkieTalkie.cs:861-869), and an edge without otherWalkie never colours the far walkie. Same
    // reliable channel and send order, so the link lands first and the edge colours both.
    internal sealed class WalkieOccupantStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 625;
        public string Name => "Players.WalkieOccupant";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var w in WorldSync.All<ItemWalkieTalkie>()) yield return () => Send(w, e);
        }

        private static void Send(ItemWalkieTalkie w, JoinEntry e)
        {
            // An unlinked walkie: the host's Update clears its occupant itself (acs/ItemWalkieTalkie.cs:342).
            if (w == null || !w.someoneInThisWalkie || w.otherWalkie == null) return;
            var occ = w.inThisWalkie;
            if (occ == null || occ.photonView == null || occ.photonView.ViewID == 0) return;
            // The joiner's own avatar cannot be inside before it joined; another joiner's is not on the joiner's list yet.
            if (PlayerLinks.OwnedBy(occ, e.Player) || JoinTracker.IsPending(occ)) return;
            // An int, as the game sends it (:240). ItemWalkieTalkie.photonView is private: go through the component.
            Net.Rpc(w, "UpdateInThisWalkiePlayerRPC", e.Player, occ.photonView.ViewID);
        }
    }
}
