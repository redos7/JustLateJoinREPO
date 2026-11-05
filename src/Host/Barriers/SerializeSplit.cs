using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Barriers
{
    /// <summary>
    /// S5 (docs/vanilla-sync-research.md, policy exception 3): keep one host-owned view's serialization away from chosen
    /// actors for a short time, while every other player keeps getting it. Used only by the fog tour (item 9), for the host's
    /// own avatar and the one held joiner.
    ///
    /// PUN batches every owned view per (reliable, group) into one event to Others (pun/PhotonNetwork.cs:3643-3711); the
    /// shared options cannot exclude one actor. While a <see cref="Suppress"/> entry is active, the prefix on
    /// SendSerializeViewBatch takes the suppressed view's entry out of the batch and sends it, alone, in an event with the
    /// same code, header and SendOptions to every other active remote actor (TargetActors). The rest of the batch then goes
    /// out through PUN's own code, to Others, exactly as before. So other players get the same data they would have got (the
    /// suppressed view's entry in its own event, the same tick), and the shared serializeRaiseEvOptions is never touched.
    ///
    /// Normal games: with no active entry the prefix returns true at its first check and changes nothing. Any error drops
    /// every entry and lets PUN send the untouched batch (the tour is then visible to the joiner, nobody loses data).
    /// Release (and expiry, checked on every batch) sets the view's lastOnSerializeDataSent = null, so the next tick sends a
    /// full packet to everyone (delta and on-change modes, pun/PhotonNetwork.cs:3741-3771, 3816-3822).
    /// </summary>
    internal static class SerializeSplit
    {
        private sealed class Entry
        {
            internal int ViewId;
            internal int Actor;
            internal float ExpiresAt;
        }

        private static readonly List<Entry> Entries = new List<Entry>();
        /// <summary>Fast-path flag: true only while <see cref="Entries"/> is not empty.</summary>
        private static volatile bool _any;
        private static bool _ok;
        private static bool _failed;

        /// <summary>
        /// The prefix is applied (checked through Harmony's patch info, once it was applied it stays true) and has not failed
        /// at runtime. Item 9 refuses to run otherwise.
        /// </summary>
        internal static bool Ok
        {
            get
            {
                if (_failed) return false;
                if (_ok) return true;
                try
                {
                    var m = SerializeSplitPatch.Target();
                    var info = m != null ? Harmony.GetPatchInfo(m) : null;
                    _ok = info != null && info.Prefixes.Any(p => p.PatchMethod != null && p.PatchMethod.DeclaringType == typeof(SerializeSplitPatch));
                }
                catch (Exception ex)
                {
                    Log.Debug("serialize split patch check failed: " + ex.GetBaseException().Message);
                    _ok = false;
                }
                return _ok;
            }
        }

        /// <summary>
        /// From now on (next serialize tick), the host-owned view <paramref name="viewId"/> is not serialized to
        /// <paramref name="actor"/> until <see cref="Release"/> or <paramref name="maxSeconds"/> (realtime) have passed.
        /// Only for views the host owns in interest group 0. Returns false (nothing changed) otherwise.
        /// </summary>
        internal static bool Suppress(int viewId, int actor, float maxSeconds)
        {
            try
            {
                if (!Ok || !Net.IsHost || viewId == 0 || maxSeconds <= 0f) return false;
                var pv = PhotonView.Find(viewId);
                if (pv == null || !pv.IsMine || pv.Group != 0 || pv.Synchronization == ViewSynchronization.Off) return false;
                var p = Net.PlayerByActor(actor);
                if (p == null || p.IsLocal) return false;
                Entries.RemoveAll(x => x.ViewId == viewId && x.Actor == actor);
                Entries.Add(new Entry { ViewId = viewId, Actor = actor, ExpiresAt = Time.realtimeSinceStartup + maxSeconds });
                _any = true;
                Log.Debug($"serialize split: view {viewId} withheld from {actor} for at most {maxSeconds:0.0}s");
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("serialize split failed to start: " + ex.GetBaseException().Message);
                return false;
            }
        }

        /// <summary>Ends the suppression of <paramref name="viewId"/> for <paramref name="actor"/> and forces a full packet. Repeats are harmless.</summary>
        internal static void Release(int viewId, int actor)
        {
            try
            {
                int n = Entries.RemoveAll(x => x.ViewId == viewId && x.Actor == actor);
                _any = Entries.Count > 0;
                ForceFull(viewId);
                if (n > 0) Log.Debug($"serialize split: view {viewId} sent to {actor} again");
            }
            catch (Exception ex) { Log.Warn("serialize split release failed: " + ex.GetBaseException().Message); }
        }

        /// <summary>The view is currently withheld from the actor.</summary>
        internal static bool Active(int viewId, int actor) => _any && Entries.Any(x => x.ViewId == viewId && x.Actor == actor);

        private static void ReleaseAll(string why)
        {
            if (Entries.Count == 0) { _any = false; return; }
            var ids = Entries.Select(x => x.ViewId).Distinct().ToList();
            Entries.Clear();
            _any = false;
            foreach (var id in ids) ForceFull(id);
            Log.Info($"serialize split: every withheld view released ({why})");
        }

        private static void ForceFull(int viewId)
        {
            var pv = viewId != 0 ? PhotonView.Find(viewId) : null;
            if (pv != null) pv.lastOnSerializeDataSent = null;
        }

        /// <summary>
        /// Called by the prefix for a batch while at least one entry is active. Returns normally in every case; PUN's original
        /// then sends whatever is left in the batch to Others.
        /// </summary>
        internal static void Split(PhotonNetwork.SerializeViewBatch batch)
        {
            if (!Net.IsHost || !PhotonNetwork.InRoom)
            {
                ReleaseAll("not the host any more");
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (Entries.Exists(x => x.ExpiresAt <= now))
            {
                // Expiry is the fail-safe for a tour stopped without its own undo (its coroutine stopped from outside).
                var expired = Entries.Where(x => x.ExpiresAt <= now).ToList();
                Entries.RemoveAll(x => x.ExpiresAt <= now);
                _any = Entries.Count > 0;
                foreach (var x in expired)
                {
                    ForceFull(x.ViewId);
                    Log.Info($"serialize split: view {x.ViewId} sent to {x.Actor} again (time limit)");
                }
                if (!_any) return;
            }

            if (batch == null || batch.Batch.Group != 0) return;
            var updates = batch.ObjectUpdates;
            if (updates == null || updates.Count <= 2) return;

            for (int i = updates.Count - 1; i >= 2; i--)
            {
                if (!(updates[i] is List<object> entry) || entry.Count == 0 || !(entry[0] is int viewId)) continue;
                List<int> withheld = null;
                foreach (var x in Entries)
                {
                    if (x.ViewId != viewId) continue;
                    (withheld ?? (withheld = new List<int>())).Add(x.Actor);
                }
                if (withheld == null) continue;

                // Everyone else gets this view's entry exactly as PUN would have sent it, in an event of its own.
                var targets = new List<int>();
                foreach (var p in PhotonNetwork.CurrentRoom.Players.Values)
                {
                    if (p == null || p.IsLocal || p.IsInactive || withheld.Contains(p.ActorNumber)) continue;
                    targets.Add(p.ActorNumber);
                }
                if (targets.Count > 0) // never an empty TargetActors (realtime/LoadBalancingPeer.cs:667-675)
                {
                    var content = new List<object>(3)
                    {
                        PhotonNetwork.ServerTimestamp,
                        PhotonNetwork.currentLevelPrefix != 0 ? (object)PhotonNetwork.currentLevelPrefix : null,
                        entry,
                    };
                    var opts = new RaiseEventOptions { TargetActors = targets.ToArray(), InterestGroup = 0 };
                    bool reliable = batch.Batch.Reliable;
                    // Same call as PUN's RaiseEventInternal (pun/PhotonNetwork.cs:1810-1822), which RunViewUpdate only reaches
                    // in a room and not offline (:3643-3647). Not queued: leave the entry in the batch for everyone.
                    if (!PhotonNetwork.NetworkingClient.OpRaiseEvent((byte)(reliable ? 206 : 201), content, opts, reliable ? SendOptions.SendReliable : SendOptions.SendUnreliable))
                        continue;
                }
                // Removed only after the copy went out: an exception above leaves the entry in the batch (the joiner gets it too).
                updates.RemoveAt(i);
            }
        }

        /// <summary>
        /// Error inside the prefix: switch the split off for good and let PUN send what is in the batch (an entry is only ever
        /// missing from it after its copy went out to everyone else).
        /// </summary>
        internal static void Fail(Exception ex)
        {
            _failed = true;
            try { ReleaseAll("error"); } catch { }
            Log.Warn("serialize split failed and is off until restart (the fog tour is off too): " + ex.GetBaseException().Message);
        }

        internal static bool Any => _any;
    }

    // S5: prefix on PhotonNetwork.SendSerializeViewBatch(SerializeViewBatch batch) (pun/PhotonNetwork.cs:3702-3711).
    [LatePatch]
    [HarmonyPatch]
    internal static class SerializeSplitPatch
    {
        internal static MethodBase Target() => AccessTools.Method(typeof(PhotonNetwork), "SendSerializeViewBatch");

        private static bool Prepare() => Target() != null;

        private static MethodBase TargetMethod() => Target();

        [HarmonyPrefix]
        private static bool Prefix(PhotonNetwork.SerializeViewBatch batch)
        {
            // Fast path: nothing withheld (every normal game). The batch is not looked at.
            if (!SerializeSplit.Any) return true;
            try { SerializeSplit.Split(batch); }
            catch (Exception ex) { SerializeSplit.Fail(ex); }
            return true;
        }
    }
}
