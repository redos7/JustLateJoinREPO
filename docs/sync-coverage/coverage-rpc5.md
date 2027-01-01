# Sync coverage: RPC chunk 5

Categories: (1) room cache, (2) serialization, (3) the mod's catch-up steps (or its gate: the room stays closed in that scene), (4) self-healing (the host or the joiner re-sends it), (5) transient, (6) GAP.

The send-site lists in chunk5.txt are matched by method name, so they include sends from other classes that use the same name (for example `Arena:722` for `ArenaRace.StateSetRPC`). Every row below was checked against the real send site in the class itself.

| rpc | cat | reason / where covered |
|---|---|---|
| ArenaRace.StateSetRPC | 3 | Arena only (LevelGenerator.cs:762). The room stays closed in the arena (GateController, S8), so nobody can join there. A joiner carried over while still loading was already in the room (see Host/Barriers/ArenaPending.cs). |
| ArenaRace.SetWinnerRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.PiecePassedRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.ActivateCrownRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.SyncPlacementsRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.PlayerEliminatedFromRaceRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.PlayerEliminatedRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.SyncVehiclePieceRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.CrownGoToPieceEndRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.SetCrownLeadVehicleRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.CrownChaseRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.CrownExplodeRPC | 3 | Arena only. The gate keeps the room closed (S8). |
| ArenaRace.AssignVehiclesRPC | 3 | Arena only. The gate keeps the room closed (S8); SeatsStep.cs:33 also skips the arena. |
| EnemyCeilingEye.UpdateStateRPC | **6** | Sent only on a change (EnemyCeilingEye.cs:332). HasTarget can last as long as the victim is seen, and nothing in src replays it. The joiner sees no beams, no "hasTarget" animation and no pupil/eye override on the victim. |
| EnemyCeilingEye.TargetPlayerRPC | **6** | Sent once per acquisition (EnemyCeilingEye.cs:298). It goes with the HasTarget gap above; not in src. |
| EnemyCeilingEye.UpdatePositionRPC | **6** | Position is covered by the Enemy stream (Enemy.cs:491), but rotation (LookRotation of the ceiling normal, EnemyCeilingEye.cs:258) comes only from this RPC, sent at each relocation (:261). Not in src. |
| EnemyElsa.UpdateStateRPC | 4 | Broadcast on every change (EnemyElsa.cs:1279), and the state machine changes every few seconds. The form colliders are replayed by Sticky.Enemies X27. |
| EnemyElsa.UpdatePlayerTargetRPC | 4 | Used on clients only for head look. It is re-sent on the next notice or a target change (EnemyElsa.cs:1175, 1220). |
| EnemyElsa.TransformSmallToBigRPC | 3 | StickyEnemiesStep X27 (StickyEnemiesStep.cs:29, guarded by SeenLive "big"). |
| EnemyElsa.TransformBigToSmallRPC | 3 | StickyEnemiesStep X27 (StickyEnemiesStep.cs:28, `false` = no animation). |
| EnemyElsa.IdleBreakerSetRPC | 5 | Animation trigger. |
| EnemyElsa.BarkRPC | 5 | Sound, plus a local investigate. |
| EnemyElsa.PetRPC | 5 | Particles. |
| EnemyHeadGrabber.UpdateStateRPC | 4 | Broadcast on every change (EnemyHeadGrabber.cs:636). Idle lasts 2–8 s, so the next change re-sends it. The held-head state itself is covered by X29. |
| EnemyHeadGrabber.UpdatePlayerTargetRPC | 4 | Others, on every target change, -1 included (EnemyHeadGrabber.cs:790). Used on clients only for the eye look-at. |
| EnemyHeadGrabber.UpdateHeadTargetRPC | 3 | StickyEnemiesStep X29 (StickyEnemiesStep.cs:55). |
| EnemyHeadGrabber.UpdateHeadTargetActiveRPC | 3 | StickyEnemiesStep X29 (StickyEnemiesStep.cs:60). |
| EnemyHeadGrabber.ToggleTopColliderRPC | **6** | The top sphere collider is enabled while a head is held (EnemyHeadGrabber.cs:996-1009) and only sent on a change. X29 replays the head but not this collider. |
| EnemyHeadGrabber.DeathHeadReleaseRPC | 5 | Release event. A later live release reaches the joiner together with UpdateHeadTargetActiveRPC(false). |
| EnemyHeadGrabber.AttackSetRPC | 5 | Attack animation. |
| EnemyHeadGrabber.IdleBreakerSetRPC | 5 | Animation. |
| EnemyHeadGrabber.OnDropKickHitRPC | 5 | Animation event. |
| EnemyOnScreen.OnScreenPlayerUpdateRPC | 4 | Client to master. The joiner sends its own on the first change (EnemyOnScreen.cs:123). Registration is handled by EnemyPlayerRegistration.cs:74. |
| EnemyRunner.UpdateStateRPC | 4 | Broadcast on every change (EnemyRunner.cs:760). It is a short-cycle state machine. |
| EnemyRunner.TargetPlayerRPC | 4 | Re-sent on each notice or grab (EnemyRunner.cs:707, 745). Clients use it only for look/rotation. |
| EnemySlowMouth.UpdatePlayerTargetRPC | 3 | StickyEnemiesStep [23] (StickyEnemiesStep.cs:143). |
| EnemySlowMouth.UpdateStateRPC | 3 | StickyEnemiesStep [23]: Attached/Puke replayed (StickyEnemiesStep.cs:151-153). The other states are short. |
| EnemySlowMouth.IdleBreakerVORPC | 5 | Voice line. |
| EnemyTricycle.SetStateRPC | 4 | Broadcast on every change (EnemyTricycle.cs:1309). Idle lasts 4–8 s, so the state changes again within seconds. |
| EnemyTricycle.ActivateRiderStunnedVisualsRPC | 5 | Timer for the stun visual. |
| EnemyTricycle.IdleBreakerRPC | 5 | Sound and pose timer. |
| EnemyTricycle.OnHitPlayerRPC | 5 | Shake and sound. |
| ItemDrone.StateSetRPC | 3 | StickyItemsStep X3 (StickyItemsStep.cs:208). |
| ItemDrone.TeleportEffectRPC | 5 | Sound and particles. |
| ItemDrone.ButtonToggleRPC | 3 | It only switches currentState Off/Searching on clients. Covered by the X3 StateSetRPC replay and the toggle replay (ItemSteps.cs:93). |
| ItemDrone.MagnetActiveToggleRPC | 3 | StickyItemsStep X3 (StickyItemsStep.cs:213). |
| ItemDrone.NewRayHitPointRPC | 3 | StickyItemsStep DroneTarget (StickyItemsStep.cs:315/323). |
| ItemDrone.SetTumbleTargetRPC | 3 | Clients read it only to draw the beam from the local tumbler's camera (ItemDrone.cs:503), and a pending joiner cannot be the target. The beam itself comes from DroneTarget. |
| ItemLadder.GrabReleaseRPC | 5 | Shake, plus a 1 s grab disable. |
| ItemLadder.SetExtensionIndexRPC | 3 | StickySequencesStep X2 (StickySequencesStep.cs:69). |
| ItemLadder.StateChangeRPC | 3 | StickyItemsStep X2 (StickyItemsStep.cs:196). |
| ItemWalkieBox.LinkWalkiesRPC | 3 | WorldWalkieStep (ShopTruckSteps.cs:116/139). |
| Module.ModuleConnectionSetRPC | 3 | ModulesStep W1 (ModulesStep.cs:79). |
| Module.ModuleConnectionSetMegaRPC | 3 | ModulesStep W1 (ModulesStep.cs:72). |
| PropaneTankTrap.GrabReleaseRPC | 5 | Shake, plus a 1 s grab disable. |
| SemiWorldTextSequence.DebugStartSequenceRequestRPC | 5 | Client-to-master request in debug builds only. |
| SemiWorldTextSequence.StartSequenceRPC | 3 | WorldVanillaSnapshotStep re-runs the vanilla OnPlayerEnteredRoom snapshot (SnapshotSteps.cs:163). |
| SemiWorldTextSequence.StopSequenceRPC | 3 | "Stopped" is the default. The snapshot only sends Start while playing. |
| SyncedEventRandom.RandomRangeFloatRPC | 5 | One-shot gramophone music offset (TrapGramophone.cs:75). |
| SyncedEventRandom.RandomRangeIntRPC | 5 | One-shot random value with no caller in this build. |
| TruckScreenOpen.TruckScreenOpenStartRPC | 3 | WorldTruckScreenStep X36 (ShopTruckSteps.cs:39). |
| UpgradeStand.StateSetRPC | 3 | Broken is replayed (ShopTruckSteps.cs:69). Press, Charging and Reroll are short sequences. |
| UpgradeStand.SyncRerollCountRPC | 3 | ShopTruckSteps.cs:73. |
| UpgradeStand.SyncMaxRerollCountRPC | 3 | ShopTruckSteps.cs:75. |
| UpgradeStand.SetBrokenRPC | 3 | ShopTruckSteps.cs:66. |
| UpgradeStand.ResumeChargingFromRollbackRPC | 5 | Mid-charge animation step. |
| ValuableDesertGolfcart.SetThrottleRPC | 4 | OwnerOnlyRPC from the driver, which re-sends it on every throttle change (ValuableDesertGolfcart.cs:436). The host cannot send it. |
| ValuableDesertGolfcart.SetStateRPC | 3 | StickyValuablesStep (StickyValuablesStep.cs:161), Active only. Idle is the default. |
| ValuableTray.UpdateDropAmountRPC | 3 | StickySequencesStep X15 (StickySequencesStep.cs:83). |

