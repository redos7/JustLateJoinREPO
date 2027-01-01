# JustLateJoin for R.E.P.O.: design

Host-only by default: vanilla clients can join a modded host from the truck, the shop or a level in progress. The optional client fixes (`[ClientFix]`) only make joining smoother for a joiner who also runs the mod.

The source of truth for *what* to fix is the issue checklist, `notes/checklist.md` in the scratchpad. The IDs below (G1, S0b, P6, W1, ...) refer to it.

## Scenes

| Scene | Policy |
|---|---|
| Lobby menu | Vanilla already supports joining; we only publish the passive server-list room tag (`jlj`) so modded joiners know a "game closed" here is worth retrying. The room must be closed through the persistent path (G2). Exception: a host who took over a server-list lobby after joining it through Steam gets `connectRandom` set (`GateController.Tick`), because vanilla's own lobby-menu code lists the room only then; not while SharePermissions restricts who can join. |
| Truck (`RunIsLobby`), Shop, Level | Joinable once the host is generated and in `Main`, plus `ReopenDelaySeconds` (D1). Each can be turned off in config. |
| Generation, level-change transition, Reload, arena, game over, outro, all dead, all extracted | Closed. Barrier relaxers handle the race where a join lands during an async close. |
| Main menu, tutorial, splash, recording | No room exists, so nothing to do. |

## Joiner lifecycle (host)

The joiner lifecycle lives in `JoinTracker` (`src/Core/JoinTracker.cs`). An entry exists from `OnPlayerEnteredRoom` (outside the lobby menu) until the joiner reaches `Joined` or leaves.

Phases come from the joiner's own vanilla messages:

1. `Entered`
2. `InScene` (`NetworkManager.PlayerSpawnedRPC`)
3. `ModulesReady`
4. `Generated` (first own `PlayerHealth.UpdateHealthRPC`, or `LevelGenerator.PlayerSpawnedRPC`)
5. `Joined` (`UpdateMyPlayerVoiceChat`)

Each phase has a timeout. When one expires, the entry is marked `Excluded`, and optionally the joiner is kicked. One exception: if a timed-out joiner holds the host's level start and never sent `ModulesReady` in that level, it is kicked even with `Exclude`. Every client's generation waits for that message, and nobody else can send it.

