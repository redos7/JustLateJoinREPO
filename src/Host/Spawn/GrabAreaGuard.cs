using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // A player who leaves the room while holding something can stay in that object's playerGrabbing list on the master.
    // PhysGrabObject sets `grabbed` from the list and prunes destroyed grabbers itself (acs/PhysGrabObject.cs:1047-1074,
    // :1939-1953), but StaticGrabObject only prunes while the LOCAL player's `grabbed` flag is set
    // (acs/StaticGrabObject.cs:37-47), and its only other removal is the owner's own GrabEndedRPC (:157-172). The
    // grabber's physGrabPoint sits under the player root (acs/PhysGrabber.cs:922) and is destroyed with the leaver, so
    // every frame until the level ends the master throws at item.physGrabPoint.position in
    //  - PhysGrabObjectGrabArea.Update (acs/PhysGrabObjectGrabArea.cs:122-124; cart handles, vehicle seats, the museum
    //    money head, instruments): 70 894 NullReferenceExceptions in one Museum level, field log of 2026-11-12, starting
    //    the frame a player left; the object's grab-area events are dead from then on;
    //  - StaticGrabObject.Update (acs/StaticGrabObject.cs:50-54; every avatar's health grab, PlayerBattery, TVs), where
    //    PlayerHealthGrab.Update also keeps healing from the departed player (acs/PlayerHealthGrab.cs:72-104).
    // Late joining makes players come and go mid-level far more often, so prune first, in both places (Update order
    // between the two components is not defined). Only removes entries whose grabber or grab point is destroyed; a normal
    // game never has one. Local, no network traffic.
    internal static class DeadGrabbers
    {
        internal static void Prune(List<PhysGrabber> list, Object where)
        {
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var g = list[i];
                if (g && g.physGrabPoint) continue;
                list.RemoveAt(i);
                Log.Info($"removed a departed player's grab from {(where ? where.name : "an object")}");
            }
        }
    }

    [HarmonyPatch(typeof(PhysGrabObjectGrabArea), "Update")]
    internal static class GrabAreaGuard
    {
        [HarmonyPrefix]
        private static void Prefix(PhysGrabObjectGrabArea __instance)
        {
            try
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer()) return; // the original returns here too
                DeadGrabbers.Prune(__instance.physGrabObject
                    ? __instance.physGrabObject.playerGrabbing
                    : (__instance.staticGrabObject ? __instance.staticGrabObject.playerGrabbing : null), __instance);
            }
            catch (System.Exception e) { Log.Debug("grab area guard failed: " + e.GetBaseException().Message); }
        }
    }

    [HarmonyPatch(typeof(StaticGrabObject), "Update")]
    internal static class StaticGrabGuard
    {
        [HarmonyPrefix]
        private static void Prefix(StaticGrabObject __instance)
        {
            try
            {
                if (!SemiFunc.IsMasterClientOrSingleplayer()) return; // only the master keeps the list (:124-134)
                if (__instance.playerGrabbing.Count > 0) DeadGrabbers.Prune(__instance.playerGrabbing, __instance);
            }
            catch (System.Exception e) { Log.Debug("static grab guard failed: " + e.GetBaseException().Message); }
        }
    }
}
