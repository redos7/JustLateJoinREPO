# Late-join sync coverage: the map (deep dive)

Categories: (1) room cache, (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) gap.
File references: `acs/` = game decompile, `src/` = mod source.

## How the map is built in this build

All map content is local. Every client builds it from its own copy of the level:

- **Geometry.** Floors and walls register themselves with `Map.GenerationAdd` from `DirtFinderMapFloor.Start` and `DirtFinderMapWall.Start` (acs/DirtFinderMapFloor.cs:30-33, acs/DirtFinderMapWall.cs:76-79). `LevelGenerator` calls `Map.GenerationStart()` once all modules have spawned (acs/LevelGenerator.cs:503-509). `Map.GenerationTick` then instantiates the map objects in chunks of 2 ms (acs/Map.cs:374-423). `LocalSetupReady` (and so `Generated`) waits for `Map.GenerationReady` (acs/LevelGenerator.cs:390-400).
- **Layers.** `GetLayerParent(y)` uses floor((y+0.1)/4) and creates layers lazily (acs/Map.cs:619-645). The result is a pure function of the geometry, so it is identical on every client.
- **Room fog.** `RoomVolume.Setup` runs 0.1 s after `Start`. It calls `Map.AddRoomVolume` for every volume except Truck, Extraction and StartRoom volumes (acs/RoomVolume.cs:95). There is **one `MapModule` (fog object) per `Module`**: volumes in the same module share it (acs/Map.cs:555-563). Fog lives on `OverLayerParent`, not on a floor layer, so multiple floors do not change the identity of a room.
- **Exploration.** `RoomVolumeCheck.CheckSet` calls `CurrentRooms[0].SetExplored()` for **any** avatar's volume check on this machine (acs/RoomVolumeCheck.cs:114-131). `SetExplored` is local and has no RPC. It calls `MapModule.Hide()` (acs/RoomVolume.cs:123-134). `Hide` plays a scale animation and then **`Object.Destroy`s the MapModule** (acs/MapModule.cs:18-25, 36-45).
- **Icons.** Valuables come from `Map.AddValuable`, called from `ValuableObject.DiscoverRPC` (acs/ValuableObject.cs:341-346, acs/Map.cs:575-594). Custom icons (`MapCustom`) are used for items, carts, death heads and discover-custom objects (acs/MapCustom.cs:106-126, acs/Map.cs:325-340). Doors come from `DirtFinderMapDoor` (acs/DirtFinderMapDoor.cs:108-120). The local player arrow is `DirtFinderMapPlayer` and is local only.
- **No enemy or other-player icons.** `Map.AddEnemy` and `Map.EnemyPositionSet` are empty (acs/Map.cs:310-316), and nothing else adds avatars. Only the local arrow and death heads (MapCustom) appear.

## Coverage table

