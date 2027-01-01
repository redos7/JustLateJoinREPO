using System;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using Steamworks;
using UnityEngine;

namespace LateJoin.Host.Gate
{
    /// <summary>
    /// Host: decides whether the run is joinable (G1) and applies it to the Photon room, its visibility and
    /// the Steam lobby, only when the decision changes (G3). The lobby menu is vanilla's (and SharePermissions')
    /// business: there the controller forgets its state and only publishes its passive server-list tag (audit [1]) and marks
    /// a server-list lobby this player took over as public for the game (connectRandom).
    /// </summary>
    public sealed class GateController : MonoBehaviour
    {
        // Closing (item 20): a soft close in its first phase. The room is hidden and the Steam lobby locked, but the Photon
        // room stays open for players the Steam lobby already let in, so they do not hit a "game closed" popup.
        private enum Applied { Unknown, Open, Closing, Closed }

        internal static GateController Instance { get; private set; }

        private const float TickSeconds = 0.25f;
        // Debounce: never reopen sooner than this after a close (a flapping condition must not spam room properties).
        private const float MinReopenGapSeconds = 1f;
        // Item 20: the longest a soft close keeps the Photon room open for Steam entrants still on their way.
        private const float SoftCloseMaxSeconds = 15f;

        private static Applied _applied = Applied.Unknown;
        private static bool _locked;
        private static float _steadySince = -1f;
        private static float _lastCloseAt = -100f;
        private static float _closingSince = -1f;
        private static float _nextTick;
        private static string _lastReason = "";
        private static string _taggedRoom;

        /// <summary>The gate has opened the room (and unlocked the Steam lobby) and it is still open.</summary>
        internal static bool IsOpen => _applied == Applied.Open;

        /// <summary>The Steam lobby was unlocked by the gate and has not been locked since.</summary>
        internal static bool SteamUnlocked => _applied == Applied.Open;

        /// <summary>Audit [0]: the gate's state for the join diagnostics ("open", "closed: reason", or "idle").</summary>
        internal static string Describe() => _applied == Applied.Unknown ? "idle"
            : (_applied == Applied.Open ? "open" : _applied == Applied.Closing ? "closing" : "closed") + (string.IsNullOrEmpty(_lastReason) ? "" : ": " + _lastReason);

        internal static void Ensure()
        {
            if (Instance != null || Plugin.Instance == null) return;
            Instance = Plugin.Instance.gameObject.GetComponent<GateController>() ?? Plugin.Instance.gameObject.AddComponent<GateController>();
        }

        private void Awake()
        {
            Instance = this;
            JoinTracker.NewLevel += OnNewLevel;
        }

        private void OnDestroy()
        {
            JoinTracker.NewLevel -= OnNewLevel;
            if (Instance == this) Instance = null;
        }

        private static void OnNewLevel() => _steadySince = -1f;

        public static bool JoinAllowedNow() => JoinAllowedNow(out _);

        /// <summary>The G1 policy. Pure: reads state, changes nothing.</summary>
        public static bool JoinAllowedNow(out string reason) => JoinAllowedNow(out reason, out _);

