using System;
using System.Collections;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // P3: the host's death head / tumble Setup() sends SetupRPC(playerAvatar.steamID) OthersBuffered. If the joiner's
    // AddToStatsManagerRPC has not been processed yet the id is empty, and every client disables that object.
    // Wait for the id before letting the vanilla coroutine run. The host's id must come only from that owner RPC
    // (audit [20]): the server relayed it to everyone before our SetupRPC, so every receiver can match it.
    internal static class SteamIdWait
    {
        private const float MaxWait = 20f;
        /// <summary>Poll interval once <see cref="MaxWait"/> is over (death head with Cfg.HeadSetupRepair only).</summary>
        private const float SlowPoll = 0.25f;

        /// <param name="untilId">
        /// Item 10 (death head, Cfg.HeadSetupRepair): after <see cref="MaxWait"/> keep waiting instead of sending an empty id.
        /// A cached SetupRPC with an empty id SetActive(false)s the head on every later joiner, and a null id links it to any
        /// avatar whose id is not set yet (acs/PlayerDeathHead.cs:1782-1807). The wait ends when the id arrives, the avatar or
        /// level is gone, or the player dies: then vanilla runs at once with the empty id, so the host's own head works
        /// (its triggered teleport waits for setup, :463-485) and PlayerLinks.TryRepairHead re-buffers the link once the id
        /// arrives. Normal games never wait past the id, which arrives within a second or two.
        /// </param>
        internal static IEnumerator Wrap(IEnumerator original, Func<PlayerAvatar> avatar, string what, bool untilId = false)
        {
            float start = Time.realtimeSinceStartup;
            bool waited = false, extended = false;
            var level = LevelGenerator.Instance;
            while (true)
            {
                PlayerAvatar av;
                try { av = avatar(); }
                catch { av = null; }
                if (av == null || !string.IsNullOrEmpty(av.steamID)) break;
                if (Time.realtimeSinceStartup - start > MaxWait)
                {
                    bool hold;
                    try { hold = untilId && Cfg.HeadSetupRepair.Value && Net.IsHost; }
                    catch { hold = false; }
                    if (!hold)
                    {
                        Log.Warn($"{what} for {av.photonView?.Owner?.NickName}: no player id after {MaxWait:0}s; setting it up anyway");
                        break;
                    }
                    if (LevelGenerator.Instance != level)
                    {
                        Log.Debug($"{what} for {av.photonView?.Owner?.NickName}: level changed while waiting for the player id");
                        yield break;
                    }
                    if (av.deadSet || av.isDisabled)
                    {
                        Log.Warn($"{what} for {av.photonView?.Owner?.NickName}: died without a player id; setting it up now (joiners get a repaired link once the id arrives)");
                        break;
                    }
                    if (!extended)
                    {
                        extended = true;
                        Log.Warn($"{what} for {av.photonView?.Owner?.NickName}: no player id after {MaxWait:0}s; waiting for it (an empty id would hide the head from every later joiner)");
                    }
                    waited = true;
                    yield return new WaitForSecondsRealtime(SlowPoll);
                    continue;
                }
                waited = true;
                yield return new WaitForSecondsRealtime(0.1f);
            }
            if (waited)
            {
                // The owner left while we waited: vanilla destroys the object (NetworkManager.PlayerObjectsLeave).
                PlayerAvatar av = null;
                try { av = avatar(); } catch { }
                if (av == null) yield break;
                Log.Debug($"{what}: waited {Time.realtimeSinceStartup - start:0.0}s for the player id");
            }

            while (true)
            {
                bool next;
                try { next = original.MoveNext(); }
                catch (Exception e)
                {
                    Log.Warn($"{what} failed: {e.GetBaseException().Message}");
                    yield break;
                }
                if (!next) yield break;
                yield return original.Current;
            }
        }
    }

    [HarmonyPatch(typeof(PlayerDeathHead), "Setup")]
    internal static class DeathHeadSetupWait
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerDeathHead __instance, ref IEnumerator __result)
        {
            try
            {
                if (!Net.IsHost || __instance == null || __result == null) return;
                var head = __instance;
                __result = SteamIdWait.Wrap(__result, () => head == null ? null : head.playerAvatar, "death head setup", untilId: true);
            }
            catch (Exception e) { Log.Warn("death head setup wait: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(PlayerTumble), "Setup")]
    internal static class TumbleSetupWait
    {
        [HarmonyPostfix]
        private static void Postfix(PlayerTumble __instance, ref IEnumerator __result)
        {
            try
            {
                if (!Net.IsHost || __instance == null || __result == null) return;
                var tumble = __instance;
                __result = SteamIdWait.Wrap(__result, () => tumble == null ? null : tumble.playerAvatar, "tumble setup");
            }
            catch (Exception e) { Log.Warn("tumble setup wait: " + e.Message); }
        }
    }
}
