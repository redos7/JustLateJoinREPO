# Late-join sync coverage: state outside RPCs

Categories: (1) room cache / server-held state (cached 202, room and player properties, Steam lobby data), (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) GAP.
File references: `acs/` = game decompile, `pun/` = PUN decompile (`pun/Photon.Pun/`), `voice/` = `C:/Users/redwa/Documents/Projects/REPOLobbyService/tmp-decomp/PhotonVoice*.decompiled.cs`, `src/` = mod source.

**Counts (49 rows, 2 empty serializers not counted):** room cache 11, serialization 16, mod 4, self-healing 4, transient 8, GAP 1.

## How serialization reaches a joiner (PUN facts this file relies on)

- PUN calls `OnPhotonSerializeView` only on components in `PhotonView.ObservedComponents`, and it only fills that list with `IPunObservable` components (pun/PhotonView.cs:328-341). `RoundDirector` has the method but does not implement `IPunObservable` (acs/RoundDirector.cs:6), so its serializer never runs.
- The host sends only from views that are `IsMine` and `isActiveAndEnabled` (pun/PhotonNetwork.cs:3659). An inactive host object sends nothing until it is enabled again.
- With `UnreliableOnChange` (the default, pun/PhotonView.cs:43), a stream that has not changed is not sent. After a change, PUN sends it unreliably once, then sends one reliable copy of the unchanged data (`mixedModeIsReliable`, pun/PhotonNetwork.cs:3743-3763). After `ResetPhotonViewsOnSerialize` (`lastOnSerializeDataSent = null`, :2647-2653), every active owned view therefore sends its current state again, and the second copy is reliable.
- Vanilla PUN runs that reset on every client when event 255 (join) arrives (pun/PhotonNetwork.cs:4085-4088). The mod assumes that send is dispatched before the joiner has the level's views, so it resets again at Generated order 999 (src/Host/Steps/World/SnapshotSteps.cs:38-58). That reset runs only on the host, so it covers only host-owned views. Player-owned views have to keep themselves fresh (see PlayerAvatar and PlayerLocalCamera).
- The game's `PhotonTransformView` is custom. It drops every packet whose sender is not the MasterClient (pun/PhotonTransformView.cs:305-311). Its `packedStream.Send` re-sends the last packed bytes even while throttled (:358-366), so an object that sleeps on the host is unchanged and is covered only by a reset.
- Interest groups are not used. The only `Group` reference is the transform-view override timer (acs/PhysGrabObject.cs:1921). No `SetInterestGroups` call exists in acs, and acs never calls `SetLevelPrefix` (pun/PhotonNetwork.cs:3367), so the prefix check (:3787) never drops a packet.

## OnPhotonSerializeView implementations (`grep -l OnPhotonSerializeView acs/*.cs` = 25, plus the custom PUN `PhotonTransformView`)

