using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Barriers
{
    // Audit [1]/[3]: the arena (game over after a failed level) has its own alive counts, and vanilla's all-dead check
    // skips it (acs/RunManager.cs:267), so P7 does too. A joiner carried over while pending, or stuck and excluded,
    // keeps an avatar in PlayerList that cannot die through Hurt (it runs only on its owner in Main,
    // acs/PlayerHealth.cs:399-402). In the crown arena Hurt is the only way to die, so the game over and the crown never
    // come and the whole room stays in the arena until that joiner leaves.
    // Same pattern as P7: only when it changes the outcome (no other player alive, or one left out of two or more),
    // the avatars of pending joiners that cannot play (Pending.CannotPlay: excluded, not Generated, or still behind the
    // loading screen) are marked disabled for this one call and restored in the finalizer, which always runs. A pending
    // joiner that is already playing counts like any other player.
    // One real player plus only excluded joiners: Arena.Start counted the joiner (numberOfPlayers, acs/Arena.cs:258), so
    // the room got the crown match instead of the solo game over; the lone player gets the crown, as vanilla would give
    // it had that joiner left. A joiner that is merely still loading is not flipped in that case.

    // Arena.CrownLogic (acs/Arena.cs:624-664, host): playersAlive <= 0 -> GameOver -> ChangeLevel (:469-503);
    // playersAlive < 2 opens the crown cage (:659-663).
    [HarmonyPatch(typeof(Arena), "CrownLogic")]
    internal static class ArenaCrownIgnoresPending
    {
        [HarmonyPrefix]
        private static void Prefix(Arena __instance, bool __runOriginal, out List<PlayerAvatar> __state)
        {
            __state = null;
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost || !JoinTracker.AnyPending || !Pending.OutcomeRelaxers) return;
                if (__instance.currentState == Arena.States.GameOver || !SemiFunc.RunIsArena()) return;
                var gd = GameDirector.instance;
                if (gd == null) return;
                var flip = Pending.AliveFlip(gd.PlayerList, lastAlive: true, soloIfExcluded: true);
                if (flip == null) return;
                __state = flip;
                Pending.Disable(flip);
                Pending.Note("Arena alive check");
            }
            catch (Exception e)
            {
                Log.Warn("arena alive relax failed: " + e.GetBaseException().Message);
                Pending.Restore(__state, "arena alive");
                __state = null;
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(List<PlayerAvatar> __state) => Pending.Restore(__state, "arena alive");
    }

    // ArenaRace.PlayerAliveCheck (acs/ArenaRace.cs:871-942, host, RaceActive): playersAlive == 1 picks the first
    // non-disabled avatar as winner, playersAlive <= 0 -> EveryoneLoser. A pending avatar does get a vehicle
    // (SpawnVehiclesForPlayers, ForceGrabVehicles seat it on the host, acs/ArenaRace.cs:1251-1312) and can be killed by
    // the host-driven PlayerDeath of VehicleDestroyedDeathCheck, but not by Hurt, so the race can still hang on it. The
    // flip only skips it in this call's count and vehicle loop; the winner is the last player who can play.
    [HarmonyPatch(typeof(ArenaRace), "PlayerAliveCheck")]
    internal static class ArenaRaceAliveIgnoresPending
    {
        [HarmonyPrefix]
        private static void Prefix(ArenaRace __instance, bool __runOriginal, out List<PlayerAvatar> __state)
        {
            __state = null;
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost || !JoinTracker.AnyPending || !Pending.OutcomeRelaxers) return;
                if (__instance.crownChasing || __instance.crownExploded || !SemiFunc.RunIsArena()) return;
                var gd = GameDirector.instance;
                if (gd == null) return;
                var flip = Pending.AliveFlip(gd.PlayerList, lastAlive: __instance.numberOfPlayers > 1, soloIfExcluded: true);
                if (flip == null) return;
                __state = flip;
                Pending.Disable(flip);
                Pending.Note("Arena race alive check");
            }
            catch (Exception e)
            {
                Log.Warn("arena race alive relax failed: " + e.GetBaseException().Message);
                Pending.Restore(__state, "arena race alive");
                __state = null;
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(List<PlayerAvatar> __state) => Pending.Restore(__state, "arena race alive");
    }

    // ArenaRace.AllPlayersDeadCheck (acs/ArenaRace.cs:630-649, host, before and after the race): <= 0 -> EveryoneLoser.
    [HarmonyPatch(typeof(ArenaRace), "AllPlayersDeadCheck")]
    internal static class ArenaRaceAllDeadIgnoresPending
    {
        [HarmonyPrefix]
        private static void Prefix(ArenaRace __instance, bool __runOriginal, out List<PlayerAvatar> __state)
        {
            __state = null;
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost || !JoinTracker.AnyPending || !Pending.OutcomeRelaxers) return;
                if (__instance.crownChasing || __instance.crownExploded || !SemiFunc.RunIsArena()) return;
                var gd = GameDirector.instance;
                if (gd == null) return;
                var flip = Pending.AliveFlip(gd.PlayerList);
                if (flip == null) return;
                __state = flip;
                Pending.Disable(flip);
                Pending.Note("Arena race all-dead check");
            }
            catch (Exception e)
            {
                Log.Warn("arena race all-dead relax failed: " + e.GetBaseException().Message);
                Pending.Restore(__state, "arena race all-dead");
                __state = null;
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(List<PlayerAvatar> __state) => Pending.Restore(__state, "arena race all-dead");
    }
}
