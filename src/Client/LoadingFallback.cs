using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Client
{
    // P6(C): LoadingUI.LateUpdate only sets levelAnimationCompleted once every PlayerList avatar has its own
    // levelAnimationCompleted, which comes from LoadingLevelAnimationCompletedRPC (All, not buffered). The host's
    // LoadingRelease step delivers those at InScene; this is only a fallback for when that did not happen (host
    // without the step, lost message). Only LoadingUI reads the flag (GameDirector.gameStateStart, NetworkManager,
    // VideoOverlay), so releasing it locally sends nothing. Driven from ClientState.Tick, late joins only.
    internal static class LoadingFallback
    {
        private const float AfterOwnAnimation = 10f;
        private const float HardCap = 25f;

        private static float _waitingSince = -1f;
        private static bool _released;

        internal static void Reset()
        {
            _waitingSince = -1f;
            _released = false;
        }

        internal static void Tick()
        {
            var ui = LoadingUI.instance;
            var gd = GameDirector.instance;
            var rm = RunManager.instance;
            if (ui == null || gd == null || rm == null) return;

            bool waiting = gd.currentState == GameDirector.gameState.Start && ui.levelAnimationStarted
                           && !ui.levelAnimationCompleted && !rm.skipLoadingUI;
            if (!waiting)
            {
                _waitingSince = -1f;
                return;
            }
            if (_released) return;

            float now = Time.realtimeSinceStartup;
            if (_waitingSince < 0f) _waitingSince = now;
            float waited = now - _waitingSince;

            var me = PlayerAvatar.instance;
            bool ownDone = me != null && me.levelAnimationCompleted;
            if ((ownDone && waited > AfterOwnAnimation) || waited > HardCap)
            {
                _released = true;
                ui.levelAnimationCompleted = true;
                Log.Info($"client: other players' loading-done messages did not arrive after {waited:0}s; releasing the loading screen locally");
            }
        }
    }
}
