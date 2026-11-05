# Late-join sync coverage: RPC chunk 3

Source list: `chunks/chunk3.txt` (69 receivers). Categories: (1) room cache, (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) GAP.
Game paths are relative to `decomp/acs`. Mod paths are relative to `src`.

Note: the chunk's "sends" column matches by method name, so it includes unrelated classes with an RPC of the same name (for example `SetStateRPC`, `UpdateStateRPC`, `TargetPlayerRPC`). Each row below was classified from the receiver's own class and its own send sites.

**Counts:** cache 0, serialization 0, mod 15, self-healing 10, transient 36, GAP 8.

| rpc | category | reason / where covered |
|---|---|---|
| BreakableFloor.StateSetRPC | (3) mod | `Host/Steps/World/ShopTruckSteps.cs:193-206` replays Break+Broken for pre-Generated breaks; `Client/BreakableFloorFix.cs` handles duplicate Break on modded joiners |
| ClownTrap.TouchNoseRPC | **(6) GAP** | `WarningCount` (ClownTrap.cs:47) is a per-client counter decremented locally in Update (:117-131). A joiner starts at 2, so after earlier touches it plays warnings where the host explodes. Nothing in src touches ClownTrap |
| ClownTrap.HeadSpinDoneRPC | (5) transient | Only send is in private `HeadSpinDone()` (:259), which has no caller. `trapTriggered` is reset locally in Update (:130) and defaults to false |
| CosmeticWorldObject.HealthUpdateRPC | (3) mod | `Host/Steps/World/ShopTruckSteps.cs:216-219` sends `healthAmountTarget` |
| CosmeticWorldObject.BlinkStartRPC | (5) transient | Blink runs for a fixed count (:331-345); the Exploding blink lasts until the 4 s destroy |
| CosmeticWorldObject.ExtractRPC | (3) mod | One-shot reward for players present; `Host/Spawn/CosmeticExtractLateGuard.cs` deliberately withholds it from recent joiners (P13 force-disconnect). The object is destroyed afterwards |
| CosmeticWorldObject.ExplodingSetRPC | (3) mod | `Host/Steps/Sticky/StickyGimmicksStep.cs:59-65` (X24) |
| EnemyDuck.UpdateStateRPC | (4) self-healing | States change every 0.5-5 s on the host (EnemyDuck.cs:211-724) and each change is re-sent to All (:821) |
| EnemyDuck.UpdatePlayerTargetRPC | (4) self-healing | Re-sent at every Notice/attack (:675/:752/:793/:806); the client only uses it for a null-guarded head look (:968) |
| EnemyDuck.IdleBreakerSetRPC | (5) transient | One-shot animation trigger |
| EnemyParent.SpawnRPC | (3) mod | Prefab default is Spawned=true; `Host/Steps/World/EnemySteps.cs:10-26` replays DespawnRPC for parked enemies, and SpawnRPC is deliberately not replayed |
| EnemyParent.DespawnRPC | (3) mod | `Host/Steps/World/EnemySteps.cs:24` |
| EnemyShadow.UpdateStateRPC | (4) self-healing | Follow/Slap/CoolDown/ChooseTarget cycle; every change goes to Others (EnemyShadow.cs:618) |
| EnemyShadow.UpdatePlayerTargetRPC | **(6) GAP** | Sent to Others only on target change (:644-660). The target persists through Follow, Slap and CoolDown (:1087), so a joiner keeps `playerTarget=null`. Nothing in src covers it |
| EnemyShadow.UpdateBendStateRPC | (4) self-healing | Host re-evaluates 5x/s and sends on change (:1172-1192). Bend goes to 2 at every close approach (`reachDownToPlayer`) and on Leave (:1199), so it changes often |
| EnemyShadow.EnableHurtColliderRPC | (5) transient | Slap hit, sound and particles |
| EnemyShadow.ToggleTopColliderRPC | (4) self-healing | Follows every bend change (:1216-1231) |
| EnemyShadow.StartSlapRPC | (5) transient | 0.3 s slap animation start |
| EnemyShadow.UpdateSeesTargetRPC | (4) self-healing | Flag flips constantly while near the target (:553-559) and only matters then (:1342) |
| EnemySpinny.InterruptExplosionRPC | (5) transient | Particles and sound |
| EnemySpinny.MoneyEffectRPC | (5) transient | Particles |
| EnemySpinny.GetAndSyncRandomRotationRPC | (5) transient | Re-sent at the start of each roulette (:552). See the Spinny GAP for the in-progress case |
| EnemySpinny.UpdateStateRPC | (4) self-healing | States change every 1-5 s; each change goes to Others (:1150-1161) |
| EnemySpinny.UpdatePlayerTargetRPC | **(6) GAP** | Sent only at Notice/OnGrabbed (:1231-1234, :1255). A live roulette state on a joiner without a target throws an NRE in Update (`playerTarget.tumble`, :201-210). Nothing in src covers it |
| EnemyTumbler.UpdateStateRPC | (4) self-healing | Hop/tell/tumble cycle; each change goes to All (:579). The anim reads it (EnemyTumblerAnim.cs:106-174) |
| EnemyTumbler.TargetPlayerRPC | (5) transient | `targetPlayer` is read only in master-only logic (:302-615); no client reader (grep EnemyTumblerAnim) |
| EnemyTumbler.OnHurtColliderImpactAnyRPC | (5) transient | Sound |
| EnemyTumbler.OnHurtColliderImpactPlayerRPC | (5) transient | 3 s tumble-hurt override |
| FireExtinguisherValuable.GrabTriggerRPC | (5) transient | Flames run while the trigger is held, which is bounded by the host's fuel timer (:55-66); the next pull re-sends it |
| FireExtinguisherValuable.ReleaseTriggerRPC | (5) transient | Stops flames |
| FireExtinguisherValuable.SetStateRPC | (3) mod | `Host/Steps/Sticky/StickyValuablesStep.cs:24-31` (Empty) |
| ItemMeleeInflatableHammer.ExplosionRPC | (5) transient | One-shot explosion |
| ItemToggle.ToggleItemRPC | (3) mod | `Host/Steps/World/ItemSteps.cs:87-95`, gated by `Host/Steps/Objects/ItemToggleReplay.cs` allowlist |
| ItemToggle.ToggleDisableRPC | (3) mod | `Host/Steps/Sticky/StickyItemsStep.cs:61-67` (X5) |
| ItemVehicle.AIHonkRPC | (5) transient | Sound |
| ItemVehicle.SetSeatGrabberRPC | (3) mod | `Host/Steps/Players/SeatsStep.cs:65-75` |
| ItemVehicle.SetStateRPC | **(6) GAP** | Active holds while anyone is seated (:2942-3038) and is sent only on change (:6318-6330). A joiner stays Idle. Not in SeatsStep, ItemSteps or the Sticky steps |
| ItemVehicle.AirborneWindRPC | (5) transient | Airborne flag, lasts seconds |
| ItemVehicle.TumbleVehicleRPC | (5) transient | Tumbled lasts until the stateTimer runs out, then the host sends SetState |
| ItemVehicle.RequestSeatRPC | (5) transient | Client-to-master request (RpcTarget.MasterClient); nothing for a joiner to receive. See the ValuableBox GAP for the missing host guard |
| ItemVehicle.FinishSeatMountRPC | (3) mod | `Host/Steps/Players/SeatsStep.cs:74` |
| ItemVehicle.ClearSeatRPC | (3) mod | Empty seats are the joiner's default; SeatsStep replays only occupied seats |
| ItemVehicle.SetDriftingRPC | (5) transient | Drift lasts seconds |
| ItemVehicle.DriftBoostEffectsRPC | (5) transient | Effects |
| ItemVehicle.DriftBoostLevelRPC | (5) transient | Level within one drift, plus a sound |
| ItemVehicle.ImpactEffectRPC | (5) transient | Effects |
| ItemVehicle.HonkRPC | (5) transient | Sound (OwnerOnly) |
| ItemVehicle.StartFireWarningRPC | (5) transient | 4-8 s timer before final destruction |
| ItemVehicle.ChangeDestructionStateRPC | (3) mod | `Host/Steps/World/ItemSteps.cs:72-82` replays up to the second-to-last stage (the final stage is the ValuableBox GAP) |
| ItemVehicle.ValuableBoxExplodeRPC | **(6) GAP** | The fully-destroyed stage and the hidden valuable box are never replayed: ItemSteps caps the stage at last-1, and both vanilla routes spawn an explosion on the receiver (:6585-6620, :6712-6723) |
| ItemVehicle.TakeoffCameraShakeRPC | (5) transient | Camera shake |
| ItemVehicle.LandingCameraShakeRPC | (5) transient | Shake and sound |
| ItemVehicle.FallDamageLandingRPC | (5) transient | Effects |
| ItemVehicle.NosediveLandingEffectsRPC | (5) transient | Effects |
| ItemVehicle.WobbleTriggerRPC | (5) transient | Mesh wobble impulse |
| ItemVehicle.SetGrabVisualRPC | **(6) GAP** | Handle colour (0 red, 1 orange, 2 green while a driver is mounted) is sent only on change (:9030-9041). It is re-sent only after a tumble resets `grabVisualStatePrevious` (:8990) |
| ItemVehicle.GoingFastParticlesRPC | (5) transient | Particles while at speed |
| ItemVehicle.EntityHitSoundRPC | (5) transient | Sound |
| ItemVehicle.PlayerHitFeedbackRPC | (5) transient | Sound and shake |
| PhysGrabCart.StateSwitchRPC | (3) mod | `Host/Steps/Sticky/StickyItemsStep.cs:81-87` (X8) |
| PlayerBattery.UpdateAmountPlayersGrabbing | (5) transient | Matters only for the battery owner's energy; any charge on the joiner's own battery starts after it exists and arrives live |
| PlayerBattery.BatteryChargeStart | (5) transient | Same as above; on other players' batteries it only plays the charge tick sound |
| PlayerBattery.BatteryChargeEnd | (5) transient | Same as above |
| ShopRadio.PlayNewClipRPC | **(6) GAP** | `syncedHealth` (smoke, sparks, glitch loop below half health) and the current clip travel only here, on impact (ShopRadio.cs:123-145, 186-200). Nothing in src covers it |
| ShopRadio.RandomClipOnAwakeRPC | **(6) GAP** | Sent only from the host's Start (:59-66), unbuffered. The joiner's own Start does not send, so the joiner plays the prefab clip |
| TrafficLightValuable.SetStateRPC | (4) self-healing | Cycles Green, Yellow, Red, Off within seconds (TrafficLightValuable.cs:152-223) |
| ValuableDesertEnergyCrystalChunk.SetStateRPC | (4) self-healing | Grab-driven Idle/Active (:116-138); re-sent on the next grab or release |
| ValuableDesertEnergyCrystalChunk.ChargeCloudStartRPC | (5) transient | 1-2 s cloud (:68-70) |
| ValuablePlane.UpdateStateRPC | (3) mod | `Host/Steps/Sticky/StickyValuablesStep.cs:106-114` |

