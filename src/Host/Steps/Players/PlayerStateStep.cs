using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using LateJoin.Host.Barriers;

namespace LateJoin.Host.Steps
{
    // §4 E-P2, E-P1, E-P3, E-P4: health, death, tumble and tumble-wings of every other avatar, sent to the joiner only.
    internal sealed class PlayerStateStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 100;
        public string Name => "Players.State";

        /// <summary>[43] Host -> modded joiner: avatar view ids of dead players whose death is not replayed (Client/VoiceJoinerFixes).</summary>
        internal const ModChannel.Kind DeadVoices = ModChannel.Kind.DeadVoices;

        public PlayerStateStep()
        {
            // Item 10: a dead player's death replay or ghost park (this step, Generated 100) should land behind the loading
            // screen. HostHold sends the held P6 only after the Generated stage ended and 1 s after the last death replay
            // (PlayerLinks.LastDeathSent), so registering is enough; nothing here waits for Proven (each send is one message,
            // fine in plain sight as before).
            HostHold.Interest("dead players", e => Cfg.HeadSetupRepair.Value && PlayerLinks.Others(e).Any(a => a.deadSet));
        }

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var others = PlayerLinks.Others(e);

            foreach (var a in others) yield return () => Health(a, e);
            foreach (var a in others) yield return () => Death(a, e);
            foreach (var a in others) yield return () => Tumble(a, e);
            foreach (var a in others) yield return () => Wings(a, e);
        }

        // E-P2: UpdateHealthRPC is Others and not buffered (acs/PlayerHealth.cs:217). Receiver is MasterAndOwnerOnlyRPC (:505).
        private static void Health(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || PlayerLinks.OwnedBy(a, e.Player)) return;
            var h = a.playerHealth;
            // healthSet: the host itself has a real value (own Fetch, or the owner's first UpdateHealthRPC).
            if (h == null || !h.healthSet) return;
            Net.Rpc(h.photonView, "UpdateHealthRPC", e.Player, h.health, h.maxHealth, false, false);
        }

        // E-P1: PlayerDeathRPC is All and not buffered (acs/PlayerAvatar.cs:1553). On the joiner PlayerDeathDone calls
        // playerDeathHead.Trigger() after setting isDisabled (:1618, :1644); an unlinked head throws there and the avatar
        // stays a permanent ghost, and ReviveRPC refuses a headless avatar later (:1745-1749), so a revived player would
        // stay dead (and, on a vanilla joiner, muted) there. Only send when the joiner provably has the head linked.
        private static void Death(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || !a.deadSet || PlayerLinks.OwnedBy(a, e.Player)) return;
            // Item 10: per joiner. After a link repair only joiners whose cache held the repaired SetupRPC have the head.
            bool linked = PlayerLinks.HeadLinked(a, e);
            // Audit [32]: the receiver has no deadSet guard, so a death the joiner already got live would play twice.
            // Marked by RecordPlayerDeath; no mark = not provably live = replay. Conservative: a host-started death run
            // locally just before the join event arrived may still replay once (double buildup sound), never the reverse.
            // Item 10: a live death on an unlinked head threw there too (ghost), so with the repair on that case falls
            // through to the park below.
            if (WorldSync.SeenLive(e, a, "death") && (linked || !Cfg.HeadSetupRepair.Value)) return;
            if (!linked)
            {
                // [43]: the joiner then keeps the dead player's voice spatial at the stale avatar, so an alive joiner hears
                // the dead talking. A modded joiner moves just that voice to the dead mixer and back on a revive; every
                // joiner gets the avatar parked out of the world (item 10 fallback, undone on revive).
                var pv = a.photonView;
                bool told = pv != null && pv.ViewID != 0 && ModChannel.Send(DeadVoices, new[] { pv.ViewID }, e.Player);
                bool parked = Cfg.HeadSetupRepair.Value && GhostPark.Park(a, e);
                Log.Info($"not replaying {a.playerName}'s death to {e.Name}: their death head is not linked for this joiner"
                         + (told ? "; sent their voice to the dead mixer (modded joiners)" : "")
                         + (parked ? "; parked their avatar out of sight" : ""));
                return;
            }
            // Audit [19]: a dead owner's avatar is inactive and never serialized, so the joiner's copy still sits at the
            // origin (start room) and the death effects would go off there. Place it first: SpawnRPC(Vector3, Quaternion,
            // bool) is MasterOnlyRPC (acs/PlayerAvatar.cs:1511-1513) and skips PlayerController for a non-owned view.
            // Same view, same reliable channel, so it lands before the death.
            Net.Rpc(a.photonView, "SpawnRPC", e.Player, a.transform.position, a.transform.rotation, false);
            if (Net.Rpc(a.photonView, "PlayerDeathRPC", e.Player, -1)) PlayerLinks.MarkDeathSent(e.Actor);
        }

        // E-P3: TumbleSetRPC is All, MasterOnlyRPC (acs/PlayerTumble.cs:808); TumbleOverrideRPC is MasterAndOwnerOnly (:627).
        // Both dereference tumble.playerAvatar on the receiver, so the tumble must be linked there.
        private static void Tumble(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || a.deadSet || a.isDisabled || PlayerLinks.OwnedBy(a, e.Player)) return;
            var t = a.tumble;
            if (t == null || (!t.isTumbling && !t.tumbleOverride)) return;
            if (!PlayerLinks.TumbleLinked(a)) return;
            // _playerInput false: true only adds the launch sound/effect on the receiver.
            if (t.isTumbling) Net.Rpc(t.photonView, "TumbleSetRPC", e.Player, true, false, t.tumbleStateRevision);
            if (t.tumbleOverride) Net.Rpc(t.photonView, "TumbleOverrideRPC", e.Player, true);
        }

        // E-P4: edge-triggered, MasterOnlyRPC (acs/PlayerAvatar.cs:2060); the host sends the off edge to All later.
        private static void Wings(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || a.deadSet || a.isDisabled || PlayerLinks.OwnedBy(a, e.Player)) return;
            if (!a.upgradeTumbleWingsVisualsActive) return;
            Net.Rpc(a.photonView, "UpgradeTumbleWingsVisualsActiveRPC", e.Player, true, a.upgradeTumbleWingsVisualsPink);
        }
    }
}
