using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LateJoin.Core
{
    /// <summary>When a group of catch-up steps runs for a joiner.</summary>
    internal enum CatchUpStage
    {
        /// <summary>On <see cref="JoinPhase.InScene"/>: the joiner's views exist (its cache is ahead of anything we send). Level structure: level id, stats, modules, navmesh, loading screen release.</summary>
        InScene,
        /// <summary>About 1 s after <see cref="JoinPhase.Generated"/>: the joiner's level, map and death-head links exist. World and player state snapshots.</summary>
        Generated,
        /// <summary>On <see cref="JoinPhase.Joined"/>.</summary>
        Joined,
    }

    /// <summary>
    /// One piece of host-to-joiner catch-up. Implementations are found by reflection (any non-abstract
    /// class in this assembly with a public parameterless constructor) and run once per joiner per level.
    /// </summary>
    internal interface ICatchUpStep
    {
        CatchUpStage Stage { get; }
        /// <summary>Lower runs first within a stage. Steps run strictly one after another.</summary>
        int Order { get; }
        string Name { get; }
        /// <summary>
        /// Lazily yields one action per network message (or tiny group). The runner executes at most
        /// Advanced.RpcsPerFrame actions per frame and re-checks host/target/level between actions, so
        /// read game state inside the iterator, at send time. Yield <c>null</c> to just wait a frame.
        /// Use Net.Rpc / Net.RpcAsOwner with <c>e.Player</c> as target. Exceptions skip the rest of the step.
        /// </summary>
        IEnumerable<Action> Build(JoinEntry e);
    }

    internal sealed class CatchUpRunner : MonoBehaviour
    {
        private static List<ICatchUpStep> _steps;
        private readonly Dictionary<int, Coroutine> _running = new Dictionary<int, Coroutine>();

        private void Awake()
        {
            _steps = typeof(CatchUpRunner).Assembly.GetTypes()
                .Where(t => typeof(ICatchUpStep).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface && t.GetConstructor(Type.EmptyTypes) != null)
                .Select(t =>
                {
                    try { return (ICatchUpStep)Activator.CreateInstance(t); }
                    catch (Exception e) { Log.Warn($"catch-up step {t.Name} failed to construct: {e.GetBaseException().Message}"); return null; }
                })
                .Where(s => s != null)
                .OrderBy(s => s.Stage).ThenBy(s => s.Order).ThenBy(s => s.Name, StringComparer.Ordinal)
                .ToList();
            Log.Info($"{_steps.Count} catch-up steps: {string.Join(", ", _steps.Select(s => $"{s.Stage}/{s.Name}"))}");

            JoinTracker.PhaseReached += OnPhase;
            JoinTracker.Dropped += e => Stop(e.Actor);
            JoinTracker.SignalsReset += OnSignalsReset;
        }

        // #8: a later stage started by signals from the joiner's previous scene must not run (or go on) now. Its sends were
        // dispatched before the joiner's new level and map existed, so it runs again in full on the real signal, under the
        // entry's new Attempt (stage key). The InScene stage stays: its sends reach the joiner's new scene.
        private void OnSignalsReset(JoinEntry e)
        {
            if (_pending.TryGetValue(e.Actor, out var q))
            {
                var keep = q.Where(x => x.stage == CatchUpStage.InScene).ToList();
                q.Clear();
                foreach (var x in keep) q.Enqueue(x);
            }
            if (!_current.TryGetValue(e.Actor, out var cur) || cur == CatchUpStage.InScene) return;
            if (_running.TryGetValue(e.Actor, out var c) && c != null) StopCoroutine(c);
            _running.Remove(e.Actor);
            _current.Remove(e.Actor);
            Log.Info($"catch-up {cur} for {e.Name} stopped: it was started by a signal from their previous scene");
            if (q != null && q.Count > 0) _running[e.Actor] = StartCoroutine(Drain(e));
        }

        private void OnPhase(JoinEntry e)
        {
            switch (e.Phase)
            {
                case JoinPhase.InScene: Queue(e, CatchUpStage.InScene, 0f); break;
                // The 1 s lets the joiner's level, map and head links settle after its Generated. When the signal is its own
                // loading-done RPC (a whole loading animation after it became Generated), that time has long passed.
                case JoinPhase.Generated: Queue(e, CatchUpStage.Generated, e.OwnLoadDoneAt >= 0f ? 0f : 1f); break;
                case JoinPhase.Joined: Queue(e, CatchUpStage.Joined, 0f); break;
            }
        }

        // Stages for one actor run in order on one coroutine chain, so a Generated stage never overtakes an unfinished InScene stage.
        private readonly Dictionary<int, Queue<(CatchUpStage stage, float delay, int level, int attempt)>> _pending = new Dictionary<int, Queue<(CatchUpStage, float, int, int)>>();
        /// <summary>Stage the actor's chain has dequeued (waiting for its delay or running).</summary>
        private readonly Dictionary<int, CatchUpStage> _current = new Dictionary<int, CatchUpStage>();

        private void Queue(JoinEntry e, CatchUpStage stage, float delay)
        {
            if (!_pending.TryGetValue(e.Actor, out var q)) _pending[e.Actor] = q = new Queue<(CatchUpStage, float, int, int)>();
            q.Enqueue((stage, delay, JoinTracker.LevelSerial, e.Attempt));
            if (!_running.ContainsKey(e.Actor)) _running[e.Actor] = StartCoroutine(Drain(e));
        }

        private void Stop(int actor)
        {
            if (_running.TryGetValue(actor, out var c) && c != null) StopCoroutine(c);
            _running.Remove(actor);
            _pending.Remove(actor);
            _current.Remove(actor);
        }

        private IEnumerator Drain(JoinEntry e)
        {
            while (_pending.TryGetValue(e.Actor, out var q) && q.Count > 0)
            {
                var (stage, delay, level, attempt) = q.Dequeue();
                _current[e.Actor] = stage;
                if (delay > 0f) yield return new WaitForSecondsRealtime(delay);
                yield return RunStage(e, stage, level, attempt);
            }
            _running.Remove(e.Actor);
            _pending.Remove(e.Actor);
            _current.Remove(e.Actor);
        }

        private static bool StillValid(JoinEntry e, int level) =>
            Net.IsHost && Net.InRoom(e.Player) && JoinTracker.LevelSerial == level && !RunManager.instance.restarting;

        private IEnumerator RunStage(JoinEntry e, CatchUpStage stage, int level, int attempt)
        {
            // #8: InScene runs once per level; later stages once per attempt (see OnSignalsReset).
            string key = stage == CatchUpStage.InScene ? $"{level}" : $"{level}:{attempt}";
            int budget = Mathf.Max(1, Cfg.RpcsPerFrame.Value);
            int sentThisFrame = 0;
            foreach (var step in _steps)
            {
                if (step.Stage != stage) continue;
                if (!StillValid(e, level) || (stage != CatchUpStage.InScene && e.Attempt != attempt)) yield break;
                if (!e.Once($"{stage}:{step.Name}:{key}")) continue;

                IEnumerator<Action> it;
                try { it = step.Build(e)?.GetEnumerator(); }
                catch (Exception ex) { Log.Warn($"catch-up {step.Name} failed to start: {ex.GetBaseException().Message}"); continue; }
                if (it == null) continue;

                int count = 0;
                while (true)
                {
                    if (!StillValid(e, level)) { it.Dispose(); yield break; }
                    Action act;
                    try
                    {
                        if (!it.MoveNext()) break;
                        act = it.Current;
                    }
                    catch (Exception ex) { Log.Warn($"catch-up {step.Name} for {e.Name} stopped: {ex.GetBaseException().Message}"); break; }

                    if (act == null) { sentThisFrame = 0; yield return null; continue; }
                    try { act(); count++; }
                    catch (Exception ex) { Log.Warn($"catch-up {step.Name} message for {e.Name} failed: {ex.GetBaseException().Message}"); }

                    if (++sentThisFrame >= budget) { sentThisFrame = 0; yield return null; }
                }
                it.Dispose();
                Log.Debug($"catch-up {stage}/{step.Name} for {e.Name}: {count} messages");
            }
        }
    }
}
