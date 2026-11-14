using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Barriers;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    /// <summary>
    /// Host half of the voice-Start race (Client/VoiceJoinerFixes.cs VoiceLinkedBeforeStart is the modded half), for VANILLA
    /// joiners. A player S who joined during this level has [S Voice 202 ... S's UpdateMyPlayerVoiceChat] close together in the
    /// room cache. A later joiner J that replays both in one PUN dispatch links S's voice before the new Voice object's Start
    /// runs (acs/PlayerAvatar.cs:646-684), then Start puts it on the lobby (spectate) mixer (acs/PlayerVoiceChat.cs:476-493,
    /// :492), and VoiceChatFetch never runs again (:648). A living J then cannot hear a living S until the next level.
    ///
    /// The only network path that puts a living avatar's voice back on the living mixer on a vanilla client is ReviveRPC
    /// (MasterOnlyRPC, acs/PlayerAvatar.cs:1759-1812, ToggleMixer(false) at :1809-1812). So once J has provably processed its
    /// whole cache (its own LoadingLevelAnimationCompletedRPC arrived: the animation starts only after Generated, and
    /// GenerateDoneApply set DispatchTimeBudget 0 before that, acs/LevelGenerator.cs:2779-2786, so the rest of the queue was
    /// dispatched frames earlier and every replayed Voice's Start has run), the host sends J alone, uncached:
    ///   ReviveRPC(false) then SpawnRPC(current pose) on S's avatar view, for each living S whose Voice woke up this level.
    /// ReviveRPC moves J's copy to S's parked death head (physDisabledPosition, far away; its camera transition is rejected,
    /// acs/SemiFunc.cs:3145), plays the revive effect there, sets the living mixer; SpawnRPC puts the copy back. Done behind
    /// J's held loading screen (HostHold) where possible; the Joined-stage fallback covers a joiner that was not held (and the
    /// truck, which is never held). Cosmetic cost on J's copy only: ReviveRPC also plays the crawl pose, the crouch collider
    /// and the green heal tint (acs/PlayerAvatar.cs:1813-1818, PlayerAvatarVisuals.cs:971-993). The tint fades in ~0.4 s; the
    /// pose and collider last until S's next changed stream packet (any movement or look), which the host cannot force.
    /// Policy exception 4 (docs/DESIGN.md), behind Cfg.VoiceMixerRepair. Never buffered, never to the avatar's owner.
    ///
    /// Death race: S's own PlayerDeathRPC goes S -> J directly and can reach J before the host's ReviveRPC, which would then
    /// undo the death on J. When the host sees S die shortly after a repair, it sends J S's PlayerDeathRPC again
    /// (MasterAndOwnerOnlyRPC, :1576-1579; on a non-owned copy it only sets deadSet and plays the build-up sound).
    /// </summary>
    internal static class VoiceMixerRepair
    {
        /// <summary>A repair this recent (seconds) makes the host re-send a death of the repaired player to that joiner.</summary>
        private const float DeathWindow = 3f;

        // Voice owner actor -> JoinTracker.LevelSerial of the level in which that voice ran Awake on the host.
        private static readonly Dictionary<int, int> LateVoice = new Dictionary<int, int>();
        // (joiner actor, avatar view id) -> time of the repair, this level only.
        private static readonly Dictionary<(int joiner, int view), float> RepairAt = new Dictionary<(int, int), float>();
        private static bool _hooked;

        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            // The joiner reached a newer scene: its copies were rebuilt there, so a repair sent before must go out again.
            JoinTracker.SignalsReset += e =>
            {
                if (e == null) return;
                foreach (var k in RepairAt.Keys.Where(k => k.joiner == e.Actor).ToList()) RepairAt.Remove(k);
            };
            JoinTracker.NewLevel += () =>
            {
                RepairAt.Clear();
                int level = JoinTracker.LevelSerial;
                foreach (var k in LateVoice.Where(kv => kv.Value != level).Select(kv => kv.Key).ToList()) LateVoice.Remove(k);
            };
        }

        internal static bool On => Cfg.VoiceMixerRepair != null && Cfg.VoiceMixerRepair.Value;

        /// <summary>Host: a remote voice ran Awake (its 202) during the current level, so its owner joined during this level.</summary>
        internal static void NoteVoice(PlayerVoiceChat v)
        {
            if (!Net.IsHost || v == null) return;
            var pv = v.photonView;
            if (pv == null || pv.IsMine || pv.Owner == null) return;
            var rm = RunManager.instance;
            if (rm == null || rm.voiceChats == null || !rm.voiceChats.Contains(v)) return; // destroyed as a duplicate (:463-472)
            LateVoice[pv.Owner.ActorNumber] = JoinTracker.LevelSerial;
        }

        private static bool AtRisk(PlayerAvatar a) =>
            a != null && a.photonView != null && a.photonView.Owner != null
            && LateVoice.TryGetValue(a.photonView.Owner.ActorNumber, out int level) && level == JoinTracker.LevelSerial;

        private static bool SceneOk()
        {
            // Level, shop and truck: every non-menu scene links to the living mixer (acs/PlayerAvatar.cs:678-681) and has heads
            // (acs/LevelGenerator.cs:694-705). Not the arena. The truck is never held (HostHold), so only the Joined step runs there.
            if (!Net.IsHost || SemiFunc.MenuLevel() || !(SemiFunc.RunIsLevel() || SemiFunc.RunIsShop() || SemiFunc.RunIsLobby())) return false;
            var gd = GameDirector.instance;
            // Outro: every voice goes to the lobby mixer on purpose (acs/GameDirector.cs:249-256).
            return JoinTracker.HostPlaying(gd) && !RunManager.instance.restarting;
        }

        /// <summary>Living, settled, linked on the host, head linked for joiners; not the joiner and not the host.</summary>
        private static bool Candidate(PlayerAvatar a, JoinEntry e, out string why)
        {
            why = null;
            if (a == null || a.photonView == null || a.photonView.ViewID == 0 || a.photonView.Owner == null) { why = "no view"; return false; }
            if (a.photonView.IsMine || PlayerLinks.OwnedBy(a, e.Player)) { why = "own avatar"; return false; }
            if (!Net.InRoom(a.photonView.Owner)) { why = "owner left"; return false; }
            if (!AtRisk(a)) { why = "voice older than this level"; return false; }
            if (a.deadSet || a.isDisabled) { why = "dead"; return false; }
            if (!a.voiceChatFetched || a.voiceChat == null) { why = "voice not linked yet"; return false; }
            // ReviveRPC returns before the mixer when the joiner's copy has no head (acs/PlayerAvatar.cs:1765-1770).
            if (a.playerDeathHead == null || a.playerDeathHead.spectated || !PlayerLinks.HeadLinked(a)) { why = "death head not linked"; return false; }
            return true;
        }

        internal static bool MayHaveWork(JoinEntry e)
        {
            if (e == null || e.Modded || !On || !SceneOk()) return false;
            return PlayerLinks.Others(e).Any(a => Candidate(a, e, out _));
        }

        private static bool Sent(JoinEntry e, PlayerAvatar a) => RepairAt.ContainsKey((e.Actor, a.photonView.ViewID));

        /// <summary>Both messages in one call, so the runner's per-frame budget cannot split them.</summary>
        internal static bool Send(JoinEntry e, PlayerAvatar a)
        {
            var pv = a.photonView;
            var key = (e.Actor, pv.ViewID);
            // ReviveRPC ends with RoomVolumeCheck.CheckSet() while the copy sits at the parked head (acs/PlayerAvatar.cs:1850,
            // acs/RoomVolumeCheck.cs:65-68), so for up to 0.1 s the joiner sees that player as outside the truck; its
            // TruckDoor check (every 0.5 s, acs/TruckDoor.cs:66-80) would then ask for the first extraction point while the
            // party is still in the truck. Same guard as the fog tour: drop the joiner's own requests for a moment.
            if (LateJoin.Host.Spawn.ExtractionTourGuard.Ok)
                LateJoin.Host.Spawn.ExtractionTourGuard.BlockAtLeast(e.Actor, Time.realtimeSinceStartup + 1f + JoinerRoundTrip(e));
            // acs/PlayerAvatar.cs:1752 ReviveRPC(bool _revivedByTruck); :1525 SpawnRPC(Vector3, Quaternion, bool _debug).
            if (!Net.Rpc(pv, "ReviveRPC", e.Player, false)) return false;
            RepairAt[key] = Time.realtimeSinceStartup;
            Net.Rpc(pv, "SpawnRPC", e.Player, a.transform.position, a.transform.rotation, false);
            Log.Info($"voice repair: re-applied {a.playerName}'s living voice for {e.Name}");
            return true;
        }

        private static float JoinerRoundTrip(JoinEntry e)
        {
            try { return Mathf.Clamp(2f * PhotonNetwork.GetPing() / 1000f, 0f, 1f); }
            catch { return 0.3f; }
        }

        /// <summary>One pass over every other avatar. <paramref name="settled"/>: skip (and report) avatars mid-tumble or riding.</summary>
        internal static IEnumerable<Action> Pass(JoinEntry e, bool settled, List<PlayerAvatar> retry)
        {
            foreach (var a in PlayerLinks.Others(e))
            {
                if (!SceneOk() || !Net.InRoom(e.Player)) yield break;
                if (Sent(e, a)) continue;
                if (!Candidate(a, e, out string why))
                {
                    if (AtRisk(a)) Log.Debug($"voice repair: {a.playerName} for {e.Name} skipped: {why}");
                    continue;
                }
                if (settled && (a.isTumbling || a.clientPhysRiding))
                {
                    retry?.Add(a);
                    continue;
                }
                var target = a;
                yield return () => Send(e, target);
            }
        }

        /// <summary>Host saw <paramref name="a"/> die: re-send that death to every joiner repaired within <see cref="DeathWindow"/>.</summary>
        internal static void OnDeath(PlayerAvatar a, int enemyIndex)
        {
            if (!Net.IsHost || a == null || a.photonView == null || RepairAt.Count == 0) return;
            int view = a.photonView.ViewID;
            float now = Time.realtimeSinceStartup;
            foreach (var kv in RepairAt.ToList())
            {
                if (kv.Key.view != view || now - kv.Value > DeathWindow) continue;
                RepairAt.Remove(kv.Key);
                var p = Net.PlayerByActor(kv.Key.joiner);
                if (p == null || PlayerLinks.OwnedBy(a, p)) continue;
                if (Net.Rpc(a.photonView, "PlayerDeathRPC", p, enemyIndex))
                    Log.Info($"voice repair: {a.playerName} died right after their repair for {p.NickName}; re-sent the death");
            }
        }
    }

    /// <summary>Main path: behind the held loading screen, after J's own loading animation finished (all its cache is in).</summary>
    internal sealed class VoiceMixerRepairHeldStep : ICatchUpStep
    {
        internal const string What = "voice";
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 9000; // before Hold.StageEnd (10000)
        public string Name => "Players.VoiceMixerRepairHeld";

        public VoiceMixerRepairHeldStep()
        {
            VoiceMixerRepair.Hook();
            HostHold.Interest(What, VoiceMixerRepair.MayHaveWork);
        }

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (e.Modded || !VoiceMixerRepair.On) yield break;
            var token = HostHold.Acquire(e, What);
            if (token == null) yield break; // not held: the Joined step does it
            try
            {
                while (HostHold.ProofPending(e)) yield return null;
                if (!HostHold.Proven(e)) yield break; // no proof that J processed its cache: the Joined step does it
                foreach (var act in VoiceMixerRepair.Pass(e, settled: false, retry: null)) yield return act;
            }
            finally
            {
                HostHold.Done(token, 0.5f);
            }
        }
    }

    /// <summary>Fallback for a joiner that was not held (or not proven): on Joined, in plain sight, avoiding mid-tumble poses.</summary>
    internal sealed class VoiceMixerRepairJoinedStep : ICatchUpStep
    {
        private const int Tries = 6;
        private const float RetrySeconds = 0.5f;

        public CatchUpStage Stage => CatchUpStage.Joined;
        public int Order => 200; // after Players.RejoinDeath (100)
        public string Name => "Players.VoiceMixerRepairJoined";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (e.Modded || !VoiceMixerRepair.On) yield break;
            for (int i = 0; i < Tries; i++)
            {
                var retry = new List<PlayerAvatar>();
                foreach (var act in VoiceMixerRepair.Pass(e, settled: i < Tries - 1, retry: retry)) yield return act;
                if (retry.Count == 0) yield break;
                float until = Time.realtimeSinceStartup + RetrySeconds;
                while (Time.realtimeSinceStartup < until) yield return null;
            }
        }
    }

    [HarmonyPatch(typeof(PlayerVoiceChat), "Awake")]
    internal static class VoiceMixerRepairNoteVoice
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerVoiceChat __instance) => VoiceMixerRepair.NoteVoice(__instance);
    }

    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.PlayerDeathRPC))]
    internal static class VoiceMixerRepairDeathRace
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance, int enemyIndex)
        {
            if (Net.IsHost && __instance != null && __instance.deadSet) VoiceMixerRepair.OnDeath(__instance, enemyIndex);
        }
    }
}
