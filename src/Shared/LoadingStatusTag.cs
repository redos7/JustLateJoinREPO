using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using TMPro;
using UnityEngine;

namespace LateJoin.Shared
{
    /// <summary>
    /// A small LOADING / BUILDING / LOADED to the right of the name tag of a player who is still on their loading screen
    /// (Cfg.LoadingStatus). It is a label of its own, so the name keeps its text and stays centred over the head, and it
    /// shows and fades exactly with the name (look at the player). Drawn on this machine only.
    /// </summary>
    [HarmonyPatch(typeof(WorldSpaceUIPlayerName), "Update")]
    internal static class LoadingStatusTag
    {
        private const float Size = 0.6f;   // of the name's font size
        private const float Gap = 0.35f;   // between name and status, in name font sizes

        // The game's loading-screen orange, amber while building, white once built (the colours of LoadingWidget's rows).
        private static readonly Color Orange = new Color(1f, 0.522f, 0f);
        private static readonly Color Amber = new Color(0.98f, 0.82f, 0.25f);

        private static readonly Dictionary<WorldSpaceUIPlayerName, TextMeshProUGUI> Labels = new Dictionary<WorldSpaceUIPlayerName, TextMeshProUGUI>();

        static LoadingStatusTag()
        {
            JoinTracker.NewLevel += () => Labels.Clear(); // the tags went with their scene
        }

        // Last: other mods recolour the name or move the tag in their own postfix.
        [HarmonyPostfix]
        [HarmonyPriority(Priority.Last)]
        [HarmonyWrapSafe]
        private static void Postfix(WorldSpaceUIPlayerName __instance)
        {
            if (__instance == null || __instance.text == null) return;
            var stage = Cfg.LoadingStatus.Value ? LoadingPlayers.Stage(__instance.playerAvatar) : LoadStage.None;
            Labels.TryGetValue(__instance, out var label);
            if (stage == LoadStage.None)
            {
                if (ReferenceEquals(label, null)) return;
                Labels.Remove(__instance);
                if (label != null) Object.Destroy(label.gameObject);
                return;
            }
            if (label == null) Labels[__instance] = label = Create(__instance.text);

            var name = __instance.text;
            bool show = name.color.a > 0.01f && name.textInfo != null && name.textInfo.characterCount > 0;
            if (label.enabled != show) label.enabled = show;
            if (!show) return;

            string text = Text(stage);
            if (label.text != text) label.text = text;
            var c = Tint(stage);
            c.a = name.color.a;
            label.color = c;
            label.fontSize = name.fontSize * Size;
            var b = name.textBounds;
            label.rectTransform.localPosition = new Vector3(b.max.x + name.fontSize * Gap, b.center.y, 0f);
        }

        private static TextMeshProUGUI Create(TextMeshProUGUI name)
        {
            var go = new GameObject("JustLateJoin loading status", typeof(RectTransform));
            go.layer = name.gameObject.layer;
            go.transform.SetParent(name.transform, false);
            var label = go.AddComponent<TextMeshProUGUI>();
            label.font = name.font;
            label.fontSharedMaterial = name.fontSharedMaterial;
            label.fontStyle = name.fontStyle;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Overflow;
            label.raycastTarget = false;
            label.rectTransform.pivot = new Vector2(0f, 0.5f);
            label.rectTransform.sizeDelta = new Vector2(200f, 30f);
            return label;
        }

        private static string Text(LoadStage s) => s switch
        {
            LoadStage.Building => "BUILDING",
            LoadStage.Loaded => "LOADED",
            LoadStage.Stuck => "STUCK",
            _ => "LOADING",
        };

        private static Color Tint(LoadStage s) => s switch
        {
            LoadStage.Building => Amber,
            LoadStage.Loaded => Color.white,
            _ => Orange,
        };
    }
}
