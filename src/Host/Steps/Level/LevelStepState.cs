using System.Collections.Generic;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Hand-off between the InScene level steps of one joiner (W1 -> W2), and when the host broadcast each module's
    // connection RPC (#2/#7).
    internal static class LevelStepState
    {
        // actor -> LevelSerial in which at least one module connection was replayed to them
        private static readonly Dictionary<int, int> _modulesReplayed = new Dictionary<int, int>();

        // module ViewID -> (LevelSerial, realtime) of the host's live ModuleConnectionSet(Mega)RPC
        private static readonly Dictionary<int, (int level, float at)> _moduleSentAt = new Dictionary<int, (int, float)>();

        static LevelStepState()
        {
            JoinTracker.NewLevel += () => _moduleSentAt.Clear();
        }

        internal static void MarkModulesReplayed(int actor, int level) => _modulesReplayed[actor] = level;

        internal static bool ModulesReplayed(int actor, int level) =>
            _modulesReplayed.TryGetValue(actor, out var l) && l == level;

        internal static void RecordModuleSent(int viewId)
        {
            int level = JoinTracker.LevelSerial;
            if (_moduleSentAt.TryGetValue(viewId, out var r) && r.level == level) return; // keep the first
            _moduleSentAt[viewId] = (level, Time.realtimeSinceStartup);
        }

        /// <summary>
        /// The host's live connection RPC for this module went out after the joiner entered the room, so the joiner has it
        /// queued (RpcTarget.All reaches every room member; a loading joiner's queue is paused, not dropped).
        /// </summary>
        internal static bool ModuleSentLive(int viewId, int level, JoinEntry e) =>
            e != null && _moduleSentAt.TryGetValue(viewId, out var r) && r.level == level && r.at >= e.EnteredAt;
    }
}
