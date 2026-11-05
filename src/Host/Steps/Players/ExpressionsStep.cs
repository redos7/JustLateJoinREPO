using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // [21]: expressions other players hold toggled (keys 1-6 or the wheel). PlayerExpression sends
    // PlayerExpressionSetRPC(int, float) All only on the !isExpressing edge (acs/PlayerExpression.cs:203-216), and remote
    // faces read only playerAvatar.playerExpressions (:566-575), so the joiner shows a neutral face until the next toggle.
    // The host's copy of the dictionary and stopExpressing is exactly what its own receivers applied. OwnerOnlyRPC on the
    // avatar view (acs/PlayerAvatar.cs:1985-1992), so other avatars are lent; the receiver only assigns the entry and
    // clears stopExpressing, idempotent for a joiner that saw the toggle live.
    internal sealed class ExpressionsStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 180;
        public string Name => "Players.Expressions";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            int level = JoinTracker.LevelSerial;
            float until = UnityEngine.Time.realtimeSinceStartup + PlayerLinks.LendWait;
            foreach (var a in PlayerLinks.Others(e))
            {
                if (Active(a).Count == 0) continue;
                foreach (var wait in PlayerLinks.AwaitLendable(a, until)) yield return wait; // [44]
                foreach (int idx in Active(a))
                {
                    int i = idx;
                    yield return () => Send(a, i, e, level);
                }
            }
        }

        // Indices with a held face: a value above zero and not stopped (PlayerExpressionStopRPC zeroes and stops it).
        private static List<int> Active(PlayerAvatar a)
        {
            var list = new List<int>();
            if (a == null || a.deadSet || a.playerExpressions == null || a.playerExpression == null || a.playerExpression.expressions == null) return list;
            var exprs = a.playerExpression.expressions;
            foreach (var kv in a.playerExpressions.ToList())
            {
                if (kv.Value <= 0f || kv.Key < 0 || kv.Key >= exprs.Count || exprs[kv.Key] == null || exprs[kv.Key].stopExpressing) continue;
                list.Add(kv.Key);
            }
            return list;
        }

        private static void Send(PlayerAvatar a, int idx, JoinEntry e, int level)
        {
            if (a == null || a.photonView == null || PlayerLinks.OwnedBy(a, e.Player)) return;
            if (!Active(a).Contains(idx) || !a.playerExpressions.TryGetValue(idx, out float percent)) return;
            if (!e.Once($"EXPR:{level}:{e.Attempt}:{a.photonView.ViewID}:{idx}")) return;
            // (int, float), as PlayerAvatar.PlayerExpressionSet sends them.
            Net.RpcAsOwner(a.photonView, "PlayerExpressionSetRPC", e.Player, idx, percent);
        }
    }
}
