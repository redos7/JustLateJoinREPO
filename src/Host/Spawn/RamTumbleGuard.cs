using System.Reflection;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin.Host.Spawn
{
    // RepoAdminMenu compat: its PlayerTumble.Update prefix calls Settings.isForceTumble(avatar), a Dictionary lookup keyed by
    // avatar.steamID with no null check. A late joiner's tumble exists (PlayerSpawn instantiates it at once) a few frames
    // before the owner's AddToStatsManagerRPC brings the steamID, so the host logs a burst of ArgumentNullException and skips
    // vanilla PlayerTumble.Update for that tumble each of those frames. No id = nobody can have forced that player to tumble,
    // so answer false then. Once the id is known this does nothing. Local only, no network traffic.
    // [LatePatch]: applied after every plugin has loaded, whatever the chainloader order.
    [LatePatch]
    [HarmonyPatch]
    internal static class RamTumbleGuard
    {
        private static MethodBase Target()
        {
            if (!Compat.RepoAdminMenu) return null;
            var t = AccessTools.TypeByName("RepoAdminMenu.Settings");
            return t == null ? null : AccessTools.Method(t, "isForceTumble", new[] { typeof(PlayerAvatar) });
        }

        private static bool Prepare() => Target() != null;

        private static MethodBase TargetMethod() => Target();

        [HarmonyPrefix]
        private static bool Prefix(PlayerAvatar __0, ref bool __result, bool __runOriginal)
        {
            if (!__runOriginal) return false;
            if (__0 != null && !string.IsNullOrEmpty(__0.steamID)) return true;
            __result = false;
            return false;
        }
    }
}