        /// <summary>
        /// The G1 policy. <paramref name="soft"/> is true when the only thing keeping the game closed is a joiner that is still
        /// loading or every extraction being done (item 20): reasons where letting in someone already on the way does no harm.
        /// Every other reason is checked first, so a soft reason never hides a hard one.
        /// </summary>
        internal static bool JoinAllowedNow(out string reason, out bool soft)
        {
            soft = false;
            try
            {
                if (!Net.IsHost) { reason = "not hosting"; return false; }
                var room = PhotonNetwork.CurrentRoom;
                var rm = RunManager.instance;
                if (room == null || rm == null) { reason = "no room"; return false; }
                if (SemiFunc.RunIsLobbyMenu()) { reason = "lobby menu (vanilla)"; return false; }
                if (SemiFunc.MenuLevel() || SemiFunc.RunIsTutorial() || SemiFunc.RunIsRecording()) { reason = "menu scene"; return false; }
                if (_locked) { reason = "locked by the host"; return false; }
                if (Compat.SharePermissionsWhoCanJoin() == "Nobody") { reason = "SharePermissions: nobody can join"; return false; } // G13
                if (rm.restarting) { reason = "level change in progress"; return false; } // D1
                if (rm.SceneHandoffActive) { reason = "scene handoff"; return false; }
                var nm = NetworkManager.instance;
                if (nm == null || nm.leavePhotonRoom) { reason = "leaving the room"; return false; }
                if (SemiFunc.RunIsArena()) { reason = "arena"; return false; } // S8

                string scene;
                if (SemiFunc.RunIsLobby()) { scene = "truck"; if (!Cfg.AllowInTruck.Value) { reason = "joining in the truck is off"; return false; } }
                else if (SemiFunc.RunIsShop()) { scene = "shop"; if (!Cfg.AllowInShop.Value) { reason = "joining in the shop is off"; return false; } }
                else if (SemiFunc.RunIsLevel()) { scene = "level"; if (!Cfg.AllowInLevel.Value) { reason = "joining in a level is off"; return false; } }
                else { reason = "unsupported scene"; return false; }

                // HostSteady covers Generated + gameState.Main (S9) + !restarting.
                if (!BaseSteady()) { reason = "host still loading"; return false; }
                float delay = Mathf.Max(0f, Cfg.ReopenDelaySeconds.Value);
                if (_steadySince < 0f || Time.realtimeSinceStartup - _steadySince < delay) { reason = "level settling"; return false; }

                if (Cfg.CloseWhenAllDead.Value && rm.allPlayersDead) { reason = "all players dead"; return false; } // G9
                // The truck screen is locked for departure (everyone typed in, or the slackers are being destroyed): the level
                // change follows within seconds (acs/TruckScreenText.cs:546-600, :1123-1162). In the truck and the shop nothing
                // else closes the room before ChangeLevel, and a joiner who enters now loads this scene from the cache, then
                // Reload, then the next level, while every other client's level setup waits for it (field log 2026-11-12: a
                // joiner entered the shop 1 s before the level changed).
                var ts = TruckScreenText.instance;
                if (ts != null && (ts.playerChatBoxState == TruckScreenText.PlayerChatBoxState.LockedStartingTruck
                                   || ts.playerChatBoxState == TruckScreenText.PlayerChatBoxState.LockedDestroySlackers))
                { reason = "the truck is leaving"; return false; }
                if (scene == "level")
                {
                    var rd = RoundDirector.instance;
                    // Audit [22]: an extraction mid-payout (Success..TaxReturn) cannot be replayed exactly to a vanilla
                    // joiner (its Complete would count twice); it lasts seconds, so wait it out. Not tied to
                    // CloseWhenAllExtracted: this is about correctness, not policy.
                    var cur = rd != null && rd.extractionPointActive ? rd.extractionPointCurrent : null;
                    if (cur != null)
                    {
                        var st = cur.currentState;
                        if (st == ExtractionPoint.State.Success || st == ExtractionPoint.State.Surplus || st == ExtractionPoint.State.Warning
                            || st == ExtractionPoint.State.Extracting || st == ExtractionPoint.State.TaxReturn)
                        { reason = "an extraction is paying out"; return false; }
                    }
                    // S7, after the payout check so that hard reason wins while the last extraction pays out.
                    if (Cfg.CloseWhenAllExtracted.Value && rd != null && rd.allExtractionPointsCompleted) { reason = "all extractions done"; soft = true; return false; }
                }
                // Item 6 B (#13): a new joiner's level setup (fog, grading, music only) waits for every room player's
                // ModulesReadyRPC. Several joiners may load at once; only an unbuilt joiner that is stalled or that everyone
                // already waits for keeps the room closed (JoinTracker.AnyBlockingUnbuilt). Soft (item 20): from an open gate
                // a Steam entrant let in meanwhile still arrives. A joiner carried over unbuilt keeps a gate that the level
                // change already closed (hard) closed.
                if (JoinTracker.AnyBlockingUnbuilt(out string blocker)) { reason = $"a joiner has not built its level yet ({blocker})"; soft = true; return false; }
                int maxLoading = Cfg.MaxLoadingJoiners.Value;
                if (maxLoading > 0 && JoinTracker.LoadingJoinerCount >= maxLoading) { reason = $"{maxLoading} joiner(s) still loading (MaxLoadingJoiners)"; soft = true; return false; } // R12

                reason = "joinable in the " + scene;
                return true;
            }
            catch (Exception e)
            {
                reason = "policy error: " + e.GetBaseException().Message;
                return false;
            }
        }

