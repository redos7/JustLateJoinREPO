using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    /// <summary>
    /// Item 10 fallback ([43], Cfg.HeadSetupRepair): a dead player whose death head the joiner provably has not linked
    /// cannot be shown dead there (PlayerDeathDone throws at playerDeathHead.Trigger, acs/PlayerAvatar.cs:1644), so the
    /// joiner would keep a standing ghost with a live, spatial voice. Instead the host moves only the joiner's copy of that
    /// avatar out of the world: SpawnRPC(Vector3, Quaternion, bool) is MasterOnlyRPC and, on a view the joiner does not own,
    /// only sets rb, transform, client and visual positions (acs/PlayerAvatar.cs:1510-1541). A dead owner's avatar is inactive
    /// and never serializes (PUN skips inactive views), so the copy stays at physDisabledPosition with its voice and name tag.
    /// Mandatory undo: every parked copy is sent back to the live pose when the host runs ReviveRPC for that player (the
    /// joiner's own ReviveRPC refuses a headless avatar, :1745-1749, so it would otherwise stay parked). Records are per
    /// (avatar view, joiner actor) and survive the joiner's Joined; cleared on level change, skipped for players who left.
    /// Normal games never park: only PlayerStateStep (a late joiner's catch-up) calls <see cref="Park"/>.
    /// </summary>
    internal static class GhostPark
    {
        // avatar ViewID -> joiner actors whose copy is parked
        private static readonly Dictionary<int, HashSet<int>> Parked = new Dictionary<int, HashSet<int>>();

        static GhostPark()
        {
            JoinTracker.NewLevel += () => Parked.Clear();
        }

        internal static bool Park(PlayerAvatar a, JoinEntry e)
        {
            if (!Net.IsHost || a == null || e == null || !a.deadSet) return false;
            var pv = a.photonView;
            var am = AssetManager.instance;
            if (pv == null || pv.ViewID == 0 || am == null || PlayerLinks.OwnedBy(a, e.Player)) return false;
            // Record first: whatever happens to this send, a revive must send the copy back.
            if (!Parked.TryGetValue(pv.ViewID, out var actors)) Parked[pv.ViewID] = actors = new HashSet<int>();
            actors.Add(e.Actor);
            return Net.Rpc(pv, "SpawnRPC", e.Player, am.physDisabledPosition, a.transform.rotation, false);
        }

        /// <summary>The host ran ReviveRPC for <paramref name="a"/>: send every parked copy back to the live pose.</summary>
        internal static void Unpark(PlayerAvatar a)
        {
            var pv = a != null ? a.photonView : null;
            if (pv == null || !Parked.TryGetValue(pv.ViewID, out var actors)) return;
            Parked.Remove(pv.ViewID);
            if (!Net.IsHost) return;
            // ReviveRPC has already placed the host's copy (base.transform.position = position, :1771-1776).
            Vector3 pos = a.transform.position;
            Quaternion rot = a.transform.rotation;
            foreach (int actor in actors)
            {
                var p = Net.PlayerByActor(actor);
                if (p == null) continue;
                if (Net.Rpc(pv, "SpawnRPC", p, pos, rot, false)) Log.Info($"{a.playerName} was revived: brought their avatar back for {p.NickName}");
            }
        }
    }

    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.ReviveRPC))]
    internal static class GhostParkUndoOnRevive
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            // ReviveRPC returns early (head missing, not master) without clearing deadSet: nothing to undo then.
            if (Net.IsHost && __instance != null && !__instance.deadSet) GhostPark.Unpark(__instance);
        }
    }
}
