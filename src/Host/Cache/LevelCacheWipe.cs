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

                var filter = new Hashtable { { KeyPersist, false } };
                var opts = new RaiseEventOptions
                {
                    CachingOption = EventCaching.RemoveFromRoomCache,
                    Receivers = ReceiverGroup.MasterClient,
                };
                bool sent = PhotonNetwork.NetworkingClient.OpRaiseEvent(AnyEventCode, filter, opts, SendOptions.SendReliable);
                WipeSentThisCall = sent;
                if (sent) Log.Info("level change: removed the non-persistent room cache of the old level");
                else Log.Warn("level change: room cache wipe was not sent");
            }
            catch (Exception e)
            {
                Log.Warn("level cache wipe failed: " + e.GetBaseException().Message);
            }
        }
    }
}
