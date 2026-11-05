# Sync coverage: VOICE (deep dive)

Build 2026-10-29. Sources: `acs/` = game decompile, `pun/` = PUN decompile. Photon Voice: the June decompile in
`REPOLobbyService/tmp-decomp` is **stale**. It has no proximity-targeting API (`VoiceActorTargetsResolve`, `punActorNumber`,
`VoiceFollowClient`). So this build's `PhotonVoice*.dll` (dated Oct 29) were decompiled again with ilspycmd into
`<scratchpad ef368244…>/pv/{pun,unity,api}`, referred to below as `pv/`.

Verdict: **voice works end to end for a late joiner in truck, shop and level, and after the next level change.**
Two lasting gaps (walkie "inside" state, voice of a dead player whose death was not replayed) and one low-risk race remain.

## 1. The chain, end to end

| # | Link | Mechanism | Class | Evidence |
|---|---|---|---|---|
| 1 | Each player's `Voice` object (PhotonView + PhotonVoiceView + Recorder + Speaker + PlayerVoiceChat) | `PhotonNetwork.InstantiatePersistent("Voice")` once per player, only when it has no own PhotonVoiceView yet. The 202 is sent with key 9 = true. `DontDestroyOnLoad` in Start | CACHE (persistent) | acs/NetworkManager.cs:82-95; pun/PhotonNetwork.cs:1913-1916, :2093; acs/PlayerVoiceChat.cs:491 |
| 2 | Survives the mod's per-level wipe | `LevelCacheWipe` removes only `{9:false}`. Voice 202s and the voice view's buffered RPCs carry 9 = `PersistAcrossSceneReset` = true | CACHE | src/Host/Cache/LevelCacheWipe.cs:15-16,37-43; pun/PhotonNetwork.cs:2028, :3445, :3456 |
| 3 | Survives restart and lobby return | Vanilla `DestroyNonPersistent` keeps voice only after a confirmed `SetRoomOpen(false)`. G2 `GateDeferDestroyRunObjects` forces that path. If it gives up, `DestroyAll` runs and NetworkManager.Start re-instantiates Voice (a new view, and the Owner/RPC state is sent again) | MOD | src/Host/Gate/GatePatches.cs:37-90; pun/PhotonNetwork.cs:2115-2129 |
| 4 | Stale-avatar cleanup leaves voice alone | `StaleAvatarCacheClean` removes only that avatar's 202 (key 7 = instId) and 200 (key 0 = avatar viewId). The Voice object a slow loader creates in the leaving scene is persistent and DontDestroyOnLoad, so it carries into the next level, and NetworkManager.Start does not duplicate it | MOD | src/Host/Cache/StaleAvatarCache.cs:87-120; acs/NetworkManager.cs:83-95 |
| 5 | Remote Speaker linked to the incoming Opus stream | Remote VoiceInfo.UserData = Voice ViewID. `InstantiateSpeakerForRemoteVoice` looks up `PhotonView.Find`. On a miss, the stream stays in `cachedRemoteVoices` and `PhotonVoiceView.Start → AddSpeaker` links it later, so the order between PUN cache and voice room does not matter | SELF-HEALING | pv/pun/…/PunVoiceClient.cs:317-343; pv/pun/…/PhotonVoiceView.cs:72-80; pv/unity/…/VoiceConnection.cs:172-185, :285-316 |
| 6 | Joiner joins the voice room (`<room>_voice_`) | VoiceFollowClient follows the PUN room and retries every 5 s, then 30 s | SELF-HEALING | pv/unity/Photon.Voice/VoiceFollowClient.cs:77-139; PunVoiceClient.cs:345-352 |
| 7 | Avatar ⇄ voice link | `UpdateMyPlayerVoiceChat(int)` on the avatar view, **AllBuffered**, sent once per avatar when gameState ≥ Main. Receiver: `OwnerOnlyRPC` (avatar), then `VoiceChatFetch` checks that the voice view owner equals the sender and retries every frame from `PlayerAvatar.Update` until the view exists. On link: `ToggleMixer(false)` unless MenuLevel | CACHE (this level; the avatar is non-persistent and wiped at ChangeLevel, then every new avatar sends it again) | acs/PlayerAvatar.cs:609-666, :822-846 |
| 8 | Owner's mic volume and mute flag | `MicrophoneVolumeSettingRPC(int)` / `ToggleMuteRPC(bool)` on the persistent voice view, `RemoveBufferedRPCs` then OthersBuffered, so only the latest is cached. A remote copy starts at `microphoneVolumeSetting = -1`, which makes it silent until this arrives. It is cached right after the Voice 202, so it lands first | CACHE (persistent) | acs/PlayerVoiceChat.cs:353-355, :1206-1211, :1250-1258, :1713-1731; pun/PhotonNetwork.cs:3338-3360 |
| 9 | Spatialisation | Not networked. On every machine the avatar lerps `voiceChat.transform` to its PlayerVisionTarget (alive, Main). `spatialBlend` = 1 unless in the lobby mixer or `SpatialDisable`. Accuracy depends on the avatar position stream (W15 `ResetPhotonViewsOnSerialize` covers still players) | SERIALIZATION + MOD (W15) | acs/PlayerAvatar.cs:826-837; acs/PlayerVoiceChat.cs:1425-1433 |
| 10 | Proximity voice targeting (new in this build) | The owner sets `Recorder.TargetPlayers` every 0.2 s. It adds every dead or disabled player and the master, and adds a living player when one of these is within 45/60 m (+ margin): avatar, vision, voice object, override position, or the streamed camera. **Fail-open** cases: a room player has no avatar in PlayerList, the voice-room ↔ PUN actor map (`punActorNumber`) is incomplete, the camera state is missing or older than 1 s, the gameState is not Main, the owner is in the lobby mixer, or a camera transition is running. Changing the target list sends VoiceInfo + config frame to every new target | SELF-HEALING | acs/PlayerVoiceChat.cs:740-953, :1036-1090; pv/pun/…/PunVoiceClient.cs:126-204, :254-304; pv/api/Photon.Voice/LocalVoice.cs:152-180, :303-313 |
| 11 | Data the targeting uses: `clientCameraPosition/ViewPosition/VisibilityDistance`, `clientVoicePing` | `PlayerLocalCamera.OnPhotonSerializeView`, continuous | SERIALIZATION | acs/PlayerLocalCamera.cs:309-330, :450-500; acs/SemiFunc.cs:3050-3087 |
| 12 | Interest groups | Voice uses neither PUN interest groups nor `Recorder.InterestGroup`, only TargetPlayers. (PUN groups belong to PhysGrabObject / PhotonTransformView, a different job) | n/a | grep InterestGroup in acs: PhysGrabObject.cs only |
| 13 | Per-player volume (ESC menu slider) | Local `voiceGain`, keyed by steamID, applied only when the slider is opened. Same for every player, not specific to late joins. Carries over level changes because Voice persists | n/a (local) | acs/MenuSliderPlayerMicGain.cs:43-61 |
| 14 | Talking indicator | `IsTalkingRPC(bool)` Others on change, not buffered. Flips again within about 0.5 s of silence | SELF-HEALING | acs/PlayerVoiceChat.cs:1506-1514, :1700-1710 |
| 15 | Dead and spectating mixer | `PlayerDeathDone` → `voiceChat.ToggleMixer(_lobby:true)` (spectate group, non-spatial, pos 1000³). Owner: `volumeOn` snapshot, so the dead hear the dead. Revive → `ToggleMixer(false)`. For the joiner the mod replays `PlayerDeathRPC` (PlayerStateStep E-P1), and that runs PlayerDeathDone on the joiner. The link (cache, InScene) comes before the replay (Generated), so `voiceChatFetched` is already true | MOD | acs/PlayerAvatar.cs:1603-1644, :1788-1791; src/Host/Steps/Players/PlayerStateStep.cs:38-56 |
| 16 | Joiner rejoining dead (E6) | `RejoinDeath` at Joined: the joiner's own PlayerDeathDone puts it on spectate. Others already have the joiner's link: the link RPC reached the server before the host reacted to it | MOD | src/Host/Spawn/RejoinDeath.cs:78-82 |
| 17 | Talking through the death head | Head `SpectatedSetRPC(bool)` All, not buffered. The receiver checks `OwnerOnlyRPC` against the **avatar** view. When `isDisabled`: `OverridePositionActivate(head)` + `ToggleMixer(!active, distorted)`. Head Update keeps `OverridePosition(head)` while spectated. The mod sends it with the avatar view lent, 1.5 s after the death replay | MOD (DeathHeadStep) | acs/PlayerDeathHead.cs:840-860, :1467, :1477-1483, :1543-1552; src/Host/Steps/Players/DeathHeadStep.cs:96-154 |
| 18 | Walkie pairing (`otherWalkie`) | `LinkWalkiesRPC` replay | MOD (WorldWalkieStep) | src/Host/Steps/World/ShopTruckSteps.cs:93-140 |
| 19 | Walkie "player inside" (`inThisWalkie`): voice moves to the far walkie, distortion, pitch | `UpdateInThisWalkiePlayerRPC(int)` All, not buffered | **GAP** (see G1) | acs/ItemWalkieTalkie.cs:211-241, :488-493, :565-577 |
| 20 | Voice effects driven by other state (teethbot, crystal ball, time glass, energy crystal, tranq gun, slow mouth, ceiling eye, music instrument) | Local overrides each frame from grab or enemy state, so they follow those syncs | TRANSIENT / derived | acs/ValuableTeethBot.cs:39-46 etc. |
| 21 | TTS chat voice | `TTSprefab` instantiated locally per Voice; messages are live RPCs | TRANSIENT | acs/PlayerVoiceChat.cs:1227-1243 |
| 22 | Lobby menu | Vanilla join. Everyone in the lobby mixer (`MenuLevel` skips `ToggleMixer(false)`). The mod only publishes a tag there | vanilla | acs/PlayerAvatar.cs:660-663; DESIGN.md Scenes |
| 23 | Outro | `GameDirector.gameStateOutro` puts every voice in the lobby mixer. New avatars in the next level relink and send `ToggleMixer(false)` | vanilla, per level | acs/GameDirector.cs:247-256 |
| 24 | Joiner while loading | Its Voice starts in the lobby mixer with the `volumeOn` snapshot, so it hears every not-yet-linked remote voice non-spatially until its own link at Main. Its own recorder sends to everyone while not in Main | TRANSIENT | acs/PlayerVoiceChat.cs:476-493, :776-793, :1645-1697 |

