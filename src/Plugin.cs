using System;
using System.Linq;
using BepInEx;
using HarmonyLib;
using LateJoin.Core;

namespace LateJoin
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    // Never run two late-join mods: they patch the same flow and some unpatch each other.
    // Soft dependencies only order the load: these must already be in Chainloader.PluginInfos when Compat.Detect
    // runs in our Awake (BepInEx adds each plugin there right before it loads it, in GUID/dependency order).
    [BepInDependency("ricketywrecked.repo.fixesplus", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("Vippy.SharedUpgradesPlus", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("RED.SharePermissions", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("REPOLib", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("proferabg.REPO.RepoAdminMenu", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("redos.joinplayeraudit", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInIncompatibility("ricketywrecked.repo.latejoinplus")]
    [BepInIncompatibility("zichen.latejoinnow")]
    [BepInIncompatibility("repolatejoin.unified")]
    [BepInIncompatibility("cn_xc.LateJoinSimple")]
    [BepInIncompatibility("ozoka.latejoin")]
    [BepInIncompatibility("chaos.holz.laterepo")]
    [BepInIncompatibility("laterepo.fix.runtime")]
    [BepInIncompatibility("knightmike.latejoin")]
    [BepInIncompatibility("jp.laterepo.introfix")]
    [BepInIncompatibility("com.repo.latejoinfixed")]
    [BepInIncompatibility("rebateman.latejoin")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public static Plugin Instance { get; private set; }

        internal static Harmony Harmony;
        private static bool _latePassDone;

        /// <summary>The game has reached its first menu/connect scene; Photon is safe to touch from here on.</summary>
        internal static bool LatePassDone => _latePassDone;

        private void Awake()
        {
            Instance = this;
            Log.Init(Logger);
            Cfg.Bind(Config);

            if (!Cfg.Enabled.Value)
            {
                Logger.LogMessage($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} disabled in config");
                return;
            }

            Compat.Detect();
            if (Compat.OtherLateJoinMod != null)
            {
                Logger.LogError($"Another late-join mod is installed ({Compat.OtherLateJoinMod}). {MyPluginInfo.PLUGIN_NAME} stays off; remove one of them.");
                return;
            }

            Harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            int ok = PatchPass(late: false);

            gameObject.AddComponent<JoinTracker>();
            gameObject.AddComponent<CatchUpRunner>();
            Host.Gate.GateController.Ensure();
            if (Cfg.ClientFixes.Value)
            {
                Client.MapExploredSync.Init();
                Client.PropSwitchSync.Init();
                Client.DeadVoices.Init();
                Client.GimmickJoinerFixes.Init();
                Client.ValuableJoinerFixes.Init();
            }

            Logger.LogMessage($"{MyPluginInfo.PLUGIN_NAME} {MyPluginInfo.PLUGIN_VERSION} loaded ({ok} patch classes, compat: {Compat.Summary()})");
        }

        // PUN types must not be patched while the chainloader runs (other mods touch them during
        // their own Awake, and some PUN statics are not initialised yet). LatePatchPass runs from the
        // first NetworkConnect.Start / MainMenu instead.
        internal static void RunLatePass()
        {
            if (_latePassDone || Harmony == null) return;
            _latePassDone = true;
            int ok = PatchPass(late: true);
            Log.Info($"late patch pass: {ok} patch classes");
        }

        private static int PatchPass(bool late)
        {
            int ok = 0;
            var types = AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly)
                .Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0)
                .Where(t => (t.GetCustomAttributes(typeof(LatePatchAttribute), false).Length > 0) == late)
                .OrderBy(t => t.FullName, StringComparer.Ordinal);
            foreach (var t in types)
            {
                bool client = t.GetCustomAttributes(typeof(ClientFixAttribute), false).Length > 0;
                if (client && !Cfg.ClientFixes.Value) continue;
                try
                {
                    // One class at a time: a game update that breaks one target must not take the rest down.
                    var patched = Harmony.CreateClassProcessor(t).Patch();
                    if (patched != null && patched.Count > 0) ok++; // Prepare() == false patches nothing
                }
                catch (Exception e)
                {
                    Log.Warn($"patch {t.Name} failed, that fix is off: {e.GetBaseException().Message}");
                }
            }
            return ok;
        }
    }

    /// <summary>Patch class is applied in the late pass (after the game's first NetworkConnect/menu start). Required for anything targeting Photon.Pun types.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class LatePatchAttribute : Attribute { }

    /// <summary>Patch class is a client-side fix (helps the machine that runs it when it is a joiner or a non-host). Skipped when Client.Fixes is off.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    internal sealed class ClientFixAttribute : Attribute { }
}
