using System;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Host.Steps
{
    // Item 14a (docs/vanilla-sync-research.md): every later joiner replays the host's EnemySpawnTargetRPC(N) (AllBuffered,
    // acs/LevelGenerator.cs:2700). An EnemyParent.Setup that completes on that joiner after its own Generated skips
    // EnemiesSpawned++, so EnemiesSpawned >= N stays false and nobody is registered with any enemy (acs/EnemyParent.cs:
    // 106-136; Setup only from Awake, :94). Right after the host's GenerateDoneApply (the GenerateDone AllBuffered is in
    // the cache by then) the host appends one more cache entry, EnemySpawnTargetRPC(0), as a raw RPC event built like
    // PUN's own (pun/PhotonNetwork.cs:3385-3404, key 9 as for AllBuffered, :3439-3449, so the per-level wipe {9:false}
    // removes it). A joiner then replays N, GenerateDone, 0: each later Setup sees a target of 0 and registers the whole
    // PlayerList (PlayerAdded is a TryAdd); EnemySpawnReady needs a target > 0, so no EnemyReadyRPC (:2813-2820). The
    // target is not read anywhere else on a client. EnemySync.Registration (740) still sends its targeted RPC(0) and the
    // SetupDone resend for joiners whose Setups already ran.
    // Receivers = MasterClient, so nobody in the room gets it live; only the host itself, as an echo, which
    // EnemyTargetCacheEchoGuard drops (the host keeps its target N). Unverified server behaviour: whether Photon replays a
    // cached event raised for the MasterClient group to joiners (live test with a logging client). If it does not, nothing
    // happens (today's behaviour); switch LiveToOthers on, then every in-room client gets target 0 live once, harmless
    // because they are all past EnemySpawnReady (the host waited for each one's EnemyReadyRPC) and 0 only lets later
    // Setups register everyone.
    // Never removed early with {0: lgViewID} (that would also remove N and GenerateDone).
    [HarmonyPatch(typeof(LevelGenerator), "GenerateDoneApply")]
    internal static class EnemyTargetCache
    {
        private const string Method = "EnemySpawnTargetRPC";
        private const bool LiveToOthers = false;

        /// <summary>The LevelGenerator this level's entry was appended for (once per instance).</summary>
        internal static LevelGenerator SentFor;

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(LevelGenerator __instance)
        {
            if (!Net.IsHost || Cfg.EnemyTargetCache == null || !Cfg.EnemyTargetCache.Value) return;
            if (__instance == null || __instance != LevelGenerator.Instance || SentFor == __instance) return;
            if (!GameManager.Multiplayer() || PhotonNetwork.OfflineMode) return;
            // The host's N went out only here (acs/LevelGenerator.cs:584-586, 2698-2701); 0 enemies means no gate to open.
            var lvl = __instance.Level;
            if (lvl == null || !lvl.HasEnemies || __instance.DebugNoEnemy || __instance.EnemiesSpawnTarget <= 0) return;
            var pv = __instance.PhotonView;
            if (pv == null || pv.ViewID == 0) return;
            SentFor = __instance;

            var ev = new Hashtable();
            ev[(byte)0] = pv.ViewID;
            if (pv.Prefix > 0) ev[(byte)1] = (short)pv.Prefix;
            ev[(byte)2] = PhotonNetwork.ServerTimestamp;
            ev[(byte)3] = Method;
            ev[(byte)4] = new object[] { 0 };
            ev[(byte)9] = pv.PersistAcrossSceneReset;
            var opts = new RaiseEventOptions
            {
                CachingOption = EventCaching.AddToRoomCache,
                Receivers = LiveToOthers ? ReceiverGroup.Others : ReceiverGroup.MasterClient,
            };
            try
            {
                bool ok = PhotonNetwork.NetworkingClient.OpRaiseEvent(200, ev, opts, SendOptions.SendReliable);
                Log.Info($"[14a] cached enemy registration for later joiners (target 0 after {__instance.EnemiesSpawnTarget}){(ok ? "" : ": send failed")}");
            }
            catch (Exception e)
            {
                Log.Warn("[14a] caching the enemy target failed: " + e.GetBaseException().Message);
            }
        }
    }

    // The host's own echo of the entry above (Receivers = MasterClient reaches the sender when it is the master). Only that
    // exact case is dropped: master, already generated, target 0, from itself, for the LevelGenerator it was sent for.
    // Vanilla's own N (sent before Generated) and EnemySync.Registration's targeted sends (never to the host) are untouched.
    [HarmonyPatch(typeof(LevelGenerator), "EnemySpawnTargetRPC")]
    internal static class EnemyTargetCacheEchoGuard
    {
        [HarmonyPrefix]
        private static bool Prefix(LevelGenerator __instance, int _amount, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (_amount != 0 || !PhotonNetwork.IsMasterClient || __instance == null || !__instance.Generated) return true;
                if (EnemyTargetCache.SentFor != __instance || _info.Sender == null || !_info.Sender.IsLocal) return true;
                Log.Debug("[14a] ignored the host's own cached enemy target echo");
                return false;
            }
            catch (Exception e)
            {
                Log.Debug("[14a] echo guard failed: " + e.Message);
                return true;
            }
        }
    }
}
