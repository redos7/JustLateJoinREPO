using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine.Events;

namespace LateJoin.Host.Steps
{
    // Audit [5]: which items may get ToggleItemRPC(true) replayed. The receiver has no sender check, sets the flag,
    // invokes onToggle, plays the device-on sound (playSound items) and raises toggleImpulse for 0.2 s.
    // Replayed (the client side only polls toggleState, or reads it behind a master gate):
    //  ItemOrb: local Off->Appearing state machine and the orb's local-player effect (heal, zero-gravity, feather...).
    //  ItemGun, ItemCartCannonMain, ItemDrone, ItemWalkieTalkie, ItemLeafBlower: edge checks are master-only; this
    //    only fixes the joiner's first press, which would otherwise repeat the host's value and be lost.
    //  ItemTracker: display only; skipped with an empty battery, where every client turns it off itself after 2 s.
    //  ItemStaffTorque/Void/ZeroGravity: local edge check (prevToggleState is private to each client), so the joiner
    //    shows one local deny/cast flash at the next grab. Visual only; the press is no longer lost.
    //  ItemMine, ItemLadder: toggleState is only read behind a master gate and the prefabs have no onToggle listener; this
    //    only fixes the joiner's first press (the disarm press of an armed mine). A mine plays one device-on sound.
    // Never: ItemUpgrade (onToggle -> PlayerUpgrade spends the upgrade locally), ItemGrenade, ItemHealthPack, and anything
    // else not listed above.
    internal static class ItemToggleReplay
    {
        private static readonly Type[] Polled =
        {
            typeof(ItemOrb), typeof(ItemGun), typeof(ItemCartCannonMain), typeof(ItemDrone), typeof(ItemWalkieTalkie),
            typeof(ItemLeafBlower), typeof(ItemTracker), typeof(ItemStaffTorque), typeof(ItemStaffVoid), typeof(ItemStaffZeroGravity),
            typeof(ItemMine), typeof(ItemLadder),
        };

        private static readonly Type[] Never =
        {
            typeof(ItemUpgrade), typeof(ItemGrenade), typeof(ItemHealthPack),
        };

        // Inspector-wired onToggle targets checked in the decompile: all return early unless master.
        private static readonly HashSet<(Type, string)> SafeListeners = new HashSet<(Type, string)>
        {
            (typeof(ItemDrone), nameof(ItemDrone.ButtonToggle)),
            (typeof(ItemDrone), nameof(ItemDrone.DeactivateDrone)),
            (typeof(ItemDrone), nameof(ItemDrone.RejectFromCube)),
            (typeof(ItemOrb), nameof(ItemOrb.RejectFromCube)),
            (typeof(ItemGun), nameof(ItemGun.Misfire)),
            (typeof(ItemLeafBlower), nameof(ItemLeafBlower.OnEnemyHit)),
        };

        internal static bool Allowed(ItemToggle t)
        {
            if (t == null) return false;
            bool polled = false;
            foreach (var ty in Polled) if (t.GetComponent(ty) != null) { polled = true; break; }
            if (!polled) return false;
            foreach (var ty in Never) if (t.GetComponent(ty) != null) return false;
            if (t.GetComponent<ItemTracker>() != null)
            {
                var b = t.GetComponent<ItemBattery>();
                if (b != null && b.batteryLifeInt == 0) return false;
            }
            return ListenersSafe(t);
        }

        // Prefab wiring is not visible in the decompile, so read it on the host: any listener outside the list = skip.
        private static bool ListenersSafe(ItemToggle t)
        {
            var ev = t.onToggle;
            if (ev == null) return true;
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                if (ev.GetPersistentListenerState(i) == UnityEventCallState.Off) continue;
                var target = ev.GetPersistentTarget(i);
                if (target == null) continue; // invalid calls are never invoked
                var method = ev.GetPersistentMethodName(i);
                bool ok = false;
                foreach (var (ty, m) in SafeListeners)
                    if (ty.IsInstanceOfType(target) && m == method) { ok = true; break; }
                if (!ok)
                {
                    Log.Debug($"toggle replay skipped for {t.name}: onToggle -> {target.GetType().Name}.{method}");
                    return false;
                }
            }
            return true;
        }
    }

    // Audit [5]: a toggle the host ran after the joiner went live already reached it; do not replay that one.
    [HarmonyPatch(typeof(ItemToggle), "ToggleItemRPC")]
    internal static class ItemToggleRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ItemToggle __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, "toggle");
        }
    }
}
