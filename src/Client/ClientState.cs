using System;
using ExitGames.Client.Photon;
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

        // Audit [15]: only a LateJoin host pushes a targeted ReceiveSyncData to a late joiner (Level.Stats, E1). Vanilla's
        // SyncAllDictionaries goes to Others, unbuffered, at level change (acs/PunManager.cs:1036-1083), so on any other
        // host StatsReceived never turns true and the stats-gated waits would run their full length on vanilla defaults.
        private const float StatsWaitLateJoinHost = 30f;
        private const float StatsWaitOtherHost = 3f;
        private static bool _lateJoinHost;
        private static bool _listening;

        /// <summary>
        /// Most seconds a stats-gated client wait (charging station, grabber, controller upgrades) holds out for the host's
        /// stats: 30 s on a host known to run LateJoin, 3 s otherwise. Re-read it while waiting: the proof can show up
        /// after the wait started.
        /// </summary>
        // Trade-off: a LateJoin host is only known by its tags or its mod-channel traffic. A JLJ build older than audit [1]
        // has no room-list tag, and a public server-list room has no Steam lobby on the joiner, so such a host gets the
        // 3 s wait unless one of its mod-channel messages arrives first; its stats then land after the reads, as on vanilla.
        internal static float StatsWait => HostRunsLateJoin() ? StatsWaitLateJoinHost : StatsWaitOtherHost;

        /// <summary>
        /// The host of this room runs LateJoin: it published the room-list or Steam lobby tag (GateController), or it sent
        /// us a mod-channel message. Sticky per session once true.
        /// </summary>
        internal static bool HostRunsLateJoin()
        {
            if (_lateJoinHost) return true;
            try
            {
                var props = PhotonNetwork.CurrentRoom?.CustomProperties;
                if (props != null && props.ContainsKey(Host.Gate.GateController.RoomListTag)) return _lateJoinHost = true;
            }
            catch { /* no room yet */ }
            if (JoinRetry.HostRunsLateJoin()) return _lateJoinHost = true;
            return false;
        }

        // Any mod-channel message from the master proves a LateJoin host, tag or not (same checks as ModChannel.OnEvent).
        private static void Listen()
        {
            if (_listening) return;
            PhotonNetwork.NetworkingClient.EventReceived += OnEvent;
            _listening = true;
        }

        private static void OnEvent(EventData ev)
        {
            if (ev == null || ev.Code != ModChannel.EventCode || !_session || _lateJoinHost) return;
            try
            {
                var master = PhotonNetwork.MasterClient;
                if (master == null || ev.Sender != master.ActorNumber || PhotonNetwork.IsMasterClient) return;
                if (!(ev.CustomData is object[] data) || data.Length != 3 || !(data[0] is string tag) || tag != ModdedHello.Magic) return;
                _lateJoinHost = true;
                Log.Debug("client: the host runs LateJoin (mod channel)");
            }
            catch (Exception e) { Log.Debug("client: mod channel check failed: " + e.Message); }
        }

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
            _lateJoinHost = false;
            SessionStartedAt = Time.realtimeSinceStartup;
            LoadingFallback.Reset();
            ModdedHello.Reset();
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
            _lateJoinHost = false;
            SessionStartedAt = -1f;
            LoadingFallback.Reset();
            ModdedHello.Reset();
            if (wasLate) Log.Info($"client: late-join fixes off ({why})");
        }

        internal static void Tick()
        {
            if (!Plugin.LatePassDone) return;
            Listen();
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

            if (!MaybeLate) return;
            ModdedHello.Tick();
            if (!IsLateJoin) return;
            LoadingFallback.Tick();
        }
    }

    // Audit [14]: the host cannot tell a modded late joiner from a vanilla one, so it holds our loading screen for the
    // vanilla-only catch-up (HostHold / fog tour) we do not need (we get the explored rooms over the mod channel).
    // Tell the master once per scene, as soon as our avatar exists: one raw event on the mod channel's code with the
    // same magic tag and a client->master kind. Vanilla machines have no handler for the code; a host whose mod channel
    // only takes master->client messages ignores it (ModChannel.OnEvent drops it on the master). PlayerAvatar.instance is
    // set in PlayerAvatar.Start, after NetworkManager.Start sent this scene's PlayerSpawnedRPC (same sender, reliable, in
    // order), which is when the host starts a new Attempt for us, so a per-Attempt flag on the host sees it. Gated on
    // MaybeLate, not IsLateJoin: the verdict needs the cached UpdateLevelRPC, which can be dispatched long after the host
    // reached its hold. A host with no join entry for us (we joined normally) ignores it.
    // Magic and Kind mirror ModChannel's private Magic and its Kind enum (64 is kept clear of it for client->master).
    internal static class ModdedHello
    {
        /// <summary>Same code and magic as <see cref="ModChannel"/>; the kind marks the client->master direction.</summary>
        internal const byte EventCode = ModChannel.EventCode;
        internal const string Magic = "JLJ1";
        internal const byte Kind = ModChannel.ClientModdedKind;

        private static LevelGenerator _sentFor;

        internal static void Reset() => _sentFor = null;

        internal static void Tick()
        {
            var lg = LevelGenerator.Instance;
            if (lg == null || lg == _sentFor) return;
            var me = PlayerAvatar.instance;
            if (me == null || me.photonView == null || me.photonView.ViewID == 0 || !me.photonView.IsMine) return;
            var master = PhotonNetwork.MasterClient;
            if (master == null || master.IsLocal) return;
            _sentFor = lg; // one try per scene, sent or not
            try
            {
                var opts = new RaiseEventOptions { Receivers = ReceiverGroup.MasterClient };
                bool sent = PhotonNetwork.NetworkingClient.OpRaiseEvent(EventCode, new object[] { Magic, Kind, MyPluginInfo.PLUGIN_VERSION }, opts, SendOptions.SendReliable);
                Log.Debug(sent ? "client: told the host this joiner runs the mod" : "client: could not tell the host this joiner runs the mod");
            }
            catch (Exception e) { Log.Debug("client: modded hello failed: " + e.Message); }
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
