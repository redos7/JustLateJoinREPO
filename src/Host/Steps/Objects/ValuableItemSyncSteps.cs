using System;
using System.Collections.Generic;
using System.Linq;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // Valuable states that StickyValuablesStep leaves out, each re-checked at send time. Every receiver is a MasterOnlyRPC
    // that only sets state; effects that are not idempotent on the receiver are skipped when the joiner got them live.
    // Runs after Players.HeldObjects (140): the joiner already has the grabs these states depend on.
    internal sealed class ValuableItemStatesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 750;
        public string Name => "Valuables.States";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // [3] TrapActivateRPC() (acs/ValuableCauldronBox.cs:54): destroys the box, shows the cauldron, swaps the impact
            // audio; the break sound and particles play once. Its own !trapTriggered guard makes a repeat a no-op.
            foreach (var cb in StickyUtil.All<ValuableCauldronBox>())
            {
                if (cb == null || !cb.trapTriggered) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(cb) && cb.trapTriggered) Net.Rpc(cb, "TrapActivateRPC", e.Player);
                };
            }

            // [4] SetStateRPC(States) (acs/BlenderValuable.cs:363). The empty states only change the blade and loops; the
            // cap, cap collider and money soup that Pop hid are hidden by the modded joiner's client fix on this RPC
            // (Client/ValuableJoinerFixes). Pop itself is sent only behind a held loading screen, by Valuables.BlenderPop
            // (item 13, Order 351), which then also sent the empty state: skipped here. Pop spawns a particle explosion
            // with its blast sound. Skipped once any state reached the joiner live: the last one broadcast is the current
            // one, and a repeat would play soundBladeStart or soundBladeEnd again (:245, :297).
            foreach (var b in StickyUtil.All<BlenderValuable>())
            {
                if (b == null) continue;
                var s = b.currentState;
                if (s != BlenderValuable.States.IdleEmpty && s != BlenderValuable.States.ActiveEmpty) continue;
                if (StickyUtil.SeenLive(e, b, ValuableItemSync.BlenderState) || BlenderPopStep.Handled(e, b)) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(b) && b.currentState == s && !StickyUtil.SeenLive(e, b, ValuableItemSync.BlenderState) && !BlenderPopStep.Handled(e, b))
                        Net.Rpc(b, "SetStateRPC", e.Player, s);
                };
            }

            // [32] SetStateRPC(States) (acs/JackhammerValuable.cs:156): soundStart once, then the same Active effects as on
            // every client. A release after this reaches the joiner as the host's normal Idle broadcast, in order.
            foreach (var jh in StickyUtil.All<JackhammerValuable>())
            {
                if (jh == null || jh.currentState != JackhammerValuable.States.Active) continue;
                if (StickyUtil.SeenLive(e, jh, ValuableItemSync.JackhammerActive)) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(jh) && jh.currentState == JackhammerValuable.States.Active && !StickyUtil.SeenLive(e, jh, ValuableItemSync.JackhammerActive))
                        Net.Rpc(jh, "SetStateRPC", e.Player, JackhammerValuable.States.Active);
                };
            }

            // [23] SetStateRPC(State, int) (acs/ValuableMusicInstrument.cs:657), the enum and the player's view id as the game
            // sends them (:213): mutes that player's voice and drives the instrument from it. sfxAttach plays once.
            foreach (var inst in StickyUtil.All<ValuableMusicInstrument>())
            {
                if (!InstrumentAttached(inst, e) || StickyUtil.SeenLive(e, inst, ValuableItemSync.InstrumentAttach)) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(inst) && InstrumentAttached(inst, e) && !StickyUtil.SeenLive(e, inst, ValuableItemSync.InstrumentAttach))
                        Net.Rpc(inst, "SetStateRPC", e.Player, ValuableMusicInstrument.State.Attached, inst.attachedPlayer.photonView.ViewID);
                };
            }

            // [37] SpillCocktailRPC() (acs/ValuableCocktail.cs:75): the joiner's Update then hides the liquid and eye, with a
            // short puke visual (no hurt collider) and the spill sound. Its Update skips it once isSpilled, so a repeat is a no-op.
            foreach (var c in StickyUtil.All<ValuableCocktail>())
            {
                if (c == null || !c.isSpilled) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(c) && c.isSpilled) Net.Rpc(c, "SpillCocktailRPC", e.Player);
                };
            }

            // [38] On the scale's own view (GetComponentInParent, acs/ValuableScale.cs:87). Active: only the weight
            // (UpdateWeightRPC(float, int), text only): an Active state would flicker and blank the unit, and the joiner's
            // Idle leaves the text alone. Winner, Loser and Error: UpdateStateRPC(State), one flicker and that state's sound.
            foreach (var s in StickyUtil.All<ValuableScale>())
            {
                if (s == null) continue;
                var st = s.currentState;
                if (st == ValuableScale.State.Active)
                {
                    if (!ValuableItemSync.TryWeight(s, out _)) continue;
                    yield return () =>
                    {
                        if (StickyUtil.Live(s) && s.currentState == ValuableScale.State.Active && ValuableItemSync.TryWeight(s, out var w))
                            Net.Rpc(s.photonView, "UpdateWeightRPC", e.Player, w.value, w.unit);
                    };
                }
                else if (st == ValuableScale.State.Winner || st == ValuableScale.State.Loser || st == ValuableScale.State.Error)
                {
                    if (StickyUtil.SeenLive(e, s, ValuableItemSync.ScaleState)) continue;
                    yield return () =>
                    {
                        if (StickyUtil.Live(s) && s.currentState == st && !StickyUtil.SeenLive(e, s, ValuableItemSync.ScaleState))
                            Net.Rpc(s.photonView, "UpdateStateRPC", e.Player, st);
                    };
                }
            }

            // [28] StandaloneSetupRPC(float) (acs/ValuableDesertExplosiveTowerDynamite.cs:29) only sets the fuse speed, which
            // the master sets in Awake and sends once, unbuffered. Sent on the same view as the game's (GetComponentInParent).
            // A modded joiner holds the fuse until it arrives (Client/ValuableJoinerFixes); a vanilla one already jumped to the end.
            foreach (var dyn in StickyUtil.All<ValuableDesertExplosiveTowerDynamite>())
            {
                if (dyn == null || dyn.enemyBangFuse == null || dyn.enemyBangFuse.standaloneFuseSpeed <= 0f) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(dyn) && dyn.enemyBangFuse != null && dyn.enemyBangFuse.standaloneFuseSpeed > 0f)
                        Net.Rpc(dyn.photonView, "StandaloneSetupRPC", e.Player, dyn.enemyBangFuse.standaloneFuseSpeed);
                };
            }

            // [22] LaunchRPC(Vector3, float) (acs/RockSlideRock.cs:246) is the only carrier of the rock's size. Everything else
            // it sets is used by master-only physics; the joiner hears launchSound once and sees a 0.25 s mesh scale-in.
            foreach (var rock in StickyUtil.All<RockSlideRock>())
            {
                if (!RockLive(rock) || StickyUtil.SeenLive(e, rock, ValuableItemSync.RockLaunch)) continue;
                yield return () =>
                {
                    if (RockLive(rock) && !StickyUtil.SeenLive(e, rock, ValuableItemSync.RockLaunch))
                        Net.Rpc(rock, "LaunchRPC", e.Player, rock.travelDirection, rock.sizeMultiplier);
                };
            }
        }

        // Another player's attach: the joiner cannot be attached, and a pending player's avatar is not linked on the joiner.
        private static bool InstrumentAttached(ValuableMusicInstrument inst, JoinEntry e)
        {
            if (inst == null || inst.currentState != ValuableMusicInstrument.State.Attached) return false;
            var p = inst.attachedPlayer;
            if (p == null || p.isDisabled || p.photonView == null || p.photonView.ViewID == 0 || p.photonView.Owner == null) return false;
            return p.photonView.Owner.ActorNumber != e.Actor && !JoinTracker.IsPending(p.photonView.Owner);
        }

        private static bool RockLive(RockSlideRock rock)
        {
            if (!StickyUtil.Live(rock) || !rock.launched || rock.despawning) return false;
            var pgo = rock.GetComponent<PhysGrabObject>();
            return pgo != null && !pgo.dead;
        }
    }

    // [35] Zero-gravity affects of a crystal held since before the join. The master spawns an affect only when none is
    // active (acs/ValuableDesertZeroGravCrystal.cs:157-170); every client then renews its own copy while the crystal is
    // held (:136-149), which the joiner does once Players.HeldObjects (140) gave it the holders. Each RPC instantiates a
    // local SemiAffect; the physics stays the master's. Affects spawned after the join already reached the joiner.
    internal sealed class ValuableItemZeroGravityStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 755;
        public string Name => "Valuables.ZeroGravity";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            foreach (var c in StickyUtil.All<ValuableDesertZeroGravCrystal>())
            {
                if (c == null) continue;
                var pgo = c.GetComponent<PhysGrabObject>();
                if (pgo == null || pgo.playerGrabbing.Count == 0) continue;

                // CrystalZeroGravityAffectRPC(float), sent with AffectSpawnTime() as the game does (:221-243).
                if (!StickyUtil.SeenLive(e, c, ValuableItemSync.CrystalAffect))
                {
                    yield return () =>
                    {
                        if (StickyUtil.Live(c) && pgo != null && pgo.playerGrabbing.Count > 0 && !StickyUtil.SeenLive(e, c, ValuableItemSync.CrystalAffect))
                            Net.Rpc(c, "CrystalZeroGravityAffectRPC", e.Player, c.lingerTime * 0.5f);
                    };
                }

                // PlayerZeroGravityAffectRPC(int, float) per holder.
                foreach (var g in pgo.playerGrabbing.ToList())
                {
                    if (!Holder(g, e)) continue;
                    int id = g.playerAvatar.photonView.ViewID;
                    string key = ValuableItemSync.PlayerAffect(id);
                    if (StickyUtil.SeenLive(e, c, key)) continue;
                    yield return () =>
                    {
                        if (StickyUtil.Live(c) && pgo != null && pgo.playerGrabbing.Contains(g) && Holder(g, e) && !StickyUtil.SeenLive(e, c, key))
                            Net.Rpc(c, "PlayerZeroGravityAffectRPC", e.Player, id, c.lingerTime * 0.5f);
                    };
                }
            }
        }

        // Same filter as Players.HeldObjects: another player's grabber whose avatar the joiner already has.
        private static bool Holder(PhysGrabber g, JoinEntry e) =>
            g != null && g.photonView != null && g.photonView.Owner != null && g.playerAvatar != null
            && g.playerAvatar.photonView != null && g.playerAvatar.photonView.ViewID != 0
            && g.photonView.Owner.ActorNumber != e.Actor && !JoinTracker.IsPending(g.photonView.Owner);
    }

    // Vehicle state that no earlier step sends. After Players.Seats (130), so the joiner already has the riders.
    internal sealed class ValuableItemVehiclesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 760;
        public string Name => "Valuables.Vehicles";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || ArenaRace.instance) yield break;
            var wrecked = new List<int>();
            foreach (var v in StickyUtil.All<ItemVehicle>())
            {
                if (v == null) continue;

                // [6] SetStateRPC(int) (acs/ItemVehicle.cs:5636), the int as the game sends it (:6325): engine loop, steering
                // and drive input on the joiner. Plays engineStartSound only on a change, so a repeat is silent.
                if (v.currentState == ItemVehicle.State.Active)
                {
                    yield return () =>
                    {
                        if (StickyUtil.Live(v) && v.currentState == ItemVehicle.State.Active)
                            Net.Rpc(v, "SetStateRPC", e.Player, (int)ItemVehicle.State.Active);
                    };
                }

                // [25] SetGrabVisualRPC(int) (:9050): the handle colour and texture offset only; sent on change only (:9034).
                yield return () =>
                {
                    if (StickyUtil.Live(v)) Net.Rpc(v, "SetGrabVisualRPC", e.Player, v.grabVisualState);
                };

                if (ValuableItemSync.Wrecked(v) && v.photonView != null && v.photonView.ViewID != 0 && !VehicleWreckRebuildStep.Handled(e, v))
                    wrecked.Add(v.photonView.ViewID);
            }

            // [7] The last destruction stage is replayed one below (World.ItemSticky), as it explodes on the receiver. A modded
            // joiner sets it locally, without the explosion (Client/ValuableJoinerFixes); vanilla clients ignore the event.
            // The host also refuses a wreck's seat requests (ValuableItemWreckSeatGuard). Re-checked at send time.
            // Item 12: a vehicle World.VehicleWreckRebuild re-created already wrecked is left out (the client fix would skip it).
            if (wrecked.Count > 0)
            {
                yield return () =>
                {
                    var ids = wrecked.Where(id =>
                    {
                        var pv = Photon.Pun.PhotonView.Find(id);
                        var wv = pv != null ? pv.GetComponent<ItemVehicle>() : null;
                        return ValuableItemSync.Wrecked(wv) && !VehicleWreckRebuildStep.Handled(e, wv);
                    }).ToArray();
                    if (ids.Length > 0) ModChannel.Send(ValuableItemSync.WreckedVehicles, ids, e.Player);
                };
            }
        }
    }

    // [29] The sticky TooBig/TooFull message of a valuable box (ScreenMessageRPC(int, int), no sender check,
    // acs/ItemValuableBox.cs:918). World.ItemSticky (520) replays UpdateValueRPC, which sets showValueDelayTimer = 1.3 s
    // (:884-892); ShowValueDelayLogic (:992-1006) then writes the value over the screen. A box that replay touched gets
    // its message 3 s after it (margin for a joiner still hitching after generation); the others are sent at once, and
    // the wait only happens when some box needs it. Plays soundMessageError once. Last in this range, so the wait holds
    // back as few steps as possible.
    internal sealed class ValuableItemBoxMessageStep : ICatchUpStep
    {
        private const float ValueDelay = 3f;

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 769;
        public string Name => "Valuables.BoxMessages";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;
            float until = Time.realtimeSinceStartup + ValueDelay; // World.ItemSticky has finished before this step starts
            var boxes = StickyUtil.All<ItemValuableBox>().Where(b => Needed(b, e)).ToList();
            foreach (var box in boxes.Where(b => !Overwritten(b))) yield return Send(box, e);
            var later = boxes.Where(Overwritten).ToList();
            if (later.Count == 0) yield break;
            while (Time.realtimeSinceStartup < until) yield return null;
            foreach (var box in later) yield return Send(box, e);
        }

        // Re-checked at send time: a change in the meantime was broadcast and reached the joiner.
        private static Action Send(ItemValuableBox box, JoinEntry e) => () =>
        {
            if (StickyUtil.Live(box) && Needed(box, e))
                Net.Rpc(box, "ScreenMessageRPC", e.Player, (int)box.activeStickyMessage.Value, (int)ItemValuableBox.MessageType.Error);
        };

        // A joiner that got the message live still needs it again when World.ItemSticky's replays overwrite the screen.
        private static bool Needed(ItemValuableBox box, JoinEntry e)
        {
            if (box == null || !box.activeStickyMessage.HasValue) return false;
            var m = box.activeStickyMessage.Value;
            if (m != ItemValuableBox.Message.TooBig && m != ItemValuableBox.Message.TooFull) return false;
            return Overwritten(box) || !StickyUtil.SeenLive(e, box, ValuableItemSync.BoxMessage);
        }

        // The conditions of World.ItemSticky's UpdateValueRPC and StateSetRPC replays.
        private static bool Overwritten(ItemValuableBox box)
        {
            var s = box.currentState;
            return box.CurrentValue > 0f || s == ItemValuableBox.State.Full || s == ItemValuableBox.State.ExtractReady;
        }
    }
}
