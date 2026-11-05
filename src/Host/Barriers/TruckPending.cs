using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Barriers
{
    // Audit [6]: the truck leaves only once every non-disabled avatar is in it or self-destructed. A pending joiner's
    // avatar (spawned NearHost, or the host's copy standing anywhere outside) is neither: it cannot move, and the
    // "destroying slackers" self-destruct is a Hurt on its owner, dropped outside gameState.Main
    // (acs/ChatManager.cs:770-772, 834-841, acs/PlayerHealth.cs:399-402). The level would never end.
    // The departure is decided on the host (GotoPage, PlayerChatBoxStateUpdate are master-only), so host patches suffice.

    // SemiFunc.PlayersAllInTruck (acs/SemiFunc.cs:1716-1725): used by the truck screen (TruckScreenText.cs:550, :586)
    // and the truck door. Turns a vanilla false into true only when every avatar outside is a pending joiner, so the
    // truck goes straight to LockedStartingTruck without a pointless slacker page. A pending joiner that is already
    // playing (Pending.CannotPlay false) can walk in and counts like any other player.
    [HarmonyPatch(typeof(SemiFunc), nameof(SemiFunc.PlayersAllInTruck))]
    internal static class AllInTruckIgnoresPending
    {
        [HarmonyPostfix]
        private static void Postfix(ref bool __result)
        {
            try
            {
                if (__result || !Net.IsHost || !JoinTracker.AnyPending || !Pending.OutcomeRelaxers) return;
                var gd = GameDirector.instance;
                if (gd == null) return;
                bool pendingOutside = false;
                foreach (var a in gd.PlayerList)
                {
                    if (a == null) return;
                    if (a.isDisabled) continue;
                    if (Pending.CannotPlay(a))
                    {
                        if (a.RoomVolumeCheck == null || !a.RoomVolumeCheck.inTruck) pendingOutside = true;
                        continue;
                    }
                    if (a.RoomVolumeCheck == null || !a.RoomVolumeCheck.inTruck) return; // a real player is outside
                }
                if (!pendingOutside) return;
                __result = true;
                Pending.Note("Truck all-in check");
            }
            catch (Exception e) { Log.Warn("truck all-in relax failed: " + e.GetBaseException().Message); }
        }
    }

    // TruckScreenText.PlayerSelfDestruction (acs/TruckScreenText.cs:375-401): after SelfDestructPlayersOutsideTruckRPC the
    // truck starts once every non-disabled avatar is in the truck or self-destruct-prevented. Pending avatars that cannot
    // play are marked disabled for this one call (restored in the finalizer), so the truck starts once the players who
    // can play are in or dead.
    [HarmonyPatch(typeof(TruckScreenText), "PlayerSelfDestruction")]
    internal static class SelfDestructIgnoresPending
    {
        [HarmonyPrefix]
        private static void Prefix(TruckScreenText __instance, bool __runOriginal, out List<PlayerAvatar> __state)
        {
            __state = null;
            try
            {
                if (!__runOriginal || __instance == null || !__instance.selfDestructingPlayers) return;
                if (!Net.IsHost || !JoinTracker.AnyPending || !Pending.OutcomeRelaxers) return;
                var gd = GameDirector.instance;
                if (gd == null) return;
                var flip = Pending.AlivePending(gd.PlayerList);
                if (flip == null) return;
                __state = flip;
                Pending.Disable(flip);
                Pending.Note("Truck departure check");
            }
            catch (Exception e)
            {
                Log.Warn("truck departure relax failed: " + e.GetBaseException().Message);
                Pending.Restore(__state, "truck departure");
                __state = null;
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(List<PlayerAvatar> __state) => Pending.Restore(__state, "truck departure");
    }
}
