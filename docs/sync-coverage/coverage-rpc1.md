# Late-join sync coverage: RPC chunk 1

Source list: `scratchpad/chunks/chunk1.txt` (69 RPCs). Game paths are relative to `decomp/acs/`. Our paths are relative to `src/`.

The "sends" column in the chunk is matched by method name across classes. Each row below is classified by the send sites in its **own** class. Example: `ShopKeeper.UpdateStateRPC` is really sent `AllBuffered` at ShopKeeper.cs:1856, not from CosmeticShopMachine and the other classes that the chunk lists for that name.

Categories: 1 = room cache, 2 = serialization, 3 = mod catch-up step, 4 = self-healing, 5 = transient, 6 = GAP.

| rpc | cat | reason / where covered |
|---|---|---|
| BlenderValuable.SetStateRPC | 6 GAP | Idle/Active follow grabs and correct themselves at the next grab (the host sends the new state). But Pop is never replayed, so on the joiner a popped blender keeps its cap, cap collider and money mesh (BlenderValuable.cs:319-337, 233). StickyValuablesStep.cs:7-9 skips it on purpose. |
| EnemyBeamer.UpdateStateRPC | 4 | MasterOnly state assignment (EnemyBeamer.cs:790). The host sends All on every transition (:621), and the AI changes state every few seconds. |
| EnemyBeamer.UpdatePlayerTargetRPC | 2 | Sent Others only when the target changes (:198-210). On a client, playerTarget is read only for the vertical laser aim (:687-699), and `aimVerticalTarget` is streamed in OnPhotonSerializeView (:833-845). |
| EnemyBeamer.MeleeTriggerRPC | 5 | Animation impulse only (:816). |
| EnemyBeamer.MoveFastRPC | 5 | Animation bool that holds only during Seek. The host resets it when Seek ends (:779-785). |
| EnemyGnome.UpdateStateRPC | 4 | State assignment plus the OnSpawn animation (EnemyGnome.cs:833). The host sends All on every transition (:614), and the states cycle quickly. |
| EnemyGnome.IdleBreakerRPC | 5 | Animation trigger (:846). |
| EnemyHeadAnimationSystem.IdleTeethRPC | 5 | One-shot animation flag (:245). |
| EnemyHeadAnimationSystem.ChaseBiteTriggerRPC | 5 | Animator trigger (:269). |
| EnemyHeadAnimationSystem.IdleBiteRPC | 5 | Animator trigger (:314). |
| ExtractionPoint.HaulGoalSetRPC | 3 | Host/Steps/World/RoundSteps.cs:138 (WorldExtractionStep). |
| ExtractionPoint.ExtractionPointSurplusRPC | 3 | RoundSteps.cs:193. |
| ExtractionPoint.StateSetRPC | 3 | RoundSteps.cs:150-190 replays Complete and Active, and Client/ExtractionMapFix.cs re-applies the map floors. |
| ExtractionPoint.ButtonDenyRPC | 5 | Deny flash, sound and shake. Times out after a 1 s cooldown (ExtractionPoint.cs:3226). |
| ItemBattery.BatteryToggleRPC | 3 | Host/Steps/World/ItemSteps.cs:41 (WorldBatteryStep). |
| ItemBattery.BatteryChargeStartRPC | 5 | `isCharging` only drives the blinking bars while the item sits in a charger (ItemBattery.cs:545-567, 585). It ends at full charge, and the host's live `false` arrives then. |
| ItemBattery.BatteryFullPercentChangeRPC | 3 | ItemSteps.cs:39 (all 4 arguments, _playSound=false). |
| ItemCartCannonMain.StateSetRPC | 3 | Host/Steps/Sticky/StickyItemsStep.cs:50-58 (sends `active` when the cannon is not inactive). |
| ItemEquippable.RPC_SendPing | 5 | Inventory ping and sound (ItemEquippable.cs:146). |
| ItemEquippable.RPC_RequestEquip | 5 | Request from a client to the master (:195 MasterClient). The resulting state travels in RPC_UpdateItemState. |
| ItemEquippable.RPC_UpdateItemState | 3 | Host/Steps/Players/EquippedItemsStep.cs:34. |
| ItemEquippable.RPC_StartUnequip | 5 | Acted on only by the owning client (:339-344), which then requests CompleteUnequip. |
| ItemEquippable.RPC_CompleteUnequip | 5 | Sent to the master (:364/:610). The master's result goes out as RPC_UpdateItemState(3) to All. |
| ItemLeafBlower.BlowActivateRPC | 5 | Particles, loop sound and hurt collider while the blower is held and on (ItemLeafBlower.cs:229). The host turns it off at release or when the battery runs out (:133-160). Toggle state is replayed by ItemToggleReplay. |
| ItemLeafBlower.NoBatteryFlashRPC | 5 | Red flash timer and button sound (:271). |
| MuseumPropMoneyHead.StateSetRPC | 5 | Rests in Open, which matches the prefab default. The other states last 0.25-3 s (MuseumPropMoneyHead.cs:159-320). Skipped on purpose (StickyGimmicksStep.cs:8, X19). |
| PlayerLocalCamera.CameraPositionTransitionStartRPC | 5 | Culling transition that expires after 3 s (PlayerLocalCamera.cs:226, 245). |
| PlayerLocalCamera.CameraCullingTransitionReadyRPC | 5 | One-shot ready ack for the transition above (:301). |
| PlayerVoiceChat.IsTalkingRPC | 4 | The owner sends Others on every talk start and stop (PlayerVoiceChat.cs:1507-1513), so it refreshes continuously. |
| PlayerVoiceChat.MicrophoneVolumeSettingRPC | 1 | OthersBuffered with RemoveBufferedRPCs (:1256-1257) on the persistent Voice view (NetworkManager.cs:94 InstantiatePersistent). Survives LevelCacheWipe (filter 9:false). |
| PlayerVoiceChat.ToggleMuteRPC | 1 | OthersBuffered with RemoveBufferedRPCs (:1209-1210) on the persistent Voice view. Survives the wipe. |
| ShopKeeper.ItemReactionSoundRPC | 5 | Sound, light and particles (ShopKeeper.cs:3858). |
| ShopKeeper.ItemDenyZapRPC | 5 | Zap beam, particles and sound (:3878). |
| ShopKeeper.ItemLikeVoiceRPC | 5 | Voice line (:3925). |
| ShopKeeper.ItemScanSoundRPC | 5 | Sound (:4264). |
| ShopKeeper.ItemTossSoundRPC | 5 | Sound (:4539). |
| ShopKeeper.ItemShownSetRPC | 1 | Every send is followed by ItemReactionSnapshotSend (:4573), which is AllBuffered and carries timesShown and state. |
| ShopKeeper.ItemReactionSnapshotRPC | 1 | AllBuffered with RemoveBufferedRPCs (:4633-4634). This level's cache, with a 5 s apply retry (:4703-4721). |
| ShopKeeper.ItemDiscountRPC | 1 | Lasting part: Discounted state and the reduced value, both in the buffered ItemReactionSnapshot (:4761). The value-lost popup is transient. |
| ShopKeeper.ItemDislikeAffectApplyRPC | 1 | Rejected state is in the buffered reaction snapshot. The timed affect is snapshotted by PunManager.SemiAffectExplodingSnapshotRPC (AllBuffered, PunManager.cs:171-172, registered at SemiAffectExploding.cs:87). This assumes the prefab is a SemiAffectExploding, which the prefab reference does not show. |
| ShopKeeper.ReleaseSoundRPC | 5 | Sound (:5217). |
| ShopKeeper.GrabSoundRPC | 5 | Sound (:5226). |
| ShopKeeper.ThrowSoundAtRPC | 5 | Sound (:6107). |
| ShopKeeper.ShootRPC | 5 | Shot line, effects, 0.25 s hurt collider and shake (:6609). |
| ShopKeeper.PlayLineRPC | 5 | Voice line (:6670). |
| ShopKeeper.SetRandomScanRotationRPC | 4 | Head aim target. Observe re-sends it every 5 s through IdleScan (:2031-2033, 6016). |
| ShopKeeper.FreezeAimRPC | 5 | Aim snapshot used only inside the short aim, shoot and tell-off flows (:5484-5491). |
| ShopKeeper.ShowNewEmojiRPC | 4 | Emoji text. Sent on every state entry (for example Observe :2015, and the Observe to Flash to Observe loop). Cleared locally while Sleeping (:1350). |
| ShopKeeper.FlashRPC | 5 | Sets the sensor flash flags, which time out (:1496-1524, 6721). |
| ShopKeeper.SmallSensorBreakerRPC | 5 | Timed sensor flicker flag (:6734). |
| ShopKeeper.BigSensorBreakerRPC | 5 | Timed sensor flicker flag (:6743). |
| ShopKeeper.BonkLandRPC | 5 | Sound, particles and a local camera glitch (:6752). |
| ShopKeeper.WarnTellOffOnEmojiScreenRPC | 5 | Flag for the WarnTellOff state only. Reset on leaving it (:1959). |
| ShopKeeper.WarnTellOffAimFrozenRPC | 5 | Same as above (:1960). |
| ShopKeeper.ShakeSoundStartRPC | 5 | Local shake sound tracker during a grab (:6799). |
| ShopKeeper.ShakeSoundItemStartRPC | 5 | Same, for an item (:6840). |
| ShopKeeper.ShakeSoundEndRPC | 5 | Ends the tracker above (:6872). |
| ShopKeeper.UpdateStateRPC | 1 | AllBuffered with RemoveBufferedRPCs (:1855-1856), with the full state snapshot (targets, seed, start time, aim). |
| ShopKeeper.UpdatePlayerTargetRPC | 1 | The live Others send (:2106 and others) is redundant: `_playerTargetViewID` is in the buffered UpdateStateRPC and is resolved by NetworkTargetsResolveTick. |
| ShopKeeper.WakeUpRPC | 6 GAP | The on/off switch emission and `onOffSwitchLight` are set only here. Awake defaults to dim (:1152), so after a wake-up the joiner sees the switch "off" on an awake shopkeeper. Not in StickyGimmicksStep.cs:68-84. |
| ShopKeeper.SleepRPC | 5 | The lasting part (dim switch) equals the joiner's Awake default (:1152). The main state comes from the buffered UpdateStateRPC. Sounds and shake only. |
| ShopKeeper.SetSkullActiveRPC | 3 | Host/Steps/Sticky/StickyGimmicksStep.cs:77-83. |
| ShopKeeper.InstantiateShockWaveRPC | 5 | Effect prefab (:7059). |
| ShopKeeper.UpdateSleepColliderRPC | 3 | StickyGimmicksStep.cs:76. |
| ShopKeeper.UpdateAwakeColliderRPC | 3 | StickyGimmicksStep.cs:76. |
| ShopKeycardDoor.StateSetRPC | 3 | Host/Steps/World/ShopTruckSteps.cs:79-81 (Unlocked). |
| ValuableCauldronBox.TrapActivateRPC | 6 GAP | Destroys the cardboard box and shows the cauldron (ValuableCauldronBox.cs:54-66). Start hides the cauldron (:36). Our `src` never sends it (grep "CauldronBox": no hits), so the joiner sees an intact box. |
| ValuableCauldronBox.GrabReleaseRPC | 5 | Shake plus a 1 s grabDisableTimer (:102). |
| ValuableHorseOnWheels.UpdateStateRPC | 3 | Host/Steps/Sticky/StickyValuablesStep.cs:97-105. |

