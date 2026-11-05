using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // W3 (C) / [15][26] (client side of Host/Steps/Map/PropSwitchStep): give every ValuablePropSwitch the host's state.
    // The valuable side is turned on wherever we show decor the host does not. The decor side is turned on only where our
    // valuable side holds no valuable (hiding it would hide that valuable too), which is what Setup would pick there.
    internal static class PropSwitchSync
    {
        private const float Tolerance = 0.05f;

        internal static void Init() => ModChannel.Register(ModChannel.Kind.PropSwitches, OnSwitches);

        private static void OnSwitches(object payload)
        {
            if (!ClientState.MaybeLate) return;
            if (!(payload is object[] d) || d.Length != 5 || !(d[0] is string level) || !(d[1] is int[] views) || !(d[2] is int[] index)
                || !(d[3] is byte[] prop) || !(d[4] is float[] pos)) return;
            int n = views.Length;
            if (index.Length != n || prop.Length != n || pos.Length != n * 3) return;
            if (Plugin.Instance != null) Plugin.Instance.StartCoroutine(Apply(level, views, index, prop, pos, LevelGenerator.Instance));
        }

        private static IEnumerator Apply(string level, int[] views, int[] index, byte[] prop, float[] pos, LevelGenerator lg)
        {
            // Our own VolumesAndSwitchSetupRoutine (from the host's W3 replay) must be done, or its later Setup() calls
            // would undo the correction (acs/ValuableDirector.cs:700-767).
            float until = Time.realtimeSinceStartup + 30f;
            while (true)
            {
                if (lg == null || LevelGenerator.Instance != lg) yield break; // level changed
                var vd = ValuableDirector.instance;
                if (vd != null && vd.volumeSetupState == ValuableDirector.VolumeSetupState.Ready) break;
                if ((vd != null && vd.volumeSetupState == ValuableDirector.VolumeSetupState.Cancelled) || Time.realtimeSinceStartup > until)
                {
                    Log.Debug("client: prop switch states not applied, our volume setup did not finish");
                    yield break;
                }
                yield return new WaitForSecondsRealtime(0.25f);
            }
            if (RunManager.instance == null || RunManager.instance.levelCurrent == null || RunManager.instance.levelCurrent.name != level) yield break;

            var modules = new Dictionary<int, ValuablePropSwitch[]>();
            ValuablePropSwitch[] loose = null;
            int changed = 0, missing = 0;
            for (int i = 0; i < views.Length; i++)
            {
                var p = new Vector3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]);
                var sw = Resolve(views[i], index[i], p, modules, ref loose);
                if (sw == null) { missing++; continue; }
                if (SetState(sw, prop[i] != 0)) changed++;
            }
            Log.Info($"client: set {changed} valuable prop switches to the host's state{(missing > 0 ? $" ({missing} not found)" : "")}");
        }

        private static ValuablePropSwitch Resolve(int view, int index, Vector3 p, Dictionary<int, ValuablePropSwitch[]> modules, ref ValuablePropSwitch[] loose)
        {
            if (view != 0)
            {
                if (!modules.TryGetValue(view, out var list))
                {
                    var pv = PhotonView.Find(view);
                    var m = pv != null ? pv.GetComponent<Module>() : null;
                    modules[view] = list = m != null ? m.GetComponentsInChildren<ValuablePropSwitch>(true) : null;
                }
                if (list != null && index >= 0 && index < list.Length && Near(list[index], p)) return list[index];
                // The module or its layout differs here (should not happen): fall back to the position search below.
            }
            loose ??=Object.FindObjectsByType<ValuablePropSwitch>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            ValuablePropSwitch found = null;
            foreach (var sw in loose)
            {
                if (!Near(sw, p)) continue;
                if (found != null) return null; // two switches at one spot: ambiguous
                found = sw;
            }
            return found;
        }

        private static bool Near(ValuablePropSwitch sw, Vector3 p) => sw != null && (sw.transform.position - p).sqrMagnitude <= Tolerance * Tolerance;

        private static bool SetState(ValuablePropSwitch sw, bool hostProp)
        {
            if (sw.ValuableParent == null || sw.PropParent == null) return false;
            if (sw.PropParent.activeSelf == hostProp && sw.ValuableParent.activeSelf == !hostProp) return false;
            if (hostProp && HoldsValuable(sw)) return false;
            sw.SetValuableActive(!hostProp);
            return true;
        }

        // Same test as ValuablePropSwitch.Setup (acs/ValuablePropSwitch.cs:44-65).
        private static bool HoldsValuable(ValuablePropSwitch sw)
        {
            foreach (var v in sw.GetComponentsInChildren<ValuableObject>(true))
                if (v != null && v.gameObject.activeSelf) return true;
            foreach (var c in sw.GetComponentsInChildren<CosmeticWorldObject>(true))
                if (c != null && c.gameObject.activeSelf) return true;
            return false;
        }
    }
}
