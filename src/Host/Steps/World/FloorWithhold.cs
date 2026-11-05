using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Item 17 / [1][14] (Cfg.FloorWithhold): a breakable floor state that reaches a joiner before its level is generated
    // runs StateBreak at once (StateSetRPC calls StateMachine without the Generated check of Update/FixedUpdate,
    // acs/BreakableFloor.cs:70-84, 347-356) and throws at MapObject.Hide; World.Gimmicks then replays Break+Broken after
    // Generated, and a joiner that had applied the live one throws again on the destroyed trigger. The final state was
    // already right; this removes the exceptions and the double break effect.
    // The host's StateSet (private, master only, :250-263) sends StateSetRPC to All. While a joiner is loading (JoinTracker
    // entry, Phase < Generated, not Excluded) it is split with Net.TargetedFanout instead: that joiner gets no floor state at
    // all, everyone else (and the host's local half, sender = master so MasterOnlyRPC passes) gets the same message as
    // before, in the same order. Floors withheld in Break/Broken are recorded per joiner; World.Gimmicks replays them after
    // Generated (with its existing time test as the second reason) and forgets them. A joiner that is excluded before
    // Generated gets them at once instead (as today: it may still throw). With nobody loading the original runs untouched.
    // Phase alone decides, not JoinEntry.LevelSerial: that is only set at InScene, and the joiners still loading before it
    // are exactly the ones that throw. Phase is reset to Entered for carried-over entries at NewLevel.
    internal static class FloorWithhold
    {
        private static readonly Dictionary<(int actor, int level), HashSet<int>> Withheld = new Dictionary<(int, int), HashSet<int>>();
        private static readonly HashSet<int> Watching = new HashSet<int>();

        static FloorWithhold()
        {
            JoinTracker.NewLevel += () => { Withheld.Clear(); Watching.Clear(); };
            JoinTracker.Dropped += e =>
            {
                if (e == null) return;
                Withheld.Remove((e.Actor, JoinTracker.LevelSerial));
            };
        }

        // Runs the static constructor. WorldGimmickStep calls it when CatchUpRunner builds the steps, before any join.
        internal static void Init() { }

        /// <summary>The player is a joiner whose level is not generated yet: no floor state goes to them live.</summary>
        internal static bool Holds(Player p)
        {
            var e = JoinTracker.Get(p);
            return e != null && e.Phase < JoinPhase.Generated && !e.Excluded;
        }

        internal static bool AnyHeld()
        {
            foreach (var e in JoinTracker.Entries)
                if (e != null && e.Phase < JoinPhase.Generated && !e.Excluded && Net.InRoom(e.Player)) return true;
            return false;
        }

        internal static void Record(List<int> actors, int view)
        {
            int level = JoinTracker.LevelSerial;
            foreach (int a in actors)
            {
                if (!Withheld.TryGetValue((a, level), out var set)) Withheld[(a, level)] = set = new HashSet<int>();
                set.Add(view);
                if (Watching.Add(a) && Plugin.Instance != null) Plugin.Instance.StartCoroutine(Watch(a, level));
            }
        }

        /// <summary>The floor's state was withheld from this joiner in this level and not replayed yet.</summary>
        internal static bool Contains(JoinEntry e, int view) =>
            e != null && Withheld.TryGetValue((e.Actor, JoinTracker.LevelSerial), out var set) && set.Contains(view);

        internal static void Replayed(JoinEntry e, int view)
        {
            if (e != null && Withheld.TryGetValue((e.Actor, JoinTracker.LevelSerial), out var set)) set.Remove(view);
        }

        // Until the joiner reaches Generated (World.Gimmicks replays) or leaves. Excluded first: replay now.
        private static IEnumerator Watch(int actor, int level)
        {
            try
            {
                while (true)
                {
                    yield return new WaitForSecondsRealtime(0.5f);
                    if (!Net.IsHost || JoinTracker.LevelSerial != level || Net.PlayerByActor(actor) == null) yield break;
                    var e = JoinTracker.Get(actor);
                    if (e == null || e.Phase >= JoinPhase.Generated) yield break;
                    if (!e.Excluded) continue;
                    Flush(e, level);
                    yield break;
                }
            }
            finally
            {
                if (JoinTracker.LevelSerial == level) Watching.Remove(actor);
            }
        }

        private static void Flush(JoinEntry e, int level)
        {
            try
            {
                if (!Withheld.TryGetValue((e.Actor, level), out var set) || set.Count == 0) return;
                int sent = 0;
                foreach (int view in set)
                {
                    var pv = PhotonView.Find(view);
                    var f = pv != null ? pv.GetComponent<BreakableFloor>() : null;
                    if (f == null || (f.stateCurrent != BreakableFloor.State.Break && f.stateCurrent != BreakableFloor.State.Broken)) continue;
                    // Same pair as World.Gimmicks: Broken ends a duplicate Break at once.
                    Net.Rpc(f, "StateSetRPC", e.Player, BreakableFloor.State.Break);
                    if (Net.Rpc(f, "StateSetRPC", e.Player, BreakableFloor.State.Broken)) sent++;
                }
                set.Clear();
                if (sent > 0) Log.Info($"[1] {e.Name} timed out while loading; sent the {sent} floor break(s) held back from them");
            }
            catch (Exception ex) { Log.Debug("[1] floor flush: " + ex.GetBaseException().Message); }
        }
    }

    [HarmonyPatch(typeof(BreakableFloor), "StateSet")]
    internal static class FloorStateWithholdPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(BreakableFloor __instance, BreakableFloor.State _state, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            List<int> held;
            int view;
            try
            {
                // The original's own guard (master, a real change) and its multiplayer branch; anything else runs as is.
                if (__instance == null || Cfg.FloorWithhold == null || !Cfg.FloorWithhold.Value || !Net.IsHost || !GameManager.Multiplayer()) return true;
                if (_state == __instance.stateCurrent || !FloorWithhold.AnyHeld()) return true;
                var pv = __instance.GetComponent<PhotonView>();
                if (pv == null || pv.ViewID == 0) return true;
                view = pv.ViewID;
                held = new List<int>();
                var list = held;
                // Same argument as the game's send (the enum value, :256).
                if (!Net.TargetedFanout(pv, "StateSetRPC", p =>
                    {
                        if (!FloorWithhold.Holds(p)) return false;
                        list.Add(p.ActorNumber);
                        return true;
                    }, _state)) return true;
            }
            catch (Exception e)
            {
                Log.Warn("[1] floor state split failed, using the original send: " + e.GetBaseException().Message);
                return true;
            }
            // Sent: never fall back to the original from here (no duplicates).
            try
            {
                if (held.Count > 0 && (_state == BreakableFloor.State.Break || _state == BreakableFloor.State.Broken)) FloorWithhold.Record(held, view);
                if (held.Count > 0) Log.Debug($"[1] {__instance.name} {_state} held back from {held.Count} loading joiner(s)");
            }
            catch (Exception e) { Log.Debug("[1] floor withhold record: " + e.GetBaseException().Message); }
            return false;
        }
    }
}
