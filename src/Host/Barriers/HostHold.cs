using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using LateJoin.Host.Steps;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Barriers
{
    /// <summary>
    /// S2 (docs/vanilla-sync-research.md): hold a vanilla joiner behind its loading screen while catch-up that would look odd
    /// (map floors popping, a fog tour, a vehicle being rebuilt) runs. In level, shop and arena the joiner's LoadingUI waits
    /// until every PlayerList avatar has levelAnimationCompleted (acs/LoadingUI.cs:165-179); for a joiner that entered after
    /// the host's own animation, the host avatar's flag only arrives through the targeted P6 send of LoadingReleaseStep.
    /// HostHold takes that one send over and makes it later. Nobody else waits, and nothing changes unless a feature that
    /// registered an <see cref="Interest"/> may have work for this joiner.
    ///
    /// Flow: LoadingReleaseStep calls <see cref="TryTake"/> for the host avatar instead of sending. Features <see cref="Acquire"/>
    /// a token in their Generated step, wait for <see cref="Proven"/> (the joiner's own loading animation finished, so the screen
    /// really is up; with RunManager.skipLoadingUI there is none, acs/LoadingUI.cs:225-283), do their work, then
    /// <see cref="Done"/>. <see cref="Tick"/> (JoinTracker.Update) sends the held P6 under the same Once key once the Generated
    /// stage ended and every token is done and settled, at the hard deadline (Generated + HoldMaxSeconds, at most 11 s, minus the round trip; the joiner's
    /// "Press Back to exit" shows about 15 s after Generated: acs/GameDirector.cs:541-551, acs/NetworkManager.cs:209-216), or at
    /// once on exclude, a new attempt, the host leaving Main, a restart or the option being turned off. Dropped on leave and
    /// level change.
    /// </summary>
    internal static class HostHold
    {
        private const string Rpc = "LoadingLevelAnimationCompletedRPC";
        /// <summary>Held work never starts with less than this left before the deadline (see <see cref="ProofPending"/>).</summary>
        internal const float MinWorkSeconds = 3f;
        /// <summary>Gap kept after the last death replay sent to the joiner (PlayerLinks.LastDeathSent) before the release.</summary>
        private const float AfterDeathSeconds = 1f;

        private sealed class Hold
        {
            internal JoinEntry Entry;
            internal int Level;
            internal int Attempt;
            internal PlayerAvatar Host;
            internal int ViewId;
            internal float TakenAt;
            internal int Outstanding;
            internal float SettleUntil;
            internal bool StageEnded;
            internal readonly List<string> Work = new List<string>();
            internal string Key => $"P6:{Level}:{ViewId}";
        }

        private sealed class Token
        {
            internal Hold Hold;
            internal string What;
            internal bool Finished;
        }

        private static readonly Dictionary<int, Hold> Holds = new Dictionary<int, Hold>();
        private static readonly Dictionary<string, Func<JoinEntry, bool>> Interests = new Dictionary<string, Func<JoinEntry, bool>>();

        /// <summary>
        /// Registers a feature that may <see cref="Acquire"/> work for a joiner. Asked once per joiner per level when the host
        /// avatar's P6 would go out; when no interest answers true, P6 goes out exactly as without HostHold. Register from the
        /// feature's ICatchUpStep constructor (CatchUpRunner.Awake builds them before any join). Same name replaces.
        /// The predicate should check the feature's own Cfg switch and return false when there is nothing to do.
        /// </summary>
        internal static void Interest(string what, Func<JoinEntry, bool> mayAcquire)
        {
            if (string.IsNullOrEmpty(what) || mayAcquire == null) return;
            Interests[what] = mayAcquire;
        }

        /// <summary>
        /// Called by LoadingReleaseStep for the host avatar only. True = do not send the host avatar's P6 now (and do not spend
        /// its Once key): HostHold owns it. False = send as today.
        /// </summary>
        internal static bool TryTake(JoinEntry e)
        {
            try
            {
                if (e == null || !Net.IsHost || Cfg.HoldLoadingScreen == null || !Cfg.HoldLoadingScreen.Value) return false;
                if (Holding(e)) return true;
                if (!e.HostFlagAtEntry || e.LevelSerial != JoinTracker.LevelSerial || e.Excluded) return false;
                var gd = GameDirector.instance;
                var lg = LevelGenerator.Instance;
                var rm = RunManager.instance;
                if (gd == null || lg == null || rm == null || rm.restarting) return false;
                // In the host's Start every owner's own live send releases the joiner anyway.
                if (!JoinTracker.HostPlaying(gd)) return false;
                var lvl = lg.Level;
                if (lvl == null || !(SemiFunc.RunIsLevel(lvl) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl))) return false;
                var host = PlayerAvatar.instance;
                var pv = host != null ? host.photonView : null;
                if (pv == null || pv.ViewID == 0 || !pv.IsMine || !host.levelAnimationCompleted) return false;
                var h = new Hold { Entry = e, Level = JoinTracker.LevelSerial, Attempt = e.Attempt, Host = host, ViewId = pv.ViewID, TakenAt = Time.realtimeSinceStartup };
                if (e.Spent(h.Key)) return false;

                var wanted = new List<string>();
                foreach (var kv in Interests.ToList())
                {
                    try { if (kv.Value(e)) wanted.Add(kv.Key); }
                    catch (Exception ex) { Log.Warn($"loading hold interest {kv.Key} failed: {ex.GetBaseException().Message}"); }
                }
                if (wanted.Count == 0) return false;

                Holds[e.Actor] = h;
                Log.Info($"holding {e.Name}'s loading screen for possible catch-up ({string.Join(", ", wanted)})");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("loading hold failed to start: " + ex.GetBaseException().Message);
                return false;
            }
        }

        /// <summary>
        /// Work that must finish behind the joiner's loading screen. Returns a token for <see cref="Done"/>, or null when the
        /// joiner is not held (then decide whether the work may run in plain sight). Acquire in the Generated stage: once that
        /// stage ended with nothing outstanding, the hold is released.
        /// </summary>
        internal static object Acquire(JoinEntry e, string what)
        {
            try
            {
                if (!Holding(e)) return null;
                var h = Holds[e.Actor];
                h.Outstanding++;
                h.Work.Add(what ?? "?");
                Log.Debug($"loading hold for {e.Name}: {what} started");
                return new Token { Hold = h, What = what ?? "?" };
            }
            catch (Exception ex)
            {
                Log.Warn("loading hold acquire failed: " + ex.GetBaseException().Message);
                return null;
            }
        }

        /// <summary>The work of <paramref name="token"/> is finished (or skipped). Keep the screen up <paramref name="settle"/> s longer. Null and repeats are ignored.</summary>
        internal static void Done(object token, float settle)
        {
            if (!(token is Token t) || t.Finished) return;
            t.Finished = true;
            var h = t.Hold;
            if (h == null) return;
            h.Outstanding = Math.Max(0, h.Outstanding - 1);
            h.SettleUntil = Mathf.Max(h.SettleUntil, Time.realtimeSinceStartup + Mathf.Max(0f, settle));
            Log.Debug($"loading hold for {h.Entry?.Name}: {t.What} done (settle {settle:0.0}s)");
        }

        /// <summary>HostHold still owns the host avatar's P6 for this joiner (it has not been sent).</summary>
        internal static bool Holding(JoinEntry e) =>
            e != null && Holds.TryGetValue(e.Actor, out var h) && h.Entry == e && h.Level == JoinTracker.LevelSerial && h.Attempt == e.Attempt;

        /// <summary>
        /// The joiner is held and has provably taken the animated loading path: its own LoadingLevelAnimationCompletedRPC reached
        /// the host, so only the held flag keeps its screen up. Work that must be hidden runs only once this is true.
        /// </summary>
        internal static bool Proven(JoinEntry e) => Holding(e) && e.OwnLoadDoneAt >= 0f;

        /// <summary>
        /// Still worth waiting for <see cref="Proven"/>: held, not proven yet, and at least <see cref="MinWorkSeconds"/> left
        /// before the hard deadline. Typical use: <c>while (HostHold.ProofPending(e)) yield return null;</c> then skip (and
        /// <see cref="Done"/>) unless Proven. With skipLoadingUI the proof never comes; the screen is not up then anyway.
        /// </summary>
        internal static bool ProofPending(JoinEntry e)
        {
            if (!Holding(e) || e.OwnLoadDoneAt >= 0f) return false;
            return e.GeneratedAt < 0f || Time.realtimeSinceStartup < Deadline(e) - MinWorkSeconds;
        }

        /// <summary>Seconds left before the hold's hard deadline (large while the joiner is not Generated yet; 0 when not held).</summary>
        internal static float Remaining(JoinEntry e)
        {
            if (!Holding(e)) return 0f;
            if (e.GeneratedAt < 0f) return float.MaxValue;
            return Mathf.Max(0f, Deadline(e) - Time.realtimeSinceStartup);
        }

        /// <summary>Most seconds held after the host saw Generated, before the round trip is taken off (audit [12]).</summary>
        private const float MaxHoldSeconds = 11f;

        // The joiner's own "stuck in loading" prompt appears 15 s after its SetStart (loadingScreenTimer starts at 10, prompt
        // at 25: acs/GameDirector.cs:541-551, acs/NetworkManager.cs:209-216). Audit [12]: GeneratedAt is when the joiner's
        // signal reached the host, one way after its SetStart, and the release needs another one way back, so the round trip
        // (host and joiner to the server) is taken off, and the cap leaves room for frame hitches.
        // A late joiner already has the cached GenerateDone, so it often becomes Generated in the very call that makes its
        // local setup ready and never sends LevelGenerator.PlayerSpawnedRPC (only sent while !Generated,
        // acs/PlayerAvatar.cs:739-786). The host's first Generated signal is then the joiner's own loading-done RPC, one
        // animation after its SetStart (field records: 71 of 190 joins, Generated 4.2-4.6 s after ModulesReady). Counting
        // the hold from that signal put the release up to 14.3 s after SetStart, 0.7 s before the prompt. So the clock
        // starts at the joiner's SetStart: its loading-done minus the animation length, when that is earlier.
        private const float LoadingAnimationSeconds = 4.2f;

        private static float Deadline(JoinEntry e)
        {
            float start = e.GeneratedAt;
            if (e.OwnLoadDoneAt >= 0f) start = Mathf.Min(start, e.OwnLoadDoneAt - LoadingAnimationSeconds);
            return start + Mathf.Max(0f, Mathf.Clamp(Cfg.HoldMaxSeconds.Value, 0f, MaxHoldSeconds) - RoundTripSeconds(e));
        }

        /// <summary>Host ping plus the joiner's own ping (PlayerAvatar.playerPing, synced in its serialization, acs/PlayerAvatar.cs:2190/2274).</summary>
        private static float RoundTripSeconds(JoinEntry e)
        {
            try
            {
                int host = PhotonNetwork.GetPing();
                var a = SemiFunc.PlayerAvatarGetFromPhotonPlayer(e.Player);
                int joiner = a != null && a.playerPing > 0 ? a.playerPing : host; // not serialized yet: assume a host-like ping
                return Mathf.Clamp(host + joiner, 0, 3000) / 1000f;
            }
            catch { return 0.3f; }
        }

        /// <summary>Called by <see cref="HoldStageEnd"/> once the joiner's Generated stage has run every step.</summary>
        internal static void StageEnded(JoinEntry e)
        {
            if (Holding(e)) Holds[e.Actor].StageEnded = true;
        }

        /// <summary>From JoinTracker.Update, every frame on every machine.</summary>
        internal static void Tick()
        {
            if (Holds.Count == 0) return;
            if (!Net.IsHost)
            {
                Holds.Clear();
                return;
            }
            float now = Time.realtimeSinceStartup;
            foreach (var h in Holds.Values.ToList())
            {
                try { Check(h, now); }
                catch (Exception ex)
                {
                    Log.Warn($"loading hold for {h.Entry?.Name} failed: {ex.GetBaseException().Message}");
                    Release(h, "error");
                }
            }
        }

        private static void Check(Hold h, float now)
        {
            var e = h.Entry;
            if (h.Level != JoinTracker.LevelSerial) { Forget(h, "level changed"); return; }
            if (e == null || !Net.InRoom(e.Player)) { Forget(h, "left the room"); return; }
            if (h.Host == null || h.Host.photonView == null) { Forget(h, "host avatar gone"); return; }

            string why = null;
            var gd = GameDirector.instance;
            var rm = RunManager.instance;
            if (!Cfg.HoldLoadingScreen.Value) why = "hold turned off";
            else if (e.Excluded) why = "joiner timed out";
            else if (e.Attempt != h.Attempt) why = "joiner reached a newer scene";
            else if (JoinTracker.Get(e.Actor) != e) why = "joiner finished joining";
            else if (!JoinTracker.HostPlaying(gd) || rm == null || rm.restarting) why = "host left the level";
            else if (e.GeneratedAt >= 0f && now >= Deadline(e)) why = h.Outstanding > 0 ? $"deadline ({h.Outstanding} unfinished)" : "deadline";
            else if (h.StageEnded && h.Outstanding == 0 && now >= h.SettleUntil && !DeathJustSent(e, now))
                why = h.Work.Count == 0 ? "nothing to do" : "catch-up done";
            if (why != null) Release(h, why);
        }

        private static bool DeathJustSent(JoinEntry e, float now) =>
            PlayerLinks.LastDeathSent(e.Actor, out float t) && now < t + AfterDeathSeconds;

        private static void Release(Hold h, string why)
        {
            Holds.Remove(h.Entry.Actor);
            var e = h.Entry;
            var pv = h.Host != null ? h.Host.photonView : null;
            if (pv == null || pv.ViewID != h.ViewId || !e.Once(h.Key)) return;
            bool ok = Net.Rpc(pv, Rpc, e.Player);
            Log.Info($"released {e.Name}'s loading screen after {Time.realtimeSinceStartup - h.TakenAt:0.0}s: {why}{(ok ? "" : " (send failed)")}");
        }

        private static void Forget(Hold h, string why)
        {
            Holds.Remove(h.Entry.Actor);
            Log.Debug($"loading hold for {h.Entry?.Name} dropped: {why}");
        }
    }

    /// <summary>Last Generated step: tells <see cref="HostHold"/> that every step had its chance to Acquire.</summary>
    internal sealed class HoldStageEnd : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 10000;
        public string Name => "Hold.StageEnd";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            yield return () => HostHold.StageEnded(e);
        }
    }
}
