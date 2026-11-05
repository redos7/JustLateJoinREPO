using System;
using System.Collections.Generic;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // E-P11 / X10: seat RPCs are All, MasterOnlyRPC and not buffered, so the joiner sees seated players as unseated.
    // Replays SetSeatGrabberRPC, then FinishSeatMountRPC when the host's seat is settled. Runs after Players.State so
    // the seated (tumbling) players are already tumbling on the joiner.
    internal sealed class SeatsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 130;
        public string Name => "Players.Seats";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            var mounts = UnityEngine.Object.FindObjectsByType<SemiMounting>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (var m in mounts)
            {
                if (m == null || m.seats == null) continue;
                for (int i = 0; i < m.seats.Length; i++)
                {
                    int seat = i;
                    yield return () => Mount(m, seat, e);
                }
            }

            if (ArenaRace.instance) yield break; // arena is closed to joiners; vehicle seats are race-managed there
            var vehicles = UnityEngine.Object.FindObjectsByType<ItemVehicle>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            foreach (var v in vehicles)
            {
                if (v == null || v.seats == null) continue;
                for (int i = 0; i < v.seats.Length; i++)
                {
                    int seat = i;
                    yield return () => Vehicle(v, seat, e);
                }
            }
        }

        // The receivers' SetSeatGrabberLocal/SetSeatGrabber dereference seatedPlayer.tumble, so it must be linked on the joiner.
        private static bool Seatable(PlayerAvatar p, JoinEntry e) =>
            p != null && !p.deadSet && !p.isDisabled && !PlayerLinks.OwnedBy(p, e.Player) && PlayerLinks.TumbleLinked(p);

        // acs/SemiMounting.cs:1127 SetSeatGrabberRPC(int, int), :1140 FinishSeatMountRPC(int, int); sent :972/:1018/:254.
        private static void Mount(SemiMounting m, int seat, JoinEntry e)
        {
            if (m == null || m.seats == null || seat >= m.seats.Length) return;
            var s = m.seats[seat];
            var p = s?.seatedPlayer;
            if (!Seatable(p, e)) return;
            PhotonView pv = m.photonView != null ? m.photonView : m.GetComponent<PhotonView>();
            int id = p.photonView.ViewID;
            if (!Net.Rpc(pv, "SetSeatGrabberRPC", e.Player, seat, id)) return;
            if (s.settledAtSeat) Net.Rpc(pv, "FinishSeatMountRPC", e.Player, seat, id);
        }

        // acs/ItemVehicle.cs:5623 SetSeatGrabberRPC(int, int), :5692 FinishSeatMountRPC(int, int); sent :5476/:5517/:2568.
        // The host's mountFinishTimer counts down from 6 while mounting and is zeroed by the finish (:2534-2547, :5700).
        private static void Vehicle(ItemVehicle v, int seat, JoinEntry e)
        {
            if (v == null || v.seats == null || seat >= v.seats.Length) return;
            var s = v.seats[seat];
            var p = s?.seatedPlayer;
            if (!Seatable(p, e)) return;
            PhotonView pv = v.photonView != null ? v.photonView : v.GetComponent<PhotonView>();
            int id = p.photonView.ViewID;
            if (!Net.Rpc(pv, "SetSeatGrabberRPC", e.Player, seat, id)) return;
            if (s.mountFinishTimer <= 0f) Net.Rpc(pv, "FinishSeatMountRPC", e.Player, seat, id);
        }
    }
}
