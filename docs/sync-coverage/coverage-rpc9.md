# Late-join sync coverage: chunk 9 (69 RPCs)

Categories: (1) room cache, (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) gap.
File references: `acs/` = game decompile, `src/` = mod source. The send-site lists in chunk9 merge RPCs that share a name across classes. Each row classifies only the receiver class it names.

| rpc | cat | reason / where covered |
|---|---|---|
| AnimatronicOneShotScare.TriggerRPC | 5 | One-shot scare: sound, shake, vignette, zoom, and a one-way head-turn lerp (acs/AnimatronicOneShotScare.cs:39-52,75-97). `active` (no retrigger) is only read on the host (:55). Residual: if the inspector curve ends away from 0, the joiner keeps the start pose (cosmetic). |
| ChompBookTrap.TrapStopRPC | 5 | Sets trapActive=false and trapStopped, and detaches the lock particles (acs/ChompBookTrap.cs:134-163). The joiner's defaults are already inactive. The open-book visuals come from Trap.TrapStartRPC (acs/Trap.cs:160-170), which is outside this chunk. |
| ChompBookTrap.GrabReleaseRPC | 5 | Camera shake and a 1 s grabDisableTimer (acs/ChompBookTrap.cs:226-234). |
| CosmeticShopMachine.UpdateStateRPC | 4 | The host sends every state change (acs/CosmeticShopMachine.cs:634-649). The reward sequence ends in Idle within a few seconds, and Idle is the joiner's default. World.ShopTruck replays interactingPlayer so later states do not dereference null (src/Host/Steps/World/ShopTruckSteps.cs:83-88). |
| CosmeticShopMachine.InteractClientRPC | 5 | Client-to-master request. The receiver is host-only (acs/CosmeticShopMachine.cs:994-1009). |
| CosmeticShopMachine.RewardFetchClientRPC | 5 | Client-to-master request. The receiver is host-only (acs/CosmeticShopMachine.cs:1011-1026). |
| CosmeticShopMachine.RewardFetchMasterRPC | 6 | Sets `interactingReward` once per interaction (acs/CosmeticShopMachine.cs:1028-1039). Every client reads it at RewardCosmeticIntro (:416-430). Nothing replays it: grep "RewardFetch" in src finds nothing. See the GAP notes. |
| CosmeticShopMachine.InteractingPlayerSetRPC | 3 | World.ShopTruck sends it while the machine is not Idle (src/Host/Steps/World/ShopTruckSteps.cs:83-88). |
| EnemyAnimal.UpdateStateRPC | 4 | Sent Others on every host change (acs/EnemyAnimal.cs:405-417). Clients use it only for the eye override and the havoc anim (:51, EnemyAnimalAnim.cs:158). States cycle on timers. |
| EnemyAnimal.NoticeRPC | 5 | Only calls `enemyAnimalAnim.NoticeSet` (acs/EnemyAnimal.cs:437-444). |
| EnemyOogly.SetTargetRPC | 4 | Re-sent on every target change, -1 on clear (acs/EnemyOogly.cs:1199-1215). The target only aims the head during Spotted, Dive and Wrestle, which last seconds. CeilingRoam clears it on every client (:1521-1526). |
| EnemyOogly.OnHitPlayerRPC | 5 | Shake and hit particles. OwnerOnlyRPC of the hit player (acs/EnemyOogly.cs:1326-1345). |
| EnemyOogly.StateSetRPC | 6 | Joiner's Oogly starts in Spawn with stateStart (acs/EnemyOogly.cs:589-591); its StateSpawn sets teleportTransform scale 0 (:1424-1436) and client StateSet is a no-op (:1396-1409), so it stays invisible through the host's 60-120 s CeilingRoam (:1534-1542) until the next StateSetRPC. Not in src (grep "Oogly" finds nothing). See the GAP notes. |
| EnemyOogly.PlayVORPC | 5 | Voice line (acs/EnemyOogly.cs:2799-2805). |
| EnemyVirus.UpdateStateRPC | 4 | Sent All on every host change (acs/EnemyVirus.cs:515-529). Clients only use Notice for rotation (:533-547). States cycle. |
| EnemyVirus.TargetPlayerRPC | 4 | Re-sent at each vision notice (acs/EnemyVirus.cs:448-456). Used only for the Notice rotation (:535-540). |
| EnemyVirus.NoticeRPC | 5 | Does nothing beyond the sender check (acs/EnemyVirus.cs:582-586). |
| ExtractionHalloweenTower.HalloweenWarningTargetRPC | 5 | Warning marker for Blocked/Disapproved. Any other state clears it (acs/ExtractionHalloweenTower.cs:2078-2095, 2137-2141). The reaction lasts seconds and is re-sent when the offending object changes (:687-700). |
| ExtractionHalloweenTower.HalloweenPillarLightsRPC | 6 | Lit-segment count for the stacked tower height. Sent only on change (acs/ExtractionHalloweenTower.cs:1086-1093). The joiner keeps its default. The mod skips X21 (src/Host/Steps/Sticky/StickyGimmicksStep.cs:9-10). See the GAP notes. |
| ExtractionHalloweenTower.HalloweenStateRPC | 6 | Tower state, sent All on change only (acs/ExtractionHalloweenTower.cs:797-815). The joiner stays Inactive while the host sits in Idle. After a reward, the host's pillars are cleared (PillarClear -> BreakStart(0), :2166-2169), but the joiner's stay standing. X21 is not replayed (src/Host/Steps/Sticky/StickyGimmicksStep.cs:9-10). See the GAP notes. |
| ExtractionHalloweenTower.HalloweenScanRPC | 5 | Scan progress and timing for the current item, a seconds-long Scan state (acs/ExtractionHalloweenTower.cs:2182-2200). Cleared when the state leaves Scan (:2176-2179). |
| ExtractionHalloweenTower.HalloweenScanValueRPC | 5 | Sound plus a floating value UI (acs/ExtractionHalloweenTower.cs:2202-2213). |
| ExtractionHalloweenTower.HalloweenScanAcceptedRPC | 5 | Beam accept effect (acs/ExtractionHalloweenTower.cs:2215-2222). |
| ExtractionHalloweenTower.HalloweenTowerAcceptedRPC | 1 | AllBuffered (acs/ExtractionHalloweenTower.cs:1675). Sets rewardUsed, rewardAccepted and the per-valuable rewarded flags (:2224-2263). This level's copy survives the cache wipe (src/Host/Cache/LevelCacheWipe.cs:10-18). |
| ExtractionHalloweenTower.HalloweenRewardCreditRPC | 1 | AllBuffered (acs/ExtractionHalloweenTower.cs:1748). It is replayed in order after TowerAccepted, so its acceptedBonus/time check passes (:2265-2274). |
| ExtractionHalloweenTower.HalloweenRewardRecoveryRPC | 1 | AllBuffered (acs/ExtractionHalloweenTower.cs:1761, 2276-2285). |
| ExtractionHalloweenTower.HalloweenRewardCommitRPC | 1 | AllBuffered (acs/ExtractionHalloweenTower.cs:1833, 2287-2319). |
| IceSawValuable.SetStateRPC | 4 | Active only while grabbed or while the trap runs. The host broadcasts Idle on release and Active on the next grab (acs/IceSawValuable.cs:155-176, 187-197). Residual: while someone already holds the saw at join, the joiner sees an idle blade with its local hurt collider off. |
| IceSawValuable.GrabReleaseRPC | 5 | Shake and a 1 s grabDisableTimer (acs/IceSawValuable.cs:262-270). |
| ItemAttributes.GetValueRPC | 3 | W14: World.ItemValues sends `ia.value` (src/Host/Steps/World/ItemSteps.cs:7-20). |
| LevelGenerator.ItemSetup | 1 | AllBuffered (acs/LevelGenerator.cs:542). The receiver is MasterOnlyRPC (:748-753). |
| LevelGenerator.NavMeshSetupRPC | 1 | AllBuffered (acs/LevelGenerator.cs:715). Level.NavMesh rebuilds it after a module replay (src/Host/Steps/Level/NavMeshStep.cs:7-29). |
| LevelGenerator.PrefabsLoadRPC | 5 | Preload hint, sent Others during generation. The receiver ignores it once Generated is set (acs/LevelGenerator.cs:1347, 1499-1515). The joiner's cached instantiates load the prefabs themselves. |
| LevelGenerator.GenerateDone | 1 | AllBuffered (acs/LevelGenerator.cs:615, 2753-2774). The mod's JoinerBarrier relies on the cached copy (src/Client/JoinerBarrier.cs:12-16). |
| LevelGenerator.EnemySpawnTargetRPC | 1 | AllBuffered (acs/LevelGenerator.cs:2700, 2822-2831). |
| LevelGenerator.EnemyReadyRPC | 5 | Generation-barrier signal from each client (acs/LevelGenerator.cs:2812-2841). The joiner gets EnemyReadyAll from the cache, and the host's barrier is relaxed by src/Host/Barriers/ReadyRelaxers.cs:54. |
| LevelGenerator.EnemyReadyAllRPC | 1 | AllBuffered (acs/LevelGenerator.cs:594, 2843-2850). |
| LevelGenerator.PlayerSpawnedRPC | 5 | Joiner-to-master signal for the host's spawn barrier (acs/LevelGenerator.cs:2852-2859). Tracked by src/Core/TrackerPatches.cs:64. |
| LevelGenerator.ModulesReadyRPC | 1 | AllBuffered (acs/LevelGenerator.cs:512, 2862-2869). Other players' copies let the joiner's own barrier pass. Tracked at src/Core/TrackerPatches.cs:53. |
| LevelGenerator.ModuleAmountRPC | 1 | AllBuffered (acs/LevelGenerator.cs:498, 2872-2879). Re-sent by Level.Modules if the cache was trimmed (src/Host/Steps/Level/ModulesStep.cs:37-46). |
| MapToolController.SetActiveRPC | 4 | The owner sends it on every map open and close (acs/MapToolController.cs:223-229, 324-331). Map use is brief. Residual: a player holding the map at join shows no map tool until the next toggle. |
| NetworkManager.PlayerSpawnedRPC | 5 | Joiner-to-master signal (acs/NetworkManager.cs:96, 112-121). It drives JoinTracker InScene (src/Core/TrackerPatches.cs:42). |
| NetworkManager.GameEventSetRPC | 1 | AllBuffered, ahead of AllPlayerSpawned, so the `!AllPlayersReady` guard passes on replay (acs/NetworkManager.cs:123-130, 180-185). |
| NetworkManager.AllPlayerSpawnedRPC | 1 | AllBuffered (acs/NetworkManager.cs:132-139, 183). |
| PhoneValuable.PickUpRPC | 5 | ringTimer=0 plus a pickup sound. The host then sends SetRing(false) (acs/PhoneValuable.cs:241-269). |
| PhoneValuable.SetRingRPC | 3 | Sticky.Valuables sends SetRingRPC(true) while the phone rings (src/Host/Steps/Sticky/StickyValuablesStep.cs:122). |
| PlayerDeathHead.SpectatedSetRPC | 3 | Players.DeathHeads lends the avatar view and sends the true edge (src/Host/Steps/Players/DeathHeadStep.cs:63-76). |
| PlayerDeathHead.SpectatedLowEnergySetRPC | 3 | Sent with SpectatedSetRPC when `spectatedLowEnergy` is set (src/Host/Steps/Players/DeathHeadStep.cs:75). |
| PlayerDeathHead.SpectatedJumpSpinRPC | 5 | Shake and a spin-lerp reset (acs/PlayerDeathHead.cs:1588-1599). |
| PlayerDeathHead.SpectatedJumpLocalInputRPC | 5 | Owner-to-master input (acs/PlayerDeathHead.cs:1601-1625). |
| PlayerDeathHead.OverrideSpectatedRPC | 3 | Players.DeathHeads sends it after OverrideDelay (src/Host/Steps/Players/DeathHeadStep.cs:51-60). |
| PlayerDeathHead.TriggerDoneRPC | 5 | Smoke burst. Its rate decays to zero and stops (acs/PlayerDeathHead.cs:484, 532-546, 1767-1779). |
| PlayerDeathHead.SetupRPC | 1 | OthersBuffered (acs/PlayerDeathHead.cs:411). Ordering is guarded by P3 SetupSteamIdWait and PlayerLinks (src/Host/Spawn/SetupSteamIdWait.cs:9-12, src/Host/Steps/Players/PlayerLinks.cs:13-16). |
| PlayerDeathHead.FlashEyeRPC | 5 | Eye flash, light and sound. The `inExtractionPoint` it sets is read only on the master (acs/PlayerDeathHead.cs:496-516, 1814-1850; ExtractionPoint.cs:3028-3034; ItemReviveItem.cs:245-247). |
| PlayerDeathHead.SeenSetRPC | 3 | Players.DeathHeads sends SeenSetRPC(true) (src/Host/Steps/Players/DeathHeadStep.cs:42-49). |
| ScreamDollValuable.SetStateRPC | 4 | Active only while grabbed. The host broadcasts each grab and release (acs/ScreamDollValuable.cs:57-60, 76-103). |
| SlowProjectile.OnHurtPlayerRPC | 5 | Client-to-master hit report, validated against the host's position (acs/SlowProjectile.cs:375-412). |
| SlowProjectile.LaunchRPC | 5 | In-flight direction. The projectile is auto-destroyed within 20 m of its spawn (acs/SlowProjectile.cs:360-372, 414-422). |
| SlowProjectile.SetSpawnerRPC | 5 | Kill credit and feedback for an in-flight projectile (acs/SlowProjectile.cs:424-458). |
| SlowProjectile.ExplosionRPC | 5 | Explosion effects. The host spawns the on-hit prefab and destroys the projectile through the network (acs/SlowProjectile.cs:460-497). |
| SlowProjectile.DestroyRPC | 5 | Destroy effects. The host's network destroy removes the object (acs/SlowProjectile.cs:515-545). |
| VacuumSpot.StartCleaningRPC | 5 | In-progress cleaning flag. The finished spot is network-destroyed (acs/VacuumSpot.cs:65-69, 101-110). X26 (src/Host/Steps/Sticky/StickyGimmicksStep.cs:11). |
| VacuumSpot.StopCleaningRPC | 5 | Clears the same flag (acs/VacuumSpot.cs:71-75). |
| ValuableDiscoverCustom.DiscoverRPC | 3 | W6: World.ValuableDiscover (src/Host/Steps/World/ValuableSteps.cs:42-46). |
| ValuableObject.AddToDollarHaulListRPC | 3 | W7: World.HaulList (src/Host/Steps/World/RoundSteps.cs:30-52). |
| ValuableObject.RemoveFromDollarHaulListRPC | 3 | The joiner's list starts empty, and World.HaulList adds only current members. Later removals arrive live (acs/ValuableObject.cs:191-198). |
| ValuableObject.DiscoverRPC | 3 | W6: World.ValuableDiscover (src/Host/Steps/World/ValuableSteps.cs:36-41). |
| ValuableObject.DollarValueSetRPC | 3 | W5: World.ValuableValues (src/Host/Steps/World/ValuableSteps.cs:7-23). |
| WizardBroomValuable.GrabReleaseRPC | 5 | Shake and a 1 s grabDisableTimer (acs/WizardBroomValuable.cs:275-283). |

