using HarmonyLib;
using Photon.Pun;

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
        }
    }

    // #8: the new level is known before PUN dispatches anything in the new scene (Awake runs while it loads).
    [HarmonyPatch(typeof(LevelGenerator), "Awake")]
    internal static class TrackNewLevel
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix() => JoinTracker.Instance?.CheckNewLevel();
    }

    [HarmonyPatch(typeof(NetworkManager), nameof(NetworkManager.PlayerSpawnedRPC))]
    internal static class TrackSceneSpawned
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (Net.IsHost && _info.Sender != null) JoinTracker.Instance?.OnSceneSpawned(_info.Sender);
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), "ModulesReadyRPC")]
    internal static class TrackModulesReady
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (Net.IsHost && _info.Sender != null) JoinTracker.Instance?.OnModulesReady(_info.Sender);
        }
    }

    [HarmonyPatch(typeof(LevelGenerator), "PlayerSpawnedRPC")]
    internal static class TrackAvatarSpawned
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PhotonMessageInfo _info)
        {
            if (Net.IsHost && _info.Sender != null) JoinTracker.Instance?.OnGenerated(_info.Sender);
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
            if (__instance.photonView != null && __instance.photonView.Owner == _info.Sender) JoinTracker.Instance?.OnOwnLoadingDone(_info.Sender);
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
            if (__instance.photonView != null && __instance.photonView.Owner == _info.Sender) JoinTracker.Instance?.OnJoined(_info.Sender);
        }
    }
}
