using System;
using System.Collections.Generic;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Host.Steps
{
    // W12: a joiner with started=false on page 0 throws ArgumentOutOfRange on the host's next NextLineRPC.
    // On a client InitializeTextTypingLogic/GotoPageLogic call NextLine, which only sends from the master.
    internal sealed class WorldTruckScreenStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 600;
        public string Name => "World.TruckScreen";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var t = TruckScreenText.instance;
            if (t != null && t.started)
            {
                yield return () => Net.Rpc(t, "InitializeTextTypingRPC", e.Player);
                int page = t.currentPageIndex;
                // InitializeTextTypingRPC always resets the joiner to page 0, so the page is always re-sent.
                // currentPageIndex can sit at pages.Count after the last page (acs/TruckScreenText.cs:838-840); GotoPageLogic would index past it.
                if (page > 0 && t.pages != null && page < t.pages.Count)
                    yield return () => Net.Rpc(t, "GotoPageRPC", e.Player, t.currentPageIndex);
                if (t.playerChatBoxState != TruckScreenText.PlayerChatBoxState.Idle)
                    yield return () => Net.Rpc(t, "PlayerChatBoxStateUpdateRPC", e.Player, t.playerChatBoxState);
                // Vanilla state for anyone in the level: it starts the left-behind countdown only if the joiner is outside the truck.
                if (t.selfDestructingPlayers)
                    yield return () => Net.Rpc(t, "SelfDestructPlayersOutsideTruckRPC", e.Player);
            }

            // X36: only !doorClose after TruckScreenOpenStart (the 2 s intro close always runs first); DelayedLevelSwitch is master-only.
            foreach (var o in WorldSync.All<TruckScreenOpen>())
            {
                if (o == null || o.doorClose) continue;
                yield return () => Net.Rpc(o, "TruckScreenOpenStartRPC", e.Player);
            }
        }
    }

    // W20-W23 and the shop parts of W18.
    internal sealed class WorldShopStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 610;
        public string Name => "World.Shop";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // W20: same arguments the host's ShopUpdateCost broadcast carries (acs/PunManager.cs:380).
            var sm = ShopManager.instance;
            var pm = PunManager.instance;
            if (SemiFunc.RunIsShop() && sm != null && pm != null)
                yield return () => Net.Rpc(pm, "UpdateShoppingListRPC", e.Player, sm.totalCost, sm.shoppingListItemNames.ToArray(), sm.shoppingListItemValues.ToArray());

            foreach (var u in WorldSync.All<UpgradeStand>())
            {
                if (u == null) continue;
                if (u.isBroken)
                {
                    yield return () => Net.Rpc(u, "SetBrokenRPC", e.Player);
                    // SetBrokenRPC's own StateSet is master-only, so the joiner needs the state as well.
                    if (u.currentState == UpgradeStand.State.Broken)
                        yield return () => Net.Rpc(u, "StateSetRPC", e.Player, (int)UpgradeStand.State.Broken);
                }
                // W21 / X34
                if (u.rerollCount != 0)
                    yield return () => Net.Rpc(u, "SyncRerollCountRPC", e.Player, u.rerollCount);
                if (u.maxRerollCount >= 0)
                    yield return () => Net.Rpc(u, "SyncMaxRerollCountRPC", e.Player, u.maxRerollCount);
            }

            // The joiner's door state machine waits for its own Generated, then StateUnlocked enables the hinge colliders.
            var door = ShopKeycardDoor.instance;
            if (door != null && door.currentState == ShopKeycardDoor.State.Unlocked)
                yield return () => Net.Rpc(door, "StateSetRPC", e.Player, (int)ShopKeycardDoor.State.Unlocked);

            // W23: later UpdateStateRPC states dereference interactingPlayer on every client (acs/CosmeticShopMachine.cs:256, 763).
            foreach (var c in WorldSync.All<CosmeticShopMachine>())
            {
                if (c == null || c.interactingPlayer == null || c.interactingPlayer.photonView == null) continue;
                if (c.stateCurrent == CosmeticShopMachine.State.Idle) continue;
                yield return () => Net.Rpc(c, "InteractingPlayerSetRPC", e.Player, c.interactingPlayer.photonView.ViewID, (int)c.interactingRarity);
            }
        }
    }

    // W24 / X1: LinkWalkiesRPC (All, unbuffered) is the only thing that sets otherWalkie on clients.
    internal sealed class WorldWalkieStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 620;
        public string Name => "World.Walkies";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            var sent = new HashSet<int>();
            foreach (var l in WorldWalkieLinks.Links.ToArray())
            {
                if (l.Box == null || sent.Contains(l.A)) continue;
                var a = PhotonView.Find(l.A);
                var b = PhotonView.Find(l.B);
                var wa = a != null ? a.GetComponent<ItemWalkieTalkie>() : null;
                var wb = b != null ? b.GetComponent<ItemWalkieTalkie>() : null;
                // ViewIDs are reused; only replay a pair the host still has linked.
                if (wa == null || wb == null || wa.otherWalkie != wb) continue;
                sent.Add(l.A);
                sent.Add(l.B);
                var link = l;
                yield return () => Net.Rpc(link.Box, "LinkWalkiesRPC", e.Player, link.A, link.B, link.Mat);
            }

            // Pairs we did not see being linked (should not happen): link them without a material
            // (matIndex >= walkieMaterials.Length skips SetMaterial on the receiver).
            ItemWalkieBox anyBox = null;
            foreach (var w in WorldSync.All<ItemWalkieTalkie>())
            {
                if (w == null || w.otherWalkie == null) continue;
                var pa = w.GetComponent<PhotonView>();
                var pb = w.otherWalkie.GetComponent<PhotonView>();
                if (pa == null || pb == null || sent.Contains(pa.ViewID) || sent.Contains(pb.ViewID)) continue;
                if (anyBox == null)
                {
                    foreach (var box in WorldSync.All<ItemWalkieBox>())
                        if (box != null) { anyBox = box; break; }
                }
                if (anyBox == null) yield break;
                sent.Add(pa.ViewID);
                sent.Add(pb.ViewID);
                int ida = pa.ViewID, idb = pb.ViewID;
                int noMat = anyBox.walkieMaterials != null ? anyBox.walkieMaterials.Length : 0;
                var bx = anyBox;
                yield return () => Net.Rpc(bx, "LinkWalkiesRPC", e.Player, ida, idb, noMat);
            }
        }
    }

    // [1]/[14]: realtime each joiner reached Generated on the host in this level (its map is built from then on).
    internal static class JoinGeneratedClock
    {
        private static readonly Dictionary<int, float> Times = new Dictionary<int, float>();
        private static bool _hooked;

        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            JoinTracker.PhaseReached += e => { if (e.Phase == JoinPhase.Generated) Times[e.Actor] = e.PhaseAt; };
            JoinTracker.NewLevel += () => Times.Clear();
        }

        internal static float At(JoinEntry e) =>
            e != null && e.LevelSerial == JoinTracker.LevelSerial && Times.TryGetValue(e.Actor, out var t) ? t : -1f;
    }

    // W18: sticky trap and gimmick states.
    internal sealed class WorldGimmickStep : ICatchUpStep
    {
        public WorldGimmickStep()
        {
            JoinGeneratedClock.Hook();
            FloorWithhold.Init();
        }

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 630;
        public string Name => "World.Gimmicks";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            foreach (var tv in WorldSync.All<FlatScreenTV>())
            {
                if (tv == null) continue;
                yield return () => Net.Rpc(tv, "BrokenOrNotRPC", e.Player, tv.broken);
            }

            var cs = ChargingStation.instance;
            if (cs != null && cs.isCharging)
                yield return () => Net.Rpc(cs, "StartChargeRPC", e.Player);

            // [1]/[14]: a live Break that reaches the joiner before its map exists throws at MapObject.Hide before the
            // floor changes, and a Broken that also lands before its Generated leaves the floor intact for good
            // (acs/BreakableFloor.cs:167-229, 347-356). So every break before the joiner reported Generated is replayed,
            // followed by Broken: on a joiner that did apply it, the second Break throws once on the destroyed trigger and
            // Broken ends it (Client/BreakableFloorFix drops it on modded joiners). Breaking is transient.
            // The Generated time is the host's: a carried-over joiner's is replayed at its InScene (up to 3 s late), so a
            // break in that gap is sent again (the duplicate case above). An early SUP health share faking Generated is [16].
            // Item 17 (FloorWithhold): a floor whose live state the host held back from this loading joiner is always
            // replayed (it never got one, so no duplicate), also when the time test above would skip it.
            float generatedAt = JoinGeneratedClock.At(e);
            foreach (var f in WorldSync.All<BreakableFloor>())
            {
                if (f == null) continue;
                if (f.stateCurrent != BreakableFloor.State.Break && f.stateCurrent != BreakableFloor.State.Broken) continue;
                var fpv = f.GetComponent<PhotonView>();
                int fview = fpv != null ? fpv.ViewID : 0;
                bool held = fview != 0 && FloorWithhold.Contains(e, fview);
                float bt = WorldClock.At(f, "break");
                if (!held && (generatedAt < 0f ? WorldSync.SeenLive(e, bt) : bt >= generatedAt)) continue;
                var fl = f;
                yield return () =>
                {
                    Net.Rpc(fl, "StateSetRPC", e.Player, BreakableFloor.State.Break);
                    // Broken ends a duplicate Break at once, even while the host is still in Break (otherwise it would throw
                    // every frame until the host's own Broken). A client's Break and Broken differ only in that impulse.
                    Net.Rpc(fl, "StateSetRPC", e.Player, BreakableFloor.State.Broken);
                    if (held) FloorWithhold.Replayed(e, fview);
                };
            }

            // Drive state is left to X20 (DefaultDriveStateRPC carries it); HP only drives the smoke.
            foreach (var mc in WorldSync.All<MineCart>())
            {
                if (mc == null || mc.minecartHP >= mc.minecartHPMax) continue;
                yield return () => Net.Rpc(mc, "MinecartHPRPC", e.Player, mc.minecartHP);
            }

            foreach (var cw in WorldSync.All<CosmeticWorldObject>())
            {
                if (cw == null) continue;
                yield return () => Net.Rpc(cw, "HealthUpdateRPC", e.Player, cw.healthAmountTarget);
            }
        }
    }
}
