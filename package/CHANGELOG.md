# Changelog

## Unreleased
- Host: late joiners now see item batteries. On guns, melee weapons, staffs, carts and vehicles the battery bar was
  invisible for anyone who joined during the level.
- Host: the arena race no longer hangs when someone is still loading as it starts. A player who arrives after the
  vehicles were handed out is left out of the race and spectates it; before, the race could wait for them or pick them
  as the winner, and nobody could leave the arena.
- Host: a joiner whose game freezes or crawls while it builds the level, and that a later joiner waits for, is now kicked
  after about 2 minutes (was 1 minute). Slow machines did finish after more than a minute. If nobody waits for it, it is
  still only kicked once it times out.
- Host: a joiner whose game runs but never finishes building the level gets a push after 12-16 s, so it may get in
  instead of waiting for the timeout (`Vanilla.LoadingWatchdog`). The join log now says how far its rooms got.
- Host: the first press on a mine that was already armed, or on a ladder that was already switched, is no longer lost
  for a late joiner.
- With SharePermissions' host hand-over:
  - the whole lobby no longer hangs on the black screen when someone was still loading at that moment;
  - a server-list lobby you joined through Steam and took over is listed in the lobby menu too, not only during a run;
  - late joining follows the lobby owner's "who can join" rule, not the one in the stand-in host's own config;
  - lobbies you took over count in the server record that `AvoidBadServers` uses.
- The status plate and `Spawn.HoldSpawnPosition` work with `Client.Fixes` turned off.
- The readme lists all settings, and says what the join record file contains.

## 1.2.6
- Host: a server-list lobby stays in the server list after you take it over. Before, if you had joined it through a
  Steam invite and then became host (the old host left), the join gate treated it as a private lobby and hid it from
  the server list every time it opened or closed; it never came back. The gate now also counts a lobby as public when
  it has a server-list name.

## 1.2.5
- The Russian text on the status plate no longer sits too high: the title touched the top edge, and the line below ran into
  the bar.

## 1.2.4
- The status plate of a joining player is in Russian when the game is set to Russian.
- The name and status plate of a joining player now show all the time until they are fully in, also from far away and
  through walls. Before, you had to look at them. As with any name, they stay hidden while you spectate, have the map
  open or turned player names off.
- A joining player counts as in the game as soon as they walk, and as connected to the voice chat as soon as their voice
  reaches you. Before, the plate could keep saying LOADED, STUCK or NO VOICE for someone who was already playing. Once
  both are true it says CONNECTED (was VOICE CONNECTED).

## 1.2.3
- A player who is still loading now stays at their spawn point. Before, their avatar jumped between the spawn point and
  the spot their game reports until it has spawned them, and a mod that corrects positions (RepoBridge) could throw it
  back and forth every second. Players without the mod see one move to the spawn point instead of the jumping
  (`Spawn.HoldSpawnPosition`).
- A player who is still joining has a status plate above their name: LOADING, BUILDING or LOADED (STUCK on the host if
  their load timed out), the time since they joined, a three-step bar for how far they are, what they are doing right
  now (placing rooms, spawning in, ...) and their ping. The host also sees NO SIGNAL when their game has sent nothing
  for a while, and GAME VERY SLOW when it sends almost nothing. You see it if you have the mod (`Client.LoadingStatus`).
- Once that player is in, the same plate shows whether their voice chat works: VOICE CONNECTED for a few seconds (or
  that their mic is muted), or JOINING VOICE and, after 15 s, NO VOICE until they are connected.

## 1.2.2
- Host: works with SharedUpgradesPlus 1.7 (and 1.5) as it did with 1.6: its late-join share waits until the joiner's
  level is built, now also when that takes longer than 150 s. Without that wait, upgrades handed out during loading
  could count twice for the joiner. If the level changes before the share is done, it is done in the next level.
- Host: with SharedUpgradesPlus, a rejoining player's own Strength, Throw and Range upgrades are no longer added a
  second time on top of the levels SharedUpgradesPlus sends them.
