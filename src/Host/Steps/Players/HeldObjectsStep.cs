using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // Audit [31]: objects other players were already holding when the joiner arrived. The grab list, the grabber's
    // link and the cart grab area are only sent on change and never buffered, so the joiner sees them unheld
    // (no beam, cart not pulled). Physics is the master's, so this is visual only.
    internal sealed class HeldObjectsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 140;
        public string Name => "Players.HeldObjects";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            float until = UnityEngine.Time.realtimeSinceStartup + PlayerLinks.LendWait;
            foreach (var o in WorldSync.All<PhysGrabObject>())
            {
                if (o == null || o.photonView == null || o.photonView.ViewID == 0) continue;
                foreach (var g in o.playerGrabbing.ToList())
                {
                    if (!Grabber(g, e)) continue;
                    // [44]: the grabber's view is the avatar's, and Held lends it.
                    foreach (var wait in PlayerLinks.AwaitLendable(g.playerAvatar, until)) yield return wait;
                    yield return () => Held(o, g, e);
                }
            }

            foreach (var area in WorldSync.All<PhysGrabObjectGrabArea>())
            {
                if (area == null || area.listOfAllGrabbers == null) continue;
                foreach (var g in area.listOfAllGrabbers.ToList())
                {
                    if (Grabber(g, e)) yield return () => Area(area, g, e);
                }
            }
        }

        // Another player's grabber whose view the joiner already has (pending joiners cannot hold anything).
        private static bool Grabber(PhysGrabber g, JoinEntry e) =>
            g != null && g.photonView != null && g.photonView.ViewID != 0 && g.photonView.Owner != null
            && g.photonView.Owner.ActorNumber != e.Actor && !JoinTracker.IsPending(g.photonView.Owner);

        private static void Held(PhysGrabObject o, PhysGrabber g, JoinEntry e)
        {
            if (o == null || !Grabber(g, e) || !o.playerGrabbing.Contains(g)) return;
            if (!g.grabbed || g.grabbedPhysGrabObject != o || g.grabRevision <= 0) return;
            int id = g.photonView.ViewID;
            // The grab started after the joiner was live: it got all of this itself (GrabPlayerAddRPC does not dedupe).
            if (WorldSync.SeenLive(e, o, GrabClock.Kind(id))) return;

            // The joiner's PhysGrabObject.Update drops any grabber whose own `grabbed` is false (acs/PhysGrabObject.cs:1949),
            // and only GrabLinkRPC sets that for a remote grabber. GrabLinkRPC(int, int, Vector3, Vector3, Vector3, int) is
            // sent on the object's view but checks OwnerOnlyRPC against the grabber's view (:2220-2228), so that is lent.
            // The host's copy holds the owner's last link (grabRevision, collider, local grab point).
            var point = o.transform.TransformPoint(g.localGrabPosition);
            if (!PlayerLinks.RpcAsOwnerOf(g.photonView, o.photonView, "GrabLinkRPC", e.Player,
                    id, g.grabbedPhysGrabObjectColliderID, point, g.cameraRelativeGrabbedForward, g.cameraRelativeGrabbedUp, g.grabRevision)) return;
            // GrabPlayerAddRPC(int): MasterOnlyRPC (:2295-2299), sent All by the master on grab start (:2290).
            Net.Rpc(o.photonView, "GrabPlayerAddRPC", e.Player, id);
            // PhysGrabBeamActivateRPC(): OwnerOnlyRPC on the grabber's own view (acs/PhysGrabber.cs:2645-2647). After the
            // link, so PhysGrabPointActivate sees grabbedObjectTransform. Plays the grab start sound once.
            if (g.physGrabBeamActive) Net.RpcAsOwner(g.photonView, "PhysGrabBeamActivateRPC", e.Player);
        }

        // AddToGrabbersList(int): MasterOnlyRPC, deduplicates itself (acs/PhysGrabObjectGrabArea.cs:161-170); the master
        // sends it Others only when a grabber enters the area (:200-207). The joiner's cart steers from this list.
        private static void Area(PhysGrabObjectGrabArea area, PhysGrabber g, JoinEntry e)
        {
            if (area == null || !Grabber(g, e) || !area.listOfAllGrabbers.Contains(g)) return;
            Net.Rpc(area.photonView, "AddToGrabbersList", e.Player, g.photonView.ViewID);
        }
    }

    // When the host's GrabPlayerAddRPC ran (RpcTarget.All runs locally too), per object and grabber, for [31] SeenLive.
    internal static class GrabClock
    {
        internal static string Kind(int grabberViewId) => "grab:" + grabberViewId;
    }

    [HarmonyPatch(typeof(PhysGrabObject), "GrabPlayerAddRPC")]
    internal static class GrabClockPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhysGrabObject __instance, int photonViewID)
        {
            if (Net.IsHost && __instance != null) WorldClock.Mark(__instance, GrabClock.Kind(photonViewID));
        }
    }
}
