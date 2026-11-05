# Late-join sync coverage: RPC chunk 2

Source list: `chunks/chunk2.txt` (69 RPCs). Game files are `acs/<Type>.cs` in the decompile. "src" means this repo's `src/`.

Categories: (1) ROOM CACHE, (2) SERIALIZATION, (3) MOD catch-up step, (4) SELF-HEALING, (5) TRANSIENT, (6) GAP.

Note: chunk2.txt lists send sites by method name across every class. The table uses the class's own send site. For example, `EnemyHiddenOld.StateSetRPC` lists `Arena:722`, but only `EnemyHiddenOld:193` targets that type.

## Counts

| cache | serialization | mod | self-healing | transient | gap |
|---|---|---|---|---|---|
| 3 | 0 | 12 | 5 | 45 | 4 |

## Table

| rpc | category | reason / where covered |
|---|---|---|
| BottleTrap.GrabReleaseRPC (BottleTrap.cs:172) | 5 TRANSIENT | Camera shake plus a 1 s `grabDisableTimer` (:174-179). |
| EnemyBombThrowerHead.UpdateStateRPC (:375) | 5 TRANSIENT | The head runs Spawn 2 s → Active 5 s → Explode 1 s → Disabled (:135-275). That cycle lasts at most 8 s and ends in Disabled, which is broadcast (send :112). |
| EnemyBombThrowerHead.UpdatePlayerTargetRPC (:387) | 5 TRANSIENT | Clients use it only for the eye look (`EyeLogic` :295-301). It lasts as long as the head (≤8 s). Send :315 Others. |
| EnemyBombThrowerHead.ExplodeRPC (:404) | 5 TRANSIENT | Explosion and uranium cloud effect (send :440). |
| EnemyHidden.UpdateStateRPC (:644) | 4 SELF-HEALING | Plain `currentState` assignment, used only by the anim and sounds on clients (EnemyHiddenAnim.cs:168-382). The state machine changes every few seconds and broadcasts each change (send :550 All). |
| EnemyHidden.UpdatePlayerTargetRPC (:653) | 5 TRANSIENT | On clients it only matters for the local carried player (`PlayerTumbleLogic` :579-587). The target is always sent before PlayerNotice (:512, :530), so a joiner who becomes the target gets it live. |
| EnemyHiddenOld.StateSetRPC (:204) | 5 TRANSIENT | Dead code: `StateSet` (:182) has no caller, and every state body is empty. |
| EnemyHiddenOld.BreatheInRPC (:298) | 5 TRANSIENT | Sound only. |
| EnemyHiddenOld.BreatheOutRPC (:322) | 5 TRANSIENT | Sound and particles only. |
| EnemyTick.UpdateStateRPC (:1515) | 4 SELF-HEALING | Clients use it for the anim, the Bite force-grab (only when the local player is the target, :212), and the RideVehicle pose. Every transition is broadcast (send :937 All). Residual: during a ride (15-120 s, :82-84, :788) the joiner sees the walk anim instead of the driving pose. Low. |
| EnemyTick.UpdateSyncedHealthRPC (:1524) | 3 MOD | src/Host/Steps/Sticky/StickyEnemiesStep.cs:75-81 (X31). |
| EnemyTick.UpdatePlayerTargetRPC (:1533) | 5 TRANSIENT | Clients read it only when the local player is the target (:212). `NetworkTargetFlush` (:340-354) sends whenever the view ID changes, so switching to the joiner always arrives. |
| EnemyTick.UpdateBloatColliderRPC (:1565) | 3 MOD | src/Host/Steps/Sticky/StickyEnemiesStep.cs:82-85 (X31). |
| ItemGrenade.SetActivatorRPC (:218) | 5 TRANSIENT | `activatorPlayerAvatar` is read only on the master (:258-260). |
| ItemGrenade.TickStartRPC (:239) | 3 MOD | src/Host/Steps/Sticky/StickyItemsStep.cs:100-110 (X11). |
| ItemGrenade.TickEndRPC (:249) | 5 TRANSIENT | Detonation event. The destroy is networked. |
| ItemGunTranq.SlowDownVoiceRPC (:24) | 5 TRANSIENT | Voice pitch override for 20 s at most. |
| ItemRubberDuck.LilQuackJumpRPC (:182) | 5 TRANSIENT | Sound. |
| ItemRubberDuck.QuackRPC (:230) | 5 TRANSIENT | Explosion effect. |
| MuseumMegaSemiBot.StateSetRPC (:3777) | 4 SELF-HEALING | The red/green-light cycle advances every few seconds and falls back to Shutdown → Dormant (:1325-1366). Dormant wakes when any player, including the joiner, enters the activation box (:1050). Each step is broadcast (send :1417). The mod skips it on purpose (src/Host/Steps/Sticky/StickyGimmicksStep.cs:7, X18). |
| MuseumMegaSemiBot.PoseSetRPC (:3790) | 4 SELF-HEALING | Re-sent for every pose while active (send :1719). Dormant applies its neutral pose locally. |
| MuseumMegaSemiBot.TargetSetRPC (:3799) | 5 TRANSIENT | Grab target. Cleared at RedLightToGreenLight (:1334, `TargetClearLocal`). |
| MuseumMegaSemiBot.LaunchDirectionRPC (:3828) | 5 TRANSIENT | Applies to one launch only. |
| MuseumMegaSemiBot.PlatformYawSyncRPC (:3837) | 4 SELF-HEALING | Sent Others at the start of every platform move (:1865, :1899; send :1873). Residual: after a game, the platform's resting yaw is not re-sent until the next wake, so on the joiner the dormant robot faces its spawn yaw. The joiner approaching it triggers the wake. |
| MuseumMegaSemiBot.TTSSayRPC (:3856) | 5 TRANSIENT | Speech. |
| MuseumMegaSemiBot.BounceAffectRPC (:3865) | 5 TRANSIENT | A timed SemiAffect on someone else's view. |
| MusicBoxTrap.OpenTheBox (:194) | 5 TRANSIENT | Open only while held. Every client closes it locally on release (`MusicBoxStop` :141-144), and the next grab re-broadcasts (:86). |
| PlayerAvatar.FinalHealRPC (:543) | 6 GAP | Other avatars' `finalHeal` is never replayed. The joiner's local TruckHealer `StateOpen` waits for every player's `finalHeal` (TruckHealer.cs:169-182), so it never closes. Mostly prevented by `CloseWhenAllExtracted` (src/Host/Gate/GateController.cs:95). |
| PlayerAvatar.AddToStatsManagerRPC (:574) | 1 ROOM CACHE | Owner sends AllBuffered on this level's avatar (send :513). The OwnerOnlyRPC and `steamID` guard make it idempotent. |
| PlayerAvatar.UpdateMyPlayerVoiceChat (:609) | 1 ROOM CACHE | Owner sends AllBuffered once per avatar (send :844). The mod uses it as the Joined signal (src/Core/TrackerPatches.cs:109). |
| PlayerAvatar.ResetPhysPusher (:669) | 5 TRANSIENT | Sent to MasterClient only. The receiver is host-only. |
| PlayerAvatar.SetDisabledRPC (:694) | 5 TRANSIENT | Sent only from `GameDirector.gameStateEnd` (GameDirector.cs:280) at level exit, when the room is closed. Avatars are recreated each level. |
| PlayerAvatar.OutOfBoundsCameraTransitionRPC (:984) | 5 TRANSIENT | Camera transition. |
| PlayerAvatar.OverrideAnimationSpeedActivateRPC (:1017) | 5 TRANSIENT | Edge-triggered override that lasts as long as its effect (held TimeGlass or EnergyCrystal, ValuableWizardTimeGlass.cs:107). The off edge and the next on edge are sent. |
| PlayerAvatar.OverridePupilSizeActivateRPC (:1096) | 5 TRANSIENT | Same pattern for short pupil effects (`OverridePupilSizeNetworkSync` :1149-1163). |
| PlayerAvatar.FallingSetRPC (:1252) | 5 TRANSIENT | Sent to MasterClient only. |
| PlayerAvatar.FlashlightFlickerRPC (:1273) | 5 TRANSIENT | Flicker effect. |
| PlayerAvatar.SlideRPC (:1294) | 5 TRANSIENT | Sound and material effect. |
| PlayerAvatar.JumpRPC (:1314) | 5 TRANSIENT | Jump effects. |
| PlayerAvatar.LandRPC (:1348) | 5 TRANSIENT | Landing impulse and investigate. |
| PlayerAvatar.PlayerGlitchShortRPC (:1492) | 5 TRANSIENT | Owner-local camera glitch. |
| PlayerAvatar.SpawnRPC (:1511) | 3 MOD | Live avatars are placed by avatar serialization. Dead (inactive) avatars are placed by src/Host/Steps/Players/PlayerStateStep.cs:66 before the death. |
| PlayerAvatar.PlayerDeathRPC (:1558) | 3 MOD | src/Host/Steps/Players/PlayerStateStep.cs:44-68 (E-P1). Rejoin case: src/Host/Spawn/RejoinDeath.cs. |
| PlayerAvatar.OutroStartRPC (:1662) | 5 TRANSIENT | Level exit only (room closed). Acts only when `isLocal`. |
| PlayerAvatar.OutroDoneRPC (:1691) | 5 TRANSIENT | Level-exit barrier (RunManager.cs:455). The room is closed then, src/Host/Barriers/OutroAndAllDead.cs. |
| PlayerAvatar.ForceImpulseRPC (:1710) | 5 TRANSIENT | Physics impulse on the owner. |
| PlayerAvatar.ReviveRPC (:1738) | 3 MOD | Revived means alive, which is the joiner's default. PlayerStateStep replays only a current `deadSet`, and RecordPlayerRevive clears the death record (src/Host/Spawn/RejoinDeath.cs:63-72). |
| PlayerAvatar.FallDamageResetUpdateRPC (:1861) | 5 TRANSIENT | Acts only when `isLocal` (:1866). Sent on every change. |
| PlayerAvatar.ChatMessageSendRPC (:1916) | 5 TRANSIENT | TTS line. |
| PlayerAvatar.LoadingLevelAnimationCompletedRPC (:1937) | 3 MOD | src/Host/Steps/Level/LoadingReleaseStep.cs:45-52 (P6), with the client fallback in src/Client/LoadingFallback.cs. |
| PlayerAvatar.HealedOtherRPC (:1954) | 5 TRANSIENT | Sets a local tutorial flag. |
| PlayerAvatar.PlayerExpressionSetRPC (:1985) | 6 GAP | Toggled and wheel expressions stay on indefinitely, but Set is sent only on the `!isExpressing` edge (PlayerExpression.cs:213-216). The joiner never sees them. Not in src. |
| PlayerAvatar.PlayerExpressionStopRPC (:1995) | 5 TRANSIENT | A stopped expression is the joiner's default (no entry). |
| PlayerAvatar.UpgradeTumbleWingsVisualsActiveRPC (:2060) | 3 MOD | src/Host/Steps/Players/PlayerStateStep.cs:86-92 (E-P4). |
| PlayerAvatar.PlayerExpressionResetRPC (:2088) | 5 TRANSIENT | `PlayerExpressionReset()` (:1972) has no caller in this build. |
| RockSlideRock.LaunchRPC (:246) | 6 GAP | The rock arrives through the cached 202 at `baseScale`. `ApplySize` (0.6-1.2x, :268-273) is not replayed, so a pre-join rock has the wrong size and collider on the joiner until it despawns. Not in src. |
| RockSlideRock.DespawnRPC (:674) | 5 TRANSIENT | Scale-out, then a network destroy. |
| RunManagerPUN.JoinSteamLobbyRPC (:58) | 3 MOD | src/Host/Gate/SteamLobbySync.cs (G6), sent targeted. The buffered copy from the lobby menu is wiped by S0b. |
| RunManagerPUN.UpdateLevelRPC (:72) | 3 MOD | OthersBuffered and re-cached after the wipe (RunManager.cs:403). Also re-sent targeted by src/Host/Steps/Level/UpdateLevelStep.cs (S0c). |
| RunManagerPUN.AllPlayersDeadRPC (:81) | 1 ROOM CACHE | OthersBuffered. `ChangeLevel` re-caches it after the S0b wipe (src/Host/Cache/LevelCacheWipe.cs:15-17). The room is closed while everyone is dead (G9). |
| SlowWalkerAttack.StateSetRPC (:788) | 5 TRANSIENT | Attack sequence of a few seconds that ends in Idle or a destroy (:591-606, :706-716). |
| StaticGrabObject.GrabLinkRPC (:75) | 5 TRANSIENT | Lasts only while someone holds the object. Re-sent on each grab (send :71). HeldObjectsStep covers PhysGrabObject only. |
| StaticGrabObject.GrabPointSyncRPC (:94) | 5 TRANSIENT | Sent to MasterClient only. |
| StaticGrabObject.GrabStartedRPC (:124) | 5 TRANSIENT | Host-only `playerGrabbing` list (MasterClient). |
| StaticGrabObject.GrabEndedRPC (:157) | 5 TRANSIENT | Host-only (MasterClient). |
| StaticGrabObject.DestroyPhysGrabObjectRPC (:188) | 3 MOD | src/Host/Cache/ChildDestroys.cs:207-220 (W4 record and replay). |
| ValuableDesertBirdCage.StateSetRPC (:323) | 3 MOD | Dead: src/Host/Steps/Sticky/StickyValuablesStep.cs:56-65. Idle is the default. |
| ValuableDesertBirdCage.ChirpRPC (:335) | 5 TRANSIENT | Sound and shake. |
| ValuableMusicInstrument.SetStateRPC (:657) | 6 GAP | Attached carries `attachedPlayer` and lasts as long as the player keeps playing. On the joiner, that player's voice is not muted and the instrument is silent (:286-288, :386-398). It is skipped on purpose in src/Host/Steps/Sticky/StickyValuablesStep.cs:9. |

