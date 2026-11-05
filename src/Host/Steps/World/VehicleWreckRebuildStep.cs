using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using LateJoin.Core;
using LateJoin.Host.Cache;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Item 12 (docs/vanilla-sync-research.md), policy exception 2: a vehicle the host wrecked before the join. The joiner's
    // cached copy cannot be wrecked silently: the last-stage effects are skipped only while vehicleExistenceTimer < 3, and
    // that timer only grows (acs/ItemVehicle.cs:1620, 3106-3109, 6562); on an old copy the step up spawns
    // explosionScript.Spawn(.., 1.5f, 100, 200, 45f) (:6604-6631), which can hurt the joiner's own player. So the host
    // destroys the joiner's copy locally (raw 204 to the joiner only: lookup by view id, RemoveInstantiatedGO(localOnly),
    // pun/PhotonNetwork.cs:4168-4181, 3090-3149) and re-creates it for the joiner only from the recorded 202
    // (InstantiateRecorder) with the same view ids, then sends battery 0 and the last stage. Same reliable channel, one
    // action, so all four land in order and inside the new copy's 3 s window, whichever side of its Start:
    // - battery before Start: Start's InitializeDestructionStates takes the last stage through the explosion-free
    //   SetDestructionStateLocal (:2704, 6334-6367, 6435-6513);
    // - stage before Start: currentDestructionStateIndex is -1, so no step up (:6563-6564), box hidden (:6625-6628);
    // - both after Start: vehicleExistenceTimer < 3, no effects.
    // The battery always precedes the stage, so "stage before Start, battery after" cannot happen.
    // InScene stage: the joiner is still generating behind its loading screen, exactly when its cached 202s are dispatched
    // (same instantiate path, MultiplayerPool vehicle paths are not spare/module paths, acs/MultiplayerPool.cs:20-44), and
    // the Generated steps that follow (Players.Seats 130, World.Batteries 510, World.ItemSticky 520, Valuables.Vehicles 760,
    // W15 999) reach the new copy by view id. The host's own serialization and RPCs reach it the same way.
    // Never cached; nothing is sent to anyone but the joiner; normal games (no joiner) send nothing.
    // A joiner that runs the mod gets the same rebuild (the host cannot tell); its ModChannel wreck list is then dropped.
    internal sealed class VehicleWreckRebuildStep : ICatchUpStep
    {
        // (actor, level) -> view ids rebuilt on that joiner in that level.
        private static readonly Dictionary<(int actor, int level), HashSet<int>> Rebuilt = new Dictionary<(int, int), HashSet<int>>();

        static VehicleWreckRebuildStep()
        {
            JoinTracker.NewLevel += Rebuilt.Clear;
        }

        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 460;
        public string Name => "World.VehicleWreckRebuild";

        /// <summary>The joiner got a freshly built, wrecked copy of this vehicle in this level: World.ItemSticky must not send
        /// last-1 (a step down repairs it with the comeback particle, acs/ItemVehicle.cs:6637-6675), and no wreck list is due.</summary>
        internal static bool Handled(JoinEntry e, ItemVehicle v)
        {
            if (e == null || v == null || v.photonView == null) return false;
            return Rebuilt.TryGetValue((e.Actor, JoinTracker.LevelSerial), out var ids) && ids.Contains(v.photonView.ViewID);
        }

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || Cfg.VehicleRebuild == null || !Cfg.VehicleRebuild.Value || ArenaRace.instance) yield break;
            foreach (var v in StickyUtil.All<ItemVehicle>())
            {
                if (!Eligible(v, e)) continue;
                yield return () =>
                {
                    if (Eligible(v, e)) Rebuild(v, e);
                };
            }
        }

        private static bool Eligible(ItemVehicle v, JoinEntry e)
        {
            if (!Net.IsHost || !Cfg.VehicleRebuild.Value || ArenaRace.instance) return false;
            if (!StickyUtil.Live(v) || !ValuableItemSync.Wrecked(v) || Handled(e, v)) return false;
            // Without a battery, Start's InitializeDestructionStates would put a stage that arrived first back to 0 (:6344-6352).
            if (v.GetComponent<ItemBattery>() == null) return false;
            // The joiner's scene is this level's, its cache (with the old copy) is ahead of anything sent now.
            if (e.Phase < JoinPhase.InScene || e.AwaitingHostGenerated || e.SceneLevel != JoinTracker.LevelSerial || e.LevelSerial != JoinTracker.LevelSerial) return false;
            if (!JoinTracker.HostGenerated()) return false;
            // Got the last stage live: its copy was younger than 3 s or it already shows the wreck.
            if (StickyUtil.SeenLive(e, v, VehicleWreckRecord.Key)) return false;

            var pv = v.photonView;
            // A master-owned room object: the joiner derives owner and controller from the id alone (no ownership state to lose).
            if (pv == null || pv.ViewID == 0 || !pv.IsRoomView || !pv.IsMine || pv.Owner == null || !pv.Owner.IsLocal) return false;
            if (pv.InstantiationId != pv.ViewID || !InstantiateRecorder.TryGet(pv.ViewID, out _)) return false;
            foreach (var child in v.GetComponentsInChildren<PhotonView>(true))
                if (child != null && child.InstantiationId != pv.ViewID) return false; // something else's view parented here

            // Riders and grabbers: the stale copy's OnDestroy clears seat visuals (acs/ItemVehicle.cs:2780-2799), and the
            // joiner's grab links to the old object would be lost.
            if (v.seats != null)
                foreach (var s in v.seats)
                    if (s != null && s.seatedPlayer != null) return false;
            var pgo = v.GetComponent<PhysGrabObject>();
            if (pgo != null && pgo.playerGrabbing != null && pgo.playerGrabbing.Count > 0) return false;
            return true;
        }

        private static void Rebuild(ItemVehicle v, JoinEntry e)
        {
            var pv = v.photonView;
            int id = pv.ViewID;
            if (!InstantiateRecorder.TryGet(id, out var ev)) return;
            // Current pose and a fresh timestamp; prefab, group, ids, data, level prefix and key 9 as recorded
            // (receiver: pun/PhotonNetwork.cs:1950-1991).
            var t = v.transform;
            ev[(byte)1] = t.position;
            ev[(byte)2] = t.rotation;
            ev[(byte)6] = PhotonNetwork.ServerTimestamp;

            if (!Net.RawEvent(204, new Hashtable { { (byte)0, id } }, e.Player)) return;
            if (!Net.RawEvent(202, ev, e.Player))
            {
                Log.Warn($"[12] rebuilding {v.name} ({id}) on {e.Name}: the instantiate failed after the destroy; they will not see it");
                return;
            }
            Mark(e, id);
            // Silent (acs/ItemBattery.cs:603-617, 672-678); the game's own send has this signature (:667). The battery sits on
            // the vehicle's own GameObject (ItemVehicle.Start: GetComponent<ItemBattery>).
            Net.Rpc(pv, "BatteryFullPercentChangeRPC", e.Player, 0, false, 0f, false);
            Net.Rpc(pv, "ChangeDestructionStateRPC", e.Player, v.destructionStates.Length - 1);
            Log.Info($"[12] rebuilt the wrecked {v.name} ({id}) for {e.Name}");
        }

        private static void Mark(JoinEntry e, int viewId)
        {
            var key = (e.Actor, JoinTracker.LevelSerial);
            if (!Rebuilt.TryGetValue(key, out var ids)) Rebuilt[key] = ids = new HashSet<int>();
            ids.Add(viewId);
        }
    }
}
