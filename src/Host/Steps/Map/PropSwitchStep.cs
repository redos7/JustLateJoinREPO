using System;
using System.Collections.Generic;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // W3 (C) / [15][26]: ValuablePropSwitch.Setup shows PropParent wherever no valuable sits in the switch at that moment
    // (acs/ValuablePropSwitch.cs:44-75), and nothing re-runs it. The host decided at generation; a late joiner decides
    // at our VolumesStep, after the valuables taken since are gone or moved, so it shows decor and colliders there that
    // nobody else has. No vanilla RPC sets a switch, so the host sends every switch's state over the mod channel and a
    // joiner running the mod applies it (Client/PropSwitchSync). Vanilla joiners ignore the event and keep the lossy W3.
    // A switch is keyed by its module's ViewID (modules are room objects: same id on every client) and its index in
    // that module's GetComponentsInChildren (same prefab, same order); its position is sent too as a cross-check, and
    // as the key for a switch outside a module with a view.
    internal sealed class PropSwitchStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 860;
        public string Name => "Map.PropSwitches";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            int level = JoinTracker.LevelSerial;
            int attempt = e.Attempt;
            yield return () =>
            {
                var vd = ValuableDirector.instance;
                if (vd == null || !vd.setupComplete) return;
                // Audit [6]: per attempt, like the runner's stage key (#8). A send from a stale attempt can land in the
                // joiner's previous scene (PropSwitchSync drops it there); the client apply is idempotent.
                if (!e.Once($"W3C:{level}:{attempt}")) return;
                var switches = UnityEngine.Object.FindObjectsByType<ValuablePropSwitch>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                var views = new List<int>();
                var index = new List<int>();
                var prop = new List<byte>();
                var pos = new List<float>();
                var perModule = new Dictionary<Module, ValuablePropSwitch[]>();
                foreach (var sw in switches)
                {
                    if (sw == null || !sw.SetupComplete || sw.ValuableParent == null || sw.PropParent == null) continue;
                    Key(sw, perModule, out int view, out int i);
                    var p = sw.transform.position;
                    views.Add(view);
                    index.Add(i);
                    prop.Add(sw.PropParent.activeSelf ? (byte)1 : (byte)0);
                    pos.Add(p.x); pos.Add(p.y); pos.Add(p.z);
                }
                if (views.Count == 0) return;
                var name = RunManager.instance != null && RunManager.instance.levelCurrent != null ? RunManager.instance.levelCurrent.name : "";
                if (ModChannel.Send(ModChannel.Kind.PropSwitches, new object[] { name, views.ToArray(), index.ToArray(), prop.ToArray(), pos.ToArray() }, e.Player))
                    Log.Debug($"W3C: sent {views.Count} prop switch states to {e.Name}");
            };
        }

        /// <summary>Module ViewID and index of the switch in it, or (0, -1) when it has no module with a view.</summary>
        private static void Key(ValuablePropSwitch sw, Dictionary<Module, ValuablePropSwitch[]> cache, out int view, out int index)
        {
            view = 0;
            index = -1;
            var m = sw.GetComponentInParent<Module>(true);
            var pv = m != null ? m.GetComponent<PhotonView>() : null;
            if (pv == null || pv.ViewID == 0) return;
            if (!cache.TryGetValue(m, out var all)) cache[m] = all = m.GetComponentsInChildren<ValuablePropSwitch>(true);
            index = Array.IndexOf(all, sw);
            if (index >= 0) view = pv.ViewID;
        }
    }
}