## GAP details

### G-a: PlayerAvatar.FinalHealRPC (other players' `finalHeal`)

- **Severity:** low.
- **Symptom:** the joiner's truck healer stays Open (hatch, light, heal sphere, loop sound) until the level ends. Its `StateOpen` runs on every client and closes only when every `PlayerGetAll` avatar has `finalHeal` (TruckHealer.cs:169-182). Players already healed never send again, because `FinalHeal` requires `!finalHeal` (PlayerAvatar.cs:522-526).
- **When it happens:** only when `CloseWhenAllExtracted` is off, or when a join races the last extraction. Final heals happen only after all extraction points are done, and the gate closes then (src/Host/Gate/GateController.cs:95).
- **Host fix (vanilla):** `FinalHealRPC()`, with no arguments besides `PhotonMessageInfo`.
  - **Guard:** `OwnerOnlyRPC(_info, photonView) && !finalHeal` (PlayerAvatar.cs:543-546). Send it with `Net.RpcAsOwner(a.photonView, "FinalHealRPC", e.Player)` for each other avatar whose host copy has `finalHeal`. The host avatar can use a plain `Net.Rpc`.
  - **Side effects on the joiner:** truck-return sounds, `effectGetIntoTruck` set active, and `TruckHealer.Heal`, which draws a beam and particles if the healer is Open. There is no heal, because `isLocal` is false. The TruckScreenText message is master-only.
  - **Timing:** Generated stage, after RoundSteps.