## GAPs

### G-rpc3-1 ClownTrap warning count (TouchNoseRPC) — high
- **State:** `ClownTrap.WarningCount` (private int, default 2, ClownTrap.cs:47). Each touch decrements it locally when the head spin finishes (:117-131). At 0, `TrapActivate` (:214-224) starts the countdown and `clownTimer.Invoke()`. `TrapStop` (:191) spawns the blast `particleScriptExplosion.Spawn(.., 1.5f, 100, 300)`.
- **Symptom:** the clown was touched once or twice before the join. On the host's final touch, the joiner plays another warning (arm raise, head spin, warning voice line) instead of the "gonna blow" countdown. No explosion spawns on the joiner, so the joiner takes no blast damage (`PlayerHealth.Hurt` only applies on the owner, PlayerHealth.cs:401). The clown then just vanishes when the host destroys it.
- **Host-side vanilla fix (possible but noisy):** `TouchNoseRPC()`, no arguments. Guard: `SemiFunc.MasterOnlyRPC`. Send it `2 - host.WarningCount` times, spaced so each arm raise and head spin finishes first: `TrapActivate` returns while `trapTriggered`, which resets only in `HeadSpinDoneLogic` from Update. Side effects on the joiner each time: nose squeak, nose emission, arm-raise and head-spin sounds, a warning voice line, local `enemyInvestigate`. Never send it while the host has `CountDownActive`, or when the replay would reach 0.
- **Cleaner fix:** modded joiner. Carry `WarningCount` per clown view over ModChannel and set it on the client.
- **Evidence:** ClownTrap.cs:47, 117-131, 191-225, 233-252. src: no reference to ClownTrap or Trap (grep).

