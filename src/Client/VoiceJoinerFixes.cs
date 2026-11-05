using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Steps;
using Photon.Pun;

namespace LateJoin.Client
{
    // [43], modded half (Host/Steps/Players/PlayerStateStep is the host half): a player who died before we joined and
    // whose death head never got linked for us. The host does not replay that death (PlayerDeathDone would throw at the
    // missing head, and ReviveRPC refuses a headless avatar, acs/PlayerAvatar.cs:1745-1749), so here the avatar stays
    // a standing ghost and its voice stays spatial: alive, we would hear the dead talk. The host sends us those avatars
    // instead and we move only their voice to the dead (spectate) mixer, as PlayerDeathDone does (:1605-1609). Nothing
    // else changes: no isDisabled, no hiding, no death effects, so a later revive needs nothing but the mixer back.
    // Only while this machine joined late; vanilla joiners keep the old behaviour.
    internal static class DeadVoices
    {
        // Avatars, not view ids: ids are reused by the next level's avatars. Destroyed avatars are pruned on add.
        private static readonly HashSet<PlayerAvatar> Moved = new HashSet<PlayerAvatar>();

        // The NetworkConnect.Start postfix below runs on every connect; registering again only replaces the handler.
        internal static void Init() => ModChannel.Register(PlayerStateStep.DeadVoices, OnDeadVoices);

        internal static bool IsMoved(PlayerAvatar a) => a != null && Moved.Contains(a);

        private static void OnDeadVoices(object payload)
        {
            if (!ClientState.MaybeLate || PhotonNetwork.IsMasterClient || !(payload is int[] ids)) return;
            Moved.RemoveWhere(x => x == null);
            foreach (int id in ids)
            {
                var pv = PhotonView.Find(id);
                var a = pv != null ? pv.GetComponent<PlayerAvatar>() : null;
                // Our own avatar never; one that died here live already went through PlayerDeathDone.
                if (a == null || a.isLocal || a.deadSet || a.isDisabled) continue;
                Moved.Add(a);
                Apply(a);
                Log.Info($"client: {a.playerName} died before we joined; moved their voice to the dead");
            }
        }

        /// <summary>Lobby (dead) mixer while marked, if the voice is linked yet; VoiceChatFetch below covers a late link.</summary>
        internal static void Apply(PlayerAvatar a)
        {
            if (a == null || !a.voiceChatFetched || a.voiceChat == null) return;
            a.voiceChat.ToggleMixer(_lobby: true);
        }

        /// <summary>A revive (or anything that makes them alive again): back to the normal mixer, as ReviveRPC does (:1788-1791).</summary>
        internal static void Release(PlayerAvatar a)
        {
            if (a == null || !Moved.Remove(a)) return;
            if (a.voiceChatFetched && a.voiceChat != null) a.voiceChat.ToggleMixer(_lobby: false);
            Log.Info($"client: {a.playerName} was revived; their voice is back with the living");
        }
    }


    // A voice link that lands after the host's message: VoiceChatFetch puts it on the normal mixer (:660-663).
    [ClientFix]
    [HarmonyPatch(typeof(PlayerAvatar), "VoiceChatFetch")]
    internal static class DeadVoicesLateLink
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (DeadVoices.IsMoved(__instance)) DeadVoices.Apply(__instance);
        }
    }

    // ReviveRPC returns at the missing head without touching the mixer; undo ours for any revive the master sent.
    [ClientFix]
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.ReviveRPC))]
    internal static class DeadVoicesRevive
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance, PhotonMessageInfo _info)
        {
            if (!DeadVoices.IsMoved(__instance) || !SemiFunc.MasterOnlyRPC(_info)) return;
            DeadVoices.Release(__instance);
        }
    }
}
