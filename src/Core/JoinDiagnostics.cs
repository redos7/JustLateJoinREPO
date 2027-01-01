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
    /// Cfg.JoinDiagnostics only switches that output (<see cref="On"/>): the records, the send rates behind
    /// <see cref="Stalled"/> (join gate, blocker kick) and <see cref="ServerHistory"/> (AvoidBadServers) are always kept.
    /// </summary>
    internal static class JoinDiagnostics
    {
        private const float SilentWarnSeconds = 3f;
        /// <summary>A leave this soon after entering, with zero events, counts toward the drop streak.</summary>
        private const float QuickLeaveSeconds = 15f;
        private const int StreakForNotice = 3;
        /// <summary>
        /// A player whose last event is this old when they leave lost their connection: every client in a scene sends
        /// several events a second. The game sets Photon's resend allowance to 9 (pun/Photon.Pun/PhotonNetwork.cs:1222-1223),
        /// so either side gives up about 7 s after the link dies; the "fixed 7.3 s" drops of audit [0] are this, for joiners
        /// whose link to the room's game server died before their client processed its own join (they never even send the
        /// automatic nickname property, event 253). Nothing the host sends or withholds changes it.
        /// </summary>
        private const float SilentSeconds = 5f;
        /// <summary>Bad-room test: this many connection losses at join, by at least two different players, among the last enters.</summary>
        private const int DropsForNotice = 3, DropWindow = 10;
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
            /// <summary>Loading status: Events and realtime at the last status line (rate since then).</summary>
            internal int EventsAtStatus;
            internal float StatusAt = -1f;
            /// <summary>Send rate over the last RateWindow seconds (-1 until measured), for <see cref="Stalled"/>.</summary>
            internal float Rate = -1f;
            internal int EventsAtRate;
            internal float RateAt = -1f;
        }

        private static readonly Dictionary<int, Record> Records = new Dictionary<int, Record>();

        // Room-cache tally of the host's own sends (other players' cached sends are not visible here).
        private static int _cacheLevel;      // key 9 = false: removed by the per-level wipe (LevelCacheWipe)
        private static int _cachePersistent; // key 9 = true: survives every wipe (Voice, persistent views' buffered RPCs)
        private static int _cacheUnkeyed;    // no key 9 (custom events): the {9:false} wipe filter does not match them either
        private static int _cacheGlobalLevel; // AddToRoomCacheGlobal with key 9 = false (room objects, scene destroys): the wipe's filter matches these too
        private static int _cacheGlobal;     // other AddToRoomCacheGlobal: stays, also after the host leaves
        private static int _cacheRemoves;
        private static readonly Dictionary<byte, int> PersistentByCode = new Dictionary<byte, int>();

        private static int _streak;
        // Outcome of the last DropWindow enters that are settled: user id of a joiner who lost the connection at join, or
        // null for one who stayed (or left on their own). A bad room mixes both, so a plain streak misses it.
        private static readonly Queue<string> Outcomes = new Queue<string>(DropWindow + 1);
        private static int _roomDrops, _roomEnters, _dropsAtNotice;
        private static float _roomSince = -1f;
        private static string _pendingNotice;
        private static float _menuReadySince = -1f;
        private static bool _subscribed;
        /// <summary>Every event the host received from other players (not Join/Leave): roughly what a joiner's client must dispatch too.</summary>
        private static long _roomEvents;
        private static long _roomEventsAtSample;
        private static float _roomSampleAt = -1f;
        private static float _roomRate = -1f;
        private static string _fileChecked;

        /// <summary>The join record lines, notices and record file. Never gate the data or a decision on this.</summary>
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

        /// <summary>
        /// The host does not want a new lobby on this game server (Host/Gate/ServerReroll): it is listed in Cfg.AvoidServers
        /// (address prefixes), or Cfg.AvoidBadServers is on and its subnet has a bad record in servers.txt.
        /// </summary>
        internal static bool ServerAvoided(string address, out string why)
        {
            why = null;
            try
            {
                string host = ServerHistory.Host(address);
                if (string.IsNullOrEmpty(host)) return false;
                string list = Cfg.AvoidServers != null ? Cfg.AvoidServers.Value : null;
                if (!string.IsNullOrWhiteSpace(list))
                {
                    foreach (var raw in list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string pre = raw.Trim().TrimEnd('.', '*').TrimEnd('.');
                        if (pre.Length == 0) continue;
                        if (host == pre || host.StartsWith(pre + ".", StringComparison.Ordinal))
                        {
                            why = "listed in AvoidServers";
                            return true;
                        }
                    }
                }
                if (Cfg.AvoidBadServers != null && Cfg.AvoidBadServers.Value && Cfg.JoinRecordFile != null && Cfg.JoinRecordFile.Value
                    && ServerHistory.Bad(address, out int drops, out int enters))
                {
                    why = $"{drops} of {enters} joining players lost their connection on {ServerHistory.Key(address)}.x before";
                    return true;
                }
            }
            catch (Exception e) { Log.Debug("server avoid check failed: " + e.GetBaseException().Message); }
            return false;
        }

        /// <summary>Joined, created or left a room: everything recorded belongs to the old one.</summary>
        internal static void OnRoomChanged()
        {
            Records.Clear();
            PersistentByCode.Clear();
            _cacheLevel = _cachePersistent = _cacheUnkeyed = _cacheGlobalLevel = _cacheGlobal = _cacheRemoves = 0;
            if (On && _roomDrops > 0) Log.Info($"join record room summary: {_roomEnters} enters, {_roomDrops} lost the connection while joining");
            ServerHistory.Flush();
            _streak = 0;
            Outcomes.Clear();
            _roomDrops = _roomEnters = _dropsAtNotice = 0;
            _pendingNotice = null;
            _roomSince = PhotonNetwork.InRoom ? Time.realtimeSinceStartup : -1f;
            if (PhotonNetwork.InRoom)
            {
                if (On) Note("room server: " + ServerInfo());
                ServerHistory.EnterRoom();
            }
        }

        /// <summary>
        /// Field records (2026-11-13/14, with the server address logged per room): every joiner that lost its connection
        /// while joining was in a room on one Photon game-server subnet (17 of 67 enters on 80.240.97.x; 0 of 176 on three
        /// others), so the cause is the route between some players and that server. Which server a new room gets is the
        /// master server's choice, but the host can re-roll it by recreating the lobby. So the count of enters and of such
        /// drops is kept per server subnet across sessions (BepInEx/JustLateJoin/servers.txt), and a new lobby that lands
        /// on a subnet with a bad record gets the notice at once, in the lobby menu, before anyone has to be dropped.
        /// Host only, local file only, no network effect.
        /// </summary>
        internal static class ServerHistory
        {
            private const int MinDrops = 5;
            private const float MinRate = 0.1f;
            private const int KeepDays = 30;
            private const int SaveEveryEnters = 10;

            private sealed class Stat { internal int Enters, Drops; internal string Last; }

            private static Dictionary<string, Stat> _stats;
            private static string _key;
            private static int _unsaved;

            private static string FilePath => Path.Combine(BepInEx.Paths.BepInExRootPath, "JustLateJoin", "servers.txt");

            private static string Key() => Key(PhotonNetwork.ServerAddress);

            /// <summary>"80.240.97.59" for "80.240.97.59:27002" (also with a scheme in front).</summary>
            internal static string Host(string a)
            {
                if (string.IsNullOrEmpty(a)) return null;
                int scheme = a.IndexOf("://", StringComparison.Ordinal);
                if (scheme >= 0) a = a.Substring(scheme + 3);
                int colon = a.LastIndexOf(':');
                if (colon > 0 && a.IndexOf(':') == colon) a = a.Substring(0, colon);
                return a;
            }

            /// <summary>"80.240.97" for "80.240.97.59:27002"; the whole host name when it is not an IPv4 address.</summary>
            internal static string Key(string address)
            {
                string a = Host(address);
                if (string.IsNullOrEmpty(a)) return null;
                var parts = a.Split('.');
                return parts.Length == 4 && parts.All(x => int.TryParse(x, out _)) ? string.Join(".", parts, 0, 3) : a;
            }

            /// <summary>The subnet of this address has a bad record (the same test as the notice in <see cref="EnterRoom"/>).</summary>
            internal static bool Bad(string address, out int drops, out int enters)
            {
                drops = enters = 0;
                string key = Key(address);
                if (key == null) return false;
                Load();
                if (!_stats.TryGetValue(key, out var s)) return false;
                drops = s.Drops;
                enters = s.Enters;
                return s.Drops >= MinDrops && s.Drops >= MinRate * s.Enters;
            }

            private static void Load()
            {
                if (_stats != null) return;
                _stats = new Dictionary<string, Stat>();
                try
                {
                    if (!File.Exists(FilePath)) return;
                    string cutoff = DateTime.UtcNow.AddDays(-KeepDays).ToString("yyyyMMdd");
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        var f = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (f.Length < 4 || f[0].StartsWith("#")) continue;
                        if (!int.TryParse(f[1], out int enters) || !int.TryParse(f[2], out int drops)) continue;
                        if (string.CompareOrdinal(f[3], cutoff) < 0) continue; // routes change: old records expire
                        _stats[f[0]] = new Stat { Enters = enters, Drops = drops, Last = f[3] };
                    }
                }
                catch (Exception e) { Log.Debug("server history load failed: " + e.GetBaseException().Message); }
            }

            internal static void Flush()
            {
                if (_stats == null || _unsaved == 0) return;
                _unsaved = 0;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var lines = new List<string> { "# JustLateJoin: per Photon game-server subnet: players who entered your lobbies, and how many lost the connection while joining. server enters drops lastSeenUtc" };
                    lines.AddRange(_stats.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value.Enters} {kv.Value.Drops} {kv.Value.Last}"));
                    File.WriteAllLines(FilePath, lines);
                }
                catch (Exception e) { Log.Debug("server history save failed: " + e.GetBaseException().Message); }
            }

            private static Stat Current()
            {
                if (_key == null || !PhotonNetwork.IsMasterClient) return null;
                Load();
                if (!_stats.TryGetValue(_key, out var s)) _stats[_key] = s = new Stat();
                s.Last = DateTime.UtcNow.ToString("yyyyMMdd");
                return s;
            }

            /// <summary>A new room: remember its server and, when we host it, check that server's record.</summary>
            internal static void EnterRoom()
            {
                try
                {
                    _key = Cfg.JoinRecordFile != null && Cfg.JoinRecordFile.Value ? Key() : null;
                    // Kept when someone else hosts: a hand-over mod can make us the host later, and Current() counts only while we are.
                    if (_key == null || !PhotonNetwork.IsMasterClient) return;
                    Load();
                    if (!_stats.TryGetValue(_key, out var s) || s.Drops < MinDrops || s.Drops < MinRate * s.Enters || !On) return;
                    Log.Warn($"this lobby is on Photon server {_key}.x, where {s.Drops} of {s.Enters} joining players lost their connection in your earlier lobbies. "
                             + "Recreating the lobby usually gets another server.");
                    if (Cfg.DropStreakNotice.Value)
                        _pendingNotice = $"This lobby's server has dropped {s.Drops} of {s.Enters} joining players before. Recreating the lobby usually gets a better one.";
                }
                catch (Exception e) { Log.Debug("server history check failed: " + e.GetBaseException().Message); }
            }

            internal static void Enter()
            {
                var s = Current();
                if (s == null) return;
                s.Enters++;
                if (++_unsaved >= SaveEveryEnters) Flush();
            }

            internal static void Drop()
            {
                var s = Current();
                if (s == null) return;
                s.Drops++;
                _unsaved++;
                Flush();
            }
        }

        // ---- inputs ---------------------------------------------------------------------------------

        private static void OnEvent(EventData ev)
        {
            try
            {
                if (ev == null) return;
                byte code = ev.Code;
                // Join (255) and Leave (254) carry the actor as sender but are the server's, not theirs.
                if (code == EventCode.Join || code == EventCode.Leave) return;
                _roomEvents++;
                if (Records.Count == 0) return;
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
                if (!Net.IsHost || p == null || p.IsLocal) return;
                _roomEnters++;
                ServerHistory.Enter();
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
                if (!On) return;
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

        /// <summary>
        /// A one-off line for the join record file (and the log), e.g. a spawn event while someone joins. The log line is
        /// always written; Cfg.JoinDiagnostics only switches its copy in the file.
        /// </summary>
        internal static void Note(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            Log.Info(line);
            WriteFile("note: " + line);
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
            if (Net.IsHost) _cacheLevel = _cacheGlobalLevel = 0;
        }

        /// <summary>From the TallyRoomCache postfix (host sends only).</summary>
        internal static void OnCacheOp(byte code, object content, EventCaching caching)
        {
            if (!Net.IsHost) return;
            if (caching == EventCaching.RemoveFromRoomCache) { _cacheRemoves++; return; }
            object persist = null;
            if (content is ExitGames.Client.Photon.Hashtable h && h.ContainsKey((byte)9)) persist = h[(byte)9];
            if (caching == EventCaching.AddToRoomCacheGlobal)
            {
                // The wipe's {9:false} filter names no sender, so it also removes the room's own (global) entries.
                if (persist is bool keep && !keep) _cacheGlobalLevel++;
                else _cacheGlobal++;
                return;
            }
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
            try
            {
                float now = Time.realtimeSinceStartup;
                foreach (var r in Records.Values)
                {
                    float age = now - r.EnteredAt;
                    if (r.RateAt < 0f) { r.RateAt = now; r.EventsAtRate = r.Events; }
                    else if (now - r.RateAt >= RateWindow)
                    {
                        r.Rate = (r.Events - r.EventsAtRate) / (now - r.RateAt);
                        r.RateAt = now;
                        r.EventsAtRate = r.Events;
                    }
                    if (!r.WarnedSilent && r.Events == 0 && age > SilentWarnSeconds)
                    {
                        r.WarnedSilent = true;
                        if (On) Log.Warn($"{r.Name} ({r.Actor}) has sent nothing {age:0.0}s after entering the room (normal joins report within a second); "
                                 + $"host in the {Scene()}, room {PhotonNetwork.CurrentRoom?.PlayerCount}, cache {Tally()}");
                    }
                    if (!r.Survived && age > QuickLeaveSeconds)
                    {
                        r.Survived = true;
                        _streak = 0; // someone stayed: the drops are not "in a row" any more
                        Outcome(null);
                    }
                }
                if (!On) return;
                ShowPendingNotice(now);
                SampleRoomRate(now);
                LoadingStatus(now);
                LoadTracker.Tick(now);
            }
            catch (Exception e) { Log.Debug("join diagnostics tick failed: " + e.GetBaseException().Message); }
        }

        // ---- loading status ---------------------------------------------------------------------------------

        /// <summary>First status line this long after entering (a normal join is done in 5-25 s), then every StatusEvery.</summary>
        private const float StatusAfter = 15f, StatusEvery = 10f;
        /// <summary>A client in a scene sends several events a second (avatar serialization alone is ~10/s); below this it is crawling.</summary>
        private const float CrawlRate = 2f;

        private const float RateWindow = 5f;
        /// <summary>Not judged before this many seconds in the room (the scene load itself is a quiet few seconds).</summary>
        private const float StalledAfter = 10f;

        /// <summary>
        /// For the join gate: a joiner whose scene is up but whose game is frozen (nothing for SilentSeconds) or crawling
        /// (under CrawlRate events a second over the last RateWindow). False when nothing is known yet.
        /// </summary>
        internal static bool Stalled(int actor, out string why)
        {
            var pace = PaceOf(actor, out float value);
            why = pace == Pace.Frozen ? $"frozen, nothing for {value:0}s" : pace == Pace.Crawling ? $"crawling, {value:0.0} events/s" : null;
            return pace != Pace.Fine;
        }

        internal enum Pace { Fine, Crawling, Frozen }

        /// <summary><see cref="Stalled"/> without the text. value: seconds silent (Frozen) or events a second (Crawling).</summary>
        internal static Pace PaceOf(int actor, out float value)
        {
            value = 0f;
            if (!Records.TryGetValue(actor, out var r) || r.Lobby || r.SpawnedAt < 0f) return Pace.Fine;
            float age = Time.realtimeSinceStartup - r.EnteredAt;
            if (age < StalledAfter) return Pace.Fine;
            float silent = r.Events == 0 ? age : age - r.LastAt;
            if (silent >= SilentSeconds) { value = silent; return Pace.Frozen; }
            if (r.Rate >= 0f && r.Rate < CrawlRate) { value = r.Rate; return Pace.Crawling; }
            return Pace.Fine;
        }

        /// <summary>Short send-rate note for LoadTracker's status line (frozen / crawling / running).</summary>
        internal static string RateText(int actor)
        {
            if (!Records.TryGetValue(actor, out var r)) return "rate ?";
            float age = Time.realtimeSinceStartup - r.EnteredAt;
            float silent = r.Events == 0 ? age : age - r.LastAt;
            if (silent >= SilentSeconds) return $"FROZEN or cut off ({silent:0}s silent)";
            if (r.Rate < 0f) return "rate ?";
            return r.Rate < CrawlRate ? $"CRAWLING ({r.Rate:0.0}/s)" : $"running ({r.Rate:0}/s)";
        }

        private static void SampleRoomRate(float now)
        {
            if (_roomSampleAt < 0f) { _roomSampleAt = now; _roomEventsAtSample = _roomEvents; return; }
            float dt = now - _roomSampleAt;
            if (dt < 5f) return;
            _roomRate = (_roomEvents - _roomEventsAtSample) / dt;
            _roomSampleAt = now;
            _roomEventsAtSample = _roomEvents;
        }

        /// <summary>
        /// Field records 2026-11-23..26: 7 of 41 failed late joins sat in InScene for 38-120 s without ever reporting their
        /// modules, while sending 0.2-0.5 events a second (a client in a scene sends ~10+): their game was frozen or crawling
        /// while it built the level, and the leave line only showed the end state. So while a joiner is still loading, one line
        /// every 10 s says how fast it is talking, how much the room sends that its client has to dispatch too (the host
        /// receives the same broadcasts), and, once its level is built, which loading-done flags it may still be waiting for.
        /// Host only, log and join record file only, no network effect.
        /// </summary>
        private static void LoadingStatus(float now)
        {
            if (!Net.IsHost) return;
            foreach (var e in JoinTracker.Entries.ToList())
            {
                if (e == null || e.Phase >= JoinPhase.Joined || !Records.TryGetValue(e.Actor, out var r) || r.Lobby) continue;
                float age = now - r.EnteredAt;
                if (age < StatusAfter) continue;
                if (r.StatusAt >= 0f && now - r.StatusAt < StatusEvery) continue;
                float since = r.StatusAt >= 0f ? now - r.StatusAt : age;
                int delta = r.Events - (r.StatusAt >= 0f ? r.EventsAtStatus : 0);
                r.StatusAt = now;
                r.EventsAtStatus = r.Events;
                float rate = since > 0.1f ? delta / since : 0f;
                float silent = r.Events == 0 ? age : age - r.LastAt;
                string verdict = silent >= SilentSeconds ? $"FROZEN or cut off: nothing from them for {silent:0}s"
                    : rate < CrawlRate ? "CRAWLING: their game is running only a few frames a second"
                    : "their game is running";
                string line = $"loading status: {r.Name} ({r.Actor}) {age:0}s in: {JoinTracker.Describe(e)}; "
                              + $"they sent {rate:0.0}/s ({r.Events} total, last {silent:0.0}s ago) -> {verdict}; "
                              + $"room traffic {(_roomRate < 0f ? "?" : _roomRate.ToString("0"))}/s at the host; {Waiting(e)}";
                Log.Info(line);
                WriteFile(line);
            }
        }

        /// <summary>What the joiner's LoadingUI may still wait for (acs/LoadingUI.cs LateUpdate: every PlayerList avatar's flag).</summary>
        private static string Waiting(JoinEntry e)
        {
            try
            {
                if (e.Phase < JoinPhase.InScene) return "scene not up yet";
                if (e.ModulesReadyLevel != JoinTracker.LevelSerial) return "still building the level; " + BuildState(e);
                var gd = GameDirector.instance;
                var lg = LevelGenerator.Instance;
                var lvl = lg != null ? lg.Level : null;
                if (gd == null || lvl == null || !(SemiFunc.RunIsLevel(lvl) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl)))
                    return "no loading flags needed here";
                var missing = new List<string>();
                int avatars = 0;
                foreach (var a in gd.PlayerList)
                {
                    var pv = a != null ? a.photonView : null;
                    if (pv == null || pv.Owner == null || pv.Owner.ActorNumber == e.Actor) continue;
                    avatars++;
                    string who = pv.Owner.NickName;
                    if (pv.Owner.IsLocal && Host.Barriers.HostHold.Holding(e)) { missing.Add($"{who} (host, held on purpose)"); continue; }
                    if (e.Spent($"P6:{JoinTracker.LevelSerial}:{pv.ViewID}")) continue;
                    // Not sent by the host: only the owner's own live send (when its loading ends) sets it on the joiner.
                    var other = JoinTracker.Get(pv.Owner);
                    missing.Add(other != null ? $"{who} (also loading: {other.Phase})" : $"{who} (not sent{(a.levelAnimationCompleted ? "" : ", host copy not done either")})");
                }
                return missing.Count == 0
                    ? $"every loading-done flag sent ({avatars} avatars){(e.WatchdogRounds > 0 ? $", watchdog re-sent {e.WatchdogRounds}x" : "")}"
                    : $"may still wait for: {string.Join(", ", missing)}";
            }
            catch (Exception ex) { return "flags unavailable: " + ex.GetBaseException().Message; }
        }

        /// <summary>
        /// How far the module replay got and whether the joiner answers: VolumesStep (W3) goes out after the modules on the same
        /// ordered channel, so its answer shows that they handled the replay. A hint only: "sent" means handed to PUN.
        /// </summary>
        private static string BuildState(JoinEntry e)
        {
            string modules = e.SkipModuleReplay ? "modules received live"
                : e.ModulesTarget < 0 ? "module replay not run yet"
                : $"modules sent {e.ModulesSent}{(e.ModulesLive > 0 ? $" + {e.ModulesLive} live" : "")} of {e.ModulesTarget}{(e.ModulesFailed > 0 ? $", {e.ModulesFailed} FAILED" : "")}";
            string answer = e.VolumesReadyAt >= 0f ? $"; switch setup answered {e.VolumesReadyAt - e.EnteredAt:0.0}s after entry (they handle our messages)"
                : e.Spent($"W3:{JoinTracker.LevelSerial}") ? "; switch setup not answered (their game may not be handling our messages)" : "";
            string release = e.BuildRelease == 0 ? "" : $"; build release stage {e.BuildRelease} sent {Time.realtimeSinceStartup - e.BuildReleaseAt:0}s ago";
            return modules + answer + release;
        }

        /// <summary>Short cause for a joiner who left before finishing, for the leave line.</summary>
        private static string LoadingVerdict(Record r, JoinEntry e, float inRoom, float silent)
        {
            if (r.SpawnedAt < 0f) return r.Events == 0 ? "never talked to the room (connection)" : "scene never came up";
            if (silent >= SilentSeconds) return $"frozen or cut off ({silent:0}s silent)";
            float rate = inRoom > 0.1f ? r.Events / inRoom : 0f;
            if (e.ModulesReadyLevel != JoinTracker.LevelSerial)
                return rate < CrawlRate ? $"crawled while building the level ({rate:0.0} events/s)" : "left while building the level";
            if (Host.Barriers.HostHold.Holding(e)) return "left behind the held loading screen";
            return "left after their level was built";
        }

        /// <summary>
        /// Logs (and records) one summary line for a player who left. Returns true when it logged one that includes the
        /// pending entry's state, so JoinTracker's drop line can stay quiet.
        /// </summary>
        internal static bool OnPlayerLeft(Player p, JoinEntry e)
        {
            try
            {
                if (!Net.IsHost || p == null || !Records.TryGetValue(p.ActorNumber, out var r)) return false;
                Records.Remove(p.ActorNumber);
                float inRoom = Time.realtimeSinceStartup - r.EnteredAt;
                float silent = r.Events == 0 ? inRoom : inRoom - r.LastAt;
                bool lost = r.Kick == null && silent >= SilentSeconds;
                CountStreak(r, inRoom);
                CountDrop(r, lost, inRoom);
                if (!On) return false;
                var room = PhotonNetwork.CurrentRoom;
                var sb = new StringBuilder();
                sb.Append($"leave: {r.Name} ({r.Actor}, {r.UserId}) after {inRoom:0.0}s");
                if (lost) sb.Append($" [connection lost, silent for {silent:0.0}s]");
                sb.Append($"{(p.IsInactive ? " (inactive)" : "")}, entered in the {r.Scene}{(r.Lobby ? " (lobby menu)" : "")} as {r.CountAtEntry} in the room; ");
                if (r.Events == 0) sb.Append("0 events");
                else sb.Append($"{r.Events} events (first {r.FirstCode} at {r.FirstAt:0.00}s, last at {r.LastAt:0.0}s: {string.Join(",", r.Last)})");
                sb.Append(r.SpawnedAt >= 0f ? $", scene up at {r.SpawnedAt:0.0}s" : ", scene never up");
                string phases = Phases(r);
                if (phases.Length > 0) sb.Append(", " + phases);
                if (e != null) sb.Append($"; still pending: {JoinTracker.Describe(e)}; verdict: {LoadingVerdict(r, e, inRoom, silent)}"
                                          + (e.Phase == JoinPhase.InScene && e.ModulesReadyLevel != JoinTracker.LevelSerial ? "; " + BuildState(e) : ""));
                if (r.Kick != null) sb.Append($"; kicked: {r.Kick}");
                sb.Append($"; host in the {Scene()}, gate {Host.Gate.GateController.Describe()}, room {room?.PlayerCount}/{room?.MaxPlayers}, room age {RoomAgeMinutes():0}min, cache {Tally()}");
                string line = sb.ToString();
                if (r.Events == 0 && inRoom < QuickLeaveSeconds) Log.Warn("join record " + line);
                else Log.Info("join record " + line);
                WriteFile(line);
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
            if (!On || _streak < StreakForNotice || _streak % StreakForNotice != 0) return;
            Log.Warn($"{_streak} joiners in a row left within {QuickLeaveSeconds:0}s without sending anything (room age {RoomAgeMinutes():0}min, cache {Tally()}). "
                     + "This room may be broken for new joiners; recreating the lobby (back to the main menu, host again) has fixed it so far.");
            if (Cfg.DropStreakNotice.Value)
            {
                _pendingNotice = "New players keep dropping right after joining. Recreating the lobby usually fixes it.";
            }
        }

        private static void Outcome(string droppedUser)
        {
            Outcomes.Enqueue(droppedUser);
            while (Outcomes.Count > DropWindow) Outcomes.Dequeue();
        }

        /// <summary>Connection lost before the joiner ever settled in (never survived QuickLeaveSeconds): counts toward the bad-room test.</summary>
        private static void CountDrop(Record r, bool lost, float inRoom)
        {
            if (!lost || r.Survived || inRoom >= QuickLeaveSeconds) return;
            _roomDrops++;
            if (r.Events == 0) ServerHistory.Drop(); // the join itself never got through: the server-route signature
            Outcome(r.UserId ?? r.Name ?? "?");
            if (!On) return;
            int drops = Outcomes.Count(x => x != null);
            int users = Outcomes.Where(x => x != null).Distinct().Count();
            if (drops < DropsForNotice || users < 2 || _roomDrops - _dropsAtNotice < DropsForNotice) return;
            _dropsAtNotice = _roomDrops;
            Log.Warn($"{drops} of the last {Outcomes.Count} joiners lost their connection while joining ({users} different players; room age {RoomAgeMinutes():0}min, "
                     + $"server {ServerInfo()}). Their link to this room's Photon server dies before their game has joined; the host cannot fix that. "
                     + "Recreating the lobby gets a new server and has fixed it so far; another region also helps.");
            if (Cfg.DropStreakNotice.Value)
                _pendingNotice = "New players keep losing their connection while joining this lobby. Recreating the lobby usually fixes it.";
        }

        private static string ServerInfo()
        {
            try
            {
                var c = PhotonNetwork.NetworkingClient;
                string proto = c != null && c.LoadBalancingPeer != null ? c.LoadBalancingPeer.UsedProtocol.ToString() : "?";
                return $"{PhotonNetwork.CloudRegion} {PhotonNetwork.ServerAddress} {proto}, host ping {PhotonNetwork.GetPing()}ms";
            }
            catch { return "?"; }
        }

        private static void ShowPendingNotice(float now)
        {
            if (_pendingNotice == null) return;
            // In the lobby menu (where most of these drops happen and recreating the lobby is cheap) the only UI is a menu pop-up.
            if (SemiFunc.RunIsLobbyMenu())
            {
                var mm = MenuManager.instance;
                var lgm = LevelGenerator.Instance;
                // Only on a lobby page that has been up for a moment: a pop-up opened while the menu scene is still
                // coming up (a lobby that was just created) would be closed with the page under it.
                if (mm == null || !mm.currentMenuPage || lgm == null || !lgm.Generated) { _menuReadySince = -1f; return; }
                if (_menuReadySince < 0f) { _menuReadySince = now; return; }
                if (now - _menuReadySince < 3f) return;
                _menuReadySince = -1f;
                try { mm.PagePopUp("Joining trouble", Color.yellow, _pendingNotice, "OK", richText: false); }
                catch (Exception e) { Log.Debug("join diagnostics: menu notice failed: " + e.GetBaseException().Message); }
                _pendingNotice = null;
                return;
            }
            // Otherwise kept until there is in-game UI to show it (not while loading); a new room clears it.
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
            return $"level {_cacheLevel}, persistent {_cachePersistent}{top}, unkeyed {_cacheUnkeyed}, global {_cacheGlobalLevel} sent this level + {_cacheGlobal} lasting, removes {_cacheRemoves}";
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

        internal static void WriteFile(string line)
        {
            if (!On || Cfg.JoinRecordFile == null || !Cfg.JoinRecordFile.Value) return;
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
