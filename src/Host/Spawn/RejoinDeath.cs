using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Steps;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // E6 / audit [18]: a player who died in this level, left and rejoins the same level would come back alive (Fetch
    // turns the stored 0 HP into 1, acs/PlayerHealth.cs:203-207). Policy, vanilla-faithful: vanilla has no mid-level
    // rejoin and a dead player stays dead until revived or the level ends, so the rejoiner is killed again once it has
    // joined and goes to spectate. Only for the same level scene (cleared on NewLevel) and only in real levels: the
    // truck and shop revive everyone anyway. A revive removes the record. Keyed by steamID, not by
    // StatsManager.playerHealth == 0, which also stays 0 across levels for an absent player.
    // Side effects: the rejoiner plays alive from Generated until Joined, and the master's PlayerDeathDone drops the
    // head where the rejoiner stands then (its spawn spot), not where it first died. Off with Spawn.RejoinKeepsDeath.
    internal static class RejoinDeath
    {
        private static readonly HashSet<string> DiedThisLevel = new HashSet<string>();

        static RejoinDeath()
        {
            JoinTracker.NewLevel += () => DiedThisLevel.Clear();
        }

        internal static bool Died(PlayerAvatar a) => a != null && !string.IsNullOrEmpty(a.steamID) && DiedThisLevel.Contains(a.steamID);

        internal static void OnDeath(PlayerAvatar a)
        {
            if (a == null || string.IsNullOrEmpty(a.steamID) || RunManager.instance == null || !SemiFunc.RunIsLevel()) return;
            DiedThisLevel.Add(a.steamID);
        }

        internal static void OnRevive(PlayerAvatar a)
        {
            if (a != null && !string.IsNullOrEmpty(a.steamID)) DiedThisLevel.Remove(a.steamID);
        }
    }

    // Host: one observer for every accepted death (deadSet false -> true; rejected or repeated calls change nothing).
    // Feeds [18] and the death clock that [32] uses to skip replaying deaths a joiner already got live.
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.PlayerDeathRPC))]
    internal static class RecordPlayerDeath
    {
        [HarmonyPrefix]
        private static void Prefix(PlayerAvatar __instance, out bool __state)
        {
            __state = true;
            try { __state = __instance == null || __instance.deadSet; }
            catch { }
        }

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance, bool __state)
        {
            if (!Net.IsHost || __state || __instance == null || !__instance.deadSet) return;
            WorldClock.Mark(__instance, "death");
            RejoinDeath.OnDeath(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.ReviveRPC))]
    internal static class RecordPlayerRevive
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (Net.IsHost && __instance != null && !__instance.deadSet) RejoinDeath.OnRevive(__instance);
        }
    }

    // [18]: runs at Joined (the joiner is in Main and its own Fetch / health catch-up has run), so the stored 0 HP is
    // not overwritten with 1 after the kill. PlayerDeathRPC(int) is MasterAndOwnerOnlyRPC (acs/PlayerAvatar.cs:1558-1560);
    // on the owner it runs Death() (0 HP, stored) and DeathStart (spectate). Sent like vanilla's RpcTarget.All, but
    // per player. Deliberately not at Generated: DeathStart overwrites gameState Load/Start, so gameStateStart never
    // calls LoadingUI.StopLoading (acs/GameDirector.cs:425, :200) and the joiner would sit on the loading screen.
    // Joined (UpdateMyPlayerVoiceChat, sent only from gameState >= Main, acs/PlayerAvatar.cs:824-845) is the host's
    // only proof of Main, so a joiner that never links its voice is left alive.
    internal sealed class RejoinDeathStep : ICatchUpStep
    {
        // Upper bound for the joiner's own first health report (Fetch) before we kill anyway. Normally already set at
        // Joined (Generated is that report); a later Fetch would only put 1 HP on a dead avatar, which a revive resets.
        private const float HealthWait = 3f;

        public CatchUpStage Stage => CatchUpStage.Joined;
        public int Order => 100;
        public string Name => "Players.RejoinDeath";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || !Cfg.RejoinKeepsDeath.Value || RunManager.instance == null || !SemiFunc.RunIsLevel()) yield break;
            var a = Own(e);
            if (!RejoinDeath.Died(a)) yield break;

            float until = Time.realtimeSinceStartup + HealthWait;
            while (a != null && a.playerHealth != null && !a.playerHealth.healthSet && Time.realtimeSinceStartup < until) yield return null;
            yield return () => Kill(a, e);
        }

        private static PlayerAvatar Own(JoinEntry e)
        {
            var gd = GameDirector.instance;
            if (gd == null || gd.PlayerList == null) return null;
            foreach (var a in gd.PlayerList)
            {
                if (PlayerLinks.OwnedBy(a, e.Player)) return a;
            }
            return null;
        }

        private static void Kill(PlayerAvatar a, JoinEntry e)
        {
            if (a == null || a.deadSet || a.isDisabled || !SemiFunc.RunIsLevel() || !RejoinDeath.Died(a)) return;
            var pv = a.photonView;
            if (pv == null || pv.ViewID == 0) return;
            // Every machine runs PlayerDeathDone -> playerDeathHead.Trigger(); an unlinked head would leave a ghost.
            if (!PlayerLinks.HeadLinked(a))
            {
                Log.Info($"{e.Name} died earlier this level, but their death head is not linked; leaving them alive");
                return;
            }
            Log.Info($"{e.Name} died earlier this level; keeping them dead on rejoin");
            // Others first, then the local half, like RpcTarget.All (PhotonNetwork.cs:3429-3433).
            foreach (var p in PhotonNetwork.PlayerListOthers) Net.Rpc(pv, "PlayerDeathRPC", p, -1);
            // Deliberately outside Net.* (which refuses the local player): a targeted RPC to ourselves executes at once
            // and sends nothing (PhotonNetwork.cs:3414-3419).
            pv.RPC("PlayerDeathRPC", PhotonNetwork.LocalPlayer, -1);
        }
    }
}
