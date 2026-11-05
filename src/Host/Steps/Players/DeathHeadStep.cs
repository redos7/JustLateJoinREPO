using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // E-P5: death-head "seen" flag, the master's spectate override and the owner's head mode (audit [21]: without
    // SpectatedSetRPC the joiner never hears a dead player talking through their head).
    internal sealed class DeathHeadStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 150;
        public string Name => "Players.DeathHeads";

        // The joiner runs PlayerDeathDone deadTime (0.5 s) after our PlayerDeathRPC lands, and its head.Trigger() turns the
        // colliders back on (acs/PlayerDeathHead.cs:1393), which would undo an earlier OverrideSpectatedRPC.
        private const float OverrideDelay = 1.5f;

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var dead = PlayerLinks.Others(e).Where(a => a.deadSet).ToList();
            if (dead.Count == 0) yield break;

            foreach (var a in dead) yield return () => Seen(a, e);

            if (!dead.Any(a => NeedsOverride(a, e) || NeedsSpectated(a, e))) yield break;
            // Also after deaths the joiner got live ([32] skips those replays): its PlayerDeathDone must have run.
            float since = -1f;
            if (PlayerLinks.LastDeathSent(e.Actor, out float sentAt)) since = sentAt;
            foreach (var a in dead) since = Mathf.Max(since, WorldClock.At(a, "death"));
            if (since >= 0f)
            {
                while (Time.realtimeSinceStartup < since + OverrideDelay) yield return null;
            }
            foreach (var a in dead) yield return () => Override(a, e);
            float until = Time.realtimeSinceStartup + PlayerLinks.LendWait;
            foreach (var a in dead)
            {
                if (NeedsSpectated(a, e)) foreach (var wait in PlayerLinks.AwaitLendable(a, until)) yield return wait;
                yield return () => Spectated(a, e);
            }
        }

        // acs/PlayerDeathHead.cs:1854 SeenSetRPC(bool): accepts the master. serverSeen hides/shows the head on the map.
        private static void Seen(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || !a.deadSet || !PlayerLinks.HeadLinked(a, e)) return;
            var h = a.playerDeathHead;
            if (!h.triggered || !h.serverSeen) return;
            Net.Rpc(h.photonView, "SeenSetRPC", e.Player, true);
        }

        private static bool NeedsOverride(PlayerAvatar a, JoinEntry e) =>
            a != null && a.deadSet && !PlayerLinks.OwnedBy(a, e.Player) && PlayerLinks.HeadLinked(a, e) && a.playerDeathHead.overrideSpectated;

        // acs/PlayerDeathHead.cs:1650 OverrideSpectatedRPC(bool), MasterOnlyRPC, sent Others on change (:914);
        // the host sends the off edge to everyone when its timer runs out.
        private static void Override(PlayerAvatar a, JoinEntry e)
        {
            if (!NeedsOverride(a, e)) return;
            Net.Rpc(a.playerDeathHead.photonView, "OverrideSpectatedRPC", e.Player, true);
        }

        // isDisabled: the voice branch of SpectatedSetRPCLogic needs PlayerDeathDone to have run (acs/PlayerDeathHead.cs:1543).
        private static bool NeedsSpectated(PlayerAvatar a, JoinEntry e) =>
            a != null && a.deadSet && a.isDisabled && !PlayerLinks.OwnedBy(a, e.Player) && PlayerLinks.HeadLinked(a, e) && a.playerDeathHead.spectated;

        // [21]: SpectatedSetRPC(bool) / SpectatedLowEnergySetRPC(bool) are sent All on change and not buffered
        // (acs/PlayerDeathHead.cs:1467, :1570). Both check OwnerOnlyRPC against the AVATAR view (:1479, :1582) while
        // travelling on the head view, so the avatar view is lent. Only the true edges: off is the owner's to send.
        private static void Spectated(PlayerAvatar a, JoinEntry e)
        {
            if (!NeedsSpectated(a, e)) return;
            var h = a.playerDeathHead;
            if (!PlayerLinks.RpcAsOwnerOf(a.photonView, h.photonView, "SpectatedSetRPC", e.Player, true)) return;
            if (h.spectatedLowEnergy) PlayerLinks.RpcAsOwnerOf(a.photonView, h.photonView, "SpectatedLowEnergySetRPC", e.Player, true);
        }
    }

    // Audit [30], host half (vanilla joiners; Client/DeathHeadCosmetics is the modded half): the owner's buffered
    // head cosmetics / colours can be rejected on the joiner while its copy of the head is not set up yet. Resend the
    // values the host accepted. The receivers check OwnerOnlyRPC against the head view (host) before setup and the
    // avatar view after (acs/PlayerCosmetics.cs:1003-1063), so the avatar view is lent and both branches pass.
    // Idempotent for a joiner that already has them (same list keeps its objects, same colours do nothing).
    // Item 3: DeathHeadCosmeticsCache now puts a host copy in the room cache, so this lend-based resend is the fallback for
    // a cache replay split across the head's setup flip (both copies rejected) and for the particle gradient.
    // Head links are tested per joiner (item 10, PlayerLinks.HeadLinked(a, e)) in every step of this file.
    internal sealed class DeathHeadCosmeticsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 160;
        public string Name => "Players.DeathHeadCosmetics";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            // Host-owned avatars are fine: the host owns both views the receivers check.
            float until = Time.realtimeSinceStartup + PlayerLinks.LendWait;
            foreach (var a in PlayerLinks.Others(e).Where(a => !a.photonView.Owner.IsLocal))
            {
                foreach (var wait in PlayerLinks.AwaitLendable(a, until)) yield return wait; // [44]
                yield return () => Send(a, e);
            }
        }

        private static void Send(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || a.photonView == null || a.photonView.Owner == null || a.photonView.Owner.IsLocal) return;
            if (PlayerLinks.OwnedBy(a, e.Player) || !PlayerLinks.HeadLinked(a, e)) return;
            var pc = a.playerDeathHead.playerCosmetics;
            if (pc == null || pc.photonView == null || pc.photonView.ViewID == 0) return;

            // Cosmetics before colours, as the owner sends them: new cosmetic objects start uncoloured.
            if (pc.cosmeticEquippedRaw != null && pc.cosmeticEquippedRaw.Count > 0)
            {
                if (!PlayerLinks.RpcAsOwnerOf(a.photonView, pc.photonView, "SetupCosmeticsRPC", e.Player, pc.cosmeticEquippedRaw.ToArray(), false)) return;
            }

            var colors = pc.colorsEquipped;
            var meta = MetaManager.instance;
            if (colors == null || colors.Length == 0 || meta == null || meta.colors == null) return;
            if (colors.Any(c => c < 0 || c >= meta.colors.Count)) return; // never set here: do not push defaults
            // Mirror PlayerCosmetics.SetupColors: one colour for everything goes as SetupColorsAllRPC(int).
            if (colors.All(c => c == colors[0])) PlayerLinks.RpcAsOwnerOf(a.photonView, pc.photonView, "SetupColorsAllRPC", e.Player, colors[0]);
            else PlayerLinks.RpcAsOwnerOf(a.photonView, pc.photonView, "SetupColorsRPC", e.Player, (int[])colors.Clone());
        }
    }
}