Counts: cache 14, serialization 0, mod 12, self-healing 8, transient 31, gap 4 (69 total).

## GAP notes

- **EnemyOogly state: the enemy is invisible on the joiner (medium, visibly wrong).**
  - Cause: Start sets `currentState = Spawn` and `stateStart = true` on every machine (acs/EnemyOogly.cs:589-591). Once Generated (:628), the joiner runs StateSpawn, which sets `teleportTransform.localScale = Vector3.zero` (:1432). Its `StateSet(FindCeiling)` is master-only (:1396-1409), so the joiner stays in Spawn.
  - Why it stays wrong: the host sends StateSetRPC only on a change (:1396-1409). CeilingRoam, the resting state, lasts 60-120 s (:1534-1542).
  - Symptom: the joiner cannot see a roaming Oogly. It reappears at PlayerSpotted, because StateStartResets sets the scale back to one (:1642, :2089), only 0.6 s before the Dive. A host-side respawn also heals it, through Spawn -> FindCeiling.
  - Host-side vanilla fix: yes. At Generated, for each spawned Oogly (`StickyUtil.EnemyLive`) whose `currentState` is not Spawn or Despawn, send `Net.Rpc(oogly, "StateSetRPC", e.Player, (int)oogly.currentState)`.
    - Signature: `private void StateSetRPC(int _newState, PhotonMessageInfo info)`.
    - Guard: MasterOnlyRPC. It applies only when the state differs, and then sets stateStart (:1411-1422).
    - Side effects on the joiner: the state's start block runs. CeilingRoam runs StateStartResets (scale 1, hurt collider off, trails off) and clears the target. Its master-only parts are skipped, and the idle loop sound plays.
    - If the host has a target, follow with `SetTargetRPC(int photonId)` (MasterOnlyRPC, :1217-1240).
  - Evidence in src: grep "Oogly" in src finds nothing. Not covered by StickyEnemiesStep (src/Host/Steps/Sticky/StickyEnemiesStep.cs) or EnemySteps.