| state | cat | reason / where covered |
|---|---|---|
| Map floors, walls, stairs and doors geometry (modules, connect and block objects) | 1 | Modules, connect objects and block objects are `PhotonNetwork.InstantiateRoomObject` (acs/LevelGenerator.cs:1557, 2357, 2560, 2634): this level's cached 202 events. The joiner's own `DirtFinderMap*` components then build the same map. |
| Module connection walls / blocked doors (`ModuleConnectionSetRPC`, `ModuleConnectionSetMegaRPC`) | 3 | Level.Modules (W1) replays them InScene, before the joiner's `Map.GenerationStart` (src/Host/Steps/Level/ModulesStep.cs:45-79). |
| Map layers (multi-floor levels) | 1 | Derived from the geometry by `GetLayerParent` (acs/Map.cs:619-645). The joiner's `PlayerLayer` comes from its own controller (acs/DirtFinderMapPlayer.cs:59-60). |
| Truck floors and walls on the map | 1 | `Truck_Floor` and `Truck_Wall` floors in the start room (acs/Map.cs:440-441). The start room is InstantiateRoomObject at the origin (acs/LevelGenerator.cs:1557). |
| Door icons | 1 | The door is part of its module. `DirtFinderMapDoor.Logic` adds the icon after `Generated` (acs/DirtFinderMapDoor.cs:108-114). Hinge rotation streams (2) and is refreshed by `ResetPhotonViewsOnSerialize` (Generated 999). |
| Door icon removal for broken doors | 3 | World.Hinges sends `HingeBreakRPC` / `DestroyHingeRPC` / `OpenImpulseRPC` (src/Host/Steps/World/ItemSteps.cs:119-133). The joiner's `DirtFinderMapDoor` polls `Hinge.broken` every 1 s and destroys the icon (acs/DirtFinderMapDoor.cs:115-119). |
| Breakable-floor map tiles | 3 | `StateBreak` hides `mapFloor.MapObject` (acs/BreakableFloor.cs:167-176). World.Gimmicks replays Break and Broken (src/Host/Steps/World/ShopTruckSteps.cs:187-205). The Client/BreakableFloorFix.cs defers a Break that arrives before the joiner's map exists. |
| Valuable icons (`ValuableObject.DiscoverRPC`) | 3 | World.ValuableDiscover sends it once per `discovered` valuable not seen live (src/Host/Steps/World/ValuableSteps.cs:28-41, clock in WorldUtil.cs:50-56). The receiver has no guard and adds an icon on every call (acs/ValuableObject.cs:341-346). The SeenLive check prevents duplicates. |
| Custom discover icons (`ValuableDiscoverCustom.DiscoverRPC`, cosmetic world objects, trackers) | 3 | The same step, at src/Host/Steps/World/ValuableSteps.cs:42-46. The receiver enables and adds its `MapCustom`s (acs/ValuableDiscoverCustom.cs:62-71). |
| Item and cart icons (`MapCustom` on prefabs) | 1 | The items are cached instantiations. `MapCustom.Start` → `AddToMap` after `Generated` (acs/MapCustom.cs:106-126). |
| Equipped (inventory) item icons hidden | 3 | Hidden while `!isActive` (acs/PhysGrabObject.cs:615-618). `isActive` drops through `OverrideDeactivate` in `StateEquipped` (acs/ItemEquippable.cs:773-776). Players.EquippedItems sends `RPC_UpdateItemState(2, …)` (src/Host/Steps/Players/EquippedItemsStep.cs:34). |
| Icon positions (valuables, items, death heads, doors) | 2 | Each icon copies its target's transform every 0.1 s while the map is open (acs/MapValuable.cs:203-229, acs/MapCustomEntity.cs:149-176, acs/DirtFinderMapDoorTarget.cs:138-148). The targets stream, and the reset at Generated 999 covers sleeping objects. |
| Death-head icon visibility | 3 | The icon is hidden while `!serverSeen` (acs/PlayerDeathHead.cs:457-462). Players.DeathHeads sends `SeenSetRPC(true)` for triggered and seen heads (src/Host/Steps/Players/DeathHeadStep.cs:42-48). The receiver accepts the master (acs/PlayerDeathHead.cs:1853-1859). It depends on the head being linked (PlayerLinks), or `SetupRPC` disables the object (acs/PlayerDeathHead.cs:1797-1807). |
| Extraction floors, modded joiner (all states) | 3 | World.Extraction replays Complete and Active (src/Host/Steps/World/RoundSteps.cs:66-202). Client/ExtractionMapFix.cs `Reapply` paints Active/…/TaxReturn as active and Complete as used, hides inactive, and re-applies after `MapHideOnStart` (src/Client/ExtractionMapFix.cs:47-71, 121-160). |
| Extraction floors, vanilla joiner, in-progress point | 3 | [12] `NeedsActive` re-sends `StateSetRPC(Active)` after the joiner's `MapHideOnStart`. StateActive hides `mapInactive` and shows `mapActive` (acs/ExtractionPoint.cs:1734-1751; src/Host/Steps/World/RoundSteps.cs:79-90, 186-187). |
| Extraction floors, vanilla joiner, Complete / TaxReturn point | **6** | See G-map-3. |
| Backtrack trail target (to active point / truck) | 3 | It reads `extractionPointCurrent` and `allExtractionPointsCompleted` (acs/MapBacktrack.cs:62-69). These come from `ExtractionPointActivateRPC`, `ExtractionPointsUnlockRPC` and `ExtractionCompletedAllRPC` (src/Host/Steps/World/RoundSteps.cs:174-201). After a Complete, live clients are null too (acs/RoundDirector.cs:280-291). |
| Explored-room fog, modded joiner | **6** | See G-map-1. The path exists, but the host filter drops nearly every explored room. |
| Explored-room fog, vanilla joiner | **6** | See G-map-2. No vanilla message exists. |
| Another player holding the map tool (`MapToolController.SetActiveRPC`) | 4 | Others, not buffered, OwnerOnly (acs/MapToolController.cs:223-230, 324-331). It heals on the owner's next toggle. Checklist E-P9 accepts it, and coverage-rpc9.md:48 agrees. Residual: a player holding the map at join shows an empty hand and arm pose until they toggle. An optional host fix is listed under "Minor". |
| Map player-count upgrade (hatch and counter on the map tool) | 3 | `PlayerAvatar.LateStart` reads `playerUpgradeMapPlayerCount` at Generated + 0.2 s (acs/PlayerAvatar.cs:429-438). Level.Stats sends every StatsManager dictionary InScene (src/Host/Steps/Level/StatsStep.cs:20-82). `DirtFinderCounter.OnEnable` reads it (acs/DirtFinderCounter.cs:63-77). |
| Map tool player-count number | 4 | It polls `PlayerList` and `isDisabled` (acs/DirtFinderCounter.cs:85-123). |
| Shop map screen (shopping list rows) | 3 | It reads `ShopManager.shoppingListItemNames/Values` (acs/MapShopScreen.cs:352, 762-766). World.Shop sends `UpdateShoppingListRPC` (src/Host/Steps/World/ShopTruckSteps.cs:59). |
| Discover flash graphic, map-complete flash, scanlines | 5 | Local one-shot visuals (acs/ValuableDiscoverGraphic.cs, acs/DirtFinderMapComplete.cs:17-80). |
| Local player arrow / PlayerLayer | — | Local only (acs/DirtFinderMapPlayer.cs:44-63). Not counted. |
| Enemy and other-player icons | — | They do not exist in this build (acs/Map.cs:310-316). Not counted. |

