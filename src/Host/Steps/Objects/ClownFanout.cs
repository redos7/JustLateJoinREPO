using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Item 11 / [0]: the clown warning count. WarningCount is private, starts at 2 (acs/ClownTrap.cs:47), is never serialized
    // and only drops at the end of a full touch cycle on each machine that ran the touch (arm raise, then head spin:
    // :106-136). TrapActivate ignores a touch while trapTriggered (:202-226); only the touch after the last warning starts
    // the countdown and the local blast. Only the master sends TouchNoseRPC (TouchNose, :233-243; MasterOnlyRPC, :245-252).
    // A joiner with a higher count than the host's plays another warning on the host's final touch and never sees the
    // blast; a lower one would blow up on the joiner only (its own damage is owner-applied, acs/PlayerHealth.cs:401).
    //
    // Cfg.ClownFanout: the host replaces TouchNose's RpcTarget.All by Net.TargetedFanout (same RPC, same reliable channel
    // order, the local half runs synchronously as before) and decides who gets each touch:
    //  - Pending: every actor with a JoinTracker entry (from OnPlayerEnteredRoom, before which no targeted send can reach
    //    them) gets no touch at all, until its catch-up below ends. So its clowns stay exactly at 2.
    //  - Done / Finished (caught up for one clown / all clowns): only the touches the host itself applies (host clown not
    //    trapTriggered when the touch is sent). Each touch the joiner then applies is one the host applied too, so it can
    //    never get below the host, whatever the timing; a touch the host ignores cannot land on an idle joiner clown.
    //  - Everyone else (in the room when the level started, or caught up in an earlier level): every touch, as vanilla.
    //  The fan-out is used for every touch while the switch is on, not only while someone is pending: the server can still
    //  admit a join just after the host closed the room (Room.IsOpen changes locally at once, realtime Room.cs:38-52), and
    //  an All landing on that joiner before the host's OnPlayerEnteredRoom would break the model. In a game without late
    //  joiners nobody is withheld, so every client gets exactly what All gave it.
    // Catch-up (Generated, Order 772): the model starts at 2 per joiner and clown. Every 0.1 s, the host's eventual count is
    // h = WarningCount - (trapTriggered && WarningCount > 0 ? 1 : 0) (a running warning still decrements). While the model is
    // above h, one targeted TouchNoseRPC is replayed once the joiner's previous replay cycle is over by the model
    // ((1/ArmRaiseSpeed + 1/HeadSpinSpeed)/timeScale + 1 s), and the model drops by one. A replay is lost at worst (joiner
    // busy, scene not ready), never doubled, so the joiner's count is never below the model, and the model never below h:
    // a replay is always a warning on the joiner (count >= 1), never a countdown. Model == h and the joiner idle by the
    // model: that clown is Done. A clown counting down on the host is Done at once (the host ignores every later touch, so
    // the joiner gets none). After MaxWait, on any error or when the switch goes off the joiner is Finished (the rule
    // above keeps it safe). Replays are seen and heard by that joiner only; enemy investigation is isLocal (master) only
    // (acs/Trap.cs:51-78).
    // Modded joiners cannot be told apart: they get the same replays, then (as before) the host's exact count for every
    // clown idle on both sides over the mod channel (Client/GimmickJoinerFixes, SubClownCounts). With the switch off only
    // that message is sent, as before; vanilla joiners then keep a higher count (the old SurelyMissed replays are gone).
    internal static class ClownFanout
    {
        /// <summary>Margin on the joiner's cycle by the model (one latency plus frame overshoot).</summary>
        internal const float Margin = 1f;

        private sealed class Model
        {
            internal int Count = 2;
            internal float LastSent = -1f;
        }

        private static readonly HashSet<int> Pending = new HashSet<int>();
        private static readonly HashSet<int> Finished = new HashSet<int>();
        private static readonly HashSet<(int actor, int view)> Done = new HashSet<(int, int)>();
        private static readonly Dictionary<(int actor, int view), Model> Models = new Dictionary<(int, int), Model>();
        // Host realtime of the last touch the host sent per clown view (applied or not).
        private static readonly Dictionary<int, float> LastTouch = new Dictionary<int, float>();
        /// <summary>An original All went out while someone was withheld (switch off, fan-out refused): no replays this level.</summary>
        private static bool _poisoned;

        static ClownFanout()
        {
            JoinTracker.NewLevel += Clear;
            JoinTracker.PhaseReached += e => { if (e != null) Hold(e.Actor); };
            JoinTracker.Dropped += e => { if (e != null) Forget(e.Actor); };
        }

        // Runs the static constructor. The step calls it when CatchUpRunner builds it, before any join.
        internal static void Init() { }

        private static void Clear()
        {
            Pending.Clear();
            Finished.Clear();
            Done.Clear();
            Models.Clear();
            LastTouch.Clear();
            _poisoned = false;
        }

        private static void Hold(int actor)
        {
            if (!Finished.Contains(actor)) Pending.Add(actor);
        }

        private static void Forget(int actor)
        {
            Pending.Remove(actor);
            Finished.Remove(actor);
            Done.RemoveWhere(k => k.actor == actor);
            var gone = new List<(int, int)>();
            foreach (var k in Models.Keys) if (k.actor == actor) gone.Add(k);
            foreach (var k in gone) Models.Remove(k);
        }

        /// <summary>The fan-out's withhold test for one touch on clown <paramref name="view"/>.</summary>
        internal static bool Withhold(Player p, int view, bool hostIgnores)
        {
            int a = p.ActorNumber;
            if (Finished.Contains(a) || Done.Contains((a, view))) return hostIgnores;
            if (Pending.Contains(a)) return true;
            if (JoinTracker.Get(p) == null) return false;
            Pending.Add(a);
            return true;
        }

        internal static void OnTouchSent(int view) => LastTouch[view] = Time.realtimeSinceStartup;

        /// <summary>The original RpcTarget.All is about to go out: if anyone is withheld, the models are void for this level.</summary>
        internal static void OnOriginalSent(int view)
        {
            LastTouch[view] = Time.realtimeSinceStartup;
            if (_poisoned || (Pending.Count == 0 && !JoinTracker.AnyPending)) return;
            _poisoned = true;
            Log.Info("[0] a clown touch went to everyone while a joiner was held back; no more clown replays in this level");
        }

        private static int ViewOf(ClownTrap c)
        {
            var pv = c != null ? c.GetComponent<PhotonView>() : null;
            return pv != null ? pv.ViewID : 0;
        }

        private static Model ModelOf(int actor, int view)
        {
            if (!Models.TryGetValue((actor, view), out var m)) Models[(actor, view)] = m = new Model();
            return m;
        }

        // Realtime the joiner needs for one touch: arm raise, then head spin (Update, scaled deltaTime).
        private static float CycleOf(ClownTrap c)
        {
            float arm = c.ArmRaiseSpeed > 0.01f ? 1f / c.ArmRaiseSpeed : 1.5f;
            float spin = c.HeadSpinSpeed > 0.01f ? 1f / c.HeadSpinSpeed : 1.5f;
            float scale = Time.timeScale > 0.05f ? Time.timeScale : 1f;
            return Mathf.Min((arm + spin) / scale, 10f);
        }

        private static bool JoinerIdle(Model m, float cycle, float now) => m.LastSent < 0f || now >= m.LastSent + cycle + Margin;

        // The host's clown is between touches and a live cycle the joiner started on its last touch (one latency later) is over.
        private static bool HostIdle(ClownTrap c, int view, float cycle, float now) =>
            !c.trapTriggered && !c.CountDownActive && (!LastTouch.TryGetValue(view, out float t) || now >= t + cycle + Margin);

        private const float MaxWait = 30f;
        private const float SettleWait = 10f;

        private static bool Valid(JoinEntry e, int level) =>
            Net.IsHost && Net.InRoom(e.Player) && JoinTracker.LevelSerial == level && RunManager.instance != null && !RunManager.instance.restarting;

        /// <summary>One joiner's catch-up for every clown of the level. Owns its gate: always ends Finished, except when a
        /// newer Attempt's step takes over (the models and the gate carry on there).</summary>
        internal static IEnumerator CatchUp(JoinEntry e, int level, int attempt)
        {
            var clowns = new List<ClownTrap>();
            try
            {
                foreach (var c in StickyUtil.AllIncludingInactive<ClownTrap>())
                    if (c != null) clowns.Add(c);
            }
            catch (Exception ex) { Log.Debug("[0] clown scan: " + ex.GetBaseException().Message); }

            bool handedOver = false;
            try
            {
                if (JoinTracker.LevelSerial == level) Hold(e.Actor);
                float until = Time.realtimeSinceStartup + MaxWait;
                while (true)
                {
                    if (!Valid(e, level)) yield break;
                    if (e.Attempt != attempt) { handedOver = true; yield break; }
                    // Finished: it already gets the host's applied touches live, which the model does not count.
                    if (!Cfg.ClownFanout.Value || _poisoned || Finished.Contains(e.Actor)) break;
                    float now = Time.realtimeSinceStartup;
                    if (!Tick(e, clowns, now)) break;
                    if (now > until)
                    {
                        Log.Debug($"[0] clown replays for {e.Name} gave up after {MaxWait:0}s");
                        break;
                    }
                    yield return new WaitForSecondsRealtime(0.1f);
                }
            }
            finally
            {
                if (!handedOver) FinishNow(e.Actor, level);
            }

            // Modded joiners: let both sides finish their current cycle, then the exact counts.
            float settle = Time.realtimeSinceStartup + SettleWait;
            while (true)
            {
                if (!Valid(e, level) || e.Attempt != attempt) yield break;
                float now = Time.realtimeSinceStartup;
                if (Settled(e, clowns, now) || now > settle) break;
                yield return new WaitForSecondsRealtime(0.1f);
            }
            SendCounts(e, clowns);
        }

        internal static void FinishNow(int actor, int level)
        {
            if (JoinTracker.LevelSerial != level) return; // NewLevel cleared everything
            Pending.Remove(actor);
            Finished.Add(actor);
        }

        // One replay round. False when every clown is Done (or on an error: the caller then finishes the joiner).
        private static bool Tick(JoinEntry e, List<ClownTrap> clowns, float now)
        {
            try
            {
                bool busy = false;
                foreach (var c in clowns)
                {
                    int view = ViewOf(c);
                    if (view == 0 || Done.Contains((e.Actor, view))) continue;
                    // Gone or inactive: nothing to replay. Counting down: the host ignores every later touch, so the joiner
                    // gets none, and a countdown is never replayed (it would end in a blast timed by the joiner).
                    if (!StickyUtil.Live(c) || c.CountDownActive)
                    {
                        Done.Add((e.Actor, view));
                        continue;
                    }
                    var m = ModelOf(e.Actor, view);
                    float cycle = CycleOf(c);
                    if (!JoinerIdle(m, cycle, now)) { busy = true; continue; }
                    int h = c.WarningCount - (c.trapTriggered && c.WarningCount > 0 ? 1 : 0);
                    if (m.Count > h && m.Count > 0)
                    {
                        busy = true;
                        if (!Net.Rpc(c, "TouchNoseRPC", e.Player)) continue; // left: Valid ends the loop
                        m.Count--;
                        m.LastSent = now;
                        Log.Debug($"[0] clown warning replay to {e.Name} ({c.name}): {m.Count + 1} -> {m.Count}, host {h}");
                        continue;
                    }
                    Done.Add((e.Actor, view));
                    if (m.LastSent >= 0f) Log.Debug($"[0] clown {c.name} caught up for {e.Name} at {m.Count}");
                }
                return busy;
            }
            catch (Exception ex)
            {
                Log.Debug("[0] clown replay: " + ex.GetBaseException().Message);
                return false;
            }
        }

        private static bool Settled(JoinEntry e, List<ClownTrap> clowns, float now)
        {
            try
            {
                foreach (var c in clowns)
                {
                    if (!StickyUtil.Live(c) || c.CountDownActive) continue;
                    int view = ViewOf(c);
                    float cycle = CycleOf(c);
                    if (!HostIdle(c, view, cycle, now)) return false;
                    if (Models.TryGetValue((e.Actor, view), out var m) && !JoinerIdle(m, cycle, now)) return false;
                }
            }
            catch (Exception ex) { Log.Debug("[0] clown settle: " + ex.GetBaseException().Message); }
            return true;
        }

        // Modded joiners: the host's count for every clown idle on both sides. A clown mid-cycle is left out (its count is
        // about to change on both machines), and so is one counting down: its 0 on an idle joiner clown would turn the
        // host's next (ignored) touch into a countdown and blast on the joiner only. Vanilla joiners ignore the event.
        private static void SendCounts(JoinEntry e, List<ClownTrap> clowns)
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                var views = new List<int>();
                var counts = new List<int>();
                foreach (var c in clowns)
                {
                    if (!StickyUtil.Live(c)) continue;
                    int view = ViewOf(c);
                    float cycle = CycleOf(c);
                    if (view == 0 || !HostIdle(c, view, cycle, now)) continue;
                    if (Models.TryGetValue((e.Actor, view), out var m) && !JoinerIdle(m, cycle, now)) continue;
                    if (c.WarningCount >= 2 && (m == null || m.LastSent < 0f)) continue; // never touched anywhere: already equal
                    views.Add(view);
                    counts.Add(c.WarningCount);
                }
                if (views.Count == 0) return;
                if (ModChannel.Send(GimmickSync.ChannelKind, new object[] { GimmickSync.SubClownCounts, GimmickSync.LevelName(), views.ToArray(), counts.ToArray() }, e.Player))
                    Log.Debug($"[0] sent {views.Count} clown warning counts to {e.Name}");
            }
            catch (Exception ex) { Log.Debug("[0] clown counts: " + ex.GetBaseException().Message); }
        }
    }

    // Item 11: TouchNose's RpcTarget.All, split per player (see ClownFanout). Master only, multiplayer only, so the
    // singleplayer path and every client are untouched.
    [HarmonyPatch(typeof(ClownTrap), nameof(ClownTrap.TouchNose))]
    internal static class ClownTouchFanout
    {
        [HarmonyPrefix]
        private static bool Prefix(ClownTrap __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            int view = 0;
            try
            {
                if (__instance == null || !Net.IsHost || GameManager.instance == null || GameManager.instance.gameMode == 0) return true;
                var pv = __instance.GetComponent<PhotonView>();
                if (pv == null || pv.ViewID == 0) return true;
                view = pv.ViewID;
                if (!Cfg.ClownFanout.Value)
                {
                    ClownFanout.OnOriginalSent(view);
                    return true;
                }
                // TrapActivate's own gate (acs/ClownTrap.cs:204-207), read before the local half runs.
                bool hostIgnores = __instance.trapTriggered;
                int v = view;
                if (Net.TargetedFanout(pv, "TouchNoseRPC", p => ClownFanout.Withhold(p, v, hostIgnores)))
                {
                    ClownFanout.OnTouchSent(view);
                    return false;
                }
            }
            catch (Exception e) { Log.Warn("[0] clown touch fan-out failed, using the original send: " + e.GetBaseException().Message); }
            try { if (view != 0) ClownFanout.OnOriginalSent(view); } catch { }
            return true;
        }
    }

    // [0] / item 11: starts ClownFanout.CatchUp for the joiner. Always (also with no clown, or the switch off), so the
    // joiner's gate is released and a modded joiner gets the exact counts.
    internal sealed class GimmickSyncClownsStep : ICatchUpStep
    {
        public GimmickSyncClownsStep()
        {
            GimmickSync.Init();
            ClownFanout.Init();
        }

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 772;
        public string Name => "Gimmick.Clowns";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            int level = JoinTracker.LevelSerial;
            int attempt = e.Attempt;
            yield return () =>
            {
                if (!e.Once($"GimmickClowns:{level}:{attempt}")) return;
                if (Plugin.Instance != null) Plugin.Instance.StartCoroutine(ClownFanout.CatchUp(e, level, attempt));
                else ClownFanout.FinishNow(e.Actor, level);
            };
        }
    }
}
