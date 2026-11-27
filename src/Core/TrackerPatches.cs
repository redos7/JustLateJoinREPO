using System;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;

namespace LateJoin.Core
{
    // The host learns how far a joiner has got only from the joiner's own vanilla messages.
    // These postfixes just forward the sender to the JoinTracker; they never change game behaviour.

    [HarmonyPatch(typeof(NetworkConnect), "Start")]
    internal static class LatePassTriggerConnect
    {
        [HarmonyPostfix]
        private static void Postfix() => LatePass.Run();
    }

    [HarmonyPatch(typeof(MenuPageMain), "Start")]
    internal static class LatePassTriggerMenu
    {
        [HarmonyPostfix]
        private static void Postfix() => LatePass.Run();
    }

    internal static class LatePass
    {
        internal static void Run()
        {
            Plugin.RunLatePass();
            JoinTracker.Instance?.RegisterCallbacks();
            ModChannel.Subscribe();
            JoinDiagnostics.Subscribe();
        }
    }

    // #8: the new level is known before PUN dispatches anything in the new scene (Awake runs while it loads).
    [HarmonyPatch(typeof(LevelGenerator), "Awake")]
    internal static class TrackNewLevel
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix()
        {
            JoinTracker.Instance?.CheckNewLevel();
            LoadTracker.OnNewLevel();
        }
    }

    // LoadTracker: every player tells the master its Reload scene is ready (acs/ReloadScene.cs:380-408).
    [HarmonyPatch(typeof(ReloadScene), "PlayerReady")]
    internal static class TrackReloadReady
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (Net.IsHost && _info.Sender != null) LoadTracker.Mark(_info.Sender, LoadTracker.Step.Reload);
        }
    }

    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.PlayerSpawnedRPC))]
    internal static class TrackSceneSpawned
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null) return;
            JoinDiagnostics.OnSceneSpawned(_info.Sender); // any scene, the lobby menu included
            LoadTracker.Mark(_info.Sender, LoadTracker.Step.Scene);
            JoinTracker.Instance?.OnSceneSpawned(_info.Sender);
        }
    }

    // Audit [2]/[7]: remove an excluded joiner that never built its level before the next level's Generate waits for it.
    // Void prefix, never defers ChangeLevel (C13).
    [HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]
    internal static class KickUnbuiltOnChangeLevel
    {
        [HarmonyPrefix]
        private static void Prefix(RunManager __instance, bool __runOriginal)
        {
            if (!__runOriginal || __instance == null || __instance.restarting) return;
            LoadTracker.OnChangeLevel();
            try { JoinTracker.Instance?.OnChangeLevel(); }
            catch (Exception e) { Log.Warn("unbuilt-joiner kick at ChangeLevel failed: " + e.GetBaseException().Message); }
        }
    }

    // Audit [0]: room-cache tally for the join diagnostics. Read-only postfix on the single send path of every PUN event
    // (PhotonNetwork.RaiseEventInternal and the raw sends go through LoadBalancingClient.OpRaiseEvent, pun PhotonNetwork.cs:1807/1821).
    [LatePatch]
    [HarmonyPatch(typeof(LoadBalancingClient), nameof(LoadBalancingClient.OpRaiseEvent))]
    internal static class TallyRoomCache
    {
        private static bool Prepare() => Cfg.JoinDiagnostics == null || Cfg.JoinDiagnostics.Value;

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(byte eventCode, object customEventContent, RaiseEventOptions raiseEventOptions, bool __result)
        {
            if (!__result || raiseEventOptions == null) return;
            if (eventCode == 123 || eventCode == 124) JoinDiagnostics.NoteKickEvent(eventCode, customEventContent);
            var c = raiseEventOptions.CachingOption;
            if (c != EventCaching.AddToRoomCache && c != EventCaching.AddToRoomCacheGlobal && c != EventCaching.RemoveFromRoomCache) return;
            JoinDiagnostics.OnCacheOp(eventCode, customEventContent, c);
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), "ModulesReadyRPC")]
    internal static class TrackModulesReady
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null) return;
            LoadTracker.Mark(_info.Sender, LoadTracker.Step.Modules);
            JoinTracker.Instance?.OnModulesReady(_info.Sender);
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), "PlayerSpawnedRPC")]
    internal static class TrackAvatarSpawned
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null) return;
            LoadTracker.Mark(_info.Sender, LoadTracker.Step.Spawned);
            JoinTracker.Instance?.OnGenerated(_info.Sender);
        }
    }

    [HarmonyPatch(typeof(PlayerHealth), nameof(PlayerHealth.UpdateHealthRPC))]
    internal static class TrackFirstHealth
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerHealth __instance, bool effect, PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null || __instance == null) return;
            // #16: only Fetch's message counts. It sends effect=true once Generated (acs/PlayerHealth.cs:218); an upgrade
            // heal (PunManager.UpdateHealthRightAway, e.g. SharedUpgradesPlus) sends effect=false while still loading.
            // A late joiner only runs Fetch with our client fix (#9); otherwise the other signals below take over.
            if (!effect) return;
            var pv = __instance.photonView;
            if (pv == null || pv.Owner != _info.Sender) return; // only the joiner's own avatar
            var e = JoinTracker.Get(_info.Sender);
            if (e != null && e.ModulesReadyLevel != JoinTracker.LevelSerial) return; // its level is not built yet
            JoinTracker.Instance?.OnGenerated(_info.Sender);
        }
    }

    // #6: a late joiner sends this to All from LoadingUI.LevelAnimationComplete, after it is Generated (levels, shop,
    // arena). The host's own sends of it (P6) only target joiners, so they never reach this postfix.
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.LoadingLevelAnimationCompletedRPC))]
    internal static class TrackLoadingDone
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance, PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null || __instance == null) return;
            if (__instance.photonView == null || __instance.photonView.Owner != _info.Sender) return;
            LoadTracker.Mark(_info.Sender, LoadTracker.Step.Spawned);
            JoinTracker.Instance?.OnOwnLoadingDone(_info.Sender);
        }
    }

    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.UpdateMyPlayerVoiceChat))]
    internal static class TrackVoiceLinked
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance, PhotonMessageInfo _info)
        {
            if (!Net.IsHost || _info.Sender == null || __instance == null) return;
            if (__instance.photonView == null || __instance.photonView.Owner != _info.Sender) return;
            LoadTracker.Mark(_info.Sender, LoadTracker.Step.Playing);
            JoinTracker.Instance?.OnJoined(_info.Sender);
        }
    }
}
