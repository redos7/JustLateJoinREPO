using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // [20]: other players' truck final heal. Every client runs TruckHealer locally and closes it only once every avatar
    // has finalHeal (acs/TruckHealer.cs:169-182), which only FinalHealRPC sets (All, sent once by the owner,
    // acs/PlayerAvatar.cs:522-565). A joiner that missed it keeps the healer open (hatch, light, loop) until the level
    // ends. Only reachable when CloseWhenAllExtracted is off or a join races the last extraction.
    // OwnerOnlyRPC && !finalHeal on the receiver, so a heal the joiner already has is refused there; still skipped when
    // the host ran it after the joiner was live. Side effects on the joiner: the truck-return sounds and the avatar's
    // get-into-truck effect; no HP (isLocal is false) and no truck screen line (master only). Sent before World.Round
    // (200) hands the joiner the extraction count, so its healer is still closed and draws no heal beam.
    // Dead players count too: finalHeal is never reset in a level and TruckHealer counts every avatar, dead or not
    // (acs/TruckHealer.cs:169-182). On a dead (inactive) avatar the receiver only sets the flag, plays the two
    // truck-return sounds at its vision point and enables the get-into-truck effect under the hidden avatar.
    internal sealed class FinalHealStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 185;
        public string Name => "Players.FinalHeal";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || !SemiFunc.RunIsLevel()) yield break;
            var rd = RoundDirector.instance;
            if (rd == null || !rd.allExtractionPointsCompleted) yield break;
            int level = JoinTracker.LevelSerial;
            float until = UnityEngine.Time.realtimeSinceStartup + PlayerLinks.LendWait;
            foreach (var a in PlayerLinks.Others(e))
            {
                if (!Needed(a, e)) continue;
                foreach (var wait in PlayerLinks.AwaitLendable(a, until)) yield return wait; // [44]
                yield return () => Send(a, e, level);
            }
        }

        private static bool Needed(PlayerAvatar a, JoinEntry e) =>
            a != null && a.finalHeal && !PlayerLinks.OwnedBy(a, e.Player) && !JoinTracker.IsPending(a)
            && !WorldSync.SeenLive(e, a, "finalheal");

        private static void Send(PlayerAvatar a, JoinEntry e, int level)
        {
            if (!Needed(a, e) || !e.Once($"FH:{level}:{e.Attempt}:{a.photonView.ViewID}")) return;
            Net.RpcAsOwner(a.photonView, "FinalHealRPC", e.Player); // no arguments besides PhotonMessageInfo
        }
    }

    // Host: when its own copy accepted a final heal (false -> true), for SeenLive above.
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.FinalHealRPC))]
    internal static class FinalHealClock
    {
        [HarmonyPrefix]
        private static void Prefix(PlayerAvatar __instance, out bool __state)
        {
            __state = true;
            try { __state = __instance == null || __instance.finalHeal; }
            catch { }
        }

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance, bool __state)
        {
            if (!__state && __instance != null && __instance.finalHeal) WorldClock.Mark(__instance, "finalheal");
        }
    }
}