| channel | cat | reason / where covered |
|---|---|---|
| Enemy (acs/Enemy.cs:483-510) | 2 | Master-only: position, CurrentState, TargetPlayerViewID, Stunned. The position streams while the enemy moves. Static fields are re-sent by the Generated reset. |
| EnemyBangDirector (acs/EnemyBangDirector.cs:445-458) | 2 | `attackVisionPosition`. Host-owned, so the reset covers it. |
| EnemyBeamer (acs/EnemyBeamer.cs:833-851) | 2 | Aim and laser hit point. Continuous while firing. |
| EnemyElsa (acs/EnemyElsa.cs:1921-1934) | 2 | `angryTimer`, a countdown that changes constantly while it is non-zero. |
| EnemyHeadController (acs/EnemyHeadController.cs:183-195) | 2 | Look rotation, continuous. |
| EnemyHeadVisual (acs/EnemyHeadVisual.cs:76-91) | 2 | Two follow floats. Host-owned, so the reset covers it. |
| EnemyOogly (acs/EnemyOogly.cs:700-715) | 2 | Head target rotation. Reads the stream before the guard. |
| EnemyParent (acs/EnemyParent.cs:468-481) | 6 GAP | `SetupDone` reaches the joiner (through the reset at the latest). But when it lands after the joiner's own `Generated`, `EnemyParent.Setup` skips `EnemiesSpawned++`, so the gate on `PlayerAdded` never opens. See GAP 1. |
| EnemySlowWalker (acs/EnemySlowWalker.cs:857-870) | 2 | `lookUnderLookAtPosition`. Host-owned, so the reset covers it. |
| EnemyStateLookUnder (acs/EnemyStateLookUnder.cs:88-101) | 2 | `WaitDone`. Host-owned, so the reset covers it. The state cycles within seconds. |
| ItemMeleeWhip (acs/ItemMeleeWhip.cs:2067-2079) | 4 | Streams `publishedSequence`. A joiner that is behind sets `recoverySequence` and sends `SnapshotRequestRPC` to the master (:2058-2065). |
| LevelGenerator (acs/LevelGenerator.cs:2893-2906) | 5 | `ModulesReadyPlayers` is only read in the master's generation wait (:514). Clients have no consumer. |
| ModuleConnectObject (acs/ModuleConnectObject.cs:28-43) | 2 | `MasterSetup` only lets the client parent the object under LevelParent (:16-26). The reset delivers it. |
| NetworkManager (acs/NetworkManager.cs:141-154) | 5 | `instantiatedPlayerAvatars`: the master recomputes it in `PlayerAvatarsReady` (:155-171). No client reads it. |
| PhysGrabObject (acs/PhysGrabObject.cs:2372-2374) | n/a | Empty body. Its pose goes through `PhotonTransformView`. Instantiation data is listed below. |
| PhysGrabObjectImpactDetector (acs/PhysGrabObjectImpactDetector.cs:1868-1870) | n/a | Empty body. `isSliding` travels as `PhotonTransformView` flag 0x10 (acs/PhysGrabObject.cs:1898). |
| PhysGrabber (acs/PhysGrabber.cs:2742-2806) | 2 | Owner-sent beam state: puller and plane points, color, rotate/push/pull, overcharge. It changes during every grab. The idle values equal the defaults. |
| PlayerAvatar (acs/PlayerAvatar.cs:2096-2275) | 2 | Owner-sent movement packet. The mod's host reset does not cover it, but `playerPing` is refreshed periodically (:717), so the bytes keep changing and PUN keeps sending them. |
| PlayerAvatarCollision (acs/PlayerAvatarCollision.cs:38-76) | 2 | Stand/crouch scale. On the avatar's own view (acs/PlayerAvatar.cs:358), so it rides along with the avatar packet. |
| PlayerDeathHead (acs/PlayerDeathHead.cs:1862-1874) | 5 | `spectatedJumpChargeAmount`: charge while a spectator holds jump. |
| PlayerLocalCamera (acs/PlayerLocalCamera.cs:309-520) | 2 | Owner-sent. The heartbeat bit 0x08 toggles every 0.5 s (:372-377,396-399), so this view is never idle and always reaches a joiner. |
| PlayerVisionTarget (acs/PlayerVisionTarget.cs:109-149) | 2 | Owner-sent eye height and rotation. Changes with movement. |
| ReloadScene (acs/ReloadScene.cs:693-706) | 5 | `PlayersReady` exists only in the Reload scene. Joining is closed there (DESIGN.md "Scenes"). |
| RoundDirector (acs/RoundDirector.cs:352-367) | 3 | Dead code: the class is not `IPunObservable` (:6). `haulGoal` comes from World.Round `StartRoundRPC` (src/Host/Steps/World/RoundSteps.cs:9,22-23). Clients rebuild `currentHaul` every frame (:145) from the lists that RoundSteps replays (:31). |
| TrapDirector (acs/TrapDirector.cs:160-173) | 4 | Every client sets `TrapListUpdated = true` itself once `LevelGenerator.Generated` (:47-57). `TrapPropSwitch.Setup` waits on that local flag (acs/TrapPropSwitch.cs:23-33). |
| PhotonTransformView (pun/PhotonTransformView.cs:305-450, custom) | 2 | Pose, velocity and sleep/kinematic flags of every PhysGrabObject, Enemy rigidbody and tumble. Master-only. A sleeping object sends nothing until the Generated reset (src/Host/Steps/World/SnapshotSteps.cs:42-58). Throttling falls back to full rate while any player's camera state is invalid (acs/SemiFunc.cs:3835-3917). |

