# Sync coverage: RPC chunk 6

Categories: (1) room cache, (2) serialization, (3) the mod's catch-up steps (or its gate: the room stays closed in that scene), (4) self-healing (the host or the joiner re-sends it), (5) transient, (6) GAP.

The send-site lists in chunk6.txt are matched by method name, so they include sends from other classes that use the same name (for example `CosmeticShopMachine:643` for `EnemyBirthdayBoy.UpdateStateRPC`). Every row below was checked against the real send site in the class itself. File references are `acs/<Class>.cs:line` unless a `src/` path is given.

| rpc | cat | reason / where covered |
|---|---|---|
| Arena.PlayerKilledRPC | 3 | Arena only (`Arena.instance`, LevelGenerator.cs:756). The gate keeps the room closed in the arena (GateController.cs:78, S8). |
| Arena.StateSetRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| Arena.CrownGrabRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| Arena.DestroyCrownCageRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| EnemyBirthdayBoy.PlayIdleBreakerRPC | 5 | Idle-breaker sound and anim flag (:389-399). |
| EnemyBirthdayBoy.InterruptBalloonPopRPC | 5 | Animation interrupt only (:414-420). |
| EnemyBirthdayBoy.UpdateStateRPC | 4 | Sent to Others on every change (:424-433). The state machine cycles every few seconds; Despawn hides the body anyway (WorldEnemyDespawnStep). |
| EnemyBirthdayBoy.RemoveBalloonRPC | 3 | The joiner gets the current balloons from BirthdayBalloonsStep (src/Host/Steps/Objects/BirthdayBalloonsStep.cs:49), so a removal before the join needs nothing. Removals after that find the key. |
| EnemyBirthdayBoy.SpawnBalloonRPC | 3 | BirthdayBalloonsStep (Audit [4], BirthdayBalloonsStep.cs:49). |
| EnemyBirthdayBoy.SyncBalloonPlacementsRPC | 4 | Read on clients only during PlaceBalloon (body and head turn, :1675, :1761, both null-guarded). Sent again at the start of every PlaceBalloon (:792). |
| EnemyBirthdayBoy.BlowBalloonAnimationRPC | 5 | Animation trigger. |
| EnemyBirthdayBoy.UpdatePlayerTargetRPC | 5 | In practice never sent. The only caller assigns `playerTarget = popper` before `UpdatePlayerTarget(popper)` (:1621-1622), so `_target != playerTarget` (:601) is always false. Every vanilla client lacks it too. |
| EnemyBirthdayBoy.UpdateLookTargetRPC | **6** | Sent only when the look target changes (:626-629). `anim.lookTarget` persists, and the joiner's stays null until the host's next stare picks a different player. See gap 2. |
| EnemyBirthdayBoy.PopAllBalloonsRPC | 3 | Its lasting result is "no balloons". BirthdayBalloonsStep replays only the balloons still in `boy.balloons`. |
| EnemyBirthdayBoy.ToggleShrinkColliderRPC | 4 | On during AttackUnder only (:1541-1548). The host sends `false` again at the following StandUp, and false is the prefab layout. |
| EnemyHealth.HurtRPC | 5 | Colour flash and onHurt event (:260-271). Health stays on the host. |
| EnemyHealth.HealRPC | 5 | Colour flash (:296-302). |
| EnemyHealth.DeathRPC | 5 | Death freeze and flash (:315-326). It ends in DeathImpulseRPC. |
| EnemyHealth.DeathImpulseRPC | 3 | The lasting result is the death despawn (for example EnemySlowWalker.cs:599-602, EnemyBirthdayBoy.cs:1486), which WorldEnemyDespawnStep replays (src/Host/Steps/World/EnemySteps.cs:24). OnSpawn resets `dead` (:210-211). |
| EnemySlowWalker.UpdateStateRPC | 4 | Broadcast on every change (:690-700). The state machine cycles constantly. |
| EnemySlowWalker.TargetPlayerRPC | 4 | Sent again at every notice (:620-634). |
| EnemySlowWalker.LookUnderAttackCountResetRPC | 5 | Client-to-master counter reset (:681). The joiner keeps no state from it. |
| EnemyStateInvestigate.SetRPC | 5 | One-shot investigate event (:157-165). |
| EnemyTickHealAura.DisperseRPC | 5 | Fade-out that ends in PhotonNetwork.Destroy within `timeUntilDestroy`, which also clears the cached instantiate (:187-225). |
| EnemyTickHealAura.HealEffectsRPC | 5 | Particles. |
| ItemMelee.StateSetRPC | 3 | StickyItemsStep X12 sends Idle for any non-Spawn, non-Broken melee (src/Host/Steps/Sticky/StickyItemsStep.cs:131). |
| ItemMelee.ApplyRestingRotationRPC | 5 | No send site in this build, and the receiver only acts on the master (:888-893). |
| ItemMelee.ScrollSwingStartRPC | 5 | Owner-to-master swing input (:1279, :1309-1318). |
| ItemMelee.EnemyOrPVPSwingHitRPC | 5 | Local battery tick. The battery level is replayed by WorldBatteryStep (src/Host/Steps/World/ItemSteps.cs:38). |
| ItemMelee.SwingHitRPC | 5 | Hit sound, particles and short timers (:1478-1530). |
| ItemMelee.DinkRPC | 5 | Shake plus a 0.2 s hurt-ignore. |
| ItemMelee.MeleeBreakRPC | 3 | StickyItemsStep X12 (StickyItemsStep.cs:124). |
| ItemMelee.MeleeFixRPC | 3 | Fixed is the prefab default, and X12 sends Idle (StickyItemsStep.cs:131). |
| ItemMeleeWhip.CrackPlayerHitRPC | 5 | Owner-to-master durability report (:1518, :1939-1948). |
| ItemMeleeWhip.UseRPC | 5 | Owner-to-master gesture input (:783, :1952-1961). |
| ItemMeleeWhip.StateRPC | 4 | The serialized `publishedSequence` (:2069-2079; resent by WorldSerializeResetStep at Generated) makes the joiner's RecoveryTick ask for a snapshot (:2059-2064). The host answers with `StateRPC(..., true)` to the sender (:2054). |
| ItemMeleeWhip.SnapshotRequestRPC | 4 | The joiner's own recovery request (:2032-2056). |
| ItemMine.TriggeredRPC | 5 | One-shot onTriggered (explosion). |
| ItemMine.SetActivatorRPC | 5 | Read only on the host (:526-529, ShopKeeper credit). Noted in StickyItemsStep.cs:101. |
| ItemMine.StateSetRPC | 3 | WorldItemStickyStep replays Armed (src/Host/Steps/World/ItemSteps.cs:63). The other states are short. |
| JackhammerValuable.SetStateRPC | **6** | Active lasts as long as someone holds it (:120, :141), and it is sent only on a change (:165-176). Not in src. See gap 1. |
| MuseumLaserLogic.StateSetRPC | 3 | StickyGimmicksStep X17 (src/Host/Steps/Sticky/StickyGimmicksStep.cs:31). |
| MuseumLaserLogic.HitEnemyRPC | 5 | Shake, plus a flag that lasts the overload (at most 20 s). |
| PhysGrabObject.SetPositionRPC | 5 | Owner-to-master teleport request (:1593-1626). |
| PhysGrabObject.DeathPitEffectCreateRPC | 5 | Effect object. |
| PhysGrabObject.DestroyPhysGrabObjectRPC | 3 | ChildDestroys W4 (src/Host/Cache/ChildDestroys.cs:31, :192). |
| PhysGrabObject.GrabLinkRPC | 3 | HeldObjectsStep, sent as the grabber's owner (src/Host/Steps/Players/HeldObjectsStep.cs:59). |
| PhysGrabObject.GrabPointSyncRPC | 3 | The replayed GrabLinkRPC sets `localGrabPosition` itself (:2242). This RPC is only a follow-up from the grabber's owner. |
| PhysGrabObject.GrabStartedRPC | 5 | Owner-to-master grab request. |
| PhysGrabObject.GrabPlayerAddRPC | 3 | HeldObjectsStep (HeldObjectsStep.cs:62). |
| PhysGrabObject.GrabPlayerRemoveRPC | 3 | The joiner starts with an empty list, and HeldObjectsStep adds only the current grabbers. |
| PhysGrabObject.GrabEndedRPC | 5 | Owner-to-master release request. |
| PhysGrabObject.PhysRidingDisabledRPC | **6** | The host sets it once for each object resting on an intact BreakableFloor (BreakableFloor.cs:265-272), and it holds until the break. Not in src. See gap 3. |
| ReloadScene.PlayerReady | 3 | Client-to-master ready count. The Reload scene is closed by the gate, and R2 relaxes this barrier (src/Host/Barriers/ReadyRelaxers.cs:14). |
| SyncedEventTimer.StartTimerRPC | 5 | 4-5 s timer (:12-14). Deliberately not replayed (X25, StickyGimmicksStep.cs:10). |
| SyncedEventTimer.EndTimerRPC | 5 | End of the same timer. |
| ToiletFun.ExplosionRPC | 5 | Explosion with a 0.5 s hurt collider and a 3 s visual. |
| ToiletFun.FlushStartRPC | 5 | The flush charges to 7.5 within about 4 s, then explodes (ToiletFun.cs:225-238). |
| ToiletFun.SplashRPC | 5 | Particles and sound. |
| ValuableBoombox.StartEasterEggRobeRPC | 5 | Swaps the music clip for one grab (EnemyRobe.cs:702). It reverts on release. The music and lights come from the local `grabbed` flag, which HeldObjectsStep restores. |
| ValuableCubeOfKnowledge.SideActivateRPC | 1 | AllBuffered (:664). The start time is carried so a replay is time-correct (:686-704). |
| ValuableCubeOfKnowledge.AwakenRPC | 1 | AllBuffered (:720). |
| ValuableCubeOfKnowledge.FinalBurstRPC | 1 | OthersBuffered (:756). On a replay it applies after the buffered Awaken has set Finalizing (:778). |
| ValuableCubeOfKnowledge.DormantResetRPC | 1 | AllBuffered (:903). |
| ValuableCubeOfKnowledge.GrowthConfirmRPC | 1 | OthersBuffered (:1923). |
| ValuableCubeOfKnowledge.ItemRejectZapRPC | 5 | Beam, sound, and a 0.75 s grab disable. |
| ValuableDesertZeroGravCrystal.PlayerZeroGravityAffectRPC | **6** | Sent only when the master sees no active affect for a holder (:157-166). Each client renews its own copy locally while the crystal is held (:136-149, :63). A grab that started before the join therefore never reaches the joiner. See gap 4. |
| ValuableDesertZeroGravCrystal.CrystalZeroGravityAffectRPC | **6** | Same pattern for the crystal's own affect (:167-170). See gap 4. |
| ValuableWizardCrystal.CrystalDestroyedEffectRPC | 5 | One-shot burst of timed affects when the crystal breaks (:128-160). |

