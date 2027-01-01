using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Steps;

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

    // The race hands out vehicles once: ArenaRace.LateStart, 0.2 s after the host is Generated, one for everyone in
    // PlayerList at that moment (SpawnVehiclesForPlayers, its only call). Vanilla never generates before every avatar is
    // there; R2-R4 do, for a pending joiner carried over into the arena. An avatar that arrives after the hand-out has no
    // vehicle and never gets one, and everything that seats or kills a racer goes through playerVehicleMap. Such an avatar
    // is not in the race, pending or already Joined:
    //  - StateWaitForPlayers compares the seated players with the live PlayerList count: it would wait forever.
    //  - PlayerAliveCheck would count it alive and, last one left, crown it. The crown flies only to a winner in
    //    playerVehicleMap, so there is no Winner state and no level change until that joiner leaves.
    internal static class ArenaRaceLate
    {
        /// <summary>Host: the hand-out ran. AssignVehiclesRPC (RpcTarget.All) fills the host's map inside SpawnVehiclesForPlayers,
        /// before lateStartDone is set, so from here on a missing entry is final. A wrecked vehicle keeps its entry.</summary>
        internal static bool HandedOut(ArenaRace race) =>
            race.lateStartDone && race.playerVehicleMap != null && race.playerVehicleMap.Count > 0;

        /// <summary>
        /// Lets a late arrival spectate instead of falling past the track: the host's PlayerDeath, as for a racer whose vehicle
        /// is gone. Only once it is Joined (no entry left): its voice link is the only proof that it is in Main. Earlier,
        /// DeathStart would replace its gameState Start, which alone closes the loading screen, and its disabled avatar would
        /// never send the voice link (see RejoinDeathStep). The race result never depends on this.
        /// </summary>
        internal static void Spectate(PlayerAvatar a)
        {
            if (a.isLocal || a.deadSet || a.isDisabled || !a.spawned || JoinTracker.IsPending(a)) return;
            if (!PlayerLinks.HeadLinked(a) || !PlayerLinks.TumbleLinked(a)) return;
            Log.Info($"{a.photonView.Owner?.NickName} arrived after the race vehicles were handed out; they spectate this race");
            a.PlayerDeath(-1);
        }
    }

    // ArenaRace.StateWaitForPlayers (host, once per second): seated >= PlayerList count -> Countdown. Runs after vanilla's
    // own check and only acts when everyone who has a vehicle sits in it and the rest have none.
    [HarmonyPatch(typeof(ArenaRace), "StateWaitForPlayers")]
    internal static class ArenaRaceStartIgnoresLate
    {
        [HarmonyPostfix]
        private static void Postfix(ArenaRace __instance)
        {
            try
            {
                if (__instance == null || !Net.IsHost || !Pending.OutcomeRelaxers) return;
                if (__instance.currentState != ArenaRace.States.WaitForPlayers || !ArenaRaceLate.HandedOut(__instance)) return;
                var gd = GameDirector.instance;
                if (gd == null || !SemiFunc.PerSecond(1f, __instance)) return; // the same tick as vanilla's check
                int racers = 0;
                bool late = false;
                foreach (var a in gd.PlayerList)
                {
                    if (a == null) return;
                    if (!__instance.playerVehicleMap.TryGetValue(a, out var v)) { late = true; continue; }
                    if (v == null || v.seats == null || v.seats.Length == 0 || v.seats[0].seatedPlayer != a) return; // vanilla still waits for this one
                    racers++;
                }
                if (!late || racers == 0) return;
                // PlayerAliveCheck crowns the last one alive only when numberOfPlayers > 1: a lone racer keeps the solo race.
                __instance.numberOfPlayers = racers;
                Pending.Note("Arena race start");
                __instance.StateSet(ArenaRace.States.Countdown);
            }
            catch (Exception e) { Log.Warn("arena race start relax failed: " + e.GetBaseException().Message); }
        }
    }

    // ArenaRace.PlayerAliveCheck (host, RaceActive, once per second): playersAlive == 1 picks the first non-disabled avatar
    // as winner, playersAlive <= 0 -> EveryoneLoser. Left out of this call's count: avatars without a vehicle (ArenaRaceLate),
    // always; and, only when it changes the outcome, a pending joiner that has one. That one is seated by the host and can be
    // killed by the host-driven PlayerDeath of VehicleDestroyedDeathCheck, but not by Hurt, so the race can still hang on it.
    [HarmonyPatch(typeof(ArenaRace), "PlayerAliveCheck")]
    internal static class ArenaRaceAliveIgnoresPending
    {
        [HarmonyPrefix]
        private static void Prefix(ArenaRace __instance, bool __runOriginal, out List<PlayerAvatar> __state)
        {
            __state = null;
            try
            {
                // No AnyPending here: a late arrival without a vehicle blocks the race after it has Joined, too.
                if (!__runOriginal || __instance == null || !Net.IsHost || !Pending.OutcomeRelaxers) return;
                if (__instance.crownChasing || __instance.crownExploded || !SemiFunc.RunIsArena()) return;
                var gd = GameDirector.instance;
                if (gd == null || !SemiFunc.PerSecond(1f, __instance)) return; // vanilla's own gate; the same answer all frame

                List<PlayerAvatar> flip = null;
                var racers = gd.PlayerList;
                if (ArenaRaceLate.HandedOut(__instance))
                {
                    racers = new List<PlayerAvatar>(gd.PlayerList.Count);
                    foreach (var a in gd.PlayerList)
                    {
                        if (a == null) return;
                        if (__instance.playerVehicleMap.ContainsKey(a)) racers.Add(a);
                        else if (!a.isDisabled) (flip ??= new List<PlayerAvatar>()).Add(a);
                    }
                }
                var pending = Pending.AliveFlip(racers, lastAlive: __instance.numberOfPlayers > 1, soloIfExcluded: true);
                if (pending != null)
                {
                    if (flip == null) flip = pending;
                    else flip.AddRange(pending);
                }
                if (flip == null) return;
                foreach (var a in flip)
                    if (!racers.Contains(a)) ArenaRaceLate.Spectate(a);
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