## Counts

| room cache | serialization | mod step | self-healing | transient | GAP |
|---|---|---|---|---|---|
| 8 | 1 | 12 | 5 | 40 | 3 |

## GAPs

### G-rpc1-1: ValuableCauldronBox trap state (medium)
- **Symptom:** the joiner sees the closed cardboard box instead of the cauldron. Its local collision shape and impact audio also stay the box's.
- **Host fix, vanilla RPC:** `Net.Rpc(box, "TrapActivateRPC", e.Player)`.
  - Signature: `TrapActivateRPC(PhotonMessageInfo)`, no arguments.
  - When: only if the host's `trapTriggered` is true.
  - Guard: `MasterOnlyRPC && !trapTriggered`, so it is idempotent.
  - Side effects on the joiner: `GrabRelease()` returns early on a non-master. It plays the box-break sound and the cardboard and bit particles once, destroys `box`, activates `cauldron`, and calls `ChangePhysAudio`.
  - Fits StickyValuablesStep (Generated 710).
- **Evidence:** ValuableCauldronBox.cs:36, 38-50, 54-66. Checked `src`: no reference anywhere.

### G-rpc1-2: BlenderValuable popped state (medium)
- **Symptom:** after a Pop, the joiner still sees the cap, the cap collider and the money mesh in a blender that is empty on the host.
- **Host fix, partial:** send `Net.Rpc(v, "SetStateRPC", e.Player, BlenderValuable.States.Pop)`, then at least one fixed step later (about 0.1 s) send `SetStateRPC(States.IdleEmpty)`. Do this only if the host is in IdleEmpty.
  - Guard: `MasterOnlyRPC` (:363-370).
  - What the Pop does on the joiner: StatePop plays the particle-only explosion (`onlyParticleEffect: true`) and the cap-pop and blast sounds, and hides billSoup, cap and capCollider (:319-337).
  - Why the second state must follow quickly: the joiner's Pop spins the blade up, and its hurt collider turns on once `bladeLerp > 0.5` (:176-186). IdleEmpty then switches the collider off (:290-301).
  - Why the gap between them: the two must not land in the same frame, or the Pop's `stateStart` is overwritten.
