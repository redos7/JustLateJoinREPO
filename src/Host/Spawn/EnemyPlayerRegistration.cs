using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Host.Spawn
{
    // P4: players are registered with enemies only in EnemyParent.Setup, so an avatar that appears later is missing
    // from EnemyVision / EnemyOnScreen dictionaries; Vision() (host) and Logic() (every machine) then throw
    // KeyNotFoundException and the enemy goes blind for the rest of the level.
    // Runs on every machine: the dictionaries are local state, PlayerAdded is an idempotent TryAdd, and modded
    // existing clients / the joiner itself need it as much as the host. Non-hosts honour Client.Fixes.
    internal static class EnemyRegistration
    {
        internal static bool Active => Net.IsHost || (PhotonNetwork.InRoom && Cfg.ClientFixes.Value);

        // Until every enemy has finished Setup, Setup itself registers the full PlayerList. Adding one avatar earlier
        // would make Vision() start with a partial dictionary and throw on the others.
        internal static bool SetupRegistrationDone()
        {
            var lg = LevelGenerator.Instance;
            return lg != null && (lg.Generated || lg.EnemiesSpawned >= lg.EnemiesSpawnTarget);
        }
    }

    [HarmonyPatch(typeof(PlayerAvatar), "Awake")]
    internal static class AvatarAwakeEnemyRegister
    {
        private static bool Prepare() => !Compat.FixesPlusOn("EnemyTrackerFix");

        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (!EnemyRegistration.Active || __instance == null || __instance.photonView == null) return;
            if (GameDirector.instance == null || !GameDirector.instance.PlayerList.Contains(__instance)) return; // duplicate, destroyed
            var ed = EnemyDirector.instance;
            if (ed == null || ed.enemiesSpawned == null || ed.enemiesSpawned.Count == 0) return;
            if (!EnemyRegistration.SetupRegistrationDone()) return;

            // Gap [1]: on a late joiner an enemy can be spawned with nobody registered (its Setup completed after Generated);
            // the new avatar alone would give it a partial dictionary, so the whole list goes in (TryAdd: a no-op elsewhere).
            int id = __instance.photonView.ViewID;
            var players = GameDirector.instance != null ? GameDirector.instance.PlayerList : null;
            int n = 0;
            foreach (var ep in ed.enemiesSpawned)
            {
                if (!ep || !ep.Enemy) continue;
                try
                {
                    ep.Enemy.PlayerAdded(id);
                    if (players != null)
                    {
                        foreach (var p in players)
                        {
                            if (p && p.photonView && p.photonView.ViewID != 0) ep.Enemy.PlayerAdded(p.photonView.ViewID);
                        }
                    }
                    n++;
                }
                catch (System.Exception e) { Log.Debug($"enemy {ep.name} PlayerAdded failed: {e.Message}"); }
            }
            if (n > 0) Log.Debug($"registered avatar {id} with {n} enemies");
        }
    }

    [HarmonyPatch(typeof(EnemyVision), "OnEnable")]
    internal static class EnemyVisionEnableRegister
    {
        private static bool Prepare() => !Compat.FixesPlusOn("EnemyTrackerFix");

        [HarmonyPrefix]
        private static void Prefix(EnemyVision __instance)
        {
            try
            {
                if (!EnemyRegistration.Active || __instance == null || GameDirector.instance == null) return;
                // Empty means Setup has not registered anyone yet; vanilla fills it, and Vision() waits for that.
                if (__instance.VisionsTriggered == null || __instance.VisionsTriggered.Count == 0) return;
                foreach (var p in GameDirector.instance.PlayerList)
                {
                    if (p && p.photonView) __instance.PlayerAdded(p.photonView.ViewID);
                }
            }
            catch (System.Exception e) { Log.Debug("EnemyVision.OnEnable register: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(EnemyOnScreen), "OnEnable")]
    internal static class EnemyOnScreenEnableRegister
    {
        private static bool Prepare() => !Compat.FixesPlusOn("EnemyTrackerFix");

        [HarmonyPrefix]
        private static void Prefix(EnemyOnScreen __instance)
        {
            try
            {
                if (!EnemyRegistration.Active || __instance == null || GameDirector.instance == null) return;
                if (__instance.OnScreenPlayer == null || __instance.OnScreenPlayer.Count == 0) return;
                foreach (var p in GameDirector.instance.PlayerList)
                {
                    if (p && p.photonView) __instance.PlayerAdded(p.photonView.ViewID);
                }
            }
            catch (System.Exception e) { Log.Debug("EnemyOnScreen.OnEnable register: " + e.Message); }
        }
    }
}
