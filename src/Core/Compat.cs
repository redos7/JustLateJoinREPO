using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace LateJoin.Core
{
    /// <summary>Other mods we defer to or cooperate with. Detected once in our Awake; the soft dependencies on Plugin make
    /// sure each of them has already been registered by the chainloader at that point.</summary>
    internal static class Compat
    {
        private static readonly string[] LateJoinGuids =
        {
            "ricketywrecked.repo.latejoinplus", "zichen.latejoinnow", "repolatejoin.unified", "cn_xc.LateJoinSimple",
            "ozoka.latejoin", "chaos.holz.laterepo", "laterepo.fix.runtime", "jp.laterepo.introfix", "knightmike.latejoin",
            "com.repo.latejoinfixed", "rebateman.latejoin",
        };

        /// <summary>GUID of another late-join mod, or null.</summary>
        internal static string OtherLateJoinMod;

        /// <summary>RicketyWrecked REPO_Fixes+: already fixes enemy player registration, the extraction softlock, join retry, rejoin voice, PlayerHealth/PhysGrabber guards.</summary>
        internal static bool FixesPlus;
        internal static bool SharePermissions;
        internal static bool SharedUpgradesPlus;
        internal static bool JoinPlayerAudit;
        internal static bool RepoLib;
        internal static bool RepoAdminMenu;

        private static Type _spModConfig;
        private static PropertyInfo _spWhoProp;
        private static FieldInfo _spWhoField;

        internal static void Detect()
        {
            var infos = Chainloader.PluginInfos;
            foreach (var g in LateJoinGuids)
            {
                if (infos.ContainsKey(g)) { OtherLateJoinMod = g; break; }
            }
            FixesPlus = infos.ContainsKey("ricketywrecked.repo.fixesplus");
            SharePermissions = infos.ContainsKey("RED.SharePermissions");
            SharedUpgradesPlus = infos.ContainsKey("Vippy.SharedUpgradesPlus");
            JoinPlayerAudit = infos.ContainsKey("redos.joinplayeraudit");
            RepoLib = infos.ContainsKey("REPOLib");
            RepoAdminMenu = infos.ContainsKey("proferabg.REPO.RepoAdminMenu");
            if (SharePermissions)
            {
                _spModConfig = AccessTools.TypeByName("SharePermissions.Core.ModConfig");
                // Plain reflection (AccessTools logs a warning on every miss); WhoCanJoin is an auto-property today.
                const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                _spWhoProp = _spModConfig?.GetProperty("WhoCanJoin", flags);
                if (_spWhoProp == null) _spWhoField = _spModConfig?.GetField("WhoCanJoin", flags);
            }
        }

        internal static string Summary()
        {
            var on = new List<string>();
            if (FixesPlus) on.Add("Fixes+");
            if (SharePermissions) on.Add("SharePermissions");
            if (SharedUpgradesPlus) on.Add("SharedUpgradesPlus");
            if (JoinPlayerAudit) on.Add("JoinPlayerAudit");
            if (RepoLib) on.Add("REPOLib");
            if (RepoAdminMenu) on.Add("RepoAdminMenu");
            return on.Count == 0 ? "none" : string.Join(", ", on);
        }

        /// <summary>Fixes+ is installed and its fix toggle <paramref name="key"/> (section "Fixes") is on. Unreadable = false, so we apply our own fix.</summary>
        internal static bool FixesPlusOn(string key)
        {
            if (!FixesPlus) return false;
            try
            {
                if (Chainloader.PluginInfos.TryGetValue("ricketywrecked.repo.fixesplus", out var pi) && pi.Instance != null)
                {
                    foreach (var kv in pi.Instance.Config)
                    {
                        if (kv.Key.Section == "Fixes" && kv.Key.Key == key && kv.Value.BoxedValue is bool b) return b;
                    }
                }
            }
            catch (Exception e) { Log.Debug("Fixes+ config read failed: " + e.Message); }
            return false;
        }

        /// <summary>SharedUpgradesPlus with LateJoinSync on already gives joiners the team's upgrades; we then must not touch upgrades.</summary>
        internal static bool SharedUpgradesHandlesLateJoin()
        {
            if (!SharedUpgradesPlus) return false;
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue("Vippy.SharedUpgradesPlus", out var pi) || pi.Instance == null) return false;
                foreach (var kv in pi.Instance.Config)
                {
                    if (kv.Key.Key == "LateJoinSync" && kv.Value.BoxedValue is bool b) return b;
                }
            }
            catch (Exception e) { Log.Debug("SharedUpgradesPlus config read failed: " + e.Message); }
            return false;
        }

        /// <summary>SharePermissions "WhoCanJoin" as a string (Everyone / FriendsOnly / InvitesOnly / Nobody), or null if not installed/readable.</summary>
        internal static string SharePermissionsWhoCanJoin()
        {
            if (_spWhoProp == null && _spWhoField == null) return null;
            try
            {
                object v = _spWhoProp != null ? _spWhoProp.GetValue(null) : _spWhoField.GetValue(null);
                if (v is BepInEx.Configuration.ConfigEntryBase entry) v = entry.BoxedValue;
                return v?.ToString();
            }
            catch (Exception e)
            {
                Log.Debug("SharePermissions WhoCanJoin read failed: " + e.Message);
                return null;
            }
        }
    }
}
