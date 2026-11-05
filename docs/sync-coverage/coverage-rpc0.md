# Late-join sync coverage: chunk 0 (69 RPCs)

Categories: (1) room cache, (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) gap.
File references: `acs/` = game decompile, `src/` = mod source. The send-site lists in chunk0 merge RPCs that share a name across classes. Each row classifies only the receiver class it names.

| rpc | cat | reason / where covered |
|---|---|---|
| AnimatronicScare.TriggerSetRPC | 5 | One-shot scare: sound, shake, particles and a head-light fade (acs/AnimatronicScare.cs:158-211). |
| CanvasHandler.StartCleaningRPC | 5 | Sets `multiplayerCleaning` while someone holds the clean input. The partial fade is local, and the client that reaches Clean sends the buffered CleaningDone (acs/CanvasHandler.cs:97-100,191-205). Mod note X26 (src/Host/Steps/Sticky/StickyGimmicksStep.cs:11). |
| CanvasHandler.StopCleaningRPC | 5 | Clears the same flag (acs/CanvasHandler.cs:103-106). |
| CanvasHandler.CleaningDoneRPC | 1 | Sent AllBuffered when Clean is reached (acs/CanvasHandler.cs:203). The receiver has no guard. This level's copy survives the cache wipe (src/Host/Cache/LevelCacheWipe.cs). |
| ChargingStation.StopChargeRPC | 3 | `isCharging` defaults to false, and World.Gimmicks replays only the true side (src/Host/Steps/World/ShopTruckSteps.cs:181-183). |
| ChargingStation.StartChargeRPC | 3 | World.Gimmicks sends `StartChargeRPC` when `cs.isCharging` is true (src/Host/Steps/World/ShopTruckSteps.cs:181-183). |
| ChargingStation.ChargingStationSegmentChangedRPC | 1 | RemoveBufferedRPCs, then AllBuffered (acs/ChargingStation.cs:566-571). The receiver sets chargeFloat and chargeTotal on clients (:600-612). |
| ChargingStation.ChargingStationCrystalBrokenRPC | 1 | AllBuffered (acs/ChargingStation.cs:943). Residual: on a vanilla joiner, Start builds the crystals from default stats (see the GAP note). For modded joiners, src/Client/ChargingStationFix.cs fixes this. |
| EnemyBowtie.UpdateStateRPC | 4 | Sent All on every host state change (acs/EnemyBowtie.cs:465-476). The Idle/Roam/Investigate timers cycle within seconds. |
| EnemyBowtie.NoticeRPC | 5 | Only calls `anim.NoticeSet` (acs/EnemyBowtie.cs:561-567). |
| EnemyFloater.UpdateStateRPC | 4 | Sent on every change (acs/EnemyFloater.cs:607-625). `halloweenAttackCycle` is only checked for a change (EnemyFloaterHalloween.cs:389). |
| EnemyFloater.TargetPlayerRPC | 4 | Re-sent on each vision notice (acs/EnemyFloater.cs:571). Clients use the target only for the Notice rotation (:644-649). |
| EnemyFloater.NoticeRPC | 5 | Only calls `animator.NoticeSet` (acs/EnemyFloater.cs:701-707). |
| EnemySnatcher.FaceExpressionRPC | 3 | FaceExpressionSnapshot runs in OnPlayerEnteredRoom (acs/EnemySnatcher.cs:2390,2812-2818). The mod re-runs it at Generated through World.VanillaSnapshots (src/Host/Steps/World/SnapshotSteps.cs:24,34). |
| EnemySnatcher.KickHitSoundRPC | 5 | Sound only (acs/EnemySnatcher.cs:5468-5474). |
| EnemySnatcher.BackKickHitRPC | 5 | Hurt and tumble impulse on the owning player (acs/EnemySnatcher.cs:5476-5512). |
| EnemySnatcher.FrontPunchHitRPC | 5 | Hurt and tumble impulse (acs/EnemySnatcher.cs:5784-5794). |
| EnemySnatcher.DeathZapRPC | 5 | Death-zap visual and shake (acs/EnemySnatcher.cs:6426-6450). |
| EnemySnatcher.DeathZapPlayerRPC | 5 | Zap visual plus a 2 s tumble on the owner (acs/EnemySnatcher.cs:6414-6424). |
| EnemySnatcher.JumpLandingHurtRPC | 5 | Spawns a short-lived landing hurt collider (acs/EnemySnatcher.cs:7999-). |
| EnemySnatcher.GallopHurtRPC | 3 | The snapshot sends it to `_newPlayer` when `gallopHurtActive` is true (acs/EnemySnatcher.cs:2379-2382). World.VanillaSnapshots re-runs it. |
| EnemySnatcher.JumpVoiceRPC | 5 | Voice sound (acs/EnemySnatcher.cs:13205-13211). |
| EnemySnatcher.CeilingScareVoiceRPC | 5 | Voice sound (acs/EnemySnatcher.cs:13230-13240). |
| EnemySnatcher.TongueFlingBuildUpSoundRPC | 5 | Sound (acs/EnemySnatcher.cs:13258-13264). |
| EnemySnatcher.TongueFlingSoundRPC | 5 | Sound and shake (acs/EnemySnatcher.cs:13282-13295). |
| EnemySnatcher.CeilingStateRPC | 3 | Always in the snapshot, with the elapsed and minimum-stay times (acs/EnemySnatcher.cs:2391). World.VanillaSnapshots re-runs it. |
| EnemySnatcher.GroundingPoseSyncRequestRPC | 4 | The joiner's own EnemySnatcherVisuals requests the pose from the master (EnemySnatcherVisuals.cs:5338-5345 -> EnemySnatcher.cs:15583-15588,15648-15660). |
| EnemySnatcher.GroundingPoseSyncRPC | 3 | GroundingPoseSyncSnapshot runs in OnPlayerEnteredRoom (acs/EnemySnatcher.cs:2392,15598-15615), and the mod re-runs it. It also answers the joiner's request. |
| EnemySnatcher.TongueCommandRPC | 3 | TongueCommandSnapshot (acs/EnemySnatcher.cs:2383,11914-11920). World.VanillaSnapshots re-runs it. |
| EnemySnatcher.TongueWhipBlockRPC | 5 | Moves the tongue point during TongueDud only (acs/EnemySnatcher.cs:15683-15693). |
| EnemySnatcher.SetStateJumpChargeRPC | 3 | JumpStateSnapshotRPC covers jump states 30-32 (acs/EnemySnatcher.cs:2389,2828-2834,7856). |
| EnemySnatcher.JumpStateSnapshotRPC | 3 | Used only by the snapshot (acs/EnemySnatcher.cs:2832). World.VanillaSnapshots re-runs it. |
| EnemySnatcher.UpdateStateRPC | 3 | The snapshot sends it for the long ceiling and kick/punch states (acs/EnemySnatcher.cs:2398-2408). Other states self-heal on the next change (:15081+). |
| EnemySnatcher.TongueFlingWaveRPC | 5 | Wave offset for the current throw only (acs/EnemySnatcher.cs:15759-15767). |
| EnemySnatcher.TonguePlayerReachedRPC | 5 | Handshake from the owner to MasterClient (acs/EnemySnatcher.cs:11759,15770-15781). The joiner keeps no state from it. |
| EnemySnatcher.TonguePhysObjectWrapReadyRPC | 5 | Handshake from the owner to MasterClient (acs/EnemySnatcher.cs:12476,15784-15790). |
| EnemySnatcher.TonguePhysObjectUnwrapReadyRPC | 5 | Handshake from the owner to MasterClient (acs/EnemySnatcher.cs:12541,15793-15799). |
| EnemySnatcher.TonguePlayerUnwrapReadyRPC | 5 | Handshake from the owner to MasterClient (acs/EnemySnatcher.cs:12629,15802-15808). |
| EnemySnatcher.FrustratedVoiceRPC | 5 | Voice sound (acs/EnemySnatcher.cs:15811-15817). |
| EnemySnatcher.SetPlayerTargetRPC | 3 | The snapshot sends it in the ceiling and kick states (acs/EnemySnatcher.cs:2393-2406). In other states it goes to Others on each change (:15231-15240). |
| EnemySnatcher.SetStateDiscoverPlayerRPC | 4 | Short state. The next UpdateStateRPC corrects it (acs/EnemySnatcher.cs:15842-15857). |
| EnemySnatcher.SetStateNoticeRPC | 4 | Short state (acs/EnemySnatcher.cs:15860-15873). |
| EnemySnatcher.RearingRecoverRPC | 5 | A step of the idle-breaker rearing animation (acs/EnemySnatcher.cs:3277-3287,15876-15882). |
| EnemySnatcher.SetStateIdleBreakerRPC | 4 | Short idle-breaker state (acs/EnemySnatcher.cs:15885-15899). |
| EnemySnatcher.SetStateTonguePullOutRPC | 3 | The snapshot sends it when the state is TonguePullOut (acs/EnemySnatcher.cs:2385-2388). |
| EnemySnatcher.SetStateGrabRPC | 4 | The tongue and target come from TongueCommandSnapshot. The Grab body state moves on with the next UpdateStateRPC (acs/EnemySnatcher.cs:15922-15940). |
| EnemySnatcher.SetStateGrabPhysObjectRPC | 4 | Short grab state. The tongue target comes from the snapshot (acs/EnemySnatcher.cs:15943-15970). |
| EnemySnatcher.SetStateTongueAttackTellRPC | 3 | TongueAttackTellSnapshot (acs/EnemySnatcher.cs:2384,2820-2826). |
| EnemySnatcher.SetStateDisappointedRPC | 4 | Short state (acs/EnemySnatcher.cs:15982-16004). |
| EnemyThinMan.UpdateStateRPC | 4 | Sent to Others on each change. Stand cycles every 5 s (acs/EnemyThinMan.cs:126-133,558-564). |
| EnemyThinMan.NoticeRPC | 5 | Only calls `anim.NoticeSet` (acs/EnemyThinMan.cs:567-573). |
| EnemyThinMan.TeleportEffectRPC | 5 | Smoke and sound (acs/EnemyThinMan.cs:576-590). The position comes from the enemy serializer. |
| EnemyThinMan.SetTargetRPC | 4 | Stand clears the target, and each new target is re-sent (acs/EnemyThinMan.cs:126-140,592-631). Only the OnScreen DoNotLook effect uses it. |
| FlamethrowerValuable.GrabTriggerRPC | 5 | Flames while the trigger is held, bounded by fuelTimer, which then triggers Release and Empty (acs/FlamethrowerValuable.cs:58-67,81-117). |
| FlamethrowerValuable.ReleaseTriggerRPC | 5 | Stops the flames (acs/FlamethrowerValuable.cs:119-150). |
| FlamethrowerValuable.SetStateRPC | 3 | Sticky.Valuables replays Empty (src/Host/Steps/Sticky/StickyValuablesStep.cs:33-41). |
| ItemCartCannon.ShootBulletRPC | 5 | Bullet visual, sound and shake (acs/ItemCartCannon.cs:255-282). |
| ItemHealthPack.UsedRPC | 3 | Sticky.Items replays it unless the joiner saw it live (src/Host/Steps/Sticky/StickyItemsStep.cs:70-77, StickyUtil.cs:45-46). |
| ItemHealthPack.RejectRPC | 5 | Release, particles and sound (acs/ItemHealthPack.cs:137-162). |
| MonkeyBox.PlayLineRPC | 5 | Voice line (acs/MonkeyBox.cs:59-68). |
| PhysGrabObjectGrabArea.AddToGrabbersList | 3 | Sent by HeldObjectsStep.Area (src/Host/Steps/Players/HeldObjectsStep.cs:68-74). |
| PhysGrabObjectGrabArea.RemoveFromGrabbersList | 3 | The joiner's list starts empty, and HeldObjectsStep adds only current grabbers. Later removals arrive live (acs/PhysGrabObjectGrabArea.cs:199-212). |
| PlayerCosmetics.SetupCosmeticsRPC | 1 | AllBuffered after RemoveBufferedRPCs (acs/PlayerCosmetics.cs:724-727). Head copies that are rejected before head setup are re-sent by Players.DeathHeadCosmetics (src/Host/Steps/Players/DeathHeadStep.cs:85-117) and by src/Client/DeathHeadCosmetics.cs. |
| PlayerCosmetics.SetupColorsRPC | 1 | AllBuffered pair (acs/PlayerCosmetics.cs:909-912). Same head backup as above. |
| PlayerCosmetics.SetupColorsAllRPC | 1 | AllBuffered pair (acs/PlayerCosmetics.cs:899-901). Same head backup as above. |
| SemiAreaOfEffect.CreateAffectsRPC | 5 | Timed SemiAffects of at most about 12 s, with absolute end times. The object destroys itself after 8 s (acs/SemiAreaOfEffect.cs:172-216). |
| ValuableCar.UpdateStateRPC | 3 | Sticky.Valuables replays any state other than Inactive (src/Host/Steps/Sticky/StickyValuablesStep.cs:88-96). |
| ValuableCar.PlayHonkRPC | 5 | Horn sound (acs/ValuableCar.cs:351-357). |
| ValuableEgg.SetStateRPC | 3 | Sticky.Valuables replays State2-4 (src/Host/Steps/Sticky/StickyValuablesStep.cs:43-54). State5 is a 3 s fuse. |