- **Evidence:** PlayerAvatar.cs:534-565 and TruckHealer.cs:100-182. A grep of src for FinalHeal, finalHeal and TruckHealer finds nothing.

### G-b: PlayerAvatar.PlayerExpressionSetRPC (held expressions)

- **Severity:** low (cosmetic).
- **Symptom:** another player who toggled an expression (keys 1-6, or the expression wheel) before the join shows a neutral face to the joiner until they toggle it off and on again.
  - The owner calls `DoExpression` every frame but sends Set only on the `!isExpressing` edge (PlayerExpression.cs:203-216).
  - Remote faces come only from `playerAvatar.playerExpressions` (PlayerExpression.cs:566-575).
  - Avatar serialization does not carry expressions (PlayerAvatar.cs:2098-2195).
- **Host fix (vanilla):** `PlayerExpressionSetRPC(int _expressionIndex, float _percent)`.
  - **Guard:** `OwnerOnlyRPC(_info, photonView)` (PlayerAvatar.cs:1985-1993). Send it with `Net.RpcAsOwner` for each `(index, percent)` in the host's copy of `a.playerExpressions` where `percent > 0` and `!playerExpression.expressions[index].stopExpressing`. Mirror the game's send of an int and a float.
  - **Side effects:** dictionary assignment only, so it is idempotent. The ownership lend fires `OnOwnershipTransfered` on the joiner.
  - **Timing:** Generated stage. The host's copy is up to date, because it receives every Set and Stop.
