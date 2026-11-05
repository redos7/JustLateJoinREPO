using System;
using System.Collections;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;
using UnityEngine.SceneManagement;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace LateJoin.Host.Cache
{
    // S0b gap: the per-level wipe runs at ChangeLevel, but the old scene keeps running through the outro and Reload.
    // A player still loading when the host changed level (slow lobby loader, pending late joiner) instantiates its
    // avatar in the old scene after the wipe. That 202 and its buffered AddToStatsManagerRPC would stay cached for
    // the whole next level, and the next joiner's PlayerAvatar.Awake keeps that oldest avatar and destroys the real
    // one (acs/PlayerAvatar.cs:359-367). So the host removes exactly those objects from the cache, and does not
    // create a death head and tumble for them.
    internal static class StaleScene
    {
        /// <summary>Host is leaving this scene: anything instantiated now belongs to a scene that is about to unload.</summary>
        internal static bool Leaving()
        {
            var rm = RunManager.instance;
            if (rm == null || !rm.restarting) return false;
            if (SceneManager.GetActiveScene().name == "Reload") return true;
            // The new Main's LevelGenerator is not Generated until its generation finishes, after restarting is cleared.
            var lg = LevelGenerator.Instance;
            return lg != null && lg.Generated;
        }
    }

    [HarmonyPatch(typeof(PlayerAvatar), "Awake")]
    internal static class StaleAvatarCacheClean
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (!Net.IsHost || __instance == null || !StaleScene.Leaving()) return;
            var pv = __instance.photonView;
            if (pv == null || pv.Owner == null || pv.Owner.IsLocal || !pv.isRuntimeInstantiated || pv.InstantiationId <= 0) return;
            Log.Info($"{pv.Owner.NickName}'s avatar arrived in a scene the host is leaving; removing it from the room cache");
            int inst = pv.InstantiationId, view = pv.ViewID;
            Clean(inst, view);
            // Its own buffered RPCs (AddToStatsManagerRPC from Start) can still be on their way: clean once more.
            Plugin.Instance.StartCoroutine(CleanLater(inst, view));
        }

        private static IEnumerator CleanLater(int inst, int view)
        {
            yield return new WaitForSecondsRealtime(2f);
            if (Net.IsHost) Clean(inst, view);
        }

        // Same filters PUN uses itself: ServerCleanInstantiateAndDestroy (202 by key 7) and OpCleanRpcBuffer (200 by key 0).
        private static void Clean(int inst, int view)
        {
            try
            {
                var opts = new RaiseEventOptions { CachingOption = EventCaching.RemoveFromRoomCache };
                PhotonNetwork.NetworkingClient.OpRaiseEvent(202, new Hashtable { { (byte)7, inst } }, opts, SendOptions.SendReliable);
                PhotonNetwork.NetworkingClient.OpRaiseEvent(200, new Hashtable { { (byte)0, view } }, opts, SendOptions.SendReliable);
            }
            catch (Exception e) { Log.Warn("stale avatar cache clean failed: " + e.GetBaseException().Message); }
        }
    }

    // Do not create a death head and tumble (cached host 202s) for an avatar in a scene that is unloading.
    [HarmonyPatch(typeof(LevelGenerator), nameof(LevelGenerator.PlayerSpawn))]
    internal static class StaleScenePlayerSpawnSkip
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (Net.IsHost && StaleScene.Leaving())
                {
                    Log.Debug("PlayerSpawn skipped: the host is leaving this scene");
                    return false;
                }
            }
            catch (Exception e) { Log.Debug("stale PlayerSpawn check: " + e.Message); }
            return true;
        }
    }
}
