using System;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Shared
{
    // Cfg.SpeechSynthGuard: the game's text-to-speech library (Klattersynth.dll, SpeechSynth) throws
    // "IndexOutOfRangeException: index + length > size" from its streaming audio callback, hundreds of times a session.
    // Its PCMSetPositionCallback stores the new play position (0..4095 on the 4096-sample "Speech Loop" clip) in `ai`,
    // and the next PCMReaderCallback runs Array.Clear(data, 0, ai) as if it were a sample count. Unity's read buffer is
    // often shorter than that position, so the clear runs off the end and that buffer of speech is lost.
    // Clamping `ai` to the buffer length is exactly what the clear can do without throwing (the whole buffer silent).
    // Local audio only, on whatever machine runs the mod; vanilla players are unaffected either way.
    // The library is obfuscated: the method and field are found by shape, and the patch turns itself off if they move.
    [HarmonyPatch]
    internal static class SpeechSynthGuard
    {
        private static readonly Type SynthType = AccessTools.TypeByName("Strobotnik.Klattersynth.SpeechSynth");
        private static readonly FieldInfo Silence = SynthType != null ? AccessTools.Field(SynthType, "ai") : null;
        private static readonly MethodInfo Reader = SynthType != null
            ? AccessTools.Method(SynthType, "a", new[] { typeof(float[]) })
            : null;

        private static bool Prepare()
        {
            if (!Cfg.SpeechSynthGuard.Value) return false;
            bool ok = Reader != null && Reader.ReturnType == typeof(void) && Silence != null && Silence.FieldType == typeof(int);
            if (!ok && SynthType != null) Log.Info("speech synth guard: library layout changed, guard off");
            return ok;
        }

        private static MethodBase TargetMethod() => Reader;

        // Audio thread: no Unity API, no logging per call.
        private static void Prefix(object __instance, float[] __0)
        {
            try
            {
                if (__0 == null) return;
                int ai = (int)Silence.GetValue(__instance);
                if (ai > __0.Length) Silence.SetValue(__instance, __0.Length);
            }
            catch { }
        }
    }
}
