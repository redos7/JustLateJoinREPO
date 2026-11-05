using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Host.Steps
{
    /// <summary>
    /// Item 3 (audit [30], E-P6; Cfg.HeadCosmeticsCache, policy exception 1): other players' death-head cosmetics for joiners.
    /// The owner buffers SetupCosmeticsRPC / SetupColors(All)RPC on its head's PlayerCosmetics view (AllBuffered,
    /// acs/PlayerCosmetics.cs:721-728, 875-912). The receivers check the sender against the head view's owner (the host)
    /// while the head is not set up, and against the avatar view's owner (the player) after (:1003-1063). A joiner replays
    /// the owner's copies before its head is set up (SetupRPC sits later in the cache), so it rejects them.
    /// When the host accepts an owner's head cosmetics, it appends its own copy with the same arguments: before setup the
    /// owner's copy is rejected and the host's passes, after setup the reverse. Same values either way; no ownership lend.
    /// The owner's own re-send removes every cached copy of its method without a sender filter (:727, 899-900, 910-911;
    /// pun/PhotonNetwork.cs:3338-3360), host copies included, and this postfix re-appends behind it.
    /// Players in the room get the host copy live: a set-up head rejects it silently (OwnerOnlyRPC logs only in debug
    /// builds, acs/SemiFunc.cs:3993-4008); a head not set up yet (another joiner still loading) applies the same values.
    /// Normal games: a few extra cached entries per head, no visible change. Key 9 makes the per-level wipe remove them.
    /// DeathHeadCosmeticsStep (Generated 160) stays as the lend-based fallback.
    /// </summary>
    internal static class DeathHeadCosmeticsCache
    {
        private const string Cosmetics = "SetupCosmeticsRPC";
        private const string Colors = "SetupColorsRPC";
        private const string ColorsAll = "SetupColorsAllRPC";

        // owner actor -> head cosmetics view ids that carry a host copy (for the removal when the owner leaves)
        private static readonly Dictionary<int, HashSet<int>> Heads = new Dictionary<int, HashSet<int>>();

        static DeathHeadCosmeticsCache()
        {
            JoinTracker.NewLevel += () => Heads.Clear();
        }

        /// <summary>
        /// The head view the host should copy for, or null. Re-derives vanilla's acceptance on the host (after setup the sender
        /// must own the avatar view), so a call the host rejected is never laundered into an accepted host copy.
        /// </summary>
        internal static PhotonView Accepted(PlayerCosmetics pc, PhotonMessageInfo info)
        {
            if (!Net.IsHost || Cfg.HeadCosmeticsCache == null || !Cfg.HeadCosmeticsCache.Value || pc == null) return null;
            if (pc.playerAvatarVisuals != null && pc.playerAvatarVisuals.isMenuAvatar) return null;
            var head = pc.deathHead;
            if (head == null || !head.setup || head.playerAvatar == null) return null;
            var avatarView = head.playerAvatar.photonView;
            var sender = info.Sender;
            if (avatarView == null || avatarView.Owner == null || sender == null || sender.IsLocal) return null;
            if (sender.ActorNumber != avatarView.Owner.ActorNumber) return null;
            var pv = pc.photonView != null ? pc.photonView : pc.GetComponent<PhotonView>();
            if (pv == null || pv.ViewID == 0 || !pv.IsMine) return null;
            return pv;
        }

        internal static void CopyCosmetics(PhotonView pv, Player owner, int[] cosmetics, bool forced)
        {
            Net.RemoveHostBuffered(pv.ViewID, Cosmetics);
            if (!Net.RpcBufferedOthers(pv, Cosmetics, (int[])cosmetics.Clone(), forced)) return;
            Remember(owner, pv);
        }

        internal static void CopyColors(PhotonView pv, Player owner, string method, object arg)
        {
            // Mirror the owner: both colour methods go, then the one it used.
            Net.RemoveHostBuffered(pv.ViewID, ColorsAll);
            Net.RemoveHostBuffered(pv.ViewID, Colors);
            if (!Net.RpcBufferedOthers(pv, method, arg)) return;
            Remember(owner, pv);
        }

        private static void Remember(Player owner, PhotonView pv)
        {
            if (!Heads.TryGetValue(owner.ActorNumber, out var views)) Heads[owner.ActorNumber] = views = new HashSet<int>();
            views.Add(pv.ViewID);
        }

        /// <summary>The owner left: drop the host copies of that owner's heads (never a null method: that would also remove SetupRPC).</summary>
        internal static void OwnerLeft(Player owner)
        {
            if (owner == null || !Heads.TryGetValue(owner.ActorNumber, out var views)) return;
            Heads.Remove(owner.ActorNumber);
            if (!Net.IsHost) return;
            foreach (int id in views)
            {
                Net.RemoveHostBuffered(id, Cosmetics);
                Net.RemoveHostBuffered(id, ColorsAll);
                Net.RemoveHostBuffered(id, Colors);
            }
        }
    }

    // acs/PlayerCosmetics.cs:1002-1021, SetupCosmeticsRPC(int[] _cosmeticEquipped, bool _forced, PhotonMessageInfo _info)
    [HarmonyPatch(typeof(PlayerCosmetics), "SetupCosmeticsRPC")]
    internal static class DeathHeadCosmeticsCacheCosmetics
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerCosmetics __instance, int[] _cosmeticEquipped, bool _forced, PhotonMessageInfo _info)
        {
            if (_cosmeticEquipped == null) return;
            var pv = DeathHeadCosmeticsCache.Accepted(__instance, _info);
            if (pv != null) DeathHeadCosmeticsCache.CopyCosmetics(pv, _info.Sender, _cosmeticEquipped, _forced);
        }
    }

    // acs/PlayerCosmetics.cs:1023-1042, SetupColorsRPC(int[] _colors, PhotonMessageInfo _info)
    [HarmonyPatch(typeof(PlayerCosmetics), "SetupColorsRPC")]
    internal static class DeathHeadCosmeticsCacheColors
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerCosmetics __instance, int[] _colors, PhotonMessageInfo _info)
        {
            if (_colors == null) return;
            var pv = DeathHeadCosmeticsCache.Accepted(__instance, _info);
            if (pv != null) DeathHeadCosmeticsCache.CopyColors(pv, _info.Sender, "SetupColorsRPC", (int[])_colors.Clone());
        }
    }

    // acs/PlayerCosmetics.cs:1044-1063, SetupColorsAllRPC(int _updatedColor, PhotonMessageInfo _info)
    [HarmonyPatch(typeof(PlayerCosmetics), "SetupColorsAllRPC")]
    internal static class DeathHeadCosmeticsCacheColorsAll
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerCosmetics __instance, int _updatedColor, PhotonMessageInfo _info)
        {
            var pv = DeathHeadCosmeticsCache.Accepted(__instance, _info);
            if (pv != null) DeathHeadCosmeticsCache.CopyColors(pv, _info.Sender, "SetupColorsAllRPC", _updatedColor);
        }
    }

    // The master destroys a leaver's head (acs/NetworkManager.cs:250-281), which normally clears its cache too; this only
    // makes sure no host copy outlives its owner.
    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.OnPlayerLeftRoom))]
    internal static class DeathHeadCosmeticsCacheLeave
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(Player otherPlayer) => DeathHeadCosmeticsCache.OwnerLeft(otherPlayer);
    }
}
