using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Core
{
    /// <summary>How far a late joiner has got, as seen by the host from the joiner's own vanilla messages.</summary>
    public enum JoinPhase
    {
        /// <summary>In the Photon room, still loading the scene and its cache.</summary>
        Entered = 0,
        /// <summary>The joiner's NetworkManager.Start ran in the host's Main scene (NetworkManager.PlayerSpawnedRPC). Anything sent from now on is dispatched after the joiner's cache.</summary>
        InScene = 1,
        /// <summary>The joiner's module generation finished (LevelGenerator.ModulesReadyRPC).</summary>
        ModulesReady = 2,
        /// <summary>The joiner's level is generated and its avatar is spawned (its own first PlayerHealth.UpdateHealthRPC from Fetch,
        /// LevelGenerator.PlayerSpawnedRPC, or its own PlayerAvatar.LoadingLevelAnimationCompletedRPC).</summary>
        Generated = 3,
        /// <summary>The joiner reached gameState.Main and linked its voice (PlayerAvatar.UpdateMyPlayerVoiceChat). The entry is removed right after.</summary>
        Joined = 4,
    }

    /// <summary>Host-side record of one late joiner. Exists only from OnPlayerEnteredRoom (outside the lobby menu) until Joined or leave.</summary>
    internal sealed class JoinEntry
    {
        internal readonly int Actor;
        internal readonly Player Player;
        internal readonly float EnteredAt;

        internal JoinPhase Phase;
        internal float PhaseAt;

        /// <summary>Host was not in a steady, generated Main when this player entered (closing the room is asynchronous).</summary>
        internal bool EnteredDuringTransition;
        /// <summary>The host changed level while this player was still pending.</summary>
        internal bool CarriedOverLevel;
        /// <summary>A phase timed out. Barriers and the join gate stop waiting for them; catch-up still runs if they get there.</summary>
        internal bool Excluded;
        /// <summary>The joiner got this level's module connections live: it was in the room when the level scene started, or its
        /// ModulesReadyRPC arrived before the host started catch-up. Steps must not replay modules.</summary>
        internal bool SkipModuleReplay;
        /// <summary>Their scene is up but the host is still generating; catch-up waits for the host.</summary>
        internal bool AwaitingHostGenerated;
        internal float HostGeneratedSeenAt = -1f;
        internal int ModulesReadyLevel = -1;
        /// <summary>Generated/Joined signals that arrived while AwaitingHostGenerated; replayed in order by EnterInScene.</summary>
        internal int GeneratedSeenLevel = -1;
        internal bool JoinedSeen;
        /// <summary>JoinTracker.LevelSerial when this entry last reached InScene.</summary>
        internal int LevelSerial = -1;
        /// <summary>JoinTracker.LevelSerial of this joiner's last NetworkManager.PlayerSpawnedRPC. Its other phase signals only
        /// count after one in the host's current level (#8).</summary>
        internal int SceneLevel = -1;
        /// <summary>Bumped when SignalsReset fires: Generated/Joined stages run again under the new value (#8).</summary>
        internal int Attempt;
        /// <summary>Audit [2]: realtime the host first saw this entry's avatar holding its Start before the entry reached
        /// InScene in this level (its PlayerSpawnedRPC still queued behind the avatar's instantiate). -1 when not seen.</summary>
        internal float HeldSeenAt = -1f;

        /// <summary>S2: the host avatar's levelAnimationCompleted was already true when this player entered, so the host's own
        /// live send cannot have reached them (HostHold). Only for the level they entered in; false once carried over.</summary>
        internal bool HostFlagAtEntry;
        /// <summary>Item 6: entered while the host's level was not generated yet, so other clients' Generate may wait for its ModulesReadyRPC.</summary>
        internal bool EnteredBeforeGenerated;
        /// <summary>Realtime this entry reached Generated in its current scene/attempt; -1 when not yet.</summary>
        internal float GeneratedAt = -1f;
        /// <summary>Realtime the joiner's own LoadingLevelAnimationCompletedRPC reached the host in this scene (it played the
        /// animated loading path, acs/LoadingUI.cs:225-283); -1 when not seen.</summary>
        internal float OwnLoadDoneAt = -1f;
        /// <summary>Item 6 A: realtime this excluded entry was first seen blocking other clients' ModulesReady barrier; -1 when not.</summary>
        internal float BlockingSince = -1f;
        /// <summary>Item 5: loading-release re-send rounds in this level, and when the last one ran.</summary>
        internal int WatchdogRounds;
        internal float WatchdogAt = -1f;

        private readonly HashSet<string> _once = new HashSet<string>();

        internal JoinEntry(Player p)
        {
            Player = p;
            Actor = p.ActorNumber;
            EnteredAt = PhaseAt = Time.realtimeSinceStartup;
        }

        internal string Name => Player?.NickName ?? ("#" + Actor);

        /// <summary>True the first time a key is seen for this entry. Use it for anything with side effects when repeated.</summary>
        internal bool Once(string key) => _once.Add(key);

        /// <summary>The key was already spent with <see cref="Once"/>. Does not spend it.</summary>
        internal bool Spent(string key) => _once.Contains(key);

        internal float SincePhase => Time.realtimeSinceStartup - PhaseAt;
    }

    /// <summary>
    /// Host: tracks late joiners through <see cref="JoinPhase"/> and raises events the catch-up runner and
    /// the barrier patches use. Clients: inert.
    /// </summary>
    internal sealed class JoinTracker : MonoBehaviour, IInRoomCallbacks, IMatchmakingCallbacks
    {
        internal static JoinTracker Instance { get; private set; }

        /// <summary>Increments every time a new LevelGenerator (= new level scene) appears.</summary>
        internal static int LevelSerial { get; private set; }

        /// <summary>Raised on the host when an entry reaches a phase (after its own bookkeeping).</summary>
        internal static event Action<JoinEntry> PhaseReached;
        /// <summary>Raised on the host when a pending joiner leaves or is dropped.</summary>
        internal static event Action<JoinEntry> Dropped;
        /// <summary>Raised on every machine when a new level scene starts (new LevelGenerator instance). Reset per-level state here.</summary>
        internal static event Action NewLevel;
        /// <summary>Raised on the host when a joiner's earlier phase signals in this level turn out to be from its previous scene (#8).</summary>
        internal static event Action<JoinEntry> SignalsReset;

        private readonly Dictionary<int, JoinEntry> _entries = new Dictionary<int, JoinEntry>();
        /// <summary>Actor -> realtime they reached InScene through the late path, this level only.</summary>
        private readonly Dictionary<int, float> _lateArrivals = new Dictionary<int, float>();
        private LevelGenerator _seenLevelGen;
        private bool _callbacksRegistered;

        private void Awake() => Instance = this;

        /// <summary>Called from the late patch pass; touching PhotonNetwork during the chainload is unsafe.</summary>
        internal void RegisterCallbacks()
        {
            if (_callbacksRegistered) return;
            PhotonNetwork.AddCallbackTarget(this);
            _callbacksRegistered = true;
        }

        private void OnDestroy()
        {
            if (_callbacksRegistered) PhotonNetwork.RemoveCallbackTarget(this);
        }

        // ---- queries used by patches -------------------------------------------------------------

        internal static IEnumerable<JoinEntry> Entries => Instance == null ? Enumerable.Empty<JoinEntry>() : Instance._entries.Values;

        /// <summary>Host has at least one pending late joiner. Cheap; safe to call every frame.</summary>
        internal static bool AnyPending => Instance != null && Instance._entries.Count > 0 && Net.IsHost;

        internal static JoinEntry Get(int actor) => Instance != null && Instance._entries.TryGetValue(actor, out var e) ? e : null;
        internal static JoinEntry Get(Player p) => p == null ? null : Get(p.ActorNumber);

        /// <summary>Host: the player is a late joiner who has not finished joining. Vanilla barriers (outro, ready checks, all-dead) must not wait for them.</summary>
        internal static bool IsPending(Player p) => Net.IsHost && Get(p) != null;

        internal static bool IsPending(PlayerAvatar a)
        {
            if (a == null || a.photonView == null) return false;
            return IsPending(a.photonView.Owner);
        }

        /// <summary>
        /// A pending joiner that still blocks reopening the room: not yet ModulesReady in this level. An excluded one counts
        /// too while it never sent ModulesReadyRPC here: every client's Generate() waits for that RPC from each room player,
        /// so the next joiner would hang behind them (#13).
        /// </summary>
        internal static bool AnyJoinerLoading => Entries.Any(e => e.Phase < JoinPhase.ModulesReady && (!e.Excluded || e.ModulesReadyLevel != LevelSerial));

        /// <summary>
        /// Item 6 B: a pending joiner that has not sent ModulesReadyRPC in this level. A new joiner's Generate would wait for it
        /// (acs/LevelGenerator.cs:512-517), so the gate stays closed on this whatever OneJoinerAtATime says.
        /// </summary>
        internal static bool AnyUnreported => Entries.Any(e => e.ModulesReadyLevel != LevelSerial && e.Phase < JoinPhase.ModulesReady);

        /// <summary>When this actor arrived through the late path in the current level (realtime), if they did.</summary>
        internal static bool LateArrivalTime(int actor, out float t)
        {
            t = 0f;
            return Instance != null && Instance._lateArrivals.TryGetValue(actor, out t);
        }

        /// <summary>
        /// Realtime from which a host broadcast also reached this joiner live. A joiner that entered normally pauses
        /// its message queue while loading, so everything sent after OnPlayerEnteredRoom is dispatched after its
        /// cache, on views that exist (PhotonNetwork LoadLevel/IsMessageQueueRunning). A joiner that entered during a
        /// transition or was carried over a level change may have dispatched those in the wrong scene, so only
        /// messages after its InScene count.
        /// </summary>
        internal static float LiveSince(JoinEntry e)
        {
            if (e == null) return float.MaxValue;
            if (!e.EnteredDuringTransition && !e.CarriedOverLevel) return e.EnteredAt;
            return LateArrivalTime(e.Actor, out var t) ? t : float.MaxValue;
        }

        /// <summary>A host event at realtime <paramref name="t"/> was delivered to the joiner live (see LiveSince).</summary>
        internal static bool SeenLive(JoinEntry e, float t) => t >= 0f && t >= LiveSince(e);

        /// <summary>Host is in a generated level that is running (not loading, not transitioning).</summary>
        internal static bool HostSteady()
        {
            var lg = LevelGenerator.Instance;
            var gd = GameDirector.instance;
            var rm = RunManager.instance;
            return lg != null && lg.Generated && gd != null && gd.currentState == GameDirector.gameState.Main && rm != null && !rm.restarting;
        }

        /// <summary>
        /// Host finished generating this level (modules, navmesh, spawn and enemies are final) and is in its intro or running.
        /// Catch-up for a joiner whose scene is up must not wait for Main: in a level or shop the host's Start waits for
        /// that joiner's loading animation, which needs the catch-up (#0).
        /// </summary>
        internal static bool HostGenerated()
        {
            var lg = LevelGenerator.Instance;
            var gd = GameDirector.instance;
            var rm = RunManager.instance;
            return lg != null && lg.Generated && gd != null && rm != null && !rm.restarting
                   && (gd.currentState == GameDirector.gameState.Start || gd.currentState == GameDirector.gameState.Main);
        }

        // ---- signals from TrackerPatches ---------------------------------------------------------

        // #8: NetworkManager and LevelGenerator are scene views with the same IDs in every level, so a joiner that lags
        // behind a level change reaches the host's new level with messages from its previous scene. NetworkManager.Start
        // sends PlayerSpawnedRPC once per Main instance and one sender's messages arrive in order: signals before this
        // level's first PlayerSpawnedRPC are from an older scene, and a second one means the first and every signal since were.
        internal void OnSceneSpawned(Player sender)
        {
            var e = Get(sender);
            if (e == null) return;
            if (e.SceneLevel == LevelSerial)
            {
                // The InScene stage stays done (its sends landed in this new scene, behind the live module RPCs). A
                // Generated/Joined stage that ran landed before this scene was generated: Attempt lets them run again.
                Log.Info($"{e.Name} reached a newer scene; their earlier signals in this level came from the previous one");
                e.Attempt++;
                e.ModulesReadyLevel = -1;
                e.GeneratedSeenLevel = -1;
                e.JoinedSeen = false;
                e.OwnLoadDoneAt = -1f;
                try { SignalsReset?.Invoke(e); }
                catch (Exception ex) { Log.Error("SignalsReset handler threw: " + ex); }
            }
            e.SceneLevel = LevelSerial;
            if (!HostGenerated())
            {
                // Their scene is up while the host is still generating (entered in the close race, or carried over a level change).
                e.AwaitingHostGenerated = true;
                e.HostGeneratedSeenAt = -1f;
                Log.Info($"{e.Name} reached the scene while the host is not ready; catch-up waits for the host");
                return;
            }
            EnterInScene(e);
        }

        // While the host is still generating, later signals are only recorded: the runner must always queue
        // the InScene stage first, and the entry must not be removed before that stage was queued.

        internal void OnModulesReady(Player sender)
        {
            var e = Get(sender);
            if (e == null || e.SceneLevel != LevelSerial) return; // #8: from their previous scene
            e.ModulesReadyLevel = LevelSerial;
            if (e.AwaitingHostGenerated || e.Phase < JoinPhase.InScene)
            {
                e.SkipModuleReplay = true;
                return;
            }
            Advance(e, JoinPhase.ModulesReady);
        }

        internal void OnGenerated(Player sender)
        {
            var e = Get(sender);
            if (e == null || e.SceneLevel != LevelSerial) return; // #8
            if (e.AwaitingHostGenerated || e.Phase < JoinPhase.InScene) { e.GeneratedSeenLevel = LevelSerial; return; }
            Advance(e, JoinPhase.Generated);
        }

        /// <summary>The joiner's own LoadingLevelAnimationCompletedRPC (TrackLoadingDone). Also HostHold's proof.</summary>
        internal void OnOwnLoadingDone(Player sender)
        {
            var e = Get(sender);
            if (e == null || e.SceneLevel != LevelSerial) return; // #8
            if (e.OwnLoadDoneAt < 0f) e.OwnLoadDoneAt = Time.realtimeSinceStartup;
            OnGenerated(sender);
        }

        internal void OnJoined(Player sender)
        {
            var e = Get(sender);
            if (e == null || e.SceneLevel != LevelSerial) return; // #8
            if (e.AwaitingHostGenerated || e.Phase < JoinPhase.InScene)
            {
                e.GeneratedSeenLevel = LevelSerial;
                e.JoinedSeen = true;
                return;
            }
            Advance(e, JoinPhase.Generated); // in case the health message was missed
            Advance(e, JoinPhase.Joined);
            _entries.Remove(e.Actor);
            Log.Info($"{e.Name} finished joining ({Time.realtimeSinceStartup - e.EnteredAt:0.0}s)");
        }

        private void EnterInScene(JoinEntry e)
        {
            e.AwaitingHostGenerated = false;
            e.LevelSerial = LevelSerial;
            e.Phase = JoinPhase.Entered; // allow re-entering InScene in a new level
            e.Excluded = false; // progress in this level: normal timeouts again
            e.HeldSeenAt = -1f;
            e.GeneratedAt = -1f;
            e.WatchdogRounds = 0;
            e.WatchdogAt = -1f;
            // Keep the first arrival in this level: host broadcasts after it already reached the joiner's new Main (#8).
            if (!_lateArrivals.ContainsKey(e.Actor)) _lateArrivals[e.Actor] = Time.realtimeSinceStartup;
            Advance(e, JoinPhase.InScene);
            if (e.ModulesReadyLevel == LevelSerial) Advance(e, JoinPhase.ModulesReady);
            if (e.GeneratedSeenLevel == LevelSerial) Advance(e, JoinPhase.Generated);
            if (e.JoinedSeen)
            {
                e.JoinedSeen = false;
                OnJoined(e.Player);
            }
        }

        private void Advance(JoinEntry e, JoinPhase to)
        {
            if (e.Phase >= to) return;
            e.Phase = to;
            e.PhaseAt = Time.realtimeSinceStartup;
            if (to == JoinPhase.Generated) e.GeneratedAt = e.PhaseAt;
            Log.Info($"{e.Name}: {to}");
            try { PhaseReached?.Invoke(e); }
            catch (Exception ex) { Log.Error($"PhaseReached {to} handler threw: {ex}"); }
        }

        private void Drop(JoinEntry e, string why)
        {
            if (!_entries.Remove(e.Actor)) return;
            Log.Info($"{e.Name} dropped: {why}");
            try { Dropped?.Invoke(e); }
            catch (Exception ex) { Log.Error("Dropped handler threw: " + ex); }
        }

        // ---- per frame ---------------------------------------------------------------------------

        /// <summary>
        /// Called from LevelGenerator.Awake, and polled in Update as a fallback. Awake runs while the new scene loads, before
        /// PUN dispatches anything in it, so no joiner message of the new level is handled under the old serial (#8).
        /// </summary>
        internal void CheckNewLevel()
        {
            var lg = LevelGenerator.Instance;
            if (lg != null && lg != _seenLevelGen)
            {
                _seenLevelGen = lg;
                OnNewLevelScene();
            }
        }

        private void Update()
        {
            CheckNewLevel();
            Host.Barriers.HostHold.Tick(); // clears itself when not hosting

            if (!Net.IsHost)
            {
                if (_entries.Count > 0) _entries.Clear();
                return;
            }
            if (SemiFunc.RunIsLobbyMenu())
            {
                // The lobby menu is vanilla's job (it already supports joining there). levelCurrent already says
                // lobby menu during the game-over outro and Reload, where the barrier relaxers still need the entries.
                var rm = RunManager.instance;
                bool arrived = rm != null && !rm.restarting;
                foreach (var e in _entries.Values.ToList())
                {
                    if (arrived) Drop(e, "host is in the lobby menu");
                    else if (!Net.InRoom(e.Player)) Drop(e, "left the room");
                }
                return;
            }

            float now = Time.realtimeSinceStartup;
            bool generated = HostGenerated();
            foreach (var e in _entries.Values.ToList())
            {
                if (!Net.InRoom(e.Player)) { Drop(e, "left the room"); continue; }

                if (e.AwaitingHostGenerated && generated)
                {
                    if (e.HostGeneratedSeenAt < 0f) e.HostGeneratedSeenAt = now;
                    // Give a joiner that kept up with the host a moment to report ModulesReady first.
                    if (e.SkipModuleReplay || now - e.HostGeneratedSeenAt > 3f) EnterInScene(e);
                }

                float limit = e.Phase switch
                {
                    JoinPhase.Entered => Cfg.InSceneTimeout.Value,
                    JoinPhase.InScene => Cfg.GeneratedTimeout.Value,
                    JoinPhase.ModulesReady => Cfg.GeneratedTimeout.Value,
                    _ => Cfg.JoinedTimeout.Value,
                };
                if (e.Excluded)
                {
                    if (e.SincePhase > limit) ReleaseHeldStart(e); // timed out in this level too
                    CheckBlocking(e, now);
                    continue;
                }
                e.BlockingSince = -1f;
                // Waiting on the host is not the joiner's fault. Once the host is generated it is released within 3 s (#0).
                if (e.AwaitingHostGenerated && !generated) continue;
                if (e.SincePhase > limit)
                {
                    e.Excluded = true;
                    Log.Warn($"{e.Name} stuck in {e.Phase} for {e.SincePhase:0}s; no longer waiting for them");
                    if (Cfg.OnTimeout.Value == TimeoutAction.Kick) Net.Kick(e.Player, $"stuck in {e.Phase}");
                    continue;
                }
                LoadingWatchdog(e, now);
            }
        }

        // ---- item 6 A: in-level blocker kick ----------------------------------------------------------

        /// <summary>
        /// An excluded joiner that never sent ModulesReadyRPC in this level although it was in the room for this level's Generate.
        /// Every client's Generate loops on PlayersReadyCheck(ModulesReadyPlayerList) over the room's players
        /// (acs/LevelGenerator.cs:512-517, 2786-2802) and the list only gains the server-stamped sender (:2862-2870), so only
        /// its leaving frees them. The host's list matches every client's (same AllBuffered RPCs); the host itself is already
        /// past the barrier (R4 relaxer), hence lg.State > ModuleSpawnRemote.
        /// </summary>
        private static bool IsBlocking(JoinEntry e)
        {
            if (!e.Excluded || e.ModulesReadyLevel == LevelSerial || !(e.CarriedOverLevel || e.EnteredBeforeGenerated)) return false;
            var lg = LevelGenerator.Instance;
            var rm = RunManager.instance;
            if (lg == null || rm == null || rm.restarting) return false;
            if (!lg.Generated && lg.State <= LevelGenerator.LevelState.ModuleSpawnRemote) return false;
            return lg.ModulesReadyPlayerList != null && !lg.ModulesReadyPlayerList.Contains(e.Player);
        }

        private static void CheckBlocking(JoinEntry e, float now)
        {
            if (!Cfg.KickBlockingJoiner.Value || !IsBlocking(e)) { e.BlockingSince = -1f; return; }
            if (e.BlockingSince < 0f)
            {
                e.BlockingSince = now;
                Log.Warn($"{e.Name} timed out without reporting their level modules; every other client's level setup waits for them");
                return;
            }
            if (now - e.BlockingSince < Mathf.Max(0f, Cfg.BlockingGraceSeconds.Value)) return;
            // Shared with ReleaseHeldStart: one kick per joiner per level.
            if (!e.Once($"held:{LevelSerial}")) return;
            Net.Kick(e.Player, "timed out and blocking every client's level setup");
        }

        // ---- item 5: loading-release watchdog ---------------------------------------------------------

        private const float WatchdogAfterOwnDone = 6f;
        private const float WatchdogWithoutOwnDone = 20f;
        private const float WatchdogGap = 10f;
        private const int WatchdogMaxRounds = 2;

        /// <summary>
        /// Bounded re-send of P6 (LoadingLevelAnimationCompletedRPC) for a joiner whose loading screen looks stuck: a lost send,
        /// or a Once key spent on a send that failed. The flag is sticky (acs/PlayerAvatar.cs:1936-1943), so a repeat is
        /// harmless. Reads and spends no P6 key; never while HostHold still holds the host avatar's copy.
        /// </summary>
        private static void LoadingWatchdog(JoinEntry e, float now)
        {
            if (!Cfg.LoadingWatchdog.Value || e.Phase < JoinPhase.InScene || e.LevelSerial != LevelSerial || e.WatchdogRounds >= WatchdogMaxRounds) return;
            if (e.WatchdogAt >= 0f && now - e.WatchdogAt < WatchdogGap) return;
            bool due = e.OwnLoadDoneAt >= 0f
                ? now - e.OwnLoadDoneAt > WatchdogAfterOwnDone
                : e.GeneratedAt >= 0f && now - e.GeneratedAt > WatchdogWithoutOwnDone;
            if (!due) return;
            var gd = GameDirector.instance;
            var lg = LevelGenerator.Instance;
            var rm = RunManager.instance;
            if (gd == null || lg == null || rm == null || rm.restarting || gd.currentState != GameDirector.gameState.Main) return;
            var lvl = lg.Level;
            if (lvl == null || !(SemiFunc.RunIsLevel(lvl) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl))) return;
            if (Host.Barriers.HostHold.Holding(e)) return;

            e.WatchdogRounds++;
            e.WatchdogAt = now;
            int sent = 0;
            foreach (var a in gd.PlayerList.ToList())
            {
                try
                {
                    if (a == null || !a.levelAnimationCompleted) continue;
                    var pv = a.photonView;
                    if (pv == null || pv.ViewID == 0 || pv.Owner == null || pv.Owner.ActorNumber == e.Actor) continue;
                    if (pv.Owner.IsLocal)
                    {
                        if (Net.Rpc(pv, "LoadingLevelAnimationCompletedRPC", e.Player)) sent++;
                        continue;
                    }
                    // RpcAsOwner exempts this method from LendSafe for the P6 callers; the watchdog has no reason to.
                    if (!Net.LendSafe(pv) || IsPending(pv.Owner)) continue;
                    if (Net.RpcAsOwner(pv, "LoadingLevelAnimationCompletedRPC", e.Player)) sent++;
                }
                catch (Exception ex) { Log.Warn("loading watchdog send failed: " + ex.GetBaseException().Message); }
            }
            string since = e.OwnLoadDoneAt >= 0f ? $"{now - e.OwnLoadDoneAt:0}s after their own loading animation" : $"{now - e.GeneratedAt:0}s after their level was built";
            Log.Info($"{e.Name} still loading {since}; re-sent {sent} loading-done messages (round {e.WatchdogRounds})");
        }

        /// <summary>
        /// The joiner's avatar is what still holds the host's gameStateStart: in a level, shop, arena or tutorial it counts down
        /// only once every PlayerList avatar has levelAnimationCompleted (acs/LoadingUI.cs:165-179, acs/GameDirector.cs:186-216).
        /// </summary>
        private static PlayerAvatar HeldStartBy(JoinEntry e)
        {
            var gd = GameDirector.instance;
            var ui = LoadingUI.instance;
            var lg = LevelGenerator.Instance;
            var rm = RunManager.instance;
            if (gd == null || ui == null || lg == null || rm == null || !lg.Generated || rm.restarting) return null;
            if (gd.currentState != GameDirector.gameState.Start || ui.levelAnimationCompleted) return null;
            var lvl = lg.Level;
            if (lvl == null || !(SemiFunc.RunIsLevel(lvl) || SemiFunc.IsCurrentLevel(lvl, rm.levelTutorial) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl))) return null;
            var a = gd.PlayerList.FirstOrDefault(x => x != null && x.photonView != null && x.photonView.Owner == e.Player);
            return a != null && !a.levelAnimationCompleted ? a : null;
        }

        private const float HeldGraceSeconds = 5f;

        // #0: Exclude alone frees nobody when the timed-out joiner's avatar holds everyone's loading screen.
        private void ReleaseHeldStart(JoinEntry e)
        {
            var a = HeldStartBy(e);
            if (a == null) return;
            // Audit [2]: the timer that expired started before this scene existed (Entered: OnPlayerEnteredRoom or the
            // new-level reset). The host adds the avatar to PlayerList on its instantiate, and the joiner's PlayerSpawnedRPC
            // (sent right after it) can be dispatched a frame or more later under PUN's dispatch budget. Decide only once
            // EnterInScene had its chance; it clears Excluded and restarts the timer. The Once key stays unused meanwhile.
            if (e.AwaitingHostGenerated) return; // EnterInScene runs within 3 s once the host is generated (Update)
            if (e.Phase < JoinPhase.InScene)
            {
                float now = Time.realtimeSinceStartup;
                if (e.HeldSeenAt < 0f) { e.HeldSeenAt = now; return; }
                if (now - e.HeldSeenAt < HeldGraceSeconds) return;
                // Past the grace its PlayerSpawnedRPC never came: act as before, so the host cannot stay stuck in Start.
            }
            if (!e.Once($"held:{LevelSerial}")) return;
            if (e.ModulesReadyLevel != LevelSerial)
            {
                // Every other client's Generate also waits for their ModulesReadyRPC (acs/LevelGenerator.cs:512-516), which
                // nobody can send for them; PlayersReadyCheck counts room players only, so leaving the room is the one release.
                Log.Warn($"{e.Name} holds everyone's loading screen and never reported their modules; removing them");
                Net.Kick(e.Player, "holding the level start");
                return;
            }
            // Host copy: a local call would fail OwnerOnlyRPC (acs/PlayerAvatar.cs:1937-1943). The flag is sticky, so their
            // own message arriving later changes nothing.
            a.levelAnimationCompleted = true;
            var pv = a.photonView;
            int sent = 0;
            foreach (var p in PhotonNetwork.PlayerListOthers)
            {
                if (p.ActorNumber == e.Actor) continue;
                var other = Get(p);
                // A joiner before InScene gets it from its own LoadingRelease step; P6 keys share that step's bookkeeping.
                if (other != null && (other.Phase < JoinPhase.InScene || !other.Once($"P6:{LevelSerial}:{pv.ViewID}"))) continue;
                if (Net.RpcAsOwner(pv, "LoadingLevelAnimationCompletedRPC", p)) sent++;
            }
            Log.Warn($"{e.Name} timed out while holding the level start; marked their loading as done (host and {sent} players)");
        }

        private void OnNewLevelScene()
        {
            LevelSerial++;
            _lateArrivals.Clear();
            foreach (var e in _entries.Values)
            {
                e.CarriedOverLevel = true;
                bool wasPlaying = e.Phase >= JoinPhase.Generated;
                e.Phase = JoinPhase.Entered;
                e.PhaseAt = Time.realtimeSinceStartup;
                // #2/#7: in the room before any of this level's ModuleConnectionSet(Mega)RPC (RpcTarget.All, sent during
                // Generate), so it gets every one live in its new Main. A replay would run ConnectionSetup twice.
                e.SkipModuleReplay = true;
                e.AwaitingHostGenerated = false;
                e.JoinedSeen = false;
                e.HeldSeenAt = -1f;
                e.HostFlagAtEntry = false; // the new level's host avatar starts without it
                e.GeneratedAt = -1f;
                e.OwnLoadDoneAt = -1f;
                e.BlockingSince = -1f;
                e.WatchdogRounds = 0;
                e.WatchdogAt = -1f;
                // Excluded stays (no new timeouts for a joiner that already timed out); it still keeps the room closed
                // until it reports ModulesReady (#13). EnterInScene clears it once they show progress. Exception: one that
                // was already playing the last level (only its Joined signal was missing) gets a fresh start, so a slow
                // load of this level never meets the blocker kick with a stale flag (review #2).
                if (wasPlaying) e.Excluded = false;
            }
            try { NewLevel?.Invoke(); }
            catch (Exception ex) { Log.Error("NewLevel handler threw: " + ex); }
        }

        // ---- Photon callbacks --------------------------------------------------------------------

        public void OnPlayerEnteredRoom(Player newPlayer)
        {
            if (!Net.IsHost || newPlayer == null || newPlayer.IsLocal) return;
            var rm = RunManager.instance;
            // levelCurrent reads "lobby menu" during the game-over transition too; a join landing there is still late.
            if (SemiFunc.MenuLevel() && !(rm != null && rm.restarting)) return;
            var lg = LevelGenerator.Instance;
            var host = PlayerAvatar.instance;
            var e = new JoinEntry(newPlayer)
            {
                EnteredDuringTransition = !HostSteady(),
                EnteredBeforeGenerated = lg != null && !lg.Generated,
                HostFlagAtEntry = host != null && host.photonView != null && host.photonView.IsMine && host.levelAnimationCompleted,
            };
            _entries[e.Actor] = e;
            Log.Info($"{e.Name} ({e.Actor}) is joining late{(e.EnteredDuringTransition ? " (during a transition)" : "")}");
        }

        public void OnPlayerLeftRoom(Player otherPlayer)
        {
            var e = Get(otherPlayer);
            if (e != null) Drop(e, "left the room");
            if (otherPlayer != null) _lateArrivals.Remove(otherPlayer.ActorNumber);
        }

        public void OnMasterClientSwitched(Player newMasterClient)
        {
            // REPO ends the session on a master switch; nothing to hand over.
            foreach (var e in _entries.Values.ToList()) Drop(e, "master switched");
        }

        public void OnLeftRoom()
        {
            _entries.Clear();
            _lateArrivals.Clear();
        }

        public void OnRoomPropertiesUpdate(ExitGames.Client.Photon.Hashtable propertiesThatChanged) { }
        public void OnPlayerPropertiesUpdate(Player targetPlayer, ExitGames.Client.Photon.Hashtable changedProps) { }
        public void OnFriendListUpdate(List<FriendInfo> friendList) { }
        public void OnCreatedRoom() { }
        public void OnCreateRoomFailed(short returnCode, string message) { }
        public void OnJoinedRoom() { _entries.Clear(); _lateArrivals.Clear(); }
        public void OnJoinRoomFailed(short returnCode, string message) { }
        public void OnJoinRandomFailed(short returnCode, string message) { }
    }
}