PUN's stock `PhotonRigidbodyView`, `PhotonAnimatorView`, `PhotonTransformViewClassic` and `PhotonRigidbody2DView` are not referenced anywhere in acs. Prefab data is not in the decompile, so whether a prefab uses them cannot be checked. If one does, the same on-change rule applies and the Generated reset covers it when the host owns it.

## Custom events (RaiseEvent / OpRaiseEvent)

| channel | cat | reason / where covered |
|---|---|---|
| 123 KickPlayer (acs/NetworkManager.cs:406-416) | 5 | `ReceiverGroup.All`, not cached. No client handler exists in acs. The server answers with 199. |
| 124 BanPlayer (acs/NetworkManager.cs:419-429) | 5 | Same shape. The ban list is held by the server, not by clients. |
| 199 kicked-by-server (acs/NetworkManager.cs:373-384) | 5 | Server to client: shows a popup and leaves. |
| 197 ModChannel (src/Core/ModChannel.cs:16-53) | 3 | Mod-only, targeted, `DoNotCache` (src/Core/Net.cs:89-97). Accepted only from the master. Carries W16 and W3. |
| PUN ownership 209/210/212 | 4 | On join, the master sends `OwnershipUpdate` (212) to the new player for every view whose owner is not its creator (pun/PhotonHandler.cs:267-291). A joiner that dispatches it in the wrong scene loses it (the mod's `LiveSince` note, src/Core/JoinTracker.cs:154-165). The game only ever transfers to the master: RoundDirector.Start on every client (acs/RoundDirector.cs:119-124), StaticGrabObject on the master (acs/StaticGrabObject.cs:27-32), and PhysGrabObject only when `spawned` is already true at Start, which is debug-only (acs/PhysGrabObject.cs:389-394,541-544). A view with owner 0 still gets the master as its controller (pun/PhotonView.cs:252-261). Every receiver on these views checks `MasterOnlyRPC` or a *player's* view, so nothing changes visibly. The joiner's own RoundDirector.Start transfers again. |
| Photon Voice VoiceInfo (voice client, its own room) | 4 | Every remote LocalVoice re-sends its VoiceInfo to a joining actor (voice/PhotonVoice.API.decompiled.cs:8616-8624 -> 5327-5331). VoiceConnection caches remote voices (voice/PhotonVoice.decompiled.cs:2420-2449), and `AddSpeaker` links them later, when the `PhotonVoiceView` is set up (:2302-2313, PhotonVoice.PUN:158). |

## Room, player and Steam properties

| channel | cat | reason / where covered |
|---|---|---|
| `curScn` (PUN scene sync) | 1 | The joiner's `OnJoinedRoom` sets `AutomaticallySyncScene = true` (acs/NetworkConnect.cs:364), and `LoadLevelIfSynced` loads the room's scene (pun/PhotonNetwork.cs:733-736,3978-3993). |
| `PUNPersistentObjects`, `PUNPersistentObjectsClosed` (room) | 1 | Set at creation (acs/NetworkConnect.cs:199-206,223,335-342) and by `SetRoomOpen` (pun/PhotonNetwork.cs:2987-3002). Room properties come with the join. The mod only closes through `SetRoomOpen` (src/Host/Gate/GatePatches.cs:38,66). |
| `server_name`, `PASSWORD` (room) | 1 | Set at creation. Matchmaking data only. |
| `floater.halloween.<guid>.revision` / `.snapshot` (room) | 1 | The bucket state of each Halloween floater. The joiner reads it in `HalloweenStart` as soon as its identity is known (acs/EnemyFloater.cs:753-770,949-970) and follows `OnRoomPropertiesUpdate` (:1015-1020). The time base is PhotonNetwork time. The master clears the keys in `HalloweenDestroy` (:996-1012). |
| `jlj` room tag + Steam `SteamLobbyTag` (mod) | 3 | src/Host/Gate/GateController.cs:229,254-260. Read by modded joiners in src/Client/Lobby.cs:56-57. |
| Player `PUNPersistentObjects`, `PASSWORD` | 1 | Set on the joiner before it joins (acs/NetworkConnect.cs:186,325-327) and sent with the join, so `PersistentObjectsSupported` sees them at once (pun/PhotonNetwork.cs:3037-3055). |
| `SemiFunc.SetCurrentRoomProperty` (acs/SemiFunc.cs:5515-5523) | n/a | No callers in acs. |
| Steam lobby data: RoomName, Region, BuildName, BuildBranch, HasPassword, joinable/visibility, MaxMembers (acs/SteamLobbyManager.cs:212-302, acs/GameManager.cs:171) | 1 | Held by Steam. A joiner reads it when it enters the lobby (acs/NetworkConnect.cs:99-127,263-270). It carries connection data, not game state. |
| Steam lobby membership | 3 | G6: a targeted `JoinSteamLobbyRPC` (src/Host/Gate/SteamLobbySync.cs:24-46, InScene 200-299). |
| Steam rich presence (acs/RunManager.cs:998-1025) | 5 | Each client's own value, set locally. |

## Instantiation data (in the cached 202, so in this level's cache)

| channel | cat | reason / where covered |
|---|---|---|
| PhysGrabObject scale `{x,y,z}` (acs/PhysGrabObject.cs:327-332) | 1 | Sent by ArenaRacePhysGrabObjectSpawner (acs/ArenaRacePhysGrabObjectSpawner.cs:25-28) and the pumpkin spawn (acs/ExtractionHalloweenTower.cs:1851). Applied in Awake on every instantiate. |
| ExtractionHalloweenPumpkin `{scale, value, towerViewID, acceptedTime}` (acs/ExtractionHalloweenPumpkin.cs:34-48) | 1 | `ValueSet` restores the pumpkin's dollar value on the joiner. The tower link is guarded by the tower's own `rewardAccepted`/`rewardAcceptedTime` (acs/ExtractionHalloweenTower.cs:1875-1879), which is RPC state (see coverage-rpc9 HalloweenStateRPC). |
| EnemyFloaterHalloweenState identity `{"floater.halloween", guid}` (acs/EnemyFloaterHalloweenState.cs:11-40, acs/LevelGenerator.cs:2728) | 1 | Gives the joiner the room-property key used above. |
| ArenaRaceTrackPiece index (acs/ArenaRaceTrackPiece.cs:45-47, acs/ArenaRace.cs:843) | 1 | Arena only. Joining is closed there. |
| Voice object `InstantiatePersistent("Voice")` (acs/NetworkManager.cs:83-95) | 1 | Persistent, so it survives the level cache wipe (src/Host/Cache/LevelCacheWipe.cs:38-43 removes only `KeyPersist=false`). |

## Scene PhotonViews (`sceneViewId`)

A scene view registers itself in `PhotonView.Awake` (pun/PhotonView.cs:235-245). A scene object that is inactive at load would therefore miss buffered RPCs and serialization until it is enabled. acs never assigns ViewIDs at runtime (no `AllocateViewID` or `sceneViewId` use). Every level object is instantiated, and `NetworkInstantiate` sets the ViewID on every child view, inactive ones included (pun/PhotonNetwork.cs:2007-2034), so their registration does not depend on Awake. Scene data is not in the decompile, so inactive scene views in `Main` cannot be listed. Nothing in the code suggests one exists. Not counted.

## GAP notes

### GAP 1: the joiner never registers players with its enemies (EnemyParent.SetupDone arrives after its Generated). Severity: high

- **State.** On the joiner, `EnemyOnScreen.OnScreenPlayer`/`CulledPlayer` and `EnemyVision` stay empty for every enemy. The only caller of `Enemy.PlayerAdded` is `EnemyParent.Setup` (acs/EnemyParent.cs:127; grep `\.PlayerAdded(` gives only Enemy.cs:405/409 and EnemyParent.cs:127). `Setup` waits for `SetupDone`, which comes only from the serializer (acs/EnemyParent.cs:108-111,468-481; the host sets it at acs/LevelGenerator.cs:2738). It increments `EnemiesSpawned` only `if (!LevelGenerator.Instance.Generated)`, and calls `PlayerAdded` only when `EnemiesSpawned >= EnemiesSpawnTarget` (:112-137). The joiner's target arrives through the buffered `EnemySpawnTargetRPC` and counts every enemy (acs/LevelGenerator.cs:2700,2748,2823-2829). Its `Generated` is set by the buffered `GenerateDone` as soon as `LocalSetupReady` (:2753-2771,390-400). Every `SetupDone` that lands after that point is not counted, so the gate never opens. The vanilla `EnemyReadyRPC` handshake forces `SetupDone` before `GenerateDone` (:589-596,2813-2819), but the late path skips it.
- **When it happens.** Only if `SetupDone` for any enemy reaches the joiner after its `GenerateDoneApply`. An `EnemyParent` view's stream is just `SetupDone`, which never changes after spawn, so after the join-time send it is re-sent only by a reset. The mod's own W15 note says the join-time reset runs before the joiner has views (src/Host/Steps/World/SnapshotSteps.cs:38). If so, the next copy is the Generated reset at order 999, which by construction comes after the joiner's Generated. The same applies to joiners that entered during a transition or were carried over a level change (src/Core/JoinTracker.cs:154-165). Verdict: PLAUSIBLE. It hinges on whether the 255-triggered send is dispatched after the joiner's cached 202s.
- **Symptom.** On the joiner, `EnemyOnScreen.Logic` stays in `while (OnScreenPlayer.Count == 0)` (acs/EnemyOnScreen.cs:77-81), so it never sends `OnScreenPlayerUpdateRPC` to the master (:117-131,170-188). The host keeps `OnScreenPlayer[joiner] = false`. Look-driven enemies then ignore the joiner's gaze: ThinMan target pick (acs/EnemyThinMan.cs:146,180), Robe (acs/EnemyRobe.cs:719), Duck (acs/EnemyDuck.cs:866), and the OnScreenAny branches of Runner, Floater, Virus, SlowWalker, Shadow, Roaming and BirthdayBoy. On the joiner itself, `OnScreenLocal` and `CulledLocal` never update, which breaks enemy-sighting and near music (acs/MusicEnemySighting.cs:51, acs/MusicEnemyNear.cs:131), `EnemyHeadLoop` (:20), the Snatcher's local visuals (acs/EnemySnatcher.cs:2326) and EnemyVision culling (acs/EnemyVision.cs:367). It lasts for the whole level.
- **Our src.** P4 (`src/Host/Spawn/EnemyPlayerRegistration.cs`) does not cover this. `AvatarAwakeEnemyRegister` runs when the avatar wakes, and `EnemyDirector.enemiesSpawned` is still empty then, because Setup has not passed its `SetupDone` wait (:36). The `EnemyVision`/`EnemyOnScreen` OnEnable prefixes return on an empty dictionary (:64,84). `grep EnemiesSpawned|EnemyReady|OnScreenPlayer src` finds nothing else.
- **Fix.** No vanilla RPC calls `PlayerAdded`.
  - (a) Host side, works for vanilla joiners: add an InScene-stage `PhotonNetwork.ResetPhotonViewsOnSerialize()` step, after the joiner's `NetworkManager.PlayerSpawnedRPC` (its cache has been dispatched, so the enemy views exist) and well before its `LocalSetupReady` (navmesh, map and icons). `SetupDone` then lands before `Generated`, and vanilla `Setup` counts it. The side effects are the same as W15: one reliable resend of every active host-owned view, to the whole room. Reuse the 1 s merge.
  - (b) Client side, a `[ClientFix]` for modded joiners: postfix the end of `EnemyParent.Setup` (or patch `EnemyDirector.enemiesSpawned.Add`). When `LevelGenerator.Instance.Generated` was already true on arrival, call `Enemy.PlayerAdded(id)` for every `GameDirector.instance.PlayerList` avatar. It is idempotent (`TryAdd`, acs/EnemyOnScreen.cs:190-194).

## Not a gap, noted for completeness

- Before the Generated reset, objects that sleep on the host show at their 202 spawn pose on the joiner. That lasts about one second after Generated (W15) and is cosmetic.
- The `_lastReset` 1 s merge (src/Host/Steps/World/SnapshotSteps.cs:52-55) cannot starve a second joiner. A joiner at Generated has had its views since InScene, and the reset broadcasts to everyone.
- Objects instantiated by clients (projectiles, client-run `PhotonNetwork.Instantiate`) never sync their pose to anyone, because `PhotonTransformView` accepts only the master. This is not specific to late joins.
