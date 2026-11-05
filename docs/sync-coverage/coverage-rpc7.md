# Late-join sync coverage: chunk 7 (69 RPCs)

Categories: (1) room cache, (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) gap.
File references: `acs/` = game decompile, `src/` = mod source. The send-site lists in chunk7 merge RPCs that share a name across classes (for example `SetStateRPC`, `UpdateStateRPC`, `ExplosionRPC`). Each row classifies only the receiver class it names.

| rpc | cat | reason / where covered |
|---|---|---|
| Cauldron.EndCookRPC | 3 | Only clears `cauldronActive`, which is false by default (acs/Cauldron.cs:230-242). Sticky.Gimmicks X23 replays the true side (src/Host/Steps/Sticky/StickyGimmicksStep.cs:48-56). |
| Cauldron.ExplosionRPC | 5 | Shake, sound, a 3 s explosion object and a 0.5 s hurt collider (acs/Cauldron.cs:245-258). |
| Cauldron.CookStartRPC | 3 | Sticky.Gimmicks X23 sends it when `cauldronActive && explosionTimer <= 0` (src/Host/Steps/Sticky/StickyGimmicksStep.cs:49-55). |
| Cauldron.CauldronAffectRPC | 5 | Spawns SemiAffect objects with 5-7 s timers at explosion time (acs/Cauldron.cs:363-386). |
| EnemyHeartHugger.StateSetRPC | 4 | The host sends it on every state change (acs/EnemyHeartHugger.cs:1889-1916). Idle and Roam last 5-15 s (:519-560), so the joiner catches up within seconds. |
| EnemyHeartHugger.StateSetIdleBreakerRPC | 5 | Sets the idle-breaker index for a short IdleBreaker animation state. Its StateSet is master-only (acs/EnemyHeartHugger.cs:1932-1946). |
| EnemyHeartHugger.PlayerInGasClientRPC | 5 | Clients read `playersInGasClient` only for `isLocal` entries (acs/EnemyHeartHugger.cs:1966-1981, 2437-2470). The joiner's own add is sent live when it enters the gas (:2185-2201). |
| EnemyHeartHugger.UpdateCurrentTargetRPC | 6 | Deduped on the host by `networkTargetViewID` (acs/EnemyHeartHugger.cs:469-477), so an unchanged target is never re-sent. On the joiner it is only the head look target (:1983-2000). Low. Not in src. |
| EnemyUpscream.UpdateStateRPC | 4 | Sent on every change (acs/EnemyUpscream.cs:445-458). The Idle/Roam/Investigate cycle turns over within seconds. |
| EnemyUpscream.TargetPlayerRPC | 4 | Re-sent on every notice and grab (acs/EnemyUpscream.cs:504-551). It always reaches a joiner that becomes the target, which is the only case with a local effect (Attack branch, :149-170). |
| EnemyUpscream.NoticeSetRPC | 5 | Only calls `upscreamAnim.NoticeSet` (acs/EnemyUpscream.cs:649-655). |
| FanTrap.SetStateRPC | 4 | Active only while grabbed. The master sends Idle on release and Active on the next grab (acs/FanTrap.cs:97-162). The mod's X15 note treats grab-driven machines the same way (src/Host/Steps/Sticky/StickyValuablesStep.cs:7-11). |
| FlatScreenTV.BrokenOrNotRPC | 3 | World.Gimmicks sends `tv.broken` (src/Host/Steps/World/ShopTruckSteps.cs:175-179). |
| FlatScreenTV.actionTimeRPC | 5 | A 1.5 s jump scare, after which the host re-sends BrokenOrNot(true) (acs/FlatScreenTV.cs:82-136). |
| ItemReviveItem.ReviveParticlesRPC | 5 | Shockwave, particles and sound at revive (acs/ItemReviveItem.cs:468-478). It throws an NRE on a joiner that lacks `playerTarget` (see the UpdatePlayerTargetRPC gap). PUN catches the exception per command (pun/Photon.Pun/PhotonHandler.cs:166-176). |
| ItemReviveItem.UpdatePlayerTargetRPC | 6 | Sent only when the target changes (acs/ItemReviveItem.cs:495-513). For up to 15 s (`failSafeReviveTime`, :154, 291), the joiner shows no light, no propeller and no hand animation for the current target (:338-383). Low. Not in src. |
| ItemReviveItem.ReviveScreenEffectSpawnRPC | 5 | One-shot screen effect for the local revived player (acs/ItemReviveItem.cs:543-561). |
| ItemReviveItem.TeleportEffectRPC | 5 | Sounds and particles (acs/ItemReviveItem.cs:565-579). |
| ItemWalkieTalkie.UpdateInThisWalkiePlayerRPC | 6 | Sent only on enter or leave (acs/ItemWalkieTalkie.cs:212-251, 615-629). The occupant can stay in for as long as the walkie is held. The joiner misses the voice position and pitch override, the eye lines, the name text and the colours (:386-560). Medium. World.Walkies only links pairs (src/Host/Steps/World/ShopTruckSteps.cs:96-145). |
| ItemWalkieTalkie.PlayDenyBrokenSoundRPC | 5 | Sound only (acs/ItemWalkieTalkie.cs:254-260). |
| ItemWalkieTalkie.PlayCallingSoundRPC | 5 | Sound only (acs/ItemWalkieTalkie.cs:279-285). |
| LevelMusic.PlayTrack | 5 | Ambient track start (Others). The next track is sent live after the cooldown (acs/LevelMusic.cs:105-181). |
| MineCart.DefaultDriveStateRPC | 3 | Sticky.Gimmicks X20 sends `(int)defaultDriveState, (int)currentState` (src/Host/Steps/Sticky/StickyGimmicksStep.cs:87-96). |
| MineCart.SetStateRPC | 3 | Sticky.Gimmicks X20 sends `SetStateRPC(st, false)` when the cart is not Idle and has no default drive (src/Host/Steps/Sticky/StickyGimmicksStep.cs:94-95). |
| MineCart.PlaySqueakRPC | 5 | Sound (acs/MineCart.cs:2758-2764). |
| MineCart.SetOnTrackRPC | 3 | Sticky.Gimmicks sends `SetOnTrackRPC(true)` when `onTrackSynced` (src/Host/Steps/Sticky/StickyGimmicksStep.cs:41-45). |
| MineCart.ButtonPressRPC | 5 | Panel press timer and sound (acs/MineCart.cs:1704-1719, 2776-2782). |
| MineCart.ImpactEffectRPC | 5 | Impact effect (acs/MineCart.cs:2785-2792). |
| MineCart.MinecartHPRPC | 3 | World.Gimmicks sends it when HP < max (src/Host/Steps/World/ShopTruckSteps.cs:209-214). |
| MineCart.BurnStartRPC | 5 | Burns for 3-6 s, then ExplodeRPC (acs/MineCart.cs:301-303, 2639-2685, 2805-2826). |
| MineCart.ExplodeRPC | 5 | Explosion particles. The host then calls DestroyObject, and the destroy cleans the room cache (acs/MineCart.cs:2828-2864). |
| MineCart.EntityHitSoundRequestRPC | 5 | Client-to-master sound request (acs/MineCart.cs:2867-2877). |
| MineCart.EntityHitSoundRPC | 5 | Sound (acs/MineCart.cs:2880-2900). |
| MusicalValuableLogic.UpdateGrabbedByThisPhysGrabberGrabReleaseRPC | 5 | Drops pitch-shift bookkeeping for keys that are playing (acs/MusicalValuableLogic.cs:76-84). |
| MusicalValuableLogic.MusicKeyPressedRPC | 5 | Key sound plus an enemy investigate (acs/MusicalValuableLogic.cs:160-167). |
| PhysGrabObjectImpactDetector.InCartRPC | 3 | Sticky.Items X9 sends `InCartRPC(true)` (src/Host/Steps/Sticky/StickyItemsStep.cs:90-97). |
| PhysGrabObjectImpactDetector.DestroyObjectRPC | 3 | A root's destroy removes it from the cache. For scene children, [27]/W4 replay `DestroyObjectRPC(false)` and then the destroy (src/Host/Cache/ChildDestroys.cs:148-170, 222-233). |
| PhysGrabObjectImpactDetector.HealRPC | 3 | Changes `dollarValueCurrent` only (acs/PhysGrabObjectImpactDetector.cs:946-952). World.ValuableValues sends the current value (src/Host/Steps/World/ValuableSteps.cs:9-24). |
| PhysGrabObjectImpactDetector.BreakRPC | 3 | Its lasting part is the value loss, which W5 covers with the current value (src/Host/Steps/World/ValuableSteps.cs:8-24). The rest is effects. Residual: inspector-wired `onBreak*` listeners are not visible in the decompile (acs/PhysGrabObjectImpactDetector.cs:980-1050). |
| PhysGrabObjectImpactDetector.ImpactHeavyRPC | 5 | Sound, smoke and impact events (acs/PhysGrabObjectImpactDetector.cs:1132-1155). |
| PhysGrabObjectImpactDetector.ImpactMediumRPC | 5 | Same (acs/PhysGrabObjectImpactDetector.cs:1174-1196). |
| PhysGrabObjectImpactDetector.ImpactLightRPC | 5 | Same (acs/PhysGrabObjectImpactDetector.cs:1236-). |
| PhysGrabObjectImpactDetector.ImpactEffectRPC | 5 | `AssetManager.PhysImpactEffect` (acs/PhysGrabObjectImpactDetector.cs:1807-1813). |
| PhysGrabber.PhysGrabOverChargeImpactRPC | 5 | Overcharge launch impulse (acs/PhysGrabber.cs:1230-1236). |
| PhysGrabber.OverrideDisableSpecialGrabPowersSetRPC | 5 | The owner's timer flag, refreshed each frame while its cause lasts and cleared within about 1 s after (acs/PhysGrabber.cs:1640-1677). On remote clients it only drives the disable-loop beam visual (:1631-1633). The vehicle tumble check is the master's (acs/ItemVehicle.cs:3584). |
| PhysGrabber.GrabDisableZapRPC | 5 | Zap effect (acs/PhysGrabber.cs:1690-1696). |
| PhysGrabber.HealStart | 5 | `GrabberHeal` has no callers in this build (grep acs). The beam material resets on deactivate (acs/PhysGrabber.cs:1698-1704, 1834-1857). |
| PhysGrabber.PhysGrabBeamActivateRPC | 3 | Players.HeldObjects sends it as the owner for held objects (src/Host/Steps/Players/HeldObjectsStep.cs:63-65). |
| PhysGrabber.PhysGrabBeamDeactivateRPC | 3 | Inactive is the default. HeldObjects replays only active beams (src/Host/Steps/Players/HeldObjectsStep.cs:65). |
| PhysGrabber.GrabLinkClimbRPC | 4 | Sent at every climb start (acs/PhysGrabber.cs:3270-3297). For a climb in progress, the joiner shows no beam until the climb ends, because HeldObjects covers only PhysGrabObjects. Visual only, and bounded by the climb. |
| PhysGrabber.GrabClimbEndedRPC | 5 | Goes to the MasterClient only (acs/PhysGrabber.cs:2834-2837, 3300-3307). |
| PhysGrabber.ReleaseObjectRPC | 5 | A release command targeted at the grabber's owner (acs/PhysGrabber.cs:1572, 3396-3407). |
| PhysGrabber.GrabStateSetRPC | 4 | Only Climb and None are ever set (acs/PhysGrabber.cs:3096, 3375). It is re-sent on the next climb, and the remote effect is the climb beam shape (acs/PhysGrabBeam.cs:354). |
| RoachOrbit.SquashRPC | 1 | AllBuffered (acs/RoachOrbit.cs:65). The receiver has no guard and destroys the roach (:47-53). This level's copy survives the wipe (src/Host/Cache/LevelCacheWipe.cs). |
| Trap.TrapActivateSyncRPC | 6 | Sets `trapStart` (acs/Trap.cs:129-139), the same lasting `trapTriggered` end state as TrapStartRPC. Medium. Not in src. |
| Trap.TrapStartRPC | 6 | One-shot and unbuffered (acs/Trap.cs:141-171). Subclasses leave lasting visuals: BottleTrap cork removed (acs/BottleTrap.cs:113-126), ChompBookTrap open with no chain (acs/ChompBookTrap.cs:176-190), WizardBroom box replaced by the broom (acs/WizardBroomValuable.cs:221-235). The joiner keeps the untriggered models. Medium. Not in src. |
| ValuableArcticSnowBike.RequestDriveInputRPC | 5 | Driver-to-master input (acs/ValuableArcticSnowBike.cs:411-434). |
| ValuableArcticSnowBike.SetDriveInputRPC | 4 | Re-sent on every input change, at up to 20 Hz (acs/ValuableArcticSnowBike.cs:334-346, 427-449). |
| ValuableArcticSnowBike.SetStateRPC | 3 | Sticky.Valuables sends Active (src/Host/Steps/Sticky/StickyValuablesStep.cs:77-85). |
| ValuableCocktail.SpillCocktailRPC | 6 | `spill` makes the joiner hide the liquid and the eye once (acs/ValuableCocktail.cs:28-80). It is sent once, so the joiner keeps a full glass. Low. Not in src. |
| ValuableDirector.ValuablesTargetSetRPC | 5 | Setup handshake. A late joiner's SetupClient waits forever at -1 (acs/ValuableDirector.cs:329-336). That is harmless: nothing else reads it on a client, and the host's barrier is relaxed (src/Host/Barriers/ReadyRelaxers.cs:95-114). |
| ValuableDirector.PlayerReadyValuableRPC | 5 | Client-to-master barrier (acs/ValuableDirector.cs:619-626). R4 relaxes it for pending players. |
| ValuableDirector.CosmeticWorldObjectTargetSetRPC | 5 | Setup handshake, as above (acs/ValuableDirector.cs:340-347, 660-666). RunManager.cs:361 reads it only for the host's bad-luck counter. |
| ValuableDirector.PlayerReadyCosmeticWorldObjectRPC | 5 | Client-to-master barrier (acs/ValuableDirector.cs:669-676). |
| ValuableDirector.VolumesAndSwitchSetupRPC | 3 | W3 Level.Volumes (src/Host/Steps/Level/VolumesStep.cs:7-27), with modded joiners corrected by PropSwitch through ModChannel. |
| ValuableDirector.VolumesAndSwitchReadyRPC | 5 | Client-to-master reply. The host ignores it after setup (src/Host/Steps/Level/VolumesStep.cs:10). |
| ValuableScale.UpdateStateRPC | 6 | Sent only on change (acs/ValuableScale.cs:146-158, 412-458). Active, Winner and Loser hold while items or a player stay on the scale. The joiner shows the prefab display. Low. Skipped on purpose (src/Host/Steps/Sticky/StickyValuablesStep.cs:10). |
| ValuableScale.UpdateWeightRPC | 6 | The weight text is sent once per Active impulse or mass change (acs/ValuableScale.cs:462-500). A stable load is never re-sent. Low. Same note in src. |
| ValuableWizardStaff.StaffLaserRPC | 5 | A 1-4 s laser timer (acs/ValuableWizardStaff.cs:47-70). |

