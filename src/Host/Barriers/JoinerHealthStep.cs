using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // #6/#9: a late joiner's PlayerHealth.Awake runs while its levelCurrent is still the lobby menu (its avatar is created in
    // NetworkManager.Start, before the cached UpdateLevelRPC), so Fetch never starts (acs/PlayerHealth.cs:127-130). It keeps
    // the 100/100 field defaults, ignores max-health upgrades and saved health, and never sends its first UpdateHealthRPC,
    // so everyone else keeps 100/100 with healthSet=false too. The host does what Fetch would have done (:197-221) from its
    // own StatsManager, with the vanilla receiver: UpdateHealthRPC(int, int, bool, bool) [MasterAndOwnerOnlyRPC] (:505),
    // which on a copy with healthSet=false assigns health and maxHealth with no effect and stores the health.
    // Skipped when the host's copy already has healthSet: the owner reported a real value (its own Fetch, our client fix),
    // unless its maxHealth is below what the host's stats give (an upgrade heal set it; only the max is fixed then).
    // Before Players.State (100), which replays other players' health only when the host's copy has healthSet.
    // Item 4: Players.OwnHealthEarly (InScene 850) already gave the joiner's own copy these values; this step still sets the
    // host's copy and everyone else's, and its send to the joiner is then a plain same-value update (no effect, healthSet).
    internal sealed class JoinerHealthStep : ICatchUpStep
    {
        private const float SteamIdWait = 10f;

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 90;
        public string Name => "Players.OwnHealth";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var gd = GameDirector.instance;
            var a = gd == null ? null : gd.PlayerList.FirstOrDefault(x => PlayerLinks.OwnedBy(x, e.Player));
            if (a == null || a.playerHealth == null) yield break;
            int level = JoinTracker.LevelSerial;

            // The host knows the id once the owner's AddToStatsManagerRPC (AllBuffered) arrived; normally long before this.
            float start = Time.realtimeSinceStartup;
            while (a != null && string.IsNullOrEmpty(a.steamID) && Time.realtimeSinceStartup - start < SteamIdWait) yield return null;

            yield return () =>
            {
                var h = a != null ? a.playerHealth : null;
                if (h == null || h.photonView == null || StatsManager.instance == null) return;
                string sid = SemiFunc.PlayerGetSteamID(a);
                if (string.IsNullOrEmpty(sid)) return;
                int max = 100 + StatsManager.instance.GetPlayerMaxHealth(sid);
                // An upgrade heal (UpdateHealthRightAway, e.g. SharedUpgradesPlus for upgrades the joiner lacked) also sets
                // healthSet, with maxHealth counting only the upgrades it sent. Fix the max then, keeping the current health.
                bool maxOnly = h.healthSet && h.health > 0 && h.maxHealth < max;
                // Keyed per view (item 4): an avatar from the joiner's stale scene (#8) leaves the key free for the real one.
                if ((h.healthSet && !maxOnly) || !e.Once($"ownhp:{level}:{h.photonView.ViewID}")) return;

                // Same values as Fetch.
                int hp = maxOnly ? h.health : StatsManager.instance.GetPlayerHealth(sid);
                if (hp <= 0) hp = 1;
                hp = Mathf.Clamp(hp, 0, max);
                if (SemiFunc.RunIsArena()) hp = max;

                // Host copy: what the receiver does (a local call would fail its sender check).
                h.maxHealth = max;
                h.health = hp;
                h.healthSet = true;
                StatsManager.instance.SetPlayerHealth(sid, hp, setInShop: false);

                // Everyone else, one targeted send each. A joiner whose scene is not up yet gets it from its own
                // Players.State step, now that the host's copy has healthSet.
                int sent = 0;
                foreach (var p in PhotonNetwork.PlayerListOthers)
                {
                    var other = JoinTracker.Get(p);
                    if (other != null && other != e && other.Phase < JoinPhase.InScene) continue;
                    if (Net.Rpc(h.photonView, "UpdateHealthRPC", p, hp, max, false, false)) sent++;
                }
                Log.Info(maxOnly
                    ? $"{e.Name}: their max health missed upgrades; set {hp}/{max} for {sent} players"
                    : $"{e.Name}: their health was never reported (late join skips PlayerHealth.Fetch); set {hp}/{max} for {sent} players");
            };
        }
    }
}