        private static bool BaseSteady()
        {
            var lg = LevelGenerator.Instance;
            return JoinTracker.HostSteady() && lg != null && lg.AllPlayersReady;
        }

        private void Update()
        {
            try { Tick(); }
            catch (Exception e) { Log.Warn("gate tick failed: " + e.GetBaseException().Message); }
        }

        private static void Tick()
        {
            if (!Net.IsHost || PhotonNetwork.CurrentRoom == null)
            {
                Forget();
                _locked = false;
                if (PhotonNetwork.CurrentRoom == null) _taggedRoom = null;
                return;
            }
            // A server-list room taken over by a player who came in through Steam: vanilla's lobby-menu code (LobbyMenuOpen,
            // RunManagerPUN.Start) reads only connectRandom and would leave the room unlisted and its Steam lobby friends-only.
            // Not while SharePermissions restricts who can join: that code would then list the room and make the Steam lobby
            // public until SharePermissions' next tick hides them again.
            // Every way into another game sets the flag again first, and a client in a room never reads it.
            var gm = GameManager.instance;
            if (gm != null && !gm.connectRandom && Advertised() && (Compat.SharePermissionsWhoCanJoin() ?? "Everyone") == "Everyone")
            {
                gm.SetConnectRandom(true);
                Log.Info("join gate: took over a server-list lobby; the game treats it as public from now on");
            }
            // Audit [1]: tag every advertised, listed room, the lobby menu included: a server list fetched there (or
            // a join just after ButtonStart closed it) must already know this host retries, gate state or not.
            var current = PhotonNetwork.CurrentRoom;
            if (current.Name != _taggedRoom && current.IsVisible && Advertised()) Safe("room list tag", () => TagRoomList(current));
            if (RunManager.instance == null || SemiFunc.RunIsLobbyMenu() || SemiFunc.MenuLevel())
            {
                // Lobby menu: vanilla LobbyMenuOpen and SharePermissions own the room here. The host lock is per run.
                Forget();
                _locked = false;
                return;
            }

            PollLockKey();

            float now = Time.realtimeSinceStartup;
            if (BaseSteady()) { if (_steadySince < 0f) _steadySince = now; }
            else _steadySince = -1f;

            if (now < _nextTick) return;
            _nextTick = now + TickSeconds;

            bool want = JoinAllowedNow(out string reason, out bool soft);
            var room = PhotonNetwork.CurrentRoom;
            switch (_applied)
            {
                case Applied.Unknown:
                    // First look at a run scene: adopt the state vanilla (ButtonStart / SharePermissions) left behind
                    // instead of re-sending a close it already made.
                    if (want) Open(reason);
                    else if (room.IsOpen) Close(reason);
                    else { _applied = Applied.Closed; _lastCloseAt = now; _lastReason = reason; Log.Info($"join gate: closed ({reason})"); }
                    break;
                case Applied.Closed:
                    if (want && now - _lastCloseAt >= MinReopenGapSeconds) Open(reason);
                    else if (!want && room.IsOpen) Close(reason + "; the room had been reopened outside the gate");
                    break;
                case Applied.Open:
                    if (!want)
                    {
                        if (soft) SoftClose(reason);
                        else Close(reason);
                    }
                    break;
                case Applied.Closing:
                    // Item 20, phase 2. The room is open on purpose here, so IsOpen is not "reopened outside the gate".
                    if (want) { if (now - _lastCloseAt >= MinReopenGapSeconds) Open(reason); }
                    else if (!room.IsOpen) { _applied = Applied.Closed; Log.Info($"join gate: CLOSED ({reason}; the room was closed outside the gate)"); }
                    else if (!soft) Close(reason);
                    else if (now - _closingSince >= SoftCloseMaxSeconds) Close(reason + $"; waited {SoftCloseMaxSeconds:0} s for Steam entrants");
                    else if (SteamEntrantsOnTheirWay() == 0) Close(reason + "; no Steam entrant on the way");
                    break;
            }
            if (reason != _lastReason)
            {
                Log.Debug($"join gate: {(want ? "open" : "closed")} because {reason}");
                _lastReason = reason;
            }
        }

