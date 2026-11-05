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
