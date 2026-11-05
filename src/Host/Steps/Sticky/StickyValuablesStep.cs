using System;
using System.Collections.Generic;
using LateJoin.Core;

namespace LateJoin.Host.Steps
{
    // X15: only stable states whose receiver is a MasterOnlyRPC flag/visual change. Not replayed on purpose:
    // grab-driven Idle/Active machines (Blender, CrystalBall, IceSaw, Jackhammer, ScreamDoll, WizardTimeGlass,
    // EnergyCrystalChunk, MusicInstrument) re-sync on the next grab/release and some enable hurt colliders;
    // Blender Pop, Egg Explode, ExplosiveTower and SnakeOut explode or enable hurt colliders; TrafficLight cycles in
    // seconds; Scale's weight text is not stored on the host; Gumball sight flags are re-sent per sight change.
    // ValuableTray drops are replayed step by step in StickySequencesStep.
    internal sealed class StickyValuablesStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 710;
        public string Name => "Sticky.Valuables";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // Empty only changes what the next trigger pull shows (sparks instead of flames).
            foreach (var v in StickyUtil.All<FireExtinguisherValuable>())
            {
                if (v == null || v.currentState != FireExtinguisherValuable.States.Empty) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(v) && v.currentState == FireExtinguisherValuable.States.Empty)
                        Net.Rpc(v, "SetStateRPC", e.Player, FireExtinguisherValuable.States.Empty);
                };
            }
            foreach (var v in StickyUtil.All<FlamethrowerValuable>())
            {
                if (v == null || v.currentState != FlamethrowerValuable.States.Empty) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(v) && v.currentState == FlamethrowerValuable.States.Empty)
                        Net.Rpc(v, "SetStateRPC", e.Player, FlamethrowerValuable.States.Empty);
                };
            }

            // The crack visuals are applied by Crack() at the next impact, which reads currentState; State5 (scream,
            // 3 s fuse) and Explode (Explode() spawns a damaging explosion on the receiver) are never sent.
            foreach (var egg in StickyUtil.All<ValuableEgg>())
            {
                if (egg == null) continue;
                var s = egg.currentState;
                if (s != ValuableEgg.EggState.State2 && s != ValuableEgg.EggState.State3 && s != ValuableEgg.EggState.State4) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(egg) && egg.currentState == s) Net.Rpc(egg, "SetStateRPC", e.Player, s);
                };
            }

            // Dead holds while an enemy is near; BreakMedium in StateDead is host-only.
            foreach (var cage in StickyUtil.All<ValuableDesertBirdCage>())
            {
                if (cage == null || cage.stateCurrent != ValuableDesertBirdCage.State.Dead) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(cage) && cage.stateCurrent == ValuableDesertBirdCage.State.Dead)
                        Net.Rpc(cage, "StateSetRPC", e.Player, ValuableDesertBirdCage.State.Dead);
                };
            }

            // Active = driven: engine audio and the speed hurt collider, exactly as every vanilla client has them.
            foreach (var cart in StickyUtil.All<ValuableDesertGolfcart>())
            {
                if (cart == null || cart.currentState != ValuableDesertGolfcart.State.Active) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(cart) && cart.currentState == ValuableDesertGolfcart.State.Active)
                        Net.Rpc(cart, "SetStateRPC", e.Player, (int)ValuableDesertGolfcart.State.Active);
                };
            }
            foreach (var bike in StickyUtil.All<ValuableArcticSnowBike>())
            {
                if (bike == null || bike.currentState != ValuableArcticSnowBike.State.Active) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(bike) && bike.currentState == ValuableArcticSnowBike.State.Active)
                        Net.Rpc(bike, "SetStateRPC", e.Player, (int)ValuableArcticSnowBike.State.Active);
                };
            }

            // Clients only use these for wheel animation and loop sounds; the state machines are host-only.
            foreach (var car in StickyUtil.All<ValuableCar>())
            {
                if (car == null || car.currentState == ValuableCar.State.Inactive) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(car) && car.currentState != ValuableCar.State.Inactive)
                        Net.Rpc(car, "UpdateStateRPC", e.Player, car.currentState);
                };
            }
            foreach (var horse in StickyUtil.All<ValuableHorseOnWheels>())
            {
                if (horse == null || horse.currentState == ValuableHorseOnWheels.State.Inactive) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(horse) && horse.currentState != ValuableHorseOnWheels.State.Inactive)
                        Net.Rpc(horse, "UpdateStateRPC", e.Player, horse.currentState);
                };
            }
            foreach (var plane in StickyUtil.All<ValuablePlane>())
            {
                if (plane == null || plane.currentState == ValuablePlane.State.Inactive) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(plane) && plane.currentState != ValuablePlane.State.Inactive)
                        Net.Rpc(plane, "UpdateStateRPC", e.Player, (int)plane.currentState);
                };
            }

            // Vanilla sends this to Others only on change; the host sends false when it stops.
            foreach (var phone in StickyUtil.All<PhoneValuable>())
            {
                if (phone == null || !phone.phoneRinging) continue;
                yield return () =>
                {
                    if (StickyUtil.Live(phone) && phone.phoneRinging) Net.Rpc(phone, "SetRingRPC", e.Player, true);
                };
            }
        }
    }
}