        private static void Forget()
        {
            if (_applied != Applied.Unknown) Log.Debug("join gate: idle");
            _applied = Applied.Unknown;
            _steadySince = -1f;
        }

        private static void PollLockKey()
        {
            var key = Cfg.LockToggleKey.Value;
            if (key == KeyCode.None || !Input.GetKeyDown(key) || !SemiFunc.NoTextInputsActive()) return;
            _locked = !_locked;
            Log.Info($"join gate: host {(_locked ? "locked" : "unlocked")} late joining for this run");
            try { SemiFunc.UIFocusText(_locked ? "Late joining locked" : "Late joining unlocked", Color.white, Color.white, 2f); }
            catch { /* UI not up yet */ }
        }

        // ---- transitions ------------------------------------------------------------------------

        /// <summary>Steam lobby data key a LateJoin host sets, so a modded joiner knows a "game closed" there is worth retrying.</summary>
        internal const string SteamLobbyTag = "redos.justlatejoin";

        /// <summary>
        /// Audit [1]: the same signal for the server list. A lobby-listed Photon room property, so it reaches
        /// MenuPageServerList.OnRoomListUpdate (RoomInfo.CustomProperties) before any join attempt.
        /// </summary>
        internal const string RoomListTag = "jlj";

        private static void Open(string reason)
        {
            var room = PhotonNetwork.CurrentRoom;
            if (room == null) return;
            _applied = Applied.Open;
            Log.Info($"join gate: OPEN ({reason})");
            // The Photon room is the gate that matters; Steam, Discord and the lobby sweep are best effort.
            PhotonNetwork.SetRoomOpen(true);
            string sp = Compat.SharePermissionsWhoCanJoin();
            bool restrictive = sp == "FriendsOnly" || sp == "InvitesOnly";
            // G8: only rooms that were advertised in the first place (server list / matchmaking) are made visible.
            room.IsVisible = Advertised() && !restrictive;
            Safe("Steam unlock", () => UnlockSteam(sp));
            Safe("Steam tag", () => OwnedLobbyManager()?.currentLobby.SetData(SteamLobbyTag, MyPluginInfo.PLUGIN_VERSION));
            RefreshDiscord();
            SteamLobbySync.SendToAllMissing("gate opened");
        }

        private static void Close(string reason)
        {
            var room = PhotonNetwork.CurrentRoom;
            if (room == null) return;
            _applied = Applied.Closed;
            _lastCloseAt = Time.realtimeSinceStartup;
            Log.Info($"join gate: CLOSED ({reason})");
            PhotonNetwork.SetRoomOpen(false);
            room.IsVisible = false;
            Safe("Steam lock", () => OwnedLobbyManager()?.LockLobby());
            RefreshDiscord();
        }

        /// <summary>
        /// Item 20, phase 1 of a soft close (a joiner still loading, every extraction done). Nobody new can find or enter
        /// the game: the room leaves the server list and the Steam lobby is locked. The Photon room stays open for anyone
        /// the Steam lobby already let in, whose game is now joining the room; closing it under them shows a "game closed"
        /// popup. The tick finishes the close once none is left on the way, or after <see cref="SoftCloseMaxSeconds"/>.
        /// With nobody on the way (or no Steam lobby of ours) this is the plain close.
        /// </summary>
        private static void SoftClose(string reason)
        {
            var room = PhotonNetwork.CurrentRoom;
            if (room == null) return;
            if (!Cfg.SoftClose.Value || !room.IsOpen) { Close(reason); return; }
            int coming = SteamEntrantsOnTheirWay();
            if (coming == 0) { Close(reason); return; }
            _applied = Applied.Closing;
            _lastCloseAt = _closingSince = Time.realtimeSinceStartup;
            Log.Info($"join gate: CLOSING ({reason}); {coming} player(s) in the Steam lobby are not in the room yet, it stays open for them up to {SoftCloseMaxSeconds:0} s");
            room.IsVisible = false;
            Safe("Steam lock", () => OwnedLobbyManager()?.LockLobby());
            RefreshDiscord();
        }