- **ExtractionHalloweenTower state: pillars still standing after the reward (medium, visibly wrong; Halloween event only).**
  - Cause: the tower state goes out All only on change (acs/ExtractionHalloweenTower.cs:797-815), and the joiner defaults to Inactive. On the host, after a reward, PillarClear runs `beams.pillars.BreakStart(0)`, which drops every segment (:2166-2169, ExtractionHalloweenPillars.cs:676-713), and then goes back to Idle. In Idle, `rewardUsed` makes the host stop sending state (:393-396).
  - What the joiner has: the buffered TowerAccepted/Credit/Commit give it `rewardUsed=true` and `rewardAccepted=false`, but never any pillar break.
  - Symptom: OnEnable and Update keep the full pillar tower and its beams visible on the joiner (:252-261, :273-280, IsExtractionReady :710-716), while the host shows the pillars cleared. Before any reward, the joiner only lacks the Idle audio loop (:576-578).
  - Host-side vanilla fix: possible.
    - Signature: `HalloweenStateRPC(int _state, double _startedTime)`.
    - Guard: `setup && isActiveAndEnabled && GameEventIsHalloween && RunIsLevel && MasterOnlyRPC && 0<=_state<=14` (:2108-2113). Send it only after the joiner's extraction point is active, so its tower is set up. Run it after World round/extraction (Generated 200+), for example in Sticky.Gimmicks.
    - Exact fix, after a reward (`rewardUsed && !rewardAccepted`): send `(10 /*PillarClear*/, PhotonNetwork.Time - beams.pillars.BreakDuration)`. On the joiner this runs BreakStart(0), and the next BeamsTick runs BreakTick(elapsed >= BreakDuration), which drops all segments (:636-638). Side effects: break particles and sounds, plus IsApproved()=true while in PillarClear (:874-884). At least one frame later, send `(1 /*Idle*/, host stateStartedTime)`. The Restore branch is skipped because rewardUsed is set (:2124-2127).
    - Rougher alternative: `(0 /*Inactive*/, now)` runs BreakAll (:2146-2149). It retires the pillars and hides the beams on the joiner, while the host still shows beams over zero pillars.
    - Before any reward: `(1, stateStartedTime)` gives the joiner the Idle loop, and its Restore is harmless.
    - Mid-sequence states (Scan through Reward) should not be replayed. X21 explains why.
  - Evidence in src: StickyGimmicksStep explicitly skips X21 (src/Host/Steps/Sticky/StickyGimmicksStep.cs:9-10). grep "Halloween" in src finds only that comment.

