# JustLateJoin

Just a simple late join that works. Your friends can join you at any point in a run: in the truck, in the shop, or in a level that is already in progress. Everything is synced for them when they arrive, and every known late-join issue is patched.

Only the host needs the mod. Joiners can run the vanilla game. If a joiner also has the mod installed, a few client-side fixes make their join smoother.

## When can people join?

| Where the host is | Joinable? |
|---|---|
| Lobby menu | Yes. This is the vanilla game; the mod stays out of it. |
| Truck between levels | Yes (`AllowInTruck`) |
| Shop | Yes (`AllowInShop`) |
| Level in progress | Yes (`AllowInLevel`) |
| Level loading or level change | No. The game waits for every player here, so a joiner would stall everyone. The game reopens a few seconds after the new level is up. |
| Arena, game over, everyone dead, every extraction done | No |

Several players can load in at the same time (cap it with `MaxLoadingJoiners`). The game only closes while someone's load looks stuck, and reopens once they are through or gone. Your lobby type is respected: a public game shows up in the server list again, while friends-only and private games stay that way. Steam invites and "Join Game" work while the game is open.

A late joiner spawns at the level's normal spawn point (the truck). The `SpawnLocation` setting can place them next to the host instead.

## Install

With a mod manager (r2modman or Gale), just install the mod. BepInEx is required.

To install manually, drop `JustLateJoin.dll` into `BepInEx/plugins`.

Do not run it together with another late-join mod (LateJoinPlus, LateJoinNow, LateJoinSimple, LateJoin by sunwu, and so on). If one is installed, JustLateJoin turns itself off and says so in the log.

## Config

File: `BepInEx/config/redos.justlatejoin.cfg`

**General**
- `Enabled`: turns the mod off.

**Join** (host)
- `AllowInTruck`, `AllowInShop`, `AllowInLevel`: where people can join.
- `CloseWhenAllExtracted`: close once every extraction point is done, because the level is about to end.
- `CloseWhenAllDead`: close while everyone is dead, so a joiner cannot cancel the game over.
- `MaxLoadingJoiners`: how many players may be loading in at once (0 = no limit, the default).
- `SoftClose`: when the game closes only because a joiner is loading or every extraction is done, it first leaves the server list and locks the Steam lobby, and keeps the room open for up to 15 s for anyone the Steam lobby already let in. They get in instead of a "game closed" popup.
- `ReopenDelaySeconds`: how long to wait after a level is up before it becomes joinable.
- `AvoidBadServers`: when you create a public lobby and Photon puts it on a game server where joining players kept losing their connection in your earlier lobbies, ask for another one (up to 5 times; the voice chat server up to 3 times). It needs `JoinRecordFile`.
- `AvoidServers`: Photon servers to refuse whatever their record, as address prefixes separated by commas (for example `80.240.97`). Empty by default.
- `EarlyStartRelease`: when only a loading joiner keeps everyone on the level-start loading screen, let the others start after a few seconds.
- `LockToggleKey`: a key that locks or unlocks late joining for the current run. The default `None` means no key.

**Spawn** (host)
- `SpawnLocation`: `Truck` (the default) or `NearHost`.
- `RejoinKeepsDeath`: a player who died in this level and rejoins it stays dead until the next one. Off = they come back alive.
- `HoldSpawnPosition`: keep the avatar of a player who is still loading at their spawn point instead of letting it jump back and forth. Also works on a machine that is not the host.

**Advanced** (host)
- `RpcsPerFrame`: how many catch-up messages are sent per frame. Lower it if the host hitches when someone joins.
- `InSceneTimeoutSeconds`, `GeneratedTimeoutSeconds`, `JoinedTimeoutSeconds`: how long a joiner may take at each stage of loading. 0 means no timeout.
- `TimeoutAction`: `Exclude` stops waiting for a stuck joiner and lets everyone else carry on. `Kick` also kicks them.
- `KickBlockingJoiner`, `BlockingGraceSeconds` (in Join): kick a joiner that keeps every other player's level setup from finishing. One whose game never came up in the new level is kicked 40-45 seconds into it (until then the others play without fog and music); one that is still building the level is only kicked after it times out, or after about two minutes if its game is frozen or crawling and a later joiner waits for it.
- `IgnorePendingInArenaAndTruck` (in Advanced): the arena result and the truck's departure don't wait for late joiners who are still loading or timed out. In the arena race, a player who arrives after the vehicles were handed out is left out and spectates.

**Vanilla** (host; catch-up for joiners who do NOT have the mod)
- `HoldLoadingScreen`, `HoldMaxSeconds`: keep a vanilla joiner's loading screen up (10 s by default, capped so it always ends before the game's own "stuck in loading" prompt) while the catch-up below runs out of sight.
- One switch per catch-up, all on by default, so you can turn any one off if it misbehaves:

  | Switch | What it catches up |
  |---|---|
  | `StatsCache` | Charging-station crystals |
  | `FogTour` | Explored map rooms |
  | `ExtractionReplay` | Used extraction points |
  | `VehicleRebuild` | Wrecked vehicles |
  | `MapToolSync` | Players who already have their map out |
  | `PropSwitchGhost` | Empty spots where a valuable was taken (instead of furniture only the joiner sees) |
  | `BlenderPop` | Popped blenders |
  | `BroomBreak` | Triggered wizard brooms |
  | `ClownFanout` | Clown trap count |
  | `FloorWithhold` | Breakable floors |
  | `HeadCosmeticsCache`, `HeadSetupRepair` | Death heads and dead players |
  | `GrabUpgrades` | Grab upgrades for rejoiners |
  | `TumbleRefresh` | Tumble sound |
  | `EnemyTargetCache` | Enemy tracking |
  | `VoiceMixerRepair` | Hearing players who joined earlier in the same level |
  | `HotbarGuard` | Items that vanish into a hotbar that never registered |
  | `LoadingWatchdog` | Re-releasing a stuck loading screen or a stuck level build |
  | `GhostRepair` | Removing a leftover object a player still has after it is gone for everyone else |

