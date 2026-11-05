using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Item 4: Players.OwnHealth (Generated 90) reproduces the joiner's skipped PlayerHealth.Fetch, but only about 1 s after
    // the joiner's Generated; until then the joiner's own copy shows 100/100 and ignores max-health upgrades. Its own copy
    // can be set right away: UpdateHealthRPC(int, int, bool, bool) is MasterAndOwnerOnlyRPC (acs/PlayerHealth.cs:505-544),
    // and with healthSet == false it assigns maxHealth and health with no effect and sets healthSet, the end state of Fetch
    // (:197-221). Values computed exactly like Fetch, from the host's stats.
    // Joiner only: the host's copy and other players' copies stay for Players.OwnHealth. A carried-over joiner may still run
    // its own vanilla Fetch, whose effect=true broadcast would flash green on copies that already had healthSet; its own copy
    // just gets the same values again. A modded joiner's JoinerHealthFetch then sees healthSet and stays out.
    // Skipped when the host's copy already has healthSet: the owner reported its own value, so its copy is right.
    // After Level.Stats (100), before Level.LoadingRelease (900). Never blocks for long: the steamID (owner's
    // AddToStatsManagerRPC, sent from PlayerAvatar.Start right after NetworkManager.PlayerSpawnedRPC) usually is already here.
    internal sealed class OwnHealthEarlyStep : ICatchUpStep
    {
        private const float SteamIdWait = 2.5f;

        public CatchUpStage Stage => CatchUpStage.InScene;
        public int Order => 850;
        public string Name => "Players.OwnHealthEarly";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var gd = GameDirector.instance;
            var a = gd == null ? null : gd.PlayerList.FirstOrDefault(x => PlayerLinks.OwnedBy(x, e.Player));
            if (a == null || a.playerHealth == null) yield break;
            int level = JoinTracker.LevelSerial;

            float until = Time.realtimeSinceStartup + SteamIdWait;
            while (a != null && string.IsNullOrEmpty(a.steamID) && Time.realtimeSinceStartup < until) yield return null;

            yield return () =>
            {
                var h = a != null ? a.playerHealth : null;
                if (h == null || h.photonView == null || h.healthSet || StatsManager.instance == null) return;
                string sid = SemiFunc.PlayerGetSteamID(a);
                if (string.IsNullOrEmpty(sid)) return;
                if (!e.Once($"ownhp-early:{level}:{h.photonView.ViewID}")) return;

                // Same values as Fetch.
                int max = 100 + StatsManager.instance.GetPlayerMaxHealth(sid);
                int hp = StatsManager.instance.GetPlayerHealth(sid);
                if (hp <= 0) hp = 1;
                hp = Mathf.Clamp(hp, 0, max);
                if (SemiFunc.RunIsArena()) hp = max;

                if (Net.Rpc(h.photonView, "UpdateHealthRPC", e.Player, hp, max, false, false))
                    Log.Info($"{e.Name}: set their own health to {hp}/{max} early (late join skips PlayerHealth.Fetch)");
            };
        }
    }
}
