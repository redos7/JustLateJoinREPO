using System.Collections.Generic;
using LateJoin.Core;
using LateJoin.Host.Gate;
using Photon.Realtime;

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

    /// <summary>
    /// Which other players are still on their loading screen while this machine is already in the level. The host knows from
    /// JoinTracker. A client that runs the mod knows who entered the room after its level scene started; the rest it reads
    /// from messages every client gets (ModulesReadyRPC, the voice link that is only sent from gameState.Main).
    /// </summary>
    internal static class LoadingPlayers
    {
        // Clients only: actors that entered while this machine was in the current level.
        private static readonly HashSet<int> Entered = new HashSet<int>();

        internal static void OnEntered(Player p)
        {
            if (p == null || p.IsLocal || Cfg.ClientFixes == null || !Cfg.ClientFixes.Value) return;
            Entered.Add(p.ActorNumber);
        }

        internal static void OnLeft(Player p)
        {
            if (p != null) Entered.Remove(p.ActorNumber);
        }

        internal static void Clear() => Entered.Clear();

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

            if (!Entered.Contains(owner.ActorNumber)) return LoadStage.None;
            var lg = LevelGenerator.Instance;
            bool built = lg != null && lg.ModulesReadyPlayerList != null && lg.ModulesReadyPlayerList.Contains(owner);
            return built ? LoadStage.Loaded : LoadStage.Building;
        }

        /// <summary>Is this player, who is done loading, connected to the voice chat? Null while they are still loading or
        /// this machine is not in the voice chat itself. The voice link that ends the loading does not say it: the game sends
        /// that over the normal room, also when their voice client never reached the voice server.</summary>
        internal static bool? InVoice(PlayerAvatar a)
        {
            if (a == null || a.photonView == null || a.voiceChatPhotonViewID <= 0) return null;
            return VoiceServerWatch.InVoice(a.photonView.OwnerActorNr);
        }
    }
}
