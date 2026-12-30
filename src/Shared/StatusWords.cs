using System;

namespace LateJoin.Shared
{
    /// <summary>
    /// The words on the status plate, in the language the game is set to: Russian, or English for every other one. A language
    /// only sets what it translates; the rest stays English. The name tag's font has no Cyrillic letters, but the game gives it
    /// a fallback font with all of them. All caps, as the names are, and short: the plate is as wide as its longest row.
    /// </summary>
    internal sealed class StatusWords
    {
        // Loading: the stage, in large letters.
        internal string Loading = "LOADING";
        internal string Building = "BUILDING";
        internal string Loaded = "LOADED";
        internal string Stuck = "STUCK";

        // Loading: what they are doing, or what is wrong.
        internal string OpeningLevel = "OPENING THE LEVEL";
        internal string WaitingForHost = "WAITING FOR HOST";
        internal string PlacingRooms = "PLACING ROOMS";
        internal string SpawningIn = "SPAWNING IN";
        internal string CatchingUp = "CATCHING UP";
        internal string Entering = "ENTERING";
        internal string VerySlow = "GAME VERY SLOW";
        internal string NoSignal = "NO SIGNAL";       // + a time
        internal string TimedOut = "TIMED OUT";

        // In the game: the voice chat.
        internal string JoiningVoice = "JOINING VOICE";
        internal string Connected = "CONNECTED";
        internal string NoVoice = "NO VOICE";
        internal string CantHearOrTalk = "CAN'T HEAR OR TALK";
        internal string MicMuted = "MIC MUTED";
        internal string JoinedIn = "JOINED IN";       // + a time

        internal string Milliseconds = "MS";          // a number +

        private static readonly StatusWords English = new StatusWords();

        private static readonly StatusWords Russian = new StatusWords
        {
            Loading = "ЗАГРУЗКА",
            Building = "СБОРКА УРОВНЯ",
            Loaded = "ЗАГРУЖЕН",
            Stuck = "ЗАВИС",

            OpeningLevel = "ОТКРЫВАЕТ УРОВЕНЬ",
            WaitingForHost = "ЖДЁТ ХОСТА",
            PlacingRooms = "РАССТАВЛЯЕТ КОМНАТЫ",
            SpawningIn = "ПОЯВЛЯЕТСЯ",
            CatchingUp = "СИНХРОНИЗАЦИЯ",
            Entering = "ВХОДИТ В ИГРУ",
            VerySlow = "ИГРА ТОРМОЗИТ",
            NoSignal = "НЕТ СИГНАЛА",
            TimedOut = "ВРЕМЯ ВЫШЛО",

            JoiningVoice = "ПОДКЛЮЧАЕТ ГОЛОС",
            Connected = "ПОДКЛЮЧЁН",
            NoVoice = "НЕТ ГОЛОСА",
            CantHearOrTalk = "НЕ СЛЫШИТ И НЕ СЛЫШЕН",
            MicMuted = "МИКРОФОН ВЫКЛЮЧЕН",
            JoinedIn = "ЗАШЁЛ ЗА",

            Milliseconds = "МС",
        };

        /// <summary>For the game's language right now. It can change at any time, in the settings.</summary>
        internal static StatusWords Current => For(SemiFunc.LocaleGetCode());

        /// <param name="locale">The game's locale code: "ru-RU", "en-US", ...</param>
        internal static StatusWords For(string locale) =>
            locale != null && locale.StartsWith("ru", StringComparison.OrdinalIgnoreCase) ? Russian : English;
    }
}
