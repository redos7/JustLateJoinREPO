using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Host.Barriers
{
    // #17: a pending joiner's avatar stands at its spawn on the host for the whole load and every enemy can see and chase
    // it (acs/EnemyVision.cs:213-226, acs/Enemy.cs:302). Hurt is dropped until the joiner is in Main (acs/PlayerHealth.cs:401),
    // so an enemy that locked on during the load hits the moment the loading screen drops. Enemy AI runs on the host, so
    // the host keeps the joiner's steamID in EnemyDirector.debugNoVision (the list vanilla's no-aggro command uses,
    // acs/PunManager.cs:1268-1281) while it is pending, plus a short grace after it joined. Host-local, nothing is sent.
    internal static class LoadShield
    {
        private const float GraceAfterJoin = 4f;

        // steamIDs this class added to the current EnemyDirector's list
        private static readonly HashSet<string> Added = new HashSet<string>();
        private static EnemyDirector _director;

        private static bool _hooked;

        internal static void TryShield(PlayerAvatar a)
        {
            if (!_hooked) { _hooked = true; JoinTracker.PhaseReached += OnPhase; }
            if (!Net.IsHost || a == null || a.photonView == null || !JoinTracker.IsPending(a)) return;
            var tracker = JoinTracker.Instance;
            var ed = EnemyDirector.instance;
            string id = a.steamID;
            if (tracker == null || ed == null || ed.debugNoVision == null || string.IsNullOrEmpty(id)) return;
            if (_director != ed) { Added.Clear(); _director = ed; } // per-scene list: the old one went with its scene
            if (Added.Contains(id) || ed.debugNoVision.Contains(id)) return; // ours already, or the host's own no-aggro
            var dbg = DebugCommandHandler.instance;
            if (dbg != null && dbg.enemyNoVision != null && dbg.enemyNoVision.Contains(id)) return;
            ed.debugNoVision.Add(id);
            Added.Add(id);
            Log.Info($"{a.photonView.Owner?.NickName}: enemies ignore them while they load");
            tracker.StartCoroutine(Hold(a, a.photonView.Owner, id, ed));
        }

        // A timed-out joiner was released below; EnterInScene clears Excluded once it shows progress again, so shield it again.
        private static void OnPhase(JoinEntry e)
        {
            try
            {
                if (e == null || e.Phase != JoinPhase.InScene || e.Excluded) return;
                var gd = GameDirector.instance;
                if (gd == null) return;
                foreach (var a in gd.PlayerList)
                {
                    if (a != null && a.photonView != null && a.photonView.Owner == e.Player) { TryShield(a); break; }
                }
            }
            catch (Exception ex) { Log.Warn("load shield re-check failed: " + ex.GetBaseException().Message); }
        }

        private static IEnumerator Hold(PlayerAvatar a, Player owner, string id, EnemyDirector ed)
        {
            bool joined = false;
            while (true)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                bool stop;
                try
                {
                    if (ed == null || EnemyDirector.instance != ed || _director != ed) yield break; // level changed; the list is gone
                    var e = JoinTracker.Get(owner);
                    joined = e == null && a != null && Net.InRoom(owner);
                    // Joined (entry removed), left, or timed out: a stuck joiner must not stay untargetable all level.
                    stop = !Net.IsHost || a == null || e == null || e.Excluded;
                }
                catch (Exception ex)
                {
                    Log.Warn("load shield check failed: " + ex.GetBaseException().Message);
                    stop = true;
                }
                if (stop) break;
            }
            if (joined) yield return new WaitForSecondsRealtime(GraceAfterJoin);
            Release(id, ed);
        }

        private static void Release(string id, EnemyDirector ed)
        {
            try
            {
                if (ed == null || _director != ed || !Added.Remove(id)) return;
                var dbg = DebugCommandHandler.instance;
                if (dbg != null && dbg.enemyNoVision != null && dbg.enemyNoVision.Contains(id)) return; // the host turned it on meanwhile
                ed.debugNoVision?.Remove(id);
            }
            catch (Exception e) { Log.Warn("load shield release failed: " + e.GetBaseException().Message); }
        }
    }

    // The steamID becomes known here, from the owner's AddToStatsManagerRPC or vanilla's NetworkManager.OnPlayerEnteredRoom (acs/NetworkManager.cs:236-240).
    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.AddToStatsManagerForced))]
    internal static class LoadShieldOnId
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance) => LoadShield.TryShield(__instance);
    }
}