- **Evidence:** PlayerAvatar.cs:1962-2011 and PlayerExpression.cs:203-216, 283-288, 566-575. In src, only the NRE guard (src/Client/NreGuards.cs:58) mentions PlayerExpression.

### G-c: RockSlideRock.LaunchRPC (rock size)

- **Severity:** low. Rocks despawn about 12 s after launch once nobody sees them (:51, :658).
- **Symptom:** a rock instantiated before the join arrives through the cached 202 at prefab scale. `ApplySize` (:268-273) runs only in LaunchRPC (All, not buffered; send :237), so the joiner sees and collides with a rock up to 40% too big or too small (sizeRange 0.6-1.2, :27; RockSlide.cs:346-352). Its loop and impact pitch are also wrong.
- **Host fix (vanilla):** `LaunchRPC(Vector3 _direction, float _sizeMultiplier)`.
  - **Guard:** `MasterOnlyRPC` (:246-266). Send it with `Net.Rpc(rock.photonView, "LaunchRPC", e.Player, rock.travelDirection, rock.sizeMultiplier)` for live rocks that are not despawning.
  - **Side effects on the joiner:** `ApplySize` (the fix), `launched` and `launchImpulsePending` set, and `pushTimer` and `spawnInvincibleTimer` set. The impulse and push are master-gated (:335-353). `MeshIntroStart` replays the 0→1 mesh scale-in, a brief pop, and `launchSound` plays once.
  - **Timing:** Generated stage.
