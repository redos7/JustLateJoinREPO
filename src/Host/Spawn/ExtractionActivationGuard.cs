using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // W10: a late joiner sees completed extraction points as Idle and can press one. The host then broadcasts
    // ExtractionPointActivateRPC: ButtonPress() is a no-op on a non-Idle point, but extractionPointActive stays set
    // and every other point is locked for the rest of the level. Only accept an activation of an Idle, unlocked point.
    internal static class ExtractionActivation
    {
        internal static bool Allowed(int photonViewID, string via)
        {
            try
            {
                if (!Net.IsHost) return true;
                var pv = PhotonView.Find(photonViewID);
                var ep = pv ? pv.GetComponent<ExtractionPoint>() : null;
                if (!ep) return true; // not ours to judge; vanilla behaviour
                if (ep.currentState == ExtractionPoint.State.Idle && !ep.isLocked) return true;
                Log.Info($"ignored extraction point {photonViewID} activation ({via}): it is {(ep.isLocked ? "locked" : ep.currentState.ToString())}");
                return false;
            }
            catch (Exception e)
            {
                Log.Warn("extraction guard: " + e.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(RoundDirector), nameof(RoundDirector.RequestExtractionPointActivationRPC))]
    internal static class ExtractionRequestGuard
    {
        private static bool Prepare() => !Compat.FixesPlusOn("ExtractionSoftlockFix");

        [HarmonyPrefix]
        private static bool Prefix(int photonViewID, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            return ExtractionActivation.Allowed(photonViewID, "client request");
        }
    }

    [HarmonyPatch(typeof(RoundDirector), nameof(RoundDirector.ExtractionPointActivate))]
    internal static class ExtractionActivateGuard
    {
        private static bool Prepare() => !Compat.FixesPlusOn("ExtractionSoftlockFix");

        [HarmonyPrefix]
        private static bool Prefix(int photonViewID, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            return ExtractionActivation.Allowed(photonViewID, "host");
        }
    }

    // Item 9 (fog tour): while the host's avatar is toured through rooms on one joiner's screen, that joiner's own TruckDoor
    // may see "everybody left the truck" and press its nearest extraction point (acs/TruckDoor.cs:62-80 -> ExtractionPoint
    // .OnClick -> RoundDirector.RequestExtractionPointActivation, acs/ExtractionPoint.cs:668-684, acs/RoundDirector.cs:180-200).
    // The tour only starts when that press would be a no-op on the host anyway (see FogTourStep), and this guard also drops
    // that request from that joiner during the tour and 1 s after. Independent of the Fixes+ switch above (Prepare): the tour
    // needs it either way. RequestExtractionPointActivationRPC has no PhotonMessageInfo, so the sender is taken from
    // PhotonNetwork.ExecuteRpc (pun/PhotonNetwork.cs:2655, the only dispatch path of event 200 and of local RPCs).
    internal static class ExtractionTourGuard
    {
        private static readonly Dictionary<int, float> BlockedUntil = new Dictionary<int, float>();

        /// <summary>Sender of the RPC that ExecuteRpc is dispatching now (only recorded while a block is active).</summary>
        [ThreadStatic] internal static Player CurrentSender;

        internal static bool AnyBlock => BlockedUntil.Count > 0;

        /// <summary>Both patches below are applied. The fog tour refuses to run otherwise.</summary>
        internal static bool Ok => Applied(AccessTools.Method(typeof(PhotonNetwork), "ExecuteRpc"), typeof(RpcSenderCapture))
            && Applied(AccessTools.Method(typeof(RoundDirector), nameof(RoundDirector.RequestExtractionPointActivationRPC)), typeof(ExtractionTourRequestGuard));

        private static bool _okSender, _okGuard;

        private static bool Applied(MethodBase m, Type patchClass)
        {
            bool sender = patchClass == typeof(RpcSenderCapture);
            if (sender ? _okSender : _okGuard) return true;
            try
            {
                var info = m != null ? Harmony.GetPatchInfo(m) : null;
                bool ok = info != null && info.Prefixes.Any(p => p.PatchMethod != null && p.PatchMethod.DeclaringType == patchClass);
                if (sender) _okSender = ok; else _okGuard = ok;
                return ok;
            }
            catch { return false; }
        }

        /// <summary>Drop extraction requests from <paramref name="actor"/> until realtime <paramref name="until"/> (replaces an earlier block).</summary>
        internal static void Block(int actor, float until) => BlockedUntil[actor] = until;

        /// <summary>Like <see cref="Block"/>, but never shortens a block that is already running.</summary>
        internal static void BlockAtLeast(int actor, float until)
        {
            if (!BlockedUntil.TryGetValue(actor, out var cur) || cur < until) BlockedUntil[actor] = until;
        }

        internal static void Clear() => BlockedUntil.Clear();

        internal static bool Blocks(Player sender)
        {
            if (sender == null || sender.IsLocal || BlockedUntil.Count == 0) return false;
            if (!BlockedUntil.TryGetValue(sender.ActorNumber, out var until)) return false;
            if (Time.realtimeSinceStartup < until) return true;
            BlockedUntil.Remove(sender.ActorNumber);
            return false;
        }
    }

    [LatePatch]
    [HarmonyPatch(typeof(PhotonNetwork), "ExecuteRpc")]
    internal static class RpcSenderCapture
    {
        // Cheap on every RPC: one field write, nothing else. The guard reads it first thing in the RPC that this ExecuteRpc
        // dispatches, before any nested local RPC can overwrite it. Every multiplayer path to that RPC goes through
        // ExecuteRpc (remote event 200 at pun/PhotonNetwork.cs:4093, local targets at :3418-3504), so a stale value is
        // never read; outside a block it is cleared.
        [HarmonyPrefix]
        private static void Prefix(Player sender)
        {
            ExtractionTourGuard.CurrentSender = ExtractionTourGuard.AnyBlock ? sender : null;
        }
    }

    [HarmonyPatch(typeof(RoundDirector), nameof(RoundDirector.RequestExtractionPointActivationRPC))]
    internal static class ExtractionTourRequestGuard
    {
        [HarmonyPrefix]
        private static bool Prefix(int photonViewID, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try
            {
                if (!Net.IsHost || !ExtractionTourGuard.AnyBlock) return true;
                var sender = ExtractionTourGuard.CurrentSender;
                if (!ExtractionTourGuard.Blocks(sender)) return true;
                Log.Info($"ignored extraction point {photonViewID} activation from {sender.NickName} ({sender.ActorNumber}): sent while the map tour ran on their screen");
                return false;
            }
            catch (Exception e)
            {
                Log.Warn("extraction tour guard: " + e.Message);
                return true;
            }
        }
    }
}