### After the next level change (joiner now a regular)
Voice objects persist (DontDestroyOnLoad, persistent cache). Every player's new avatar sends `UpdateMyPlayerVoiceChat` AllBuffered again. That is live for the joiner, and cached after the host's wipe for later joiners. While loading, `voiceChat.playerAvatar` is null, so targeting fails open. Nothing in the mod touches voice at ChangeLevel except the `{9:false}` wipe, which skips voice. **OK.**

## 2. GAPs

### G1: Walkie-talkie "player inside" (`ItemWalkieTalkie.inThisWalkie`): MEDIUM
- **State:** which player is "inside" walkie A, which projects their camera and voice through it. Set only by `UpdateInThisWalkiePlayerRPC(int photonViewID)`, sent `RpcTarget.All`, not buffered, only on change (acs/ItemWalkieTalkie.cs:212-221, send :223-241).
- **Joiner symptom:** while someone is using a walkie pair, the joiner hears that player at their body, near walkie B, instead of out of walkie A. There is no walkie distortion or pitch (:488-493, :565-577), no name text, no eye lines or pupil override (:552-557), and no talk-top animation. It fixes itself only when the player leaves and re-enters.
- **Host-side vanilla fix: yes.** `Net.Rpc(walkie.photonView, "UpdateInThisWalkiePlayerRPC", e.Player, w.inThisWalkie.photonView.ViewID)` for every walkie with `someoneInThisWalkie && inThisWalkie != null`.
  - Signature: `private void UpdateInThisWalkiePlayerRPC(int photonViewID, PhotonMessageInfo)`. Pass an int, as the game does (:233-240).
  - Guard: `SemiFunc.MasterOnlyRPC(_info)`, which the host passes.
  - Side effects on the receiver: only sets `previouslyInthisWalkie`, `inThisWalkie`, `someoneInThisWalkie` and `text.text`. No sounds.
  - Order: after `WorldWalkieStep` (Generated 600), so `otherWalkie` is linked. The avatar must resolve through `SemiFunc.PlayerAvatarGetFromPhotonID`, which holds at Generated.
  - The host clears it with an All send when it ends (:313-345), so no stale "inside" remains.
