using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Spawn
{
    // Host: everything a late avatar needs when its Start runs (vanilla Start has just called PlayerSpawn()
    // if the host is Generated).
    [HarmonyPatch(typeof(PlayerAvatar), "Start")]
    internal static class AvatarStartPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (!Net.IsHost || __instance == null || __instance.photonView == null) return;
            var owner = __instance.photonView.Owner;
            if (owner == null || owner.IsLocal) return;
            if (GameDirector.instance == null || !GameDirector.instance.PlayerList.Contains(__instance)) return; // duplicate being destroyed
            var lg = LevelGenerator.Instance;
            if (lg == null || SemiFunc.MenuLevel()) return;

            // P6 for avatars that appear after another joiner's LoadingRelease step ran: that joiner's LoadingUI
            // waits for this avatar's flag too. Same Once key as LoadingReleaseStep, so nobody gets it twice.
            var lvl = lg.Level;
            if (lvl != null && (SemiFunc.RunIsLevel(lvl) || SemiFunc.IsLevelShop(lvl) || SemiFunc.IsLevelArena(lvl)) && JoinTracker.AnyPending)
                __instance.StartCoroutine(ReleaseForOtherJoiners(__instance, owner.ActorNumber));

            // P3 / audit [20]: no host-local AddToStatsManagerForced here. The steamID must only come from the owner's
            // AddToStatsManagerRPC. (Head and tumble SetupRPC carry the avatar view id in this build, not the steamID.)

            bool late = lg.Generated || SpawnState.PlayerSpawnRan(lg);
            if (!late) return; // normal flow: Generate() spawns this avatar

            // R4 (second half): this avatar started after the host's PlayerSpawn() but before Generated, so vanilla
            // never spawns it nor creates its death head/tumble. Run PlayerSpawn() again: the spawn gate keeps
            // everyone else in place.
            if (!lg.Generated && (!__instance.spawned || !__instance.playerDeathHead || !__instance.tumble))
            {
                Log.Info($"{owner.NickName}'s avatar arrived during generation; spawning it");
                lg.PlayerSpawn();
            }

            __instance.StartCoroutine(CheckSpawned(__instance, lg));
        }

        private static IEnumerator ReleaseForOtherJoiners(PlayerAvatar av, int ownerActor)
        {
            yield return null;
            // Audit [3]: during the host's Start, wait until the host's copy of this avatar has its flag (see
            // LoadingReleaseStep), so a joiner does not leave loading before the others. The Once keys stay unused meanwhile.
            float until = Time.realtimeSinceStartup + Mathf.Max(0f, Cfg.GeneratedTimeout.Value);
            while (true)
            {
                bool wait;
                try { wait = Net.IsHost && Steps.LoadingReleaseStep.WaitForHostFlag(av, null); }
                catch (Exception e) { Log.Warn("loading release for other joiners failed: " + e.Message); yield break; }
                if (!wait) break;
                if (Time.realtimeSinceStartup >= until) yield break; // still loading: the owner's live send or ReleaseHeldStart covers it
                yield return null;
            }
            try
            {
                var pv = av != null ? av.photonView : null;
                if (!Net.IsHost || pv == null || pv.ViewID == 0) yield break;
                int level = JoinTracker.LevelSerial;
                foreach (var e in JoinTracker.Entries.ToList())
                {
                    if (e.Actor == ownerActor || e.Phase < JoinPhase.InScene || e.LevelSerial != level) continue;
                    if (e.Once($"P6:{level}:{pv.ViewID}")) Net.RpcAsOwner(pv, "LoadingLevelAnimationCompletedRPC", e.Player);
                }
            }
            catch (Exception e) { Log.Warn("loading release for other joiners failed: " + e.Message); }
        }

        // P2: the joiner must end up spawned with a death head and a tumble, or revive and the death replay break.
        private static IEnumerator CheckSpawned(PlayerAvatar av, LevelGenerator lg)
        {
            for (int i = 0; i < 10; i++) yield return null;
            yield return new WaitForSecondsRealtime(0.5f);

            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool ok;
                string name;
                try
                {
                    if (!Net.IsHost || av == null || lg == null || LevelGenerator.Instance != lg) yield break;
                    ok = av.spawned && av.playerDeathHead && av.tumble;
                    name = av.photonView != null && av.photonView.Owner != null ? av.photonView.Owner.NickName : av.name;
                    if (!ok)
                    {
                        Log.Warn($"{name}: spawned={av.spawned} deathHead={(bool)av.playerDeathHead} tumble={(bool)av.tumble} after joining");
                        // One repair: PlayerSpawn() only touches what is missing thanks to the spawn gate.
                        if (attempt == 0 && SpawnState.InPlayerSpawn == 0 && (lg.Generated || SpawnState.PlayerSpawnRan(lg)) && !SemiFunc.MenuLevel())
                            lg.PlayerSpawn();
                    }
                }
                catch (Exception e)
                {
                    Log.Warn("spawn check failed: " + e.Message);
                    yield break;
                }
                if (ok) yield break;
                yield return new WaitForSecondsRealtime(1f);
            }
        }
    }
}