Counts: cache 0, serialization 0, mod 38 (13 of them are the arena gate), self-healing 9, transient 18, gap 4 (69 RPCs).

## Gaps

1. **Ceiling Eye rotation (`UpdatePositionRPC`), medium.** On the host, OnSpawn moves the eye to the ceiling hit and turns it to `LookRotation(hitInfo.normal)` (EnemyCeilingEye.cs:258-261). The Enemy stream sends position only (Enemy.cs:491-494). The joiner keeps the instantiate rotation from the level point, so the eye points sideways and its beams start from the wrong place. It heals only at the next relocation, which needs an idle period of 20–60 s with no player close (:122-133). **Host fix:** `Net.Rpc(eye, "UpdatePositionRPC", e.Player, eye.transform.position, eye.transform.rotation)`. Signature `(Vector3, Quaternion)` at EnemyCeilingEye.cs:392, guard `MasterOnlyRPC`, side effect: it only assigns the transform. Send it for spawned eyes at Generated. Caveat: if the prefab has a PhotonTransformView that syncs rotation, this is already covered (the prefab is not in the decompile).
2. **Ceiling Eye HasTarget (`TargetPlayerRPC` + `UpdateStateRPC`), low.** On the joiner the eye stays Idle with no target: no beams on the victim, no pupil/voice/eye-material override and no "hasTarget" animation. This lasts until the victim breaks line of sight (then 3 s of TargetLost). Damage stays host-side. **Host fix:** `Net.Rpc(eye, "TargetPlayerRPC", e.Player, target.photonView.ViewID)` (int, :369, MasterOnlyRPC; it only sets targetPlayer, but it also releases the grab and aims the camera when the target is local, so skip it when the target is e.Player or pending), then `Net.Rpc(eye, "UpdateStateRPC", e.Player, EnemyCeilingEye.State.HasTarget)` (enum, :355, MasterOnlyRPC; it sets currentState and stateImpulse, and plays the spawn animation only for Spawn).
3. **Head Grabber top collider (`ToggleTopColliderRPC`), low.** While a Head Grabber holds a death head, the host enables `topCollider` (EnemyHeadGrabber.cs:996-1009) and sends it only on a change (:1283). X29 replays the head and its active flag but not this collider, so on the joiner the collider over the held head is missing for up to about 60 s (release at :239). Local physics and grab raycasts differ there. **Host fix:** after X29's UpdateHeadTargetActiveRPC, when `hg.topColliderActive`, send `Net.Rpc(hg, "ToggleTopColliderRPC", e.Player, true)` (bool, :1293, MasterOnlyRPC; it only sets topColliderActive and collider.enabled, and is idempotent).
