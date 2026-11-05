using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Audit [4]: Birthday Boy balloons are local objects made only by SpawnBalloonRPC (All, unbuffered). Without them
    // the joiner cannot see balloons the host still pops on its avatar, and every later RemoveBalloonRPC throws there.
    // Despawned boys are included: DespawnRPC only hides EnableObject and the balloons stay in the level.
    // Not fixed: the per-boy balloon colour (myIndex is set only by CheckForDuplicates on SpawnRPC, never replayed).
    // Known gap: dedupe uses the shared LiveSince rule, so for a transition/carried-over joiner a balloon spawned after
    // its views existed but before its InScene is sent again (one stray balloon at level start; accepted).
    internal sealed class BirthdayBalloonsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 735;
        public string Name => "Sticky.BirthdayBalloons";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var boy in StickyUtil.AllIncludingInactive<EnemyBirthdayBoy>())
            {
                if (boy == null || boy.balloons == null) continue;
                foreach (var kv in boy.balloons.ToList())
                {
                    var key = kv.Key;
                    var go = kv.Value;
                    yield return () => Send(boy, key, go, e);
                }
            }
        }

        // SpawnBalloonRPC(Vector3 keyPos, Vector3 spawnPos, Vector3 spawnScale, float randomSpeed), MasterOnlyRPC. The key
        // must be the exact dictionary key: Remove/PopAll look it up by Vector3 equality. A second copy would overwrite
        // balloons[key] on the joiner and orphan the first object, so keys broadcast live are skipped. Popped balloons
        // are sent too: popped is host-only and the balloon stays (for everyone) until the host's RemoveBalloonRPC.
        private static void Send(EnemyBirthdayBoy boy, Vector3 key, GameObject go, JoinEntry e)
        {
            if (boy == null || go == null || boy.balloons == null) return;
            if (!boy.balloons.TryGetValue(key, out var cur) || cur != go) return;
            var bb = go.GetComponentInChildren<BirthdayBoyBalloon>();
            if (bb == null || bb.moveTransform == null) return;
            if (StickyUtil.SeenLive(e, boy, BalloonKey(key))) return;
            Net.Rpc(boy, "SpawnBalloonRPC", e.Player, key, bb.moveTransform.position, bb.moveTransform.localScale, bb.randomSpeed);
        }

        internal static string BalloonKey(Vector3 v) => "balloon:" + F(v.x) + ";" + F(v.y) + ";" + F(v.z);

        private static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
    }

    [HarmonyPatch(typeof(EnemyBirthdayBoy), "SpawnBalloonRPC")]
    internal static class BirthdayBalloonSpawnRecord
    {
        [HarmonyPostfix, HarmonyWrapSafe]
        private static void Postfix(EnemyBirthdayBoy __instance, Vector3 _keyPos)
        {
            if (Net.IsHost) StickyUtil.MarkBroadcast(__instance, BirthdayBalloonsStep.BalloonKey(_keyPos));
        }
    }
}
