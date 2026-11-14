using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using LateJoin.Host.Barriers;
using LateJoin.Host.Spawn;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    /// <summary>
    /// Item 9 (W16 for vanilla joiners, docs/vanilla-sync-research.md): rooms explored before the join stay fogged on the
    /// joiner's map, and no message reveals them. But the joiner's RoomVolumeCheck runs for every avatar and reveals the room
    /// an avatar stands in when all of its overlapped volumes belong to one module (acs/RoomVolumeCheck.cs:114-128; scouting
    /// points only for the local avatar, :128). So, behind the held loading screen, the host walks ITS OWN avatar's copy on
    /// that one joiner through the explored rooms: targeted SpawnRPC (MasterOnly; on a non-owned avatar it only moves rb,
    /// transform, client and visual position, acs/PlayerAvatar.cs:1510-1541), while SerializeSplit keeps the host avatar's
    /// own 25 Hz stream (it would snap the copy back within 40 ms) away from that joiner only. Then the copy is put back.
    ///
    /// Only the host's own avatar is ever toured: its stream is the only one the host can withhold. Nobody else sees anything:
    /// every send is targeted at the joiner, other players get the host's stream unchanged (SerializeSplit). Modded joiners
    /// that sent the hello (JoinEntry.Modded) are skipped; they get MapExploredStep (850) over the mod channel.
    /// Normal games: no joiner entry, no step, no Suppress, so SerializeSplit's prefix stays on its fast path.
    ///
    /// Undo is mandatory and runs from a finally (the runner disposes the iterator when it stops a step), from the joiner's
    /// Dropped/SignalsReset and from NewLevel; SerializeSplit's own time limit is the last fail-safe.
    /// </summary>
    internal sealed class FogTourStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 845;
        public string Name => "Map.FogTour";

        public FogTourStep()
        {
            HostHold.Interest(FogTour.What, FogTour.MayHaveWork);
            FogTour.Hook();
        }

        public IEnumerable<Action> Build(JoinEntry e) => FogTour.Run(e);
    }

    internal static class FogTour
    {
        internal const string What = "fog";
        /// <summary>Time the copy stands in each room: the joiner's check runs every 0.1 s (acs/RoomVolumeCheck.cs:206-209).</summary>
        private const float Dwell = 0.3f;
        private const float MaxTourSeconds = 8f;
        /// <summary>Kept free before the hold's hard deadline for the undo and the settle.</summary>
        private const float DeadlineMargin = 1.5f;
        private const float Settle = 0.3f;
        private const float GuardAfter = 1f;
        /// <summary>The joiner's checks start 0.5 s after its own Generated (acs/RoomVolumeCheck.cs:190-194).</summary>
        private const float AfterGenerated = 0.6f;
        /// <summary>Extra time SerializeSplit's own limit gives over the tour's deadline (fail-safe only).</summary>
        private const float SplitSlack = 2f;
        /// <summary>Validation margin around the avatar capsule: covers crouch changes and small position differences on the joiner.</summary>
        private const float Margin = 0.5f;
        private const float MineDistance = 4f;

        private sealed class Tour
        {
            internal JoinEntry Entry;
            internal int Level;
            internal int Attempt;
            internal PlayerAvatar Host;
            internal int ViewId;
            internal object Token;
            internal float Deadline;
            internal bool Undone;
            /// <summary>A tour SpawnRPC was sent (only then the copy must be put back explicitly).</summary>
            internal bool Moved;
        }

        private readonly struct Point
        {
            internal readonly Vector3 Pos;
            internal readonly string Room;
            internal Point(Vector3 pos, string room) { Pos = pos; Room = room; }
        }

        private static readonly Dictionary<int, Tour> Tours = new Dictionary<int, Tour>();
        private static bool _hooked;

        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            JoinTracker.Dropped += e => { if (e != null) Abort(e.Actor, "joiner left", spawnBack: false); };
            // The joiner reached a newer scene: its stage stops without disposing the iterator (CatchUpRunner.OnSignalsReset).
            JoinTracker.SignalsReset += e => { if (e != null) Abort(e.Actor, "joiner reached a newer scene", spawnBack: false); };
            JoinTracker.NewLevel += () =>
            {
                foreach (var actor in Tours.Keys.ToList()) Abort(actor, "level changed", spawnBack: false);
                ExtractionTourGuard.Clear();
            };
        }

        /// <summary>HostHold interest: asked once when the host avatar's P6 would go out. Cheap, conservative "maybe".</summary>
        internal static bool MayHaveWork(JoinEntry e)
        {
            if (e == null || e.Modded || Cfg.FogTour == null || !Cfg.FogTour.Value || !Net.IsHost) return false; // a modded joiner gets the rooms over ModChannel
            if (!SemiFunc.RunIsLevel() || !SerializeSplit.Ok || !ExtractionTourGuard.Ok) return false;
            var rd = RoundDirector.instance;
            if (rd == null || rd.allExtractionPointsCompleted) return false;
            return UnityEngine.Object.FindObjectsByType<RoomVolume>(FindObjectsSortMode.None).Any(Toured);
        }

        // Same rooms MapExploredStep sends ([18]: by Module, MapModule is destroyed once revealed on the host).
        private static bool Toured(RoomVolume rv) =>
            rv != null && rv.Explored && !rv.Truck && !rv.Extraction && rv.Module != null && !rv.Module.StartRoom;

        internal static IEnumerable<Action> Run(JoinEntry e)
        {
            if (!Net.IsHost || e.Modded || Cfg.FogTour == null || !Cfg.FogTour.Value || !SemiFunc.RunIsLevel()) yield break;
            if (!SerializeSplit.Ok || !ExtractionTourGuard.Ok)
            {
                Log.Debug($"fog tour for {e.Name} skipped: a PUN patch it needs is not applied");
                yield break;
            }
            var token = HostHold.Acquire(e, What);
            if (token == null) yield break; // not held: never tour in plain sight

            Tour t = null;
            string end = "finished";
            try
            {
                while (HostHold.ProofPending(e)) yield return null;
                if (!HostHold.Proven(e)) { end = "the joiner's loading screen is not provably up"; yield break; }
                while (e.GeneratedAt >= 0f && Time.realtimeSinceStartup < e.GeneratedAt + AfterGenerated) yield return null;

                var host = PlayerAvatar.instance;
                if (!Ready(e, host, out end)) yield break;
                var points = Points(e, host);
                float budget = Mathf.Min(MaxTourSeconds, HostHold.Remaining(e) - DeadlineMargin);
                int cap = Mathf.FloorToInt(budget / Dwell);
                if (points.Count == 0) { end = "no explored room has a safe spot"; yield break; }
                if (cap < 1) { end = "not enough time left in the hold"; yield break; }
                if (points.Count > cap) points.RemoveRange(cap, points.Count - cap);

                var pv = host.photonView;
                t = new Tour
                {
                    Entry = e, Level = JoinTracker.LevelSerial, Attempt = e.Attempt, Host = host, ViewId = pv.ViewID, Token = token,
                    Deadline = Time.realtimeSinceStartup + budget,
                };
                Tours[e.Actor] = t;
                ExtractionTourGuard.Block(e.Actor, t.Deadline + SplitSlack + GuardAfter);

                // Fresh full, non-riding base on the joiner before its copy stops getting updates (2 serialize ticks).
                pv.lastOnSerializeDataSent = null;
                float freshUntil = Time.realtimeSinceStartup + Mathf.Max(0.1f, 2f / Mathf.Max(1, PhotonNetwork.SerializationRate));
                int frames = 0;
                while (Time.realtimeSinceStartup < freshUntil || frames++ < 3)
                {
                    if (!StillOk(t, out end)) yield break;
                    yield return null;
                }
                if (!StillOk(t, out end)) yield break;
                if (!SerializeSplit.Suppress(t.ViewId, e.Actor, (t.Deadline - Time.realtimeSinceStartup) + SplitSlack))
                {
                    end = "could not withhold the host's stream";
                    yield break;
                }

                Log.Info($"fog tour for {e.Name}: {points.Count} explored rooms ({budget:0.0}s budget)");
                var rot = Quaternion.Euler(0f, host.transform.eulerAngles.y, 0f);
                int shown = 0;
                foreach (var p in points)
                {
                    if (!StillOk(t, out end)) yield break;
                    var pos = p.Pos;
                    // acs/PlayerAvatar.cs:1511 SpawnRPC(Vector3 position, Quaternion rotation, bool _debug); sent as at :1507.
                    t.Moved = true; // before the send: the undo then puts the copy back even if the send half-failed
                    yield return () => Net.Rpc(pv, "SpawnRPC", e.Player, pos, rot, false);
                    float half = Time.realtimeSinceStartup + Dwell * 0.5f;
                    while (Time.realtimeSinceStartup < half) { if (!StillOk(t, out end)) yield break; yield return null; }
                    // Once more mid-dwell: a stream packet sent just before the split may land after the first move.
                    yield return () => Net.Rpc(pv, "SpawnRPC", e.Player, pos, rot, false);
                    float done = Time.realtimeSinceStartup + Dwell * 0.5f;
                    while (Time.realtimeSinceStartup < done) { if (!StillOk(t, out end)) yield break; yield return null; }
                    shown++;
                    Log.Debug($"fog tour for {e.Name}: {p.Room}");
                }
                end = $"finished, {shown} rooms shown";
            }
            finally
            {
                if (t != null) Undo(t, end, spawnBack: true);
                else
                {
                    HostHold.Done(token, 0f);
                    // Info, not Debug: the hold was taken for this, so the log should say why nothing was shown.
                    if (end != "finished") Log.Info($"fog tour for {e.Name} skipped: {end}");
                }
            }
        }

        // ---- preconditions ------------------------------------------------------------------------

        private static bool Ready(JoinEntry e, PlayerAvatar host, out string why)
        {
            why = null;
            if (!HostAvatarOk(host, out why)) return false;
            if (e.GeneratedAt < 0f) { why = "joiner not generated"; return false; }
            var rd = RoundDirector.instance;
            // TruckScreenText reads the remote avatars' inTruck (acs/TruckScreenText.cs:375-401).
            if (rd == null || rd.allExtractionPointsCompleted) { why = "every extraction point is done"; return false; }
            if (!ExtractionSafe(e, out why)) return false;
            return true;
        }

        private static bool HostAvatarOk(PlayerAvatar host, out string why)
        {
            why = null;
            var pv = host != null ? host.photonView : null;
            if (pv == null || pv.ViewID == 0 || !pv.IsMine) { why = "no host avatar"; return false; }
            if (pv.Group != 0 || pv.Synchronization == ViewSynchronization.Off) { why = "host avatar view not plainly synced"; return false; }
            if (!host.spawned || host.isDisabled || host.deadSet) { why = "host is dead"; return false; }
            // Tumbling: the joiner would check the tumble capsule instead (acs/RoomVolumeCheck.cs:160-171). Seats tumble too.
            if (host.isTumbling) { why = "host is tumbling or seated"; return false; }
            if (ItemVehicle.GetVehicleForPlayer(host) != null) { why = "host is in a vehicle"; return false; }
            // Riding: the joiner's visuals follow the ridden object (acs/PlayerAvatarVisuals.cs:286-308).
            var pc = PlayerController.instance;
            if (pc == null || pc.CollisionGrounded == null || pc.CollisionGrounded.physRiding) { why = "host is riding an object"; return false; }
            var col = host.playerAvatarCollision != null ? host.playerAvatarCollision.Collider : null;
            if (col == null) { why = "host avatar has no collision capsule"; return false; }
            return true;
        }

        // When the copy leaves the truck the joiner's own TruckDoor may press its nearest extraction point
        // (acs/TruckDoor.cs:62-80, acs/ExtractionPoint.cs:654-684). Only tour when that press is a no-op on the host (the
        // host's first-leave activation already happened and that point is locked or busy), the joiner already got the
        // extraction catch-up, and ExtractionTourGuard drops the request anyway.
        private static bool ExtractionSafe(JoinEntry e, out string why)
        {
            why = null;
            var door = UnityEngine.Object.FindObjectsByType<TruckDoor>(FindObjectsSortMode.None).FirstOrDefault();
            if (door == null || !door.introActivationDone) { why = "the first extraction point is not active yet"; return false; }
            var ep = door.extractionPointNearest;
            if (ep == null) { why = "no extraction point next to the truck"; return false; }
            if (!ep.isLocked && ep.currentState == ExtractionPoint.State.Idle) { why = "the truck's extraction point is idle"; return false; }
            if (!e.Spent($"{CatchUpStage.Generated}:World.Extraction:{JoinTracker.LevelSerial}:{e.Attempt}")) { why = "extraction catch-up has not run"; return false; }
            return true;
        }

        private static bool StillOk(Tour t, out string why)
        {
            why = null;
            var e = t.Entry;
            if (t.Undone) why = "undone";
            else if (!Net.IsHost) why = "no longer the host";
            else if (!Net.InRoom(e.Player)) why = "joiner left";
            else if (JoinTracker.LevelSerial != t.Level || e.Attempt != t.Attempt) why = "level or attempt changed";
            else if (!HostHold.Holding(e)) why = "the loading screen was released";
            else if (Cfg.FogTour == null || !Cfg.FogTour.Value) why = "turned off";
            else if (Time.realtimeSinceStartup >= t.Deadline) why = "time is up";
            else if (t.Moved && !SerializeSplit.Active(t.ViewId, e.Actor)) why = "the host's stream is no longer withheld";
            else if (PlayerAvatar.instance != t.Host || t.Host == null || t.Host.photonView == null || t.Host.photonView.ViewID != t.ViewId) why = "host avatar changed";
            else if (!HostAvatarOk(t.Host, out var w)) why = w;
            else if (RoundDirector.instance == null || RoundDirector.instance.allExtractionPointsCompleted) why = "every extraction point is done";
            return why == null;
        }

        // ---- undo ---------------------------------------------------------------------------------

        private static void Abort(int actor, string why, bool spawnBack)
        {
            if (Tours.TryGetValue(actor, out var t)) Undo(t, why, spawnBack);
        }

        /// <summary>Puts the joiner's copy back and gives the stream back. Every part runs even if another fails. Idempotent.</summary>
        private static void Undo(Tour t, string why, bool spawnBack)
        {
            if (t == null || t.Undone) return;
            t.Undone = true;
            if (Tours.TryGetValue(t.Entry.Actor, out var cur) && cur == t) Tours.Remove(t.Entry.Actor);
            var e = t.Entry;
            var pv = t.Host != null ? t.Host.photonView : null;
            try
            {
                // Real pose first (also resets spawnPosition/visualPosition there); the full stream packet follows.
                var pc = PlayerController.instance;
                if (spawnBack && t.Moved && pv != null && pv.ViewID == t.ViewId && pc != null && JoinTracker.LevelSerial == t.Level)
                    Net.Rpc(pv, "SpawnRPC", e.Player, pc.transform.position, pc.transform.rotation, false);
            }
            catch (Exception ex) { Log.Warn($"fog tour undo (pose) for {e.Name}: {ex.GetBaseException().Message}"); }
            try { SerializeSplit.Release(t.ViewId, e.Actor); }
            catch (Exception ex) { Log.Warn($"fog tour undo (stream) for {e.Name}: {ex.GetBaseException().Message}"); }
            try { if (pv != null) pv.lastOnSerializeDataSent = null; } catch { }
            ExtractionTourGuard.Block(e.Actor, Time.realtimeSinceStartup + GuardAfter);
            HostHold.Done(t.Token, Settle);
            Log.Info($"fog tour for {e.Name} ended: {why}");
        }

        // ---- points -------------------------------------------------------------------------------

        /// <summary>
        /// One spot per explored module, validated the way the joiner will test the copy: the copy's capsule
        /// (playerAvatarCollision.Collider, acs/RoomVolumeCheck.cs:176-185) at the spot overlaps only that module's volumes,
        /// also with <see cref="Margin"/> more radius; nothing solid, no player or physics object, no live mine nearby.
        /// Nearest to the joiner's avatar first.
        /// </summary>
        private static List<Point> Points(JoinEntry e, PlayerAvatar host)
        {
            var result = new List<Point>();
            var col = host.playerAvatarCollision.Collider;
            Vector3 off = col.transform.position - host.transform.position;
            int roomMask = LayerMask.GetMask("RoomVolume");
            int floorMask = LayerMask.GetMask("Default", "NavmeshOnly", "PlayerOnlyCollision");
            int bodyMask = SemiFunc.LayerMaskGetPlayersAndPhysObjects() | SemiFunc.LayerMaskGetShouldHits();
            var stand = PlayerCollisionStand.instance;
            if (stand != null) bodyMask |= stand.LayerMask;

            // Modules some avatar stands in now are revealed on the joiner by that avatar already.
            var occupied = new HashSet<Module>();
            foreach (var a in SemiFunc.PlayerGetList())
            {
                if (a == null || a.RoomVolumeCheck == null || a.RoomVolumeCheck.CurrentRooms == null) continue;
                foreach (var rv in a.RoomVolumeCheck.CurrentRooms) if (rv != null && rv.Module != null) occupied.Add(rv.Module);
            }
            var mines = UnityEngine.Object.FindObjectsByType<ItemMine>(FindObjectsSortMode.None)
                .Where(m => m != null && m.state != ItemMine.States.Disarmed).Select(m => m.transform.position).ToList();

            var byModule = UnityEngine.Object.FindObjectsByType<RoomVolume>(FindObjectsSortMode.None)
                .Where(Toured).GroupBy(rv => rv.Module);
            foreach (var g in byModule)
            {
                if (occupied.Contains(g.Key)) continue;
                if (TryModule(g.Key, g, host, col, off, roomMask, floorMask, bodyMask, mines, out var pos))
                    result.Add(new Point(pos, g.Key.name));
            }

            Vector3 from = JoinerPosition(e);
            result.Sort((a, b) => (a.Pos - from).sqrMagnitude.CompareTo((b.Pos - from).sqrMagnitude));
            return result;
        }

        private static Vector3 JoinerPosition(JoinEntry e)
        {
            foreach (var a in SemiFunc.PlayerGetList())
                if (a != null && a.photonView != null && a.photonView.Owner == e.Player) return a.transform.position;
            return TruckSafetySpawnPoint.instance != null ? TruckSafetySpawnPoint.instance.transform.position : Vector3.zero;
        }

        private static readonly Vector2[] Offsets = { Vector2.zero, new Vector2(0.25f, 0f), new Vector2(-0.25f, 0f), new Vector2(0f, 0.25f), new Vector2(0f, -0.25f) };

        private static bool TryModule(Module m, IEnumerable<RoomVolume> volumes, PlayerAvatar host, CapsuleCollider col, Vector3 off,
            int roomMask, int floorMask, int bodyMask, List<Vector3> mines, out Vector3 pos)
        {
            pos = default;
            foreach (var rv in volumes)
            {
                foreach (var box in rv.GetComponentsInChildren<BoxCollider>())
                {
                    if (box == null) continue;
                    var tr = box.transform;
                    Vector3 half = Vector3.Scale(box.size * 0.5f, new Vector3(Mathf.Abs(tr.lossyScale.x), Mathf.Abs(tr.lossyScale.y), Mathf.Abs(tr.lossyScale.z)));
                    foreach (var o in Offsets)
                    {
                        Vector3 c = tr.TransformPoint(box.center + new Vector3(box.size.x * o.x, 0f, box.size.z * o.y));
                        if (!Physics.Raycast(c, Vector3.down, out var hit, half.y + 1f, floorMask, QueryTriggerInteraction.Ignore)) continue;
                        if (hit.normal.y < 0.75f) continue;
                        if (!NavMeshProbe.Sample(hit.point, 0.5f, out var nav)) continue;
                        Vector3 d = nav - hit.point;
                        d.y = 0f;
                        if (d.sqrMagnitude > 0.16f) continue;
                        Vector3 ground = hit.point + Vector3.up * 0.05f;
                        if (!SpotOk(m, ground, host, col, off, roomMask, bodyMask, mines)) continue;
                        pos = ground;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool SpotOk(Module m, Vector3 ground, PlayerAvatar host, CapsuleCollider col, Vector3 off, int roomMask, int bodyMask, List<Vector3> mines)
        {
            foreach (var mine in mines) if ((mine - ground).sqrMagnitude < MineDistance * MineDistance) return false;

            // Exactly the joiner's test (acs/RoomVolumeCheck.cs:71-73, 184), then the same with a margin.
            SemiFunc.CapsuleColliderGetWorldPoints(col, ground + off, out var p0, out var p1, out var r);
            var exact = Physics.OverlapCapsule(p0, p1, r, roomMask, QueryTriggerInteraction.Collide);
            if (exact.Length == 0 || !OneModule(exact, m)) return false;
            if (!OneModule(Physics.OverlapCapsule(p0, p1, r + Margin, roomMask, QueryTriggerInteraction.Collide), m)) return false;

            // Room to stand (same shape as NearHostSpawn.HasRoom): no wall, player or physics object, so nothing is pushed.
            float radius = 0.4f, height = 1.8f;
            var stand = PlayerCollisionStand.instance;
            if (stand != null && stand.Collider != null) { radius = stand.Collider.radius; height = stand.Collider.height; }
            radius += 0.1f;
            Vector3 a = ground + Vector3.up * (radius + 0.1f);
            Vector3 b = ground + Vector3.up * Mathf.Max(height - radius, radius + 0.1f);
            var self = host.transform.parent != null ? host.transform.parent : host.transform;
            foreach (var c in Physics.OverlapCapsule(a, b, radius, bodyMask, QueryTriggerInteraction.Ignore))
                if (c != null && !c.transform.IsChildOf(self)) return false;
            return true;
        }

        // Every hit resolves (like the joiner, :96-100) to a volume of module m that has a map module there (not truck,
        // extraction or start room, acs/RoomVolume.cs:95); RoomVolume.MapModule is one per Module (acs/Map.cs:555-563).
        private static bool OneModule(Collider[] hits, Module m)
        {
            foreach (var h in hits)
            {
                if (h == null) continue;
                var rv = h.transform.GetComponent<RoomVolume>();
                if (rv == null) rv = h.transform.GetComponentInParent<RoomVolume>();
                if (rv == null || rv.Module != m || rv.Truck || rv.Extraction || m.StartRoom) return false;
            }
            return true;
        }
    }
}
