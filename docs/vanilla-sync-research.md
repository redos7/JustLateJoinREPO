# Vanilla-joiner sync: host-only research

How to give a **vanilla** late joiner (unmodified game) the results that today only modded joiners get through `src/Client/*` and the `ModChannel` kinds. The host may only use what Photon carries to the joiner. Every claim below was checked against the decompile by a separate verification pass; line references use these roots:

- `acs/` = game decompile (Assembly-CSharp)
- `pun/` = `decomp/pun/Photon.Pun/`
- `realtime/` = `decomp/realtime/Photon.Realtime/`
- `src/` = this mod

Nothing here has been run in game. Every item lists what must be tested live before it ships.

## Summary table (ordered by value and safety)

| # | Item (today modded-only) | Verdict for vanilla joiners | Effort | Risk |
|---|---|---|---|---|
| 1 | Charging-station crystals and bar (`ChargingStationFix`) | **Possible**: cached level-start stats entry + targeted bar refresh | small | low |
| 2 | Wizard broom box/broom swap (`GimmickJoinerFixes` SubBrooms) | **Possible**: targeted `BreakRPC` (prefab wiring verified) | small | low |
| 3 | Other players' death-head cosmetics (`DeathHeadCosmetics`, [30]) | **Possible**: host-buffered copy next to the owner's | small | low |
| 4 | Own max HP / health (`JoinerHealth`, [9]) | **Already reproduced**; move the joiner-only half to InScene | small | low |
| 5 | Loading screen never releases (`LoadingFallback`, P6) | **Already covered** for real gaps; add a bounded re-send watchdog | small | low |
| 6 | Other clients stuck at the ModulesReady barrier (`JoinerBarrier`, #13) | **Partly**: in-level kick of the proven blocker, decouple gate predicate, optional nudge | small | low-med (kicks) |
| 7 | Shared infrastructure: host-avatar P6 hold | Enables 8, 9, 10, 12, 13 | small | low |
| 8 | Extraction map floors of used points (G-map-3) and taxReturn counter ([22]) | **Possible**: withhold StateSet from pending joiners, Active→Complete pre-roll behind hold | medium | medium |
| 9 | Explored-room map fog (`MapExploredSync`, W16) | **Possible**: host-avatar "ghost tour" on the joiner only, behind hold | medium | medium |
| 10 | Dead player shown as standing ghost / alive voice ([43], `VoiceJoinerFixes`) | **Possible**: fix the cached `SetupRPC` at the source; SpawnRPC park as fallback | small | low |
| 11 | Clown warning count (`GimmickJoinerFixes` SubClownCounts) | **Possible, exact**: host-side targeted fan-out of `TouchNoseRPC` + modelled replay | medium | low |
| 12 | Wrecked vehicle (`ModChannel` WreckedVehicles) | **Possible**: targeted 204 + 202 re-instantiate on the joiner (policy exception) | medium | medium |
| 13 | Popped blender cap / bill soup | **Partial**: Pop→empty pair behind hold; the money mesh is not reachable | medium | medium |
| 14 | Enemy registration (`EnemyJoinerRegistration`) | **Partial**: cached `EnemySpawnTargetRPC(0)` (done); later avatars now registered by the game itself (14b/14c obsolete) | small | low |
| 15 | Own grab strength / throw / range (`PlayerFixes` P10, rejoiners) | **Possible** with withhold-then-`TesterUpgradeCommandRPC` | medium | medium |
| 16 | Generated-gated stat reads (`UpgradeReadFix`) | **Already ordered** in the normal path; close two small races | small | low |
| 17 | Breakable floor during load (`BreakableFloorFix`) | Final state **already correct**; withholding removes exceptions | small | low |
| 18 | Prop-switch decor (`PropSwitchSync`) | **Possible** for destroyed valuables via transient ghost (policy exception; done: `PropSwitchGhostStep`) | medium | medium |
| 19 | Steam lobby stay-in (`Lobby` G6) | **Already host-only**; close the unknown-id branch | small | low |
| 20 | Join retry on GameClosed (`Lobby` G11) | **Not possible** to retry; can only shorten closed windows (done: `Cfg.SoftClose`) | small | low |
| 21 | Tumble launch level (cosmetic) | **Possible**: targeted `SetupRPC` refresh | small | low |
| 22 | Name tags (P5), results-screen latch (P14), hotbar registration, `Inventory.LateStart` link | **Not possible** (proofs in "Not possible") | – | – |

Policy exceptions this research needs, compared to `docs/DESIGN.md` ("existing RPCs on existing views", "Net never broadcasts"):

1. **Buffered broadcasts** of existing RPCs (items 1, 3, 14). Add a deliberate helper `Net.RpcBufferedOthers`; every use must be idempotent for players already in the room.
2. **Raw PUN events 202/204** to one actor (items 12, 18). They target existing views/prefabs, are never cached, and are only sent to the joiner.
3. **Harmony patches on PUN internals** (`PhotonNetwork.SendSerializeViewBatch`, `SendInstantiate`, `AllocateViewID`) under `[LatePatch]` (items 9, 12, 18).

Each of these is behind its own config switch, so the user can keep the strict policy.

---

## Shared infrastructure (build first)

### S1. `Net.RpcBufferedOthers` (src/Core/Net.cs)

```csharp
// Deliberate buffered broadcast. Caller guarantees the handler is idempotent for players already in the room.
internal static bool RpcBufferedOthers(PhotonView pv, string method, params object[] args)
```

Wraps `pv.RPC(method, RpcTarget.OthersBuffered, args)` in try/catch, only when `IsHost`. PUN then writes key 9 = `pv.PersistAcrossSceneReset` and `AddToRoomCache` (`pun/PhotonNetwork.cs:3443-3462`), so the per-level wipe (`src/Host/Cache/LevelCacheWipe.cs`, filter `{9:false}`) removes it. `OthersBuffered` does not run on the host. Removal of the host's own earlier copies: `PhotonNetwork.RemoveBufferedRPCs(viewId, method, new[]{ LocalPlayer.ActorNumber })` (`pun/PhotonNetwork.cs:3338-3362`, filter `{0:viewId, 5|3:method}` + sender).

### S2. `HostHold`: hold a vanilla joiner behind its loading screen (new `src/Host/Barriers/HostHold.cs`)

Why it works: in level/shop/arena the joiner's `LoadingUI.levelAnimationCompleted` becomes true only when every `PlayerList` avatar has `levelAnimationCompleted` (`acs/LoadingUI.cs:165-179`). That flag is set only by `PlayerAvatar.LoadingLevelAnimationCompletedRPC` (OwnerOnly, `RpcTarget.All`, unbuffered; `acs/PlayerAvatar.cs:1924-1943`). For a mid-level joiner the host avatar's flag arrives only through the mod's targeted P6 send (`LoadingReleaseStep`). Until then the joiner stays in `GameDirector` Start (input disabled, `acs/PlayerController.cs:1045-1048`; camera shakes are no-ops outside Main, `acs/CameraShake.cs:88-106`; snapshot CutsceneOnly, `acs/GameDirector.cs:180`).

API:

```csharp
internal static class HostHold
{
    // Called by LoadingReleaseStep. True = do not send the host avatar's P6 now; HostHold owns it.
    internal static bool TryTake(JoinEntry e);
    // Work that must finish behind the screen. Returns a token; Done(token, settleSeconds) when finished.
    internal static object Acquire(JoinEntry e, string what);
    internal static void Done(object token, float settle);
    // True once the joiner has provably taken the animated loading path (see "proof").
    internal static bool Proven(JoinEntry e);
    internal static void Tick(); // from JoinTracker.Update
}
```

**Conditions to hold** (otherwise `TryTake` returns false and P6 goes out exactly as today):

- `Net.IsHost`, `Cfg.HoldLoadingForReplays` on.
- Level is RunIsLevel, Shop or Arena (same test as `LoadingReleaseStep`).
- Host is in `GameDirector.gameState.Main` (in Start the owners' own live sends release the joiner anyway).
- The host avatar's `levelAnimationCompleted` was already true when the joiner entered (record in `OnPlayerEnteredRoom`), so its live send cannot have reached the joiner.
- The Once key `P6:{LevelSerial}:{hostViewID}` is still unused.

**Proof the joiner is really held**: the joiner's own `LoadingLevelAnimationCompletedRPC` has reached the host (existing postfix `TrackLoadingDone`, `src/Core/TrackerPatches.cs:97-107`). That RPC is only sent by the animation event when `RunManager.skipLoadingUI` was false (`acs/LoadingUI.cs:225-283`). If `skipLoadingUI` is true on the joiner (default true, `acs/RunManager.cs:133`, possible after a Steam auto-join from the splash, `acs/SplashScreen.cs:121-127`), `LevelAnimationStart` sets the flag itself and **no hold exists**. Any work that must be hidden waits for `Proven(e)`; if proof does not arrive within ~3 s of the joiner's Generated, that work is skipped.

**Release**: send `Net.Rpc(hostAvatar.photonView, "LoadingLevelAnimationCompletedRPC", e.Player)` under the same Once key, from `Tick()`, at the earliest of:

1. All acquired tokens done, plus the largest settle time requested (and at least 1 s after the last death replay sent to the joiner, `PlayerLinks.LastDeathSent`).
2. Hard deadline: `GeneratedAt + Cfg.HoldMaxSeconds` (default 10). **Budget correction**: `GameDirector.SetStart` sets `NetworkManager.loadingScreenTimer = 10` when the joiner enters Start (`acs/GameDirector.cs:541-551`, called from `GenerateDoneApply`, `acs/LevelGenerator.cs:2766-2773`); the "Press Back to exit" prompt appears at 25 (`acs/NetworkManager.cs:209-216`, Back really leaves the room). So the real budget is about **15 s after the joiner's Generated**, not 25 s total. Keep the default at 10 s.
3. Joiner leaves, is Excluded, `e.Attempt` changes, LevelSerial changes, or the host leaves Main: send immediately (or drop on level change).

`Tick()` runs from `JoinTracker.Update`, **not** from the catch-up chain, because a Generated stage can be aborted or never reached (`src/Core/CatchUp.cs:64-80, 129-138`) and `ReleaseHeldStart` does not cover the host avatar (`src/Core/JoinTracker.cs:384-440`).

Changes:

- `src/Host/Steps/Level/LoadingReleaseStep.cs`: in the loop, `if (pv.Owner.ActorNumber == hostActor && HostHold.TryTake(e)) continue;` (do not spend the Once key). Other avatars unchanged.
- `src/Core/JoinTracker.cs`: call `HostHold.Tick()`; record `HostFlagAtEntry` per entry; clear on NewLevel/leave.
- `src/Core/Cfg.cs`: `HoldLoadingForReplays` (bool, true), `HoldMaxSeconds` (float, 10).

Side effects: the joiner's loading screen lasts up to `HoldMaxSeconds` longer, only when something registered work. Nobody else waits. A modded joiner's `LoadingFallback` self-releases 10 s after its own animation (`src/Client/LoadingFallback.cs:12-13`), so keep held work under 10 s.

Live tests: LoadingUI draws above HUD/BigMessage canvases; CutsceneOnly mutes SFX groups (mixer asset, not in code); splash auto-join path falls back cleanly.

### S3. `InstantiateRecorder` (new `src/Host/Cache/InstantiateRecorder.cs`, `[LatePatch]`)

Postfix on `PhotonNetwork.SendInstantiate(InstantiateParameters, bool roomObject)` (`pun/PhotonNetwork.cs:2062-2096`). `SendInstantiateEvHashtable` is a reused static: deep-copy keys 0–9 into `Dictionary<int viewIDs[0], Hashtable>`. Keep only prefabs that carry `ItemVehicle`, `ValuableObject` or `CosmeticWorldObject`. Clear on `JoinTracker.NewLevel`. Used by items 12 and 18.

### S4. `TargetedFanout` helper (src/Core/Net.cs)

Replace one vanilla `RpcTarget.All` send by: targeted send to every non-withheld remote player, then `pv.RPC(method, PhotonNetwork.LocalPlayer, args)` which runs `ExecuteRpc` locally with sender = master (`pun/PhotonNetwork.cs:3414-3419`; same as the local half of All, `:3429-3433`). Rules: build the target list first inside try/catch and return "use original" on error; after the first send, never fall back to the original (no duplicates); only for views with `Group == 0` (targeted sends carry no InterestGroup). Used by items 8, 11, 17.

### S5. `SerializeSplit` (new `src/Host/Barriers/SerializeSplit.cs`, `[LatePatch]`, used by item 9)

Prefix on `PhotonNetwork.SendSerializeViewBatch` (`pun/PhotonNetwork.cs:3702-3711`). Fast path: return true unless a `Suppress(viewId, actors)` entry is active and the batch contains an entry `List<object>` with `[0] == viewId`. When active:

1. Fill the header like the original: `[0] = PhotonNetwork.ServerTimestamp`, `[1] = currentLevelPrefix` or null.
2. Send the full batch with a **new** `RaiseEventOptions{ InterestGroup = batch.Group, TargetActors = others-not-suppressed }` (never mutate the shared `serializeRaiseEvOptions`, `:1206`). Skip if that list is empty; never pass an empty array (`realtime/LoadBalancingPeer.cs:667-675`).
3. Send a copy without the suppressed entry to the suppressed actors, if it still has > 2 elements.
4. Same code (206 if reliable, else 201), same SendOptions; `batch.Clear()`; return false.

Undo: on `Release`, set `view.lastOnSerializeDataSent = null` so the next tick sends a full packet to everyone (`:3816-3822` delta, `:3887-3896` on-change). Never mutate `serializeRaiseEvOptions`. If the patch fails to apply, item 9 refuses to run (expose `SerializeSplit.Ok`).

---

## Item 1. Charging-station crystals and charge bar

**Today**: a vanilla joiner's `ChargingStation.Start` runs from the start room's cached instantiate (`acs/LevelGenerator.cs:1557`) before any stats arrive, so it reads `RunStartStats` defaults (1 crystal, chargeTotal 100, `acs/StatsManager.cs:600-620`). Cached `ChargingStationCrystalBrokenRPC` (AllBuffered, `acs/ChargingStation.cs:943`) then decrement from that wrong base, possibly to 0 → `OutOfCrystalsShutdown`. Nothing re-creates crystals. Listed as one of the 3 "impossible" gaps in `docs/sync-coverage/README.md`.

**Method (room-cache ordering, Primitive 2)**: append one stats entry to the room cache after the per-level wipe and `UpdateLevelRPC`, before the new level's first instantiate. The joiner replays it before the start-room 202, so `Start` reads level-start values; the cached `CrystalBroken` entries then remove exactly the crystals the host lost.

Why the slot is right: `ChangeLevel` runs the `LevelCacheWipe` prefix, then sends `UpdateLevelRPC` OthersBuffered (`acs/RunManager.cs:401-404`), `RestartScene` (`:416`), `OnSceneSwitch` (`:421`, which writes `chargingStationChargeTotal`, `acs/SemiFunc.cs:4339-4342`, and sends vanilla's own unbuffered stats sync, `:4353`). A postfix on `ChangeLevel` lands after all of that and long before generation.

**Implementation**

- `src/Host/Cache/LevelCacheWipe.cs`
  - First line of the prefix: `WipeSentThisCall = false;`. After the wipe `OpRaiseEvent` returns true: `WipeSentThisCall = true;`.
- New `src/Host/Cache/LevelStartStats.cs`: `[HarmonyPatch(typeof(RunManager), nameof(RunManager.ChangeLevel))]`, `[HarmonyPostfix][HarmonyPriority(Priority.Last)][HarmonyWrapSafe]`.
  - Read and clear `WipeSentThisCall` (in a finally). Return unless it was set. Do **not** check `restarting` (RestartScene sets it before the postfix, `acs/RunManager.cs:416`).
  - Require `Net.IsHost`, `GameManager.Multiplayer()`, `!PhotonNetwork.OfflineMode`, `!RunManager.instance.gameOver`, and new level not main menu, lobby menu, tutorial, recording or arena.
  - `pm = PunManager.instance`, view via `pm.photonView ?? pm.GetComponent<PhotonView>()` (`photonView` is only set in `Start`, `acs/PunManager.cs:75-81`), `sm = StatsManager.instance`.
  - Build **one** Hashtable with only `"runStats"` (copy) and `"itemsPurchased"` (copy, drop entries equal to `stripTheseDictionaries` defaults). No `player*` dictionaries: including grab upgrades would make `PhysGrabber.LateStart` exit its wait early with level-start values (`acs/PhysGrabber.cs:1354`).
  - `PhotonNetwork.RemoveBufferedRPCs(viewId, "ReceiveSyncData", new[]{ localActor })` (covers a persistent view that the `{9:false}` wipe would miss).
  - `Net.RpcBufferedOthers(view, "ReceiveSyncData", data, false)`. `finalChunk = false` always: `statsSynced` is unchanged everywhere (`acs/PunManager.cs:1149-1152`), so modded `StatsReceivedFlag` and `ChargingStationDeferStart` behave as today.
- New Generated step `src/Host/Steps/World/ChargingBarStep.cs` (Order 605, next to "Shop and truck"):
  - Skip if `ChargingStation.instance == null`, `SemiFunc.RunIsShop()`, or `RunManager.instance.levelIsShop`.
  - `seg = AccessTools.FieldRefAccess<ChargingStation,int>("lastSentSegment")`. Skip if `seg < 0 || seg > cs.chargeSegments` (−1 would become byte 255 and draw the bar ~6× too large).
  - `Net.Rpc(cs.photonView, "ChargingStationSegmentChangedRPC", e.Player, (byte)seg)`. Needed because `Start` overwrites `chargeTotal`/`chargeFloat` from runStats after the cached segment copy (`acs/ChargingStation.cs:253-270`); the receiver is idempotent and MasterOnly (`:599-612`).

**Result**: joiner crystal count = host count whenever `itemsPurchased[Power Crystal] == ceil(clamped chargeTotal / 10)` at level start, which vanilla keeps true (purchase adds +1 crystal and +17 charge, `acs/ExtractionPoint.cs:3006-3016`; each break happens when count > ceil(T/10), `acs/ChargingStation.cs:500-509`). Either dispatch order of the cached breaks (before or after `Start`) gives the same count under that invariant.

**Side effects**: players in the room receive the entry live once, at the level change, with the values they already have (dictionaries cleared and refilled inside one RPC, `acs/PunManager.cs:1135-1147`; unknown keys skipped, `:1137`). No currency, spawn or visual change. Two cached events per level.

**Residual / known limit**: more than 10 crystals bought, or stats edited by a save or another mod, can show extra crystals on a vanilla joiner (cannot be corrected: crystals are never re-created, and a targeted break plays its effect). If the RPC dispatches before the new PunManager's `Start`, it throws (caught per command, `pun/PhotonHandler.cs:164-188`) and the joiner falls back to today's behaviour.

**Live tests**: no "PhotonView does not exist" warning for `ReceiveSyncData` on a vanilla joiner; crystal count matches after the host broke crystals in the level; players already in the room see no change.

Keep `src/Client/ChargingStationFix.cs` for modded joiners. Update the README gap list.

---

## Item 2. Triggered wizard broom

**Proof of wiring** (prefab data, checked with UnityPy on `REPO_Data/resources.assets`): both "Valuable Wizard Broom" prefabs have `PhysGrabObjectImpactDetector.onBreakHeavy` with one persistent call to `WizardBroomValuable.TrapActivate` (mode Void, RuntimeOnly). Every impact event and every other break event is empty. `breakLevelHeavy` is an unassigned internal int (= 0, `acs/PhysGrabObjectImpactDetector.cs:181`).

**Method**: targeted `BreakRPC` (MasterOnly; runs on every client, `:979-1055`). With `_loseValue = true` it invokes `onBreakHeavy` for a valuable (`:1017-1050`), which swaps box for broom locally. `valueLost = 0` changes nothing.

**Implementation** (`src/Host/Steps/Objects/GimmickSyncTraps.cs`, inside `GimmickSyncTrapsStep`, Order 770):

- New host-only Harmony prefix+postfix on `WizardBroomValuable.TrapActivate`: if `trapTriggered` went false→true, `WorldClock.Mark(__instance, "broomTrigger")`. The existing `"trapStart"` clock never fires for brooms (`acs/WizardBroomValuable.cs:221-235` does not set it).
- For each broom with `trapTriggered` on the host and not `GimmickSync.ReachedGenerated(e, WorldClock.At(w, "broomTrigger"))`, and only for joiners not known to run the mod:

```csharp
if (StickyUtil.Live(w) && w.trapTriggered && e.Once($"BroomBreak:{level}:{e.Attempt}:{viewID}"))
    Net.Rpc(w.GetComponent<PhysGrabObjectImpactDetector>(), "BreakRPC", e.Player,
            0f, w.GetComponent<PhysGrabObject>().centerPoint, 0, true);
```

Order 770 is after the item-value step (300), so the joiner's value already equals the host's and the popup reads "-$0".

**Side effects** (joiner only): box-break sound, smoke, plank particles, short camera shake within 6 m, eye glances, "-$0" popup only within 10 m. The joiner sends nothing over the network (`BreakEffect` is local, `:1057-1115`). No hold needed: the effect is a short 3D sound where the broom is. Repeats are no-ops apart from sound (TrapActivate guard, `acs/WizardBroomValuable.cs:223`). Do not use `Impact*RPC` (those events are empty on this prefab).

---

## Item 3. Other players' death-head cosmetics ([30], E-P6)

**Today**: the owner's cached `SetupCosmeticsRPC` / `SetupColors*RPC` on the head replay before the joiner's head is set up; while `deathHead.setup == false` the receiver checks the sender against the **head view's** owner, which is the host (`acs/PlayerCosmetics.cs:1009-1063`), so the owner's copy is rejected.

**Method (Primitive 2)**: when the host accepts an owner's head cosmetics, it appends its own copy with the same args. Before setup, the owner's copy is rejected and the host's passes; after setup, the reverse. Same values either way. No ownership lend.

**Implementation**: new `src/Host/Steps/Players/DeathHeadCosmeticsCache.cs`, host postfixes on `PlayerCosmetics.SetupCosmeticsRPC(int[], bool, PhotonMessageInfo)`, `SetupColorsRPC(int[], PhotonMessageInfo)`, `SetupColorsAllRPC(int, PhotonMessageInfo)`.

- Proceed only if: `Net.IsHost`; `pc.deathHead != null && pc.deathHead.setup && pc.deathHead.playerAvatar != null`; not a menu avatar; `info.Sender != null && !info.Sender.IsLocal`; `info.Sender == pc.deathHead.playerAvatar.photonView.Owner` (re-derive vanilla's acceptance, so a rejected call is never laundered); `pc.photonView.IsMine`.
- Cosmetics: `RemoveBufferedRPCs(viewId, "SetupCosmeticsRPC", host)` then `Net.RpcBufferedOthers(pc.photonView, "SetupCosmeticsRPC", (int[])arr.Clone(), forced)`.
- Colours: remove both `"SetupColorsAllRPC"` and `"SetupColorsRPC"` (host only), then re-send the method the owner used.
- `OnPlayerLeftRoom(owner)`: the same host-filtered removals for that owner's head (never a null method name: that would also remove `SetupRPC`).

The owner's own re-send calls `RemoveBufferedRPCs(view, method)` with no sender filter (`acs/PlayerCosmetics.cs:722-727, 899-912`; `pun/PhotonNetwork.cs:3338-3360`), which also removes the host copy; the host postfix re-appends behind it.

**Side effects**: in-room clients reject the live copy silently (OwnerOnly against the avatar view after setup; logged only in debug, `acs/SemiFunc.cs:3993-4008`). A host copy accepted before the head's `Start` can NRE in `UpdateParticleColors` (`acs/PlayerDeathHead.cs:1338-1355`) after colours are already applied; the particle gradient stays default.

**Keep** `DeathHeadCosmeticsStep` (Generated 160, lend-based) as the always-run fallback: it fixes the case where the cache replay is split across a `setup` flip (both copies rejected) and restores the particle gradient. Expected effect: the fallback almost never changes anything.

---

## Item 4. Joiner's own max HP and saved health ([6]/[9])

**Proof the original cannot run**: `PlayerHealth.Fetch` is private and only started from `Awake` under `!RunIsLobbyMenu()` (`acs/PlayerHealth.cs:127-130`). The joiner's avatar is instantiated in `NetworkManager.Start` (`acs/NetworkManager.cs:79`), before any network message of the scene is dispatched, so `levelCurrent` is still the lobby menu.

**Result already reproduced** by `src/Host/Barriers/JoinerHealthStep.cs` (Generated 90): targeted `UpdateHealthRPC(hp, max, false, false)` (MasterAndOwnerOnly). With `healthSet == false` it sets `maxHealth`, `health`, `healthSet` and calls `SetPlayerHealth` (`:505-516, :544`): the same end state as `Fetch`.

**Improvement** (closes the 100/100 window between the joiner's Generated and Generated+1 s): new InScene step `Players.OwnHealthEarly`, Order 850 (after Stats 100, before LoadingRelease 900).

- Never block: wait for `a.steamID` at most ~2–3 s (it usually arrives just after InScene, because `AddToStatsManagerRPC` comes from `PlayerAvatar.Start`, `acs/PlayerAvatar.cs:421, 509`, after `NetworkManager.PlayerSpawnedRPC`, `acs/NetworkManager.cs:96`). If missing, return.
- Compute exactly like `Fetch` from the host's stats: `max = 100 + GetPlayerMaxHealth`, `hp = GetPlayerHealth` (min 1), clamp, arena → max.
- Send **only to the joiner**: `Net.Rpc(h.photonView, "UpdateHealthRPC", e.Player, hp, max, false, false)`. Do **not** touch the host copy or broadcast to others (a carried-over joiner may run vanilla `Fetch`, whose `effect=true` broadcast would otherwise flash green on copies that already had `healthSet`).
- Once key `ownhp-early:{level}:{viewID}`. Change the existing step's key to `ownhp:{level}:{viewID}` so a stale-scene avatar (#8) still gets the Generated fallback.

Never correct max HP with `TesterUpgradeCommandRPC "Health"` (local Heal/Hurt, `acs/PunManager.cs:735-754`). `src/Client/JoinerHealth.cs` stays as an inert fallback.

---

## Item 5. Loading screen release (P6 / `LoadingFallback`)

**Finding**: the gap is already closed host-only. Every avatar flag a vanilla joiner waits on is delivered by `LoadingReleaseStep`, `AvatarStartPatch.ReleaseForOtherJoiners` (`src/Host/Spawn/AvatarStartPatch.cs:50-75`, immediate in Main) or `JoinTracker.ReleaseHeldStart`, all under `P6:{level}:{viewID}`. Reliable relay ordering means the joiner always has the view before the lend arrives.

**Optional hardening** (bounded re-send watchdog, for lost sends or Once keys spent on a failed send):

- Add `OwnLoadDoneAt` per entry (set in `TrackLoadingDone`).
- In `JoinTracker.Update`: fire for entry `e` when `e.Phase in [InScene, Joined)`, same level, level/shop/arena, host in Main, `!HostHold.Holding(e)`, and `(now - OwnLoadDoneAt > 6 s)` or (no own done and `now - GeneratedAt > 20 s`); at most 2 rounds, 10 s apart, before the Joined timeout.
- Round: for each host `PlayerList` avatar with host `levelAnimationCompleted == true`, ViewID ≠ 0, owner ≠ joiner: host-owned → `Net.Rpc`; others → only if `Net.LendSafe(pv) && !JoinTracker.IsPending(pv.Owner)` (call it explicitly; `RpcAsOwner` exempts this method from LendSafe, `src/Core/Net.cs:77,99`), then `Net.RpcAsOwner`. Do not read or spend Once keys.

Do **not** key P6 by `e.Attempt`: the other release paths share the key without Attempt.

Not possible from the host: releasing a joiner whose **own** avatar never completed its animation (lending the joiner its own view flips its `IsMine`), or an avatar the host does not have.

---

## Item 6. Other clients waiting at the ModulesReady barrier (#13)

**Proof that only removal works**: every client's `Generate` sends `ModulesReadyRPC` AllBuffered and then loops on `PlayersReadyCheck(ModulesReadyPlayerList)` over `currentRoom.Players` (`acs/LevelGenerator.cs:512-517, 2786-2802`). The list gains only `_info.Sender` (`:2862-2870`), which the server stamps (`pun/PhotonNetwork.cs:4077-4082`). A lend does not help (the check is the sender, not ownership), a fake Leave (254) would remove the host everywhere (`realtime/LoadBalancingClient.cs:1966-1978`), `CloseConnection` is ignored (`pun/PhotonNetwork.cs:1136, 4112-4114`). Blocked vanilla clients skip `EnvironmentDirector/PostProcessing/LevelMusic/ConstantMusic.Setup` (`acs/LevelGenerator.cs:519-522`) and play without fog/music. The only host lever is a kick (event 123, `acs/NetworkManager.cs:405-415`).

**Method A (recommended): in-level blocker kick**, in `src/Core/JoinTracker.cs` `Update`, next to `ReleaseHeldStart`:

- Config: `Cfg.KickBlockingJoiner` (true), `Cfg.BlockingGraceSeconds` (25).
- Condition for entry `e`, all true: `e.Excluded` (current flag); `e.CarriedOverLevel` (it was in the room when this level's Generate started); `e.ModulesReadyLevel != LevelSerial`; `!lg.ModulesReadyPlayerList.Contains(e.Player)` (the host's list matches every client's, same AllBuffered RPCs); `lg.Generated` or `lg.State > ModuleSpawnRemote`; not restarting, not lobby menu.
- First time true: `e.BlockingSince = now` (reset to −1 when false and on NewLevel). After the grace: `if (e.Once($"held:{LevelSerial}")) Net.Kick(e.Player, "timed out and blocking every client's level setup")` (shared key with `ReleaseHeldStart`, so one kick per level).
- Waiters re-check every frame and release on the server's Leave event. The late Setups make fog and music pop in once.

**Method B: decouple the gate predicate** (`src/Host/Gate/GateController.cs`): add `JoinTracker.AnyUnreported => entries.Any(e => e.ModulesReadyLevel != LevelSerial && e.Phase < ModulesReady)` and close the room on it **regardless of `OneJoinerAtATime`** (today the check is only applied when that option is on, `GateController.cs:108`, so turning it off lets new joiners hang behind a non-reporter). Optionally kick such an entry after `Cfg.KickUnreportedAfterSeconds` (60) only when it is the sole reason the room is closed.

**Method C (optional, best effort): nudge**: for an entry with `SceneLevel == LevelSerial`, `ModulesReadyLevel != LevelSerial`, host Generated > 5 s, send up to 3 times, 3 s apart, targeted: `GameEventSetRPC((int)currentGameEvent)`, `AllPlayerSpawnedRPC` (NetworkManager view), `ModuleAmountRPC(ModulesSpawnedTarget)` (LevelGenerator view). All are MasterOnly and idempotent (`acs/NetworkManager.cs:124-139`, `acs/LevelGenerator.cs:2873-2880`). Only cures stalls at `AllPlayersReady` and `moduleAmountReceived`; never re-send `ModuleConnectionSet(Mega)RPC` (inverts walls, `src/Host/Steps/Level/ModulesStep.cs:13-17`).

**Method D (optional, medium): hold the host at its own barrier** so nobody diverges: in `ReadyRelaxers.LevelPlayersReady` add `LevelGenerator __instance`; for the ModulesReady list only, when another non-blocker client is waiting, return vanilla false for up to ~8–10 s; then kick blockers, keep false until their `OnPlayerLeftRoom`, with a 5 s cap after the kick. Do not depend on JoinTracker timeouts here (they pause while `AwaitingHostGenerated`).

**Rejected**: kicking at `ChangeLevel` (removes recoverable slow joiners), forcing `ModuleAmountRPC(0)` early (joiner continues with missing walls and wrong navmesh), any GenerateDone tricks.

**Later change**: `ModuleAmountRPC(0)` is now sent as a last resort, 16 s after the module replay finished (`JoinTracker.ReleaseStuckBuild`). The objection holds only when the 0 overtakes connection RPCs, and it cannot: one sender's reliable RPCs are handled in order. So a slow joiner has run every connection by then and nothing changes for it. Only a joiner that really lost one enters with that room unfinished, instead of waiting until it leaves or is kicked.

---

## Item 7 (shared). See S2 `HostHold`. Items 8, 9, 10, 12 and 13 register work with it.

---

## Item 8. Extraction: map floors of used points (G-map-3) and the taxReturn counter ([22])

**Root facts**:

- `mapInactive` is touched only by `StateActive`'s stateStart (`acs/ExtractionPoint.cs:500, 1736-1742`). `StateComplete` hides `mapActive`, shows `mapUsed` (`:2771-2782`, unguarded); `MapHideOnStart` hides `mapActive`/`mapUsed` but never `mapInactive` (`:629-652`). So a Complete-only replay leaves the inactive floor drawn.
- `StateSetRPC` only stores `stateSetTo` (`:2949-2972`); `Update` applies it after the state methods (`:1580-1623`). Two RPCs in one dispatch: the first is lost.
- A client's `taxReturn` is written only at `:1735` (Active, false), `:2053` (Surplus, `counter != points-1`), `:2317` (Cancel), `:2545` (tube hit). TaxReturn counts at `:2721`; Complete counts only if `!taxReturn` (`:2787-2811`). The counter is local and only increments (`acs/RoundDirector.cs:235-242`). A joiner that sees a live TaxReturn with a stale flag counts twice and can never be repaired.
- `StateSet` is the only sender of `StateSetRPC` and is master-only (`:2928-2947`).

**Method**: (a) withhold live `StateSetRPC` from pending vanilla joiners until their extraction catch-up has rebuilt state in the right order; (b) replay used points as Active → Complete behind the loading hold; (c) make the joiner's flag equal the host's for the in-progress point.

**Implementation**

1. **Withhold** (new `src/Host/Steps/World/ExtractionWithhold.cs`): transpile `ExtractionPoint.StateSet`, replacing only `photonView.RPC("StateSetRPC", RpcTarget.All, newState)` with `ExtractionWithhold.Send(this, newState)`. If the IL pattern is not found, do not patch (log). `Send`:
   - If no actor is withheld, or `isShop`, or `photonView.Group != 0`: original `RpcTarget.All`.
   - Else `TargetedFanout` (S4): every remote player not withheld gets a targeted copy; the host gets `pv.RPC("StateSetRPC", LocalPlayer, newState)`.
   - Withheld set: actor added at `OnPlayerEnteredRoom` (non-shop level, joiner not known modded); released per point inside the catch-up action that sends that point's last replay, or when the catch-up step ends, aborts, times out or the actor leaves. On release-without-step, send the point's current state as today.
   - Only `StateSetRPC` is withheld. `ExtractionPointActivateRPC`, `ExtractionPointsUnlockRPC`, `ExtractionCompletedAllRPC`, `HaulGoalSetRPC` stay live (harmless or replayed).
2. **Clock**: in `WorldExtractionStep` (`src/Host/Steps/World/RoundSteps.cs`, Order 220) use a local `Seen(e, t) = WorldSync.SeenLive(e, t) && t < e.WithholdStart` for `LastStateAt`, `CompletedAt`, `LastActiveAt` only (activation and all-completed clocks unchanged).
3. **Used points (vanilla joiner)**:
   - Wait until `max(stateSetAfter, paintedAfter)` (`paintedAfter` = joiner Generated + 1.2 s; guarantees `MapHideOnStart` has run; otherwise Active then `MapHideOnStart` leaves **no** floor).
   - If `HostHold.Proven(e)` and `!SemiFunc.GameEventIsHalloween()`: register `HostHold.Acquire`; send `StateSetRPC(Active)` to every listed point in one action; wait 0.5 s realtime; send `StateSetRPC(Complete)` to each. If both land in one dispatch, Complete wins: today's result.
   - Otherwise send Complete only (today).
   - `HostHold.Done(token, 3.5 s)` (covers Complete's 3 s `CurrencyUI.Show` loop, `:2848-2852`).
4. **Point in Extracting / TaxReturn** when the step runs: do not replay it. Yield frames (cap ~15 s, longer under Halloween `ExtractionWait`) until the host point is Complete (then treat as used point, step 3) or fell back to Active (then step 5). Abort only on level change.
5. **Point in Active / Success / Surplus / Warning** (non-shop, not Halloween):
   - Always send `ExtractionPointActivateRPC` (if needed) and `StateSetRPC(Active)` (resets the joiner's flag to false).
   - Wait ≥ 0.5 s, then each frame re-read the host: if host `taxReturn` (private, via publicizer) is false: stop. If true and state is Surplus/Warning with `stateTimer >= 1 s`: send `StateSetRPC(Surplus)` and stop (its own test at `:2051` now uses a correct counter, so it reproduces the host flag). If the host reached Extracting: wait until the private `tubeHit` is true before sampling. Never replay Warning/Success after Surplus.
   - Then `ExtractionPointSurplusRPC(rd.extractionPointSurplus)` **including 0** (the joiner never runs `SpawnTaxReturn`'s local zeroing, `:2186`).
6. **Halloween**: skip the Active pre-roll; optionally the silent-Active trick (Warning then Active in **one** yielded action; `cancelExtraction` via `:2964-2967`) for in-progress points only.

**Side effects** (joiner only, behind the hold): activation jingle, button sound, EXTRACTION ACTIVATED message for < 1 s, tube motion. Other players get identical RPCs as targeted sends. **Residual**: Active turns the point's extraction `roomVolume` on (`:1761`), only Extracting's stateEnd turns it off (`:2629`). Gameplay readers of that volume are master-only; locally it changes reverb/ambience and can, only if the extraction volume does not overlap the module's room volume (prefab data), give one local scouting bonus (`acs/RoomVolumeCheck.cs:120-132`). `roundPointsScouting` is only written/reset, never read (`acs/ProgressionManager.cs:9, 54`; `acs/PhysGrabber.cs:3195-3199`), so it has no gameplay effect. Without a proven hold, the joiner sees and hears the pre-roll: then skip it.

**Effort**: medium. **Live tests**: transpile matches; floors after the joiner joins during a completed level; counter after joining during Surplus/Extracting; modded joiners unaffected (`ExtractionMapFix` still decides from what it saw).

---

## Item 9. Explored-room map fog (W16, one of the 3 "impossible" gaps)

**Why it is reachable**: on the joiner, `RoomVolumeCheck.CheckSet` runs for **every** avatar and calls `SetExplored` when all overlapped volumes share one MapModule (`acs/RoomVolumeCheck.cs:114-128`); scouting points only for `player.isLocal` (`:128`). For a remote avatar it uses `playerAvatarCollision.Collider` (`:172-185`). `PlayerAvatar.SpawnRPC` is MasterOnly and, on a non-owned avatar, snaps rb, transform, client position and visual position without touching anyone's PlayerController (`acs/PlayerAvatar.cs:1510-1541`). So the host can walk **its own avatar's copy on the joiner** through explored rooms. The host's own 25 Hz stream (`acs/NetworkManager.cs:80-81`, applied at `acs/PlayerAvatar.cs:2254`, no smoothing `:864-868, 799-802`) would undo each teleport within 40 ms, so it is suppressed for that joiner (S5).

**Preconditions** (checked when the tour starts; otherwise skip, today's behaviour):

- `SerializeSplit.Ok`, `Cfg.FogTour` on, RunIsLevel, `HostHold.Proven(e)` and joiner Generated ≥ 0.6 s ago (checks start at Generated + 0.5 s, `acs/RoomVolumeCheck.cs:188-194`).
- Host avatar alive, not `isDisabled`/`deadSet`, not tumbling (tumble capsule is used instead, `:160-171`), not in a seat or vehicle (`ItemVehicle.GetVehicleForPlayer == null`), not `CollisionGrounded.physRiding` (`acs/PlayerAvatarVisuals.cs:286-308` would pin the position).
- Host avatar view `Group == 0`, `Synchronization != Off`.
- `!RoundDirector.instance.allExtractionPointsCompleted` (TruckScreenText reads remote `inTruck`, `acs/TruckScreenText.cs:375-401`).
- Extraction safety: host `TruckDoor.instance.introActivationDone` and its nearest point is locked or not Idle, and the World.Extraction catch-up has already run for the joiner. Otherwise the joiner's own `TruckDoor` (`acs/TruckDoor.cs:62-80`) may call `OnClick` and send `RequestExtractionPointActivation` when the toured avatar leaves the truck.
- At least one valid point.

**Implementation** (new `src/Host/Steps/Map/FogTourStep.cs`, Generated Order 845, plus S2 and S5):

1. **Points** (host): for each `Module` with an explored `RoomVolume` (`rv.Explored`, not Truck/Extraction/StartRoom; fix the G-map-1 host filter first so destroyed MapModules are not skipped), skip modules another non-joiner avatar stands in now. Candidate: box-collider centre (`TransformPoint(center)`), raycast to floor, on navmesh (`NearHostSpawn.IsSafe/HasRoom`). Validate exactly as the joiner will: `off = col.transform.position - avatar.transform.position`; `SemiFunc.CapsuleColliderGetWorldPoints(col, cand + off, ...)`; `Physics.OverlapCapsule(..., LayerMask.GetMask("RoomVolume"))`; every hit resolves (`GetComponentInParent<RoomVolume>`) to the same Module; also pass with a 0.5 m shrunk capsule; no overlap with players/phys objects (`SemiFunc.LayerMaskGetPlayersAndPhysObjects`); nothing within 4 m of an armed `ItemMine`. Order nearest to the joiner's spawn; cap to `floor(min(8, HoldMaxSeconds - 2) / 0.3)` points.
2. **Start**: `token = HostHold.Acquire(e, "fog")`; set `hostView.lastOnSerializeDataSent = null`, wait 2 serialize ticks (~0.1 s, fresh non-riding base), then `SerializeSplit.Suppress(hostViewId, e.Actor)`.
3. **Tour**: for each point `Net.Rpc(hostAvatar.photonView, "SpawnRPC", e.Player, P, Quaternion.Euler(0, yaw, 0), false)`; resend once at mid-dwell; dwell 0.3 s realtime. Abort on joiner leave, LevelSerial/Attempt change, host death/tumble/riding/seat, master switch, deadline.
4. **Undo (always, in a finally)**: `SpawnRPC` to the joiner with `PlayerController.instance.transform` pose (also resets `spawnPosition`/`visualPosition`); `SerializeSplit.Release`; `hostView.lastOnSerializeDataSent = null`; `HostHold.Done(token, 0.3 s)`.
5. **Guard**: during the tour + 1 s, drop `RoundDirector.RequestExtractionPointActivationRPC` from that joiner. That RPC has no `PhotonMessageInfo`; capture the sender with a `[ThreadStatic]` set in a `PhotonNetwork.ExecuteRpc(Hashtable, Player)` prefix (`pun/PhotonNetwork.cs:2654`) and check it in the existing `ExtractionRequestGuard` prefix (`src/Host/Spawn/ExtractionActivationGuard.cs`). Note that guard is off when FixesPlus' `ExtractionSoftlockFix` is on (`:36, 50`), so the TruckDoor precondition above is mandatory.

Keep `MapExploredStep` (850) and `ModChannel` kind ExploredRooms for modded joiners.

**Side effects**: only the joiner's copy of the host moves, behind the loading screen; other players' stream is unchanged (same data, sent with `TargetActors` instead of Others for group 0). Joiner-local only: the host's voice position follows the avatar (`acs/PlayerAvatar.cs:826-837`), LightManager flicker bursts, AmbienceBreakers room choice, `EnemyDirector` action counter (cannot reach its threshold in 8 s), possible depenetration of the joiner's local copies of physics objects (corrected by the master's stream). Master-gated triggers (`AnimatronicOneShotScare.cs:55`, `BreakableFloorTrigger.cs:14`, `DeathPitForce.cs:21`, ...) do nothing on the joiner; `TrapColliderScript` is isLocal-gated. No scouting points (avatar not local). The host cannot confirm which rooms the joiner revealed.

**Cost**: up to ~8 s longer loading screen for that joiner. **Unverifiable from code**: avatar view's Synchronization mode and observed components (read at runtime), `CollisionTransform` parenting (keep the 0.5 m margin), mixer muting.

**Rejected variants**: forged 201/206 avatar entries (byte-level layout, pooled buffers, `SemiNetPackedStream` reuse corrupts the host's real broadcast); touring another player's avatar (its owner's stream cannot be filtered by the host; only probabilistic spam); touring the joiner's own avatar (broadcast to everyone, triggers master-side traps, scouting points); room-cache replay (all avatars are pinned to `spawnPosition` before Generated, `acs/PlayerAvatar.cs:721-733`).

---

## Item 10. Dead player as a standing ghost / alive voice ([43])

**Root cause**: the host's `PlayerDeathHead.Setup` buffers `SetupRPC(steamID)` OthersBuffered (`acs/PlayerDeathHead.cs:396-418`). If `SetupSteamIdWait` timed out (`src/Host/Spawn/SetupSteamIdWait.cs:27-31`) the id is empty/null. A receiver with no match runs `SetActive(false)`; a null id matches **any** avatar whose id is not yet set, cross-linking the wrong player (`:1786-1803`). Every later joiner replays the bad entry. Without a linked head, `PlayerDeathRPC` cannot complete on the joiner (throws at `playerDeathHead.Trigger`, `acs/PlayerAvatar.cs:1644`), so the replay is skipped and the ghost stays.

**Method (fix the cache at the source)**:

1. `src/Host/Spawn/SetupSteamIdWait.cs` (death head only): never run the vanilla enumerator with an empty id. After the 20 s, keep polling every 0.2–0.5 s while the avatar exists, same `LevelGenerator.Instance`, id empty, **and** the avatar is not `deadSet`/`isDisabled`. Break-out: if the player dies while id-less, run vanilla now (keeps the host's head working; its triggered teleport is setup-gated, `:463-485`) and mark the head `BadSend`. Tumble keeps today's timeout.
2. Repair (new postfix on `PlayerAvatar.AddToStatsManagerForced`, `acs/PlayerAvatar.cs:594-606`, and in `RecordDeathHeadSetup`), only when `PlayerLinks.Hooked`, a recorded sent id exists and differs from the now non-empty `a.steamID`:
   - Alive player, head not triggered, `head.photonView.IsMine`: **make-before-break**. `PhotonNetwork.Instantiate(PlayerDeathHeadPrefab.name, physDisabledPosition, identity, 0)` (exactly `acs/LevelGenerator.cs:688-692`, not `PlayerSpawn`, which re-sends `SpawnRPC` to All), set `newHead.playerAvatar = a; a.playerDeathHead = newHead`. Wait until its SetupDone is recorded with the correct id, then `PhotonNetwork.Destroy(oldHead.gameObject)` (removes the old 202 and its buffered `SetupRPC`, `pun/PhotonNetwork.cs:3110-3175, 3321-3325`).
   - Dead player: `RemoveBufferedRPCs(head.ViewID, "SetupRPC", host)` then `head.photonView.RPC("SetupRPC", RpcTarget.OthersBuffered, a.steamID)`; record `RepairedAt`.
3. `src/Host/Steps/Players/PlayerLinks.cs`: per-joiner `HeadLinked(a, joiner)`: true if the global test passes and, when `RepairedAt` exists, the joiner's `OnPlayerEnteredRoom` is later than `RepairedAt + max(0.5 s, 2 × ping)`. Only joiner-targeted sends (`PlayerStateStep.Death`, `DeathHeadStep`) use it; `RejoinDeath.Kill` and other broadcasts keep the global test. Clear per-joiner flags on NewLevel.

Then the existing `PlayerStateStep` (`SpawnRPC`, `PlayerDeathRPC(-1)`) completes vanilla `PlayerDeathDone` on the joiner: avatar hidden, voice to the dead mixer (`acs/PlayerAvatar.cs:1603-1646`).

**Fallback** (no provable link for this joiner): park the ghost. In `PlayerStateStep.Death`'s `!HeadLinked` branch, if `a.deadSet`: `Net.Rpc(a.photonView, "SpawnRPC", e.Player, AssetManager.instance.physDisabledPosition, a.transform.rotation, false)` and record `(viewID, actor)` in `Parked`. A dead owner's view does not serialize (`RunViewUpdate` skips inactive views), so it stays at y=3000 with its voice and name tag. **Mandatory undo**: host postfix on `PlayerAvatar.ReviveRPC` → `SpawnRPC` back to the live pose for each parked joiner (covers the send/revive race). Clear on level change/leave. Prefer sending before the P6 release (`HostHold`). Live test: voice rolloff is Linear or zero-tailed Custom (silent at 3000 m).

**Optional, medium**: for a joiner that already holds a disabled copy, targeted 204 + 202 re-instantiate of the head with the same view ids, then targeted `SetupRPC`, then the death chain after ≥ 0.5 s (see Primitive A8). Only under hold.

---

## Item 11. Clown warning count

**Fact**: `WarningCount` is private, starts at 2 (`acs/ClownTrap.cs:47`), is not serialized, and only decreases at the end of a full touch cycle on the receiver (`:106-136`); `TrapActivate` ignores touches while `trapTriggered` (`:202-226`). Only the master sends `TouchNoseRPC` (`:233-243`, MasterOnly `:245-252`).

**Method**: the host decides which touches each player receives, so a pending joiner's count is known exactly (2), then replays exactly the touches the host applied.

**Implementation** (`src/Host/Steps/Objects/GimmickSyncTraps.cs`, new prefix class `ClownTouchFanout`):

1. Prefix `ClownTrap.TouchNose` (master, multiplayer, respects `__runOriginal`): compute `applied = !trapTriggered && !CountDownActive`. Use `TargetedFanout` (S4): local `TouchNoseRPC` to the host, targeted to every remote player that is not gated. Use targeted fan-out whenever the room is joinable or any JoinTracker entry exists (closes the window where a joiner is on the server before the host's `OnPlayerEnteredRoom`); otherwise run vanilla. If the host clown is `trapTriggered`, also skip actors in the per-clown `CaughtUp` set (avoids "a touch the host ignored lands on an idle client").
2. Gate: actor gated for every clown of the level from entry creation (and for carried-over entries at NewLevel) until the clown coroutine releases it. Clear on leave/NewLevel.
3. Catch-up (replace `GimmickSyncClownsStep`, Order 772), always started, owns the gate, releases in a finally. Model `jc = 2`. Every 0.1 s: host target `h = WarningCount − (trapTriggered && !CountDownActive && WarningCount > 0 ? 1 : 0)`. If the host is counting down: no replays, keep the gate until destroyed. If `jc > h && jc > 0` and host idle and the model says joiner idle (`last + (1/ArmRaiseSpeed + 1/HeadSpinSpeed)/timeScale + 1 s`): send one `Net.Rpc(clown, "TouchNoseRPC", e.Player)`, `jc--`. When `jc == h` and both idle: release, add to `CaughtUp`. MaxWait ~30 s then release (safe because of the gate in step 1).
4. Modded joiners: same gate, no replays; send the existing `ModChannel` SubClownCounts write once the host is idle, then release.
5. Delete `SurelyMissed` / `EnteredAt` logic.

**Invariant**: the joiner only receives touches the host applied, so it can never be below the host (never an early local blast; damage is owner-applied, `acs/PlayerHealth.cs:401`). A hitch can only leave it higher (today's symptom). Enemy investigation is master-only (`acs/Trap.cs:51-78`). Replays are seen/heard by the joiner only.

**Rejected**: re-creating the clown with 204+202 to reset to 2 (large effort, valuable state lost); buffered touches (collapse into one under `trapTriggered`, replay before `Start`).

---

## Item 12. Wrecked vehicle

**Proof the existing copy cannot be wrecked silently**: effects are skipped only if `vehicleExistenceTimer < 3` or index < 0 (`acs/ItemVehicle.cs:6562-6564, 6604-6631`). The timer only grows in `Update` (`:1620, 3106-3109`); nothing resets it. A joiner's cached copy is long past 3 s; a last-stage RPC would spawn `explosionScript.Spawn(pos, 1.5f, 100, 200, 45f)` that can hurt the joiner's own player.

**Method**: destroy the joiner's stale copy locally and re-create it for that joiner only, then set battery 0 and the last stage within the 3 s window. Every arrival order is silent: battery before `Start` → `Start` takes the last stage through the explosion-free `SetDestructionStateLocal` (`:2704, 6334-6367, 6435-6513`); stage before `Start` → index −1; both after `Start` → timer < 3.

**Implementation** (new InScene step `src/Host/Steps/World/VehicleWreckRebuildStep.cs`, Order 460; requires S3; config `Cfg.VehicleRebuild`, policy exception 2):

For each `ItemVehicle v` where `ValuableItemSync.Wrecked(v)`, vanilla joiner, and none of: `ArenaRace.instance`, seated player, grabbed (`playerGrabbing.Count > 0`), `StickyUtil.SeenLive(e, v, VehicleWreckRecord.Key)`, no recorded hashtable, child PhotonView with a different `InstantiationId`, not a master-owned room view, joiner not in a valid InScene state. Yield **one** action (re-check conditions inside) that sends, in this order, reliable channel 0, uncached:

1. `Net.RawEvent(204, new Hashtable{{(byte)0, pv.ViewID}}, e.Player)` (no sender check, local remove, `pun/PhotonNetwork.cs:4168-4181, 3090-3149`).
2. `Net.RawEvent(202, copy, e.Player)` with the recorded keys 0, 3, 4, 5, 7, 8, 9 and key 1/2 = current pose, key 6 = `PhotonNetwork.ServerTimestamp` (`:1950-2052`; `MultiplayerPool` vehicle paths are not spare paths, so no "module copy" throw).
3. `Net.Rpc(v.itemBattery, "BatteryFullPercentChangeRPC", e.Player, 0, false, 0f, false)` (silent, `acs/ItemBattery.cs:603-617, 672-678`).
4. `Net.Rpc(v, "ChangeDestructionStateRPC", e.Player, v.destructionStates.Length - 1)`.

Then mark `(actor, viewId)` handled: `WorldItemStickyStep` (`src/Host/Steps/World/ItemSteps.cs:76-90`) must skip its last-1 replay for it (a step down repairs the vehicle with the comeback particle, `:6637-6675`), and the `ModChannel` WreckedVehicles send is dropped for that joiner. Later Generated steps (battery 510, seats 130, W15 999) target the new copy by view id.

**Side effects**: joiner only, behind its loading screen; stale-copy `OnDestroy` only touches its own mesh/impact transforms and empty seats. Lost on the new copy: value and instance name (the vanilla joiner never had them either). A dead entry stays in `ItemManager.spawnedItems` (readers null-check). **Do not** move the room-cache 202 at wreck time (would break later joiners if the mod's host stops). Live tests: no explosion/sound; wreck shown, box hidden; no NRE; vehicle follows host serialization; a later charging-station repair shows normally.

---

## Item 13. Popped blender

**Fact**: cap, cap collider and bill soup are hidden only in `StatePop`'s stateStart, which always plays `particleScriptExplosion.Spawn(.., 0.5f, 0, 0, ..)` (big explosion sound incl. Global variant, `acs/ParticleScriptExplosion.cs:64-75`) plus capPop/blast (`acs/BlenderValuable.cs:319-338`). The `money` mesh and `moneyBot` scale change only after ~12 s of Active with the blade hurt collider on (`:76, 94-98, 178-238`).

**Method (partial, default)**: under `HostHold`, send Pop then the empty state, about 0.4 s apart.

**Implementation** (new Generated step `src/Host/Steps/Objects/BlenderPopStep.cs`, Order 351, early in the stage):

- For each blender with host state `IdleEmpty`/`ActiveEmpty`, not `SeenLive(BlenderState)`, not grabbed, joiner spawn > 4 m from `explosionCenter` and blade, vanilla joiner, `HostHold.Proven(e)`, and the joiner's estimated loading time leaves room in the 15 s budget: `token = HostHold.Acquire`.
- `Net.Rpc(b, "SetStateRPC", e.Player, BlenderValuable.States.Pop)`; wait 0.4 s realtime. Two constraints pull against each other: both RPCs in one dispatch overwrite `stateStart` and Pop never runs (`:362-370`), so they must be apart; but the empty state must arrive before `bladeLerp` passes 0.5 (about 1 s at `secondsToStart = 2`, `:76, 178-186`), or the blade hurt collider turns on for the joiner's own avatar. 0.4 s satisfies both; on a joiner hitch the failure is "cap stays" (today's result).
- Re-read host state; send `IdleEmpty` (resets loops and hurt collider, `:290-305`), and if the host is `ActiveEmpty`, wait 0.4 s and send `ActiveEmpty`. Mark so `Valuables.States` (750) does not send another empty state.
- `HostHold.Done(token, 2.5 s)` (smoke lifetime ≥ 2 s, `acs/ParticlePrefabExplosion.cs:75`).
- Without proof of hold: today's behaviour (empty state only).

Camera shakes are no-ops outside Main; enemy investigate is a local SemiEyes glance (`acs/EnemyDirector.cs:476-482`); damage is 0 and `PlayerHealth.Hurt` returns outside Main (`acs/PlayerHealth.cs:399-403`), but `TumbleRequest` is not state-gated, hence the distance guard.

**Client change needed** (host cannot tell modded from vanilla joiners): `src/Client/ValuableJoinerFixes.cs` `ValuableJoinerBlenderEmpty` early-out becomes `cap.activeSelf || money.gameObject.activeSelf`, so a modded joiner still hides `money` after the Pop path.

**Known limit**: `money` stays visible and `moneyBot` unshrunk for vanilla joiners. The exact path (Active for ~15 s, then Pop) is opt-in only; it does not fit the hold budget in most loads.

---

## Item 14. Enemy registration

**14a (small, recommended): cached `EnemySpawnTargetRPC(0)`.** Fixes the case where an enemy's `Setup` on a vanilla joiner finishes without registering anyone (`acs/EnemyParent.cs:112-136`, gate `EnemiesSpawned >= EnemiesSpawnTarget`; `Setup` only from `Awake`, `:94`).

- Host postfix on `LevelGenerator.GenerateDoneApply` (`acs/LevelGenerator.cs:2766`), once per LevelGenerator instance, when multiplayer, `Level.HasEnemies && !DebugNoEnemy` (the host's `EnemySpawnTargetRPC(N)` AllBuffered was sent, `:2700`) and the gate is still closed.
- Raw `OpRaiseEvent(200, h, { CachingOption = AddToRoomCache, Receivers = ReceiverGroup.MasterClient }, SendReliable)` with byte keys: `0 = lg.PhotonView.ViewID`, `1 = (short)Prefix` only if > 0, `2 = ServerTimestamp`, `3 = "EnemySpawnTargetRPC"`, `4 = new object[]{ 0 }`, `9 = false`.
- Host prefix on `EnemySpawnTargetRPC`: skip if master, `Generated`, `_amount == 0`, sender local (keeps the host's target N for other mods if Photon echoes).
- Later joiners replay N then 0; every `Setup` then registers the full `PlayerList` before or after Generated. The 740 step's targeted RPC(0) and SetupDone resend stay for carried-over joiners.
- **Unverified server behaviour**: whether Photon caches and replays an event raised with `Receivers = MasterClient`. Live test with a logging client. Fallback: `Receivers = Others` (harmless: all clients are past `EnemySpawnReady`, and target 0 only re-registers).
- Never remove early with `{0: lgViewID}` (would also remove N and GenerateDone); the per-level wipe removes it.

**Obsolete (14b and 14c), checked against the 2026-11-18 build.** The game fixed the problem itself: `PlayerAvatar.Awake` now calls `Enemy.PlayerAdded` for its own view on every spawned `EnemyParent`, so a later avatar is registered on every client the moment it appears there. `EnemyOnScreen.Logic` and `GetOnScreen` read the dictionaries with `TryGetValue`, so a missing key no longer throws. And off the master the dictionaries only ever hold `false` (`OnScreenPlayerUpdateRPC` goes to the master only), with the AI that reads them running on the master. Nothing is left for 14b or 14c to fix; neither is implemented. What remains is the joiner's *own* enemies whose `Setup` completed with nobody registered (`EnemySyncRegistrationStep`, 740, and 14a); 14a's server-side replay still needs its live test. The original plans are kept below for reference.

**14b (medium, opt-in): later avatar on an already-registered vanilla client** (`EnemyOnScreen.Logic` throws on a missing key, `acs/EnemyOnScreen.cs:134-147`). Only eventual recovery is possible (see Not possible). Ghost `EnemyParent` per vanilla in-level client A when a later joiner B enters:

- Pick a type present this level whose root `ObservedComponents == [EnemyParent]`, `EnableObject` is an ancestor of Enemy/EnemyOnScreen, no director/sibling-counting/2D audio (exclude Birthday Boy, Thin Man, Ceiling Eye, Gnome/Bang directors, Floater), `InstantiationData == null`.
- Reserve ids: `AllocateViewID(hostActor)` per view and register an inactive placeholder `PhotonView` (Synchronization Off) per id, so the host never reuses them.
- Pre-arm at B's `OnPlayerEnteredRoom`: targeted `EnemySpawnTargetRPC(0)` to A, raw 202 to A at `(x, -2000, z)`, then `placeholder.RPC("DespawnRPC", A)`.
- Trigger: host postfix on `PlayerAvatar.Awake` for B's avatar → raw 206 to A `object[]{ ServerTimestamp, null, object[]{ ghostId, false, null, true } }`, `SendAllOutgoingCommands()`. A's ghost `Setup` registers every avatar incl. B on every enemy.
- Never 204 the ghost (`item?.Enemy` in `PlayerAvatar.OnDestroy` bypasses Unity null). Effect: enemies despawned on A when B arrived are fixed at their next spawn; active ones that already threw heal at their next respawn.

**14c (medium, opt-in): host-side stand-in for a dead Logic.** Host-only, no traffic: for stale players, every 0.25 s compute `OnScreenPlayer/CulledPlayer` from the player's synced `PlayerVisionTarget.VisionTransform` (`acs/PlayerVisionTarget.cs:64-147`) with `CameraZoom.Instance.playerZoomDefault` FOV, the same distance/padding/raycast tests as `acs/EnemyOnScreen.cs:85-116`, and write the host's dictionaries. A player is alive again after ≥ 2 reports for one enemy in one enable period. This restores host AI (ThinMan, Robe, Duck, roaming) but not the joiner's own local music/head-loop.

---

## Item 15. Own grab strength / throw / range for rejoiners (P10)

**Fact**: `PhysGrabber.LateStart` reads the three dictionaries once (`acs/PhysGrabber.cs:1346-1364`); its value is not networked back (`:2742-2778`), so the host can only force a known start.

**Method (withhold, then add exactly once)**:

1. `src/Host/Steps/Level/StatsStep.cs` (`Build` and `StatsWhileHostGenerates.SendNow`): for a tracked vanilla joiner whose level loads from the cache, drop its own steamID from `playerUpgradeStrength/Throw/Range` and store the dropped values in `e.Lomit[key]`. Its read then always adds 0 (before the cached `UpdateLevelRPC`: `MenuLevel()`; after: waits for a final chunk without the key).
2. Keyed tracking: host postfix on `PunManager.SyncAllDictionaries` (master branch); if the joiner's steamID is in `networkSyncPlayerSteamIDs`, mark `e.Keyed = true` (skip). Any non-mod `ReceiveSyncData` send also marks keyed. Any cached snapshot (item 1 sends none of these keys) must omit pending joiners.
3. Just before the P6 release (`HostHold` work token, or ≥ 2 s after the host learns of Generated), once per level, joiner in room, avatar steamID set, `!e.Keyed`: for each `Lomit > 0` send `Net.Rpc(PunManager.instance.photonView, "TesterUpgradeCommandRPC", e.Player, sid, "Strength"|"Throw"|"Range", Lomit)` (MasterOnly in release, `acs/PunManager.cs:1197-1252`; applies the RightAway delta, `:954-1017`).

Never "Health" or "TumbleWings". A first-time joiner has L = 0 and is unaffected. Remaining (unchanged vanilla) race: an upgrade's RightAway landing before the read.

---

## Item 16. Generated-gated stat reads (`UpgradeReadFix`)

Normal path is already ordered: E1 (InScene 100) precedes the module replay (300) on the same reliable channel; the joiner's `Map.GenerationStart` (and so `LocalSetupReady`, `Generated`, `PlayerController.LateStart` at Generated + 0.2 s) needs those modules (`acs/LevelGenerator.cs:390-398, 501-508`; `acs/Map.cs:193-203, 359-364`). Two small gaps:

1. `StatsWhileHostGenerates`: send all chunks synchronously in one frame (ignore `RpcsPerFrame`; ~8 RPCs), so no host `GenerateDone` falls between chunks.
2. Carried-over or live-module joiners (`SkipModuleReplay`, all modules `ModuleSentLive`): host postfix on `SemiFunc.OnSceneSwitch` sends the full targeted E1 to each tracked entry right after vanilla's stripped `StatSyncAll`, before any module RPC. Verify in game that a `ReceiveSyncData` queued during the joiner's load reaches the new scene's PunManager.

Keep `SharedUpgradesLateSyncDefer`. Do not add a tail-of-cache snapshot (it can roll back newer values and strips rejoiners' grab keys).

---

## Item 17. Breakable floor that broke during the joiner's load

Final state is already correct for vanilla joiners through `World.Gimmicks` (`src/Host/Steps/World/ShopTruckSteps.cs:183-207`). What remains: two logged exceptions and a possible double break effect. Optional fix:

- Prefix `BreakableFloor.StateSet` (private, `acs/BreakableFloor.cs:250-263`) with `TargetedFanout` (S4): withhold **all** states from actors with a JoinTracker entry, `LevelSerial` current, `Phase < Generated`, not Excluded. The local leg must be `pv.RPC("StateSetRPC", PhotonNetwork.LocalPlayer, _state)` (a direct call fails `MasterOnlyRPC` with a default `PhotonMessageInfo`).
- Record withheld floor ViewIDs in `e.WithheldFloors`; the World.Gimmicks replay sends Break+Broken when the id is in the set **or** the existing time test holds.
- On leaving the withheld set without a replay (excluded, drop), send the same targeted Break+Broken.
- Verify the prefix actually fires (small private method; fallback: `PhotonNetwork.RPC` prefix filtered to `StateSetRPC` on a BreakableFloor view).

Do **not** make Break buffered (it would throw on more joiners than today).

---

## Item 18. Prop-switch decor (`PropSwitchSync`)

**Fact**: `ValuablePropSwitch` has no RPC; a joiner decides once, in `VolumesAndSwitchSetupRPC`'s routine (`acs/ValuableDirector.cs:690-767`), from what lies within 0.1 m of each volume (`acs/ValuableVolume.cs:30-64`). The lossy case is a valuable the host **destroyed** (its 202 left the cache).

**Method**: transient targeted ghost (policy exception 2; config `Cfg.PropSwitchGhost`):

1. S3 records each valuable/cosmetic room-object 202 and its child view ids; on destroy, move to a per-level "destroyed" list.
2. Host postfix on `VolumesAndSwitchReadyRPC` from the local player: R = root ids of active children under each active `ValuableParent` that are in the record.
3. Postfix on `PhotonNetwork.AllocateViewID`: if the result is a reserved id, mark that entry reused for the level (never ghost it).
4. In `VolumesStep` (InScene 450), in the same action and just before the targeted `VolumesAndSwitchSetupRPC`, for each switch whose `ValuableParent` is active: pick a destroyed record within 0.1 m of its volume with the same `volumeType`, no live object on that volume, `OverlapBoxCheck` free, no id in `ChildDestroyLog`, all ids free on the host. Send `Net.RawEvent(202, copy with key 6 = ServerTimestamp, e.Player)`. Add to `e.Ghosts`.
5. New InScene step Order 470: wait (≤ ~5 s realtime) for the joiner's `VolumesAndSwitchReadyRPC`; then for each ghost still free on the host: `Net.RawEvent(204, {0: id}, e.Player)`. Must stay before LoadingRelease 900.
6. Skip for `SkipModuleReplay`. Keep `PropSwitchStep` (860) for modded joiners.

Never use a cache-retention variant (stale ids, every later joiner affected). Live test: OverlapSphere sees a ghost dispatched in the same frame as W3; no duplicate-id log.

**Implemented** (`src/Host/Steps/Level/PropSwitchGhostStep.cs`, `Cfg.PropSwitchGhost`). Differences from the plan, from the 2026-11-18 decompile:

- The joiner matches `ValuableDirector.valuableList` by `spawnPosition` (the Awake position), not what lies near the volume now, so a carried valuable is *not* lossy: its cached 202 spawns it at the volume. Only destroyed ones need a ghost.
- `valuableList` is filled in `ValuableObject.Start`, and W3's routine handles its first volumes inside the RPC. The ghosts go out at 445 and W3 waits 0.5 s; a hitch that dispatches both in one frame just leaves the decor.
- No `AllocateViewID` reservation: a postfix removes a ghost whose id the host hands out (204 before the new 202, same channel). Removal is event-driven (the joiner's `VolumesAndSwitchReadyRPC`), with a fallback at InScene 890 and a 6 s expiry.
- One ghost per switch (one active child flips the whole switch), only for switches that show the valuable side on the host with no live valuable/cosmetic matching any of their volumes; skipped when the spot overlaps players or physics objects on the host, when an id is in `ChildDestroyLog`, and for modded joiners.

**Not covered**: the reverse mismatch (joiner parented a valuable the host shows as decor), a spot that is occupied on the host at join time, and a ghost the joiner dispatches in the same frame as W3.

---

## Item 19. Steam lobby stay-in (G6)

The vanilla receiver cannot be made a no-op (`acs/RunManagerPUN.cs:57-69` → `JoinLobbyAsync` with no same-id check, `acs/SteamLobbyManager.cs:283-287`; `OnLobbyEntered` leaves first, `:179-182`), so "at most one copy per membership" is the only defense. `src/Host/Gate/SteamLobbySync.cs` already does targeted, unbuffered sends and removes the buffered copy. Changes:

- `IsMember` tri-state (Member / NotMember / Unknown). `TrySend` returns false on Member **and** Unknown, before `Sent.Add`.
- Retry hook: host postfix on `PlayerAvatar.AddToStatsManagerForced` → `TrySend(owner)` when Advertised and the existing lobby-menu/unlock condition holds.
- `InFlight[steamId] = (lobbyId, sentAt)`, skip if newer than ~20 s; clear on `SteamMatchmaking.OnLobbyMemberJoined`. Covers a rejoin under a new actor number while the first join is in flight.
- Never clear the per-actor once-key on gate re-open (a failed enter leaves `currentLobby` set, and any later copy would enter and immediately leave).

---

## Item 20. Join retry on GameClosed (G11): not possible, mitigation only

**Proof**: a refused join never enters the room; the master gets no event; the vanilla client handles it locally (popup, Disconnect, LeaveLobby, main menu; `acs/NetworkConnect.cs:427-453`).

**Mitigation** (`src/Host/Gate/GateController.cs`): split `Close` for soft reasons only (R12 "a joiner is still loading", S7 "all extractions done"): phase 1 immediately `IsVisible = false`, `LockLobby()`, `_applied = Closing`; phase 2 `SetRoomOpen(false)` when Steam lobby `MemberCount <= Photon PlayerCount` or after ~15 s. In `Closing`, `Tick` must not treat `IsOpen` as "reopened outside the gate"; an Open cancels phase 2; a hard close finishes it at once. Hard reasons (level change, Reload, all dead G9, host lock, permissions, extraction payout) stay immediate. A late Steam entrant then lands in its own lobby (`acs/NetworkConnect.cs:134-154`) instead of a popup.

**Implemented** (`Applied.Closing`, `Cfg.SoftClose`). Differences from the plan: the phase-2 test matches Steam members to Photon players by Steam id (a Photon player with no known id cancels one member) instead of comparing counts, so Photon-only players do not hide a Steam entrant; "a joiner has not built its level yet" is soft too, because it is the reason reported first when a joiner enters (`CloseNow`); S7 is now checked after the payout check so the hard reason wins.

Do **not** relax `OneJoinerAtATime` (vanilla joiners would hang at `acs/LevelGenerator.cs:514`; `AnyJoinerLoading` is already the minimal predicate). *(Superseded 2026-11-26: a late joiner does not hang there; its loading ends through the buffered `GenerateDone` and only fog, grading and music wait at :514. Parallel joins are on, see `JoinTracker.AnyBlockingUnbuilt`.)*

---

## Item 21. Tumble launch level (cosmetic)

Gameplay launch force is applied on the master with the host's value (`acs/PlayerTumble.cs:769-791`); clients only use `tumbleLaunch` for sound and the jump effect (`:852-858`). Cached `SetupRPC`s replay before E1 and read stale stats. Fix: new InScene step Order 150 (after E1, before P6): for each `PlayerTumble` with host `setup`, ViewID ≠ 0, `playerAvatar` set, owner in room, `!isTumbling` (`SetupDone` disables tumble colliders, `:152-156`): `Net.Rpc(tumble.photonView, "SetupRPC", e.Player, tumble.playerAvatar.steamID)`. Once per view per level.

---

## Not possible (host-only), with proof

| Item | Proof |
|---|---|
| Name tags empty (P5) | Text written once in `PlayerAvatar.LateStart` → `WorldSpaceUIParent.PlayerName` (`acs/WorldSpaceUIParent.cs:125-134`); no RPC writes it. `AddToStatsManagerRPC` ignores calls after the first id and takes the name from `photonView.Owner` (`acs/PlayerAvatar.cs:574-606`), so a lend would write the host's name. For avatars present at join, ordering already holds; the remaining case (a later joiner's own 202 vs its own RPC) involves only that player's messages. |
| Results-screen skip latch (P14) | `ResultScreenUI` latches `skip` on its first `Update` (`acs/ResultScreenUI.cs:154-163`); `UpdateLevelRPC` is already the first per-level cache entry after the wipe; whether it is dispatched first is the joiner's local frame timing. Only a room-wide scene reload recreates the UI. The kick half (P13) is already host-side. |
| Hotbar registration, `Inventory.LateStart` link | Registration happens one frame after `Start` from `MenuLevel()` before any scene message can dispatch (`acs/InventorySpot.cs:56-68`, `acs/Inventory.cs:39-71`); no RPC re-runs it. |
| Running the joiner's own `PlayerHealth.Fetch` | Private, started only from `Awake` (`acs/PlayerHealth.cs:127-130`). Its effect is reproduced (item 4). |
| Joiner's **own** avatar loading flag | OwnerOnly and owned by the joiner; lending its own view flips `IsMine` (`pun/PhotonView.cs:144-199`). |
| Exact popped-blender look (money mesh) | Requires ~12 s of Active with the blade hurt collider live (`acs/BlenderValuable.cs:178-238`). |
| Wrecking the joiner's existing vehicle copy | `vehicleExistenceTimer` only grows (`acs/ItemVehicle.cs:1620, 3106-3109`); a step up after 3 s spawns an explosion. |
| Race-free registration of a later avatar on vanilla in-level clients | *Fixed by the game in the 2026-11-18 build (see item 14).* The new avatar reaches each client through its own owner's 202 (`acs/PlayerAvatar.cs:368`); the host reacts at least one RTT later; running `Logic` ticks every 0.25 s and throws (`acs/EnemyOnScreen.cs:134-149`). Restarting `Logic` on a spawned enemy needs a visible respawn. |
| Repairing a count after a vanilla joiner already double-counted a TaxReturn | The counter only increments (`acs/RoundDirector.cs:237`); the flag can only be set while `counter != points-1`. Only prevention (item 8) works. |
| Removing the extraction `roomVolume` an Active pre-roll turns on | Only Extracting's stateEnd clears it (`acs/ExtractionPoint.cs:2629`); reaching it runs hurt colliders and the tube-hit flag. |
| Retry after GameClosed (G11) | See item 20. |
| Charging station: more crystals than the host after an invariant break, or fewer crystals already destroyed by `Start` | Crystals are never re-created (`acs/ChargingStation.cs:250-266`); a targeted break plays a visible effect and the host cannot see the joiner's dispatch order. |
| Satisfying another client's barrier for a stuck player | Sender is server-stamped (`pun/PhotonNetwork.cs:4077-4082`); see item 6. |

---

## Implementation order

1. S1, S2 (`HostHold`), item 4, item 2, item 1, item 3, item 6 A+B. All small, low risk, independent.
2. Item 10 (root cause + fallback), item 19, item 21, item 16, item 5 watchdog.
3. S4 + item 11, item 17.
4. Item 8 (extraction), then S5 + item 9 (fog). Both need `HostHold` proof and live testing.
5. S3 + item 12, item 13, item 15, item 14a.
6. Opt-in only: item 14b/14c (obsolete, see item 14), item 18, item 6 C/D, item 20 split close.

Each item gets its own config switch and its own patch class (`Plugin.PatchPass`), so a failed target only disables that fix. Update `docs/sync-coverage/README.md` (the 3 "impossible" gaps become host-fixable: items 1, 8, 9) and `docs/DESIGN.md` (new steps in the order table, policy exceptions).

---

## Appendix A. Verified primitives catalogue

**A1. Targeted RPC (event 200, `Net.Rpc`).** `PhotonView.RPC(method, Player, args)` → `TargetActors`, never cached (`pun/PhotonNetwork.cs:3410-3424`). Receiver: no sender check in PUN; `PhotonMessageInfo.Sender` is the server-stamped host (`:4077-4082`); MasterOnly and MasterAndOwnerOnly pass; OwnerOnly only on host-owned or scene views (`acs/SemiFunc.cs:3976-4025`). Dropped if the view is missing (`:2702-2717`), prefix mismatch (`:2718-2722`), non-zero group not subscribed, or during an invalid/cancelled scene-load scope (`SceneLoadDiscardEvents`, `:1017-1035, 4073-4076`); queued (not lost) while the queue is paused for a load. `CheckTypeMatch` uses `IsAssignableFrom` and accepts an enum's underlying type; all matching overloads are invoked. Always arrives after the joiner's whole room cache. Never send to the local actor (runs locally).

**A2. Room-cache append at a chosen moment.** The cache only appends (`realtime/EventCaching.cs`). Best slot: `RunManager.ChangeLevel` postfix, after the wipe and `UpdateLevelRPC`, before generation (item 1). Use `pv.RPC(..., OthersBuffered)` so key 9 is set and the `{9:false}` wipe removes it. Also delivers live to every current client: payload must be idempotent. Only target views that exist on the joiner at replay. Cached entries are dispatched under the 4 ms budget during generation (`acs/LevelGenerator.cs:442`; `pun/PhotonHandler.cs:157-180`), so handlers may run before `Start`.

**A3. Removal and re-append.** `RemoveBufferedRPCs(viewId, method, new[]{senderActor})` → filter `{0:viewId, 5|3:method}` + sender (`pun/PhotonNetwork.cs:3338-3362`); matches all copies regardless of args. Global entries (room 202, scene 204) have no sender: remove by content only (`{7:instId}`, `{0:viewId}`). Re-append goes to the tail and is only legal when live delivery is a no-op everywhere (e.g. GenerateDone, ignored when Generated, `acs/LevelGenerator.cs:2753-2763`). Removal only affects future joiners. Never re-append 202.

**A4. Targeted serialization (201/206).** PUN's `OnSerializeRead` checks only view existence, prefix and group (`pun/PhotonNetwork.cs:3776-3815`). Game serializers accept the master (`acs/EnemyParent.cs:468-481`, `acs/PlayerAvatar.cs:2194-2198`, `pun/PhotonTransformView.cs:304-311`). Payload `object[]{ServerTimestamp, prefix|null, object[]{viewId, false, null, items...}}`; items must cover every observed component in order (`pun/PhotonView.cs:359-385`; `ReceiveNext` has no bounds check, `pun/PhotonStream.cs:70-80`). Persistence: byte[] items compare by reference (`:3909-3919`) and `SemiNetPackedStream` returns the same buffer when unchanged, so an injected item can persist until that state really changes. Use only to replay true state; restore with `lastOnSerializeDataSent = null`.

**A5. Suppressing one view's stream to one actor.** Only via a host patch on `SendSerializeViewBatch` (S5); PUN batches all owned views per `(reliable, group)` into one Others event (`:3643-3711`). Only possible for views the host owns.

**A6. Ownership lend (212, `Net.RpcAsOwner`).** 212 has no sender check and sets owner and controller (`pun/PhotonNetwork.cs:4271-4310`); 209/210 are option-checked and useless here. Rules: lend only for strict OwnerOnly receivers; never to the joiner; never the joiner's own views; owner must be an active player; send lend, RPC, restore in one call (one datagram in practice); batch several RPCs in one lend; keep `LendSafe` for avatar views. Risks: not atomic across datagrams; owner OwnerOnly RPCs landing in the window are lost; check-before-read serializers (`acs/PlayerAvatarCollision.cs:38-43`, `acs/PlayerVisionTarget.cs:109-113`, `acs/PhysGrabber.cs:2742-2746`) can shift the read of the owner's packet in the window (one dropped tick, AggregateException in the joiner log). No game subscribers to ownership callbacks.

**A7. Targeted destroy (204).** Receiver: lookup by **ViewID**, `RemoveInstantiatedGO(localOnly)`, no sender check, no prefix check (`pun/PhotonNetwork.cs:4168-4182, 3090-3149`). Removes the view's GameObject subtree (a child view on the root GO removes the whole object). Runs Unity `OnDestroy` but not the game's destroy RPC logic. Key 0 must be a boxed int. Never target joiner-owned views; gate on same level (a late 204 can hit the next level's object with the same scene id). **Never send 207** (destroys all of an actor's or all objects).

**A8. Targeted instantiate (202).** No sender check; ids from key 4/7; creator = sender (`pun/PhotonNetwork.cs:1950-2052`). Duplicate id: the old object is destroyed locally and replaced (`:3243-3269`) only if the old view is runtime-instantiated; for scene views the registry keeps a stale entry (do not use). Only after the joiner finished generating; never module/spare paths (`MultiplayerPool` can throw "module copy is not ready" and send the joiner to the menu, `acs/MultiplayerPool.cs:20-44, 104-128, 187-221`). State does not replay to a late object: send it live.

**A9. Holding the joiner.** (a) Loading screen: withhold the host avatar's P6 (S2); budget ~15 s after the joiner's Generated (`acs/GameDirector.cs:541-551`, `acs/NetworkManager.cs:209-216`); proof via the joiner's own animation RPC (skipLoadingUI case). It only hides things and blocks input; object `Awake/Start` already ran. (b) Generation: withholding `GenerateDone` reaches only joiners who already get stats in time and risks stuck joiners: **rejected**.

**A10. Master RPCs on the joiner's own avatar.** `SpawnRPC` (MasterOnly) moves the joiner's `PlayerController` (`acs/PlayerAvatar.cs:1522-1526`) and the joiner then broadcasts it: only for final placement, never tours. `TesterUpgradeCommandRPC` (MasterOnly in release, `acs/PunManager.cs:1197-1253`) adds clamped levels and the RightAway delta: use only after forcing a known start (item 15); never Health/TumbleWings; Stamina refills energy.

**A11. Split broadcast (`TargetedFanout`).** Replace a host `RpcTarget.All` by local `pv.RPC(m, LocalPlayer)` + per-player targeted sends; withhold pending joiners and replay state later. Same reliable channel order for receivers; group 0 only; never fall back to All after a partial send.

**A12. Neutralise-then-replay.** Only for handlers whose effects run synchronously in the RPC body, with a suppression parameter or an effect-free MasterOnly setter whose value is the host's true state, both sent in one frame, before P6. Update-driven state machines (ExtractionPoint) need frame separation the host cannot guarantee; time spacing (≥ 0.5 s) is a heuristic whose failure must equal today's behaviour.

**A13. `PrefabsLoadRPC` pause.** Pauses all joiner dispatch until a prefab load ends (up to 120 s via refresh, `acs/LevelGenerator.cs:1389-1404`; `pun/PhotonNetwork.cs:31-60, 1111-1119`); failures force the joiner out. No state value: **not used**.

**A14. Targeted send at `OnPlayerEnteredRoom`.** Lands after the joiner's cache, interleaved with live traffic; objects may not have run `Start`; views from local generation may not exist yet. Use only as an early idempotent delivery, always re-sent at InScene/Generated.

**Never possible**: spoofing another actor as sender (server-stamped); inserting before existing cache entries; per-joiner cached entries (server semantics of `TargetActors` + caching unknown); fake Join/Leave/property events (`realtime/LoadBalancingClient.cs:1928-2009`); calling local-only game code that has no RPC/serializer entry point (e.g. `RoomVolume.SetExplored`) except by driving inputs the joiner's own logic reads.