- **ExtractionHalloweenTower pillar light count (low, cosmetic; Halloween only).**
  - Cause: `pillarLightCount` reflects the stacked height and is sent only when it changes (acs/ExtractionHalloweenTower.cs:1086-1093).
  - Symptom: the joiner shows the default lit-segment count until the stack height changes.
  - Host-side vanilla fix: yes. Send `HalloweenPillarLightsRPC(int _count)` with `pillarLightCount`, when it is >= 0.
    - Guard: `setup && isActiveAndEnabled && Halloween && RunIsLevel && MasterOnlyRPC` (:2098-2105).
    - Side effects: none. It sets the field and calls `LightCountSet` (ExtractionHalloweenPillars.cs:344-347).
  - Evidence in src: not in src (same X21 skip).

- **CosmeticShopMachine reward index (low, cosmetic; narrow window).**
  - Cause: `interactingReward` is set only by RewardFetchMasterRPC (All, unbuffered, acs/CosmeticShopMachine.cs:1016-1039). Every client reads it when it enters RewardCosmeticIntro (:416-430).
  - Symptom: a joiner that missed the fetch but receives the following live UpdateStateRPCs builds the preview from index 0 (field default, :68). It shows the wrong cosmetic on the machine screen and the interacting player's pose. If index 0 is a valid asset, it does so instead of the currency path's nothing. The window is about 1-3 s per interaction (TokenOutro 1 s, :311-333).
  - Host-side vanilla fix: yes. While `stateCurrent` is in FetchRewardDone..RewardCosmeticOutro, send `RewardFetchMasterRPC(int _rewardIndex)` with `c.interactingReward`, next to the existing InteractingPlayerSetRPC replay (src/Host/Steps/World/ShopTruckSteps.cs:83-88).
    - Guard: MasterOnlyRPC.
    - Side effects: none (it only assigns the field; the debug override does not apply in release).
    - Timing: to cover the window, the send must reach the joiner before the live RewardCosmeticIntro, so an InScene-stage send is better than Generated.
  - Evidence in src: grep "RewardFetch" in src finds nothing.
