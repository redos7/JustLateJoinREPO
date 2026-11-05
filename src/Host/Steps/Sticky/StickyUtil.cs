using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    internal static class StickyUtil
    {
        // Host realtime at which a non-idempotent RPC was broadcast for an object, this level only.
        private static readonly Dictionary<(int, string), float> Broadcast = new Dictionary<(int, string), float>();

        static StickyUtil()
        {
            JoinTracker.NewLevel += Broadcast.Clear;
        }

        internal static T[] All<T>() where T : Object =>
            Object.FindObjectsByType<T>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

        // Despawned enemies too (EnemyParent.DespawnRPC only hides EnableObject); PUN still delivers RPCs to them.
        internal static T[] AllIncludingInactive<T>() where T : Object =>
            Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        internal static bool Live(Component c) => c != null && c.gameObject.activeInHierarchy;

        // Despawned enemies keep their components; only spawned ones are worth replaying.
        internal static bool EnemyLive(Component c)
        {
            if (!Live(c)) return false;
            var ep = c.GetComponentInParent<EnemyParent>();
            return ep == null || ep.Spawned;
        }

        internal static void MarkBroadcast(Component c, string key)
        {
            if (c != null) Broadcast[(c.GetInstanceID(), key)] = Time.realtimeSinceStartup;
        }

        // A host broadcast that already reached the joiner live (see JoinTracker.LiveSince).
        internal static bool SeenLive(JoinEntry e, Component c, string key) =>
            c != null && Broadcast.TryGetValue((c.GetInstanceID(), key), out var t) && JoinTracker.SeenLive(e, t);
    }

    // X7: UsedRPC destroys the joiner's ItemEquippable and plays effects, so it must not be replayed to a joiner that got it live.
    [HarmonyPatch(typeof(ItemHealthPack), "UsedRPC")]
    internal static class StickyHealthPackUsedRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ItemHealthPack __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, "used");
        }
    }

    // X27: TransformSmallToBigRPC also fires the transform animation trigger; do not replay it to a joiner that got it live.
    [HarmonyPatch(typeof(EnemyElsa), "TransformSmallToBigRPC")]
    internal static class StickyElsaBigRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(EnemyElsa __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, "big");
        }
    }

    // Audit [33]: SetHeadRPC Destroys the other heads; a Banger set up after the join already reached the joiner live.
    [HarmonyPatch(typeof(EnemyBang), nameof(EnemyBang.SetHeadRPC))]
    internal static class StickyBangHeadRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(EnemyBang __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, "head");
        }
    }
}
