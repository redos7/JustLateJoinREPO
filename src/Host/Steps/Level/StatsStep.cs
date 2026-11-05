using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace LateJoin.Host.Steps
{
    // E1/D5: full StatsManager sync to the joiner only, chunked like PunManager.SyncAllDictionaries(_forceFull: true):
    // every dictionary key is sent (empty ones too, so the receiver clears it), 4 keys per chunk, values equal to the
    // stripTheseDictionaries default are dropped, and the last chunk carries finalChunk=true (sets statsSynced).
    // Unlike vanilla, player-keyed dictionaries are not stripped to the current PlayerList, and the host's delta-sync
    // shadow (networkSyncShadow / networkSyncPlayerSteamIDs) is left untouched.
    // Runs even when SharedUpgradesPlus LateJoinSync is on: its share is held until the joiner has read these levels
    // (SharedUpgradesLateSyncDefer, audit 3) and then wins; never sends upgrade deltas (E2).
    // Item 15: a rejoiner's own grab strength/throw/range levels are left out and added later (GrabUpgrades).
    internal sealed class StatsStep : ICatchUpStep
    {
        private const int KeysPerChunk = 4;

        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 100;
        public string Name => "Level.Stats";

        public IEnumerable<Action> Build(JoinEntry e) => Build(e, early: false);

        private static IEnumerable<Action> Build(JoinEntry e, bool early)
        {
            if (!Net.IsHost) yield break;
            var sm = StatsManager.instance;
            if (sm == null || PunManager.instance == null || sm.dictionaryOfDictionaries == null) yield break;
            int level = JoinTracker.LevelSerial;

            // Item 15: a rejoiner's own grab levels are left out (GrabUpgrades). Its steamID usually arrives a frame after
            // InScene (AddToStatsManagerRPC from PlayerAvatar.Start); wait briefly, and only when a rejoiner's levels exist.
            float waitUntil = Time.realtimeSinceStartup + GrabUpgrades.SteamIdWait;
            while (Time.realtimeSinceStartup < waitUntil && GrabUpgrades.WaitForSteamId(e)) yield return null;
            string withholdId = GrabUpgrades.WithholdId(e);

            // Partition the (sorted) keys now; values are read live when each chunk is sent, so a stat changed by the
            // host in between is either in a later chunk or reaches the joiner through its own live RPC afterwards.
            var chunks = Chunks(sm);
            for (int c = 0; c < chunks.Count; c++)
            {
                var chunkKeys = chunks[c];
                bool final = c == chunks.Count - 1;
                int index = c;
                yield return () =>
                {
                    var pm = PunManager.instance;
                    var stats = StatsManager.instance;
                    if (pm == null || stats == null || pm.photonView == null) return;
                    if (!e.Once($"E1:{level}:{index}"))
                    {
                        // Audit [4]: the early send (audit 29) already took this chunk, and S0c (UpdateLevelStep, Order 0)
                        // has since made the joiner's OnSceneSwitch clear statsSynced (acs/PunManager.cs:1086-1089). An empty
                        // final chunk sets it again and leaves every dictionary as it is (acs/PunManager.cs:1135-1152).
                        if (final && !early && e.Once($"E1fin:{level}") && Net.Rpc(pm.photonView, "ReceiveSyncData", e.Player, new Hashtable(), true))
                            GrabUpgrades.FinalSent(e);
                        return;
                    }
                    var data = ChunkData(stats, chunkKeys, e, withholdId);
                    if (Net.Rpc(pm.photonView, "ReceiveSyncData", e.Player, data, final) && final) GrabUpgrades.FinalSent(e);
                };
            }
        }

        private static List<List<string>> Chunks(StatsManager sm)
        {
            var keys = sm.dictionaryOfDictionaries.Keys.ToList();
            var chunks = new List<List<string>>();
            for (int i = 0; i < keys.Count; i += KeysPerChunk)
                chunks.Add(keys.GetRange(i, Math.Min(KeysPerChunk, keys.Count - i)));
            if (chunks.Count == 0) chunks.Add(new List<string>());
            return chunks;
        }

        /// <summary>One chunk's payload, read live. <paramref name="withholdId"/> (item 15) is the joiner's own steamID or null.</summary>
        private static Hashtable ChunkData(StatsManager stats, List<string> chunkKeys, JoinEntry e, string withholdId)
        {
            var data = new Hashtable();
            foreach (var key in chunkKeys)
            {
                if (!stats.dictionaryOfDictionaries.TryGetValue(key, out var dict) || dict == null) continue;
                int defaultValue = 0;
                bool strip = stats.stripTheseDictionaries != null && stats.stripTheseDictionaries.TryGetValue(key, out defaultValue);
                var inner = new Hashtable();
                foreach (var kv in dict)
                {
                    if (kv.Key == null) continue;
                    if (strip && kv.Value == defaultValue) continue;
                    if (withholdId != null && GrabUpgrades.Withhold(e, withholdId, key, kv.Key, kv.Value)) continue;
                    inner[kv.Key] = kv.Value;
                }
                data[key] = inner;
            }
            return data;
        }

        /// <summary>
        /// Item 16 (2): the whole E1 to one player in this frame, outside any stage and without Once keys or withholding.
        /// Returns the number of chunks sent.
        /// </summary>
        internal static int SendFull(JoinEntry e)
        {
            var pm = PunManager.instance;
            var sm = StatsManager.instance;
            if (!Net.IsHost || e == null || pm == null || sm == null || pm.photonView == null || sm.dictionaryOfDictionaries == null) return 0;
            var chunks = Chunks(sm);
            int sent = 0;
            for (int c = 0; c < chunks.Count; c++)
                if (Net.Rpc(pm.photonView, "ReceiveSyncData", e.Player, ChunkData(sm, chunks[c], e, null), c == chunks.Count - 1)) sent++;
            return sent;
        }

        /// <summary>Audit 29: sends this step's chunks now, outside the InScene stage. The E1 Once keys make the later stage skip
        /// them; that stage then only sends an empty final chunk (audit [4]).
        /// Item 16 (1): every chunk goes out in one frame (no RpcsPerFrame budget), so no host GenerateDone falls between
        /// two chunks; frames pass only while the build itself waits (the item 15 steamID wait).</summary>
        internal static IEnumerator SendNow(JoinEntry e)
        {
            int level = JoinTracker.LevelSerial;
            int count = 0;
            IEnumerator<Action> it;
            try { it = Build(e, early: true).GetEnumerator(); }
            catch (Exception ex) { Log.Warn($"early stats for {e.Name} failed to start: {ex.GetBaseException().Message}"); yield break; }
            while (true)
            {
                // Same checks as the runner's StillValid.
                var rm = RunManager.instance;
                if (!Net.IsHost || !Net.InRoom(e.Player) || JoinTracker.LevelSerial != level || rm == null || rm.restarting) break;
                Action act;
                try
                {
                    if (!it.MoveNext()) break;
                    act = it.Current;
                }
                catch (Exception ex) { Log.Warn($"early stats for {e.Name} stopped: {ex.GetBaseException().Message}"); break; }
                if (act == null) { yield return null; continue; }
                try { act(); count++; }
                catch (Exception ex) { Log.Warn($"early stats message for {e.Name} failed: {ex.GetBaseException().Message}"); }
            }
            it.Dispose();
            Log.Debug($"early stats for {e.Name}: {count} chunks");
        }
    }

    // Audit 29: when the joiner's scene is up while the host is still generating (close race, carried over a level
    // change), the InScene stage waits for the host, but the joiner's own generation does not wait for us (ModulesStep
    // skips the replay). Its one-shot reads (PlayerController/PlayerAvatar.LateStart, PlayerHealth.Fetch) would then run
    // on empty or stale stats, and Fetch reports 100 HP to the host. StatsManager does not depend on generation: send E1 now.
    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.PlayerSpawnedRPC))]
    internal static class StatsWhileHostGenerates
    {
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Low)] // after TrackSceneSpawned has set AwaitingHostGenerated
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null || Plugin.Instance == null) return;
            var e = JoinTracker.Get(_info.Sender);
            if (e == null || !e.AwaitingHostGenerated) return;
            Plugin.Instance.StartCoroutine(StatsStep.SendNow(e));
        }
    }

    // Item 16 (2): a pending joiner in the room at a level change (carried over, or with live modules) builds the next level
    // from vanilla's stats alone. OnSceneSwitch's StatSyncAll is only a delta to the host's shadow, stripped to the current
    // players (acs/SemiFunc.cs:4353, acs/PunManager.cs:1029-1083), and its one-shot reads (PlayerController/PhysGrabber/
    // PlayerTumble start-up) can run before the new level's InScene E1 when the modules come live. Send the full E1 to every
    // pending joiner right after that delta, before any of the new level's module RPCs (same reliable channel).
    // Idempotent: the same values the joiner gets again at InScene. No pending joiner, no send.
    [HarmonyPatch(typeof(SemiFunc), nameof(SemiFunc.OnSceneSwitch))]
    internal static class StatsOnSceneSwitch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(bool _gameOver, bool _leaveGame)
        {
            if (_gameOver || _leaveGame || !Net.IsHost || !JoinTracker.AnyPending) return;
            var rm = RunManager.instance;
            if (rm == null || SemiFunc.MenuLevel()) return;
            foreach (var e in JoinTracker.Entries.ToList())
            {
                if (e == null || !Net.InRoom(e.Player)) continue;
                int n = StatsStep.SendFull(e);
                if (n > 0) Log.Debug($"level change: full stats ({n} chunks) to pending joiner {e.Name}");
            }
        }
    }
}
