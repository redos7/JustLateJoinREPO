using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using LateJoin.Host.Barriers;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // W8: RoundDirector is not an IPunObservable, so haulGoal/totalHaul only travel in these two RPCs.
    internal sealed class WorldRoundStateStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 200;
        public string Name => "World.Round";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var rd = RoundDirector.instance;
            if (rd == null) yield break;

            if (rd.haulGoal > 0)
                yield return () => Net.Rpc(rd, "StartRoundRPC", e.Player, rd.haulGoal);

            var pm = PunManager.instance;
            if (pm != null && rd.totalHaul != 0)
                yield return () => Net.Rpc(pm, "SyncHaul", e.Player, rd.totalHaul);
        }
    }

    // W7 / X13: currentHaul on clients is rebuilt every frame from these two lists. Both receivers dedupe.
    internal sealed class WorldHaulListStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 210;
        public string Name => "World.HaulList";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var rd = RoundDirector.instance;
            if (rd == null) yield break;

            foreach (var go in rd.dollarHaulList.ToList())
            {
                if (go == null) continue;
                var a = WorldSync.Try("haul list", () =>
                {
                    var v = go.GetComponent<ValuableObject>();
                    if (v == null) return null;
                    return () => Net.Rpc(v, "AddToDollarHaulListRPC", e.Player);
                });
                if (a != null) yield return a;
            }

            foreach (var box in rd.valuableBoxHaulList.ToList())
            {
                if (box == null) continue;
                yield return () => Net.Rpc(box, "AddToExtractionHaulRPC", e.Player);
            }
        }
    }

    // W9 + W17. Sent at Generated+1s: StateComplete calls MapObject.Hide() without a null check
    // (acs/ExtractionPoint.cs:2776), and the joiner's map floors exist once it is Generated.
    // [10]: the StateSetRPCs wait one more second, past the joiner's own MapHideOnStart (Generated + ~1.1 s of
    // scaled time, acs/ExtractionPoint.cs:629-652), which would hide the floors they show. Only a step that has a
    // StateSetRPC to send waits, and never in the shop (no map floors). Modded joiners also re-apply the floors
    // themselves (Client/ExtractionMapFix.cs, [11]/[25]).
    // Item 8 (Cfg.ExtractionReplay, outside the shop): live StateSetRPCs are held back from a pending joiner
    // (ExtractionWithhold) until this step has rebuilt each point; every "seen live" test on a state transition goes
    // through ExtractionWithhold.Seen. Used points are replayed Active -> Complete behind the loading hold, so their
    // inactive floor is hidden (Complete never hides it, :2771-2782), and the in-progress point gets the host's taxReturn.
    internal sealed class WorldExtractionStep : ICatchUpStep
    {
        public WorldExtractionStep()
        {
            WorldExtractionClock.Init();
            ExtractionWithhold.Init();
            HostHold.Interest("extraction floors", e => Cfg.ExtractionReplay.Value && PrerollMayRun());
        }

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 220;
        public string Name => "World.Extraction";

        private const string StateRpc = "StateSetRPC";
        /// <summary>Item 8: Active and Complete of the pre-roll arrive in different joiner frames (heuristic; if not, Complete wins: today's result).</summary>
        private const float PrerollGap = 0.5f;
        /// <summary>Complete keeps CurrencyUI shown for its 3 s timer (acs/ExtractionPoint.cs:2848-2852): keep the screen up past it.</summary>
        private const float PrerollSettle = 3.5f;
        /// <summary>
        /// Longest wait for the host's point to leave Extracting/TaxReturn/Cancel, or for a safe moment to set the flag. The
        /// vanilla timers make it at most ~8 s (Extracting 5 s, TaxReturn 3 s, Warning 3 s: :2241, 2437, 2728); steps run one
        /// after another, so later Generated steps wait that long for a joiner that entered during an extraction.
        /// </summary>
        private const float InFlightCap = 15f;
        private const float InFlightCapHalloween = 30f;

        // Review #1: steps run one after another, so a long wait here holds back every later Generated step. While the
        // joiner is behind the loading hold, spend at most what is left of it; once it plays, 3 s. The cap-expiry path
        // below is the existing one (a point still in flight is left to its own live transitions).
        private static float Budget(JoinEntry e, float cap)
        {
            float left = HostHold.Holding(e) ? HostHold.Remaining(e) - 1f : 3f;
            return Mathf.Clamp(left, 3f, cap);
        }

        private sealed class Ctx
        {
            internal bool ReplayedDone;
            internal bool ActiveSent;
            internal readonly List<object> Tokens = new List<object>();
        }

        // Item 8: there may be a used point to pre-roll behind the joiner's loading screen. Asked when P6 would go out.
        private static bool PrerollMayRun()
        {
            if (!Net.IsHost || SemiFunc.RunIsShop() || SemiFunc.GameEventIsHalloween() || !ExtractionWithhold.Patched) return false;
            var rd = RoundDirector.instance;
            if (rd == null) return false;
            foreach (var go in rd.extractionPointList)
            {
                var p = go != null ? go.GetComponent<ExtractionPoint>() : null;
                if (p == null) continue;
                var s = p.currentState;
                if (s == ExtractionPoint.State.Complete || s == ExtractionPoint.State.TaxReturn || s == ExtractionPoint.State.Extracting) return true;
            }
            return false;
        }

        // [12]: an Active paints the joiner's floors only if it arrived after the joiner's MapHideOnStart
        // (acs/ExtractionPoint.cs:629-652, 1736-1751); one before that left mapInactive shown. Re-send it then, but
        // only in Active or Success: re-entering Active clears the joiner's taxReturn (:1735), which Surplus already
        // set, and its Complete would then count twice. (Cancel is followed by a live Active anyway, :2404.) Covers
        // a joiner whose point went Idle -> Success live because the Active came before it entered. An Active in the
        // ~1.2 s after Generated is re-sent too: the joiner hears the activation jingle and shake a second time.
        private static bool NeedsActive(JoinEntry e, ExtractionPoint cur, bool shop, float paintedAfter)
        {
            var cs = cur.currentState;
            float lastActive = WorldExtractionClock.LastActiveAt(cur);
            bool painted = ExtractionWithhold.Seen(e, cur, lastActive) && lastActive >= paintedAfter;
            bool unpainted = !shop && !painted && (cs == ExtractionPoint.State.Active || cs == ExtractionPoint.State.Success);
            // The machine runs locally from Active and follows the host's next StateSetRPC.
            return unpainted || !ExtractionWithhold.Seen(e, cur, WorldExtractionClock.LastStateAt(cur));
        }

        private static bool InProgress(ExtractionPoint.State s, bool shop)
        {
            switch (s)
            {
                case ExtractionPoint.State.Active:
                case ExtractionPoint.State.Success:
                case ExtractionPoint.State.Warning:
                case ExtractionPoint.State.Cancel:
                case ExtractionPoint.State.Extracting:
                case ExtractionPoint.State.Surplus:
                    return true;
                case ExtractionPoint.State.Complete:
                    // The shop point loops Complete -> Active after a second (acs/ExtractionPoint.cs:2864-2868).
                    return shop;
                default:
                    return false;
            }
        }

        // Item 8: the host's point is between two transitions it will make on its own (the tube is moving or the tax
        // return is being paid out, or a cancel is about to go back to Active).
        private static bool InFlight(ExtractionPoint.State s) =>
            s == ExtractionPoint.State.Extracting || s == ExtractionPoint.State.TaxReturn || s == ExtractionPoint.State.Cancel;

        private static IEnumerable<Action> WaitUntil(float realtime)
        {
            while (Time.realtimeSinceStartup < realtime) yield return null;
        }

        // Step 4: the joiner has not been given the current point yet and the host's point is in flight: wait (bounded)
        // until the host finished it (Complete: a used point) or fell back to Active (the in-progress path). The runner
        // aborts on a level change or leave. Under Halloween ExtractionWait can stretch the states before Extracting.
        private static IEnumerable<Action> WaitInFlight(JoinEntry e, RoundDirector rd, bool halloween)
        {
            var cur = rd.extractionPointCurrent;
            if (cur == null || !rd.extractionPointActive || ExtractionWithhold.Released(e, cur) || !InFlight(cur.currentState)) yield break;
            float until = Time.realtimeSinceStartup + Budget(e, halloween ? InFlightCapHalloween : InFlightCap);
            while (cur != null && InFlight(cur.currentState) && Time.realtimeSinceStartup < until) yield return null;
        }

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var rd = RoundDirector.instance;
            if (rd == null) yield break;
            bool shop = SemiFunc.RunIsShop();
            float startedAt = Time.realtimeSinceStartup;
            // [10]: StateSetRPCs go out no earlier than this (the stage itself starts 1 s after Generated).
            float stateSetAfter = startedAt + 1.0f;
            // [12]: host realtime the joiner reached Generated (about G + one-way latency), plus MapHideOnStart's
            // 0.1 s poll and 1 s wait, rounded up. Late is the safe side (one extra Active). The fallback never
            // applies in practice: this stage is queued by that same Generated.
            float generatedAt = WorldExtractionClock.GeneratedAt(e);
            float paintedAfter = (generatedAt >= 0f ? generatedAt : startedAt - 1f) + 1.2f;

            var points = new List<ExtractionPoint>();
            foreach (var go in rd.extractionPointList.ToList())
            {
                var p = go != null ? go.GetComponent<ExtractionPoint>() : null;
                if (p != null) points.Add(p);
            }

            var ctx = new Ctx();
            ExtractionWithhold.Begin(e);
            try
            {
                foreach (var p in points)
                {
                    if (p == null || !p.haulGoalFetched) continue;
                    yield return () => Net.Rpc(p, "HaulGoalSetRPC", e.Player, p.haulGoal);
                }

                var body = !shop && Cfg.ExtractionReplay.Value && ExtractionWithhold.Patched
                    ? Replay(e, rd, points, ctx, stateSetAfter, paintedAfter)
                    : Plain(e, rd, points, ctx, shop, stateSetAfter, paintedAfter);
                foreach (var a in body) yield return a;

                if (!ctx.ActiveSent && !rd.extractionPointActive)
                    yield return () => Net.Rpc(rd, "ExtractionPointsUnlockRPC", e.Player);

                // W17: LightManager turns the level lights off from this flag. Plays a scare sound and a shake once.
                if (rd.allExtractionPointsCompleted && !WorldSync.SeenLive(e, WorldExtractionClock.AllCompletedAt))
                    yield return () => Net.Rpc(rd, "ExtractionCompletedAllRPC", e.Player);
            }
            finally
            {
                // Also on an error or abort: never keep a joiner's live states held back, never keep its screen held.
                ExtractionWithhold.ReleaseAll(e, points);
                ExtractionWithhold.End(e);
                foreach (var t in ctx.Tokens) HostHold.Done(t, 0f);
            }
        }

        // The behaviour without item 8 (switch off, shop, or the StateSet call site not found). Nothing is held back then,
        // so ExtractionWithhold.Seen equals WorldSync.SeenLive; it still guards against a Complete sent twice.
        private static IEnumerable<Action> Plain(JoinEntry e, RoundDirector rd, List<ExtractionPoint> points, Ctx ctx, bool shop,
            float stateSetAfter, float paintedAfter)
        {
            // Complete runs RoundDirector.ExtractionCompleted() (a counter) on the joiner, so never send it to a joiner
            // that already got that transition live. In the shop, Complete runs ThiefPunishment instead: skip.
            // [22]: a point still in TaxReturn is skipped: its Complete is still to come and reaches the joiner live,
            // where it counts once (the joiner's taxReturn is false). Keyed on the Complete transition, not TaxReturn.
            if (!shop)
            {
                foreach (var p in points)
                {
                    if (p == null || p.currentState != ExtractionPoint.State.Complete) continue;
                    if (ExtractionWithhold.Seen(e, p, WorldExtractionClock.CompletedAt(p)) || ExtractionWithhold.CompleteSent(e, p)) continue;
                    // [10]. Realtime and null yields: the runner re-checks the joiner and the level every frame.
                    foreach (var w in WaitUntil(stateSetAfter)) yield return w;
                    if (p == null) continue;
                    ctx.ReplayedDone = true;
                    yield return () =>
                    {
                        ExtractionWithhold.SendComplete(e, p);
                        ExtractionWithhold.Release(e, p);
                    };
                }
            }

            // StateSetRPC only stores stateSetTo; the replayed Complete's StateComplete runs a frame or two later on the
            // joiner and clears RoundDirector.extractionPointActive there (acs/ExtractionPoint.cs:2797). Let it land
            // before the in-progress point is (re)activated. Realtime, because PUN may batch consecutive host frames.
            if (ctx.ReplayedDone)
                foreach (var w in WaitUntil(Time.realtimeSinceStartup + 0.3f)) yield return w;

            // [10]: wait before the activation pair too, so ExtractionPointActivateRPC and StateSetRPC stay together.
            var cur = rd.extractionPointCurrent;
            if (!shop && rd.extractionPointActive && cur != null && InProgress(cur.currentState, shop)
                && NeedsActive(e, cur, shop, paintedAfter))
            {
                foreach (var w in WaitUntil(stateSetAfter)) yield return w;
            }

            cur = rd.extractionPointCurrent;
            if (rd.extractionPointActive && cur != null && InProgress(cur.currentState, shop))
            {
                ctx.ActiveSent = true;
                foreach (var a in ActivateCurrent(e, rd, cur, ctx, shop, stateSetAfter, paintedAfter)) yield return a;
            }
        }

        // Today's activation of the in-progress point: ExtractionPointActivateRPC if the joiner missed it, Active if it
        // needs one ([12]), the surplus if any. Releases the point in its last action. Also item 8's Halloween path.
        private static IEnumerable<Action> ActivateCurrent(JoinEntry e, RoundDirector rd, ExtractionPoint cur, Ctx ctx, bool shop,
            float stateSetAfter, float paintedAfter)
        {
            var curView = cur.GetComponent<Photon.Pun.PhotonView>();
            // ButtonPress() inside this RPC is a no-op on a client (StateSet is master-only); it locks the other points.
            if (curView != null && (ctx.ReplayedDone || !WorldSync.SeenLive(e, WorldExtractionClock.ActivatedAt(cur))))
                yield return () => Net.Rpc(rd, "ExtractionPointActivateRPC", e.Player, curView.ViewID);
            // [12]: see NeedsActive. Re-evaluated after the wait, so a point that moved on to Surplus is not rewound.
            // [10]: the wait above already ran unless the point changed during the 0.3 s gap.
            if (!shop && NeedsActive(e, cur, shop, paintedAfter))
                foreach (var w in WaitUntil(stateSetAfter)) yield return w;
            if (cur == null) yield break;
            bool active = NeedsActive(e, cur, shop, paintedAfter);
            yield return () =>
            {
                if (active) Net.Rpc(cur, StateRpc, e.Player, ExtractionPoint.State.Active);
                if (rd.extractionPointSurplus != 0) Net.Rpc(cur, "ExtractionPointSurplusRPC", e.Player, rd.extractionPointSurplus);
                ExtractionWithhold.Release(e, cur);
            };
        }

        // Item 8 (non-shop, switch on, StateSet patched). Live StateSetRPCs are held back from this joiner until each point is
        // released here, in the same action as its last replay.
        private static IEnumerable<Action> Replay(JoinEntry e, RoundDirector rd, List<ExtractionPoint> points, Ctx ctx,
            float stateSetAfter, float paintedAfter)
        {
            bool halloween = SemiFunc.GameEventIsHalloween();

            // Idle points: the joiner has them Idle from its own generation (currentState starts Idle, :502), so live sends
            // may reach it from here on. So may points whose Complete it already has (seen live or sent).
            yield return () =>
            {
                foreach (var p in points)
                {
                    if (p == null) continue;
                    if (p.currentState == ExtractionPoint.State.Idle
                        || (p.currentState == ExtractionPoint.State.Complete
                            && (ExtractionWithhold.Seen(e, p, WorldExtractionClock.CompletedAt(p)) || ExtractionWithhold.CompleteSent(e, p))))
                        ExtractionWithhold.Release(e, p);
                }
            };

            // Step 4: a point in flight is not replayed mid-flight.
            foreach (var w in WaitInFlight(e, rd, halloween)) yield return w;

            foreach (var a in UsedPoints(e, points, ctx, halloween, stateSetAfter, paintedAfter)) yield return a;

            // StateSetRPC only stores stateSetTo; the replayed Complete's StateComplete runs a frame or two later on the
            // joiner and clears RoundDirector.extractionPointActive there (acs/ExtractionPoint.cs:2797). Let it land
            // before the in-progress point is (re)activated.
            if (ctx.ReplayedDone)
                foreach (var w in WaitUntil(Time.realtimeSinceStartup + 0.3f)) yield return w;

            var cur = rd.extractionPointCurrent;
            if (rd.extractionPointActive && cur != null && InProgress(cur.currentState, false))
            {
                ctx.ActiveSent = true;
                if (halloween)
                {
                    // Step 6: no pre-roll and no flag replay under Halloween: StateSetRPC(Active) drives the tower
                    // (HalloweenActivationSet, :2953-2957) and interrupts Success/Surplus/Warning (:2958-2961, 991-1002).
                    // Today's activation; Halloween props (GimmickSyncProps) rely on its Active.
                    foreach (var w in WaitUntil(Mathf.Max(stateSetAfter, paintedAfter))) yield return w;
                    if (cur != null)
                        foreach (var a in ActivateCurrent(e, rd, cur, ctx, false, stateSetAfter, paintedAfter)) yield return a;
                }
                else if (ExtractionWithhold.Released(e, cur))
                {
                    // Idle at the start of this step and followed live since then: its flag comes from its own Surplus.
                    // Today's activation ([12] repaint in Active/Success only, where the host's flag is false too).
                    foreach (var a in ActivateCurrent(e, rd, cur, ctx, false, stateSetAfter, paintedAfter)) yield return a;
                }
                else
                {
                    foreach (var a in InProgressPoint(e, rd, cur, ctx, stateSetAfter, paintedAfter)) yield return a;
                }
            }

            // The current point may have completed (or reached TaxReturn) while the steps above waited.
            foreach (var w in WaitInFlight(e, rd, halloween)) yield return w;
            foreach (var a in UsedPoints(e, points, ctx, halloween, stateSetAfter, paintedAfter)) yield return a;
        }

        // Step 3: points the host has Complete and the joiner never got Complete for. Behind a proven loading hold (and not
        // under Halloween, where Active drives the tower) Active first, so StateActive hides mapInactive and Complete then
        // swaps active for used (:1736-1751, 2771-2782); the joiner's taxReturn is false either way, so Complete counts once,
        // like today's Complete-only replay. Without a proven hold the joiner would see and hear the Active: Complete only.
        private static IEnumerable<Action> UsedPoints(JoinEntry e, List<ExtractionPoint> points, Ctx ctx, bool halloween,
            float stateSetAfter, float paintedAfter)
        {
            var used = points.Where(p => p != null && p.currentState == ExtractionPoint.State.Complete
                                         && !ExtractionWithhold.Released(e, p)
                                         && !ExtractionWithhold.CompleteSent(e, p)
                                         && !ExtractionWithhold.Seen(e, p, WorldExtractionClock.CompletedAt(p))).ToList();
            if (used.Count == 0) yield break;

            // [10]/[12]: after the joiner's MapHideOnStart, which would hide what Active and Complete show.
            foreach (var w in WaitUntil(Mathf.Max(stateSetAfter, paintedAfter))) yield return w;
            object token = halloween ? null : HostHold.Acquire(e, "extraction floors");
            if (token != null) ctx.Tokens.Add(token);
            while (token != null && HostHold.ProofPending(e)) yield return null;
            bool preroll = token != null && HostHold.Proven(e);

            if (preroll)
            {
                yield return () =>
                {
                    foreach (var p in used)
                        if (p != null) Net.Rpc(p, StateRpc, e.Player, ExtractionPoint.State.Active);
                };
                foreach (var w in WaitUntil(Time.realtimeSinceStartup + PrerollGap)) yield return w;
            }

            yield return () =>
            {
                foreach (var p in used)
                {
                    if (p == null) continue;
                    if (ExtractionWithhold.SendComplete(e, p)) ctx.ReplayedDone = true;
                    ExtractionWithhold.Release(e, p);
                }
            };
            HostHold.Done(token, preroll ? PrerollSettle : 0f);
        }

        // Step 5: the current point in Active/Success/Warning/Surplus/Extracting. StateSetRPC(Active) resets the joiner's
        // taxReturn (:1735); then the host's flag is copied: when it is set, StateSetRPC(Surplus) sets the joiner's from
        // the same test the host made (:2051-2054, extractionPointsCompleted != extractionPoints - 1; the tube-hit test at
        // :2543-2546 includes it too), now on a counter the Completes above made right. Only when at least 1 s is left in
        // the host's state, so the next live transition cannot land in the same joiner dispatch (it would win, :2949-2972).
        // The point is released in the same action, so every later live send follows.
        private static IEnumerable<Action> InProgressPoint(JoinEntry e, RoundDirector rd, ExtractionPoint cur, Ctx ctx,
            float stateSetAfter, float paintedAfter)
        {
            foreach (var w in WaitUntil(Mathf.Max(stateSetAfter, paintedAfter))) yield return w;
            if (cur == null) yield break;
            var curView = cur.GetComponent<Photon.Pun.PhotonView>();
            bool activate = curView != null && (ctx.ReplayedDone || !WorldSync.SeenLive(e, WorldExtractionClock.ActivatedAt(cur)));
            yield return () =>
            {
                // ButtonPress() inside this RPC is a no-op on a client (StateSet is master-only); it locks the other points.
                if (activate) Net.Rpc(rd, "ExtractionPointActivateRPC", e.Player, curView.ViewID);
                Net.Rpc(cur, StateRpc, e.Player, ExtractionPoint.State.Active);
            };
            foreach (var w in WaitUntil(Time.realtimeSinceStartup + PrerollGap)) yield return w;

            float until = Time.realtimeSinceStartup + Budget(e, InFlightCap);
            while (cur != null)
            {
                var s = cur.currentState;
                bool flag = cur.taxReturn;
                bool roomLeft = cur.stateTimer >= 1f;
                Action act = null;
                switch (s)
                {
                    case ExtractionPoint.State.Complete:
                        // Counted on the host in TaxReturn or Complete; the joiner's flag is false from our Active: counts once.
                        act = () =>
                        {
                            if (ExtractionWithhold.SendComplete(e, cur)) ctx.ReplayedDone = true;
                            Finish(e, rd, cur);
                        };
                        break;
                    case ExtractionPoint.State.Extracting:
                        // The tube hit may set the host's flag (:2543-2546): sample after it.
                        if (!cur.tubeHit) break;
                        if (!flag) act = () => Finish(e, rd, cur);
                        else if (roomLeft) act = () => { Net.Rpc(cur, StateRpc, e.Player, ExtractionPoint.State.Surplus); Finish(e, rd, cur); };
                        break;
                    case ExtractionPoint.State.Active:
                    case ExtractionPoint.State.Success:
                        // Active clears the host's flag and Success never sets it: equal to the joiner's.
                        if (!flag) act = () => Finish(e, rd, cur);
                        break;
                    case ExtractionPoint.State.Surplus:
                    case ExtractionPoint.State.Warning:
                        if (!flag) act = () => Finish(e, rd, cur);
                        else if (roomLeft) act = () => { Net.Rpc(cur, StateRpc, e.Player, ExtractionPoint.State.Surplus); Finish(e, rd, cur); };
                        break;
                    case ExtractionPoint.State.Idle:
                        act = () => Finish(e, rd, cur);
                        break;
                    // TaxReturn (Complete follows), Cancel (Active follows): wait.
                }
                if (act != null)
                {
                    yield return act;
                    yield break;
                }
                if (Time.realtimeSinceStartup >= until)
                {
                    Log.Info($"extraction: {cur.name} stayed in {s} for {e.Name}; released without its tax flag");
                    yield return () => Finish(e, rd, cur);
                    yield break;
                }
                yield return null;
            }
        }

        // Last action for the in-progress point: the host's surplus, 0 included (a client never runs SpawnTaxReturn's
        // local zeroing, :2186), then live again.
        private static void Finish(JoinEntry e, RoundDirector rd, ExtractionPoint cur)
        {
            if (rd != null && cur != null) Net.Rpc(cur, "ExtractionPointSurplusRPC", e.Player, rd.extractionPointSurplus);
            ExtractionWithhold.Release(e, cur);
        }
    }
}
