using System;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Client
{
    // Gap [1], joiner side: enemies come from the room cache and complete EnemyParent.Setup whenever the host's SetupDone
    // serialization lands. One that lands after our GenerateDoneApply skips EnemiesSpawned++, so the cached
    // EnemySpawnTargetRPC(N) is never reached and nobody is registered (acs/EnemyParent.cs:108-137); one that lands before
    // registers only the avatars that exist at that moment. EnemyOnScreen.Logic then waits forever on an empty dictionary,
    // or throws KeyNotFoundException on the first missing avatar (acs/EnemyOnScreen.cs:77-81,117-131).
    // Whenever the spawned-enemy list, the player list or Generated changes: after Generated, register every avatar with
    // every spawned enemy; before it, only top up enemies Setup already registered (the rest still belong to vanilla, and a
    // partial dictionary would make Logic throw on the others). PlayerAdded is a TryAdd. PUN instantiates avatars in its
    // FixedUpdate/LateUpdate dispatch and Logic resumes after Update, so the top-up lands before Logic reads the new key.
    // A no-op unless this machine joined late; Fixes+'s enemy tracker fix already registers both ways on every Awake.
    [ClientFix]
    [HarmonyPatch(typeof(LevelGenerator), "Update")]
    internal static class EnemyJoinerRegistration
    {
        private static bool Prepare() => !Compat.FixesPlusOn("EnemyTrackerFix");

        private static LevelGenerator _gen;
        private static int _enemies = -1;
        private static int _players = -1;
        private static bool _generated;

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(LevelGenerator __instance)
        {
            if (__instance == null || __instance != LevelGenerator.Instance || PhotonNetwork.IsMasterClient || !ClientState.MaybeLate) return;
            var ed = EnemyDirector.instance;
            var gd = GameDirector.instance;
            if (ed == null || ed.enemiesSpawned == null || gd == null || gd.PlayerList == null) return;

            int enemies = ed.enemiesSpawned.Count, players = gd.PlayerList.Count;
            bool generated = __instance.Generated;
            if (__instance == _gen && enemies == _enemies && players == _players && generated == _generated) return;
            _gen = __instance;
            _enemies = enemies;
            _players = players;
            _generated = generated;
            if (enemies > 0 && players > 0) Register(ed, gd, generated);
        }

        private static void Register(EnemyDirector ed, GameDirector gd, bool generated)
        {
            int n = 0;
            foreach (var ep in ed.enemiesSpawned)
            {
                if (!ep || !ep.Enemy) continue;
                var en = ep.Enemy;
                if (!generated && !Registered(en)) continue;
                try
                {
                    foreach (var p in gd.PlayerList)
                    {
                        if (p && p.photonView && p.photonView.ViewID != 0) en.PlayerAdded(p.photonView.ViewID);
                    }
                    n++;
                }
                catch (Exception e) { Log.Debug($"client: enemy {ep.name} registration failed: {e.Message}"); }
            }
            if (n > 0) Log.Debug($"client: {gd.PlayerList.Count} players registered with {n} enemies");
        }

        // Setup's own registration (or ours) already ran for this enemy.
        private static bool Registered(Enemy en) =>
            (en.HasOnScreen && en.OnScreen != null && en.OnScreen.OnScreenPlayer.Count > 0)
            || (en.HasVision && en.Vision != null && en.Vision.VisionsTriggered.Count > 0);
    }
}
