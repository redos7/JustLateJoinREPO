using System;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Host.Cache
{
    // S0b: nothing in vanilla removes earlier levels' cached instantiations (202), buffered RPCs (200) and
    // scene destroys (204) while a run goes on, so a late joiner would replay every level of the run.
    // This sends exactly the cache half of PhotonNetwork.DestroyNonPersistent(false) (PhotonNetwork.cs:3064-3077):
    // event 0 (= any code) with filter {9:false}, RemoveFromRoomCache, from all senders. It skips the 207 destroy
    // broadcast and the local cleanup; the scene change destroys the old objects anyway.
    // Persistent Voice objects (InstantiatePersistent, 9:true, PhotonNetwork.cs:2093) and their buffered RPCs
    // (9 = view.PersistAcrossSceneReset, :3445/:3456) do not match and survive.
    // It runs before ChangeLevel sends AllPlayersDeadRPC (:400 via AllPlayersDeadSet) and UpdateLevelRPC (:403),
    // both OthersBuffered on the same reliable channel, so the new level's copies are cached after the wipe.
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
    internal static class LevelCacheWipe
    {
        private const byte AnyEventCode = 0;
        private const byte KeyPersist = 9;

        /// <summary>Item 1: the wipe went out in the ChangeLevel call that is running now. LevelStartStats (postfix) reads and clears it.</summary>
        internal static bool WipeSentThisCall;

        // The wipe goes out when ChangeLevel is called, but the old scene keeps running until every player's outro is done
        // (acs/RunManager.cs:426-461; LoadLevel("Reload") only at :502). Whatever the host network-instantiates in that
        // time (a duct-taped grenade's three grenades, an enemy's dropped valuable, staff projectiles, rock-slide rocks, an
        // upgrade-stand reroll) is cached AFTER the wipe (every 202 is cached, pun/Photon.Pun/PhotonNetwork.cs:2060-2097)
        // and dies with the scene without a PhotonNetwork.Destroy. Every late joiner of the next level would then
        // instantiate it: an object only they see and can grab, and the host gets their grab RPCs for a view it does not
        // have. So while the old scene is ending, each such instantiate is taken out of the cache again right away
        // (InstantiateRecorderPatch). Players in the room already have the object live; it dies with the scene.
        private static float _oldSceneEndingAt = -1f;
        private const float OldSceneEndingMax = 60f;

        static LevelCacheWipe()
        {
            // The new scene's LevelGenerator.Awake (NewLevel) runs before any Start there, so the host's own avatar and the
            // new level's objects are never touched; the scene switch itself clears it too.
            JoinTracker.NewLevel += () => _oldSceneEndingAt = -1f;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += (a, b) => _oldSceneEndingAt = -1f;
        }

        // ChangeLevel calls RestartScene itself, in the same frame. A frame number needs no reset when ChangeLevel throws.
        private static int _changeLevelFrame = -1;

        /// <summary>This frame's ChangeLevel has already done the level-change work (see LevelReload).</summary>
        internal static bool InChangeLevel => _changeLevelFrame == UnityEngine.Time.frameCount;

        /// <summary>The wipe for the next level went out and the old scene is still running (its outro).</summary>
        internal static bool OldSceneEnding
        {
            get
            {
                if (_oldSceneEndingAt < 0f) return false;
                var rm = RunManager.instance;
                if (rm == null || !rm.restarting || UnityEngine.Time.realtimeSinceStartup - _oldSceneEndingAt > OldSceneEndingMax)
                {
                    _oldSceneEndingAt = -1f;
                    return false;
                }
                return true;
            }
        }

        /// <summary>Removes one non-persistent instantiate the host just sent from the room cache (see <see cref="OldSceneEnding"/>).</summary>
        internal static void Uncache(Hashtable instantiateEvent)
        {
            if (instantiateEvent == null || !Net.IsHost) return;
            if (instantiateEvent.ContainsKey(KeyPersist) && instantiateEvent[KeyPersist] is bool keep && keep) return; // Voice
            if (!(instantiateEvent[(byte)7] is int id) || id == 0) return;
            var opts = new RaiseEventOptions { CachingOption = EventCaching.RemoveFromRoomCache };
            // Same removal as ChildDestroyLog.CleanRootCache: code 202, filter on the instantiation id (key 7).
            if (PhotonNetwork.NetworkingClient.OpRaiseEvent(202, new Hashtable { { (byte)7, id } }, opts, SendOptions.SendReliable))
                Log.Info($"level change: an object created during the outro (view {id}) was kept out of the next level's room cache");
        }

        // Last, so __runOriginal sees every other mod's prefix. Never returns false (C13).
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(RunManager __instance, bool __runOriginal)
        {
            WipeSentThisCall = false;
            try
            {
                if (!__runOriginal || __instance == null) return;
                // Vanilla early return (RunManager.cs:305): on the master only `restarting` stops ChangeLevel.
                if (__instance.restarting) return;
                if (!Net.IsHost || !GameManager.Multiplayer() || PhotonNetwork.OfflineMode) return;

                _changeLevelFrame = UnityEngine.Time.frameCount;
                WipeSentThisCall = Send("level change");
            }
            catch (Exception e)
            {
                Log.Warn("level cache wipe failed: " + e.GetBaseException().Message);
            }
        }

        /// <summary>Sends the wipe and marks the old scene as ending. False (and a warning) when it could not be sent.</summary>
        internal static bool Send(string what)
        {
            var filter = new Hashtable { { KeyPersist, false } };
            var opts = new RaiseEventOptions
            {
                CachingOption = EventCaching.RemoveFromRoomCache,
                Receivers = ReceiverGroup.MasterClient,
            };
            bool sent = PhotonNetwork.NetworkingClient.OpRaiseEvent(AnyEventCode, filter, opts, SendOptions.SendReliable);
            if (sent) _oldSceneEndingAt = UnityEngine.Time.realtimeSinceStartup;
            if (sent) Log.Info(what + ": removed the non-persistent room cache of the old level");
            else Log.Warn(what + ": room cache wipe was not sent");
            return sent;
        }
    }
}
