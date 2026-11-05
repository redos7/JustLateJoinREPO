using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Core
{
    /// <summary>
    /// Audit [0]/[10]/[17] (host only, no network effect): a lightweight record of every player who enters the room, the lobby
    /// menu included, kept apart from JoinTracker's entries so its lobby-menu early return stays. It counts the events each
    /// player sends (NetworkingClient.EventReceived), logs one summary line when they leave, warns when a joiner has sent
    /// nothing 3 s after entering (normal joins report within 0.6 s), tallies the host's room-cache sends, and spots a
    /// "poisoned" room: several joiners in a row leaving within seconds without a single event, which only a new room has
    /// cured so far. It never recreates the room itself; it only tells the host.
    /// The lines also go to BepInEx/JustLateJoin/joins-YYYYMMDD.log (Cfg.JoinRecordFile), which a game restart does not wipe.
    /// </summary>
    internal static class JoinDiagnostics
    {
        private const float SilentWarnSeconds = 3f;
        /// <summary>A leave this soon after entering, with zero events, counts toward the drop streak.</summary>
        private const float QuickLeaveSeconds = 15f;
        private const int StreakForNotice = 3;
        /// <summary>The fixed-timer drops seen in the field land 7.0-8.3 s after entering (audit [0]).</summary>
        private const float FixedTimerMin = 6.5f, FixedTimerMax = 9f;
        private const int LastCodes = 5;
        private const int KeepFileDays = 7;

        private sealed class Record
        {
            internal int Actor;
            internal string Name;
            internal string UserId;
            internal float EnteredAt;
            internal bool Lobby;
            internal string Scene;
            internal int CountAtEntry;
            internal int Events;
            internal int FirstCode = -1;
            internal float FirstAt = -1f;
            internal float LastAt = -1f;
            internal readonly Queue<byte> Last = new Queue<byte>(LastCodes + 1);
            internal float SpawnedAt = -1f;
            internal readonly float[] PhaseAt = { -1f, -1f, -1f, -1f, -1f };
            internal bool WarnedSilent;
            internal bool Survived;
            internal string Kick;
        }

        private static readonly Dictionary<int, Record> Records = new Dictionary<int, Record>();

        // Room-cache tally of the host's own sends (other players' cached sends are not visible here).
        private static int _cacheLevel;      // key 9 = false: removed by the per-level wipe (LevelCacheWipe)
        private static int _cachePersistent; // key 9 = true: survives every wipe (Voice, persistent views' buffered RPCs)
        private static int _cacheUnkeyed;    // no key 9 (custom events): the {9:false} wipe filter does not match them either
        private static int _cacheGlobal;     // AddToRoomCacheGlobal: stays after the host leaves
        private static int _cacheRemoves;
        private static readonly Dictionary<byte, int> PersistentByCode = new Dictionary<byte, int>();

        private static int _streak;
        private static float _roomSince = -1f;
        private static string _pendingNotice;
        private static bool _subscribed;
        private static string _fileChecked;

        private static bool On => Cfg.JoinDiagnostics != null && Cfg.JoinDiagnostics.Value;

        /// <summary>From the late pass: PhotonNetwork is safe to touch from here on.</summary>
        internal static void Subscribe()
        {
            if (_subscribed) return;
            try
            {
                var client = PhotonNetwork.NetworkingClient;
                if (client == null) return;
                client.EventReceived += OnEvent;
                JoinTracker.PhaseReached += OnPhase;
                JoinTracker.NewLevel += OnNewLevel;
                _subscribed = true;
            }
            catch (Exception e) { Log.Warn("join diagnostics: event hook failed: " + e.GetBaseException().Message); }
        }

        /// <summary>Joined, created or left a room: everything recorded belongs to the old one.</summary>
        internal static void OnRoomChanged()
        {
            Records.Clear();
            PersistentByCode.Clear();
            _cacheLevel = _cachePersistent = _cacheUnkeyed = _cacheGlobal = _cacheRemoves = 0;
            _streak = 0;
            _pendingNotice = null;
            _roomSince = PhotonNetwork.InRoom ? Time.realtimeSinceStartup : -1f;
        }

        // ---- inputs ---------------------------------------------------------------------------------

        private static void OnEvent(EventData ev)
        {
            try
            {
                if (Records.Count == 0 || ev == null) return;
                byte code = ev.Code;
                // Join (255) and Leave (254) carry the actor as sender but are the server's, not theirs.
                if (code == EventCode.Join || code == EventCode.Leave) return;
                int sender = ev.Sender;
                if (sender <= 0 || !Records.TryGetValue(sender, out var r)) return;
                float now = Time.realtimeSinceStartup;
                if (r.Events++ == 0)
                {
                    r.FirstCode = code;
                    r.FirstAt = now - r.EnteredAt;
                }
                r.LastAt = now - r.EnteredAt;
                r.Last.Enqueue(code);
                while (r.Last.Count > LastCodes) r.Last.Dequeue();
            }
            catch { /* never throw into Photon's dispatch */ }
        }

        internal static void OnPlayerEntered(Player p, bool lobby)
        {
            try
            {
                if (!On || !Net.IsHost || p == null || p.IsLocal) return;
                if (_roomSince < 0f) _roomSince = Time.realtimeSinceStartup;
                var room = PhotonNetwork.CurrentRoom;
                var r = new Record
                {
                    Actor = p.ActorNumber,
                    Name = p.NickName,
                    UserId = p.UserId,
                    EnteredAt = Time.realtimeSinceStartup,
                    Lobby = lobby,
                    Scene = Scene(),
                    CountAtEntry = room != null ? room.PlayerCount : 0,
                };
                Records[r.Actor] = r;
                string line = $"enter: {r.Name} ({r.Actor}, {r.UserId}) in the {r.Scene}, room {r.CountAtEntry}/{room?.MaxPlayers}, "
                              + $"room age {RoomAgeMinutes():0}min, gate {Host.Gate.GateController.Describe()}, cache {Tally()}, properties {PropertiesSize()}";
                Log.Info("join record " + line);
                WriteFile(line);
            }
            catch (Exception e) { Log.Warn("join diagnostics: enter record failed: " + e.GetBaseException().Message); }
        }

        /// <summary>The player's NetworkManager.PlayerSpawnedRPC reached the host (any scene).</summary>
        internal static void OnSceneSpawned(Player sender)
        {
            if (sender != null && Records.TryGetValue(sender.ActorNumber, out var r) && r.SpawnedAt < 0f)
                r.SpawnedAt = Time.realtimeSinceStartup - r.EnteredAt;
        }

        internal static void NoteKick(Player p, string why)
        {
            if (p != null && Records.TryGetValue(p.ActorNumber, out var r)) r.Kick = why;
        }

        /// <summary>
        /// From the TallyRoomCache postfix: the game's own kick (123) or ban (124) event, sent by NetworkManager.KickPlayer/BanPlayer
        /// with the actor number as content (acs/NetworkManager.cs:405-429). Covers kicks from the player menu, so they do not
        /// count as quick drops; ours (Net.Kick) already noted a reason, which is kept.
        /// </summary>
        internal static void NoteKickEvent(byte code, object content)
        {
            if (!Net.IsHost || !(content is object[] a) || a.Length == 0 || !(a[0] is int actor)) return;
            if (Records.TryGetValue(actor, out var r) && r.Kick == null) r.Kick = code == 124 ? "banned (game menu)" : "kicked (game menu)";
        }

        private static void OnPhase(JoinEntry e)
        {
            try
            {
                if (e == null || !Records.TryGetValue(e.Actor, out var r)) return;
                int i = (int)e.Phase;
                if (i >= 0 && i < r.PhaseAt.Length) r.PhaseAt[i] = e.PhaseAt - r.EnteredAt;
                if (e.Phase == JoinPhase.Joined)
                {
                    _streak = 0;
                    WriteFile($"joined: {r.Name} ({r.Actor}) after {Time.realtimeSinceStartup - r.EnteredAt:0.0}s, {Phases(r)}, {r.Events} events");
                }
            }
            catch { }
        }

        private static void OnNewLevel()
        {
            // The host's per-level wipe (LevelCacheWipe, filter {9:false}) removed these from the room cache.
            if (Net.IsHost) _cacheLevel = 0;
        }

        /// <summary>From the TallyRoomCache postfix (host sends only).</summary>
        internal static void OnCacheOp(byte code, object content, EventCaching caching)
        {
            if (!Net.IsHost) return;
            if (caching == EventCaching.RemoveFromRoomCache) { _cacheRemoves++; return; }
            // Global entries are not touched by the per-level {9:false} wipe (nor by the host leaving): their own bucket only.
            if (caching == EventCaching.AddToRoomCacheGlobal) { _cacheGlobal++; return; }
            object persist = null;
            if (content is ExitGames.Client.Photon.Hashtable h && h.ContainsKey((byte)9)) persist = h[(byte)9];
            if (persist is bool b)
            {
                if (b)
                {
                    _cachePersistent++;
                    PersistentByCode[code] = PersistentByCode.TryGetValue(code, out int n) ? n + 1 : 1;
                }
                else _cacheLevel++;
            }
            else _cacheUnkeyed++;
        }

        // ---- per frame (JoinTracker.Update, host only) ------------------------------------------------

        internal static void Tick()
        {
            if (!On) return;
            try
            {
                float now = Time.realtimeSinceStartup;
                foreach (var r in Records.Values)
                {
                    float age = now - r.EnteredAt;
                    if (!r.WarnedSilent && r.Events == 0 && age > SilentWarnSeconds)
                    {
                        r.WarnedSilent = true;
                        Log.Warn($"{r.Name} ({r.Actor}) has sent nothing {age:0.0}s after entering the room (normal joins report within a second); "
                                 + $"host in the {Scene()}, room {PhotonNetwork.CurrentRoom?.PlayerCount}, cache {Tally()}");
                    }
                    if (!r.Survived && age > QuickLeaveSeconds)
                    {
                        r.Survived = true;
                        _streak = 0; // someone stayed: the drops are not "in a row" any more
                    }
                }
                ShowPendingNotice(now);
            }
            catch (Exception e) { Log.Debug("join diagnostics tick failed: " + e.GetBaseException().Message); }
        }

        /// <summary>
        /// Logs (and records) one summary line for a player who left. Returns true when it logged one that includes the
        /// pending entry's state, so JoinTracker's drop line can stay quiet.
        /// </summary>
        internal static bool OnPlayerLeft(Player p, JoinEntry e)
        {
            try
            {
                if (!On || !Net.IsHost || p == null || !Records.TryGetValue(p.ActorNumber, out var r)) return false;
                Records.Remove(p.ActorNumber);
                float inRoom = Time.realtimeSinceStartup - r.EnteredAt;
                bool fixedTimer = inRoom >= FixedTimerMin && inRoom <= FixedTimerMax;
                var room = PhotonNetwork.CurrentRoom;
                var sb = new StringBuilder();
                sb.Append($"leave: {r.Name} ({r.Actor}, {r.UserId}) after {inRoom:0.0}s");
                if (fixedTimer) sb.Append(" [fixed-timer drop]");
                sb.Append($"{(p.IsInactive ? " (inactive)" : "")}, entered in the {r.Scene}{(r.Lobby ? " (lobby menu)" : "")} as {r.CountAtEntry} in the room; ");
                if (r.Events == 0) sb.Append("0 events");
                else sb.Append($"{r.Events} events (first {r.FirstCode} at {r.FirstAt:0.00}s, last at {r.LastAt:0.0}s: {string.Join(",", r.Last)})");
                sb.Append(r.SpawnedAt >= 0f ? $", scene up at {r.SpawnedAt:0.0}s" : ", scene never up");
                string phases = Phases(r);
                if (phases.Length > 0) sb.Append(", " + phases);
                if (e != null) sb.Append($"; still pending: {JoinTracker.Describe(e)}");
                if (r.Kick != null) sb.Append($"; kicked: {r.Kick}");
                sb.Append($"; host in the {Scene()}, gate {Host.Gate.GateController.Describe()}, room {room?.PlayerCount}/{room?.MaxPlayers}, room age {RoomAgeMinutes():0}min, cache {Tally()}");
                string line = sb.ToString();
                if (r.Events == 0 && inRoom < QuickLeaveSeconds) Log.Warn("join record " + line);
                else Log.Info("join record " + line);
                WriteFile(line);
                CountStreak(r, inRoom);
                return e != null;
            }
            catch (Exception ex)
            {
                Log.Warn("join diagnostics: leave record failed: " + ex.GetBaseException().Message);
                return false;
            }
        }

        // ---- poisoned room --------------------------------------------------------------------------------

        private static void CountStreak(Record r, float inRoom)
        {
            // A kick is ours, not the room's.
            if (r.Events != 0 || inRoom >= QuickLeaveSeconds || r.Kick != null) { _streak = 0; return; }
            _streak++;
            if (_streak < StreakForNotice || _streak % StreakForNotice != 0) return;
            Log.Warn($"{_streak} joiners in a row left within {QuickLeaveSeconds:0}s without sending anything (room age {RoomAgeMinutes():0}min, cache {Tally()}). "
                     + "This room may be broken for new joiners; recreating the lobby (back to the main menu, host again) has fixed it so far.");
            if (Cfg.DropStreakNotice.Value)
            {
                _pendingNotice = "New players keep dropping right after joining. Recreating the lobby usually fixes it.";
            }
        }

        private static void ShowPendingNotice(float now)
        {
            if (_pendingNotice == null) return;
            // Kept until there is in-game UI to show it (not in the lobby menu or while loading); a new room clears it.
            if (MissionUI.instance == null || SemiFunc.MenuLevel()) return;
            var gd = GameDirector.instance;
            if (gd == null || gd.currentState != GameDirector.gameState.Main) return;
            if (LoadingUI.instance != null && !LoadingUI.instance.levelAnimationCompleted) return;
            try { SemiFunc.UIFocusText(_pendingNotice, Color.white, Color.yellow, 8f); }
            catch (Exception e) { Log.Debug("join diagnostics: notice failed: " + e.GetBaseException().Message); }
            _pendingNotice = null;
        }

        // ---- formatting -----------------------------------------------------------------------------------

        private static string Phases(Record r)
        {
            var parts = new List<string>();
            for (int i = 1; i < r.PhaseAt.Length; i++)
            {
                if (r.PhaseAt[i] >= 0f) parts.Add($"{(JoinPhase)i} at {r.PhaseAt[i]:0.0}s");
            }
            return string.Join(", ", parts);
        }

        private static float RoomAgeMinutes() => _roomSince < 0f ? 0f : (Time.realtimeSinceStartup - _roomSince) / 60f;

        private static string Scene()
        {
            try
            {
                var rm = RunManager.instance;
                if (rm == null) return "?";
                if (rm.restarting) return "level change";
                if (SemiFunc.RunIsLobbyMenu()) return "lobby menu";
                if (SemiFunc.RunIsLobby()) return "truck";
                if (SemiFunc.RunIsShop()) return "shop";
                if (SemiFunc.RunIsArena()) return "arena";
                var gd = GameDirector.instance;
                string lvl = rm.levelCurrent != null ? rm.levelCurrent.name : "?";
                return gd != null ? $"{lvl} ({gd.currentState})" : lvl;
            }
            catch { return "?"; }
        }

        private static string Tally()
        {
            string top = PersistentByCode.Count == 0 ? "" : " [" + string.Join(",", PersistentByCode.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key}x{kv.Value}")) + "]";
            return $"level {_cacheLevel}, persistent {_cachePersistent}{top}, unkeyed {_cacheUnkeyed}, global {_cacheGlobal}, removes {_cacheRemoves}";
        }

        /// <summary>Serialized size of the room's and every player's custom properties (a room-scoped build-up shows here).</summary>
        private static string PropertiesSize()
        {
            try
            {
                var room = PhotonNetwork.CurrentRoom;
                if (room == null) return "?";
                int roomBytes = Size(room.CustomProperties);
                int playerBytes = 0;
                foreach (var p in room.Players.Values) playerBytes += Size(p?.CustomProperties);
                return $"room ~{roomBytes}B, players ~{playerBytes}B";
            }
            catch (Exception e) { return "? (" + e.GetBaseException().Message + ")"; }
        }

        private static int Size(ExitGames.Client.Photon.Hashtable h)
        {
            // An estimate of the wire size (Protocol.Serialize is obsolete): enough to see a build-up over the room's life.
            return h == null || h.Count == 0 ? 0 : Estimate(h, 0);
        }

        private static int Estimate(object o, int depth)
        {
            if (o == null || depth > 8) return 1;
            switch (o)
            {
                case string s: return 3 + Encoding.UTF8.GetByteCount(s);
                case byte[] b: return 5 + b.Length;
                case IDictionary d:
                {
                    int n = 3;
                    foreach (DictionaryEntry kv in d) n += Estimate(kv.Key, depth + 1) + Estimate(kv.Value, depth + 1);
                    return n;
                }
                case ICollection c:
                {
                    int n = 5;
                    foreach (var x in c) n += Estimate(x, depth + 1);
                    return n;
                }
                default: return 9;
            }
        }

        // ---- file -------------------------------------------------------------------------------------------

        private static void WriteFile(string line)
        {
            if (Cfg.JoinRecordFile == null || !Cfg.JoinRecordFile.Value) return;
            try
            {
                string dir = Path.Combine(BepInEx.Paths.BepInExRootPath, "JustLateJoin");
                string day = DateTime.UtcNow.ToString("yyyyMMdd");
                if (_fileChecked != day)
                {
                    _fileChecked = day;
                    Directory.CreateDirectory(dir);
                    Prune(dir);
                }
                string room = PhotonNetwork.CurrentRoom?.Name ?? "-";
                File.AppendAllText(Path.Combine(dir, $"joins-{day}.log"), $"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ} room={room} {line}{Environment.NewLine}");
            }
            catch (Exception e) { Log.Debug("join record file failed: " + e.GetBaseException().Message); }
        }

        private static void Prune(string dir)
        {
            try
            {
                var cutoff = DateTime.UtcNow.AddDays(-KeepFileDays);
                foreach (var f in Directory.GetFiles(dir, "joins-*.log"))
                {
                    if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f);
                }
            }
            catch (Exception e) { Log.Debug("join record prune failed: " + e.GetBaseException().Message); }
        }
    }
}