### G-rpc3-2 Spinny target (EnemySpinny.UpdatePlayerTargetRPC) — medium
- **State:** `EnemySpinny.playerTarget`. Sent only at Notice/OnGrabbed (EnemySpinny.cs:1231-1234, 1255) and kept through GoToPlayer and the roulette. `targetAngleDegrees`/`extraSpins` are sent once per roulette (:552).
- **Symptom:** a Spinny noticed someone before the join. The live `UpdateStateRPC(WaitForRoulette/Roulette/...)` then reaches a joiner with a null target, and `Update` throws an NRE every frame for the whole roulette (`playerTarget.tumble`, :201-210). The joiner sees no tether lines or eye override, and the wrong result jingle and particles (angle 0).
- **Host-side vanilla fix:** `UpdatePlayerTargetRPC(int photonViewID)`. Guard: `MasterOnlyRPC`. Receiver: `playerTarget = SemiFunc.PlayerAvatarGetFromPhotonID(id)`, assignment only. Send it to `e.Player` for spawned spinnies with a non-null, non-pending target (as in `StickyEnemiesStep.SlowMouthTarget`). For roulette states, also send `GetAndSyncRandomRotationRPC(int extraSpins, float targetAngleDegrees)` (`MasterOnlyRPC`, assignments only). Optionally follow with `UpdateStateRPC(EnemySpinny.State currentState)` (`MasterOnlyRPC`, assignment only; pass the enum as :1157 expects).
- **Evidence:** EnemySpinny.cs:199-215, 932-939, 1118-1135, 1165-1185, 1225-1260. src: no EnemySpinny reference (grep).