- **Checked src:** `grep -rn "inThisWalkie\|UpdateInThisWalkie" src` finds nothing. `ItemToggleReplay` covers only the walkie's ItemToggle (src/Host/Steps/Objects/ItemToggleReplay.cs:13,24). `WorldWalkieStep` covers only `LinkWalkiesRPC`.

### G2: Voice of a dead player whose death the mod did not replay: MEDIUM
- **State:** remote player X is dead (`deadSet`/`isDisabled`, voice on the spectate mixer). `PlayerStateStep.Death` deliberately skips the replay when `!PlayerLinks.HeadLinked(X)` (src/Host/Steps/Players/PlayerStateStep.cs:45-49). DeathHeadStep then also skips X (:131,:143).
- **Joiner symptom:**
  - On the joiner, X's avatar is "alive" at its stale or origin position. `VoiceChatFetch` put X's voice on the **normal, spatial** mixer (acs/PlayerAvatar.cs:660-663) and keeps it at the ghost (:826-837).
  - X's own recorder is in the lobby mixer, so it sends to everyone (acs/PlayerVoiceChat.cs:780-793). An **alive joiner near the ghost hears the dead player talking.**
  - A dead or spectating joiner does not hear X on the spectate group.
  - Death-head talking from X is never heard: `SpectatedSetRPCLogic` needs `isDisabled` (acs/PlayerDeathHead.cs:1543-1552).