- Host: when another mod reloads the current level (RepoBridge, SharePermissions' host hand-over), late joiners no
  longer get leftovers of the old copy of the level. The reload is now handled like a normal level change.
- Host: `InSceneTimeoutSeconds`, `GeneratedTimeoutSeconds` and `JoinedTimeoutSeconds` at 0 now mean "no timeout".
  Before, 0 timed out every late joiner at once.
- Host: turning `Debug.JoinDiagnostics` off now only silences the log lines, notices and record file. Before, it also
  stopped the host from noticing joiners whose game froze, and `AvoidBadServers` from learning which servers are bad.

## 1.2.1
- Host log: every player is now followed through every load, not only late joiners. That covers each level change
  and anyone entering mid-level, through Reload, scene up, level built, spawned and playing. 20 s into a load, a
  `load status` line every 10 s lists who has not reached the game yet: their last step, for how long, and whether
  their game is frozen, crawling or running. Once everyone plays, or at the next level change, a `load summary` line
  gives each player's times. Both also go to the join record file (`Debug.JoinDiagnostics`).

## 1.2.0
- Host: voice chat has its own Photon server, picked when the host joins it, and some players cannot reach some of
  them (the same problem as the lobby server): they hear nobody and nobody hears them. The host now logs the voice
  server of every lobby and warns when a player is still not in the voice chat 45 s after joining. Those results are
  kept per server in `BepInEx/JustLateJoin/voice-servers.txt`. When a new lobby's voice chat lands on a server with a
  bad record (or one listed in `AvoidServers`), the host asks Photon for another one, up to 3 times. Joiners need
  nothing installed.
- Host: joiners without the mod keep their hotbar in the level they join into. Before, the host refused all their
  hotbar requests for that level, because a late join can skip registering the slots. Now it lets the hotbar work
  until it has proof the slots are broken (the player tries to store a second item in a slot that already holds one).
  Then it gives the hidden items back into their hands and stops answering their hotbar for that level. A player whose
  slots work (most of them) gets a normal hotbar (`Vanilla.HotbarGuard`).
- Host: several players can now load in at the same time. Before, the game closed to everyone else until a joiner
  had built their level. A player who enters while another is still building only plays a few seconds without fog and
  music until that one is done. The game still closes while someone's build looks stuck (frozen, crawling or over
  45 s). A stuck builder that keeps a later joiner without fog and music is removed after 60 s instead of after its
  4-minute timeout. `OneJoinerAtATime` is replaced by `MaxLoadingJoiners` (0 = no limit, the default).
- Host log: a joiner who is still loading after 15 s gets a `loading status` line every 10 s. It shows how fast their
  game is sending (frozen, crawling or running), how much traffic the room has, and which loading-done flags they may
  still be waiting for. A joiner who leaves while loading gets a short verdict on their leave line. Both also go to the
  join record file.

## 1.1.0
- Joiners now see the map tool of players who already had their map out when they joined, instead of it looking put
  away until that player next opens it (`MapToolSync`, on by default).
- Host: a player whose game still had an object that was already gone for everyone else (a leftover copy) now has it
  removed on their side as soon as their game uses it (`GhostRepair`, on by default). Idea from LateJoinPlus.
- Host log: the game's "PhotonView does not exist" warning for messages about an object the host already destroyed in
  this level (for example every player turning off an equipped grenade that just exploded) is replaced by one summary
  line per level (`Debug.QuietLateRpcs`).
- The game's speech library no longer throws "IndexOutOfRangeException: index + length > size" on machines running the
  mod (`Debug.SpeechSynthGuard`).

## 1.0.1
- Vanilla joiners: where a valuable had been taken before they joined, they saw the furniture or decor that only
  appears when no valuable spawned there (and bumped into its colliders), while everyone else saw an empty spot. The host
  now sends the joiner a short-lived copy of the taken valuable behind its loading screen, so its game makes the same
  choice, and removes it again a moment later (`PropSwitchGhost`, on by default).
- New: `SoftClose` (on by default) in the Join section. A friend who clicked "Join Game" in Steam just as another
  joiner entered (or as the last extraction finished) got a "game closed" popup. The game now leaves the server list and
  locks the Steam lobby at once, but keeps the room open for up to 15 s for players the Steam lobby already let in.
  Level changes, all players dead, the host lock and extraction payouts still close at once.
