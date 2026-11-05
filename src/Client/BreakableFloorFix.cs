using System;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Client
{
    // [1]/[14] (client side of WorldGimmickStep): StateSetRPC runs StateBreak at once, without the Generated check of
    // Update/FixedUpdate (acs/BreakableFloor.cs:70-84, 347-356). A Break that reaches us while our level is still loading
    // throws at mapFloor.MapObject.Hide (the map is not built yet) before the collision, trigger and visuals change, and a
    // Broken landing before Generated then leaves the floor intact for good. Here such a Break or Broken only queues the
    // break, which Update runs once Generated (the map is ready by then). A Break for a floor whose trigger is already
    // gone (the host's catch-up replay of a break we applied) is dropped: StateBreak would throw on the destroyed trigger.
    // The master never sends a floor Break twice, so this only acts on a late joiner's catch-up.
    [ClientFix]
    [HarmonyPatch(typeof(BreakableFloor), "StateSetRPC")]
    internal static class BreakableFloorLateBreak
    {
        [HarmonyPrefix]
        private static bool Prefix(BreakableFloor __instance, BreakableFloor.State _state, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (__instance == null || PhotonNetwork.IsMasterClient || !ClientState.MaybeLate) return true;
                if (_state != BreakableFloor.State.Break && _state != BreakableFloor.State.Broken) return true;
                if (!SemiFunc.MasterOnlyRPC(_info)) return true;
                if (__instance.breakableFloorTrigger == null)
                {
                    if (_state != BreakableFloor.State.Break) return true;
                    Log.Debug($"client: dropped a repeated Break for {__instance.name}");
                    return false;
                }
                var lg = LevelGenerator.Instance;
                if (lg == null || lg.Generated) return true;
                __instance.stateCurrent = BreakableFloor.State.Break;
                __instance.stateImpulse = true;
                __instance.stateTimer = 0f;
                Log.Debug($"client: {__instance.name} breaks once our level is generated");
                return false;
            }
            catch (Exception e)
            {
                Log.Debug("client: breakable floor fix failed: " + e.Message);
                return true;
            }
        }
    }
}
