using BepInEx.Logging;

namespace LateJoin.Core
{
    internal static class Log
    {
        private static ManualLogSource _src;

        internal static void Init(ManualLogSource src) => _src = src;

        internal static void Info(string msg) => _src?.LogInfo(msg);
        internal static void Warn(string msg) => _src?.LogWarning(msg);
        internal static void Error(string msg) => _src?.LogError(msg);

        /// <summary>Only written when Debug.VerboseLogging is on.</summary>
        internal static void Debug(string msg)
        {
            if (Cfg.Verbose != null && Cfg.Verbose.Value) _src?.LogInfo("[dbg] " + msg);
        }
    }
}
