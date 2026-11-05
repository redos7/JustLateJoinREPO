using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace LateJoin.Client
{
    // The host's World.Walkies replay (LinkWalkiesRPC) re-materials both walkies (acs/ItemWalkieBox.cs:150-153), which
    // drops the occupant colour a joiner set when it saw someone tune in live. The colour is only set on the
    // someoneInThisWalkie edge (acs/ItemWalkieTalkie.cs:392-425), so put it back the same way. In a normal game the
    // link happens when the walkies leave their box, before anyone can be inside, so this finds no occupant.
    [ClientFix]
    [HarmonyPatch(typeof(ItemWalkieBox), "LinkWalkiesRPC")]
    internal static class WalkieRecolour
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(int walkie1ViewID, int walkie2ViewID)
        {
            if (PhotonNetwork.IsMasterClient) return;
            Recolour(walkie1ViewID);
            Recolour(walkie2ViewID);
        }

        private static void Recolour(int viewId)
        {
            var pv = PhotonView.Find(viewId);
            var w = pv != null ? pv.GetComponent<ItemWalkieTalkie>() : null;
            if (w == null || !w.someoneInThisWalkie || w.inThisWalkie == null || w.inThisWalkie.isLocal) return;
            var color = SemiFunc.PlayerGetColorMain(w.inThisWalkie) * 2f;
            Paint(w, color);
            if (w.otherWalkie != null) Paint(w.otherWalkie, color);
        }

        private static void Paint(ItemWalkieTalkie w, Color color)
        {
            if (w.mshRenderersColor == null) return;
            foreach (var r in w.mshRenderersColor)
            {
                if (r != null) r.material.SetColor("_EmissionColor", color);
            }
        }
    }
}