        /// <summary>
        /// Item 20: members of our Steam lobby that no Photon player accounts for, i.e. players whose game entered the Steam
        /// lobby and is now joining the room. A Photon player whose Steam id is not known yet may be one of those members, so
        /// each such player cancels one. Any doubt counts as nobody: the close then happens at once, as before.
        /// </summary>
        private static int SteamEntrantsOnTheirWay()
        {
            try
            {
                var slm = OwnedLobbyManager();
                if (slm == null) return 0;
                var known = new System.Collections.Generic.HashSet<ulong>();
                int unknown = 0;
                foreach (var p in PhotonNetwork.PlayerList)
                {
                    ulong id = SteamLobbySync.SteamIdOf(p);
                    if (id != 0) known.Add(id);
                    else unknown++;
                }
                int unmatched = 0;
                foreach (var m in slm.currentLobby.Members)
                {
                    if (!known.Contains((ulong)m.Id)) unmatched++;
                }
                return Math.Max(0, unmatched - unknown);
            }
            catch (Exception e)
            {
                Log.Debug("join gate: Steam entrant count failed: " + e.GetBaseException().Message);
                return 0;
            }
        }

        /// <summary>
        /// Audit [1]: publish <see cref="RoomListTag"/> once per room, keeping every property vanilla (and other mods)
        /// already list in the lobby ("server_name", NetworkConnect.CustomRoomPropertiesForLobby). Vanilla never reads
        /// the key; the room-property change callbacks in the game and the known compat mods ignore unknown keys.
        /// </summary>
        private static void TagRoomList(Room room)
        {
            if (room == null || room.CustomProperties == null || room.Name == _taggedRoom) return;
            var listed = room.PropertiesListedInLobby ?? Array.Empty<string>();
            bool hasProp = room.CustomProperties.ContainsKey(RoomListTag);
            bool isListed = Array.IndexOf(listed, RoomListTag) >= 0;
            _taggedRoom = room.Name; // the local cache only follows once the server echoes; do not resend meanwhile
            if (hasProp && isListed) return;
            if (!hasProp) room.SetCustomProperties(new ExitGames.Client.Photon.Hashtable { { RoomListTag, MyPluginInfo.PLUGIN_VERSION } });
            if (!isListed)
            {
                var props = new string[listed.Length + 1];
                Array.Copy(listed, props, listed.Length);
                props[listed.Length] = RoomListTag;
                room.SetPropertiesListedInLobby(props);
            }
            Log.Debug("join gate: tagged the room for the server list");
        }

        private static void Safe(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { Log.Warn($"join gate: {what} failed: {e.GetBaseException().Message}"); }
        }

        /// <summary>
        /// Audit [16]: close at once when a joiner enters, instead of on the next 0.25 s tick (SetRoomOpen is asynchronous on
        /// top). Only while the gate itself holds the room open; Close sets _lastCloseAt, so the debounce and the tick decide
        /// the reopen as before. Photon can still admit a JoinRoom that was already in flight.
        /// </summary>
        internal static void CloseNow(string reason)
        {
            try
            {
                if (!Net.IsHost || _applied != Applied.Open) return;
                var room = PhotonNetwork.CurrentRoom;
                if (room == null || !room.IsOpen) return;
                SoftClose(reason); // the only caller is a joiner entering: a soft reason (item 20)
                _lastReason = reason;
            }
            catch (Exception e) { Log.Warn("join gate: immediate close failed: " + e.GetBaseException().Message); }
        }

