using System;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Gate;
using Photon.Pun;
using Photon.Realtime;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace LateJoin.Host.Cache
{
    // Some mods reload the current level by calling RunManager.RestartScene() themselves (RepoBridge's reload_level,
    // SharePermissions' hand-over in the shop or truck), and so do the game's debug commands. The same outro, Reload and
    // Main follow, but ChangeLevel never runs, and RestartScene only clears the room cache on a game over or for the lobby
    // menu (acs/RunManager.cs:467-490). The abandoned copy of the level would stay in the cache, and every late joiner of
    // the reloaded one would build both, with dead avatars in place of the players'.
    // So the first RestartScene call of such a reload gets what our ChangeLevel hooks do:
    //  - gate close, the unbuilt-joiner kick and the load tracker;
    //  - the cache wipe, then UpdateLevelRPC again with the same values: the wipe takes the cached copy a joiner needs to
    //    know the level. Players in the room run it live, like at every level change (their OnSceneSwitch included);
    //  - on RestartScene's next call the level-start stats. The caller has run SemiFunc.OnSceneSwitch by then (all of the
    //    above do right after RestartScene), which writes the charging station's charge;
    //  - when the Reload scene starts loading, the end of a generation that is still running (RepoBridge can reload a level
    //    that never finished): what it buffered after the wipe would reach the reloaded level's joiners.
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.RestartScene))]
    internal static class LevelReload
    {
        private static bool _statsDue;
        private static bool _loadDue;

        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(RunManager __instance, bool __runOriginal)
        {
            try
            {
                if (__instance == null) return;
                // Called again every frame until the players' outros are done (acs/RunManager.cs:263-266).
                if (__instance.restarting)
                {
                    if (!_statsDue) return;
                    _statsDue = false;
                    FinishStats(__instance);
                    return;
                }
                _statsDue = _loadDue = false;
                if (!__runOriginal || LevelCacheWipe.InChangeLevel) return;
                if (!Net.IsHost || !GameManager.Multiplayer() || PhotonNetwork.OfflineMode) return;
                // Vanilla clears the cache itself there; lobbyJoin leaves for another lobby.
                if (__instance.gameOver || __instance.lobbyJoin || SemiFunc.MenuLevel()) return;
                Begin(__instance);
            }
            catch (Exception e) { Log.Warn("level reload handling failed: " + e.GetBaseException().Message); }
        }

        private static void Begin(RunManager rm)
        {
            var level = rm.levelCurrent;
            var pv = rm.runManagerPUN != null ? rm.runManagerPUN.photonView : null;
            Log.Info($"{(level != null ? level.name : "the level")} is being reloaded without a level change; treating it as one");

            try { GateController.Ensure(); GateController.OnChangeLevel(); }
            catch (Exception e) { Log.Warn("gate close at a level reload failed: " + e.GetBaseException().Message); }
            LoadTracker.OnChangeLevel();
            try { JoinTracker.Instance?.OnChangeLevel(); }
            catch (Exception e) { Log.Warn("unbuilt-joiner kick at a level reload failed: " + e.GetBaseException().Message); }

            // Without the level id a joiner builds nothing at all: no wipe unless it can be cached again.
            if (level == null || pv == null || pv.ViewID == 0)
            {
                Log.Warn("level reload: the level id cannot be sent, so the old room cache stays; late joiners may see leftovers of the old copy");
                return;
            }
            if (!LevelCacheWipe.Send("level reload")) return;
            Net.RpcBufferedOthers(pv, "UpdateLevelRPC", level.name, rm.levelsCompleted, false);
            _statsDue = _loadDue = true;
        }

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(RunManager __instance)
        {
            // restartingDone: this call started loading the Reload scene, so the old level is certain to go.
            if (!_loadDue || __instance == null || !__instance.restartingDone) return;
            _loadDue = false;
            if (Net.IsHost) EndGeneration(LevelGenerator.Instance);
        }

        // The LevelGenerator view has the same id in every level, so a leftover ModuleAmountRPC, ModulesReadyRPC or
        // GenerateDone would run on a late joiner's new one. GenerateCancel is what the game itself does with a level it
        // leaves half built (acs/LevelGenerator.cs:816-822). Everybody's RPCs go: nobody can have sent one for the new level yet.
        private static void EndGeneration(LevelGenerator lg)
        {
            if (lg == null || lg.Generated) return;
            lg.GenerateCancel();
            var view = lg.PhotonView;
            if (view == null || view.ViewID == 0) return;
            PhotonNetwork.RemoveBufferedRPCs(view.ViewID);
            Log.Info("level reload: the level was still being built; its generation was stopped and taken out of the room cache");
        }

        private static void FinishStats(RunManager rm)
        {
            LevelStartStats.Send(rm);
            // UpdateLevelRPC made every client expect a stats sync (OnSceneSwitch -> SyncAllDictionaries clears statsSynced,
            // acs/PunManager.cs:1086-1089). The host's own OnSceneSwitch answers it; if the caller left that out, nobody
            // would, and their next level's upgrade reads would wait for it. An empty final chunk only sets the flag.
            var pm = PunManager.instance;
            var pv = pm == null ? null : (pm.photonView != null ? pm.photonView : pm.GetComponent<PhotonView>());
            if (Net.IsHost && pv != null && pv.ViewID != 0) pv.RPC("ReceiveSyncData", RpcTarget.Others, new Hashtable(), true);
        }
    }
}