- **Host-side vanilla fix:** none without the death replay. Every vanilla path to `ToggleMixer(true)` is `PlayerDeathDone` (acs/PlayerAvatar.cs:1603-1609), the outro (acs/GameDirector.cs:247-256), or `SpectatedSetRPC(false)`, which needs `isDisabled`. The real fix is upstream: make the head link provable so E-P1 can replay. Otherwise it needs a **modded-joiner client fix**: a ModChannel "dead actors" list, after which the client calls `voiceChat.ToggleMixer(true)` and moves the voice to 1000³ for those avatars. This is a voice facet of the E-P1 ghost limitation, so it is rare.
- **Checked src:** PlayerStateStep.cs:38-56, DeathHeadStep.cs:130-154, PlayerLinks.cs:67-75. No voice handling in src/Client (`grep voiceChat|PlayerVoiceChat src/Client` finds nothing).

### G3: Ownership-lend window can drop a live `UpdateMyPlayerVoiceChat`: LOW (race)
- **State:**
  - `DeathHeadCosmeticsStep` (Generated 160, **every** non-host avatar) and DeathHeadStep lend the avatar view to the host on joiner J. They do this with `OwnershipUpdate` → RPC → `OwnershipUpdate` (src/Host/Steps/Players/PlayerLinks.cs:95-118).
  - Suppose another player's live `UpdateMyPlayerVoiceChat` reaches J inside that window, for example a second simultaneous joiner reaching Main with `OneJoinerAtATime` off. Then `OwnerOnlyRPC` rejects it (acs/PlayerAvatar.cs:612). An unfetched `VoiceChatFetch` running in the window also clears the pending id (:634-638).
  - The RPC is sent once per avatar per level (:839-846), so J never links that player's voice this level.
- **Joiner symptom:** J cannot hear that player at all until the next level. The voice stays in the lobby mixer with `volumeOff`.
- **Fix:** host-side. Skip the lend for avatars whose owner is still `JoinTracker.IsPending`, or for avatars whose voice link the host has not yet seen (`!a.voiceChatFetched` on the host). In practice all three host messages land in one packet, so the window is tiny.

## 3. Verified non-gaps worth recording
- The ordering of the cached Voice 202 relative to its buffered RPCs and to the avatar link is correct. Voice 202s are older, so `PhotonView.Find` succeeds inside the link RPC, and Update retries it anyway.
- A player who leaves takes their cached Voice with them: CleanupCacheOnLeave is the default, and the game never sets RoomOptions for it. The `RunManager.voiceChats` duplicate check is per Owner, so a rejoin (new actor) does not collide.
- A joiner who reaches the voice room late gets VoiceInfo through the `LocalVoice.TargetPlayers` setter (sends to added targets) or `onPlayerJoin`, both within the next 0.2 s targeting tick (`VoiceActorMappingRevision` bump).
- Per-player volume, TTS and the lobby menu behave as in vanilla. Nothing about them is specific to late joins.

## Counts (rough)
cache 5 · serialization 3 · mod 7 · self-healing 5 · transient 4 · gap 3 (1 medium host-fixable, 1 medium client or upstream, 1 low race)