Counts: cache 5, serialization 0, mod 19 (4 of them are the arena gate, 1 the Reload gate), self-healing 7, transient 33, gap 5 (69 RPCs, in 4 gap items).

## Gaps

1. **Held Jackhammer runs idle (`JackhammerValuable.SetStateRPC`), medium.** The master switches to Active when the jackhammer is grabbed and back to Idle on release (JackhammerValuable.cs:120, :141), and sends the state only on a change (:165-176). For a joiner who arrives while someone holds it, HeldObjectsStep restores the grab, but the jackhammer stays Idle. It has no loop or impact sound, no vibration or animator, no dirt or dust particles and no camera shake. This lasts until the holder lets go and grabs it again. If the prefab's hurt collider is driven by the animator (the prefab is not in the decompile), the joiner also misses its hits. Checked src: no `JackhammerValuable` anywhere. **Host fix:** a Generated step after HeldObjectsStep (Order > 140, for example in StickyValuablesStep): for each jackhammer with `currentState == States.Active`, `Net.Rpc(jh, "SetStateRPC", e.Player, JackhammerValuable.States.Active)`. Signature `SetStateRPC(JackhammerValuable.States)` at :156; pass the enum, as the game's own send at :174 does. Guard: `MasterOnlyRPC`. Side effects: it sets currentState and stateStart, so soundStart plays once. On the joiner, StateActive also calls `EnemyDirector.SetInvestigate` every 2 s, exactly as on every vanilla client.
2. **Birthday Boy look target (`UpdateLookTargetRPC`), low.** `anim.lookTarget` is set at each creepy-stare start, but sent only when it differs from the previous one (EnemyBirthdayBoy.cs:618-631, called at :1582). On the joiner it stays null until the host's next stare picks a different player. While it is null, a CreepyStare does not turn the body or head toward the victim (:1670-1672, :1750-1755), and the head-look fallback in RotateHeadTowardsPlayer (:1710) has no target. `UpdatePlayerTargetRPC` is not a gap: vanilla never sends it (see the table). Checked src: BirthdayBalloonsStep only sends SpawnBalloonRPC. **Host fix:** in BirthdayBalloonsStep or StickyEnemiesStep, when `boy.anim.lookTarget != null`, `Net.Rpc(boy, "UpdateLookTargetRPC", e.Player, boy.anim.lookTarget.photonView.ViewID)`. Signature `(int)` at :635. Guard: `MasterOnlyRPC`. Side effect: it only assigns `anim.lookTarget`.
3. **Phys riding stays enabled on objects lying on an intact breakable floor (`PhysGrabObject.PhysRidingDisabledRPC`), low.** BreakableFloor.PhysObjectLogic (master only, :95-97/:134-138) calls `PhysRidingDisabledSet(true)` once per resting object (:269-272), and `false` comes only at the break (:197). On the joiner `physRidingDisabled` stays false, so PlayerCollisionGrounded lets the joiner "ride" those objects (:75-93). They are kinematic and stationary, so the visible effect is close to none. The short PlayerHitDisableSet use (PhysGrabObjectImpactDetector.cs:937-943, 0.5 s) is transient. Checked src: no `physRidingDisabled`; BreakableFloorFix only handles the break. **Host fix:** for each PhysGrabObject with `physRidingDisabled == true`, `Net.Rpc(pgo, "PhysRidingDisabledRPC", e.Player, true)`. Signature `(bool)` at PhysGrabObject.cs:2364. Guard: `MasterOnlyRPC`. Side effect: it only assigns the bool.
4. **Zero-gravity crystal affects missing while it is held (`PlayerZeroGravityAffectRPC`, `CrystalZeroGravityAffectRPC`), low.** The master spawns an affect only when a holder (or the crystal) has no active one (ValuableDesertZeroGravCrystal.cs:157-170). Every client then renews its own copy while the crystal is held (:136-149, runs on all machines at :63). A joiner who arrives during a continuous hold never gets the affect objects, so the holder's and the crystal's zero-gravity visuals are missing until the hold ends and the 2 s linger runs out. The physics is the master's (SemiAffectZeroGravity.cs:57, :147). If the joiner grabs the crystal itself, the master sends its affect normally. Checked src: no `ZeroGravCrystal`. **Host fix:** for each crystal with `playerGrabbing.Count > 0`, send `Net.Rpc(c, "CrystalZeroGravityAffectRPC", e.Player, c.lingerTime * 0.5f)` (signature `(float)` at :294) and, for each non-pending holder, `Net.Rpc(c, "PlayerZeroGravityAffectRPC", e.Player, holder.photonView.ViewID, c.lingerTime * 0.5f)` (signature `(int, float)` at :281). Guard: `MasterOnlyRPC`. Side effects: each instantiates a local SemiAffect, and AffectRegister replaces any earlier one for that player. The local-player branches (AntiGravity, staff feedback) do not run, because the holder is not the joiner. Run it after HeldObjectsStep, so the joiner's `playerGrabbing` drives the local renew.
