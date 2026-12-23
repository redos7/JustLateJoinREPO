using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Core
{
    /// <summary>
    /// Host only, log and join record file only, no network effect. JoinTracker follows late joiners from entering until
    /// they play; nobody followed the other players through a level change, so a player stuck in a normal load left no trace.
    /// This follows EVERY remote player through every load, from the host's ChangeLevel (or their entering mid-level) to
    /// playing, using only the vanilla messages each client sends anyway:
    ///   reload   ReloadScene.PlayerReady (to the master, acs/ReloadScene.cs:380-408)
    ///   scene    NetworkManager.PlayerSpawnedRPC (their Main scene is up)
    ///   modules  LevelGenerator.ModulesReadyRPC (their level is built)
    ///   spawned  LevelGenerator.PlayerSpawnedRPC, or their own LoadingLevelAnimationCompletedRPC (Generated, animation done)
    ///   playing  PlayerAvatar.UpdateMyPlayerVoiceChat (sent once per avatar from Update, only from gameState.Main)
    /// Every 10 s while someone has not reached "playing" 20 s into the load, one "load status" line lists who is where and
    /// for how long (with their send rate from JoinDiagnostics). When everyone plays, or at the next level change, one
    /// "load summary" line gives each player's times. Cfg.JoinDiagnostics.
    /// </summary>
    internal static class LoadTracker
    {
        internal enum Step { Reload, Scene, Modules, Spawned, Playing }
        private static readonly string[] StepNames = { "reload", "scene", "modules", "spawned", "playing" };
        private const int Steps = 5;

        private sealed class PlayerLoad
        {
            internal int Actor;
            internal string Name;
            internal float From;          // realtime this player's load started (level change, or entering mid-level)
            internal bool Entered;        // entered the room during this load
            internal readonly float[] At = { -1f, -1f, -1f, -1f, -1f };
            internal float LeftAt = -1f;

            internal int Reached
            {
                get
                {
                    for (int i = Steps - 1; i >= 0; i--) if (At[i] >= 0f) return i;
                    return -1;
                }
            }
            internal bool Playing => At[(int)Step.Playing] >= 0f;
            internal float LastAt => Reached >= 0 ? At[Reached] : From;
        }

        private sealed class Cycle
        {
            internal int Serial;
            internal string Level = "?";
            internal float StartedAt;
            internal float HostBuiltAt = -1f;
            internal float StatusAt = -1f;
            internal bool Summarized;
            internal readonly Dictionary<int, PlayerLoad> Players = new Dictionary<int, PlayerLoad>();
        }

        private const float StatusAfter = 20f, StatusEvery = 10f, StatusFor = 300f;

        private static Cycle _cur;
        private static int _serial;

        private static bool On => Net.IsHost && Cfg.JoinDiagnostics != null && Cfg.JoinDiagnostics.Value;

        // ---- cycle -------------------------------------------------------------------------------------------

        /// <summary>The host starts a level change (RunManager.ChangeLevel prefix, not while already restarting).</summary>
        internal static void OnChangeLevel()
        {
            try
            {
                if (!On) { _cur = null; return; }
                if (_cur != null) Summarize(_cur, "next level change");
                float now = Time.realtimeSinceStartup;
                _cur = new Cycle { Serial = ++_serial, StartedAt = now };
                var room = PhotonNetwork.CurrentRoom;
                if (room == null) return;
                foreach (var p in room.Players.Values)
                {
                    if (p == null || p.IsLocal) continue;
                    _cur.Players[p.ActorNumber] = new PlayerLoad { Actor = p.ActorNumber, Name = p.NickName, From = now };
                }
            }
            catch (Exception e) { Log.Debug("load tracker: level change failed: " + e.GetBaseException().Message); }
        }

        /// <summary>The new level scene started on the host (LevelGenerator.Awake): name the cycle.</summary>
        internal static void OnNewLevel()
        {
            try
            {
                if (!On) { _cur = null; return; }
                var rm = RunManager.instance;
                // Menu scenes have no "playing" step: nothing to follow there.
                if (SemiFunc.MenuLevel()) { _cur = null; return; }
                if (_cur == null) OnChangeLevel(); // first level of a session, or a load the prefix did not see
                if (_cur != null && rm != null && rm.levelCurrent != null) _cur.Level = rm.levelCurrent.name;
            }
            catch { }
        }

        internal static void OnPlayerEntered(Player p)
        {
            try
            {
                if (!On) { _cur = null; return; }
                if (_cur == null || p == null || p.IsLocal) return;
                _cur.Players[p.ActorNumber] = new PlayerLoad { Actor = p.ActorNumber, Name = p.NickName, From = Time.realtimeSinceStartup, Entered = true };
            }
            catch { }
        }

        internal static void OnPlayerLeft(Player p)
        {
            try
            {
                if (!On) { _cur = null; return; }
                if (_cur == null || p == null || !_cur.Players.TryGetValue(p.ActorNumber, out var pl)) return;
                if (!pl.Playing)
                {
                    float now = Time.realtimeSinceStartup;
                    pl.LeftAt = now;
                    string line = $"load tracker: {pl.Name} left during the load of {_cur.Level} {now - pl.From:0.0}s in, last step: {StepText(pl, now)}";
                    Log.Info(line);
                    JoinDiagnostics.WriteFile(line);
                }
                else _cur.Players.Remove(p.ActorNumber);
            }
            catch { }
        }

        internal static void OnRoomChanged() => _cur = null;

        /// <summary>A player's message for <paramref name="step"/> reached the host. Earlier steps it skipped stay unset.</summary>
        internal static void Mark(Player sender, Step step)
        {
            try
            {
                if (!On) { _cur = null; return; } // a step missed while off is never sent again
                if (_cur == null || sender == null || sender.IsLocal) return;
                if (!_cur.Players.TryGetValue(sender.ActorNumber, out var pl))
                {
                    // In the room but not seen at the level change (entered while the host was in the lobby menu, etc.).
                    pl = new PlayerLoad { Actor = sender.ActorNumber, Name = sender.NickName, From = _cur.StartedAt };
                    _cur.Players[sender.ActorNumber] = pl;
                }
                int i = (int)step;
                if (pl.At[i] < 0f) pl.At[i] = Time.realtimeSinceStartup;
            }
            catch { }
        }

        // ---- per frame (from JoinTracker.Update via JoinDiagnostics.Tick) -------------------------------------

        internal static void Tick(float now)
        {
            var c = _cur;
            if (c == null || !On) return;
            try
            {
                var lg = LevelGenerator.Instance;
                if (c.HostBuiltAt < 0f && lg != null && lg.Generated && RunManager.instance != null && !RunManager.instance.restarting)
                    c.HostBuiltAt = now;
                if (c.Summarized) return;

                var waiting = c.Players.Values.Where(p => !p.Playing && p.LeftAt < 0f && Net.PlayerByActor(p.Actor) != null).ToList();
                if (waiting.Count == 0 && c.Players.Count > 0 && c.HostBuiltAt >= 0f)
                {
                    Summarize(c, "everyone is playing");
                    return;
                }
                if (waiting.Count == 0) return;
                float age = now - c.StartedAt;
                if (age < StatusAfter || age > StatusFor) return;
                if (c.StatusAt >= 0f && now - c.StatusAt < StatusEvery) return;
                c.StatusAt = now;
                int playing = c.Players.Values.Count(p => p.Playing);
                var sb = new StringBuilder();
                sb.Append($"load status: {c.Level} (load #{c.Serial}), {age:0}s since the level change, host {(c.HostBuiltAt >= 0f ? $"built at {c.HostBuiltAt - c.StartedAt:0.0}s" : "still building")}; ");
                sb.Append($"{playing} playing, {waiting.Count} not yet: ");
                sb.Append(string.Join("; ", waiting.OrderBy(p => p.Reached).Select(p => $"{p.Name}{(p.Entered ? " (joined late)" : "")} {StepText(p, now)}, {JoinDiagnostics.RateText(p.Actor)}")));
                string line = sb.ToString();
                Log.Info(line);
                JoinDiagnostics.WriteFile(line);
            }
            catch (Exception e) { Log.Debug("load tracker tick failed: " + e.GetBaseException().Message); }
        }

        private static string StepText(PlayerLoad p, float now)
        {
            int r = p.Reached;
            string at = r < 0 ? "nothing reported yet" : $"at {StepNames[r]} (since {now - p.At[r]:0}s)";
            string next = r + 1 < Steps ? StepNames[r + 1] : "-";
            return $"{at}, next {next}";
        }

        private static void Summarize(Cycle c, string why)
        {
            if (c.Summarized) return;
            c.Summarized = true;
            if (c.Players.Count == 0) return;
            float now = Time.realtimeSinceStartup;
            var sb = new StringBuilder();
            sb.Append($"load summary: {c.Level} (load #{c.Serial}, {why}), host built at {(c.HostBuiltAt >= 0f ? (c.HostBuiltAt - c.StartedAt).ToString("0.0") + "s" : "never")}; ");
            var rows = c.Players.Values.OrderBy(p => p.Playing ? p.At[(int)Step.Playing] - p.From : float.MaxValue).Select(p =>
            {
                var steps = new List<string>();
                for (int i = 0; i < Steps; i++) if (p.At[i] >= 0f) steps.Add($"{StepNames[i]} {p.At[i] - p.From:0.0}");
                string state = p.Playing ? $"{p.At[(int)Step.Playing] - p.From:0.0}s"
                    : p.LeftAt >= 0f ? $"LEFT at {p.LeftAt - p.From:0.0}s"
                    : $"NOT PLAYING after {now - p.From:0}s";
                return $"{p.Name}{(p.Entered ? " (joined late)" : "")} {state} [{(steps.Count == 0 ? "no messages" : string.Join(", ", steps))}]";
            });
            sb.Append(string.Join("; ", rows));
            string line = sb.ToString();
            Log.Info(line);
            JoinDiagnostics.WriteFile(line);
        }
    }
}
