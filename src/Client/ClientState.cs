using System;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Client
{
    // Knows whether THIS machine joined someone else's room late (host not in the lobby menu).
    //
    // A "join session" starts when we enter a room as a non-master and ends when the next level scene starts
    // normally (a new LevelGenerator after the one we joined into), when we leave or when we become master.
    // The verdict is provisional until our first level in the session finishes generating: the joiner's
    // levelCurrent comes only from the (cached) UpdateLevelRPC, which is dispatched after the scene's Start
    // methods, and the joiner's LevelGenerator reads levelCurrent before it can become Generated.
    internal static class ClientState
    {
        private static Room _room;
        private static bool _session;
        private static bool _frozen;
        private static bool _late;
        private static bool _sawUpdateLevel;
        private static bool _provisionalLate;
        private static LevelGenerator _frozenGen;
        private static ClientStateRunner _runner;

        /// <summary>The host's final ReceiveSyncData chunk arrived in this join session (P10).</summary>
        internal static bool StatsReceived { get; private set; }

        internal static float SessionStartedAt { get; private set; } = -1f;

        private static bool IsClient => PhotonNetwork.InRoom && !PhotonNetwork.IsMasterClient;

        internal static bool InJoinSession => _session && IsClient;

        /// <summary>Joined late, as far as we know right now (false while undecided).</summary>
        internal static bool IsLateJoin => InJoinSession && (_frozen ? _late : (_sawUpdateLevel && _provisionalLate));

        /// <summary>Joined late, or still undecided. Use for waits and guards that must be active before the verdict.</summary>
        internal static bool MaybeLate => InJoinSession && (_frozen ? _late : (!_sawUpdateLevel || _provisionalLate));

        internal static void EnsureRunner()
        {
            if (_runner != null) return;
            var host = Plugin.Instance != null ? Plugin.Instance.gameObject : null;
            if (host == null) return;
            _runner = host.GetComponent<ClientStateRunner>();
            if (_runner == null) _runner = host.AddComponent<ClientStateRunner>();
        }

        internal static void OnUpdateLevel()
        {
            if (!InJoinSession || _frozen) return;
            _sawUpdateLevel = true;
            _provisionalLate = RunManager.instance != null && !SemiFunc.MenuLevel();
        }

        internal static void OnStatsSynced()
        {
            if (!InJoinSession || StatsReceived) return;
            StatsReceived = true;
            Log.Debug("client: stats sync received");
        }

        private static void StartSession()
        {
            _session = true;
            _frozen = false;
            _late = false;
            _sawUpdateLevel = false;
            _provisionalLate = false;
            _frozenGen = null;
            StatsReceived = false;
            SessionStartedAt = Time.realtimeSinceStartup;
            LoadingFallback.Reset();
            JoinRetry.OnJoined();
            Log.Debug("client: joined a room as a client; watching for a late join");
        }

        private static void EndSession(string why)
        {
            if (!_session) return;
            bool wasLate = _frozen ? _late : _provisionalLate;
            _session = false;
            _frozen = false;
            _late = false;
            _frozenGen = null;
            StatsReceived = false;
            SessionStartedAt = -1f;
            LoadingFallback.Reset();
            if (wasLate) Log.Info($"client: late-join fixes off ({why})");
        }

        internal static void Tick()
        {
            if (!Plugin.LatePassDone) return;
            var room = PhotonNetwork.InRoom ? PhotonNetwork.CurrentRoom : null;
            if (room != _room)
            {
                _room = room;
                EndSession(room == null ? "left the room" : "new room");
                if (room != null && !PhotonNetwork.IsMasterClient) StartSession();
            }
            if (!_session) return;
            if (PhotonNetwork.IsMasterClient) { EndSession("became master"); return; }

            var lg = LevelGenerator.Instance;
            if (!_frozen)
            {
                if (lg != null && lg.Generated && RunManager.instance != null)
                {
                    _frozen = true;
                    _frozenGen = lg;
                    _late = !SemiFunc.MenuLevel();
                    var lvl = RunManager.instance.levelCurrent;
                    if (_late) Log.Info($"client: joined late into {(lvl != null ? lvl.name : "?")}; client fixes active for this level");
                    else Log.Debug("client: joined normally (menu level)");
                }
            }
            else if (lg != null && lg != _frozenGen)
            {
                EndSession("the next level started");
                return;
            }

            if (IsLateJoin) LoadingFallback.Tick();
        }
    }

    internal sealed class ClientStateRunner : MonoBehaviour
    {
        private bool _failedOnce;

        private void Update()
        {
            try { ClientState.Tick(); }
            catch (Exception e)
            {
                if (_failedOnce) return;
                _failedOnce = true;
                Log.Warn("client state tick failed: " + e.GetBaseException().Message);
            }
        }
    }

    // The runner must exist before we join a room; every join goes through NetworkConnect.
    [ClientFix]
    [HarmonyPatch(typeof(NetworkConnect), "Start")]
    internal static class ClientStateBoot
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix() => ClientState.EnsureRunner();
    }

    [ClientFix]
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.UpdateLevel))]
    internal static class UpdateLevelHooks
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix()
        {
            if (Net.IsHost) return;
            ClientState.EnsureRunner();
            try { ClientState.OnUpdateLevel(); }
            catch (Exception e) { Log.Debug("client: UpdateLevel tracking failed: " + e.Message); }
            try { ResultScreenRelatch.AfterUpdateLevel(); }
            catch (Exception e) { Log.Debug("client: result screen re-latch failed: " + e.Message); }
        }
    }
}
