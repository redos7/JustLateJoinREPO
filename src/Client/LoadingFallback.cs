using System;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Client
{
    // P6(C): LoadingUI.LateUpdate only sets levelAnimationCompleted once every PlayerList avatar has its own
    // levelAnimationCompleted, which comes from LoadingLevelAnimationCompletedRPC (All, not buffered). The host's
    // LoadingRelease step delivers those at InScene; this is only a fallback for when that did not happen (host
    // without the step, lost message). Only LoadingUI reads the flag (GameDirector.gameStateStart, NetworkManager,
    // VideoOverlay), so releasing it locally sends nothing. Driven from ClientState.Tick, late joins only.
    // Audit [13]: the release must land before vanilla's "Press Back to exit" prompt. SetStart sets
    // NetworkManager.loadingScreenTimer to 10 and the prompt shows at 25 (acs/GameDirector.cs:545-551,
    // acs/NetworkManager.cs:209-216), i.e. 15 s after Start. The hard trigger is that timer itself (PromptGuard, 23):
    // it runs on Time.deltaTime like the prompt and like LoadingUI's level animation (acs/LoadingUI.cs:146-151), so a
    // hitching joiner is not released early while its own animation is still playing. A realtime cap is only the
    // backstop when there is no NetworkManager. When our own animation never completed (LoadingUI's
    // LevelAnimationComplete event threw, acs/LoadingUI.cs:274-277), our own flag is sent the vanilla way as well, so
    // the other clients' screens (and the host's tracker) do not wait for this avatar either.
    internal static class LoadingFallback
    {
        private const float AfterOwnAnimation = 10f;
        /// <summary>Realtime backstop, only without a NetworkManager (no prompt timer to watch).</summary>
        private const float HardCap = 14f;
        /// <summary>Release once the vanilla stuck timer gets this close to its 25 s prompt.</summary>
        private const float PromptGuard = 23f;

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
            var nm = NetworkManager.instance;
            bool cap = nm != null ? nm.loadingScreenTimer >= PromptGuard : waited > HardCap;
            if ((ownDone && waited > AfterOwnAnimation) || cap)
            {
                _released = true;
                ui.levelAnimationCompleted = true;
                if (ownDone)
                {
                    Log.Info($"client: other players' loading-done messages did not arrive after {waited:0}s; releasing the loading screen locally");
                    return;
                }
                if (me == null || me.photonView == null || !me.photonView.IsMine)
                {
                    Log.Info($"client: our own loading animation did not finish after {waited:0}s; releasing the loading screen locally");
                    return;
                }
                Log.Info($"client: our own loading animation did not finish after {waited:0}s; releasing the loading screen and sending our loading-done");
                try { me.LoadingLevelAnimationCompleted(); }
                catch (Exception e) { Log.Debug("client: sending our loading-done failed: " + e.Message); }
            }
        }
    }
}
