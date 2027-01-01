using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Cache;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Item 18 (docs/vanilla-sync-research.md), policy exception 2: prop-switch decor for a vanilla joiner.
    //
    // ValuablePropSwitch.Setup shows ValuableParent when any of its children is an active ValuableObject/CosmeticWorldObject,
    // else PropParent (acs/ValuablePropSwitch.cs Setup). The children get there in ValuableVolume.Setup, which re-parents the
    // first entry of ValuableDirector.valuableList (or RoundDirector.cosmeticWorldObjects) with the volume's type whose
    // spawnPosition lies within 0.1 m of the volume (acs/ValuableVolume.cs Setup). Both run once, in the joiner's
    // VolumesAndSwitchSetupRoutine, which our VolumesStep (InScene 450) starts. spawnPosition is the Awake position, the
    // instantiate position (acs/ValuableObject.cs, acs/CosmeticWorldObject.cs Awake), and valuables spawn at the volume
    // (acs/ValuableDirector.cs, InstantiateRoomObject at _volume.transform.position). So a valuable the host still has, even
    // carried away, matches on the joiner (its cached 202 spawns it at the volume); one the host destroyed is not in the
    // joiner's cache, and the joiner's switch shows decor and colliders nobody else has.
    //
    // Fix: just before W3, re-create such a destroyed valuable on the joiner only, from its recorded 202 with the same view
    // ids and position (InstantiateRecorder), so the joiner's switch sees it; destroy it again (raw 204, joiner only) when
    // the joiner reports VolumesAndSwitchReadyRPC, or at the latest before the loading screen is released (890 < 900).
    // - valuableList / cosmeticWorldObjects are filled in Start, not Awake, and W3's routine runs its first volumes inside
    //   the RPC. The ghosts therefore go out first and W3 waits GapSeconds, so they normally land in an earlier frame. If a
    //   hitch dispatches both in one frame the ghost is simply not seen: the joiner gets decor, as without this fix.
    // - Side effects on the joiner while it exists: Start bumps valuableSpawnAmount (SetupClient only waits for it to reach
    //   the cached target, so one more is harmless), DollarValueSet does nothing off the master, and the 204 path is
    //   RemoveInstantiatedGO(localOnly) (pun/PhotonNetwork.cs case 204). PhysGrabObject.OnDestroy only touches the haul list.
    // - Ids: the host's room ids cycle (AllocateViewID skips only ids in use), so a ghost's ids may be handed out while it
    //   lives. AllocateGuard then destroys that ghost first; the 204 precedes the new object's 202 on the same reliable channel.
    // - Never cached, nothing sent to anyone but the joiner, nothing at all without a destroyed valuable under a switch.
    // A modded joiner (hello seen) is skipped: PropSwitchStep (860) gives it the exact switch states.
    internal static class PropSwitchGhosts
    {
        internal const float GapSeconds = 0.5f;
        private const float MaxLifeSeconds = 6f;
        private const float Tolerance = 0.1f; // ValuableVolume.Setup

        internal sealed class Ghost
        {
            internal int Actor;
            internal int Level;
            internal int Id;
            internal int[] Ids;
            internal string Prefab;
            internal float SentAt;
        }

        private static readonly List<Ghost> Live = new List<Ghost>();

        static PropSwitchGhosts()
        {
            JoinTracker.NewLevel += Live.Clear; // the joiner's scene went with the level; never 204 into the next one
            JoinTracker.Dropped += e => Live.RemoveAll(g => g.Actor == e.Actor);
            // The joiner's scene restarted: the ghosts went with it, and their ids may be something else there now.
            JoinTracker.SignalsReset += e => Live.RemoveAll(g => g.Actor == e.Actor);
        }

        internal static bool Enabled(JoinEntry e) =>
            Net.IsHost && Cfg.PropSwitchGhost != null && Cfg.PropSwitchGhost.Value && e != null && !e.Modded && !e.SkipModuleReplay;

        internal static bool AnyFor(int actor) => Live.Exists(g => g.Actor == actor);

        internal static float LastSentAt(int actor)
        {
            float t = -1f;
            foreach (var g in Live) if (g.Actor == actor && g.SentAt > t) t = g.SentAt;
            return t;
        }

        /// <summary>Picks and sends the ghosts for this joiner. Returns how many were sent.</summary>
        internal static int Send(JoinEntry e)
        {
            Expire();
            var vd = ValuableDirector.instance;
            var rd = RoundDirector.instance;
            if (vd == null || rd == null || !vd.setupComplete) return 0;
            var destroyed = InstantiateRecorder.DestroyedSwitchFillers();
            if (destroyed.Count == 0) return 0;

            // Ids the joiner may still hear about: a W4 destroy replay (ChildDestroys, InScene 500) for one of them would
            // destroy the ghost early.
            var replayed = new HashSet<int>();
            foreach (var r in ChildDestroyLog.Snapshot()) replayed.Add(r.ViewId);

            var used = new HashSet<int>();
            int mask = SemiFunc.LayerMaskGetPlayersAndPhysObjects();
            int sent = 0;
            foreach (var sw in UnityEngine.Object.FindObjectsByType<ValuablePropSwitch>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                // Only switches that show the valuable side here: a switch that shows decor on the host does so on the joiner.
                if (sw == null || !sw.SetupComplete || sw.ValuableParent == null || !sw.ValuableParent.activeInHierarchy) continue;
                var volumes = sw.ValuableParent.GetComponentsInChildren<ValuableVolume>(false);
                if (volumes.Length == 0 || AnyLiveFiller(volumes, vd, rd)) continue;

                foreach (var vol in volumes)
                {
                    int pick = -1;
                    for (int i = 0; i < destroyed.Count; i++)
                    {
                        var (id, ev) = destroyed[i];
                        if (used.Contains(id) || !(ev[(byte)1] is Vector3 pos) || Vector3.Distance(pos, vol.transform.position) >= Tolerance) continue;
                        if (!IdsFree(id, ev, replayed)) continue;
                        pick = i;
                        break;
                    }
                    if (pick < 0) continue;
                    // Something in the spot now (a dropped item, a player): a ghost there would push it on the joiner.
                    if (vol.OverlapBoxCheck(mask).Length > 0) { Log.Debug($"[18] switch at {sw.transform.position}: spot taken, no ghost"); break; }

                    var (gid, gev) = destroyed[pick];
                    gev[(byte)6] = PhotonNetwork.ServerTimestamp; // everything else as recorded, position included
                    if (!Net.RawEvent(202, gev, e.Player)) return sent;
                    used.Add(gid);
                    Live.Add(new Ghost
                    {
                        Actor = e.Actor, Level = JoinTracker.LevelSerial, Id = gid, Ids = AllIds(gid, gev),
                        Prefab = gev[(byte)0] as string, SentAt = Time.realtimeSinceStartup,
                    });
                    sent++;
                    Log.Debug($"[18] ghost {gev[(byte)0]} ({gid}) for {e.Name} at {vol.transform.position}");
                    break; // one active child is enough for the whole switch
                }
            }
            if (sent > 0) Log.Info($"[18] {sent} prop-switch ghost(s) for {e.Name}");
            return sent;
        }

        /// <summary>Destroys this joiner's ghosts on the joiner (raw 204 by instantiation id).</summary>
        internal static void Despawn(int actor, string why)
        {
            int n = 0;
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                var g = Live[i];
                if (g.Actor != actor) continue;
                Live.RemoveAt(i);
                if (Kill(g)) n++;
            }
            if (n > 0) Log.Debug($"[18] removed {n} ghost(s) from actor {actor} ({why})");
        }

        /// <summary>A room view id was just handed out on the host: a ghost holding it must go first.</summary>
        internal static void OnAllocated(int viewId)
        {
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                var g = Live[i];
                if (Array.IndexOf(g.Ids, viewId) < 0) continue;
                Live.RemoveAt(i);
                Kill(g);
                Log.Info($"[18] ghost {g.Prefab} ({g.Id}) removed early from actor {g.Actor}: the host reused its view id {viewId}");
            }
        }

        /// <summary>Ghosts past their life (the joiner never reported its switch setup).</summary>
        internal static void Expire()
        {
            float now = Time.realtimeSinceStartup;
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                var g = Live[i];
                if (now - g.SentAt < MaxLifeSeconds) continue;
                Live.RemoveAt(i);
                Kill(g);
                Log.Debug($"[18] ghost {g.Prefab} ({g.Id}) expired on actor {g.Actor}");
            }
        }

        private static bool Kill(Ghost g)
        {
            if (g.Level != JoinTracker.LevelSerial) return false;
            var p = Net.PlayerByActor(g.Actor);
            return p != null && Net.RawEvent(204, new Hashtable { { (byte)0, g.Id } }, p);
        }

        private static bool AnyLiveFiller(ValuableVolume[] volumes, ValuableDirector vd, RoundDirector rd)
        {
            foreach (var vol in volumes)
            {
                if (vol == null) continue;
                var at = vol.transform.position;
                foreach (var v in vd.valuableList)
                    if (v != null && v.volumeType == vol.VolumeType && Vector3.Distance(v.spawnPosition, at) < Tolerance) return true;
                foreach (var c in rd.cosmeticWorldObjects)
                    if (c != null && c.valuableVolumeDebugDisplay != null && c.valuableVolumeDebugDisplay.VolumeType == vol.VolumeType
                        && Vector3.Distance(c.spawnPosition, at) < Tolerance) return true;
            }
            return false;
        }

        private static int[] AllIds(int id, Hashtable ev) => ev[(byte)4] is int[] ids && ids.Length > 0 ? (int[])ids.Clone() : new[] { id };

        private static bool IdsFree(int id, Hashtable ev, HashSet<int> replayed)
        {
            foreach (int v in AllIds(id, ev))
            {
                if (v == 0 || PhotonView.Find(v) != null || replayed.Contains(v) || Live.Exists(g => Array.IndexOf(g.Ids, v) >= 0)) return false;
            }
            return true;
        }
    }

    /// <summary>Item 18: sends the ghosts, then holds W3 (VolumesStep, 450) back by <see cref="PropSwitchGhosts.GapSeconds"/>.</summary>
    internal sealed class PropSwitchGhostStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 445;
        public string Name => "Level.PropSwitchGhosts";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!PropSwitchGhosts.Enabled(e)) yield break;
            int level = JoinTracker.LevelSerial;
            int sent = 0;
            yield return () =>
            {
                // Mirror VolumesStep: only when W3 will still go out to this joiner in this level.
                if (e.Spent($"W3:{level}") || !e.Once($"18:{level}")) return;
                sent = PropSwitchGhosts.Send(e);
            };
            if (sent == 0) yield break;
            float until = Time.realtimeSinceStartup + PropSwitchGhosts.GapSeconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }
    }

    /// <summary>Item 18: the last moment for the ghosts, before LoadingRelease (900) lifts the joiner's loading screen.</summary>
    internal sealed class PropSwitchGhostCleanupStep : ICatchUpStep
    {
        private const float WaitSeconds = 5f;

        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 890;
        public string Name => "Level.PropSwitchGhostsDone";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || !PropSwitchGhosts.AnyFor(e.Actor)) yield break;
            // Normally the joiner's VolumesAndSwitchReadyRPC has removed them by now; give its routine a little longer.
            float until = PropSwitchGhosts.LastSentAt(e.Actor) + PropSwitchGhosts.GapSeconds + WaitSeconds;
            while (PropSwitchGhosts.AnyFor(e.Actor) && Time.realtimeSinceStartup < until) yield return null;
            yield return () => PropSwitchGhosts.Despawn(e.Actor, "before the loading screen is released");
        }
    }

    // The joiner's switch setup is done (acs/ValuableDirector.cs VolumesAndSwitchSetupRoutine end, RpcTarget.MasterClient).
    [HarmonyPatch(typeof(ValuableDirector), "VolumesAndSwitchReadyRPC")]
    internal static class PropSwitchGhostReady
    {
        [HarmonyPostfix]
        private static void Postfix(PhotonMessageInfo _info)
        {
            try
            {
                if (!Net.IsHost || _info.Sender == null || _info.Sender.IsLocal) return;
                var je = JoinTracker.Get(_info.Sender);
                if (je != null && je.SceneLevel == JoinTracker.LevelSerial && je.VolumesReadyAt < 0f) je.VolumesReadyAt = Time.realtimeSinceStartup;
                PropSwitchGhosts.Despawn(_info.Sender.ActorNumber, "its switch setup is done");
                PropSwitchGhosts.Expire();
            }
            catch (Exception e) { Log.Warn("[18] ghost removal failed: " + e.GetBaseException().Message); }
        }
    }

    // Room ids only (owner 0): the host's own allocations for new room objects. Also expires ghosts, as a cheap tick.
    [LatePatch]
    [HarmonyPatch(typeof(PhotonNetwork), nameof(PhotonNetwork.AllocateViewID), typeof(int))]
    internal static class PropSwitchGhostAllocateGuard
    {
        [HarmonyPostfix]
        private static void Postfix(int ownerId, int __result)
        {
            try
            {
                if (ownerId != 0 || __result == 0 || !Net.IsHost) return;
                PropSwitchGhosts.OnAllocated(__result);
                PropSwitchGhosts.Expire();
            }
            catch (Exception e) { Log.Warn("[18] id guard failed: " + e.GetBaseException().Message); }
        }
    }
}
