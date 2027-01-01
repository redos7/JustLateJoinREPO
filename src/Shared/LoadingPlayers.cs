using System.Collections.Generic;
using LateJoin.Core;
using LateJoin.Host.Barriers;
using LateJoin.Host.Gate;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Shared
{
    internal enum LoadStage
    {
        /// <summary>Not loading (or not known to be).</summary>
        None,
        /// <summary>Their level scene is not up yet, or the host is not ready for them.</summary>
        Loading,
        /// <summary>Building the level.</summary>
        Building,
        /// <summary>Level built; spawning in or on the last part of the loading screen.</summary>
        Loaded,
        /// <summary>Host only: a load phase timed out.</summary>
        Stuck,
    }

    /// <summary>What a loading player is doing right now, or what is wrong.</summary>
    internal enum LoadNote
    {
        None,
        OpeningLevel,
        WaitingForHost,
        PlacingRooms,
        SpawningIn,
        /// <summary>Host only: their loading screen is held while the catch-up runs behind it.</summary>
        CatchingUp,
        Entering,
        /// <summary>Host only, as the two below: their game sends almost nothing.</summary>
        VerySlow,
        /// <summary>Their game has sent nothing for LoadInfo.Silent seconds.</summary>
        NoSignal,
        TimedOut,
    }

    internal struct LoadInfo
    {
        internal LoadNote Note;
        /// <summary>Since they entered the room.</summary>
        internal int Seconds;
        internal int Silent;
    }

    /// <summary>
    /// Which other players are still on their loading screen while this machine is already in the level. The host knows from
    /// JoinTracker. A client that runs the mod knows who entered the room after its level scene started; the rest it reads
    /// from messages every client gets (ModulesReadyRPC, the voice link that is only sent from gameState.Main).
    /// </summary>
    internal static class LoadingPlayers
    {
        // Clients only: actors that entered while this machine was in the current level, and when (realtime).
        private static readonly Dictionary<int, float> Entered = new Dictionary<int, float>();

        // Avatars of this level that were seen walking before their voice link arrived.
        private static readonly HashSet<PlayerAvatar> Walked = new HashSet<PlayerAvatar>();

        internal static void OnEntered(Player p)
        {
            // Not gated on Client.Fixes: the plate and the spawn hold have their own switches.
            if (p == null || p.IsLocal) return;
            Entered[p.ActorNumber] = Time.realtimeSinceStartup;
        }

        internal static void OnLeft(Player p)
        {
            if (p != null) Entered.Remove(p.ActorNumber);
        }

        internal static void Clear()
        {
            Entered.Clear();
            Walked.Clear();
        }

        internal static bool IsLoading(PlayerAvatar a) => Stage(a) != LoadStage.None;

        internal static LoadStage Stage(PlayerAvatar a)
        {
            if (a == null || a.photonView == null) return LoadStage.None;
            // acs/PlayerAvatar.cs:848-867: sent once per avatar, only from gameState.Main. They are playing.
            if (a.voiceChatPhotonViewID > 0) return LoadStage.None;
            var owner = a.photonView.Owner;
            if (owner == null || owner.IsLocal) return LoadStage.None;

            if (Net.IsHost)
            {
                var e = JoinTracker.Get(owner);
                if (e == null) return LoadStage.None;
                if (e.Excluded) return LoadStage.Stuck;
                if (e.AwaitingHostGenerated || e.Phase < JoinPhase.InScene) return LoadStage.Loading;
                return e.Phase < JoinPhase.ModulesReady ? LoadStage.Building : LoadStage.Loaded;
            }

            if (!Entered.ContainsKey(owner.ActorNumber)) return LoadStage.None;
            var lg = LevelGenerator.Instance;
            bool built = lg != null && lg.ModulesReadyPlayerList != null && lg.ModulesReadyPlayerList.Contains(owner);
            return built ? LoadStage.Loaded : LoadStage.Building;
        }

        /// <summary>
        /// <see cref="Stage"/> for the status plate: also over once the player was seen walking, which their game only does in
        /// gameState.Main (acs/PlayerController.cs:662-667). Usually the voice link says so first, but it can come late or never
        /// (no voice object on their side), and then they would run around as LOADED or STUCK. Only for the plate: what the
        /// host still holds back or sends to a loading player goes by Stage and JoinTracker. Call it every frame, so that a
        /// short step is not missed.
        /// </summary>
        internal static LoadStage ShownStage(PlayerAvatar a)
        {
            var stage = Stage(a);
            if (stage == LoadStage.None) return LoadStage.None;
            if (a.isMoving) Walked.Add(a);
            return Walked.Contains(a) ? LoadStage.None : stage;
        }

        /// <summary>The details behind <see cref="Stage"/>, for a player whose stage is not None.</summary>
        internal static LoadInfo Info(PlayerAvatar a, LoadStage stage)
        {
            var info = new LoadInfo();
            var owner = a != null && a.photonView != null ? a.photonView.Owner : null;
            if (owner == null || stage == LoadStage.None) return info;
            float now = Time.realtimeSinceStartup;

            if (!Net.IsHost)
            {
                if (Entered.TryGetValue(owner.ActorNumber, out float at)) info.Seconds = (int)(now - at);
                info.Note = stage == LoadStage.Building ? LoadNote.PlacingRooms
                    : a.levelAnimationCompleted ? LoadNote.Entering : LoadNote.SpawningIn;
                return info;
            }

            var e = JoinTracker.Get(owner);
            if (e == null) return info;
            info.Seconds = (int)(now - e.EnteredAt);
            var pace = JoinDiagnostics.PaceOf(e.Actor, out float value);
            if (pace == JoinDiagnostics.Pace.Frozen) { info.Note = LoadNote.NoSignal; info.Silent = (int)value; }
            else if (e.Excluded) info.Note = LoadNote.TimedOut;
            else if (pace == JoinDiagnostics.Pace.Crawling) info.Note = LoadNote.VerySlow;
            else if (e.AwaitingHostGenerated) info.Note = LoadNote.WaitingForHost;
            else if (e.Phase < JoinPhase.InScene) info.Note = LoadNote.OpeningLevel;
            else if (e.Phase < JoinPhase.ModulesReady) info.Note = LoadNote.PlacingRooms;
            else if (e.Phase < JoinPhase.Generated) info.Note = LoadNote.SpawningIn;
            else info.Note = HostHold.Holding(e) ? LoadNote.CatchingUp : LoadNote.Entering;
            return info;
        }

        /// <summary>The player muted their own microphone (the game's mute key).</summary>
        internal static bool Muted(PlayerAvatar a) => a != null && a.voiceChatFetched && a.voiceChat != null && a.voiceChat.toggleMute;

        /// <summary>Is this player, who is done loading, connected to the voice chat? Null when this machine is not in the
        /// voice chat itself. The voice link that ends the loading does not say it: the game sends that over the normal room,
        /// also when their voice client never reached the voice server.</summary>
        internal static bool? InVoice(PlayerAvatar a)
        {
            if (a == null || a.photonView == null) return null;
            return VoiceReachesUs(a) ? true : VoiceServerWatch.InVoice(a.photonView.OwnerActorNr);
        }

        /// <summary>Their microphone's stream is connected to their voice object on this machine, so we hear them when they
        /// speak. Photon removes the stream when they leave the voice chat.</summary>
        private static bool VoiceReachesUs(PlayerAvatar a)
        {
            var voice = a.voiceChatFetched ? a.voiceChat : null;
            if (voice == null && RunManager.instance != null)
            {
                // Not linked to the avatar yet: by its owner.
                foreach (var v in RunManager.instance.voiceChats)
                {
                    if (v == null || v.photonView == null || v.photonView.OwnerActorNr != a.photonView.OwnerActorNr) continue;
                    voice = v;
                    break;
                }
            }
            return voice != null && voice.speaker != null && voice.speaker.IsLinked;
        }
    }
}