- **Evidence:** RockSlideRock.cs:160-190, 233-273, 335-353 and 435-452. A grep of src for RockSlide finds nothing.

### G-d: ValuableMusicInstrument.SetStateRPC (Attached plus attached player)

- **Severity:** low. The symptom is audible.
- **Symptom:** a player who was playing an instrument (harmonica, pan flute, mouth harp) before the join:
  - On every client, `StateAttached` mutes that player's voice and drives the instrument sound from their voice loudness (:286-288, :386-398, :406+).
  - On the joiner, the state is Idle and `attachedPlayer` is null, so the joiner hears the raw voice and no instrument.
  - This lasts until that player detaches. Detaching or re-grabbing sends a new SetStateRPC (send :213 All, transitions :226-356).
- **Host fix (vanilla):** `SetStateRPC(ValuableMusicInstrument.State state, int attachedPlayerViewID)`. Pass the enum and an int, as the send site does.
  - **Guard:** `MasterOnlyRPC` (:657-668). Send it with `Net.Rpc(inst, "SetStateRPC", e.Player, State.Attached, inst.attachedPlayer.photonView.ViewID)` when the host's `currentState == Attached`, `attachedPlayer` is not the joiner, and `!JoinTracker.IsPending(attachedPlayer)`.
  - **Side effects on the joiner:** the `StateAttached` impulse plays `sfxAttach` once, repositions `customAlignmentPoint`, and runs `EnemyDirector.SetInvestigate`. Only `SemiEyes.Investigate` is local; the rest is master-gated (EnemyDirector.cs:476-482). Physics is master-gated (:316-331).
  - **Timing:** Generated stage. It runs after HeldObjectsStep (Order 140), so the joiner's `IsGrabbed` agrees.
- **Evidence:** ValuableMusicInstrument.cs:202-360 and 380-404, 657-668. src/Host/Steps/Sticky/StickyValuablesStep.cs:9 lists MusicInstrument as not replayed.

## Residuals noted under SELF-HEALING (not gaps)

- **EnemyTick RideVehicle pose:** wrong for up to 120 s. A host fix would be a targeted `UpdateStateRPC(EnemyTick.State.RideVehicle)`, which is a plain assignment (EnemyTick.cs:1515-1521).
- **MuseumMegaSemiBot dormant platform yaw:** a targeted `PlatformYawSyncRPC(float)` would fix it. The receiver runs only on non-masters (:3837-3852), and it snaps or smooths through `platformYawSyncOffset`.
