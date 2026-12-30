using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LateJoin.Shared
{
    /// <summary>What the plate says about the voice chat of a player who is done loading.</summary>
    internal enum VoiceStage
    {
        /// <summary>Nothing: still loading, not known, or shown long enough.</summary>
        None,
        Joining,
        /// <summary>In the game and in the voice chat: fully in.</summary>
        Connected,
        Missing,
    }

    /// <summary>What LoadingStatusTag knows about the player this frame.</summary>
    internal struct PlayerStatus
    {
        internal LoadStage Stage;
        internal LoadInfo Load;
        /// <summary>LoadingPlayers.InVoice: null when we cannot tell. Not read while they load.</summary>
        internal bool? InVoice;
        internal bool Muted;
        /// <summary>Milliseconds, 0 = not known yet.</summary>
        internal int Ping;
    }

    /// <summary>
    /// One player's status plate, above their name:
    /// <code>
    /// BUILDING          0:34     stage, time since they joined
    /// ======  ======  ------     loading, building, loaded
    /// PLACING ROOMS    85 MS     what they are doing or what is wrong, their ping
    /// </code>
    /// Laid out at a fixed size when a word or number on it changes, and otherwise only scaled and faded, so a name tag that
    /// changes size every frame (it does, with distance) does not lay it out again.
    /// No CanvasGroup, CanvasRenderer or FaceInfo here: their modules are not in the game assemblies packed for the GitHub build
    /// (ci/game-refs.zip.gpg).
    /// </summary>
    internal sealed class StatusPlate
    {
        // Lengths are in name font sizes; the plate is built for this one and scaled to the real one.
        private const float Em = 16f;
        private const float Gap = 0.22f * Em;      // top of the name's capitals to the plate
        private const float Height = 1.34f * Em;
        private const float MinWidth = 4.7f * Em;  // most states fit, so the plate keeps its size from one to the next
        private const float Pad = 0.2f * Em;
        private const float ColumnGap = 0.45f * Em;
        private const float TitleSize = 0.55f * Em;
        private const float DetailSize = 0.42f * Em;
        // From the bottom of the plate, to the middle of the capitals and of the bar.
        private const float TitleY = 0.98f * Em;
        private const float BarY = 0.625f * Em;
        private const float DetailY = 0.31f * Em;
        private const float BarHeight = 0.09f * Em;
        private const float StepGap = 0.06f * Em;

        private const float NameAlpha = 0.5f;      // the game shows names at half strength (acs/WorldSpaceUIPlayerName.cs:56)
        private const float FadeTime = 0.25f;
        private const float PulseTime = 1.1f;
        private const float StepAhead = 0.22f;     // alpha of a step that is still to come
        // Smallest font size of a name that KeepsName shows: how the game draws one 10 m away. Its own size is 20 minus the
        // distance, which is unreadable from about 15 m, where names stop to show, and negative (upside down) from 20 m.
        private const float MinNameSize = 10f;

        private const float JoiningVoiceTime = 15f; // not in the voice chat for this long after loading: NO VOICE
        private const float ConnectedTime = 5f;     // CONNECTED: this long in view,
        private const float ConnectedExpiry = 60f;  // but not to someone who first looks at them long after

        // As dark as the hotbar slots, so the words read over snow as well as in a dark room.
        private static readonly Color Back = new Color(0f, 0f, 0f, 0.62f);
        // The game's loading-screen orange, amber while building, white once built (the colours of LoadingWidget's rows).
        private static readonly Color Orange = new Color(1f, 0.522f, 0f);
        private static readonly Color Amber = new Color(0.98f, 0.82f, 0.25f);
        private static readonly Color Red = new Color(1f, 0.3f, 0.25f);
        private static readonly Color Green = new Color(0.4f, 0.95f, 0.45f);
        private static readonly Color Grey = new Color(0.8f, 0.8f, 0.8f);

        private readonly GameObject _go;
        private readonly RectTransform _root;
        private readonly Image _back;
        private readonly Image[] _steps = new Image[3];
        private readonly Label _title, _time, _detail, _ping;

        // What is on the plate now. _shown is what it was laid out for.
        private Content _shown;
        private bool _laidOut;
        private float _width;
        private readonly float _capMiddle;         // half the height of a capital of the name's font, in font sizes

        private int _done;
        private int _joinSeconds;
        private float _playingSince = -1f;         // Time.time; -1 = not yet
        private float _connectedSince = -1f;
        private float _connectedShown;
        private float _fade;
        private bool _nameKept;                    // KeepsName, or the name did not fade out since

        /// <summary>The player is not fully in yet, or was only just: their name should show without looking at them.</summary>
        internal bool KeepsName { get; private set; }

        /// <summary>Everything the words on the plate depend on.</summary>
        private struct Content
        {
            internal StatusWords Words;
            internal LoadStage Stage;
            internal VoiceStage Voice;
            internal LoadNote Note;
            internal int Seconds, Silent, Ping;
            internal bool Muted;

            internal bool SameStage(in Content o) => Words == o.Words && Stage == o.Stage && Voice == o.Voice;

            internal bool Same(in Content o) => SameStage(o) && Note == o.Note && Seconds == o.Seconds && Silent == o.Silent
                                                && Ping == o.Ping && Muted == o.Muted;
        }

        /// <summary>One piece of text and its own colour, before the fade.</summary>
        private sealed class Label
        {
            internal readonly TextMeshProUGUI Text;
            internal Color Color;
            internal Label(TextMeshProUGUI text) { Text = text; }

            internal void Set(string s, Color color)
            {
                Text.text = s;
                Color = color;
                Text.ForceMeshUpdate(true);
            }

            internal float Width => string.IsNullOrEmpty(Text.text) ? 0f : Text.textBounds.size.x;

            /// <param name="y">Where the text's baseline goes.</param>
            internal void PutLeft(float x, float y) => Put(x, y);
            internal void PutRight(float x, float y) => Put(x - Width, y);

            private void Put(float x, float y)
            {
                if (Width > 0f) Text.rectTransform.localPosition = new Vector3(x - Text.textBounds.min.x, y, 0f);
            }
        }

        internal StatusPlate(TextMeshProUGUI name)
        {
            _go = new GameObject("JustLateJoin loading status", typeof(RectTransform));
            _go.layer = name.gameObject.layer;
            _root = (RectTransform)_go.transform;
            _root.SetParent(name.transform, false);
            _root.sizeDelta = Vector2.zero;

            _back = Quad("Plate");
            for (int i = 0; i < _steps.Length; i++) _steps[i] = Quad("Step " + (i + 1));
            _title = Words("Title", name, TitleSize);
            _time = Words("Time", name, TitleSize);
            _detail = Words("Detail", name, DetailSize);
            _ping = Words("Ping", name, DetailSize);

            // Measured on a plain letter: other alphabets come from another font, and some of their capitals have dots on top.
            _title.Set("H", Color.clear);
            var capital = _title.Text.textInfo.characterInfo[0];
            _capMiddle = ((capital.topLeft.y + capital.bottomLeft.y) * 0.5f - capital.baseLine) / TitleSize;
        }

        /// <summary>Per frame, after the name. False once there is nothing left to say about the player and the plate has
        /// faded out.</summary>
        internal bool Tick(TextMeshProUGUI name, in PlayerStatus status)
        {
            if (_go == null) return false;
            var stage = status.Stage;
            bool loading = stage != LoadStage.None;
            var voice = loading ? VoiceStage.None : Voice(status.InVoice);
            bool active = loading || voice != VoiceStage.None;
            // Also while nobody looks. Not for STUCK: it shows how far they got.
            if (loading && stage != LoadStage.Stuck) _done = stage - LoadStage.Loading;
            if (loading) _joinSeconds = status.Load.Seconds;
            // Not for NO VOICE: that can last, and they are in.
            KeepsName = loading || voice == VoiceStage.Joining || voice == VoiceStage.Connected;
            // Until the name has faded out, or it would jump to its own size while it still shows.
            if (KeepsName) _nameKept = true;
            else if (name.color.a <= 0.01f) _nameKept = false;
            if (_nameKept && name.fontSize < MinNameSize) name.fontSize = MinNameSize;
            float size = name.fontSize; // 20 minus the distance: zero and less when far away
            bool visible = name.color.a > 0.01f && size > 0.5f && name.textInfo != null && name.textInfo.characterCount > 0;
            if (!visible)
            {
                if (_fade > 0f)
                {
                    _fade = 0f;
                    Paint(0f, stage, voice);
                }
                return active || _nameKept;
            }

            if (active)
            {
                var content = new Content
                {
                    Words = StatusWords.Current,
                    Stage = stage,
                    Voice = voice,
                    Note = status.Load.Note,
                    Seconds = loading ? _joinSeconds : voice == VoiceStage.Connected ? 0 : (int)(Time.time - _playingSince),
                    Silent = status.Load.Silent,
                    Ping = status.Ping,
                    Muted = status.Muted,
                };
                if (!_laidOut || !content.Same(_shown)) Show(content);
            }
            _fade = Mathf.MoveTowards(_fade, active ? 1f : 0f, Time.deltaTime / FadeTime);
            if (!active && _fade <= 0f)
            {
                Paint(0f, stage, voice);
                return _nameKept;
            }
            if (voice == VoiceStage.Connected) _connectedShown += Time.deltaTime;
            Paint(Mathf.Clamp01(name.color.a / NameAlpha) * _fade, stage, voice);

            float scale = size / Em;
            _root.localScale = new Vector3(scale, scale, 1f);
            _root.localPosition = new Vector3(name.textBounds.center.x, TopOfCaps(name, size) + Gap * scale, 0f);
            return true;
        }

        private VoiceStage Voice(bool? inVoice)
        {
            if (inVoice == null) return VoiceStage.None;
            float now = Time.time;
            if (_playingSince < 0f) _playingSince = now;
            if (inVoice == false)
            {
                _connectedSince = -1f;
                _connectedShown = 0f;
                return now - _playingSince < JoiningVoiceTime ? VoiceStage.Joining : VoiceStage.Missing;
            }
            if (_connectedSince < 0f) _connectedSince = now;
            return _connectedShown < ConnectedTime && now - _connectedSince < ConnectedExpiry ? VoiceStage.Connected : VoiceStage.None;
        }

        private void Paint(float alpha, LoadStage stage, VoiceStage voice)
        {
            _back.color = Faded(Back, alpha);
            Paint(_title, alpha);
            Paint(_time, alpha);
            Paint(_detail, alpha);
            Paint(_ping, alpha);
            // Finished: the whole bar is lit, also while it fades. Stuck: nothing moves. Voice: the bar is one piece.
            float pulse = Mathf.Lerp(0.35f, 1f, 0.5f + 0.5f * Mathf.Cos(Time.time * 2f * Mathf.PI / PulseTime));
            for (int i = 0; i < _steps.Length; i++)
            {
                float step;
                if (voice == VoiceStage.Joining) step = pulse;
                else if (voice == VoiceStage.Missing) step = StepAhead;
                else if (stage == LoadStage.None || i < _done) step = 1f;
                else step = i == _done && stage != LoadStage.Stuck ? pulse : StepAhead;
                _steps[i].color = Faded(_title.Color, alpha * step);
            }
        }

        private static void Paint(Label label, float alpha) => label.Text.color = Faded(label.Color, alpha);

        private static Color Faded(Color c, float alpha)
        {
            c.a *= alpha;
            return c;
        }

        internal void Destroy()
        {
            if (_go != null) Object.Destroy(_go);
        }

        // ---- words ---------------------------------------------------------------------------------------------

        private void Show(in Content c)
        {
            bool sameStage = _laidOut && c.SameStage(_shown);
            _shown = c;
            _laidOut = true;

            if (c.Voice != VoiceStage.None) SayVoice(c);
            else SayLoading(c);
            if (c.Ping > 0) _ping.Set(c.Ping + " " + c.Words.Milliseconds, PingColor(c.Ping));
            else _ping.Set("", Grey);

            // Within a stage the plate only grows, so it does not twitch with every second and ping.
            float needed = Mathf.Max(Row(_title, _time), Row(_detail, _ping));
            _width = Mathf.Max(needed, sameStage ? _width : MinWidth);
            float left = -_width * 0.5f, right = -left;
            float titleBase = TitleY - _capMiddle * TitleSize, detailBase = DetailY - _capMiddle * DetailSize;
            _title.PutLeft(left, titleBase);
            _time.PutRight(right, titleBase);
            _detail.PutLeft(left, detailBase);
            _ping.PutRight(right, detailBase);

            Place(_back, left - Pad, Height * 0.5f, _width + Pad * 2f, Height);
            float step = (_width - StepGap * (_steps.Length - 1)) / _steps.Length;
            for (int i = 0; i < _steps.Length; i++) Place(_steps[i], left + i * (step + StepGap), BarY, step, BarHeight);
        }

        private static float Row(Label left, Label right)
        {
            float l = left.Width, r = right.Width;
            return l > 0f && r > 0f ? l + ColumnGap + r : l + r;
        }

        private void SayLoading(in Content c)
        {
            var words = c.Words;
            switch (c.Stage)
            {
                case LoadStage.Building: _title.Set(words.Building, Amber); break;
                case LoadStage.Loaded: _title.Set(words.Loaded, Color.white); break;
                case LoadStage.Stuck: _title.Set(words.Stuck, Red); break;
                default: _title.Set(words.Loading, Orange); break;
            }
            _time.Set(Clock(c.Seconds), _title.Color);
            switch (c.Note)
            {
                case LoadNote.OpeningLevel: _detail.Set(words.OpeningLevel, Grey); break;
                case LoadNote.WaitingForHost: _detail.Set(words.WaitingForHost, Grey); break;
                case LoadNote.PlacingRooms: _detail.Set(words.PlacingRooms, Grey); break;
                case LoadNote.SpawningIn: _detail.Set(words.SpawningIn, Grey); break;
                case LoadNote.CatchingUp: _detail.Set(words.CatchingUp, Grey); break;
                case LoadNote.Entering: _detail.Set(words.Entering, Grey); break;
                case LoadNote.VerySlow: _detail.Set(words.VerySlow, Amber); break;
                case LoadNote.NoSignal: _detail.Set(words.NoSignal + " " + Clock(c.Silent), Red); break;
                case LoadNote.TimedOut: _detail.Set(words.TimedOut, Red); break;
                default: _detail.Set("", Grey); break;
            }
        }

        private void SayVoice(in Content c)
        {
            var words = c.Words;
            switch (c.Voice)
            {
                case VoiceStage.Joining: _title.Set(words.JoiningVoice, Amber); break;
                case VoiceStage.Connected: _title.Set(words.Connected, Green); break;
                default: _title.Set(words.NoVoice, Red); break;
            }
            _time.Set(c.Voice == VoiceStage.Connected ? "" : Clock(c.Seconds), _title.Color);
            if (c.Voice == VoiceStage.Missing) _detail.Set(words.CantHearOrTalk, Grey);
            else if (c.Voice == VoiceStage.Connected && c.Muted) _detail.Set(words.MicMuted, Amber);
            else _detail.Set(words.JoinedIn + " " + Clock(_joinSeconds), Grey);
        }

        private static string Clock(int seconds) => seconds / 60 + ":" + (seconds % 60).ToString("00");

        /// <summary>The steps and colours of the ping in the game's lobby menu (acs/MenuPageLobby.cs SetPingText), a little
        /// brighter for the small text.</summary>
        private static Color PingColor(int ping)
        {
            if (ping < 50) return new Color(0.35f, 0.9f, 0.35f);
            if (ping < 100) return new Color(0.9f, 0.9f, 0.35f);
            return ping < 200 ? new Color(0.95f, 0.55f, 0.3f) : new Color(0.95f, 0.35f, 0.3f);
        }

        // ---- layout --------------------------------------------------------------------------------------------

        /// <summary>The top of the capitals in the name's first line (tags are all caps). The text bounds are the font's line,
        /// which is higher.</summary>
        private float TopOfCaps(TextMeshProUGUI name, float size)
        {
            var info = name.textInfo;
            return info.lineCount > 0 ? info.lineInfo[0].baseline + 2f * _capMiddle * size : name.textBounds.max.y;
        }

        private TextMeshProUGUI NewText(string childName, TextMeshProUGUI name)
        {
            var text = Child(childName).AddComponent<TextMeshProUGUI>();
            text.font = name.font;
            text.fontSharedMaterial = name.fontSharedMaterial;
            text.fontStyle = name.fontStyle;
            // By the baseline, which all fonts share. Not CaplineLeft: that goes by the capital height each font asset states,
            // and the game's Cyrillic one states 0, so a word with only Cyrillic letters sat half a letter too high.
            text.alignment = TextAlignmentOptions.BaselineLeft;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            text.color = Color.clear;
            text.rectTransform.pivot = new Vector2(0f, 0.5f);
            text.rectTransform.sizeDelta = new Vector2(100f, Height);
            return text;
        }

        private Label Words(string childName, TextMeshProUGUI name, float size)
        {
            var text = NewText(childName, name);
            text.fontSize = size;
            return new Label(text);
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
