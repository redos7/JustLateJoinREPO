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
        /// <summary>JoinTracker.LevelSerial of this entry's last phase timeout (Excluded set, or timed out again); -1 when never.</summary>
        internal int ExcludedLevel = -1;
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
        /// <summary>The host set this joiner's levelAnimationCompleted itself (LendLoadingDone) in this level.</summary>
        internal bool LoadingLent;
        /// <summary>The joiner told us it runs this mod (Client/ModdedHello); host-only workarounds for vanilla joiners can skip it.</summary>
        internal bool Modded;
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
        /// <summary>Item 6 A / audit [2]: realtime this entry was first seen alone holding other clients' ModulesReady barrier; -1 when not.</summary>
        internal float BlockingSince = -1f;
        /// <summary>Audit [4]/[8]: realtime the host first saw only pending avatars (this one among them) holding the level start; -1 when not.</summary>
        internal float HeldStartAt = -1f;
        /// <summary>Item 5: loading-release re-send rounds in this level, and when the last one ran.</summary>
        internal int WatchdogRounds;
        internal float WatchdogAt = -1f;
        /// <summary>Item 5: last realtime HostHold still held this joiner's loading screen; -1 when never in this level.</summary>
        internal float WatchdogHeldAt = -1f;

        /// <summary>Realtime ModulesStep finished for this entry in this level; -1 when not yet.</summary>
        internal float ModulesDoneAt = -1f;
        /// <summary>ReleaseStuckBuild: 0 = nothing sent, 1 = AllPlayerSpawnedRPC re-sent, 2 = module target set to 0.</summary>
        internal int BuildRelease;
        internal float BuildReleaseAt = -1f;
        /// <summary>Module replay of this level, for the join record: sent, refused by Net.Rpc, received live, host target (-1 = the step has not run).</summary>
        internal int ModulesSent, ModulesFailed, ModulesLive, ModulesTarget = -1;
        /// <summary>Realtime their VolumesAndSwitchReadyRPC arrived: they handled everything sent before our W3, the module replay included.</summary>
        internal float VolumesReadyAt = -1f;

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
        /// <summary>Late arrivals of this level whose game came from the menu (not carried over from the previous level).</summary>
        private readonly HashSet<int> _menuArrivals = new HashSet<int>();
        /// <summary>Audit [5]: actor -> (entered, ModulesReadyRPC seen) for late joiners in this level; kept after they finish joining.</summary>
        private readonly Dictionary<int, (float entered, float ready)> _modulesReadyAt = new Dictionary<int, (float, float)>();
        /// <summary>Realtime the current level scene started (its LevelGenerator appeared).</summary>
        private float _levelStartAt = -1f;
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
        /// Pending joiners still loading in: not yet ModulesReady in this level. An excluded one counts too while it never sent
        /// ModulesReadyRPC here. Cfg.MaxLoadingJoiners caps this (0 = no cap).
        /// </summary>
        internal static int LoadingJoinerCount => Entries.Count(e => e.Phase < JoinPhase.ModulesReady && (!e.Excluded || e.ModulesReadyLevel != LevelSerial));

        /// <summary>An unbuilt joiner whose build has run this long since it entered counts as stalled for the gate.</summary>
        private const float StalledBuildSeconds = 45f;
        /// <summary>
        /// A stalled unbuilt joiner that holds a later joiner's level setup this long after entering may be kicked (IsBlocking).
        /// Field records: builders that looked stalled on the way still finished at 72, 74, 97 and 119 s.
        /// </summary>
        private const float StalledKickSeconds = 120f;

        /// <summary>
        /// Item 6 B (#13), parallel joins: every client's Generate parks at acs/LevelGenerator.cs:514 until each room player's
        /// ModulesReadyRPC arrived. A late joiner's loading does NOT wait there: it ends through the host's buffered GenerateDone
        /// once its own nav mesh (NavMeshSetupRPC, buffered) and map are ready (LocalSetupReady, :390-400, :2766-2786). Only
        /// EnvironmentDirector/PostProcessing/LevelMusic/ConstantMusic.Setup (:519-522) come after the barrier. So a joiner who
        /// enters while another is still building plays a few seconds without fog, grading and music until that one reports,
        /// which is cheap while the builder is healthy. The gate therefore stays closed only for an unbuilt joiner that
        /// everyone already waits for (in the room for this level's Generate), that timed out, or whose build looks stalled
        /// (frozen or crawling per JoinDiagnostics, or unbuilt for StalledBuildSeconds): a newcomer would sit without fog and
        /// music until that one is kicked or leaves.
        /// </summary>
        internal static bool AnyBlockingUnbuilt(out string who)
        {
            who = null;
            float now = Time.realtimeSinceStartup;
            foreach (var e in Entries)
            {
                if (e.ModulesReadyLevel == LevelSerial || e.Phase >= JoinPhase.ModulesReady) continue;
                string why = null;
                if (e.CarriedOverLevel || e.EnteredBeforeGenerated) why = "everyone waits for their level setup";
                else if (e.Excluded) why = "timed out";
                else if (now - e.EnteredAt > StalledBuildSeconds) why = $"still building after {now - e.EnteredAt:0}s";
                else if (JoinDiagnostics.Stalled(e.Actor, out string s)) why = s;
                if (why == null) continue;
                who = $"{e.Name}: {why}";
                return true;
            }
            return false;
        }

        /// <summary>
        /// This actor's game loaded the current level's scene straight from the menu (a late join into this level, or into its
        /// loading), so its scene started with the menu level as levelCurrent. False for a joiner carried over from the
        /// previous level: the level id reaches it before its scene reloads, like any client.
        /// </summary>
        internal static bool ArrivedFromMenu(int actor) => Instance != null && Instance._menuArrivals.Contains(actor);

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

        /// <summary>
        /// The host's level is running. gameState.Death is the host PLAYER dying: DeathStart sets it and gameStateDeath puts
        /// Main back a moment later (acs/GameDirector.cs:423-428, :303-321). The level never stopped, so it counts as Main;
        /// treating it as "host left the level" closed the room for the reopen delay and dropped held loading screens on
        /// every host death.
        /// </summary>
        internal static bool HostPlaying(GameDirector gd) =>
            gd != null && (gd.currentState == GameDirector.gameState.Main || gd.currentState == GameDirector.gameState.Death);

        /// <summary>Host is in a generated level that is running (not loading, not transitioning).</summary>
        internal static bool HostSteady()
        {
            var lg = LevelGenerator.Instance;
            var gd = GameDirector.instance;
            var rm = RunManager.instance;
            return lg != null && lg.Generated && HostPlaying(gd) && rm != null && !rm.restarting;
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
                   && (gd.currentState == GameDirector.gameState.Start || HostPlaying(gd));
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
                e.LoadingLent = false;
                e.VolumesReadyAt = -1f;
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
            if (!_modulesReadyAt.ContainsKey(e.Actor)) _modulesReadyAt[e.Actor] = (e.EnteredAt, Time.realtimeSinceStartup);
            if (e.AwaitingHostGenerated || e.Phase < JoinPhase.InScene)
            {
                e.SkipModuleReplay = true;
                return;
            }
            if (e.BuildRelease > 0 && e.Phase == JoinPhase.InScene)
                JoinDiagnostics.Note($"{e.Name} reported their level {Time.realtimeSinceStartup - e.BuildReleaseAt:0.0}s after the build release (stage {e.BuildRelease})");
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
            e.WatchdogHeldAt = -1f;
            e.BuildRelease = 0;
            e.BuildReleaseAt = -1f;
            // Keep the first arrival in this level: host broadcasts after it already reached the joiner's new Main (#8).
            if (!_lateArrivals.ContainsKey(e.Actor)) _lateArrivals[e.Actor] = Time.realtimeSinceStartup;
            if (!e.CarriedOverLevel) _menuArrivals.Add(e.Actor);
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

        private void Drop(JoinEntry e, string why, bool quiet = false)
        {
            if (!_entries.Remove(e.Actor)) return;
            // Audit [17]: enough state to tell a stuck prompt, a wait on the host or on another joiner, and a kick apart.
            if (!quiet) Log.Info($"{e.Name} dropped: {why} ({Describe(e)})");
            try { Dropped?.Invoke(e); }
            catch (Exception ex) { Log.Error("Dropped handler threw: " + ex); }
        }

        /// <summary>Audit [17]: one-line state of a pending entry, for the drop and leave lines.</summary>
        internal static string Describe(JoinEntry e)
        {
            if (e == null) return "";
            try
            {
                float now = Time.realtimeSinceStartup;
                var others = Entries.Where(o => o != e).Select(o => $"{o.Name}:{o.Phase}{(o.Excluded ? "/excluded" : "")}").ToList();
                return $"phase {e.Phase} for {e.SincePhase:0.0}s, {now - e.EnteredAt:0.0}s since entry"
                       + $", modules {(e.ModulesReadyLevel == LevelSerial ? "reported" : "not reported")}"
                       + (e.AwaitingHostGenerated ? ", waiting for the host" : "")
                       + (e.Excluded ? ", excluded" : "")
                       + (e.CarriedOverLevel ? ", carried over" : "")
                       + (e.EnteredDuringTransition ? ", entered during a transition" : "")
                       + (Host.Barriers.HostHold.Holding(e) ? ", loading screen held" : "")
                       + (e.OwnLoadDoneAt >= 0f ? $", own loading done {now - e.OwnLoadDoneAt:0.0}s ago" : "")
                       + (e.BlockingSince >= 0f ? $", blocking for {now - e.BlockingSince:0.0}s" : "")
                       + (e.Attempt > 0 ? $", attempt {e.Attempt}" : "")
                       + $", other pending: {(others.Count == 0 ? "none" : string.Join(",", others))}";
            }
            catch (Exception ex) { return "state unavailable: " + ex.GetBaseException().Message; }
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
            JoinDiagnostics.Tick();
            Host.Gate.VoiceServerWatch.Tick();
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

                // Audit [2]/[4]/[5]/[8]: their own short clocks, whatever the phase timeout or Excluded flag says. Vanilla offers
                // 'Press Back to exit' 15 s into Start; a phase timeout (60-240 s) is far past it.
                EarlyStartRelease(e, now);
                CheckBlocking(e, now);

                float limit = e.Phase switch
                {
                    JoinPhase.Entered => Cfg.Timeout(Cfg.InSceneTimeout),
                    // Building the level is the long part and sends nothing until ModulesReady. Field records (Nov 2026):
                    // median 3 s, but 58, 68 and 119 s on slow machines, the last one 0.7 s short of the old 120 s limit.
                    JoinPhase.InScene => 2f * Cfg.Timeout(Cfg.GeneratedTimeout),
                    JoinPhase.ModulesReady => Cfg.Timeout(Cfg.GeneratedTimeout),
                    _ => Cfg.Timeout(Cfg.JoinedTimeout),
                };
                if (e.Excluded)
                {
                    if (e.SincePhase > limit)
                    {
                        // Timed out in this level too.
                        e.ExcludedLevel = LevelSerial;
                        ReleaseHeldStart(e);
                        KickUnbuilt(e);
                    }
                    continue;
                }
                // Waiting on the host is not the joiner's fault. Once the host is generated it is released within 3 s (#0).
                if (e.AwaitingHostGenerated && !generated) continue;
                if (e.SincePhase > limit)
                {
                    e.Excluded = true;
                    e.ExcludedLevel = LevelSerial;
                    Log.Warn($"{e.Name} stuck in {e.Phase} for {e.SincePhase:0}s; no longer waiting for them");
                    if (Cfg.OnTimeout.Value == TimeoutAction.Kick) Net.Kick(e.Player, $"stuck in {e.Phase}");
                    else KickUnbuilt(e);
                    continue;
                }
                if (generated) ReleaseStuckBuild(e, now);
                LoadingWatchdog(e, now);
            }
        }

        // ---- item 6 A, audit [2] [5] [7] [9]: blocker kicks -------------------------------------------------

        /// <summary>
        /// Seconds into the level before the blocker kick may fire for a joiner whose scene has not come up in it. The other
        /// clients are NOT on a loading screen while they wait: the host passes the module barrier (R4 relaxer) and its
        /// GenerateDone starts everyone (acs/LevelGenerator.cs:2765-2786); their own Generate stays parked at :514 and only
        /// EnvironmentDirector/PostProcessing/LevelMusic/ConstantMusic.Setup (:519-522) wait for the joiner, i.e. fog,
        /// grading and music. So no 25 s prompt is at stake, and a joiner caught mid-load by a level change (it must finish
        /// the old scene, then load the new one) gets this long. It used to be 18-21 s, written for a loading screen that
        /// this game build does not hold.
        /// </summary>
        private const float BlockerFloorSeconds = 40f;
        /// <summary>Latest point (seconds into the level) the carried-over blocker kick may be put off to.</summary>
        private const float BlockerCeilingSeconds = 45f;
        /// <summary>Least time the entry must be seen as the sole blocker before the kick (one frame is not enough evidence).</summary>
        private const float BlockerMinSeconds = 1.5f;

        /// <summary>
        /// The entry alone holds other clients' Generate: it never sent ModulesReadyRPC in this level, the host is past that
        /// barrier, every other room player (except other such joiners) is in the host's ModulesReadyPlayerList, and someone's
        /// Generate still waits for it. Every client's Generate loops on PlayersReadyCheck(ModulesReadyPlayerList) over the
        /// room's players (acs/LevelGenerator.cs:512-517, 2786-2802) and the list only gains the server-stamped sender
        /// (:2862-2870), so only its leaving frees them. The host's list matches every client's (same AllBuffered RPCs); the
        /// host itself is already past the barrier (R4 relaxer), hence lg.State > ModuleSpawnRemote.
        /// Who waits: for a joiner that was in the room for this level's Generate (carried over, or entered before the host
        /// was generated), every other non-host client that already reported (they play without fog, grading and music);
        /// Excluded or not (audit [2]). For a joiner that entered a running level, any later joiner whose ModulesReadyRPC came after it
        /// entered (audit [5]: that Generate never runs the fog, grading and music setup). Those are not on a loading screen
        /// (their start comes from the host's buffered GenerateDone), so this case needs the entry to have timed out, or to be
        /// frozen or crawling StalledKickSeconds after it entered.
        /// <paramref name="waitersSince"/> is when the waiting clients' level started; <paramref name="loading"/> says
        /// whether the entry was in the room for this level's Generate (every settled client waits, on the fixed clock).
        /// </summary>
        private bool IsBlocking(JoinEntry e, out float waitersSince, out int waiters, out bool loading)
        {
            waitersSince = -1f;
            waiters = 0;
            loading = e.CarriedOverLevel || e.EnteredBeforeGenerated;
            if (e.ModulesReadyLevel == LevelSerial) return false;
            // The short loading-screen clock is only for a joiner that shows no progress in this level. One whose scene is
            // up here is building the level (just slow): vanilla never removes a slow loader, so only its timeout applies.
            if (loading && !e.Excluded && e.SceneLevel == LevelSerial) return false;
            var lg = LevelGenerator.Instance;
            var rm = RunManager.instance;
            var room = PhotonNetwork.CurrentRoom;
            if (lg == null || rm == null || room == null || rm.restarting) return false;
            if (!lg.Generated && lg.State <= LevelGenerator.LevelState.ModuleSpawnRemote) return false;
            var list = lg.ModulesReadyPlayerList;
            if (list == null || list.Contains(e.Player)) return false;

            if (loading)
            {
                waitersSince = _levelStartAt >= 0f ? _levelStartAt : e.EnteredAt;
                // Settled clients only: the host is relaxed (R4), and another unreported joiner waits on its own clock.
                foreach (var p in room.Players.Values)
                    if (p != null && !p.IsMasterClient && p != e.Player && list.Contains(p)) waiters++;
                if (waiters == 0) return false;
            }
            else
            {
                // A slow but healthy joiner only costs them a few seconds of fog and music. One that is still frozen or crawling
                // past StalledKickSeconds (the slowest builder on record finished at 119 s) would cost every later joiner fog and
                // music until its 4-minute timeout, so it counts as blocking from then on.
                if (!e.Excluded && !(Time.realtimeSinceStartup - e.EnteredAt > StalledKickSeconds && JoinDiagnostics.Stalled(e.Actor, out _))) return false;
                foreach (var kv in _modulesReadyAt)
                {
                    if (kv.Key == e.Actor || kv.Value.ready < e.EnteredAt || Net.PlayerByActor(kv.Key) == null) continue;
                    waiters++;
                    if (waitersSince < 0f || kv.Value.entered < waitersSince) waitersSince = kv.Value.entered;
                }
                if (waiters == 0) return false;
            }

            // Sole blocker: anyone else still missing must be another unreported joiner (each has its own clock).
            foreach (var p in room.Players.Values)
            {
                if (p == null || list.Contains(p)) continue;
                var o = Get(p);
                if (o == null || o.ModulesReadyLevel == LevelSerial) return false;
            }
            return true;
        }

        private void CheckBlocking(JoinEntry e, float now)
        {
            if (!Cfg.KickBlockingJoiner.Value || !IsBlocking(e, out float waitersSince, out int waiters, out bool loading)) { e.BlockingSince = -1f; return; }
            if (e.BlockingSince < 0f)
            {
                e.BlockingSince = now;
                Log.Warn($"{e.Name} has not reported their level modules; {waiters} other player(s) wait for them to set up the level");
                return;
            }
            float kickAt = e.BlockingSince + Cfg.BlockingGrace;
            if (loading)
            {
                // Not before BlockerFloorSeconds into the level (a joiner caught mid-load gets that long), not after
                // BlockerCeilingSeconds, but always after a short confirmation of the sole-blocker state.
                kickAt = Mathf.Min(Mathf.Max(kickAt, waitersSince + BlockerFloorSeconds), waitersSince + BlockerCeilingSeconds);
                kickAt = Mathf.Max(kickAt, e.BlockingSince + BlockerMinSeconds);
            }
            if (now < kickAt) return;
            // Shared with ReleaseHeldStart, KickUnbuilt and OnChangeLevel: one kick per joiner per level.
            if (!e.Once($"held:{LevelSerial}")) return;
            Net.Kick(e.Player, $"never reported their level modules; held {waiters} other player(s)' level setup for {now - e.BlockingSince:0}s");
        }

        /// <summary>
        /// Audit [7]/[9]: a joiner that timed out without ever sending ModulesReadyRPC in this level can never become playable
        /// here. It keeps the gate shut (AnyBlockingUnbuilt) and, carried over, would stall every client's next Generate. Exclude
        /// only makes sense once it has built the level, so it is kicked whatever TimeoutAction says.
        /// </summary>
        private static void KickUnbuilt(JoinEntry e)
        {
            if (!Cfg.KickBlockingJoiner.Value || e.ModulesReadyLevel == LevelSerial || e.Phase >= JoinPhase.ModulesReady || e.AwaitingHostGenerated) return;
            if (!e.Once($"held:{LevelSerial}")) return;
            Net.Kick(e.Player, $"timed out in {e.Phase} without building the level (it keeps the game closed)");
        }

        /// <summary>
        /// Audit [2]/[7]: host RunManager.ChangeLevel prefix. An excluded joiner that never built the level it timed out in is
        /// certain to block every client's next Generate once carried over; remove it before the new level starts. Only for a
        /// timeout in this level: one carried over with Excluded that is still loading this level normally is left alone.
        /// </summary>
        internal void OnChangeLevel()
        {
            if (!Net.IsHost || !Cfg.KickBlockingJoiner.Value) return;
            foreach (var e in _entries.Values.ToList())
            {
                if (!e.Excluded || e.ExcludedLevel != LevelSerial || e.ModulesReadyLevel == LevelSerial || e.Phase >= JoinPhase.ModulesReady) continue;
                if (!e.Once($"held:{LevelSerial}")) continue;
                Net.Kick(e.Player, "timed out without building the level; carrying them over would stall everyone's next level");
            }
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
            // A held screen is not stuck, and it needs the same time again after the release: the held P6 has only just
            // gone out (field log 2026-11-12: two rounds fired in the frame of the release, 8 and 10 needless lends).
            if (Host.Barriers.HostHold.Holding(e)) { e.WatchdogHeldAt = now; return; }
            if (e.WatchdogHeldAt >= 0f && now - e.WatchdogHeldAt < WatchdogAfterOwnDone) return;
            bool due = e.OwnLoadDoneAt >= 0f
                ? now - e.OwnLoadDoneAt > WatchdogAfterOwnDone
                : e.GeneratedAt >= 0f && now - e.GeneratedAt > WatchdogWithoutOwnDone;
            if (!due) return;
            var gd = GameDirector.instance;
            var lg = LevelGenerator.Instance;
            var rm = RunManager.instance;
            if (gd == null || lg == null || rm == null || rm.restarting || !HostPlaying(gd)) return;
            var lvl = lg.Level;
            if (lvl == null || !(SemiFunc.RunIsLevel(lvl) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl))) return;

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
        /// Since the module replay (live modules: since our InScene stage). A joiner that enters a running level gets both before
        /// vanilla's 'Press Back to exit' prompt, 25 s into its loading screen (acs/NetworkManager.cs:209-216). One whose scene was
        /// up while the host was still generating (carried over a level change) started that clock earlier and may see it first.
        /// </summary>
        private const float BuildNudgeSeconds = 12f, BuildForceSeconds = 16f;

        /// <summary>
        /// Best effort for a joiner that never reports its level although its game runs (two field cases, cause unknown). Before
        /// ModulesReadyRPC a client's Generate has only two open waits: AllPlayersReady (acs/LevelGenerator.cs:456) and the module
        /// count (:501). AllPlayerSpawnedRPC and ModuleAmountRPC end them; both are MasterOnly and only set fields. Two stages, so
        /// the log shows which wait it was. Target 0 cannot let a merely slow joiner in early: messages are handled in order, so
        /// every connection RPC sent before it has run by then. Only a joiner that lost one gets in with that room unfinished,
        /// instead of not at all. Never re-send the connections: ModulePropSwitch.Setup rotates on every call (ModulesStep).
        /// </summary>
        private static void ReleaseStuckBuild(JoinEntry e, float now)
        {
            if (!Cfg.LoadingWatchdog.Value || e.Phase != JoinPhase.InScene || e.LevelSerial != LevelSerial
                || e.ModulesReadyLevel == LevelSerial || e.ModulesDoneAt < 0f || e.BuildRelease >= 2) return;
            float since = now - Mathf.Max(e.ModulesDoneAt, e.PhaseAt);
            if (since < (e.BuildRelease == 0 ? BuildNudgeSeconds : BuildForceSeconds)) return;
            var nm = NetworkManager.instance;
            var lg = LevelGenerator.Instance;
            if (nm == null || lg == null) return;
            e.BuildRelease++;
            e.BuildReleaseAt = now;
            if (e.BuildRelease == 1)
            {
                bool ok = Net.Rpc(nm.photonView, "AllPlayerSpawnedRPC", e.Player);
                JoinDiagnostics.Note($"{e.Name} is still building {since:0}s after the module replay; 'all players spawned' {(ok ? "re-sent" : "could not be re-sent")}");
                return;
            }
            bool sent = Net.Rpc(lg.PhotonView, "ModuleAmountRPC", e.Player, 0);
            JoinDiagnostics.Note($"{e.Name} is still building {since:0}s after the module replay; {(sent ? "told their game to stop waiting for modules" : "the module release could not be sent")}");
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
        /// <summary>
        /// Audit [4]/[8]: how long pending avatars alone may hold the level start before this joiner's flag is lent. Everyone's
        /// prompt shows 15 s after their SetStart (acs/GameDirector.cs:541-551); the clock starts once every other avatar is done.
        /// </summary>
        private const float HeldStartGraceSeconds = 6f;

        /// <summary>The host avatar and every PlayerList avatar that is not a pending joiner's finished its loading animation.</summary>
        private static bool OnlyPendingHoldStart(JoinEntry e)
        {
            var host = PlayerAvatar.instance;
            var gd = GameDirector.instance;
            if (host == null || !host.levelAnimationCompleted || gd == null) return false;
            foreach (var a in gd.PlayerList)
            {
                if (a == null || a.levelAnimationCompleted) continue;
                var owner = a.photonView != null ? a.photonView.Owner : null;
                if (owner == null || owner == e.Player || IsPending(owner)) continue;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Audit [4]/[8]: a short clock independent of the phase timeouts. Once only pending avatars keep the host's Start, lend
        /// this joiner's flag after <see cref="HeldStartGraceSeconds"/> without excluding it. The flag is sticky and only read by
        /// LoadingUI (acs/PlayerAvatar.cs:1936-1943), so the joiner's own message arriving later changes nothing. A joiner that
        /// also holds other clients' Generate is left to the blocker kick (CheckBlocking), which keeps its own key.
        /// </summary>
        private static void EarlyStartRelease(JoinEntry e, float now)
        {
            var a = Cfg.EarlyStartRelease.Value && !e.AwaitingHostGenerated ? HeldStartBy(e) : null;
            if (a == null || !OnlyPendingHoldStart(e)) { e.HeldStartAt = -1f; return; }
            if (e.HeldStartAt < 0f) { e.HeldStartAt = now; return; }
            if (now - e.HeldStartAt < HeldStartGraceSeconds) return;
            if (!e.Once($"lend:{LevelSerial}")) return;
            int sent = LendLoadingDone(e, a);
            Log.Warn($"{e.Name}'s loading kept everyone at the level start for {now - e.HeldStartAt:0}s; marked their loading as done (host and {sent} players)");
        }

        /// <summary>Sets the host copy of the joiner's flag and sends the owner-lent P6 to every other player that needs it.</summary>
        private static int LendLoadingDone(JoinEntry e, PlayerAvatar a)
        {
            // Host copy: a local call would fail OwnerOnlyRPC (acs/PlayerAvatar.cs:1937-1943).
            a.levelAnimationCompleted = true;
            e.LoadingLent = true;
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
            return sent;
        }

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
            if (e.ModulesReadyLevel != LevelSerial)
            {
                // Every other client's Generate also waits for their ModulesReadyRPC (acs/LevelGenerator.cs:512-516), which
                // nobody can send for them; PlayersReadyCheck counts room players only, so leaving the room is the one release.
                if (!e.Once($"held:{LevelSerial}")) return;
                Log.Warn($"{e.Name} holds everyone's loading screen and never reported their modules; removing them");
                Net.Kick(e.Player, "holding the level start");
                return;
            }
            // A lend frees the start only; it leaves the kick key to the blocker kick. The flag is sticky, so their own message
            // arriving later changes nothing.
            if (!e.Once($"lend:{LevelSerial}")) return;
            int sent = LendLoadingDone(e, a);
            Log.Warn($"{e.Name} timed out while holding the level start; marked their loading as done (host and {sent} players)");
        }

        private void OnNewLevelScene()
        {
            LevelSerial++;
            _lateArrivals.Clear();
            _menuArrivals.Clear();
            _modulesReadyAt.Clear();
            Shared.LoadingPlayers.Clear();
            _levelStartAt = Time.realtimeSinceStartup;
            _tookOver = false;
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
                e.LoadingLent = false;
                e.BlockingSince = -1f;
                e.HeldStartAt = -1f;
                e.WatchdogRounds = 0;
                e.WatchdogAt = -1f;
                e.WatchdogHeldAt = -1f;
                e.ModulesDoneAt = -1f;
                e.BuildRelease = 0;
                e.BuildReleaseAt = -1f;
                e.ModulesSent = e.ModulesFailed = e.ModulesLive = 0;
                e.ModulesTarget = -1;
                e.VolumesReadyAt = -1f;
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
            if (newPlayer == null || newPlayer.IsLocal) return;
            var rm = RunManager.instance;
            // levelCurrent reads "lobby menu" during the game-over transition too; a join landing there is still late.
            bool menu = SemiFunc.MenuLevel() && !(rm != null && rm.restarting);
            if (!Net.IsHost)
            {
                if (!menu) Shared.LoadingPlayers.OnEntered(newPlayer);
                return;
            }
            LoadTracker.OnPlayerEntered(newPlayer);
            JoinDiagnostics.OnPlayerEntered(newPlayer, menu); // audit [0]/[10]: every join, the lobby menu included
            Host.Gate.VoiceServerWatch.OnPlayerEntered(newPlayer);
            if (menu) return;
            var lg = LevelGenerator.Instance;
            var host = PlayerAvatar.instance;
            var e = new JoinEntry(newPlayer)
            {
                EnteredDuringTransition = !HostSteady(),
                EnteredBeforeGenerated = lg != null && !lg.Generated,
                HostFlagAtEntry = host != null && host.photonView != null && host.photonView.IsMine && host.levelAnimationCompleted,
            };
            _entries[e.Actor] = e;
            var room = PhotonNetwork.CurrentRoom;
            Log.Info($"{e.Name} ({e.Actor}) is joining late{(e.EnteredDuringTransition ? " (during a transition)" : "")}, room {room?.PlayerCount}/{room?.MaxPlayers}");
            // Audit [16]: close now instead of on the gate's next tick, but only when this entry fills the cap
            // (Cfg.MaxLoadingJoiners; 0 = joiners may load in parallel, see AnyBlockingUnbuilt).
            int max = Cfg.MaxLoadingJoiners.Value;
            if (max > 0 && LoadingJoinerCount >= max) Host.Gate.GateController.CloseNow("a joiner is loading");
        }

        public void OnPlayerLeftRoom(Player otherPlayer)
        {
            var e = Get(otherPlayer);
            LoadTracker.OnPlayerLeft(otherPlayer);
            bool logged = JoinDiagnostics.OnPlayerLeft(otherPlayer, e);
            Host.Gate.VoiceServerWatch.OnPlayerLeft(otherPlayer);
            Shared.LoadingPlayers.OnLeft(otherPlayer);
            if (e != null) Drop(e, "left the room", quiet: logged);
            if (otherPlayer != null)
            {
                _lateArrivals.Remove(otherPlayer.ActorNumber);
                _menuArrivals.Remove(otherPlayer.ActorNumber);
                _modulesReadyAt.Remove(otherPlayer.ActorNumber);
            }
        }

        /// <summary>This machine was just made host by a hand-over mod. Only the old host had entries for players still loading.</summary>
        private bool _tookOver;

        public void OnMasterClientSwitched(Player newMasterClient)
        {
            // Vanilla ends the session on a master switch. A hand-over mod (SharePermissions) keeps it and then reloads the scene:
            // AdoptLoading takes over from there.
            foreach (var e in _entries.Values.ToList()) Drop(e, "master switched");
            _tookOver = newMasterClient != null && newMasterClient.IsLocal;
        }

        /// <summary>
        /// First RestartScene call after a take-over. Players who are still loading become pending, or RestartScene would wait for
        /// their outro forever (only their own game can report it) and keep the whole lobby on the black screen; from here on they
        /// are like any joiner carried over a level change. Not done in OnMasterClientSwitched: SharePermissions can also move the
        /// role without a reload, and an entry made mid-level would ignore the player's later signals (SceneLevel, #8).
        /// </summary>
        internal void AdoptLoading()
        {
            if (!_tookOver) return;
            _tookOver = false;
            var gd = GameDirector.instance;
            // Any state from Main on, the outro included: SharePermissions takes the role back and reloads when the new host
            // fails after it already started the outro. Before Main this machine is loading itself and cannot judge the others.
            if (!Net.IsHost || gd == null || gd.currentState < GameDirector.gameState.Main) return;
            var ready = LevelGenerator.Instance != null ? LevelGenerator.Instance.ModulesReadyPlayerList : null;
            foreach (var p in PhotonNetwork.PlayerListOthers)
            {
                if (!Net.InRoom(p) || _entries.ContainsKey(p.ActorNumber)) continue;
                var a = gd.PlayerList.FirstOrDefault(x => x != null && x.photonView != null && x.photonView.Owner == p);
                // The voice link is only sent from gameState.Main: they are playing.
                if (a != null && (a.voiceChatFetched || a.voiceChatPhotonViewID > 0)) continue;
                var e = new JoinEntry(p) { EnteredDuringTransition = true };
                if (a != null) e.SceneLevel = LevelSerial;
                if (ready != null && ready.Contains(p)) e.ModulesReadyLevel = LevelSerial;
                _entries[e.Actor] = e;
                Log.Info($"{e.Name} ({e.Actor}) was still loading when this machine became the host; not waiting for them");
            }
        }

        public void OnLeftRoom()
        {
            _tookOver = false;
            _entries.Clear();
            _lateArrivals.Clear();
            _menuArrivals.Clear();
            _modulesReadyAt.Clear();
            ModChannel.ModdedActors.Clear();
            LoadTracker.OnRoomChanged();
            Shared.LoadingPlayers.Clear();
            JoinDiagnostics.OnRoomChanged();
            Host.Gate.VoiceServerWatch.OnRoomChanged();
        }

        public void OnRoomPropertiesUpdate(ExitGames.Client.Photon.Hashtable propertiesThatChanged) { }
        public void OnPlayerPropertiesUpdate(Player targetPlayer, ExitGames.Client.Photon.Hashtable changedProps) { }
        public void OnFriendListUpdate(List<FriendInfo> friendList) { }
        public void OnCreatedRoom() { }
        public void OnCreateRoomFailed(short returnCode, string message) { }
        public void OnJoinedRoom()
        {
            _tookOver = false;
            _entries.Clear();
            _lateArrivals.Clear();
            _menuArrivals.Clear();
            _modulesReadyAt.Clear();
            ModChannel.ModdedActors.Clear();
            LoadTracker.OnRoomChanged();
            Shared.LoadingPlayers.Clear();
            JoinDiagnostics.OnRoomChanged();
            Host.Gate.VoiceServerWatch.OnRoomChanged();
        }
        public void OnJoinRoomFailed(short returnCode, string message) { }
        public void OnJoinRandomFailed(short returnCode, string message) { }
    }
}
