using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LateJoin.Shared
{
    /// <summary>
    /// The loading status to the right of the name tag of a player who is still on their loading screen (Cfg.LoadingStatus):
    /// a dark plate with LOADING / BUILDING / LOADED over a bar of three steps, the current one pulsing. STUCK keeps the
    /// steps that were done. It is an object of its own, so the name keeps its text and stays centred over the head, and it
    /// shows and fades with the name (look at the player). Drawn on this machine only.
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
            var stage = Cfg.LoadingStatus.Value ? LoadingPlayers.Stage(__instance.playerAvatar) : LoadStage.None;
            if (!Plates.TryGetValue(__instance, out var plate))
            {
                if (stage == LoadStage.None) return;
                Plates[__instance] = plate = new StatusPlate(__instance.text);
            }
            if (plate.Tick(__instance.text, stage)) return;
            Plates.Remove(__instance);
            plate.Destroy();
        }
    }

    /// <summary>One player's status plate. Laid out once per stage at a fixed size and then only scaled and faded, so a name
    /// tag that changes size every frame (it does, with distance) does not lay it out again.
    /// No CanvasGroup, CanvasRenderer or FaceInfo here: their modules are not in the game assemblies packed for the GitHub build
    /// (ci/game-refs.zip.gpg).</summary>
    internal sealed class StatusPlate
    {
        // Lengths are in name font sizes; the plate is built for this one and scaled to the real one.
        private const float Em = 16f;
        private const float Gap = 0.3f * Em;       // name to plate
        private const float Height = 0.8f * Em;
        private const float Pad = 0.19f * Em;
        private const float FontSize = 0.55f * Em;
        private const float TextY = 0.09f * Em;
        private const float BarY = -0.235f * Em;
        private const float BarHeight = 0.09f * Em;
        private const float StepGap = 0.06f * Em;

        private const float NameAlpha = 0.5f;      // the game shows names at half strength (acs/WorldSpaceUIPlayerName.cs:56)
        private const float FadeTime = 0.25f;
        private const float PulseTime = 1.1f;
        private const float StepAhead = 0.22f;     // alpha of a step that is still to come

        // As dark as the hotbar slots, so the words read over snow as well as in a dark room.
        private static readonly Color Back = new Color(0f, 0f, 0f, 0.62f);
        // The game's loading-screen orange, amber while building, white once built (the colours of LoadingWidget's rows).
        private static readonly Color Orange = new Color(1f, 0.522f, 0f);
        private static readonly Color Amber = new Color(0.98f, 0.82f, 0.25f);
        private static readonly Color Red = new Color(1f, 0.3f, 0.25f);

        private readonly GameObject _go;
        private readonly RectTransform _root;
        private readonly Image _back;
        private readonly TextMeshProUGUI _label;
        private readonly Image[] _steps = new Image[3];

        private LoadStage _stage = LoadStage.None;
        private Color _color;
        private int _done;
        private float _fade;
        private float _capMiddle;                  // half the height of a capital, in font sizes

        internal StatusPlate(TextMeshProUGUI name)
        {
            _go = new GameObject("JustLateJoin loading status", typeof(RectTransform));
            _go.layer = name.gameObject.layer;
            _root = (RectTransform)_go.transform;
            _root.SetParent(name.transform, false);
            _root.sizeDelta = Vector2.zero;

            _back = Quad("Plate");
            for (int i = 0; i < _steps.Length; i++) _steps[i] = Quad("Step " + (i + 1));

            _label = Child("Text").AddComponent<TextMeshProUGUI>();
            _label.font = name.font;
            _label.fontSharedMaterial = name.fontSharedMaterial;
            _label.fontStyle = name.fontStyle;
            _label.fontSize = FontSize;
            _label.alignment = TextAlignmentOptions.CaplineLeft;
            _label.textWrappingMode = TextWrappingModes.NoWrap;
            _label.overflowMode = TextOverflowModes.Overflow;
            _label.raycastTarget = false;
            _label.color = Color.clear;
            _label.rectTransform.pivot = new Vector2(0f, 0.5f);
            _label.rectTransform.sizeDelta = new Vector2(100f, Height);
        }

        /// <summary>Per frame, after the name. False once the player has finished loading and the plate has faded out.</summary>
        internal bool Tick(TextMeshProUGUI name, LoadStage stage)
        {
            if (_go == null) return false;
            bool loading = stage != LoadStage.None;
            // Also while nobody looks. Not for STUCK: it shows how far they got.
            if (loading && stage != LoadStage.Stuck) _done = stage - LoadStage.Loading;
            float size = name.fontSize; // 20 minus the distance: zero and less when far away
            bool visible = name.color.a > 0.01f && size > 0.5f && name.textInfo != null && name.textInfo.characterCount > 0;
            if (!visible)
            {
                if (_fade > 0f)
                {
                    _fade = 0f;
                    Paint(0f, stage);
                }
                return loading;
            }

            if (loading && stage != _stage) Show(stage);
            _fade = Mathf.MoveTowards(_fade, loading ? 1f : 0f, Time.deltaTime / FadeTime);
            if (!loading && _fade <= 0f) return false;
            Paint(Mathf.Clamp01(name.color.a / NameAlpha) * _fade, stage);

            float scale = size / Em;
            _root.localScale = new Vector3(scale, scale, 1f);
            _root.localPosition = new Vector3(name.textBounds.max.x + Gap * scale, MiddleOfCaps(name, size), 0f);
            return true;
        }

        private void Paint(float alpha, LoadStage stage)
        {
            _back.color = Faded(Back, alpha);
            _label.color = Faded(_color, alpha);
            // Finished: the whole bar is lit while it fades. Stuck: nothing moves.
            float pulse = Mathf.Lerp(0.35f, 1f, 0.5f + 0.5f * Mathf.Cos(Time.time * 2f * Mathf.PI / PulseTime));
            for (int i = 0; i < _steps.Length; i++)
            {
                float step = stage == LoadStage.None || i < _done ? 1f : i == _done && stage != LoadStage.Stuck ? pulse : StepAhead;
                _steps[i].color = Faded(_color, alpha * step);
            }
        }

        private static Color Faded(Color c, float alpha)
        {
            c.a *= alpha;
            return c;
        }

        internal void Destroy()
        {
            if (_go != null) Object.Destroy(_go);
        }

        private void Show(LoadStage stage)
        {
            _stage = stage;
            string text;
            switch (stage)
            {
                case LoadStage.Building: text = "BUILDING"; _color = Amber; break;
                case LoadStage.Loaded: text = "LOADED"; _color = Color.white; break;
                case LoadStage.Stuck: text = "STUCK"; _color = Red; break;
                default: text = "LOADING"; _color = Orange; break;
            }

            _label.text = text;
            _label.ForceMeshUpdate(true);
            var b = _label.textBounds;
            float width = b.size.x;
            var first = _label.textInfo.characterInfo[0];
            _capMiddle = ((first.topLeft.y + first.bottomLeft.y) * 0.5f - first.baseLine) / FontSize;
            _label.rectTransform.localPosition = new Vector3(Pad - b.min.x, TextY, 0f);
            Place(_back, 0f, 0f, width + Pad * 2f, Height);
            float step = (width - StepGap * (_steps.Length - 1)) / _steps.Length;
            for (int i = 0; i < _steps.Length; i++) Place(_steps[i], Pad + i * (step + StepGap), BarY, step, BarHeight);
        }

        /// <summary>Half way up the name's capitals (tags are all caps). The text bounds are the font's line, whose middle is lower.</summary>
        private float MiddleOfCaps(TextMeshProUGUI name, float size)
        {
            var info = name.textInfo;
            return info.lineCount == 1 ? info.lineInfo[0].baseline + _capMiddle * size : name.textBounds.center.y;
        }

        private GameObject Child(string childName)
        {
            var go = new GameObject(childName, typeof(RectTransform));
            go.layer = _go.layer;
            go.transform.SetParent(_root, false);
            return go;
        }

        private Image Quad(string childName)
        {
            var image = Child(childName).AddComponent<Image>(); // no sprite: a plain rectangle
            image.color = Color.clear;
            image.raycastTarget = false;
            image.rectTransform.pivot = new Vector2(0f, 0.5f);
            return image;
        }

        private static void Place(Image image, float x, float y, float width, float height)
        {
            image.rectTransform.sizeDelta = new Vector2(width, height);
            image.rectTransform.localPosition = new Vector3(x, y, 0f);
        }
    }
}