Counts: cache 5, serialization 1, mod 12, self-healing 2, transient 1, gap 3.

## End-to-end check of the modded explored-fog path (W16)

| link | result | evidence |
|---|---|---|
| Host builds the list | **BROKEN** (G-map-1) | src/Host/Steps/Map/MapExploredStep.cs:28 skips `rv.MapModule == null` |
| Stage/timing | OK. Generated, Order 850, about 1 s after the joiner's Generated. Gated to RunIsLevel/RunIsLobby. | MapExploredStep.cs:14-21 |
| Transport | OK. Raw event 197 `{ "JLJ1", (byte)1, { string, float[] } }`, reliable, targeted. Photon serializes `float[]` and nested `object[]` natively. | src/Core/ModChannel.cs:44-60, src/Core/Net.cs:88-101 |
| Receive guard | OK. Master sender only, not the master itself, magic tag and kind byte checked. | ModChannel.cs:50-56 |
| Registration | OK. `Init` runs in Plugin.Awake when ClientFixes is on. `Subscribe` runs from the late pass (MenuPageMain.Start / NetworkConnect). | src/Plugin.cs:65-69, src/Core/TrackerPatches.cs:24-31 |
| Wait for the joiner's fog | OK. Waits for `lg.Generated && Map.Instance`, then 0.5 s. `RoomVolume.Setup` (Start + 0.1 s) ran long before Generated, because modules spawn before `Map.GenerationStart`, which precedes NavMesh and `Generated`. Aborts on a level change or a level-name mismatch. | src/Client/MapExploredSync.cs:21-32; acs/RoomVolume.cs:59-121; acs/LevelGenerator.cs:503-509 |
| Identity by position | OK. Modules are InstantiateRoomObject with the same position and rotation on all clients. The 0.05 m tolerance absorbs float noise. Y is part of the key, so floors at the same XZ stay distinct. Two volumes at one position can only be in the same module, which shares a single `MapModule`, so a double match has no effect. Volumes without a module (truck, extraction, start room) are excluded on both sides. | acs/LevelGenerator.cs:2357; acs/Map.cs:555-563 |
| Apply | OK. `rv.SetExplored()` sets the flag and plays `MapModule.Hide()`. It does not go through `RoomVolumeCheck`, so it adds no scouting points (those are never read anyway, acs/ProgressionManager.cs:9,54). | acs/RoomVolume.cs:123-134 |
| After the send | Self-heals. The joiner's own `RoomVolumeCheck` explores every room that any avatar enters from now on (acs/RoomVolumeCheck.cs:114-131). | |

