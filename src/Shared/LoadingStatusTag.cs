using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Shared
{
    /// <summary>
    /// The status plate above the name tag of a player who joins late (Cfg.LoadingStatus). While they load: LOADING / BUILDING
    /// / LOADED / STUCK, the time since they joined, a bar of three steps, what they are doing or what is wrong, and their
    /// ping. Once they play: whether they are in the voice chat (JOINING VOICE, CONNECTED for a few seconds, or NO VOICE for as
    /// long as that lasts). It is an object of its own, so the name keeps its text and place, and it shows and fades with the
    /// name. Until the player is fully in, the name (and so the plate) shows all the time; after that, as the game does it, when
    /// you look at them. Above and not below: below is the player's face. Drawn on this machine only.
    /// </summary>
    [HarmonyPatch(typeof(WorldSpaceUIPlayerName), "Update")]
    internal static class LoadingStatusTag
    {
        /// <summary>Seconds the game still shows a name after we last asked for it.</summary>
        private const float NameLinger = 0.05f;

        private static readonly Dictionary<WorldSpaceUIPlayerName, StatusPlate> Plates = new Dictionary<WorldSpaceUIPlayerName, StatusPlate>();

        static LoadingStatusTag()
        {
            JoinTracker.NewLevel += () => Plates.Clear(); // the tags went with their scene
        }

        // Last: other mods recolour the name or move the tag in their own postfix.
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyWrapSafe]
        private static void Postfix(WorldSpaceUIPlayerName __instance)
        {
            if (__instance == null || __instance.text == null) return;
            var avatar = __instance.playerAvatar;
            bool on = Cfg.LoadingStatus.Value;
            var status = new PlayerStatus { Stage = on ? LoadingPlayers.ShownStage(avatar) : LoadStage.None };
            if (!Plates.TryGetValue(__instance, out var plate))
            {
                if (status.Stage == LoadStage.None) return;
                Plates[__instance] = plate = new StatusPlate(__instance.text);
            }
            if (on && avatar != null)
            {
                if (status.Stage != LoadStage.None) status.Load = LoadingPlayers.Info(avatar, status.Stage);
                else
                {
                    status.InVoice = LoadingPlayers.InVoice(avatar);
                    status.Muted = LoadingPlayers.Muted(avatar);
                }
                status.Ping = avatar.playerPing > 999 ? 999 : avatar.playerPing;
            }
            bool keep = plate.Tick(__instance.text, status);
            // The game fades the name in and out by this timer, which looking at the player sets (Show).
            if (plate.KeepsName && avatar != null && avatar.spawned && NamesAllowed())
                __instance.showTimer = Mathf.Max(__instance.showTimer, NameLinger);
            if (keep) return;
            Plates.Remove(__instance);
            plate.Destroy();
        }

        /// <summary>When the game shows names at all (acs/PlayerNameChecker.cs:10). While spectating, the tag itself hides
        /// them.</summary>
        private static bool NamesAllowed()
        {
            var gd = GameDirector.instance;
            var gm = GameplayManager.instance;
            return gd != null && gd.currentState == GameDirector.gameState.Main && gm != null && gm.playerNames
                   && !(Map.Instance != null && Map.Instance.Active);
        }
    }
}