### G-rpc3-3 Shadow target (EnemyShadow.UpdatePlayerTargetRPC) — medium
- **State:** `EnemyShadow.playerTarget` and `skipTargetTell`. Sent to Others only when the target changes (:644-660). The target is kept across Follow, Slap and CoolDown (:1087-1089).
- **Symptom:** the joiner's Shadow has no target. Its head, eyes and torso face forward (`GetLookTargetWorld`, :2102). Its hands never reach for the victim (`GetHandTarget`, :1771), and it never bends down to the target. It slaps at nothing until the host picks a new target. No crash: every use is null-guarded.
- **Host-side vanilla fix:** `UpdatePlayerTargetRPC(int photonViewID, bool _skipTell)`. Guard: `MasterOnlyRPC`. Receiver assigns `skipTargetTell` and `playerTarget`. Pass `_skipTell = true` unless the target is the joiner's own avatar, which avoids a vignette or sound on a non-target. Skip pending or unlinked avatars.
- **Evidence:** EnemyShadow.cs:264, 470-500, 644-670, 1087, 1771-1786, 2102-2123. src: no EnemyShadow reference.

### G-rpc3-4 Vehicle Active state (ItemVehicle.SetStateRPC) — medium
- **State:** `ItemVehicle.currentState` (Idle, Active, Tumbled). The host holds Active while any seat is occupied (`grabbedTimer`, :2942-3038), and sends only on change (:6318-6330).
- **Symptom:** a vehicle already driven or occupied at the join stays Idle on the joiner. There is no engine loop (:3135), the steering wheel does not follow (:5426), and the drive rumble is off (:7744). If the joiner later takes the driver seat while a passenger keeps the vehicle Active, its gamepad input is zeroed and gamepad camera control is off (:2168-2178, :2216). The game sends no state until everyone dismounts.
- **Host-side vanilla fix:** `SetStateRPC(int _newStateInt)`. Pass `(int)State.Active`, as the game's send at :6325 does. Guard: `MasterOnlyRPC`. Side effects: plays `engineStartSound` once (joiner not yet Active) and sets `stateStart`. Send it only when the host is Active, after Players.Seats (Order > 130), and not in ArenaRace. Leave Tumbled alone: it is transient and ends with a SetState.
- **Evidence:** ItemVehicle.cs:2942-3038, 3135, 5426, 5636-5651, 6318-6330. src: `Host/Steps/Players/SeatsStep.cs` and `Host/Steps/World/ItemSteps.cs:72-82` send only seat and destruction RPCs.

