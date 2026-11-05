using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Client
{
    // E-P6 / audit [30], [35]: a head's SetupCosmeticsRPC / SetupColorsRPC / SetupColorsAllRPC (sent AllBuffered by the
    // avatar's owner) check OwnerOnlyRPC against the head's own host-owned view until deathHead.setup is true, and
    // against the avatar view after (acs/PlayerCosmetics.cs:1002-1063). On a late joiner the cached copies can be
    // dispatched in the same loop as SetupRPC, before SetupClient finished (acs/PlayerDeathHead.cs:423-439), so another
    // player's head is rejected for good: no cosmetics, default colours after the 10 s failsafe.
    // Hold such calls until setup is true, then apply them only if the sender owns the avatar (the vanilla check
    // after setup). Calls vanilla accepts right now (setup done, or sent by the head's owner) are never touched, and
    // nothing runs on the host or outside a late join. The host also resends these values (DeathHeadCosmeticsStep, for
    // vanilla joiners); that copy comes from the head view's owner, so it is never held here, and both carry the same values.
    internal static class DeathHeadCosmetics
    {
        private const float MaxWait = 15f;

        private sealed class Held
        {
            internal int[] Cosmetics;
            internal bool Forced;
            internal Player CosmeticsSender;
            internal bool HasCosmetics;

            // SetupColorsRPC and SetupColorsAllRPC replace each other (RemoveBufferedRPCs pairs, acs/PlayerCosmetics.cs:899-912).
            internal int[] Colors;
            internal bool IsColorAll;
            internal int ColorAll;
            internal Player ColorsSender;
            internal bool HasColors;
        }

        private static readonly Dictionary<PlayerCosmetics, Held> Pending = new Dictionary<PlayerCosmetics, Held>();

        static DeathHeadCosmetics()
        {
            JoinTracker.NewLevel += () => Pending.Clear();
        }

        /// <summary>The call would be rejected now only because the head is not set up yet.</summary>
        private static bool ShouldHold(PlayerCosmetics pc, PhotonMessageInfo info)
        {
            if (pc == null || Net.IsHost || !ClientState.MaybeLate || info.Sender == null) return false;
            var head = pc.deathHead;
            if (head == null || head.setup || !pc.isActiveAndEnabled) return false;
            if (pc.playerAvatarVisuals != null && pc.playerAvatarVisuals.isMenuAvatar) return false;
            var own = pc.photonView;
            return own != null && info.Sender != own.Owner;
        }

        private static Held Slot(PlayerCosmetics pc, out bool started)
        {
            started = Pending.TryGetValue(pc, out var h);
            if (!started) Pending[pc] = h = new Held();
            return h;
        }

        // A call vanilla accepts after setup is newer than anything held: never let the flush overwrite it.
        private static void Superseded(PlayerCosmetics pc, bool cosmetics)
        {
            if (pc == null || Pending.Count == 0 || !Pending.TryGetValue(pc, out var h)) return;
            if (pc.deathHead == null || !pc.deathHead.setup) return;
            if (cosmetics) h.HasCosmetics = false;
            else h.HasColors = false;
        }

        internal static bool HoldCosmetics(PlayerCosmetics pc, int[] cosmetics, bool forced, PhotonMessageInfo info)
        {
            if (!ShouldHold(pc, info)) { Superseded(pc, cosmetics: true); return false; }
            var h = Slot(pc, out bool started);
            h.Cosmetics = cosmetics == null ? null : (int[])cosmetics.Clone();
            h.Forced = forced;
            h.CosmeticsSender = info.Sender;
            h.HasCosmetics = true;
            return Start(pc, started);
        }

        internal static bool HoldColors(PlayerCosmetics pc, int[] colors, bool isColorAll, int colorAll, PhotonMessageInfo info)
        {
            if (!ShouldHold(pc, info)) { Superseded(pc, cosmetics: false); return false; }
            var h = Slot(pc, out bool started);
            h.Colors = colors == null ? null : (int[])colors.Clone();
            h.IsColorAll = isColorAll;
            h.ColorAll = colorAll;
            h.ColorsSender = info.Sender;
            h.HasColors = true;
            return Start(pc, started);
        }

        private static bool Start(PlayerCosmetics pc, bool started)
        {
            if (started) return true;
            try
            {
                // On the plugin object, not the head: deactivating the head would kill the wait and strand the entry,
                // and every later call for it would then be swallowed until NewLevel.
                if (Plugin.Instance == null) throw new InvalidOperationException("no plugin instance");
                Plugin.Instance.StartCoroutine(Flush(pc));
                return true;
            }
            catch (Exception e)
            {
                // Could not wait: let vanilla handle this call as before.
                Pending.Remove(pc);
                Log.Debug("client: death-head cosmetics deferral failed: " + e.Message);
                return false;
            }
        }

        private static IEnumerator Flush(PlayerCosmetics pc)
        {
            float until = Time.realtimeSinceStartup + MaxWait;
            while (pc != null && pc.deathHead != null && !pc.deathHead.setup && Time.realtimeSinceStartup < until) yield return null;

            // Always reached, so the entry never outlives its wait (a destroyed pc is still the same key).
            if (!Pending.TryGetValue(pc, out var h)) yield break;
            Pending.Remove(pc);
            if (pc == null) yield break;
            try
            {
                var head = pc.deathHead;
                if (head == null || !head.setup || head.playerAvatar == null || head.playerAvatar.photonView == null) yield break;
                // Same rule as the RPCs once setup is true: only the avatar's owner may set its head's looks.
                var owner = head.playerAvatar.photonView.Owner;
                if (owner == null) yield break;
                // Cosmetics before colours, the order the owner sends them in.
                if (h.HasCosmetics && h.CosmeticsSender == owner) pc.SetupCosmeticsLogic(h.Cosmetics, h.Forced);
                if (h.HasColors && h.ColorsSender == owner)
                {
                    if (h.IsColorAll) pc.SetupColorsAllLogic(h.ColorAll);
                    else pc.SetupColorsLogic(h.Colors);
                }
                Log.Debug($"client: applied {head.playerAvatar.playerName}'s death-head cosmetics after setup");
            }
            catch (Exception e) { Log.Debug("client: death-head cosmetics apply failed: " + e.Message); }
        }
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerCosmetics), "SetupCosmeticsRPC")]
    internal static class HoldDeathHeadCosmetics
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerCosmetics __instance, int[] _cosmeticEquipped, bool _forced, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try { return !DeathHeadCosmetics.HoldCosmetics(__instance, _cosmeticEquipped, _forced, _info); }
            catch (Exception e) { Log.Debug("client: SetupCosmeticsRPC hold failed: " + e.Message); return true; }
        }
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerCosmetics), "SetupColorsRPC")]
    internal static class HoldDeathHeadColors
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerCosmetics __instance, int[] _colors, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try { return !DeathHeadCosmetics.HoldColors(__instance, _colors, false, 0, _info); }
            catch (Exception e) { Log.Debug("client: SetupColorsRPC hold failed: " + e.Message); return true; }
        }
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerCosmetics), "SetupColorsAllRPC")]
    internal static class HoldDeathHeadColorsAll
    {
        [HarmonyPrefix]
        private static bool Prefix(PlayerCosmetics __instance, int _updatedColor, PhotonMessageInfo _info, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            try { return !DeathHeadCosmetics.HoldColors(__instance, null, true, _updatedColor, _info); }
            catch (Exception e) { Log.Debug("client: SetupColorsAllRPC hold failed: " + e.Message); return true; }
        }
    }
}