## Gaps

1. **Trap trigger end state** (`Trap.TrapStartRPC` / `TrapActivateSyncRPC`), medium. The joiner sees an untriggered bottle (cork still in), a closed and chained ChompBook, or a WizardBroom still in its box. The host never re-sends it, because `trapTriggered` blocks it. Vanilla replay, `TrapStartRPC()` (no args, MasterOnlyRPC), replays the whole active phase on the joiner: sound, particles, loops, and PropaneTank's hurt collider. So it is safe only for a per-subclass whitelist while the host's `trapActive` is still true. Otherwise a modded-joiner ModChannel list of triggered trap ViewIDs is needed, with the client applying each subclass's end visuals and `trapTriggered`.
2. **Walkie occupant** (`ItemWalkieTalkie.UpdateInThisWalkiePlayerRPC(int)`), medium. The occupant's voice comes from their body, not the walkie, and the colours, eye lines and name text are missing. Host fix: `Net.Rpc(w, "UpdateInThisWalkiePlayerRPC", e.Player, w.inThisWalkie.photonView.ViewID)` after World.Walkies (620), when `someoneInThisWalkie` is true and the occupant is neither the joiner nor pending. The guard is MasterOnlyRPC. Side effects: one spark, tune-in and wire sound on the joiner.
3. **Revive item target** (`ItemReviveItem.UpdatePlayerTargetRPC(int)`), low. No light, propeller or hands for up to 15 s, and ReviveParticlesRPC throws an NRE on the joiner (caught by PUN). Host fix: `Net.Rpc(item, "UpdatePlayerTargetRPC", e.Player, playerTarget.photonView.ViewID)` when `hasTarget`. The guard is MasterOnlyRPC, and it only assigns `playerTarget` and `hasTarget`. Side effects: frame emission and the propeller start sound.
4. **Cocktail spilled** (`ValuableCocktail.SpillCocktailRPC()`), low. The joiner sees the liquid and the eye. Host fix: `Net.Rpc(c, "SpillCocktailRPC", e.Player)` when `isSpilled`. The guard is MasterOnlyRPC. The joiner then runs SpillEffects once: a 0.2 s puke visual, the eye particle and the spill sound. BreakLight is master-only.
5. **Valuable scale display** (`ValuableScale.UpdateStateRPC(State)` and `UpdateWeightRPC(float,int)`), low. The display is wrong while a load or a player stays on the scale. Host fix: `UpdateStateRPC(currentState)` for Active, Winner, Loser or Error, which plays that state's sound once. For Active, follow about 1 s later, after the joiner's flicker, with `UpdateWeightRPC` using values parsed from the host's `displayText` and `displayTextUnit`.
6. **HeartHugger target** (`EnemyHeartHugger.UpdateCurrentTargetRPC(int)`), low. The head does not track the target. Host fix: `Net.Rpc(h, "UpdateCurrentTargetRPC", e.Player, currentTarget.photonView.ViewID)` when `currentTarget` is set and is not the joiner or a pending player. The guard is MasterOnlyRPC, and it only assigns.