- **Still needs a client fix (ModChannel or Client patch):** `money` is hidden only by the Active branch of Update (:233), so no vanilla RPC hides it.
- **Evidence:** BlenderValuable.cs:176-240, 319-337, 363-382. Checked `src`: StickyValuablesStep.cs:7-9 excludes "Blender Pop" on purpose.

### G-rpc1-3: ShopKeeper on/off switch visual (low)
- **Symptom:** in the shop, after someone has woken the shopkeeper, the joiner sees the power switch dim and its light in the prefab state, although the shopkeeper is awake.
- **Host fix, vanilla RPC:** `Net.Rpc(sk, "WakeUpRPC", e.Player)`.
  - When: only while the host's `currentState` is not Sleeping, GoToSleep, a ruckus flow or an item-reaction flow.
  - Signature: `WakeUpRPC(PhotonMessageInfo)`, no arguments.
  - Guard: `MasterOnlyRPC && !InRuckusFlow() && !InItemReactionFlow()`. The joiner evaluates both flows from the buffered UpdateStateRPC state.
  - Side effects on the joiner: `ExcusePendingWarningsOnWake` (empty ruckusScores on the client) and `skipPendingRuckusOnNextObserve`. `UpdateState(WakeUp)` does nothing on a non-master (:1831). It also plays the power-on and switch sounds and a 10 m camera shake once.
  - Fits StickyGimmicksStep next to the collider replay.
- **Evidence:** ShopKeeper.cs:1152, 1281-1292, 6580-6605, 7005-7020. Checked `src`: StickyGimmicksStep.cs:68-84 replays only the colliders and the skull.
