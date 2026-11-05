using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Cache;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Host-side records for the valuable and item catch-up (ValuableItemSyncSteps) and the host fixes that need no catch-up.
    internal static class ValuableItemSync
    {
        // Gap [7]: host -> modded joiner list of vehicles at their last destruction stage (Client/ValuableJoinerFixes).
        // Integrator: no named ModChannel.Kind exists for it yet; 75 is reserved here (the 750-769 step range).
        internal const ModChannel.Kind WreckedVehicles = ModChannel.Kind.WreckedVehicles;

        // StickyUtil.MarkBroadcast keys.
        internal const string BlenderState = "blender:state";
        internal const string JackhammerActive = "jackhammer:active";
        internal const string InstrumentAttach = "instrument:attach";
        internal const string RockLaunch = "rock:launch";
        internal const string CrystalAffect = "zerograv:crystal";
        internal const string ScaleState = "scale:state";
        internal const string BoxMessage = "box:message";

        internal static string PlayerAffect(int avatarViewId) => "zerograv:" + avatarViewId;

        // Gap [38]: the last UpdateWeightRPC the host ran per scale (the weight is never stored by the game).
        private static readonly Dictionary<int, (float value, int unit)> Weights = new Dictionary<int, (float, int)>();
        // Gaps [8]/[16]: views whose stale room-cache copy was already handled in this level.
        private static readonly HashSet<int> Cleaned = new HashSet<int>();
        // Item 13: host realtime of the last SetStateRPC each blender ran (every host send is RpcTarget.All).
        private static readonly Dictionary<int, float> BlenderSet = new Dictionary<int, float>();

        static ValuableItemSync()
        {
            JoinTracker.NewLevel += () =>
            {
                Weights.Clear();
                Cleaned.Clear();
                BlenderSet.Clear();
            };
        }

        internal static void MarkBlenderSet(BlenderValuable b)
        {
            if (b != null) BlenderSet[b.GetInstanceID()] = Time.realtimeSinceStartup;
        }

        /// <summary>Host realtime of the blender's last broadcast state in this level; -1 when none.</summary>
        internal static float BlenderSetAt(BlenderValuable b) =>
            b != null && BlenderSet.TryGetValue(b.GetInstanceID(), out var t) ? t : -1f;

        internal static void SetWeight(ValuableScale s, float value, int unit)
        {
            if (s != null) Weights[s.GetInstanceID()] = (value, unit);
        }

        internal static bool TryWeight(ValuableScale s, out (float value, int unit) w)
        {
            w = default;
            return s != null && Weights.TryGetValue(s.GetInstanceID(), out w);
        }

        // Same test as ItemVehicle.GrabSeat (acs/ItemVehicle.cs:5459): the last stage refuses seats.
        internal static bool Wrecked(ItemVehicle v) =>
            v != null && v.destructionStates != null && v.destructionStates.Length != 0
            && v.currentDestructionStateIndex == v.destructionStates.Length - 1;

        // Gaps [8]/[16]: a networked object the master removed with Object.Destroy (no PhotonNetwork.Destroy) stays in the
        // room cache, so every later joiner instantiates a stale copy from the cached 202. ChildDestroyLog.OnHostDestroy does
        // what PhotonNetwork.Destroy would for the master: a runtime root leaves the room cache (no event reaches anyone in
        // the room); any other view is recorded and destroyed on later joiners by the W4 replay (DestroyPhysGrabObjectRPC,
        // a plain Object.Destroy). No explosion is replayed, and nothing is sent to players already in the room.
        internal static void ForgetDestroyed(PhotonView pv, string what)
        {
            if (!Net.IsHost || pv == null || pv.ViewID == 0 || !Cleaned.Add(pv.ViewID)) return;
            // The W4 replay calls DestroyPhysGrabObjectRPC, which only PhysGrabObject has on this view.
            if (pv.GetComponent<PhysGrabObject>() == null) return;
            ChildDestroyLog.OnHostDestroy(pv, new PhotonMessageInfo(PhotonNetwork.LocalPlayer, PhotonNetwork.ServerTimestamp, pv));
            Log.Debug($"{what}: {pv.name} ({pv.ViewID}) will not reach later joiners");
        }
    }

    // Gap [8]: ExplodeRPC Object.Destroys the stick (acs/ValuableDesertExplosiveTowerDynamite.cs:50-57). The sticks are
    // InstantiateRoomObject roots (acs/ValuableDesertExplosiveTower.cs:269), so the cached 202 brings back a burning stick
    // that never explodes on every later joiner. Only the master's ExplodeRPC destroys (MasterOnlyRPC).
    [HarmonyPatch(typeof(ValuableDesertExplosiveTowerDynamite), "ExplodeRPC")]
    internal static class ValuableItemDynamiteForget
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableDesertExplosiveTowerDynamite __instance, PhotonMessageInfo _info)
        {
            if (!Net.IsHost || __instance == null) return;
            if (_info.Sender == null || _info.Sender != PhotonNetwork.MasterClient) return;
            ValuableItemSync.ForgetDestroyed(__instance.GetComponentInParent<PhotonView>(), "[8] exploded dynamite");
        }
    }

    // Gap [16]: Explode() Object.Destroys the egg in the same call (acs/ValuableEgg.cs:196-201). The network destroy in
    // PhysGrabObject.Update (:2046-2048) only runs if it gets there first and nobody holds the egg. Not
    // DestroyPhysGrabObject here: its destroy could reach clients before their own Explode, skipping their explosion.
    [HarmonyPatch(typeof(ValuableEgg), nameof(ValuableEgg.Explode))]
    internal static class ValuableItemEggForget
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableEgg __instance)
        {
            if (!Net.IsHost || __instance == null) return;
            ValuableItemSync.ForgetDestroyed(__instance.GetComponent<PhotonView>(), "[16] exploded egg");
        }
    }

    // Gap [7]: the host's RequestSeatRPC (acs/ItemVehicle.cs:5678) does not check the last destruction stage, which a
    // vanilla client's GrabSeat refuses (:5459). A late joiner never got that stage (it is replayed one below, as it
    // explodes), so it could mount a wreck. Only late joiners of this level are refused: anyone else's request (even one
    // sent while the last stage was still in flight) runs as in vanilla, so normal games are unchanged.
    [HarmonyPatch(typeof(ItemVehicle), "RequestSeatRPC")]
    internal static class ValuableItemWreckSeatGuard
    {
        [HarmonyPrefix]
        private static bool Prefix(ItemVehicle __instance, int _seatIndex, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (!Net.IsHost || !ValuableItemSync.Wrecked(__instance) || !LateSender(_info.Sender)) return true;
                Log.Debug($"[7] refused a seat request for the wrecked {__instance.name} (seat {_seatIndex})");
                return false;
            }
            catch (Exception e)
            {
                Log.Debug("[7] wreck seat guard failed: " + e.Message);
                return true;
            }
        }

        // Pending, or arrived through the late path in this level (same test as PlayerSpawnGate.IsLateJoiner).
        private static bool LateSender(Photon.Realtime.Player p) =>
            p != null && !p.IsLocal && (JoinTracker.Get(p) != null || JoinTracker.LateArrivalTime(p.ActorNumber, out _));
    }

    // Gap [4]: every state plays a blade sound on stateStart. The current state is the last one broadcast, so a joiner
    // that got any state live (Pop included) already has it, and a modded one already ran the cap fix on it.
    // Item 13: Valuables.BlenderPop also needs the time of the last broadcast.
    [HarmonyPatch(typeof(BlenderValuable), nameof(BlenderValuable.SetStateRPC))]
    internal static class ValuableItemBlenderStateRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(BlenderValuable __instance)
        {
            if (!Net.IsHost) return;
            StickyUtil.MarkBroadcast(__instance, ValuableItemSync.BlenderState);
            ValuableItemSync.MarkBlenderSet(__instance);
        }
    }

    // Gap [32]: Active plays soundStart once.
    [HarmonyPatch(typeof(JackhammerValuable), nameof(JackhammerValuable.SetStateRPC))]
    internal static class ValuableItemJackhammerRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(JackhammerValuable __instance, JackhammerValuable.States state)
        {
            if (Net.IsHost && state == JackhammerValuable.States.Active) StickyUtil.MarkBroadcast(__instance, ValuableItemSync.JackhammerActive);
        }
    }

    // Gap [23]: Attached plays sfxAttach once.
    [HarmonyPatch(typeof(ValuableMusicInstrument), "SetStateRPC")]
    internal static class ValuableItemInstrumentRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableMusicInstrument __instance, ValuableMusicInstrument.State state)
        {
            if (Net.IsHost && state == ValuableMusicInstrument.State.Attached) StickyUtil.MarkBroadcast(__instance, ValuableItemSync.InstrumentAttach);
        }
    }

    // Gap [22]: LaunchRPC plays launchSound and the mesh scale-in once.
    [HarmonyPatch(typeof(RockSlideRock), "LaunchRPC")]
    internal static class ValuableItemRockLaunchRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(RockSlideRock __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, ValuableItemSync.RockLaunch);
        }
    }

    // Gap [35]: each affect RPC instantiates a local SemiAffect; a second one for the same target is orphaned.
    [HarmonyPatch(typeof(ValuableDesertZeroGravCrystal), "CrystalZeroGravityAffectRPC")]
    internal static class ValuableItemCrystalAffectRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableDesertZeroGravCrystal __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, ValuableItemSync.CrystalAffect);
        }
    }

    [HarmonyPatch(typeof(ValuableDesertZeroGravCrystal), "PlayerZeroGravityAffectRPC")]
    internal static class ValuableItemPlayerAffectRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableDesertZeroGravCrystal __instance, int _playerViewID)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, ValuableItemSync.PlayerAffect(_playerViewID));
        }
    }

    // Gap [38]: every state plays a flicker; Winner, Loser and Error also play their sound.
    [HarmonyPatch(typeof(ValuableScale), "UpdateStateRPC")]
    internal static class ValuableItemScaleStateRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableScale __instance)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, ValuableItemSync.ScaleState);
        }
    }

    // Gap [38]: the weight shown is only in the display text, and 1 in 20 is a random weight and unit (acs/ValuableScale.cs:468-503).
    // The host runs its own RpcTarget.All send locally, so this sees exactly what every client shows.
    [HarmonyPatch(typeof(ValuableScale), "UpdateWeightRPC")]
    internal static class ValuableItemScaleWeightRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ValuableScale __instance, float _weightValue, int _weightUnit)
        {
            if (Net.IsHost) ValuableItemSync.SetWeight(__instance, _weightValue, _weightUnit);
        }
    }

    // Gap [29]: ScreenMessageRPC plays the error sound once. Only the sticky messages (UpdateStickyMessage, :319-345).
    [HarmonyPatch(typeof(ItemValuableBox), "ScreenMessageRPC")]
    internal static class ValuableItemBoxMessageRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(ItemValuableBox __instance, int message)
        {
            if (Net.IsHost && (message == (int)ItemValuableBox.Message.TooBig || message == (int)ItemValuableBox.Message.TooFull))
                StickyUtil.MarkBroadcast(__instance, ValuableItemSync.BoxMessage);
        }
    }
}
