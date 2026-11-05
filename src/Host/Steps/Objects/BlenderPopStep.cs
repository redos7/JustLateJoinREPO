using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using LateJoin.Host.Barriers;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Item 13 (docs/vanilla-sync-research.md), partial: a blender that popped before the join. Cap, cap collider and bill
    // soup are hidden only in StatePop's stateStart (acs/BlenderValuable.cs:319-338), which always plays a particle
    // explosion (damage 0, its big sound incl. the Global variant, acs/ParticleScriptExplosion.cs:64-75) plus capPop/blast.
    // Behind the held loading screen (HostHold) the host sends the joiner Pop, then, 0.4 s later, the empty state:
    // - both in one joiner dispatch would overwrite stateStart and Pop never runs (:362-370), so they must be apart;
    // - the empty state must land before bladeLerp passes 0.5 (about 1 s at secondsToStart = 2, :178-186), or the blade hurt
    //   collider turns on for the joiner's own avatar. IdleEmpty's stateStart turns it off again and resets the loops
    //   (:290-305). 0.4 s satisfies both; on a joiner hitch the failure is "cap stays" (today's result).
    // Camera shakes are no-ops outside Main, the explosion's investigate is a local SemiEyes glance on a client
    // (acs/EnemyDirector.cs:476-482), and PlayerHealth.Hurt returns outside Main; the hurt colliders' tumble is not
    // state-gated, hence the 4 m guard from the explosion centre and the blade. Only the joiner gets anything.
    // Known limit: the money mesh stays visible and moneyBot unshrunk on a vanilla joiner (only ~12 s of Active reach them).
    // A joiner that runs the mod (the host cannot tell) hides those in its client fix on the empty state.
    // Without a proven hold the joiner keeps today's behaviour: Valuables.States (750) sends the empty state only.
    internal sealed class BlenderPopStep : ICatchUpStep
    {
        private const string Work = "blender pop";
        private const float Gap = 0.4f;
        private const float MinDistance = 4f;
        // Smoke lifetime is at least 2 s (acs/ParticlePrefabExplosion.cs:75).
        private const float Settle = 2.5f;
        // Pop, the gap, IdleEmpty, and the second gap for ActiveEmpty, with margin.
        private const float NeedSeconds = 1.5f;

        // (actor, level, attempt) -> blender instance ids that got Pop.
        private static readonly Dictionary<(int, int, int), HashSet<int>> Popped = new Dictionary<(int, int, int), HashSet<int>>();

        static BlenderPopStep()
        {
            JoinTracker.NewLevel += Popped.Clear;
        }

        public BlenderPopStep()
        {
            HostHold.Interest(Work, e => Cfg.BlenderPop.Value && StickyUtil.All<BlenderValuable>().Any(b => Candidate(b, e)));
        }

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 351;
        public string Name => "Valuables.BlenderPop";

        /// <summary>This joiner got Pop and the empty state from this step: Valuables.States must not send another empty state.</summary>
        internal static bool Handled(JoinEntry e, BlenderValuable b) =>
            e != null && b != null && Popped.TryGetValue((e.Actor, JoinTracker.LevelSerial, e.Attempt), out var ids) && ids.Contains(b.GetInstanceID());

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || !Cfg.BlenderPop.Value) yield break;
            if (!StickyUtil.All<BlenderValuable>().Any(b => Candidate(b, e))) yield break;
            var token = HostHold.Acquire(e, Work);
            if (token == null) yield break; // not held: today's behaviour
            float settle = 0f;
            try
            {
                while (HostHold.ProofPending(e)) yield return null;
                if (!HostHold.Proven(e)) yield break;

                foreach (var b in StickyUtil.All<BlenderValuable>())
                {
                    if (!Ready(b, e)) continue;
                    bool popped = false;
                    yield return () =>
                    {
                        if (!Ready(b, e)) return;
                        popped = Net.Rpc(b, "SetStateRPC", e.Player, BlenderValuable.States.Pop);
                        if (popped) Mark(e, b);
                    };
                    if (!popped) continue;
                    settle = Settle;

                    foreach (var w in Wait(Gap)) yield return w;
                    float emptySentAt = 0f;
                    // Always: this turns the blade hurt collider and the loops off again.
                    yield return () =>
                    {
                        if (b == null) return;
                        emptySentAt = Time.realtimeSinceStartup;
                        Net.Rpc(b, "SetStateRPC", e.Player, BlenderValuable.States.IdleEmpty);
                    };
                    if (b == null || b.currentState != BlenderValuable.States.ActiveEmpty) continue;

                    foreach (var w in Wait(Gap)) yield return w;
                    yield return () =>
                    {
                        // A state the host broadcast after our IdleEmpty reached the joiner after it, in order: that one is current.
                        if (b == null || b.currentState != BlenderValuable.States.ActiveEmpty) return;
                        if (ValuableItemSync.BlenderSetAt(b) >= emptySentAt) return;
                        Net.Rpc(b, "SetStateRPC", e.Player, BlenderValuable.States.ActiveEmpty);
                    };
                }
            }
            finally
            {
                HostHold.Done(token, settle);
            }
        }

        private static IEnumerable<Action> Wait(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        // The host's blender is popped and the joiner did not get any state of it live (Valuables.States' own test).
        private static bool Candidate(BlenderValuable b, JoinEntry e)
        {
            if (!StickyUtil.Live(b) || b.cap == null || b.explosionCenter == null) return false;
            var s = b.currentState;
            if (s != BlenderValuable.States.IdleEmpty && s != BlenderValuable.States.ActiveEmpty) return false;
            return !StickyUtil.SeenLive(e, b, ValuableItemSync.BlenderState) && !Handled(e, b);
        }

        private static bool Ready(BlenderValuable b, JoinEntry e)
        {
            if (!Net.IsHost || !Cfg.BlenderPop.Value || !Candidate(b, e)) return false;
            if (!HostHold.Proven(e) || HostHold.Remaining(e) < NeedSeconds) return false;
            var pgo = b.GetComponent<PhysGrabObject>();
            if (pgo == null || pgo.grabbed || (pgo.playerGrabbing != null && pgo.playerGrabbing.Count > 0)) return false;
            if (!JoinerPosition(e, out var pos)) return false;
            if (Vector3.Distance(pos, b.explosionCenter.position) <= MinDistance) return false;
            return b.blade == null || Vector3.Distance(pos, b.blade.position) > MinDistance;
        }

        // The joiner's avatar as the host sees it (still at its spawn: the joiner has no input behind the loading screen).
        private static bool JoinerPosition(JoinEntry e, out Vector3 pos)
        {
            pos = default;
            var gd = GameDirector.instance;
            if (gd == null || gd.PlayerList == null) return false;
            foreach (var a in gd.PlayerList)
            {
                var pv = a != null ? a.photonView : null;
                if (pv == null || pv.Owner == null || pv.Owner.ActorNumber != e.Actor) continue;
                pos = a.transform.position;
                return true;
            }
            return false;
        }

        private static void Mark(JoinEntry e, BlenderValuable b)
        {
            var key = (e.Actor, JoinTracker.LevelSerial, e.Attempt);
            if (!Popped.TryGetValue(key, out var ids)) Popped[key] = ids = new HashSet<int>();
            ids.Add(b.GetInstanceID());
        }
    }
}