## GAPs

### G-map-1: the host sends (almost) no explored rooms; the modded fog sync is dead (medium)
- **State:** which rooms (`RoomVolume.Explored` / MapModule fog) are explored.
- **Symptom:** a joiner running the mod still sees fog over every room the team explored before the join. The log reads "map: sent N" only when N > 0, so usually nothing is logged. The joiner logs nothing at all.
- **Cause:** `MapModule.HideAnimation` ends with `Object.Destroy(base.gameObject)` (acs/MapModule.cs:36-45). About a second after a room is explored, the host's `rv.MapModule` is a destroyed Unity object, and `rv.MapModule == null` is **true** (Unity's overloaded `==`). The filter at src/Host/Steps/Map/MapExploredStep.cs:28 therefore skips every room whose reveal animation has finished. Only rooms explored in the last fraction of a second are sent. `pos.Count == 0` then returns without sending (:31).
  - Why the animation does finish while the map is closed: map children stay active while closed. `MapValuable.Logic` and `MapCustomEntity.Logic` run and wait on `Map.Instance.Active` (acs/MapValuable.cs:25, acs/MapCustomEntity.cs:18). If they were inactive, vanilla exploration with the map closed would never reveal anything.
- **Fix (host, mod code only; no vanilla RPC exists):** exclude the volumes that never get a MapModule, using the same test as `RoomVolume.Setup` (acs/RoomVolume.cs:95), instead of testing `MapModule`:
  ```csharp
  if (rv == null || !rv.Explored) continue;
  if (rv.Truck || rv.Extraction || rv.Module == null || rv.Module.StartRoom) continue;
  ```
  An alternative is `ReferenceEquals(rv.MapModule, null)`, which is true only for "never assigned". The client side needs no change: the joiner's own MapModule is still alive, and `SetExplored` hides it.
- **Evidence:** acs/MapModule.cs:18-25, 36-45; acs/RoomVolume.cs:95-120, 123-134; src/Host/Steps/Map/MapExploredStep.cs:28-31; src/Client/MapExploredSync.cs:34-43.

### G-map-2: explored-room fog for vanilla joiners (low; inherent)
- **State:** the same as G-map-1.
- **Symptom:** a vanilla joiner's map shows fog over rooms already explored. It clears only for rooms some avatar enters after the join (acs/RoomVolumeCheck.cs:114-131).
- **Fix:** none is possible from the host. `SetExplored` has no RPC and nothing calls it from network data. The only vanilla route is the LateJoinPlus "tour", which moves the host avatar through the rooms on the joiner's screen. Checklist W16 rejects it because it moves the host visibly and runs local logic. Needs the modded joiner (ModChannel kind 1), which works once G-map-1 is fixed.
- **Evidence:** acs/RoomVolume.cs:123-134 (local only); grep `SetExplored` over acs finds only acs/RoomVolumeCheck.cs:128.

