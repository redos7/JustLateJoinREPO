using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace LateJoin.Host.Cache
{
    // Item 1 (docs/vanilla-sync-research.md): a vanilla joiner's ChargingStation.Start runs from the start room's cached
    // instantiate before any stats arrive, so it reads the RunStartStats defaults (1 crystal, chargeTotal 100,
    // acs/StatsManager.cs:604-620), and the cached ChargingStationCrystalBrokenRPCs (AllBuffered) then count down from that
    // wrong base. Nothing re-creates crystals (acs/ChargingStation.cs:250-290).
    // Fix through room-cache order: one ReceiveSyncData with the level-start "runStats" and "itemsPurchased", appended to the
    // cache right after this level's wipe and UpdateLevelRPC, before the new level's first instantiate. The joiner replays it
    // before the start room, so Start reads level-start values and the cached breaks remove exactly the crystals the host lost.
    // This postfix lands after ChangeLevel's UpdateLevelRPC (OthersBuffered), RestartScene and OnSceneSwitch (which writes
    // chargingStationChargeTotal and sends vanilla's own delta sync, acs/SemiFunc.cs:4339-4353; acs/RunManager.cs:401-424).
    // Never player-keyed dictionaries: grab upgrades would end PhysGrabber.LateStart's wait early (acs/PhysGrabber.cs:1354).
    // finalChunk is false, so nobody's statsSynced changes (acs/PunManager.cs:1149-1152).
    // Players already in the room get it live once, with the values they already have (vanilla's delta sync just went out on
    // the same channel; the receiver clears and refills each listed dictionary in one call, acs/PunManager.cs:1131-1147).
    // No late joiner, no change: the only effect on a normal game is that one idempotent live message per level change.
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
    internal static class LevelStartStats
    {
        private const string Rpc = "ReceiveSyncData";
        private static readonly string[] Keys = { "runStats", "itemsPurchased" };

        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyWrapSafe]
        private static void Postfix(RunManager __instance)
        {
            bool wiped = LevelCacheWipe.WipeSentThisCall;
            LevelCacheWipe.WipeSentThisCall = false;
            if (wiped) Send(__instance);
        }

        /// <summary>Caches the stats for the level that is about to load. Only after a wipe (ChangeLevel, or LevelReload).</summary>
        internal static void Send(RunManager rm)
        {
            try
            {
                // Not `restarting`: RestartScene has set it by now (acs/RunManager.cs:416).
                if (rm == null || Cfg.StatsCache == null || !Cfg.StatsCache.Value) return;
                if (!Net.IsHost || !GameManager.Multiplayer() || PhotonNetwork.OfflineMode || rm.gameOver) return;
                var lvl = rm.levelCurrent;
                if (lvl == null || lvl == rm.levelMainMenu || lvl == rm.levelLobbyMenu || lvl == rm.levelTutorial
                    || lvl == rm.levelRecording || lvl == rm.levelSplashScreen || SemiFunc.IsLevelArena(lvl)) return;

                var pm = PunManager.instance;
                var sm = StatsManager.instance;
                if (pm == null || sm == null || sm.dictionaryOfDictionaries == null) return;
                // PunManager.photonView is only set in its Start (acs/PunManager.cs:75-81).
                var pv = pm.photonView != null ? pm.photonView : pm.GetComponent<PhotonView>();
                if (pv == null || pv.ViewID == 0) return;

                var data = new Hashtable();
                foreach (var key in Keys)
                {
                    if (!sm.dictionaryOfDictionaries.TryGetValue(key, out var dict) || dict == null) continue;
                    int defaultValue = 0;
                    bool strip = sm.stripTheseDictionaries != null && sm.stripTheseDictionaries.TryGetValue(key, out defaultValue);
                    var inner = new Hashtable();
                    foreach (KeyValuePair<string, int> kv in dict)
                    {
                        if (kv.Key == null || (strip && kv.Value == defaultValue)) continue;
                        inner[kv.Key] = kv.Value;
                    }
                    data[key] = inner;
                }
                if (data.Count == 0) return;

                // The wipe ({9:false}) misses a persistent view's entries: drop the host's earlier copy by content too.
                Net.RemoveHostBuffered(pv.ViewID, Rpc);
                if (Net.RpcBufferedOthers(pv, Rpc, data, false))
                    Log.Info($"level change: cached the level-start stats for joiners (charging station {GetInt(sm, "chargingStationChargeTotal")}%, {GetCrystals(sm)} crystals)");
            }
            catch (Exception e)
            {
                Log.Warn("level-start stats cache failed: " + e.GetBaseException().Message);
            }
        }

        private static int GetInt(StatsManager sm, string stat) => sm.runStats != null && sm.runStats.TryGetValue(stat, out int v) ? v : -1;

        private static int GetCrystals(StatsManager sm) =>
            sm.itemsPurchased != null && sm.itemsPurchased.TryGetValue("Item Power Crystal", out int v) ? v : 0;
    }
}
