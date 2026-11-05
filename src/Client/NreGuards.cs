using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Client
{
    // R11 / E-P6: finalizers for the null-reference spam from avatars, death heads and lights that are not set up
    // yet while a late join is in progress. Targets are restricted to visual-only methods: Unity message methods
    // (Update/LateUpdate, where Unity would log and skip the rest of the frame anyway, so swallowing only removes
    // the log line) and three void colour/light helpers whose callers merely carry on with the next item.
    // Only active on a late-joining client, or on the host while it has a pending joiner; otherwise rethrown.
    internal static class NreGuard
    {
        private static readonly HashSet<string> Seen = new HashSet<string>();

        private static bool Active
        {
            get
            {
                try { return ClientState.MaybeLate || (Net.IsHost && JoinTracker.AnyPending); }
                catch { return false; }
            }
        }

        internal static Exception Filter(Exception ex, string where, bool indexErrors = false)
        {
            if (ex == null) return null;
            bool match = ex is NullReferenceException || ex is MissingReferenceException || ex is UnassignedReferenceException
                         || (indexErrors && (ex is IndexOutOfRangeException || ex is ArgumentOutOfRangeException));
            if (!match || !Active) return ex;
            if (Seen.Add(where)) Log.Debug($"client: suppressing {ex.GetType().Name} in {where} while a late join is in progress");
            return null;
        }
    }

    // E-P6: runs from PlayerCosmetics.SetupDeathHeadColors before the head's playerCosmetics/colours exist.
    // Only silences the log; the rejected cosmetics themselves are deferred in DeathHeadCosmetics (audit [30]/[35]).
    [ClientFix]
    [HarmonyPatch(typeof(PlayerDeathHead), nameof(PlayerDeathHead.UpdateParticleColors))]
    internal static class GuardDeathHeadParticleColors
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerDeathHead.UpdateParticleColors", indexErrors: true);
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerAvatarVisuals), "Update")]
    internal static class GuardAvatarVisualsUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerAvatarVisuals.Update");
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerExpression), "Update")]
    internal static class GuardExpressionUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerExpression.Update");
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerAvatarTalkAnimation), "Update")]
    internal static class GuardTalkAnimationUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerAvatarTalkAnimation.Update");
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerAvatarLeftArm), "Update")]
    internal static class GuardLeftArmUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerAvatarLeftArm.Update");
    }

    [ClientFix]
    [HarmonyPatch(typeof(PlayerEyes), "Update")]
    internal static class GuardEyesUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerEyes.Update");
    }

    [ClientFix]
    [HarmonyPatch(typeof(PhysGrabBeam), "LateUpdate")]
    internal static class GuardGrabBeamLateUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PhysGrabBeam.LateUpdate");
    }

    [ClientFix]
    [HarmonyPatch(typeof(EnergyUI), "Update")]
    internal static class GuardEnergyUIUpdate
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "EnergyUI.Update");
    }

    // Fixes+ PlayerNameCheckerFinalizerPatch already swallows everything here.
    [ClientFix]
    [HarmonyPatch(typeof(PlayerNameChecker), "Update")]
    internal static class GuardNameCheckerUpdate
    {
        private static bool Prepare() => !Compat.FixesPlusOn("LevelTeardownErrorGuards");

        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "PlayerNameChecker.Update");
    }

    // Called per light from LightManager's update loops; a stale light must not stop the remaining lights.
    [ClientFix]
    [HarmonyPatch(typeof(LightManager), "HandleLightActivation", typeof(PropLight))]
    internal static class GuardLightActivation
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "LightManager.HandleLightActivation");
    }

    [ClientFix]
    [HarmonyPatch(typeof(LightManager), "HandleEmissionActivation", typeof(PropLightEmission))]
    internal static class GuardEmissionActivation
    {
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception) => NreGuard.Filter(__exception, "LightManager.HandleEmissionActivation");
    }
}
