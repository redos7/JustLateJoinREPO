using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // [36]: a revive item already locked on a dead player's head. UpdatePlayerTargetRPC(int) is sent All on change only
    // (acs/ItemReviveItem.cs:495-513), so the joiner shows no spotlight, propeller or hands for up to 15 s and its later
    // ReviveParticlesRPC throws on a null playerTarget (:468-478). MasterOnlyRPC; the receiver only sets playerTarget and
    // hasTarget (:516-524), idempotent, and the host's revive timer is untouched. The joiner's next Update sees the
    // change once: frame emission and the propeller start sound. Every client Update then reads the target's head
    // transform (:377), so only a head the joiner provably has linked.
    internal sealed class ReviveTargetStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 175;
        public string Name => "Players.ReviveTarget";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || SemiFunc.RunIsShop()) yield break; // the item never targets in the shop (:497)
            foreach (var item in WorldSync.All<ItemReviveItem>()) yield return () => Send(item, e);
        }

        private static void Send(ItemReviveItem item, JoinEntry e)
        {
            if (item == null || !item.hasTarget) return;
            var pt = item.playerTarget;
            if (pt == null || !pt.isDisabled || pt.photonView == null || pt.photonView.ViewID == 0) return;
            if (PlayerLinks.OwnedBy(pt, e.Player) || JoinTracker.IsPending(pt) || !PlayerLinks.HeadLinked(pt, e)) return;
            // An int, as the game sends it (:512). ItemReviveItem.photonView is private: go through the component.
            Net.Rpc(item, "UpdatePlayerTargetRPC", e.Player, pt.photonView.ViewID);
        }
    }
}
