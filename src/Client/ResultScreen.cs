using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Client
{
    // P14: ResultScreenUI.Update latches skip = !RunIsLevel() on its first frame (ResultScreenUI.cs:154-163). On a late
    // join that frame can run before the cached UpdateLevelRPC sets levelCurrent, so the results (cosmetic tokens) are
    // skipped. Called from the RunManager.UpdateLevel postfix (UpdateLevelHooks): undo a latch that was taken too early.
    internal static class ResultScreenRelatch
    {
        internal static void AfterUpdateLevel()
        {
            if (!ClientState.MaybeLate) return;
            var ui = ResultScreenUI.instance;
            var gd = GameDirector.instance;
            if (ui == null || gd == null || RunManager.instance == null) return;
            if (!ui.fetched || !ui.skip || !SemiFunc.RunIsLevel()) return;
            // The stale first latch always happens before this scene reaches Main; an UpdateLevel arriving in Main is
            // the host's next-level change (e.g. leaving the truck) and must not turn the results screen on here.
            if (gd.currentState >= GameDirector.gameState.Main) return;
            ui.skip = false;
            Log.Info("client: results screen had decided this was not a level before the level arrived; re-enabled it");
        }
    }

    // P13(C)/P14: a non-master whose cosmeticWorldObjectCooldown (set at its own GameDirectorStart) is still running
    // and who saw a cosmetic box extracted is sent out of the room at the results screen (ResultScreenUI.cs:251-257).
    // A late joiner always has a fresh cooldown. Give up the tokens instead, which is what the game intends, and stay
    // in the room. Clearing the list mirrors what the kick branch does itself, and covers the frame where skip is set
    // after the door check already ran. Late joins only; inert when the host withheld the extraction (P13 host fix).
    [ClientFix]
    [HarmonyPatch(typeof(ResultScreenUI), "Update")]
    internal static class ResultScreenNoKick
    {
        [HarmonyPrefix]
        private static void Prefix(ResultScreenUI __instance)
        {
            try
            {
                if (__instance == null || !ClientState.IsLateJoin) return;
                var gd = GameDirector.instance;
                var rd = RoundDirector.instance;
                var rm = RunManager.instance;
                if (gd == null || rd == null || rm == null) return;
                if (gd.currentState != GameDirector.gameState.Result) return;
                if (!SemiFunc.IsMultiplayer() || PhotonNetwork.IsMasterClient) return;
                if (__instance.stateCurrent > ResultScreenUI.State.CloseDoor) return;
                var extracted = rd.cosmeticWorldObjectsExtracted;
                if (extracted == null || extracted.Count == 0 || rm.cosmeticWorldObjectCooldown <= 0f) return;

                Log.Info($"client: joined {rm.cosmeticWorldObjectCooldown:0}s too close to the end of this level for cosmetic tokens; skipping them instead of being sent out of the game");
                extracted.Clear();
                __instance.skip = true;
            }
            catch (System.Exception e) { Log.Debug("client: result screen guard failed: " + e.Message); }
        }
    }
}
