using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LateJoin.Host.Steps
{
    internal static class WorldSync
    {
        internal static T[] All<T>() where T : Object
        {
            try { return Object.FindObjectsByType<T>(FindObjectsSortMode.None); }
            catch (Exception ex) { Log.Debug($"find {typeof(T).Name} failed: {ex.Message}"); return Array.Empty<T>(); }
        }

        // yield cannot sit in a try with a catch, so each per-object message is built through this.
        internal static Action Try(string what, Func<Action> build)
        {
            try { return build(); }
            catch (Exception ex) { Log.Debug($"catch-up {what}: {ex.GetBaseException().Message}"); return null; }
        }

        // A host-side event at time t that already reached the joiner live; replaying a non-idempotent RPC for it
        // would apply it twice (R10). One rule for every step: JoinTracker.LiveSince.
        internal static bool SeenLive(JoinEntry e, float t) => JoinTracker.SeenLive(e, t);

        internal static bool SeenLive(JoinEntry e, Object o, string kind) => SeenLive(e, WorldClock.At(o, kind));
    }

    // When the host itself last ran a given RPC on an object (RpcTarget.All executes locally on the host too).
    internal static class WorldClock
    {
        private static readonly Dictionary<(int, string), float> Times = new Dictionary<(int, string), float>();

        static WorldClock()
        {
            JoinTracker.NewLevel += () => Times.Clear();
        }

        internal static void Mark(Object o, string kind)
        {
            if (Net.IsHost && o != null) Times[(o.GetInstanceID(), kind)] = Time.realtimeSinceStartup;
        }

        internal static float At(Object o, string kind) => o != null && Times.TryGetValue((o.GetInstanceID(), kind), out var t) ? t : -1f;
    }

    [HarmonyPatch(typeof(ValuableObject), "DiscoverRPC")]
    internal static class WorldValuableDiscoverClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ValuableObject __instance) => WorldClock.Mark(__instance, "discover");
    }

    [HarmonyPatch(typeof(ValuableDiscoverCustom), "DiscoverRPC")]
    internal static class WorldValuableDiscoverCustomClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ValuableDiscoverCustom __instance) => WorldClock.Mark(__instance, "discover");
    }

    [HarmonyPatch(typeof(BreakableFloor), "StateSetRPC")]
    internal static class WorldBreakableFloorClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(BreakableFloor __instance, BreakableFloor.State _state)
        {
            if (_state == BreakableFloor.State.Break) WorldClock.Mark(__instance, "break");
        }
    }

    // Extraction transitions, kept per point.
    internal static class WorldExtractionClock
    {
        private static readonly Dictionary<ExtractionPoint, float> LastState = new Dictionary<ExtractionPoint, float>();
        // [22]: the transition into Complete itself, not TaxReturn: a joiner that gets Complete live counts the point there.
        private static readonly Dictionary<ExtractionPoint, float> Completed = new Dictionary<ExtractionPoint, float>();
        // [12]: the last entry into Active, the only transition that paints a point's map floors on the way in.
        private static readonly Dictionary<ExtractionPoint, float> LastActive = new Dictionary<ExtractionPoint, float>();
        private static readonly Dictionary<ExtractionPoint, float> Activated = new Dictionary<ExtractionPoint, float>();
        // [12]: host realtime each joiner reached Generated in this level. Not PhaseAt: Joined overwrites that.
        private static readonly Dictionary<int, float> Generated = new Dictionary<int, float>();
        internal static float AllCompletedAt = -1f;

        static WorldExtractionClock()
        {
            JoinTracker.NewLevel += Clear;
            JoinTracker.PhaseReached += e =>
            {
                if (e != null && e.Phase == JoinPhase.Generated) Generated[e.Actor] = e.PhaseAt;
            };
        }

        // Runs the static constructor. WorldExtractionStep calls it when CatchUpRunner builds the steps, before any join.
        internal static void Init() { }

        private static void Clear()
        {
            LastState.Clear();
            Completed.Clear();
            LastActive.Clear();
            Activated.Clear();
            Generated.Clear();
            AllCompletedAt = -1f;
        }

        internal static float Get(Dictionary<ExtractionPoint, float> d, ExtractionPoint p) => p != null && d.TryGetValue(p, out var t) ? t : -1f;
        internal static float LastStateAt(ExtractionPoint p) => Get(LastState, p);
        internal static float CompletedAt(ExtractionPoint p) => Get(Completed, p);
        internal static float LastActiveAt(ExtractionPoint p) => Get(LastActive, p);
        internal static float ActivatedAt(ExtractionPoint p) => Get(Activated, p);
        internal static float GeneratedAt(JoinEntry e) => e != null && Generated.TryGetValue(e.Actor, out var t) ? t : -1f;

        internal static void OnState(ExtractionPoint p, ExtractionPoint.State s)
        {
            float now = Time.realtimeSinceStartup;
            LastState[p] = now;
            if (s == ExtractionPoint.State.Complete && !Completed.ContainsKey(p)) Completed[p] = now;
            if (s == ExtractionPoint.State.Active) LastActive[p] = now;
        }

        internal static void OnActivated(ExtractionPoint p)
        {
            if (p != null) Activated[p] = Time.realtimeSinceStartup;
        }
    }

    [HarmonyPatch(typeof(ExtractionPoint), nameof(ExtractionPoint.StateSetRPC))]
    internal static class WorldExtractionStateClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ExtractionPoint __instance, ExtractionPoint.State state)
        {
            if (Net.IsHost && __instance != null) WorldExtractionClock.OnState(__instance, state);
        }
    }

    [HarmonyPatch(typeof(RoundDirector), nameof(RoundDirector.ExtractionPointActivateRPC))]
    internal static class WorldExtractionActivateClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(RoundDirector __instance)
        {
            if (Net.IsHost && __instance != null) WorldExtractionClock.OnActivated(__instance.extractionPointCurrent);
        }
    }

    [HarmonyPatch(typeof(RoundDirector), "ExtractionCompletedAllRPC")]
    internal static class WorldExtractionAllDoneClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix()
        {
            if (Net.IsHost && WorldExtractionClock.AllCompletedAt < 0f) WorldExtractionClock.AllCompletedAt = Time.realtimeSinceStartup;
        }
    }

    // W24: the host's own LinkWalkiesRPC (RpcTarget.All runs locally too) tells us each box's pair and material.
    internal static class WorldWalkieLinks
    {
        internal struct Link
        {
            internal ItemWalkieBox Box;
            internal int A, B, Mat;
        }

        internal static readonly List<Link> Links = new List<Link>();

        static WorldWalkieLinks()
        {
            JoinTracker.NewLevel += () => Links.Clear();
        }
    }

    [HarmonyPatch(typeof(ItemWalkieBox), "LinkWalkiesRPC")]
    internal static class WorldWalkieLinkRecorderPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ItemWalkieBox __instance, int walkie1ViewID, int walkie2ViewID, int matIndex)
        {
            if (!Net.IsHost || __instance == null) return;
            WorldWalkieLinks.Links.RemoveAll(l => l.Box == null || l.A == walkie1ViewID || l.B == walkie2ViewID);
            WorldWalkieLinks.Links.Add(new WorldWalkieLinks.Link { Box = __instance, A = walkie1ViewID, B = walkie2ViewID, Mat = matIndex });
        }
    }
}