- Game update (2026-11-05): death head and tumble links now use the avatar view id. The host no longer sends the old
  steamID form (it was dropped on every client) and no longer replaces a correct cached head link with a broken one, which
  could leave later joiners seeing a revived player as dead and not hearing them.
- A player who joined late in the same level could stay inaudible to a later joiner (voice stuck on the dead/spectate
  mixer). Modded joiners fix it locally. For vanilla joiners the host re-applies the voice with a hidden, targeted revive
  message (`VoiceMixerRepair`, on by default).
- A dead player's head voice replayed to a joiner is corrected if the owner stopped spectating at the same moment.
- RepoAdminMenu: no more ArgumentNullException burst while a joiner's player id is not known yet.
- Host: a player who left while holding a cart handle, vehicle seat or similar grab area could leave the host throwing a
  NullReferenceException every frame until the level ended (and that object's grab area dead). Stale grabs are now removed.
- Loading watchdog: no longer fires in the same moment a held loading screen is released.
- Vanilla joiners: the truck screen is no longer blank after a late join. The host sends the text it shows now, not just
  an empty initialised screen, and no longer wipes the screen of a joiner who was already there when it was set up.
- Vanilla joiners: the hotbar is off in the level they joined into (`HotbarGuard`, on by default). On a late join the
  hotbar slots usually never register, and an item put into such a slot disappeared for everyone until the next level.
  The item now stays in the hand; the hotbar works normally from the next level on.
- Vanilla joiners: valuable values, despawned enemies, item prices, batteries, item states and doors are sent before
  the catch-up steps that wait (extraction replay, blender), so a joiner no longer sees $100 valuables or parked
  enemies while those wait.
- The host player's own death no longer counts as "host left the level": it closed the room and the Steam lobby for a
  few seconds on every host death and dropped a held loading screen early.
- A joiner that is still building the level gets twice the `GeneratedTimeoutSeconds` (a slow machine took 119 s in the
  field, one second short of being kicked). A joiner caught mid-load by a level change is kicked after 40-45 s without
  a scene, not 18-21 s: the other players are not on a loading screen while they wait, only without fog and music.
- Objects the host creates while a level is ending (grenades, enemy drops, projectiles) are kept out of the next
  level's room cache; late joiners of the next level saw them as ghost objects only they could grab.
- A player who left while healing someone (or holding a TV, a battery charger) no longer leaves the host throwing an
  error every frame and that player healed by nobody.
- Voice repair: the joiner can no longer trigger the first extraction point by accident during the repair, and a
  repair is sent again when the joiner's game restarts its scene.
- Join records: a player whose connection died is tagged by how long they were silent (the "7 second" drops are the
  joiner's link to the room's Photon server dying before their game joined; the host cannot prevent it). The warning
  for a room where this keeps happening now also works when successful joins are mixed in, shows in the lobby menu,
  and each room logs its Photon server address.
- Join records: the drops while joining all happened on one Photon server subnet in the field (17 of 67 joiners on
  80.240.97.x, 0 of 176 elsewhere). The host now keeps a count per server subnet (`BepInEx/JustLateJoin/servers.txt`)
  and is told in the lobby menu when a new lobby lands on one with a bad record, before anyone has to be dropped.
- New: `AvoidBadServers` (on by default) and `AvoidServers` in the Join section. When you create a public lobby and
  Photon offers a game server with a bad record in `servers.txt`, or one you listed, the host asks Photon for another
  server (up to 5 times) before the lobby is created. Private (Steam-named) lobbies are not covered.
- Spawn diagnostics: a `SpawnRPC` sent by a player who is not the host is logged as ignored (the game only accepts it
  from the host); the fog tour says in the log why it was skipped.
- Diagnostics: every spawn-gate run during a join, any re-spawn of a player already in the level (with the caller), and
  any SpawnRPC that moves an already-spawned player more than 3 m are written to the log and the join record file.

## 1.0.0
First release.
