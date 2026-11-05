using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Host.Cache
{
    // W4: PhysGrabObject/StaticGrabObject destroy through DestroyPhysGrabObjectRPC (RpcTarget.All, not buffered,
    // PhysGrabObject.cs:2142/2148, StaticGrabObject.cs:183/188) whenever the view is a child view of an
    // instantiated object (ViewID != InstantiationId), a scene view, or a root the host does not own.
    // The cached 202 of the parent recreates such objects on a late joiner.
    //  - Runtime root views: the host removes their 202 and buffered RPCs from the room cache here, exactly as
    //    PhotonNetwork.Destroy would for the master (ServerCleanInstantiateAndDestroy + OpCleanRpcBuffer,
    //    PhotonNetwork.cs:3151-3160, 3321-3325). That is the safe, targeted form of the S0b PhotonView.OnDestroy pass.
    //  - Everything else: recorded and replayed to the joiner as a raw RPC event 200 (the host's view is gone,
    //    so PhotonView.RPC cannot be used).
    //  - [27]: a breakable that died through PhysGrabObjectImpactDetector.DestroyObjectRPC ran onDestroy on every client
    //    (acs/PhysGrabObjectImpactDetector.cs:761-789), whose inspector-wired listeners turn on rubble and replacements
    //    (BreakableWall.SpawnBits, BreakableProp.EnableOnDestroy). That RPC is replayed first, with effects off.
    //  - Audit [7]: a joiner that is loading when such a break happens gets the live DestroyObjectRPC before the view's
    //    Start (it throws there) and the live destroy right after it, so the replay would find no view. WithholdBreakDestroy
    //    keeps that destroy from joiners not yet InScene; their InScene replay then runs onDestroy and destroys it.
    //    A held object is destroyed only once released (acs/PhysGrabObject.cs:2046-2048), possibly after such a joiner
    //    reached InScene and took its replay snapshot; a player who was not in the room at the break never got it at
    //    all. Players the live break did not reach in a running scene get the [27] replay right before their destroy.
    internal static class ChildDestroyLog
    {
        internal const string Method = "DestroyPhysGrabObjectRPC";
        private const string OnDestroyMethod = "DestroyObjectRPC";
        private const int MaxRecords = 4096;

        internal readonly struct Rec
        {
            internal readonly int ViewId;
            internal readonly int InstantiationId;
            internal readonly int Prefix;
            internal readonly int Level;

            internal Rec(int viewId, int instantiationId, int prefix, int level)
            {
                ViewId = viewId;
                InstantiationId = instantiationId;
                Prefix = prefix;
                Level = level;
            }
        }

        private static readonly List<Rec> _recs = new List<Rec>();
        private static readonly HashSet<int> _ids = new HashSet<int>();
        /// <summary>
        /// [27] Views whose DestroyObjectRPC (onDestroy) the host ran in this level, with the other actors it reached in a
        /// running scene (in the room and not a joiner still loading). Audit [7]: everyone else still needs the replay.
        /// </summary>
        private static readonly Dictionary<int, int[]> _onDestroy = new Dictionary<int, int[]>();
        private static bool _hooked;

        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            JoinTracker.NewLevel += Reset;
        }

        private static void Reset()
        {
            _recs.Clear();
            _ids.Clear();
            _onDestroy.Clear();
        }

        internal static Rec[] Snapshot() => _recs.ToArray();

        /// <summary>
        /// Audit [7]: the host's destroy of this view will be recorded and replayed after a [27] break replay: a child or
        /// scene view (not a runtime root, whose room cache is cleaned instead) whose DestroyObjectRPC ran in this level.
        /// </summary>
        internal static bool ReplaysBreak(PhotonView pv)
        {
            if (!Net.IsHost || pv == null || pv.ViewID == 0) return false;
            if (pv.isRuntimeInstantiated && pv.InstantiationId > 0 && pv.ViewID == pv.InstantiationId) return false;
            if (!_onDestroy.ContainsKey(pv.ViewID)) return false;
            return _ids.Contains(pv.ViewID) || _recs.Count < MaxRecords;
        }

        /// <summary>Audit [7]: the live DestroyObjectRPC of this view reached that actor in a running scene.</summary>
        internal static bool BreakReached(int viewId, int actor) =>
            _onDestroy.TryGetValue(viewId, out var reached) && Array.IndexOf(reached, actor) >= 0;

        /// <summary>Host side of a DestroyPhysGrabObjectRPC that vanilla is about to execute (master sent it).</summary>
        internal static void OnHostDestroy(PhotonView pv, PhotonMessageInfo info)
        {
            if (!Net.IsHost || pv == null || pv.ViewID == 0) return;
            // Same test as SemiFunc.MasterOnlyRPC (SemiFunc.cs:3976-3981): otherwise vanilla does not destroy.
            if (info.Sender == null || info.Sender != PhotonNetwork.MasterClient) return;
            Hook();

            if (pv.isRuntimeInstantiated && pv.InstantiationId > 0 && pv.ViewID == pv.InstantiationId)
            {
                CleanRootCache(pv);
                return;
            }

            if (_recs.Count >= MaxRecords || !_ids.Add(pv.ViewID)) return;
            _recs.Add(new Rec(pv.ViewID, pv.InstantiationId, pv.Prefix, JoinTracker.LevelSerial));
            Log.Debug($"W4: recorded destroyed view {pv.ViewID} ({pv.name})");
        }

        /// <summary>[27] Host side of a DestroyObjectRPC that vanilla is about to execute (master sent it).</summary>
        internal static void OnHostBreak(PhotonView pv, PhotonMessageInfo info)
        {
            if (!Net.IsHost || pv == null || pv.ViewID == 0) return;
            if (info.Sender == null || info.Sender != PhotonNetwork.MasterClient) return;
            // Runtime roots leave the room cache (CleanRootCache); a joiner never gets them.
            if (pv.isRuntimeInstantiated && pv.InstantiationId > 0 && pv.ViewID == pv.InstantiationId) return;
            Hook();
            if (_onDestroy.Count >= MaxRecords || _onDestroy.ContainsKey(pv.ViewID)) return;
            // RpcTarget.All runs here right after the send, so this is who the live break reached.
            var loading = new HashSet<int>();
            foreach (var e in JoinTracker.Entries)
                if (e.Phase < JoinPhase.InScene) loading.Add(e.Actor);
            var reached = new List<int>();
            foreach (var p in PhotonNetwork.PlayerListOthers)
                if (p != null && !loading.Contains(p.ActorNumber)) reached.Add(p.ActorNumber);
            _onDestroy[pv.ViewID] = reached.ToArray();
        }

        private static void CleanRootCache(PhotonView root)
        {
            int inst = root.InstantiationId;
            var opts = new RaiseEventOptions { CachingOption = EventCaching.RemoveFromRoomCache };
            PhotonNetwork.NetworkingClient.OpRaiseEvent(202, new Hashtable { { (byte)7, inst } }, opts, SendOptions.SendReliable);
            foreach (var v in root.GetComponentsInChildren<PhotonView>(true))
            {
                if (v != null && v.ViewID != 0 && v.InstantiationId == inst) PhotonNetwork.OpCleanRpcBuffer(v);
            }
            // Child destroys recorded earlier for this object would hit nothing on a joiner now.
            if (_recs.RemoveAll(r => r.InstantiationId == inst && r.ViewId != inst) > 0)
            {
                _ids.Clear();
                foreach (var r in _recs) _ids.Add(r.ViewId);
            }
            Log.Debug($"W4: removed cache of destroyed root {inst} ({root.name})");
        }

        internal static void Replay(Rec r, Player target)
        {
            // The host reused the id for a live object: the joiner's copy is that object, not the destroyed one.
            if (PhotonNetwork.GetPhotonView(r.ViewId) != null) return;
            // RPC event content as PhotonNetwork.RPC builds it (PhotonNetwork.cs:3385-3407) and ExecuteRpc reads it
            // (:2655-2690): 0 = viewID (int), 1 = prefix (short, only if > 0), 2 = timestamp (int), 3 = method name.
            // No key 4: the method only takes PhotonMessageInfo. The sender is the host, so MasterOnlyRPC passes.
            // [27] DestroyObjectRPC(bool effects) goes first on the same reliable channel, so it lands while the view
            // exists. effects=false skips its shake and sound; dead is set before onDestroy, so BreakWall skips its shake.
            // Sent even when the joiner may have got the live RPC: one that was dispatched with its cache, before the
            // view's Start set physGrabObject (:270, 328), threw and never ran onDestroy. That only helps because the
            // live destroy right behind it was withheld from a joiner still loading (WithholdBreakDestroy, audit [7]);
            // otherwise the view would be gone here and PUN would drop both. Accepted cost: a live break sent just before
            // InScene can share a dispatch with this replay (Object.Destroy is deferred), so the break particles play
            // twice there. The listeners only SetActive(true), so the result is the same.
            Send(r.ViewId, r.Prefix, target, _onDestroy.ContainsKey(r.ViewId));
        }

        /// <summary>The raw destroy event, after the [27] DestroyObjectRPC(false) one when <paramref name="withBreak"/>.</summary>
        internal static void Send(int viewId, int prefix, Player target, bool withBreak)
        {
            if (withBreak)
            {
                var br = new Hashtable
                {
                    { (byte)0, viewId },
                    { (byte)2, PhotonNetwork.ServerTimestamp },
                    { (byte)3, OnDestroyMethod },
                    { (byte)4, new object[] { false } },
                };
                if (prefix > 0) br[(byte)1] = (short)prefix;
                Net.RawEvent(200, br, target);
            }
            var ev = new Hashtable
            {
                { (byte)0, viewId },
                { (byte)2, PhotonNetwork.ServerTimestamp },
                { (byte)3, Method },
            };
            if (prefix > 0) ev[(byte)1] = (short)prefix;
            Net.RawEvent(200, ev, target);
        }
    }

    [HarmonyPatch(typeof(PhysGrabObject), "DestroyPhysGrabObjectRPC")]
    internal static class RecordPhysGrabDestroy
    {
        [HarmonyPrefix]
        private static void Prefix(PhysGrabObject __instance, PhotonMessageInfo _info, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null) return;
                ChildDestroyLog.OnHostDestroy(__instance.photonView, _info);
            }
            catch (Exception e) { Log.Warn("W4 record (PhysGrabObject) failed: " + e.GetBaseException().Message); }
        }
    }

    [HarmonyPatch(typeof(StaticGrabObject), "DestroyPhysGrabObjectRPC")]
    internal static class RecordStaticGrabDestroy
    {
        [HarmonyPrefix]
        private static void Prefix(StaticGrabObject __instance, PhotonMessageInfo _info, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null) return;
                ChildDestroyLog.OnHostDestroy(__instance.photonView, _info);
            }
            catch (Exception e) { Log.Warn("W4 record (StaticGrabObject) failed: " + e.GetBaseException().Message); }
        }
    }

    [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), nameof(PhysGrabObjectImpactDetector.DestroyObjectRPC))]
    internal static class RecordBreakOnDestroy
    {
        [HarmonyPrefix]
        private static void Prefix(PhysGrabObjectImpactDetector __instance, PhotonMessageInfo _info, bool __runOriginal)
        {
            try
            {
                if (!__runOriginal || __instance == null) return;
                ChildDestroyLog.OnHostBreak(__instance.GetComponent<PhotonView>(), _info);
            }
            catch (Exception e) { Log.Warn("[27] record (DestroyObjectRPC) failed: " + e.GetBaseException().Message); }
        }
    }

    // Audit [7]: host side of PhysGrabObject.DestroyPhysGrabObject's RPC branch (acs/PhysGrabObject.cs:2128-2142) for a
    // broken child/scene view while a joiner is still loading (not InScene), or while a player the live break did not
    // reach in a running scene is past InScene. Same RPC, sent per player instead of RpcTarget.All: none to the loading
    // joiners, the [27] break replay right before it to the others the break missed (marking their W4 replay done); the
    // host's own copy runs locally as with All (sender = master, so OnHostDestroy records it). The loading joiners' InScene
    // replay (DestroyObjectRPC, then this RPC) then reaches a view whose Start has run.
    // Nothing changes when every player got the live break, for runtime roots, or for views that did not break.
    [HarmonyPatch(typeof(PhysGrabObject), nameof(PhysGrabObject.DestroyPhysGrabObject))]
    internal static class WithholdBreakDestroy
    {
        [HarmonyPrefix]
        private static bool Prefix(PhysGrabObject __instance, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            PhotonView pv;
            var plain = new List<Player>();
            var missed = new List<Player>();
            int withheld = 0;
            try
            {
                if (__instance == null || !Net.IsHost || GameManager.instance == null || GameManager.instance.gameMode == 0) return true;
                pv = __instance.photonView;
                if (pv == null || pv.ViewID == 0) return true;
                if (pv.ViewID == pv.InstantiationId && pv.IsMine) return true; // PhotonNetwork.Destroy branch
                if (!ChildDestroyLog.ReplaysBreak(pv)) return true;
                var entries = new Dictionary<int, JoinEntry>();
                foreach (var e in JoinTracker.Entries) entries[e.Actor] = e;

                foreach (var p in PhotonNetwork.PlayerListOthers)
                {
                    if (p == null) continue;
                    if (entries.TryGetValue(p.ActorNumber, out var e) && e.Phase < JoinPhase.InScene) withheld++;
                    else if (ChildDestroyLog.BreakReached(pv.ViewID, p.ActorNumber)) plain.Add(p);
                    else missed.Add(p);
                }
                if (withheld == 0 && missed.Count == 0) return true;

                // The record is added by the local run below; the replay step must not send it again to these players.
                int level = JoinTracker.LevelSerial;
                foreach (var p in missed)
                    if (entries.TryGetValue(p.ActorNumber, out var e)) e.Once($"W4:{level}:{pv.ViewID}");
            }
            catch (Exception e)
            {
                Log.Warn("[7] destroy hold failed, sending it to everyone: " + e.GetBaseException().Message);
                return true;
            }

            // Past this point some players may already have it: never fall back to the original (RpcTarget.All again).
            foreach (var p in missed) ChildDestroyLog.Send(pv.ViewID, pv.Prefix, p, true); // raw, never throws
            foreach (var p in plain)
            {
                try { pv.RPC(ChildDestroyLog.Method, p); }
                catch (Exception e) { Log.Warn($"[7] destroy to {p.ActorNumber} failed: {e.GetBaseException().Message}"); }
            }
            try { pv.RPC(ChildDestroyLog.Method, PhotonNetwork.LocalPlayer); } // runs locally at once, like RpcTarget.All
            catch (Exception e) { Log.Warn("[7] local destroy failed: " + e.GetBaseException().Message); }
            Log.Debug($"W4: destroy of broken {pv.name} ({pv.ViewID}) held back from {withheld} loading joiner(s), break replayed to {missed.Count}");
            return false;
        }
    }

    internal sealed class ChildDestroyReplayStep : ICatchUpStep
    {
        public ChildDestroyReplayStep() => ChildDestroyLog.Hook();

        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 500;
        public string Name => "ChildDestroys";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            int level = JoinTracker.LevelSerial;
            foreach (var r in ChildDestroyLog.Snapshot())
            {
                if (r.Level != level) continue;
                var rec = r;
                yield return () =>
                {
                    if (e.Once($"W4:{level}:{rec.ViewId}")) ChildDestroyLog.Replay(rec, e.Player);
                };
            }
        }
    }
}
