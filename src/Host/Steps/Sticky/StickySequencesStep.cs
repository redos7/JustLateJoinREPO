using System;
using System.Collections.Generic;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Receivers that apply only the delta to the previous value, once per Update, so a jump from 0 to N loses the
    // intermediate steps. These are replayed one value at a time with a gap, so each value is processed in its own
    // joiner frame. Objects are interleaved, so the step lasts about (longest sequence) x Gap.
    //  X2  ItemLadder.SetExtensionIndexRPC(int): IndexChanged() grows the collider by one extensionAmount per change
    //      (acs/ItemLadder.cs:202-206, 674-686); 0 resets it (Retract), so the sequence starts at 0.
    //  X15 ValuableTray.UpdateDropAmountRPC(int): Update hides only trayThings[dropped] and the collider for that index
    //      (acs/ValuableTray.cs:30-62); BreakMedium there is host-only.
    internal sealed class StickySequencesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 790;
        public string Name => "Sticky.Sequences";

        private const float Gap = 0.25f;
        private const int MaxSends = 24;

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            var seqs = new List<IEnumerator<Action>>();
            foreach (var l in StickyUtil.All<ItemLadder>())
                if (l != null && l.extensionIndex > 0) seqs.Add(Ladder(l, e).GetEnumerator());
            foreach (var t in StickyUtil.All<ValuableTray>())
                if (t != null && t.dropped >= 0 && t.trayThings != null && t.trayThings.Count > 0) seqs.Add(Tray(t, e).GetEnumerator());

            try
            {
                while (seqs.Count > 0)
                {
                    for (int k = seqs.Count - 1; k >= 0; k--)
                    {
                        var s = seqs[k];
                        if (!s.MoveNext()) { s.Dispose(); seqs.RemoveAt(k); continue; }
                        yield return s.Current;
                    }
                    if (seqs.Count == 0) break;
                    float until = Time.realtimeSinceStartup + Gap;
                    while (Time.realtimeSinceStartup < until) yield return null;
                }
            }
            finally
            {
                foreach (var s in seqs) s.Dispose();
            }
        }

        // Re-reads the host value before every send. If the host changes it meanwhile (its own broadcast reaches the
        // joiner too), the climb restarts from 0 so the joiner's collider is rebuilt from scratch.
        private static IEnumerable<Action> Ladder(ItemLadder l, JoinEntry e)
        {
            int target = l.extensionIndex;
            int i = 0;
            for (int n = 0; n < MaxSends; n++)
            {
                if (!StickyUtil.Live(l)) yield break;
                int live = l.extensionIndex;
                if (live <= 0) yield break; // the host retracted and broadcast 0 itself
                if (live != target) { target = live; i = 0; }
                if (i > target) yield break;
                int idx = i++;
                yield return () => Net.Rpc(l, "SetExtensionIndexRPC", e.Player, idx);
            }
        }

        // Hiding is idempotent, so a host drop during the replay just ends the climb at the newest value.
        private static IEnumerable<Action> Tray(ValuableTray t, JoinEntry e)
        {
            int i = 0;
            for (int n = 0; n < MaxSends; n++)
            {
                if (!StickyUtil.Live(t) || t.trayThings == null) yield break;
                int last = Mathf.Min(t.dropped, t.trayThings.Count - 1);
                if (i > last) yield break;
                int idx = i++;
                yield return () => Net.Rpc(t, "UpdateDropAmountRPC", e.Player, idx);
            }
        }
    }
}
