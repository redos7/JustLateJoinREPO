using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // A joiner links another player's death head / tumble only through the host's buffered SetupRPC(int avatarViewID)
    // (this build: acs/PlayerDeathHead.cs:411, :1789-1813; acs/PlayerTumble.cs:144, :181-201). The receiver resolves the
    // avatar with PhotonView.Find and SetActive(false)s the object when it finds none or its owner left the room. The
    // avatar's 202 always sits before that SetupRPC in the room cache (the owner instantiates its avatar, then the host
    // reacts to it), so every joiner links what the host linked. The host cannot ask the joiner, so it records the avatar
    // view id it actually sent: Setup() sends SetupRPC and calls SetupDone() in the same frame. The steamID no longer
    // plays any part in linking (older builds sent SetupRPC(string steamID); the old id-based repair is gone).
    internal static class PlayerLinks
    {
        private static readonly Dictionary<int, int> HeadAvatarView = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> TumbleAvatarView = new Dictionary<int, int>();
        private static readonly Dictionary<int, float> DeathSentAt = new Dictionary<int, float>();

        static PlayerLinks()
        {
            JoinTracker.NewLevel += Clear;
        }

        private static void Clear()
        {
            HeadAvatarView.Clear();
            TumbleAvatarView.Clear();
            DeathSentAt.Clear();
        }

        private static int AvatarViewId(PlayerAvatar a) => a != null && a.photonView != null ? a.photonView.ViewID : 0;

        internal static void RecordHead(PlayerDeathHead h)
        {
            if (h == null || h.playerAvatar == null) return;
            HeadAvatarView[h.GetInstanceID()] = AvatarViewId(h.playerAvatar);
        }

        internal static void RecordTumble(PlayerTumble t)
        {
            if (t == null || t.playerAvatar == null) return;
            TumbleAvatarView[t.GetInstanceID()] = AvatarViewId(t.playerAvatar);
        }

        private static bool? _headHooked, _tumbleHooked;

        private static bool Hooked(Type target, Type patchClass, ref bool? cache)
        {
            if (cache.HasValue) return cache.Value;
            try
            {
                MethodBase m = AccessTools.Method(target, "SetupDone");
                var info = m == null ? null : Harmony.GetPatchInfo(m);
                cache = info != null && info.Postfixes.Any(p => p.PatchMethod != null && p.PatchMethod.DeclaringType == patchClass);
            }
            catch { cache = false; }
            if (!cache.Value) Log.Warn($"{target.Name}.SetupDone hook is off; falling back to the host's setup flag for {target.Name} links");
            return cache.Value;
        }

        /// <summary>The joiner has this avatar's death head linked (the host sent SetupRPC with this avatar's view id).</summary>
        internal static bool HeadLinked(PlayerAvatar a)
        {
            int view = AvatarViewId(a);
            if (view == 0) return false;
            var h = a.playerDeathHead;
            if (h == null || h.photonView == null || h.playerAvatar != a) return false;
            if (!Hooked(typeof(PlayerDeathHead), typeof(RecordDeathHeadSetup), ref _headHooked)) return h.setup;
            return HeadAvatarView.TryGetValue(h.GetInstanceID(), out var sent) && sent == view;
        }

        /// <summary>
        /// <see cref="HeadLinked(PlayerAvatar)"/> for one joiner. The link no longer depends on anything a joiner can miss
        /// (the view id is fixed and the avatar's 202 is cached first), so this is the global test.
        /// </summary>
        internal static bool HeadLinked(PlayerAvatar a, JoinEntry e) => HeadLinked(a);

        /// <summary>The joiner has this avatar's tumble linked (tumble.playerAvatar set there).</summary>
        internal static bool TumbleLinked(PlayerAvatar a)
        {
            int view = AvatarViewId(a);
            if (view == 0) return false;
            var t = a.tumble;
            if (t == null || t.photonView == null || t.playerAvatar != a) return false;
            if (!Hooked(typeof(PlayerTumble), typeof(RecordTumbleSetup), ref _tumbleHooked)) return t.setup;
            return TumbleAvatarView.TryGetValue(t.GetInstanceID(), out var sent) && sent == view;
        }

        internal static void MarkDeathSent(int actor) => DeathSentAt[actor] = Time.realtimeSinceStartup;

        internal static bool LastDeathSent(int actor, out float t) => DeathSentAt.TryGetValue(actor, out t);

        /// <summary>Seconds a step waits for an owner's voice link before it gives up on lending that avatar's view ([44]).</summary>
        internal const float LendWait = 5f;

        /// <summary>
        /// [44] Frames to wait before lending <paramref name="a"/>'s view: until the host has its owner's voice link
        /// (Net.LendSafe) or <paramref name="until"/>. An owner that is still joining is not waited for: everything it
        /// sends itself reaches the joiner live, and the lend helpers refuse its view until it has joined.
        /// </summary>
        internal static IEnumerable<Action> AwaitLendable(PlayerAvatar a, float until)
        {
            while (a != null && a.photonView != null && !Net.LendSafe(a.photonView) && !JoinTracker.IsPending(a.photonView.Owner)
                   && Time.realtimeSinceStartup < until)
                yield return null;
        }

        /// <summary>
        /// Like Net.RpcAsOwner, but for receivers that check OwnerOnlyRPC against a different view than the one the
        /// RPC travels on (e.g. a head RPC checked against the avatar view). Lends <paramref name="ownerView"/> to the
        /// host on the joiner only, sends on <paramref name="sendView"/>, then restores the real owner there.
        /// </summary>
        internal static bool RpcAsOwnerOf(PhotonView ownerView, PhotonView sendView, string method, Player target, params object[] args)
        {
            if (!Net.IsHost || ownerView == null || ownerView.ViewID == 0 || sendView == null || !Net.InRoom(target)) return false;
            var owner = ownerView.Owner;
            int hostActor = PhotonNetwork.LocalPlayer.ActorNumber;
            if (owner == null || owner.ActorNumber == hostActor) return Net.Rpc(sendView, method, target, args);
            if (owner.ActorNumber == target.ActorNumber) return false; // the joiner's own view: it sends that itself
            if (!Net.LendSafe(ownerView)) // [44]: never across the owner's voice link (callers wait with AwaitLendable)
            {
                Log.Info($"not lending {ownerView.name} to {target.ActorNumber} for {method}: the host has not seen its owner's voice link yet");
                return false;
            }
            try
            {
                PhotonNetwork.OwnershipUpdate(new[] { ownerView.ViewID, hostActor }, target.ActorNumber);
                return Net.Rpc(sendView, method, target, args);
            }
            catch (Exception e)
            {
                Log.Warn($"owner-send {method} on {sendView.name} failed: {e.GetBaseException().Message}");
                return false;
            }
            finally
            {
                // Always hand the view back on the joiner, also when the send was refused.
                try { PhotonNetwork.OwnershipUpdate(new[] { ownerView.ViewID, owner.ActorNumber }, target.ActorNumber); }
                catch (Exception e) { Log.Warn($"restoring owner of {ownerView.name} failed: {e.GetBaseException().Message}"); }
            }
        }

        internal static bool OwnedBy(PlayerAvatar a, Player p)
        {
            if (a == null || p == null) return false;
            var pv = a.photonView;
            return pv != null && pv.Owner != null && pv.Owner.ActorNumber == p.ActorNumber;
        }

        /// <summary>Snapshot of every avatar except the joiner's own (its state is the joiner's to send).</summary>
        internal static List<PlayerAvatar> Others(JoinEntry e)
        {
            var gd = GameDirector.instance;
            if (gd == null || gd.PlayerList == null) return new List<PlayerAvatar>();
            return gd.PlayerList.Where(a => a != null && a.photonView != null && a.photonView.Owner != null && !OwnedBy(a, e.Player)).ToList();
        }
    }

    [HarmonyPatch(typeof(PlayerDeathHead), "SetupDone")]
    internal static class RecordDeathHeadSetup
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerDeathHead __instance)
        {
            if (Net.IsHost) PlayerLinks.RecordHead(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerTumble), "SetupDone")]
    internal static class RecordTumbleSetup
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerTumble __instance)
        {
            if (Net.IsHost) PlayerLinks.RecordTumble(__instance);
        }
    }
}
