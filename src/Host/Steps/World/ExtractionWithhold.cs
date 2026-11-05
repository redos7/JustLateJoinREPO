using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    /// <summary>
    /// Item 8 (docs/vanilla-sync-research.md), withhold half. A joiner that gets a point's live StateSetRPCs while it is still
    /// loading, and then our catch-up on top, ends with the wrong taxReturn flag and counts a TaxReturn point twice; a
    /// point completed during the load keeps its inactive map floor. StateSetRPC only stores stateSetTo and Update applies
    /// it later (acs/ExtractionPoint.cs:2949-2972, 1580-1623), so two in one dispatch lose the first. The host's only sender
    /// is ExtractionPoint.StateSet (master-only, :2928-2947): its <c>photonView.RPC("StateSetRPC", RpcTarget.All, newState)</c>
    /// is transpiled into <see cref="Send"/>, which (Cfg.ExtractionReplay, non-shop, group-0 view, some pending joiner not
    /// released for that point) splits it with Net.TargetedFanout: every other player gets a targeted copy in the same order,
    /// the host runs it locally as before, and the held-back joiners get nothing. WorldExtractionStep then rebuilds each
    /// point in the right order and releases it in the same action as its last replay, so every later live send lands
    /// after that replay. Everything else (activation, unlock, all-completed, haul goal, surplus) stays live.
    ///
    /// Normal games: no pending joiner and no open record, so <see cref="Send"/> runs the original call unchanged.
    /// Only the call in StateSet is replaced; the single-player branch and every other RPC are untouched.
    /// Never double counts: a held-back Complete/TaxReturn never reached the joiner; the step replays at most one Complete
    /// per point (<see cref="CompleteSent"/>) and only when <see cref="Seen"/> says the joiner did not get it live.
    /// </summary>
    internal static class ExtractionWithhold
    {
        private const string Method = "StateSetRPC";
        /// <summary>A record whose joiner finished joining and whose step never started is released after this (bug path).</summary>
        private const float OrphanSeconds = 30f;

        private sealed class Rec
        {
            internal int Actor;
            internal int Level;
            internal bool AllReleased;
            internal bool Stepping;
            internal float LastPendingSeen;
            internal readonly HashSet<int> Released = new HashSet<int>();
            /// <summary>View id -> host realtime of the last StateSetRPC held back from this joiner (after the host's own clock mark).</summary>
            internal readonly Dictionary<int, float> WithheldAt = new Dictionary<int, float>();
            /// <summary>Points the catch-up sent a Complete to (it counts there). Never sent twice, whatever else happens.</summary>
            internal readonly HashSet<int> CompleteSent = new HashSet<int>();
        }

        private static readonly Dictionary<int, Rec> Recs = new Dictionary<int, Rec>();

        /// <summary>The transpiler found its one call site. Without it nothing is ever held back.</summary>
        internal static bool Patched;

        static ExtractionWithhold()
        {
            JoinTracker.NewLevel += () => Recs.Clear();
            JoinTracker.Dropped += e => { if (e != null) Recs.Remove(e.Actor); };
            // #8: the joiner reached a newer scene and its Generated stage runs again. Hold back again until that run has
            // rebuilt the points. Sent Completes and earlier hold-back times stay: a Complete that may have landed in either
            // scene is never sent again (an undercount at worst, never a double count).
            JoinTracker.SignalsReset += e =>
            {
                if (e == null || !Recs.TryGetValue(e.Actor, out var r) || r.Level != JoinTracker.LevelSerial) return;
                r.AllReleased = false;
                r.Released.Clear();
            };
        }

        /// <summary>Runs the static constructor (from WorldExtractionStep's constructor, before any join).</summary>
        internal static void Init() { }

        private static bool On => Cfg.ExtractionReplay != null && Cfg.ExtractionReplay.Value;

        private static Rec Find(int actor) =>
            Recs.TryGetValue(actor, out var r) && r.Level == JoinTracker.LevelSerial ? r : null;

        private static Rec Ensure(int actor)
        {
            var r = Find(actor);
            if (r != null) return r;
            r = new Rec { Actor = actor, Level = JoinTracker.LevelSerial, LastPendingSeen = Time.realtimeSinceStartup };
            Recs[actor] = r;
            return r;
        }

        private static int ViewId(ExtractionPoint p)
        {
            if (p == null) return 0;
            var pv = p.photonView;
            if (pv == null) pv = p.GetComponent<PhotonView>();
            return pv != null ? pv.ViewID : 0;
        }

        // ---- live side ---------------------------------------------------------------------------------------------

        /// <summary>Hold this send back from <paramref name="p"/>? Opens the joiner's record on first use while it is pending.</summary>
        private static bool Withheld(Player p, int viewId, float now)
        {
            if (p == null) return false;
            var r = Find(p.ActorNumber);
            bool pending = JoinTracker.Get(p) != null;
            if (r == null)
            {
                if (!pending) return false;
                r = Ensure(p.ActorNumber);
            }
            if (pending) r.LastPendingSeen = now;
            if (r.AllReleased || r.Released.Contains(viewId)) return false;
            // Bug path only: the joiner finished joining and its catch-up never started in OrphanSeconds. Stop holding back.
            if (!pending && !r.Stepping && now - r.LastPendingSeen > OrphanSeconds)
            {
                r.AllReleased = true;
                Log.Warn($"extraction: stopped holding back states from {p.NickName}; its catch-up never ran");
                return false;
            }
            return true;
        }

        /// <summary>Replaces <c>photonView.RPC("StateSetRPC", RpcTarget.All, newState)</c> in ExtractionPoint.StateSet.</summary>
        internal static void Send(PhotonView pv, string method, RpcTarget target, object[] args)
        {
            bool sent = false;
            try
            {
                if (Candidate(pv, method, target))
                {
                    int viewId = pv.ViewID;
                    float now = Time.realtimeSinceStartup;
                    var held = new List<int>();
                    sent = Net.TargetedFanout(pv, method, p =>
                    {
                        if (!Withheld(p, viewId, now)) return false;
                        held.Add(p.ActorNumber);
                        return true;
                    }, args);
                    if (sent)
                    {
                        // After the local half: the host's own clock mark (WorldExtractionStateClockPatch) is <= this time.
                        float at = Time.realtimeSinceStartup;
                        foreach (int a in held)
                        {
                            var r = Find(a);
                            if (r != null) r.WithheldAt[viewId] = at;
                        }
                        if (held.Count > 0) Log.Debug($"extraction: held {pv.name} {ArgString(args)} back from {string.Join(", ", held)}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"extraction: state split failed{(sent ? "" : ", using the original send")}: {ex.GetBaseException().Message}");
            }
            if (!sent) pv.RPC(method, target, args);
        }

        private static bool Candidate(PhotonView pv, string method, RpcTarget target)
        {
            if (!On || !Net.IsHost || pv == null || pv.ViewID == 0 || pv.Group != 0) return false;
            if (method != Method || target != RpcTarget.All) return false;
            if (!JoinTracker.AnyPending && !Recs.Values.Any(r => r.Level == JoinTracker.LevelSerial && !r.AllReleased)) return false;
            if (SemiFunc.RunIsShop()) return false;
            var ep = pv.GetComponent<ExtractionPoint>();
            if (ep == null || ep.isShop) return false;
            // Nobody to hold back: the original send, exactly as without the mod.
            var room = PhotonNetwork.CurrentRoom;
            if (room == null) return false;
            float now = Time.realtimeSinceStartup;
            foreach (var p in room.Players.Values)
            {
                if (p == null || p.IsLocal || p.IsInactive) continue;
                if (Withheld(p, pv.ViewID, now)) return true;
            }
            return false;
        }

        private static string ArgString(object[] args) => args != null && args.Length > 0 && args[0] != null ? args[0].ToString() : "";

        // ---- catch-up side (WorldExtractionStep) --------------------------------------------------------------------

        /// <summary>
        /// The joiner got the live StateSetRPC the host ran at realtime <paramref name="t"/> on <paramref name="p"/>:
        /// JoinTracker.SeenLive, and not held back (a send at or before the point's last hold-back was not delivered).
        /// Equals WorldSync.SeenLive when nothing was ever held back from this joiner.
        /// </summary>
        internal static bool Seen(JoinEntry e, ExtractionPoint p, float t)
        {
            if (!WorldSync.SeenLive(e, t)) return false;
            var r = e != null ? Find(e.Actor) : null;
            return r == null || !r.WithheldAt.TryGetValue(ViewId(p), out float w) || t > w;
        }

        /// <summary>The step starts for this joiner: hold back from now on (a no-op when the switch is off).</summary>
        internal static void Begin(JoinEntry e)
        {
            if (e == null) return;
            var r = Find(e.Actor);
            if (r == null && On) r = Ensure(e.Actor);
            if (r != null) r.Stepping = true;
        }

        /// <summary>The step is over (finished, failed or aborted).</summary>
        internal static void End(JoinEntry e)
        {
            var r = e != null ? Find(e.Actor) : null;
            if (r != null) r.Stepping = false;
        }

        /// <summary>Later live sends for <paramref name="p"/> reach the joiner. Call in the same action as the point's last replay.</summary>
        internal static void Release(JoinEntry e, ExtractionPoint p)
        {
            var r = e != null ? Find(e.Actor) : null;
            int id = ViewId(p);
            if (r != null && id != 0 && r.Released.Add(id)) Log.Debug($"extraction: {p.name} live again for {e.Name}");
        }

        internal static bool Released(JoinEntry e, ExtractionPoint p)
        {
            var r = e != null ? Find(e.Actor) : null;
            return r == null || r.AllReleased || r.Released.Contains(ViewId(p));
        }

        /// <summary>A Complete was already sent to this joiner for this point by the catch-up.</summary>
        internal static bool CompleteSent(JoinEntry e, ExtractionPoint p)
        {
            var r = e != null ? Find(e.Actor) : null;
            return r != null && r.CompleteSent.Contains(ViewId(p));
        }

        /// <summary>
        /// Sends StateSetRPC(Complete) to the joiner unless it was sent before. Returns whether it went out. Opens the record
        /// even with the switch off, so the guard holds whatever the switch does later in the level.
        /// </summary>
        internal static bool SendComplete(JoinEntry e, ExtractionPoint p)
        {
            if (e == null || p == null) return false;
            int id = ViewId(p);
            var r = Ensure(e.Actor);
            if (id == 0 || r.CompleteSent.Contains(id)) return false;
            if (!Net.Rpc(p, Method, e.Player, ExtractionPoint.State.Complete)) return false;
            r.CompleteSent.Add(id);
            return true;
        }

        /// <summary>
        /// End of the step: releases every point not released yet. A point the step did not rebuild (only after an error,
        /// an abort, or a state it does not handle) gets its Complete if the host has it and the joiner missed it; any other
        /// state is left to the next live send (what the joiner had without this feature).
        /// </summary>
        internal static void ReleaseAll(JoinEntry e, IEnumerable<ExtractionPoint> points)
        {
            try
            {
                var r = e != null ? Find(e.Actor) : null;
                if (r == null || r.AllReleased) return;
                // Not while the level is ending: the joiner is about to load the next one.
                if (points != null && Net.IsHost && Net.InRoom(e.Player) && JoinTracker.HostSteady())
                {
                    foreach (var p in points)
                    {
                        // Only points with a held-back send: anything else got today's catch-up. Never in the shop, where
                        // Complete runs ThiefPunishment (nothing is held back there anyway).
                        if (p == null || p.isShop || r.Released.Contains(ViewId(p)) || !r.WithheldAt.ContainsKey(ViewId(p))) continue;
                        if (p.currentState == ExtractionPoint.State.Complete && !Seen(e, p, WorldExtractionClock.CompletedAt(p))
                            && SendComplete(e, p))
                            Log.Info($"extraction: {p.name} released for {e.Name} with its Complete");
                        else
                            Log.Info($"extraction: {p.name} ({p.currentState}) released for {e.Name} without a replay");
                    }
                }
                r.AllReleased = true;
            }
            catch (Exception ex)
            {
                Log.Warn("extraction: release failed: " + ex.GetBaseException().Message);
                var r = e != null ? Find(e.Actor) : null;
                if (r != null) r.AllReleased = true;
            }
        }
    }

    /// <summary>
    /// Item 8: routes StateSet's one <c>photonView.RPC("StateSetRPC", RpcTarget.All, ...)</c> through ExtractionWithhold.Send
    /// (same stack shape: pv, method, target, args). Any other shape stays vanilla, and nothing is held back.
    /// </summary>
    [HarmonyPatch(typeof(ExtractionPoint), "StateSet")]
    internal static class ExtractionStateSetWithholdPatch
    {
        private static readonly MethodInfo Rpc = AccessTools.Method(typeof(PhotonView), nameof(PhotonView.RPC), new[] { typeof(string), typeof(RpcTarget), typeof(object[]) });
        private static readonly MethodInfo Replacement = AccessTools.Method(typeof(ExtractionWithhold), nameof(ExtractionWithhold.Send));

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            ExtractionWithhold.Init();
            var list = new List<CodeInstruction>(instructions);
            var hits = new List<int>();
            for (int i = 0; i < list.Count; i++)
            {
                if (Rpc == null || !list[i].Calls(Rpc)) continue;
                // The method name is loaded a few instructions before the call (pv, "StateSetRPC", 0, new object[]{ state }).
                bool named = false;
                for (int j = Math.Max(0, i - 12); j < i; j++)
                {
                    if (list[j].opcode == OpCodes.Ldstr && list[j].operand is string s && s == "StateSetRPC") named = true;
                }
                if (named) hits.Add(i);
            }
            // Only the exact shape of this build; anything else stays vanilla (and nothing is ever held back).
            if (hits.Count == 1 && Replacement != null)
            {
                list[hits[0]].opcode = OpCodes.Call;
                list[hits[0]].operand = Replacement;
                ExtractionWithhold.Patched = true;
            }
            else
            {
                ExtractionWithhold.Patched = false;
                Log.Warn($"extraction: found {hits.Count} StateSetRPC sends in ExtractionPoint.StateSet (expected 1); live extraction states are not held back from joiners");
            }
            return list;
        }
    }
}