### G-map-3: completed / tax-return extraction points show the "inactive" floor on vanilla joiners (low)
- **State:** the map floors of an extraction point (`mapInactive` / `mapActive` / `mapUsed` MapObjects).
- **Symptom:** on a vanilla joiner, a point completed before the join shows the inactive floor and walls *and* the used floor, overlapped. The host shows only the used floor. A point in TaxReturn at join time shows the inactive floor until its Complete, then the same mix.
- **Cause:** only `StateActive` hides `mapInactive` (acs/ExtractionPoint.cs:1734-1751). `StateComplete` hides `mapActive` and shows `mapUsed`, but never touches `mapInactive` (:2771-2782). `MapHideOnStart` leaves `mapInactive` shown (:629-652). The host replays only `StateSetRPC(Complete)` for done points (src/Host/Steps/World/RoundSteps.cs:139-151), and never Active for Complete or TaxReturn (`InProgress`, :93-111).
- **Host-side vanilla RPC:** possible but not recommended. Sending `StateSetRPC(ExtractionPoint.State.Active)` (`StateSetRPC(State, PhotonMessageInfo)`, MasterOnly) before the Complete replay would hide `mapInactive`, but on the joiner it also:
  - plays the activation jingles and the camera shake (:1776-1790);
  - sets `roomVolume.SetActive(true)` (:1761). This is only undone by Extracting's stateEnd (:2629), which the joiner would never run, so the point's extraction room volume would stay live on the joiner;
  - clears `taxReturn` (:1735).
- **Needs:** the existing client fix. `ExtractionMapFloors.Reapply` handles Complete and TaxReturn for modded joiners (src/Client/ExtractionMapFix.cs:47-71). Accept the residual for vanilla joiners.
- **Evidence:** acs/ExtractionPoint.cs:554, 629-652, 1734-1761, 2617-2631, 2771-2782; src/Host/Steps/World/RoundSteps.cs:93-151; src/Client/ExtractionMapFix.cs:47-71, 121-160.

## Minor notes (not GAPs)

- **Discover race, benign.** Between the joiner's Generated and the World.ValuableDiscover replay, its local `discovered` is false for valuables found earlier. If it looks at one, `ValuableObject.Discover` broadcasts `DiscoverRPC` to All (acs/ValuableObject.cs:318-339, acs/PhysGrabber.cs:3176-3178), and everyone else adds a second, identical `MapValuable` stacked on the first. The host's clock then marks it seen, so the replay skips it (src/Host/Steps/World/ValuableSteps.cs:39). Nothing visible changes.
- **Map tool (row above).** Done: `src/Host/Steps/Players/MapToolStep.cs` (`Vanilla.MapToolSync`, Generated 190). The fix as planned: for each avatar with `mapToolController.Active`, send `Net.RpcAsOwner(mapToolController.photonView, "SetActiveRPC", e.Player, true)`.
  - Signature: `SetActiveRPC(bool, PhotonMessageInfo)`. Guard: `OwnerOnlyRPC`, so an ownership lend is needed for avatars the host does not own. The host's own tool can use a plain `Net.Rpc`.
  - Side effects on the joiner: a head-tilt impulse and the start sound on that avatar (acs/MapToolController.cs:223-241).
  - Low value: map use is brief.
- **Prop-switch decor and map geometry, unverifiable.** If a `ValuablePropSwitch.PropParent` contains `DirtFinderMapWall` or `DirtFinderMapFloor` objects, a joiner whose switch differs builds its map from the other side. A later `SetValuableActive` (Client/PropSwitchSync) does not remove map objects that were already built. Whether any prefab does this cannot be read from the decompile.
- **Death-head icon depends on linking.** If the joiner's `SetupRPC` cannot match the steamID, the head object is deactivated (acs/PlayerDeathHead.cs:1797-1807). Its `MapCustomEntity` loop then exits and destroys the icon for good (acs/MapCustomEntity.cs:151-175). The PlayerLinks guards handle this (src/Host/Steps/Players/PlayerLinks.cs).
