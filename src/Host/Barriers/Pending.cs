using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Host.Barriers
{
    internal static class Pending
    {
        /// <summary>
        /// Host: the room has players, at least one of them is missing from <paramref name="ready"/>, and every
        /// missing one is a pending late joiner. Iterates the room exactly like the vanilla checks do.
        /// False whenever there is no pending joiner, so relaxers keep vanilla results then.
        /// </summary>
        internal static bool OnlyPendingMissing(List<Player> ready, bool skipLocal = false)
        {
            if (ready == null || !Net.IsHost || !JoinTracker.AnyPending) return false;
            var room = PhotonNetwork.CurrentRoom;
            if (room == null || room.PlayerCount == 0) return false;
            bool anyMissing = false;
            foreach (var p in room.Players.Values)
            {
                if (skipLocal && p.IsLocal) continue;
                if (ready.Contains(p)) continue;
                if (!JoinTracker.IsPending(p)) return false;
                anyMissing = true;
            }
            return anyMissing;
        }

        /// <summary>
        /// The arena and truck relaxers (ArenaPending, TruckPending) decide outcomes (game over, crown, winner, departure)
        /// rather than only releasing a wait. Single gate so they can be wired to one config switch.
        /// </summary>
        internal static bool OutcomeRelaxers => Cfg.IgnorePendingInArenaAndTruck.Value;

        /// <summary>
        /// Host: a pending joiner that cannot be playing this level: excluded (a phase timed out), not yet Generated here, or
        /// its avatar still behind the loading screen. A Generated joiner whose loading animation completed is already in
        /// Main and playing (only its Joined/voice signal is missing, see JoinTracker.OnNewLevelScene), so alive counts and
        /// the truck must treat it like any other player, as vanilla does. False for non-pending avatars.
        /// </summary>
        internal static bool CannotPlay(PlayerAvatar a, out JoinEntry entry)
        {
            entry = null;
            if (a == null || a.photonView == null || !Net.IsHost) return false;
            entry = JoinTracker.Get(a.photonView.Owner);
            if (entry == null) return false;
            if (entry.Phase < JoinPhase.Generated || !a.levelAnimationCompleted) return true;
            // The joiner's own loading-done RPC is the evidence it reached Main. Without it, a timed-out joiner or one
            // whose flag the host lent (it may still be behind its loading screen) cannot be playing.
            return entry.OwnLoadDoneAt < 0f && (entry.Excluded || entry.LoadingLent);
        }

        internal static bool CannotPlay(PlayerAvatar a) => CannotPlay(a, out _);

        /// <summary>
        /// Host: the avatars of pending joiners that cannot play (<see cref="CannotPlay(PlayerAvatar)"/>) that a vanilla alive
        /// count (PlayerList minus isDisabled) still counts as alive, but only when ignoring them changes that count's outcome:
        /// at least one other player (real or playing) and none of them alive, or, with <paramref name="lastAlive"/>, exactly
        /// one alive out of two or more. With <paramref name="soloIfExcluded"/> as well, also one alive out of exactly one,
        /// but only when every flipped joiner is Excluded (timed out), so a joiner that is merely loading is not beaten to the
        /// crown. Null otherwise, and on a null avatar (vanilla would throw there; leave it alone). Such a joiner cannot die
        /// through PlayerHealth.Hurt, which only runs on its owner in gameState.Main (acs/PlayerHealth.cs:399-402); a
        /// host-driven PlayerAvatar.PlayerDeath can still disable it (acs/PlayerAvatar.cs:1544-1571).
        /// </summary>
        internal static List<PlayerAvatar> AliveFlip(List<PlayerAvatar> avatars, bool lastAlive = false, bool soloIfExcluded = false)
        {
            if (avatars == null || !Net.IsHost || !JoinTracker.AnyPending) return null;
            List<PlayerAvatar> flip = null;
            int real = 0, realAlive = 0;
            bool allExcluded = true;
            foreach (var a in avatars)
            {
                if (a == null) return null;
                if (CannotPlay(a, out var entry))
                {
                    if (!a.isDisabled)
                    {
                        (flip ??= new List<PlayerAvatar>()).Add(a);
                        if (!entry.Excluded) allExcluded = false;
                    }
                    continue;
                }
                real++;
                if (!a.isDisabled) realAlive++;
            }
            if (flip == null || real == 0) return null;
            if (realAlive == 0) return flip;
            if (lastAlive && realAlive == 1 && (real >= 2 || (soloIfExcluded && allExcluded))) return flip;
            return null;
        }

        /// <summary>Host: every pending avatar that cannot play (<see cref="CannotPlay(PlayerAvatar)"/>) and is not disabled. Null when there is none.</summary>
        internal static List<PlayerAvatar> AlivePending(List<PlayerAvatar> avatars)
        {
            if (avatars == null || !Net.IsHost || !JoinTracker.AnyPending) return null;
            List<PlayerAvatar> flip = null;
            foreach (var a in avatars)
                if (a != null && !a.isDisabled && CannotPlay(a)) (flip ??= new List<PlayerAvatar>()).Add(a);
            return flip;
        }

        /// <summary>Marks the avatars disabled for one vanilla call. Pair with <see cref="Restore"/> in a finalizer.</summary>
        internal static void Disable(List<PlayerAvatar> flip)
        {
            if (flip == null) return;
            foreach (var a in flip) a.isDisabled = true;
        }

        /// <summary>Undoes <see cref="Disable"/>. Never throws.</summary>
        internal static void Restore(List<PlayerAvatar> flipped, string what)
        {
            if (flipped == null) return;
            foreach (var a in flipped)
            {
                try { if (a != null) a.isDisabled = false; }
                catch (Exception e) { Log.Warn(what + " restore failed: " + e.GetBaseException().Message); }
            }
        }

        private static readonly Dictionary<string, int> _noted = new Dictionary<string, int>();

        /// <summary>Logs once per barrier per level that it stopped waiting for pending joiners.</summary>
        internal static void Note(string barrier)
        {
            int level = JoinTracker.LevelSerial;
            if (_noted.TryGetValue(barrier, out var l) && l == level) return;
            _noted[barrier] = level;
            Log.Info($"{barrier}: not waiting for pending late joiners");
        }
    }
}
