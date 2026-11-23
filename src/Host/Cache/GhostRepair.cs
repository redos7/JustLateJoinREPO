using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace LateJoin.Host.Cache
{
    /// <summary>
    /// Ghost repair (Cfg.GhostRepair, policy exception 2): a safety net behind the cache hygiene (S0b, W4, LevelCacheWipe).
    /// When a remote client sends an RPC for a view the host destroyed in this level at least <see cref="InFlightSeconds"/>
    /// ago, that client still has a copy the rest of the room does not (a ghost). The host sends it a targeted, uncached
    /// raw 204 for that view id. The receiver looks the view up by id and runs RemoveInstantiatedGO(localOnly: true)
    /// (pun/PhotonNetwork.cs:4168-4181, 3090-3149): local only, no server cache or buffer change, nothing for anyone else.
    /// Once per (actor, view) per level. Only records and answers; a game without ghosts sends nothing.
    /// Not recorded: anything outside a steady host level (generation, scene unload, restarts), and player avatars (their
    /// duplicates have their own path, StaleAvatarCacheClean).
    /// </summary>
    internal static class GhostRepair
    {
        /// <summary>A destroy the client may simply not have processed yet; such an RPC is not a ghost.</summary>
        private const float InFlightSeconds = 3f;
        private const int MaxRecords = 5000;

        // View id -> (level serial, realtime destroyed, object name).
        private static readonly Dictionary<int, (int level, float at, string name)> Destroyed = new Dictionary<int, (int, float, string)>();
        // (actor << 32) | view id: already told.
        private static readonly HashSet<long> Told = new HashSet<long>();

        static GhostRepair()
        {
            JoinTracker.NewLevel += Reset;
        }

        private static void Reset()
        {
            FlushQuieted();
            Destroyed.Clear();
            Told.Clear();
        }

        internal static void NoteDestroyed(PhotonView pv)
        {
            if (!Net.IsHost || !(Cfg.GhostRepair.Value || Cfg.QuietLateRpcs.Value) || pv == null || pv.ViewID <= 0) return;
            if (ConnectionHandler.AppQuits || !PhotonNetwork.IsMessageQueueRunning || !JoinTracker.HostSteady()) return;
            if (Destroyed.Count >= MaxRecords) return;
            if (pv.GetComponent<PlayerAvatar>() != null) return;
            string name = pv.gameObject.name.Replace("(Clone)", "").Trim();
            Destroyed[pv.ViewID] = (JoinTracker.LevelSerial, Time.realtimeSinceStartup, name);
        }

        /// <summary>True: the RPC is for a view destroyed here this level; skip ExecuteRpc (only its warning).</summary>
        internal static bool OnRpcForMissingView(Hashtable rpcData, Player sender)
        {
            if (Destroyed.Count == 0 || !Net.IsHost) return false;
            if (sender == null || sender.IsLocal || rpcData == null || !(rpcData[(byte)0] is int id)) return false;
            if (!Destroyed.TryGetValue(id, out var rec) || rec.level != JoinTracker.LevelSerial) return false;
            // The id may have been taken again by a new object since.
            if (PhotonNetwork.GetPhotonView(id) != null) return false;

            if (Cfg.GhostRepair.Value && Time.realtimeSinceStartup - rec.at >= InFlightSeconds
                && Told.Add(((long)sender.ActorNumber << 32) | (uint)id)
                && Net.RawEvent(204, new Hashtable { { (byte)0, id } }, sender))
                Log.Info($"ghost repair: {sender.NickName} ({sender.ActorNumber}) still had {rec.name} (view {id}), destroyed here {Time.realtimeSinceStartup - rec.at:0}s ago; removed it on their side");

            if (!Cfg.QuietLateRpcs.Value) return false;
            // With the view missing, ExecuteRpc only logs "this PhotonView does not exist" and returns
            // (pun/PhotonNetwork.cs:2700-2716), so skipping it drops that warning and nothing else.
            _quieted++;
            QuietedViews.Add(id);
            return true;
        }

        private static int _quieted;
        private static readonly HashSet<int> QuietedViews = new HashSet<int>();

        private static void FlushQuieted()
        {
            if (_quieted > 0)
                Log.Info($"quieted {_quieted} late message(s) for {QuietedViews.Count} object(s) this level that were already destroyed here (players' games sent them before the destroy reached them; vanilla race)");
            _quieted = 0;
            QuietedViews.Clear();
        }
    }

    // Records every view destroyed on the host. PhotonNetwork.Destroy and the game's own Object.Destroy both end here
    // (MultiplayerPool.Destroy is a plain Object.Destroy, so no pooled view skips it).
    [LatePatch]
    [HarmonyPatch(typeof(PhotonView), nameof(PhotonView.OnDestroy))]
    internal static class GhostRepairNoteDestroy
    {
        [HarmonyPrefix]
        private static void Prefix(PhotonView __instance)
        {
            try { GhostRepair.NoteDestroyed(__instance); }
            catch (Exception e) { Log.Debug("ghost repair record failed: " + e.Message); }
        }
    }

    // ExecuteRpc runs for every incoming RPC (pun/PhotonNetwork.cs:2655-2716). A cheap dictionary miss when the view
    // exists; the repair itself only fires for a view the host no longer has.
    [LatePatch]
    [HarmonyPatch(typeof(PhotonNetwork), nameof(PhotonNetwork.ExecuteRpc))]
    internal static class GhostRepairRpcWatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Hashtable rpcData, Player sender, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try { return !GhostRepair.OnRpcForMissingView(rpcData, sender); }
            catch (Exception e) { Log.Debug("ghost repair failed: " + e.Message); return true; }
        }
    }
}