        /// <summary>D1: host RunManager.ChangeLevel prefix. Closes before UpdateLevelRPC / RestartScene run.</summary>
        internal static void OnChangeLevel()
        {
            if (!Net.IsHost) return;
            var room = PhotonNetwork.CurrentRoom;
            var rm = RunManager.instance;
            if (room == null || rm == null || rm.restarting) return;
            _steadySince = -1f;
            if (SemiFunc.RunIsLobbyMenu() || SemiFunc.MenuLevel())
            {
                // ButtonStart (or SharePermissions' StartGame) already closed it; only cover a run started some other way.
                if (room.IsOpen) Close("leaving the lobby menu with the room still open");
                return;
            }
            if (_applied != Applied.Closed || room.IsOpen) Close("level change");
        }

        /// <summary>G2 repair path: the room is closed, but not through SetRoomOpen (SharePermissions' raw IsOpen write).</summary>
        internal static void ReCloseForPersistence()
        {
            if (PhotonNetwork.CurrentRoom == null) return;
            PhotonNetwork.SetRoomOpen(false);
            PhotonNetwork.CurrentRoom.IsVisible = false;
            if (_applied == Applied.Open) RefreshDiscord();
            _applied = SemiFunc.RunIsLobbyMenu() ? Applied.Unknown : Applied.Closed;
            _lastCloseAt = Time.realtimeSinceStartup;
        }

        /// <summary>
        /// Public/server-list or matchmaking game (G5/G8). Mirrors vanilla's own branch (LobbyMenuOpen, RunManagerPUN.Start);
        /// never SteamLobbyManager.privateLobby, which LockLobby forces to true.
        /// connectRandom only says how this game entered the room: a player who joined a server-list room through a Steam
        /// invite has it false (SteamLobbyManager.JoinSteamLobby) and becomes host with it false (Tick corrects that), so the
        /// room is also advertised when it carries the server-list name. Vanilla sets "server_name" only on rooms it creates for
        /// the server list (NetworkConnect.OnConnectedToMaster); private Steam rooms never have it.
        /// </summary>
        internal static bool Advertised()
        {
            var gm = GameManager.instance;
            if (gm != null && gm.connectRandom) return true;
            var props = PhotonNetwork.CurrentRoom?.CustomProperties;
            return props != null && props.TryGetValue(ServerNameKey, out var name) && name is string s && !string.IsNullOrEmpty(s);
        }

        /// <summary>The room property vanilla lists for server-list rooms (NetworkConnect.CustomRoomPropertiesForLobby).</summary>
        internal const string ServerNameKey = "server_name";

        /// <summary>Unlock the Steam lobby the way the game would for this lobby type (G5), or per SharePermissions' policy (G13).</summary>
        internal static void UnlockSteam(string spPolicy)
        {
            var slm = OwnedLobbyManager();
            if (slm == null) return;
            if (spPolicy == "FriendsOnly" || spPolicy == "InvitesOnly")
            {
                // Same lobby type SharePermissions itself asserts for these policies (Net/LobbyAccess.cs:151-156).
                if (spPolicy == "FriendsOnly") slm.currentLobby.SetFriendsOnly();
                else slm.currentLobby.SetPrivate();
                slm.currentLobby.SetJoinable(true);
                return;
            }
            slm.UnlockLobby(Advertised());
        }

        internal static SteamLobbyManager OwnedLobbyManager()
        {
            try
            {
                var slm = SteamLobbyManager.instance;
                if (slm == null || !SteamClient.IsValid || !slm.currentLobby.Id.IsValid) return null;
                return slm.currentLobby.IsOwnedBy(SteamClient.SteamId) ? slm : null;
            }
            catch { return null; }
        }

        private static void RefreshDiscord()
        {
            try
            {
                var dm = DiscordManager.instance;
                if (dm != null) dm.RefreshDiscordRichPresence(); // G7: the transpiled secret check reads IsOpen
            }
            catch (Exception e) { Log.Debug("discord refresh failed: " + e.GetBaseException().Message); }
        }
    }
}
