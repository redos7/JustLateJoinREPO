using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using LateJoin.Host.Steps;
using Photon.Pun;

namespace LateJoin.Client
{
    // [43], modded half (Host/Steps/Players/PlayerStateStep is the host half): a player who died before we joined and
    // whose death head never got linked for us. The host does not replay that death (ReviveRPC refuses a headless avatar,
    // acs/PlayerAvatar.cs:1766-1769, so a revive could not be undone there), so here the avatar stays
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


    // A voice link that lands after the host's message: VoiceChatFetch puts it on the normal mixer (acs/PlayerAvatar.cs:679-681).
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

    // Voice heard on the wrong mixer: replaying the room cache, a player who joined late in this level has their Voice 202
    // and their avatar's UpdateMyPlayerVoiceChat close together, so both can run in one PUN dispatch, before Unity runs the
    // new Voice object's Start. VoiceChatFetch then links it and moves it to the living (acs/PlayerAvatar.cs:646-684), and
    // Start moves it back to the lobby (dead/spectate) mixer (acs/PlayerVoiceChat.cs:476-493). Nothing moves it again while
    // that player lives, so a living us would not hear them. Undo Start's move only in exactly that order: the link already
    // ran, for a living, unspectated player, outside menus and the outro. In vanilla order (Start first) this never acts.
    // Vanilla joiners get the host half instead: Host/Steps/Players/VoiceMixerRepair.cs (skipped for modded joiners).
    [ClientFix]
    [HarmonyPatch(typeof(PlayerVoiceChat), "Start")]
    internal static class VoiceLinkedBeforeStart
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerVoiceChat __instance)
        {
            if (__instance == null || __instance.photonView == null || __instance.photonView.IsMine || !__instance.inLobbyMixer) return;
            if (!SemiFunc.IsMultiplayer() || SemiFunc.MenuLevel()) return;
            var gd = GameDirector.instance;
            if (gd != null && gd.currentState >= GameDirector.gameState.Outro) return;
            var a = __instance.playerAvatar; // set only by VoiceChatFetch
            if (a == null || !a.voiceChatFetched || a.voiceChat != __instance) return;
            if (a.deadSet || a.isDisabled || DeadVoices.IsMoved(a)) return;
            if (a.playerDeathHead != null && a.playerDeathHead.spectated) return;
            __instance.ToggleMixer(_lobby: false);
            Log.Info($"client: {a.playerName}'s voice was linked before it started; moved it back to the living");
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