### G-rpc3-5 Fully destroyed vehicle / valuable box (ItemVehicle.ValuableBoxExplodeRPC) — medium
- **State:** the last destruction stage (`isFullyDestroyed`, grab mesh hidden, lights off) and `valuableBox` inactive. The host hides the box through `ValuableBoxExplodeRPC` (:6712-6723) or the final `ChangeDestructionStateRPC`.
- **Symptom:** the joiner sees a destroyed (battery 0) vehicle at the second-to-last stage, with its grab handle, lights and valuable box. The joiner's client-side `GrabSeat` check (:5459) passes, and the host's `RequestSeatRPC` (:5678-5689) does not check `isFullyDestroyed`. So a joiner can mount a wreck that the vanilla client would refuse.
- **Host-side vanilla:** none safe. `ChangeDestructionStateRPC(last)` on a joiner at index >= 0 takes the `flag3` path, which spawns the explosion (`explosionScript.Spawn(.., 1.5f, 100, 200, 45f)`) and arms the box explosion (:6585-6620). `ValuableBoxExplodeRPC()` spawns `explosionScript.Spawn(pos, 1f, 50, 100)`. A host-only prefix on `ItemVehicle.RequestSeatRPC` that rejects requests while the host's `isFullyDestroyed` is set closes the gameplay half for vanilla joiners.
- **Client fix (modded joiner):** after the World.ItemSticky replay, call `SetDestructionStateLocal(destructionStates.Length - 1)` for vehicles whose replayed battery is 0. It sets `isFullyDestroyed`, hides the grab mesh and the box, with no explosion (:6433-6490). Or carry the stage over ModChannel.
- **Evidence:** ItemVehicle.cs:1600, 5457-5462, 5678-5689, 6334-6366, 6433-6512, 6531-6677, 6712-6723. src: `Host/Steps/World/ItemSteps.cs:72-82` (capped at last-1).

### G-rpc3-6 Vehicle grab-handle colour (ItemVehicle.SetGrabVisualRPC) — low
- **State:** `grabVisualState`: 0 red, 1 orange while grabbed, 2 green once the driver has reachedFirstMount (:9017-9041).
- **Symptom:** while a driver is seated, the joiner's handle shows the prefab or red colour instead of green, until the state changes or the vehicle tumbles (:8988-8991).
- **Host-side vanilla fix:** `SetGrabVisualRPC(int _state)` with the host's `grabVisualState`. Guard: `MasterOnlyRPC`, and it requires `grabMaterial`. Side effects: material colour and offset only. Skip ArenaRace.
- **Evidence:** ItemVehicle.cs:1014-1016, 8988-9060. src: no reference.

### G-rpc3-7 Shop radio damage smoke (ShopRadio.PlayNewClipRPC) — low
- **State:** `syncedHealth`. Below half of `healthMax`, the radio emits smoke, random sparks and a glitch loop (ShopRadio.cs:77-94).
- **Symptom:** a radio damaged before the join looks and sounds intact to the joiner until someone hits it again.
- **Host-side vanilla fix:** `PlayNewClipRPC(int index, int health)` with the host's current clip index and `notValuableObject.healthCurrent`. Guard: `MasterOnlyRPC`. Side effects: glitch sound, spark, a pitch wobble and a clip swap. Send it only when the radio is below half health; when it is healthy, the clip-only fix in G-rpc3-8 is enough.
- **Evidence:** ShopRadio.cs:77-94, 123-145, 186-200. src: no ShopRadio reference.

### G-rpc3-8 Shop radio song (ShopRadio.RandomClipOnAwakeRPC) — low
- **State:** the chosen music clip (`shopMusic.Sounds`).
- **Symptom:** the joiner hears a different shop song than everyone else.
- **Host-side vanilla fix:** `RandomClipOnAwakeRPC(int index)`, where `index = shopMusicClips.IndexOf(shopMusic.Sounds[0])` on the host. Guard: `MasterOnlyRPC`. Side effects: clip swap only.
- **Evidence:** ShopRadio.cs:55-67, 202-211. src: no ShopRadio reference.