**Client**
- `Fixes`: fixes that help when this machine joins someone else's game late. These include the loading screen, grab strength, the hotbar, name tags, the results screen, and retrying a join that hit a briefly closed game.
- `LoadingStatus`: show a small status plate above the name tag of a player who is joining: LOADING, BUILDING or LOADED (STUCK, host only: their load timed out), the time since they joined, a three-step bar, what they are doing right now, and their ping. The host also sees when their game sends nothing any more (NO SIGNAL) or almost nothing (GAME VERY SLOW). Once they are in, it shows CONNECTED for a few seconds, or JOINING VOICE and then NO VOICE for as long as their game is not in the voice chat. Until they are fully in, their name and the plate show all the time, also from far away and through walls; after that only when you look at them, like any name. The plate is in Russian when the game is set to Russian, otherwise in English. Only people with the mod see it.

**Debug**
- `VerboseLogging`: log every catch-up message.
- `QuietLateRpcs`: hide the game's "PhotonView does not exist" warning for objects the host already destroyed in this level (one summary line per level instead).
- `SpeechSynthGuard`: stop the text-to-speech "index + length > size" error, a bug in the game's speech library (this machine only).
- `JoinDiagnostics`: log what each joiner does and how far they are, and warn about a broken room (host).
- `JoinRecordFile`: also keep those lines in `BepInEx/JustLateJoin/joins-YYYYMMDD.log` on your own machine for 7 days. They contain the joiners' names and Steam IDs, there and in `BepInEx/LogOutput.log`, so think before you post either file.
- `DropStreakNotice`: show a notice when new players keep losing their connection while joining; recreating the lobby usually helps (host).

## Works with

- **REPO_Fixes+**: where Fixes+ already fixes something (enemy tracking of new players, the extraction softlock, server-list join retry, teardown errors), JustLateJoin leaves it to Fixes+. It still fixes those itself if you turn that fix off in the Fixes+ config.
- **SharePermissions**: the "who can join" setting is respected during a run as well. `Nobody` keeps the game closed, and friends or invites only keep it out of the server list.
- **SharedUpgradesPlus**: JustLateJoin only syncs the run's stats. Handing out shared upgrades stays with SharedUpgradesPlus.
- **More-player mods**: the room's player limit is never touched.
- **JoinPlayerAudit**: the lobby menu, where the audit works, is left alone.

## Known limits

- **Vanilla joiners get almost everything, from the host alone.** This includes:
  - the explored map;
  - used extraction points;
  - charging-station crystals;
  - wrecked vehicles, popped blenders and triggered brooms;
  - dead players who look and sound dead;
  - the exact clown-trap count.

  To do this, the host keeps a vanilla joiner on its loading screen a few seconds longer (`HoldMaxSeconds`, always ending before the game's "stuck in loading" prompt) while it puts things in place. A few details still need the mod on the joiner's side:
  - the exact decor on shelves where a valuable was destroyed;
  - the money left inside a popped blender;
  - name tags that were still empty when first drawn;
  - the results-screen latch;
  - hotbar registration.
- A few short cosmetic animations (grab beams, talking) show only once those players next use them.
- Joining in the middle of a cosmetic-box extraction means that joiner does not get that box's token. The game would otherwise kick them at the results screen.
- If the host uses modded items or levels (REPOLib content), joiners need the same content mods, exactly as when joining in the lobby.
- If the host leaves, the session ends for everyone, as in vanilla (unless a mod such as SharePermissions hands the host role over).

## For developers

- Build: `dotnet build -c Release`. It compiles against the game installed at `D:\SteamLibrary\steamapps\common\REPO`; pass `-p:GameManaged=<REPO_Data\Managed path>` for another install. The game assemblies are publicized at compile time.
- Package: copy `bin/Release/netstandard2.1/JustLateJoin.dll` to `package/BepInEx/plugins/`, then run `python package/make_zip.py`.
- CI: [.github/workflows/thunderstore-package.yml](.github/workflows/thunderstore-package.yml) builds the same zip on every push to main and pull request (a workflow artifact). Pushing a tag `vX.Y.Z` that matches the csproj and manifest versions also creates a GitHub release with the zip and that version's changelog. It compiles against `ci/game-refs.zip.gpg`, the game assemblies encrypted by `ci/pack-game-refs.ps1`; the passphrase is the `GAME_REFS_PASSPHRASE` repository secret. Re-run the script and commit the file when a game update changes what the mod uses.
- Architecture and rules: [docs/DESIGN.md](docs/DESIGN.md).
- What reaches a late joiner and how, for every networked method in the game: [docs/sync-coverage/](docs/sync-coverage/README.md).