Counts: cache 6, serialization 0, mod 19, self-healing 12, transient 32, gap 0 (69 total).

## GAP notes

No RPC in this chunk is a pure gap. One residual remains. It is tied to ChargingStationCrystalBrokenRPC, which is counted as (1).

- **Charging-station crystal count on vanilla joiners (medium, visibly wrong).**
  - Cause: ChargingStation.Start builds `crystals` once, from the local `itemsPurchased["Item Power Crystal"]` (default 1, acs/StatsManager.cs:617) and `chargingStationChargeTotal`, and Object.Destroys the rest (acs/ChargingStation.cs:250-296). The truck start room comes from the room cache, so on a late joiner Start runs before StatsStep (E1) arrives.
  - Why it stays wrong: nothing re-creates crystals. CrystalsItShouldHave is master-only (:500-510), and the buffered CrystalBroken RPCs can only remove crystals.
  - Symptom: the joiner sees the wrong number of crystals, and possibly an out-of-crystals dark station, while the host still has charge. Charging still works, because ChargeAreaCheck runs on the host.
  - Host-side vanilla fix: no RPC adds crystals. `ChargingStationCrystalBrokenRPC()` (no args, MasterOnlyRPC) can only remove extra crystals. It also decrements the joiner's local chargeInt and itemsPurchased (:957-959), so StatsStep would have to send them again afterwards.
  - Fix side: client. src/Client/ChargingStationFix.cs (ChargingStationDeferStart) already fixes this for modded joiners. Vanilla joiners cannot be fixed.
