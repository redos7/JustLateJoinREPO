using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Hashtable = ExitGames.Client.Photon.Hashtable;

namespace LateJoin.Host.Cache
{
    /// <summary>
    /// S3 (docs/vanilla-sync-research.md): the host's own instantiate events (202) for vehicles, valuables and world
    /// cosmetics, this level only, so a vanilla-joiner fix can re-create one object on one joiner with the same view ids
    /// (policy exception 2, targeted raw 202; never cached). Keyed by the root view id (key 7 = InstantiationId = viewIDs[0]).
    /// Only records; sends nothing, so normal games are unchanged.
    /// </summary>
    internal static class InstantiateRecorder
    {
        private static readonly Dictionary<int, Hashtable> Events = new Dictionary<int, Hashtable>();
        // Root view ids whose record is a valuable or a world cosmetic (item 18 ghost candidates).
        private static readonly HashSet<int> SwitchFillers = new HashSet<int>();

        static InstantiateRecorder()
        {
            JoinTracker.NewLevel += () => { Events.Clear(); SwitchFillers.Clear(); };
        }

        /// <summary>
        /// Item 18: recorded valuables and world cosmetics of this level whose root view no longer exists on the host
        /// (destroyed, and the id not reused since: a reuse overwrites the record with the live object). Each is a copy.
        /// </summary>
        internal static List<(int id, Hashtable ev)> DestroyedSwitchFillers()
        {
            var list = new List<(int, Hashtable)>();
            foreach (int id in SwitchFillers)
            {
                if (PhotonView.Find(id) != null || !Events.TryGetValue(id, out var rec)) continue;
                list.Add((id, Copy(rec)));
            }
            return list;
        }

        /// <summary>
        /// A copy of the recorded 202 content for this root view id (keys 0-9 as PUN sent them,
        /// pun/PhotonNetwork.cs:2062-2096). The caller may change it; the record stays as it was.
        /// </summary>
        internal static bool TryGet(int rootViewId, out Hashtable ev)
        {
            ev = null;
            if (!Events.TryGetValue(rootViewId, out var rec)) return false;
            ev = Copy(rec);
            return true;
        }

        internal static void Record(Hashtable sent)
        {
            if (sent == null || !(sent[(byte)7] is int id) || id == 0) return;
            var pv = PhotonView.Find(id);
            // NetworkInstantiate assigns every view id before it calls SendInstantiate (pun/PhotonNetwork.cs:2015-2037),
            // so the root view is already registered here; the GameObject is still inactive.
            if (pv == null || !Wanted(pv)) { Events.Remove(id); SwitchFillers.Remove(id); return; }
            Events[id] = Copy(sent);
            if (pv.GetComponent<ValuableObject>() != null || pv.GetComponent<CosmeticWorldObject>() != null) SwitchFillers.Add(id);
            else SwitchFillers.Remove(id);
        }

        internal static void Forget(int rootViewId) { Events.Remove(rootViewId); SwitchFillers.Remove(rootViewId); }

        private static bool Wanted(PhotonView pv) =>
            pv.GetComponent<ItemVehicle>() != null || pv.GetComponent<ValuableObject>() != null || pv.GetComponent<CosmeticWorldObject>() != null;

        // SendInstantiateEvHashtable is a reused static (cleared on the next send): copy the keys, and the arrays one level
        // deep (viewIDs, instantiation data) so a later change by PUN or the caller never reaches the record.
        private static Hashtable Copy(Hashtable src)
        {
            var h = new Hashtable();
            for (byte k = 0; k <= 9; k++)
            {
                if (!src.ContainsKey(k)) continue;
                var v = src[k];
                if (v is int[] ids) v = (int[])ids.Clone();
                else if (v is object[] data) v = (object[])data.Clone();
                h[k] = v;
            }
            return h;
        }
    }

    // PhotonNetwork.SendInstantiate(InstantiateParameters, bool) runs only on the machine that instantiates, right after it
    // filled the static event table it raises. Host only.
    [LatePatch]
    [HarmonyPatch(typeof(PhotonNetwork), nameof(PhotonNetwork.SendInstantiate))]
    internal static class InstantiateRecorderPatch
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(bool __result)
        {
            if (!__result || !Net.IsHost) return;
            try { InstantiateRecorder.Record(PhotonNetwork.SendInstantiateEvHashtable); }
            catch (Exception e) { Log.Debug("instantiate record failed: " + e.GetBaseException().Message); }
            try { if (LevelCacheWipe.OldSceneEnding) LevelCacheWipe.Uncache(PhotonNetwork.SendInstantiateEvHashtable); }
            catch (Exception e) { Log.Debug("outro instantiate cache removal failed: " + e.GetBaseException().Message); }
        }
    }
}
