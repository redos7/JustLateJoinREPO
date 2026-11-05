using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Client
{
    // [11] / [12] / [25] / [34] / [22]: a late joiner's extraction points skip the transitions the others saw, so
    // their map floors and their taxReturn flag come out wrong. Only ExtractionPoint.StateActive/StateComplete and
    // MapHideOnStart touch the floors (acs/ExtractionPoint.cs:629-652, 1736-1751, 2771-2782). Everything here is gated on
    // ClientState.MaybeLate, so the host and normal clients run vanilla.
    internal static class ExtractionMapFloors
    {
        // Points that entered TaxReturn / Complete on this machine in this level.
        private static readonly HashSet<ExtractionPoint> TaxReturned = new HashSet<ExtractionPoint>();
        private static readonly HashSet<ExtractionPoint> Completed = new HashSet<ExtractionPoint>();
        private static readonly HashSet<ExtractionPoint> Deferred = new HashSet<ExtractionPoint>();
        private static readonly Dictionary<ExtractionPoint, ExtractionPoint.State> SeenState = new Dictionary<ExtractionPoint, ExtractionPoint.State>();

        static ExtractionMapFloors()
        {
            JoinTracker.NewLevel += () =>
            {
                TaxReturned.Clear();
                Completed.Clear();
                Deferred.Clear();
                SeenState.Clear();
            };
        }

        /// <summary>
        /// Re-applies the floors whenever the point's state changes. A joiner can jump from Idle straight into any
        /// state (Success, TaxReturn, ...) when the Active before it was sent before the join.
        /// </summary>
        internal static void OnUpdate(ExtractionPoint p)
        {
            var s = p.currentState;
            if (SeenState.TryGetValue(p, out var last) && last == s) return;
            SeenState[p] = s;
            Reapply(p);
        }

        internal static bool Active => ClientState.MaybeLate;

        /// <summary>Sets the point's floors to what the host shows for its current state. Idle keeps the vanilla look.</summary>
        internal static void Reapply(ExtractionPoint p)
        {
            if (p == null || p.isShop) return;
            switch (p.currentState)
            {
                // TaxReturn too: on the host the active floor stays until Complete.
                case ExtractionPoint.State.Active:
                case ExtractionPoint.State.Success:
                case ExtractionPoint.State.Warning:
                case ExtractionPoint.State.Cancel:
                case ExtractionPoint.State.Extracting:
                case ExtractionPoint.State.Surplus:
                case ExtractionPoint.State.TaxReturn:
                    Set(p.mapInactive, false);
                    Set(p.mapUsed, false);
                    Set(p.mapActive, true);
                    break;
                case ExtractionPoint.State.Complete:
                    Set(p.mapInactive, false);
                    Set(p.mapActive, false);
                    Set(p.mapUsed, true);
                    break;
            }
        }

        private static void Set(DirtFinderMapFloor[] floors, bool show)
        {
            if (floors == null) return;
            foreach (var f in floors)
            {
                if (f == null || !f.MapObject) continue;
                if (show) f.MapObject.Show();
                else f.MapObject.Hide();
            }
        }

        // [34]: the joiner's map floors get their MapObject only during its map generation (acs/Map.cs:652-666).
        internal static bool MapPending(ExtractionPoint p)
        {
            var lg = LevelGenerator.Instance;
            if (lg == null || lg.Generated) return false; // from here on, vanilla behaviour
            return Missing(p.mapActive) || Missing(p.mapUsed);
        }

        private static bool Missing(DirtFinderMapFloor[] floors)
        {
            if (floors == null) return false;
            foreach (var f in floors)
            {
                if (f != null && !f.MapObject) return true;
            }
            return false;
        }

        internal static void OnTaxReturnStart(ExtractionPoint p) => TaxReturned.Add(p);

        /// <summary>
        /// [22]: the host's taxReturn at Complete is exactly "came through TaxReturn" (acs/ExtractionPoint.cs:2617-2624),
        /// and that state already counted the point. The joiner's own flag comes from Surplus/tube checks against its
        /// counter, which is behind while it catches up. A repeated Complete must never count again either.
        /// </summary>
        internal static void OnCompleteStart(ExtractionPoint p)
        {
            p.taxReturn = TaxReturned.Contains(p) || Completed.Contains(p);
            Completed.Add(p);
        }

        internal static bool FirstDefer(ExtractionPoint p) => Deferred.Add(p);
    }

    // [10] / [12] / [25]: MapHideOnStart hides the active and used floors at Generated + 1 s, also after a state that
    // was set before it (a live transition during the load, or our replay winning the race). Re-apply after it.
    [ClientFix]
    [HarmonyPatch(typeof(ExtractionPoint), "MapHideOnStart")]
    internal static class ExtractionMapHideReapply
    {
        [HarmonyPostfix]
        private static void Postfix(ExtractionPoint __instance, ref IEnumerator __result)
        {
            try
            {
                if (__result == null || __instance == null || Net.IsHost || !ExtractionMapFloors.Active) return;
                __result = Wrap(__result, __instance);
            }
            catch (Exception e) { Log.Debug("client: extraction map hide wrap failed: " + e.Message); }
        }

        private static IEnumerator Wrap(IEnumerator original, ExtractionPoint p)
        {
            while (true)
            {
                object step;
                try
                {
                    if (!original.MoveNext()) break;
                    step = original.Current;
                }
                catch (Exception e)
                {
                    Log.Debug("client: extraction MapHideOnStart failed: " + e.GetBaseException().Message);
                    break;
                }
                yield return step;
            }
            try
            {
                if (p != null && ExtractionMapFloors.Active) ExtractionMapFloors.Reapply(p);
            }
            catch (Exception e) { Log.Debug("client: extraction floor re-apply failed: " + e.Message); }
        }
    }

    // [12] / [25]: a transition the joiner gets without the Active before it (or before its map existed).
    [ClientFix]
    [HarmonyPatch(typeof(ExtractionPoint), "Update")]
    internal static class ExtractionStateReapply
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ExtractionPoint __instance)
        {
            if (__instance == null || !ExtractionMapFloors.Active || __instance.isShop) return;
            ExtractionMapFloors.OnUpdate(__instance);
        }
    }

    // [34]: hold StateComplete while the map floors have no MapObject yet (it dereferences them without a check,
    // acs/ExtractionPoint.cs:2773-2782, and throws every frame). stateStart stays set, so it runs in full later.
    // [22]: set taxReturn from what this machine saw. [11]: Complete never hides mapInactive; re-apply after it.
    [ClientFix]
    [HarmonyPatch(typeof(ExtractionPoint), "StateComplete")]
    internal static class ExtractionCompleteFix
    {
        [HarmonyPrefix]
        private static bool Prefix(ExtractionPoint __instance, bool __runOriginal, out bool __state)
        {
            __state = false;
            if (!__runOriginal) return false;
            try
            {
                if (__instance == null || !ExtractionMapFloors.Active) return true;
                if (__instance.currentState != ExtractionPoint.State.Complete || !__instance.stateStart || __instance.isShop) return true;
                if (ExtractionMapFloors.MapPending(__instance))
                {
                    if (ExtractionMapFloors.FirstDefer(__instance)) Log.Debug($"client: {__instance.name} Complete waits for the map floors");
                    return false;
                }
                ExtractionMapFloors.OnCompleteStart(__instance);
                __state = true;
            }
            catch (Exception e) { Log.Debug("client: extraction Complete check failed: " + e.Message); }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(ExtractionPoint __instance, bool __state)
        {
            if (__state && __instance != null && !__instance.stateStart) ExtractionMapFloors.Reapply(__instance);
        }
    }

    [ClientFix]
    [HarmonyPatch(typeof(ExtractionPoint), "StateTaxReturn")]
    internal static class ExtractionTaxReturnSeen
    {
        [HarmonyPrefix]
        private static void Prefix(ExtractionPoint __instance, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null || !ExtractionMapFloors.Active) return;
                if (__instance.currentState == ExtractionPoint.State.TaxReturn && __instance.stateStart && !__instance.isShop)
                    ExtractionMapFloors.OnTaxReturnStart(__instance);
            }
            catch (Exception e) { Log.Debug("client: extraction TaxReturn check failed: " + e.Message); }
        }
    }
}
