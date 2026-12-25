using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Shared
{
    /// <summary>
    /// The status plate above the name tag of a player who joins late (Cfg.LoadingStatus). While they load: LOADING / BUILDING
    /// / LOADED / STUCK, the time since they joined, a bar of three steps, what they are doing or what is wrong, and their
    /// ping. Once they play: whether they are in the voice chat (JOINING VOICE, VOICE CONNECTED for a few seconds, or NO VOICE
    /// for as long as that lasts). It is an object of its own, so the name keeps its text and place, and it shows and fades
    /// with the name (look at the player). Above and not below: below is the player's face. Drawn on this machine only.
    /// </summary>
    [HarmonyPatch(typeof(WorldSpaceUIPlayerName), "Update")]
    internal static class LoadingStatusTag
    {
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
            var status = new PlayerStatus { Stage = on ? LoadingPlayers.Stage(avatar) : LoadStage.None };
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
            if (plate.Tick(__instance.text, status)) return;
            Plates.Remove(__instance);
            plate.Destroy();
        }
    }
}