Generated and Joined stage keys include `JoinEntry.Attempt`. A second `NetworkManager.PlayerSpawnedRPC` in the same level (a stale signal from the joiner's previous scene) bumps it, so the real catch-up still runs.

### Patches that split vanilla sends (host only, exactly vanilla when nobody is held back)

- `ExtractionPoint.StateSet` (transpiler, item 8): pending joiners get no live `StateSetRPC`; World.Extraction (220) replays in order.
- `ClownTrap.TouchNose` (item 11): pending joiners get no touches; Generated 772 replays exactly the touches the host applied.
- `BreakableFloor.StateSet` (item 17): joiners still before Generated get no floor states; World.Gimmicks (630) replays them.
- `PhotonNetwork.SendSerializeViewBatch` (`[LatePatch]`, item 9): during a fog tour only, the host avatar's entry is withheld from the touring joiner.
- `RunManager.ChangeLevel` postfix (item 1): one buffered `ReceiveSyncData` (run stats and purchases) per level, so cached level objects read correct stats.

### Arena and truck (audit [1][3][6], `Advanced.IgnorePendingInArenaAndTruck`)

`ArenaPending` and `TruckPending` stop a joiner that cannot play from holding the arena crown, the race result, the all-dead check or the truck's departure. A lone real player is only awarded the crown over an `Excluded` joiner, never over one that is merely loading.

The arena race hands its vehicles out once, 0.2 s after the host is Generated. An avatar that arrives later never gets one, so it is not in the race (`ArenaRaceLate`): it is left out of the start check and of the alive count, also once it has Joined, and once it is Joined it spectates, from the first alive check of the running race on (`PlayerAliveCheck` runs only in `RaceActive`). Without that the race could pick it as the winner, and the crown sequence, which needs a vehicle, would never end.

### Diagnostics (`JoinDiagnostics`)

`Cfg.JoinDiagnostics` switches the output only: the join record lines, notices, the record file and `LoadTracker` (a one-off `JoinDiagnostics.Note`, such as the voice server or a spawn-gate line, still goes to the log). The records themselves, `Stalled` (which the gate and the blocker kick use) and `ServerHistory` (which `ServerReroll` uses) are always kept.

Every join, including in the lobby menu, gets a record: events received from the joiner, first and last event, time in room, scene and gate state, room-cache tally. A one-line summary is logged when the player leaves. A player whose last event is 5 s old when they leave is tagged `connection lost, silent for Xs`. The "7 second" drops are joiners whose link to the room's Photon game server died before their client processed its own join: they never send even the automatic nickname property, and the transport gives up after about 7 s (the game sets `SentCountAllowance = 9`). Nothing the host sends changes that. If three joiners in a row leave within 15 s having sent nothing, or three of the last ten enters (by at least two players) lost the connection that way, the host gets a warning and a notice to recreate the lobby: in game as mission text, in the lobby menu as a pop-up. Each room logs its Photon region, server address and protocol once. `ServerHistory` keeps enters and drops-at-join per game-server /24 subnet in `BepInEx/JustLateJoin/servers.txt` (30 days); a new lobby the host creates on a subnet with at least 5 drops and a 10 % drop rate gets the notice at once (field records: every such drop was on one subnet). `ServerReroll` (`src/Host/Gate/ServerReroll.cs`, `Cfg.AvoidBadServers`, `Cfg.AvoidServers`) goes one step earlier for a public lobby: the master's answer to `CreateGame` names the game server before the client connects to it, so for a server with a bad record or a listed prefix the host sends the create again (server-generated room names only, at most 5 times) instead of following the offer. Voice chat is a second Photon client in its own room (`<room>_voice_`, JoinOrCreate by every client), so its game server is picked separately, by the voice master, when the host joins it first. `VoiceServerWatch` (`src/Host/Gate/VoiceServer.cs`) logs that server per room and counts, per /24 subnet in `BepInEx/JustLateJoin/voice-servers.txt`, players who entered and players whose voice client (`punActorNumber` player property) never showed up in the voice room within 45 s. `VoiceServerReroll` does not follow a voice offer for an avoided server while the host is alone in the room: the room name is fixed, so instead of resending at once it parks the voice client on the master and lets `VoiceFollowClient`'s own retry ask again 8 s later (at most 3 times), so the master's reservation for that name can expire.

Spawn diagnostics (`PlayerSpawnGate.cs`, `JoinDiagnostics.Note`): one line per `PlayerSpawn()` run while someone joins, when it kept anyone in place, or when it is not the level's first run (who was spawned, how many were kept in place, caller), a line for any `PlayerAvatar.Spawn` of an already-spawned player outside `PlayerSpawn()` (with the caller), and `SpawnRpcWatch` for any `SpawnRPC` that moves an already-spawned avatar more than 3 m (host: every avatar; client: only its own). Logging only.

### A loading player's position (`SpawnHold`, `Spawn.HoldSpawnPosition`)

The host spawns a late avatar as soon as it appears. The joiner runs that `SpawnRPC` only after its room cache, up to several seconds later, and until then streams the spot its player object has before any spawn, (0, 0, 2). Every screen therefore drew the avatar at the spawn point, then at that spot, then at the spawn point again; RepoBridge's `SpawnBoundary` re-spawned it every 0.75 s on top of that.

- Machines with the mod (`SpawnHoldStream`): until the stream first reports the spawn point (within 1.5 m), its positions are ignored and the avatar stays at `spawnPosition`. The hold also ends as soon as the player plays, moves, tumbles or dies. Only avatars in `LoadingPlayers.IsLoading` are held.
- Clients without the mod draw the stream as it is. The host sends them the first `SpawnRPC` only when the hold ends (`SendFirstSpawn`); the joiner and modded players get it at once. They see one move.
- A `PlayerAvatar.Spawn` that puts a loading player within 1 m of where they already are is dropped (`IsNoOpRespawn`, in `SpawnGate`). A re-spawn to any other place works, and the avatar is then held there.

### Loading status by the name (`LoadingStatusTag`, `Client.LoadingStatus`)

A dark plate (`StatusPlate`) above `WorldSpaceUIPlayerName`'s text, drawn on this machine only. Above and not below: the name floats 0.35 m over the head, so a plate below it would cover the face. Two rows with a bar of three steps between them, the current step pulsing: the stage and the time since they entered the room, then what they are doing and their ping (`PlayerAvatar.playerPing`, which every client streams). The game shows names at 50 % opacity, which is too faint for small text over snow, so the plate goes to full strength when the name does. STUCK is red and keeps the steps that were done. It shows and fades with the name itself.

Until the player is fully in (loading, JOINING VOICE, CONNECTED; `StatusPlate.KeepsName`), the name shows without looking at them: the tag's own `showTimer` is kept running, under the conditions `PlayerNameChecker` has for showing names at all (in Main, map closed, names on), so the game still fades it and still hides it while spectating. The game sizes a name as 20 minus the distance, which is negative from 20 m on, so a kept name is never smaller than one 10 m away, until it has faded out.

The words are in `StatusWords`: Russian when `SemiFunc.LocaleGetCode()` is ru, else English. The name font (Teko) has the game's Oswald Cyrillic font as a fallback, with all capitals. That font asset states a capital height of 0, so the plate places its text by the baseline (`BaselineLeft`), not by the capitals (`CaplineLeft`). `StatusPlate` compares the language like any other word on the plate, so a change in the settings shows at once.

The stage comes from `LoadingPlayers.Stage` and the second row from `LoadingPlayers.Info`: on the host from `JoinTracker` (phase, `AwaitingHostGenerated`, `HostHold.Holding` = CATCHING UP) and `JoinDiagnostics.PaceOf` (NO SIGNAL from 5 s without an event, GAME VERY SLOW under 2 events a second; the same judgement as `Stalled`), on other modded machines from who entered during this level, `LevelGenerator.ModulesReadyPlayerList` and `levelAnimationCompleted`. Those machines cannot see a stalled game or a timeout.

The player is playing once their voice link arrives (`Stage`) or once they were seen walking (`ShownStage`: `isMoving` is only ever true in Main), because the link can come late or never. That second sign is for the plate only: `SpawnHold` and the host's catch-up still go by `Stage` and `JoinTracker`. Being in the voice chat, or speaking, does not end the loading: the voice object exists as soon as the joiner's scene is up, so both also happen behind the loading screen.

When the player starts playing, the plate goes on to their voice chat (`VoiceStage`): CONNECTED until it was in view for 5 s (at most 60 s after they connected), JOINING VOICE while they are not in it, and NO VOICE from 15 s on, for as long as that lasts. "In it" means that their microphone's stream is linked to their voice object here (`Speaker.IsLinked`), or that their voice client is in the voice room (`VoiceServerWatch.InVoice`, by the `punActorNumber` property that every client sets there), so it works for vanilla joiners and on every machine with the mod. `UpdateMyPlayerVoiceChat` does not say it: that goes over the normal room, also when the voice server cannot be reached. If this machine is not in the voice room itself, it cannot tell, and the plate just fades out with the whole bar lit.

It uses only assemblies that the csproj already lists, because the GitHub build has no others.

### Head and tumble links

Since the 2026-11-05 game build, `PlayerDeathHead`/`PlayerTumble.SetupRPC` take the avatar's view id (int), not its steamID. `PlayerLinks` records the view id the host sent at `SetupDone` and `HeadLinked`/`TumbleLinked` compare against it. The SetupRPC steamID wait (`SetupSteamIdWait.cs`) and the head-link repair (`TryRepairHead`) are gone: the link no longer depends on the id.

### Late-joiner voice mixer (vanilla joiners)

A player S who joined during the level has their Voice 202 and their `UpdateMyPlayerVoiceChat` link close together in the room cache. A later joiner J can process both in one PUN dispatch, so the link runs before the Voice's `Start`, and `Start` then puts S on the spectate mixer for good (`PlayerVoiceChat.cs:492`, `VoiceChatFetch` never re-runs). Modded joiners fix it locally (`VoiceLinkedBeforeStart`). For vanilla joiners the host (`VoiceMixerRepair.cs`) records which remote voices ran `Awake` in the current level, then sends J a targeted `ReviveRPC(false)` + `SpawnRPC(current pose)` for each such living player whose head is linked:
- `Players.VoiceMixerRepairHeld` (Generated/9000) runs behind the held loading screen once `HostHold.Proven(e)`: J's own loading animation finished, so its whole cache was dispatched (budget 0 after `GenerateDoneApply`) and every Voice `Start` ran.
- `Players.VoiceMixerRepairJoined` (Joined/200) is the fallback for a joiner that was not held, and for the truck. It waits up to 2.5 s for the player to stop tumbling or riding.
- If the host sees that player die within 3 s of a repair, it re-sends the `PlayerDeathRPC` to J, because the owner's death can reach J before the host's revive.
- Cosmetic cost on J's copy: a green tint for about 0.4 s, and a crawl pose and crouch collider until the owner's next changed stream packet. Not covered: a copy whose head is not linked, the arena, and anything after host migration.



`ModChannel` (`src/Core/ModChannel.cs`) carries host-to-joiner data that no vanilla RPC can. Kinds: explored rooms, prop switches, dead voices, gimmick states, wrecked vehicles. In the other direction, a modded joiner sends the master one hello (kind 64); the host sets `JoinEntry.Modded` and skips the fog tour for it (it gets the rooms over this channel). It is one raw event, code 197, with a magic tag. Vanilla clients have no handler for it and ignore it. A modded client only accepts it from the master.

- `JoinTracker.IsPending(Player|PlayerAvatar)`: the joiner has an entry. Outcome checks (all-dead, arena crown/race, truck departure) use `Pending.CannotPlay` instead: pending **and** not provably in Main (not Generated, avatar still loading, or its loading flag only lent by the host / timed out without its own loading-done RPC). A pending joiner that is playing counts like anyone else.
- `JoinTracker.LoadingJoinerCount`: joiners not yet ModulesReady. The gate closes when it reaches `Cfg.MaxLoadingJoiners` (0 = no cap).
- `JoinTracker.AnyBlockingUnbuilt`: an unbuilt joiner that everyone already waits for (in the room for this level's `Generate`), that timed out, or whose build looks stalled (frozen or crawling per `JoinDiagnostics.Stalled`, or unbuilt 45 s after entering). The gate stays closed on it (item 6 B). A healthy builder does not close it: a new joiner's loading ends through the host's buffered `GenerateDone`; only its fog, grading and music setup wait for the builder's `ModulesReadyRPC` (`acs/LevelGenerator.cs:514-522`). A frozen or crawling builder that holds a later joiner's setup 120 s after entering counts as blocking for the blocker kick (field records: such builders still finished at 72, 74, 97 and 119 s).
- `LoadTracker` (log only): follows every remote player through every load (ChangeLevel or entering mid-level), from their own vanilla messages: `ReloadScene.PlayerReady`, `NetworkManager.PlayerSpawnedRPC`, `ModulesReadyRPC`, `LevelGenerator.PlayerSpawnedRPC` or their own loading-done RPC, and `UpdateMyPlayerVoiceChat` (sent only from Main). It writes `load status` lines for anyone not playing 20 s in, and one `load summary` per load.
- `JoinTracker.NewLevel`: a new level scene has started. Reset per-level state here. This fires on every machine.
- `JoinTracker.LateArrivalTime(actor, out t)`: when an actor arrived late in this level.
- `JoinTracker.HostSteady()`: the host is generated, in `Main`, and not restarting.

## Catch-up (host)

`CatchUpRunner` (`src/Core/CatchUp.cs`) runs every `ICatchUpStep` in the assembly. The runner finds the steps by reflection.

Each step has a `Stage`, which decides when it runs:
- `InScene`: right away.
- `Generated`: 1 s after that phase (at once when the phase was reached through the joiner's own loading-done RPC, a whole loading animation later).
- `Joined`: when the joiner has joined.

Steps run once per joiner per level, ordered by `Order`. The runner checks that the target is still valid before every message.

`Build(JoinEntry e)` is an iterator that yields one `Action` per network message. Inside each action, read live state and send with:
- `Net.Rpc(view|component, "Method", e.Player, args...)`
- `Net.RpcAsOwner(view, "Method", e.Player, args...)`, for receivers that check `OwnerOnlyRPC`

`Net.*` never broadcasts, except the deliberate vanilla-joiner helpers (`RpcBufferedOthers`, `TargetedFanout`; see "Vanilla joiners"). Check `e.SkipModuleReplay` before replaying modules.

### Order of steps

| Stage | Order | Step |
|---|---|---|
| InScene | 0–99 | UpdateLevelRPC (S0c) |
| InScene | 100–199 | Stats (E1); 150 tumble launch refresh (item 21) |
| InScene | 200–299 | Steam lobby (G6) |
| InScene | 300–399 | Modules (W1) |
| InScene | 445 | Prop-switch ghosts: targeted 202 of taken valuables, then W3 waits 0.5 s (item 18, `Vanilla.PropSwitchGhost`) |
| InScene | 450 | Volumes (W3) |
| InScene | 460 | Wrecked vehicle rebuild: targeted 204 + 202 (item 12, `Vanilla.VehicleRebuild`) |
| InScene | 500 | Child destroys (W4) |
| InScene | 850 | Joiner's own health, early (item 4) |
| InScene | 890 | Prop-switch ghosts removed (204) if the joiner's `VolumesAndSwitchReadyRPC` has not removed them yet (item 18) |
| InScene | 900 | Loading-animation release (P6); the host avatar's flag is owned by `HostHold` when work is registered |
| Generated | 50 | NavMesh (W2, after the joiner is out of Load: audit [11]) |
| Generated | 90 | The joiner's own max health and health (audit [6]/[9]) |
| Generated | 100–199 | Players (§4), held objects, death heads and their cosmetics |
| Generated | 200 | Round |
| Generated | 201–207 | Plain snapshots, before any step that waits: valuable values and discovery, despawned enemies, item values, batteries, item states, doors |
| Generated | 210–220 | Haul list, extraction points (220 waits for the hold proof and for an extraction in flight) |
| Generated | 600 | Shop and truck. The truck screen gets the host's current text (`MessageSendCustomRPC`), not just an empty initialised screen |
| Generated | 625 | Walkie-talkie occupants (voice) |
| Generated | 700–735 | Sticky states (§11), Birthday Boy balloons |
| Generated | 740–745 | Enemy registration with existing players, enemy sub-states |
| Generated | 351 | Popped blender pre-roll behind the hold (item 13) |
| Generated | 605 | Charging-station bar (item 1) |
| Generated | 772 | Clown catch-up replays (item 11) |
| Generated | 845 | Fog tour of the host avatar behind the hold (item 9) |
| Generated | 9000 | Rejoiner grab upgrades (item 15) |
| Generated | 10000 | `Hold.StageEnd`: lets `HostHold` release |
| Generated | 750–769 | Valuable and item states (blender, zero-grav, vehicles, box messages) |
| Generated | 770–780 | Traps, clowns, shop props, level gimmicks |
| Generated | 790 | Sticky sequences |
| Generated | 800 | Vanilla snapshots (W19) |
| Generated | 850 | Explored map rooms (W16, modded joiners only, through `ModChannel`) |
| Generated | 860 | Prop-switch decor (W3, exact for modded joiners, through `ModChannel`) |
| Generated | 999 | `ResetPhotonViewsOnSerialize` (W15) |
| Generated | 10000 | `HostHold` stage end (every step had its chance to `Acquire`) |
| Joined | 100 | Keep a player who died this level dead on rejoin (E6, `Spawn.RejoinKeepsDeath`) |

## Vanilla joiners (host-only)

The plan is `docs/vanilla-sync-research.md`. It gives a joiner without the mod what `src/Client/*` and `ModChannel` give a modded one, using only what Photon carries. Every fix has its own switch in the `Vanilla` config section (`Cfg.StatsCache`, `Cfg.FogTour`, ...).

**`HostHold`** (`src/Host/Barriers/HostHold.cs`, S2) keeps a vanilla joiner behind its loading screen while catch-up runs that would look odd in plain sight. In a level, shop or arena the joiner leaves loading only once every avatar has `levelAnimationCompleted`. For a joiner that entered after the host's own animation (`JoinEntry.HostFlagAtEntry`), the host avatar's flag comes only from `LoadingReleaseStep`. That step asks `HostHold.TryTake(e)`, and HostHold then sends it later under the same `P6:{level}:{viewID}` Once key.
- Features register `HostHold.Interest(name, e => mayHaveWork)` from their step's constructor. When no interest answers true, or `Cfg.HoldLoadingScreen` is off, P6 goes out exactly as before.
- A Generated step calls `Acquire(e, what)`, which returns a token (null = not held). It waits while `ProofPending(e)`, works only if `Proven(e)` (the joiner's own `LoadingLevelAnimationCompletedRPC` arrived, so the animated screen is really up; with `skipLoadingUI` it never is), then calls `Done(token, settleSeconds)`.
- `Tick` (from `JoinTracker.Update`) releases once the Generated stage has ended (`Hold.StageEnd`, Order 10000), every token is done and settled, and 1 s has passed since the last death replay. It always releases at `GeneratedAt + Cfg.HoldMaxSeconds`: the joiner's "Press Back to exit" prompt appears about 15 s after Generated. It releases at once on exclude, a new `Attempt`, Joined, the host leaving Main, or a restart. It drops the hold on leave or level change.
- `Holding(e)` is true while the host avatar's P6 is still held. The loading watchdog skips a held joiner.

**Join tracker additions**
- Loading watchdog (`Cfg.LoadingWatchdog`, item 5) is for a joiner still pending 6 s after its own loading animation, or 20 s after Generated without one. A joiner whose screen HostHold held gets the same 6 s again after the release (`JoinEntry.WatchdogHeldAt`). In Main it re-sends P6 for every avatar the host has flagged, at most 2 rounds, 10 s apart. The host avatar gets a plain RPC; other avatars get it through a lend, only if they are `LendSafe` and not pending. It reads and spends no Once key.
- Build release (`JoinTracker.ReleaseStuckBuild`, same switch): best effort for a joiner that stays in InScene although its game runs. 12 s after `ModulesStep` finished it gets `AllPlayerSpawnedRPC` again, at 16 s `ModuleAmountRPC(0)`. Those end the only two open waits before `ModulesReadyRPC` (`acs/LevelGenerator.cs:456`, `:501`). The 0 is ordered behind every connection RPC sent before it, so a slow joiner is not let in early. Module connections are never re-sent.
- Take-over (`JoinTracker.AdoptLoading`): vanilla ends the session on a master switch, but SharePermissions hands the host role over and then reloads the scene. The new host has no entries, so its first `RestartScene` call creates one for every player whose voice link it has not seen; otherwise `RestartScene` waits for their outro forever. From there the normal carried-over path applies.
- Blocker kick (`Cfg.KickBlockingJoiner`, item 6 A, audit [2][4][5]): a joiner that keeps the other clients' level setup (`ModulesReadyPlayerList`) from finishing. A carried-over or before-Generated joiner whose scene never came up in this level is kicked 40-45 s into the level (the waiters are not on a loading screen: the host's `GenerateDone` starts them, and only fog, grading and music wait at `LevelGenerator.cs:514`); one whose scene is up (still building) or that only holds fog/music is kicked only after a phase timeout (`Excluded`), or 120 s after entering while it is frozen or crawling and a later joiner waits for it, plus `BlockingGraceSeconds` (0-12, default 8). The ChangeLevel kick needs a timeout in the current level (`ExcludedLevel`).

**Grab guards** (`src/Host/Spawn/GrabAreaGuard.cs`): on the master, before `PhysGrabObjectGrabArea.Update` and `StaticGrabObject.Update`, removes grabbers that are destroyed (their player left) from the object's `playerGrabbing`. `StaticGrabObject` only prunes that list while the local player's `grabbed` flag is set, and the master otherwise throws every frame for the rest of the level (and `PlayerHealthGrab` keeps healing from the departed player).

**Ghost repair** (`src/Host/Cache/GhostRepair.cs`, `Cfg.GhostRepair`, `[LatePatch]`): a safety net behind the cache hygiene. The host records every view destroyed while its level is steady (not avatars), cleared on `NewLevel`. When a remote client sends an RPC for such a view at least 3 s after the destroy, and the id is still free, the host sends that client a targeted, uncached raw 204 for it, once per player and view per level. The receiver removes the object locally only (`RemoveInstantiatedGO(localOnly: true)`). It only catches ghosts the client uses (an RPC on them); idea taken from LateJoinPlus. With `Cfg.QuietLateRpcs` the same prefix returns false for any RPC on such a recorded, still-free id (ExecuteRpc would only log "this PhotonView does not exist"), counts it, and logs one summary line on `NewLevel`.

**Hotbar guard** (`src/Host/Spawn/HotbarGuard.cs`, `Cfg.HotbarGuard`): concerns a joiner without the mod in the level it joined into from the menu (`JoinTracker.ArrivedFromMenu`). Such a client registers its hotbar slots only if the cached `UpdateLevelRPC` is dispatched within its first two frames (`InventorySpot.LateStart`), which it can lose in a busy room; an equip into an unregistered slot hides the item until the next level, and no RPC re-runs the registration. The host answers its equips as in vanilla until it has proof either way from what the joiner itself sends: an `RPC_StartUnequip` for its own item, or a forced `RPC_CompleteUnequip` (death drop), only comes from registered, occupied slots (slots work: vanilla from then on); an equip request into a slot where the host has had another of its items Equipped for over a second only comes from an unregistered slot (a registered one sends an unequip). On that proof the host sends `RPC_StartUnequip` to the joiner for every item it has stored (its own game puts them back in its hands through the normal unequip) and answers no more of its equip requests in that level. Modded joiners (`ModChannel.ModdedActors`) and joiners carried over from the previous level are not affected.

**Level-change details**
- The gate also closes while the truck screen is locked for departure (`LockedStartingTruck`, `LockedDestroySlackers`): in the truck and the shop nothing else closes the room before `ChangeLevel`.
- `LevelCacheWipe.OldSceneEnding`: between the wipe and the scene switch (the outro), every non-persistent instantiate the host sends is removed from the cache again at once, so it cannot reappear as a ghost object for the next level's late joiners.
- `StaleAvatarCacheClean.Duplicate`: a joiner whose old-scene avatar reached the host only after the level change ends up with its real avatar destroyed on every machine (vanilla `PlayerAvatar.Awake`); that joiner is kicked, since only a rejoin recovers.
- `JoinTracker.HostPlaying`: `gameState.Death` (the host player dying) counts as Main for the gate, the hold and the watchdog.
- `HostHold.Deadline` counts from the joiner's SetStart: when the first Generated signal is the joiner's own loading-done RPC, the animation length (4.2 s) is taken off, and the Generated stage then starts without its 1 s delay.
- The InScene phase (building the level, no progress signal) gets `2 x GeneratedTimeoutSeconds`. Read the three phase timeouts through `Cfg.Timeout(...)`: 0 or less = no timeout.
- `LevelReload` (`src/Host/Cache/LevelReload.cs`): a mod (RepoBridge, SharePermissions) or debug command that calls `RunManager.RestartScene()` itself reloads the level without `ChangeLevel`, and vanilla then keeps the old copy in the room cache. The first `RestartScene` call of such a reload gets the gate close, the unbuilt-joiner kick, the load tracker and the cache wipe, then a buffered `UpdateLevelRPC` with the unchanged level (the wipe removed the cached one; without it a joiner builds nothing). The level-start stats follow on `RestartScene`'s next call, once the caller has run `OnSceneSwitch`. If the level was still being built, its generation is cancelled when the Reload scene starts loading, and the RPCs buffered on the `LevelGenerator` view (same id in every level) are removed. Not in a menu level, on a game over (vanilla clears the cache itself) or while leaving for another lobby.

**SharedUpgradesPlus late share** (`src/Host/Steps/Level/UpgradeTiming.cs`, `GrabUpgradeStep.cs`): its `LateSyncPlayer` coroutine is held until the joiner's level is built, however long that takes (`JoinTracker`'s timeouts deal with one that never gets there), because upgrades that arrive during the build count twice on the joiner. After Generated it also waits for the joiner's own loading-done message or Joined (at most 15 s), which shows that its `LateStart`s have read their levels. The method is found by name and its first two parameters (`PlayerAvatar`, steamID), as the rest differs per version (team snapshot up to 1.6, none in 1.7). The share starts by pushing the joiner's own levels, so `GrabUpgrades.SettleBeforePush` first hands a rejoiner the strength, throw and range levels E1 withheld; `GrabUpgradeStep` then has nothing left to add. If the avatar is gone before the share is done, the joiner is put back in SharedUpgradesPlus' queue for the next level.

**Net helpers (`src/Core/Net.cs`)**
- `RpcBufferedOthers(pv, method, args)` and `RemoveHostBuffered(viewId, method)`: buffered broadcast, and removal of the host's own cached copies.
- `TargetedFanout(pv, method, withhold, args)` replaces one host `RpcTarget.All`. It sends targeted to every remote player that `withhold` does not hold back, then runs the local half through `pv.RPC(method, LocalPlayer, args)`. It only works on views in group 0. It returns false only before anything was sent, and the caller then runs the original. After the first send it never falls back.

**Policy exceptions.** Each one is used only behind its own `Cfg.Vanilla` switch, so turning the switch off keeps the strict rules below.
1. Buffered broadcasts of existing RPCs through `Net.RpcBufferedOthers`. They must be idempotent for players already in the room. Key 9 makes the per-level wipe remove them.
2. Targeted raw events 202 (instantiate) and 204 (destroy) to one joiner, on existing views and prefabs, or (204 only, `GhostRepair`) on a view the host destroyed in this level that this client still sends RPCs for. They are never cached. Never send 207.
3. `[LatePatch]` patches on PUN internals (`PhotonNetwork.SendSerializeViewBatch`, `SendInstantiate`, `AllocateViewID`).
4. A targeted, uncached `ReviveRPC(false)` + `SpawnRPC(pose)` to one vanilla joiner for a player who is alive (`Cfg.VoiceMixerRepair`, `VoiceMixerRepair.cs`). It is the only vanilla path that moves a living voice back to the living mixer. Never buffered, never to the avatar's owner, only for living players whose voice woke up this level.

## Rules for every patch

- One patch class per target. Every class is applied separately in its own try/catch (`Plugin.PatchPass`), so a broken target only switches off that one fix.
- Anything that targets `Photon.Pun` types gets `[LatePatch]`. Client-side fixes get `[ClientFix]`.
- Host logic must first check `Net.IsHost`. Client fixes must be harmless on the host and in vanilla flow; gate them to the late-join case where possible.
- Defer to other mods through a static `bool Prepare()` that returns false. For example, enemy registration and the extraction guard both defer when `Compat.FixesPlus` is set.
- Acting prefixes read `__runOriginal`. Use `[HarmonyWrapSafe]` only on void postfixes. Never transpile `MenuPlayerListed.Update` or `MenuPageEsc.PlayerGainSlidersUpdate` (MorePlayerList). Never `return false` from `RunManager.ChangeLevel` (LostValuables).
- Never write `Room.IsOpen` directly; call `PhotonNetwork.SetRoomOpen` only on transitions. Never write `MaxPlayers`.
- Talk to vanilla clients only through existing `[PunRPC]` methods on existing views. No new RPC methods, and no custom events unless it is client-to-client between modded machines (event code < 200, magic tag).
- Private game members are directly accessible: `Assembly-CSharp` and `PhotonUnityNetworking` are publicized at compile time. Every RPC argument list must match this build's signature exactly (count and types, `PhotonMessageInfo` excluded). Mirror the game's own send site for that RPC: pass the same types it passes (for an enum parameter, the enum value, as the game does).
- Nothing may throw out of a patch into game code.

## Layout

| Path | Contents |
|---|---|
| `src/Core/` | Plugin infrastructure (owned by the integrator) |
| `src/Host/Gate/` | Joinability (G*) and the Steam lobby |
| `src/Host/Cache/` | Per-level cache wipe and destroy-cache hygiene (S0b, W4) |
| `src/Host/Barriers/` | Vanilla wait-for-everyone relaxers (R1–R4, P7) |
| `src/Host/Spawn/` | Avatar spawn and registration (P1–P4, P13, W10, X16) |
| `src/Host/Steps/` | Catch-up steps |
| `src/Client/` | Optional joiner-side fixes |
| `src/Shared/` | Local fixes for any machine running the mod, host or not (`SpeechSynthGuard`, `SpawnHold`, `LoadingStatusTag`, `StatusPlate`, `StatusWords`) |
