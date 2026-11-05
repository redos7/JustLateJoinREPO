using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Barriers
{
    // R1: RestartScene (RunManager.cs:425-503) waits until every PlayerList avatar has outroDone, which only the
    // avatar's owner can set (OutroDoneRPC is OwnerOnly, PlayerAvatar.cs:1691-1697). A joiner still loading
    // never sends it. Mark pending avatars done right before vanilla's check; the body itself stays vanilla.
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.RestartScene))]
    internal static class RestartSceneOutro
    {
        [HarmonyPrefix]
        private static void Prefix(RunManager __instance, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost) return;
                if (!__instance.restarting || __instance.restartingDone) return;
                var gd = GameDirector.instance;
                if (gd == null || !JoinTracker.AnyPending) return;
                foreach (var a in gd.PlayerList)
                {
                    if (a == null || a.outroDone || !JoinTracker.IsPending(a)) continue;
                    a.outroDone = true;
                    Log.Info($"level change: not waiting for the outro of pending joiner {a.photonView?.Owner?.NickName}");
                }
            }
            catch (Exception e) { Log.Warn("R1 outro relax failed: " + e.GetBaseException().Message); }
        }
    }

    // P7: the all-dead check in RunManager.Update (RunManager.cs:267-290) counts a pending joiner's avatar as
    // alive (isDisabled=false from Awake), so a run whose real players are all dead never ends.
    // Only when that changes the outcome (every non-pending avatar disabled, a pending one not), pending avatars
    // are marked disabled for the duration of this Update call and restored in the finalizer, which always runs.
    [HarmonyPatch(typeof(RunManager), "Update")]
    internal static class AllDeadIgnoresPending
    {
        [HarmonyPrefix]
        private static void Prefix(RunManager __instance, bool __runOriginal, out List<PlayerAvatar> __state)
        {
            __state = null;
            try
            {
                if (!__runOriginal || __instance == null || !Net.IsHost || !JoinTracker.AnyPending) return;
                // The same conditions that lead vanilla into the check (:229, :267).
                if (__instance.SceneHandoffActive || __instance.sessionLeaveState != RunManager.SessionLeaveState.Idle) return;
                if (__instance.restarting || __instance.allPlayersDeadCheckDisabled || !__instance.runStarted) return;
                var gd = GameDirector.instance;
                if (gd == null || gd.PlayerList.Count == 0 || SemiFunc.RunIsArena() || gd.currentState != GameDirector.gameState.Main) return;

                List<PlayerAvatar> flip = null;
                int real = 0;
                foreach (var a in gd.PlayerList)
                {
                    if (a == null) return; // vanilla would throw here; leave it alone
                    if (JoinTracker.IsPending(a))
                    {
                        if (!a.isDisabled) (flip ??= new List<PlayerAvatar>()).Add(a);
                        continue;
                    }
                    real++;
                    if (!a.isDisabled) return; // a real player is alive: vanilla result already correct
                }
                if (real == 0 || flip == null) return;

                foreach (var a in flip) a.isDisabled = true;
                __state = flip;
                Pending.Note("All-dead check");
            }
            catch (Exception e)
            {
                Log.Warn("P7 all-dead relax failed: " + e.GetBaseException().Message);
                Restore(__state);
                __state = null;
            }
        }

        [HarmonyFinalizer]
        private static void Finalizer(List<PlayerAvatar> __state) => Restore(__state);

        private static void Restore(List<PlayerAvatar> flipped)
        {
            if (flipped == null) return;
            foreach (var a in flipped)
            {
                try { if (a != null) a.isDisabled = false; }
                catch (Exception e) { Log.Warn("P7 restore failed: " + e.GetBaseException().Message); }
            }
        }
    }
}
