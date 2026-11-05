# Late-join sync coverage: prop and object positions and physics (deep dive)

Categories: (1) room cache, (2) serialization, (3) the mod's catch-up steps, (4) self-healing, (5) transient, (6) GAP.
File references: `acs/` is the game decompile, `pun/` is the PUN decompile (`pun/Photon.Pun/...`), and `src/` is the mod source.
Scope: every networked physics object (valuables, items, carts, hinge doors, StaticGrabObject, breakables, module props, enemy rigidbodies, truck and shop items, equipped items, objects in carts, destroyed objects). Player avatars, tumbles and death heads belong to the players job. They are mentioned here only where the transport is shared.

**Counts:** cache 3, serialization 5, mod 19, self-healing 3, transient 4, GAP 3.

## 1. How a physics object's pose reaches a joiner (proof)

### 1.1 Who writes
- Every `PhysGrabObject` has a `PhotonTransformView` (PTV). `PhysGrabObject.OnPhotonSerializeView` and `PhysGrabObjectImpactDetector.OnPhotonSerializeView` are empty (acs/PhysGrabObject.cs:2372-2374, acs/PhysGrabObjectImpactDetector.cs:1868-1870). The PTV is the only position channel.
- The PTV writes only when the sender is the master: `if (info.Sender != PhotonNetwork.MasterClient) return;` comes before the write and read branches (pun/PhotonTransformView.cs:307-311). `RunViewUpdate` serializes only views that are `IsMine` and `isActiveAndEnabled` (pun/PhotonNetwork.cs:3659).
- **Ownership.** Every physics root is instantiated by the master. Valuables use `InstantiateRoomObject` (acs/ValuableDirector.cs:592,646). The `PhotonNetwork.Instantiate` calls that make physics objects are all master-gated: RockSlide.cs:346, ItemStaff*.cs:470-491, ItemGrenadeDuctTaped.cs:45-50 and SlowProjectile.cs:480-489. The only `TransferOwnership` on physics objects hands them to the master (acs/PhysGrabObject.cs:541-544, acs/StaticGrabObject.cs:29-32). No physics view is ever owned by a client. PUN's join-time `OwnershipUpdate` (pun/PhotonHandler.cs:266-291) therefore carries nothing that matters here. → (1)

### 1.2 What is written, and when
- **Payload.** One `byte[]` holds flags, the teleport revision, the linear and angular velocity, the position (quantized to 5 mm within ±163 m, otherwise full float) and the rotation (smallest-three). Flag bits: 1 sleeping, 2 teleport, 4 kinematic or client-forced kinematic, 8 full-precision position, 0x10 sliding, 0x20 `rb.isKinematic`, 0x40/0x80 full-precision velocities (pun/PhotonTransformView.cs:315-365).
- **Rebuild.** `NetworkWriteUpdateRequired` rebuilds the buffer every send tick unless the object is throttled. Throttled means `networkThrottleSafe`, not a player tumble, divisor ≥ 50, and not sleeping, teleporting, or changing flags (:186-208).
- **On-change transport.** `SemiNetPackedStream.Send` hands PUN the same `byte[]` instance when the bytes did not change (pun/SemiNetPackedStream.cs:169-207). PUN's `OnSerializeWrite` for `UnreliableOnChange` compares by `Equals`, which is reference equality for arrays. Unchanged data is sent once more reliably (`mixedModeIsReliable`), then not at all (pun/PhotonNetwork.cs:3743-3763).
- **Result.** A sleeping, resting or kinematic object sends **nothing** after its last change. The game never adds a periodic resend: the 2 s heartbeat only rebuilds identical bytes, which PUN drops.
- **Join-time reset is lost.** On join event 255, PUN calls `ResetPhotonViewsOnSerialize` (pun/PhotonNetwork.cs:4085-4087, 2647-2653). That sends every view once, but the joiner is still loading its scene and drops the views it does not have yet ("no such PhotonView", :3780-3786).
- **W15.** `World.SerializeReset` calls `PhotonNetwork.ResetPhotonViewsOnSerialize()` once per joiner at Generated, Order 999 (about 1 s after Generated plus the earlier steps) (src/Host/Steps/World/SnapshotSteps.cs:38-59). After the reset `lastOnSerializeDataSent == null`, so every active master view sends its current buffer unreliably and then once reliably on the next tick (pun/PhotonNetwork.cs:3743-3763). The broadcast reaches everyone, but the other clients drop the identical bytes in `ReceiveChanged` (pun/SemiNetPackedStream.cs:209-237; PTV :380).
- **The R12 merge is sound.** The second joiner's reset is skipped only if it falls within 1 s of the first. Joiner B's step runs at `T_B ≥ Gen_B + 1 s`, and the skip needs `T_A > T_B - 1 ≥ Gen_B`. So the merged reset was sent after B reached Generated.

### 1.3 What the joiner does with it
- **Before the first packet.** The object keeps its cached instantiate pose and stays kinematic. `PhysGrabObject.Awake` sets `rb.isKinematic = true` (acs/PhysGrabObject.cs:356). Only the master runs `EnableRigidbody` (:547-552, 756-768). `OverrideKinematicLogic` starts at -1234 and does not release the object (:297, 959-973). So nothing drifts before data arrives.
- **First packet.** The first packet after the view is enabled (`m_firstTake`) snaps `rb` and the transform (pun/PhotonTransformView.cs:419-450).
- **Later packets.**
  - Sleeping: the object turns kinematic and is pinned every frame (:224-238).
  - Awake: interpolated, with the received velocity applied (:240-271).
  - A teleport revision change or a jump over 5 m snaps the object (:386-389, 428-432).
  - `OnEnable` re-arms first-take on both sides (:114-126).
- **Joiner camera state.** Throttling stays off until every player's camera state is known (`PlayerCameraOwnersComplete`, acs/SemiFunc.cs:3835-3918), so a fresh joiner gets full-rate updates.

**Conclusion:** the pose, velocity, sleeping and kinematic state of every active master-owned physics view converge on the joiner by W15. The remaining risks are objects whose host view **no longer exists** while the room cache still re-creates them (GAP 1, 2), and lasting state outside the PTV, covered row by row below.

## 2. Coverage table

| state | cat | reason / where covered |
|---|---|---|
| Pose and velocity of awake or moving objects (valuables, items, carts, broken doors, enemy rigidbodies, minecarts, vehicles) | 2 | PTV streams while the bytes change (pun/PhotonTransformView.cs:186-208, 305-366). A first packet snaps (:419-450). |
| Pose of sleeping, resting, kinematic or never-moved objects (level-start valuables, shop and truck items, parked carts, hinge doors at rest, equipped items parked at `physDisabledPosition` (0,3000,0)) | 3 | On-change transport sends nothing after the last change (pun/SemiNetPackedStream.cs:169-207; pun/PhotonNetwork.cs:3743-3763), and the join-time reset is lost. W15 resends every active view at Generated (src/Host/Steps/World/SnapshotSteps.cs:38-59). |
| Spawn pose and scale before the first packet | 1 | Cached 202 position and rotation, with scale from `InstantiationData` (acs/PhysGrabObject.cs:326-331). The object stays kinematic until data arrives (:356). Items whose host pose was shifted by `ItemVolume` at Start (acs/ItemAttributes.cs:220-238) are fixed by the PTV teleport or W15. |
| Teleports (death-pit return, unequip drop, enemy teleport, drone or revive moves) | 2 | Teleport flag plus `teleportRevision` (pun/PhotonTransformView.cs:128-152, 386-411). The first take snaps anyway. |
| Sliding flag (`impactDetector.isSliding`) | 2 | Bit 0x10 (pun/PhotonTransformView.cs:339-342, 393). The client copies it in `ClientVelocitySync` (acs/PhysGrabObject.cs:1799-1811). |
| Objects inactive on the host and then re-enabled | 2 | Skipped while inactive (pun/PhotonNetwork.cs:3659). On re-enable, `OnEnable` resets the packed stream (pun/PhotonTransformView.cs:114-126), so new bytes and a new array instance are sent. |
| Throttled far-away objects (divisor 50, 2 s heartbeat) | 4 | Only while every camera is known (acs/SemiFunc.cs:3835-3918). A moving object is re-sent within ≤ 2 s, and a sleep transition is sent at once (pun/PhotonTransformView.cs:196-207). |
| Ownership of physics views | 1 | Every view is master-owned (§1.1). PTV ignores non-master senders. |
| Enemy root position, state, target and stun (`Enemy` serializer, Vector3) | 3 | On-change, so an idle enemy goes silent. W15 resends it. The client closes the distance within one serialization interval (acs/Enemy.cs:229-238, 483-508). |
| Despawned enemies (EnableObject inactive on the host, so not serialized) | 3 | W11 `DespawnRPC` (src/Host/Steps/World/EnemySteps.cs:10-26). Respawn is live, and the enemy teleports in. |
| An enemy rigidbody grabbed by a player | 3 | X30 `GrabbedSetRPC` (src/Host/Steps/Sticky/StickyEnemiesStep.cs:61-68). |
| Objects other players hold (grab list, link, beam) | 3 | [31] HeldObjectsStep (src/Host/Steps/Players/HeldObjectsStep.cs:22-66). The pose is the master's and streams because a held object is awake. |
| Cart grab-area grabbers | 3 | [31] `AddToGrabbersList` (src/Host/Steps/Players/HeldObjectsStep.cs:31-37, 70-74). |
| Cart mode (Locked/Dragged/Handled: colours, material) | 3 | X8 `StateSwitchRPC` (src/Host/Steps/Sticky/StickyItemsStep.cs:81-88). |
| Object in a cart (`impactDetector.inCart`) | 3 | Vanilla sends it to Others only on change (acs/PhysGrabObjectImpactDetector.cs:373-380, 405-416). X9 replays `InCartRPC(true)` (src/Host/Steps/Sticky/StickyItemsStep.cs:90-98). |
| Cart haul display (`itemsInCart`, `haulCurrent`) | 4 | Recomputed locally every 0.5 s from overlap and `dollarValueCurrent` when a player is within 12 m (acs/PhysGrabCart.cs:173-207). It is right once W15 and W5 arrive. |
| Other players' equipped items (state, 0.01 scale, colliders off, parked) | 3 | E-P8 `RPC_UpdateItemState(2, spot, owner)` (src/Host/Steps/Players/EquippedItemsStep.cs:19-35). On the joiner, `StateEquipped` then calls `OverrideDeactivate`, which parks the item locally (acs/ItemEquippable.cs:742-780; acs/PhysGrabObject.cs:598-607). W15 gives the same pose. |
| Unequip drop | 2 | The master teleports the item and sends `RPC_UpdateItemState(3)` live (acs/ItemEquippable.cs:404-430). The pose travels in the PTV teleport. |
| Hinge doors: closed, open, broken or dead, plus layers, wall tags and low-pass triggers | 3 | W13 (src/Host/Steps/World/ItemSteps.cs:110-135). `closed` defaults to true (acs/PhysGrabHinge.cs:56). |
| Hinge door angle at rest | 3 | Clients destroy the joint (acs/PhysGrabHinge.cs:150-155). The master forces the kinematic flag every FixedUpdate (:215), so a door at rest is silent until W15. |
| Objects destroyed with `PhotonNetwork.Destroy` (runtime roots) | 1 | The destroy removes the 202 and buffered RPCs (pun/PhotonNetwork.cs:3090-3160), so a joiner never gets them. |
| Child and scene views destroyed through `DestroyPhysGrabObjectRPC` (and StaticGrabObject) | 3 | W4 replay or root-cache clean (src/Host/Cache/ChildDestroys.cs:92-147, 192-220, 293-321). |
| Breakable rubble and replacements (`onDestroy` listeners) | 3 | [27] replays `DestroyObjectRPC(false)` first (src/Host/Cache/ChildDestroys.cs:148-189, 222-235). |
| A dead object still held (destroyed on release, acs/PhysGrabObject.cs:2046-2048) | 5 | Shows intact on the joiner until it is released. Then the network destroy removes it. |
| Valuable value (break threshold, haul) | 3 | W5 (src/Host/Steps/World/ValuableSteps.cs:8-24). |
| Impact, break and hinge sounds, shakes and particles | 5 | One-shot effects. |
| Mass, drag, material and zero-gravity overrides | 5 | The master owns the physics. The client pose is driven by the stream (pun/PhotonTransformView.cs:240-271). |
| Prop-switch decor (and any physics props under `PropParent`) | 3 | W3/[15][26]. Exact for modded joiners (src/Host/Steps/Map/PropSwitchStep.cs, src/Client/PropSwitchSync.cs). Vanilla joiners keep the known lossy result. See residual R2. |
| Module prop variants (ModulePropSwitch) | 3 | W1 replays the connection RPCs, so the joiner picks the same variants (src/Host/Steps/Level/ModulesStep.cs). |
| Drone magnet attachments | 3 | X3 (src/Host/Steps/Sticky/StickyItemsStep.cs:31-47, 136-155). |
| Minecart on-track and drive state | 3 | X20 (coverage-rpc7). |
| Vehicle seats | 3 | SeatsStep (coverage-rpc3). |
| Whip segments | 4 | The client asks with `SnapshotRequestRPC` when it falls behind (acs/ItemMeleeWhip.cs:2058-2079). |
| Stale poses between the joiner's scene load and W15 | 5 | Kinematic objects sit at their cached spawn pose for about 1-3 s. See residual R1. |
| Ghost `SlowProjectile` (staff and wand shots) | **6** | GAP 1. |
| Ghost exploded Valuable Egg | **6** | GAP 2 (plausible). |
| A rejoining player's equipped items stranded at (0,3000,0) | **6** | GAP 3. |

## 3. GAPs

### GAP 1. Ghost staff and wand projectiles (`SlowProjectile` destroyed by `DestroyRPC`), medium
- **State:**
  - **Spawn:** the master spawns each staff or wand shot with `PhotonNetwork.Instantiate`, cached as 202 with `AddToRoomCache` (acs/ItemStaffTorque.cs:491, ItemStaffVoid.cs:522, ItemStaffZeroGravity.cs:512, ValuableStarWand.cs:219; pun/PhotonNetwork.cs:2094).
  - **Explosion path:** this branch ends in `PhotonNetwork.Destroy`, which cleans the cache (acs/SlowProjectile.cs:461-497, :496).
  - **Every other end:** area-of-effect hits (:134-147, :158-175, :283-293) and the 20 m timeout (`AutoDestroy` :360-372, any projectile type) go through `DestroyRPC` → `DestroyLogic`. That path ends in a plain `Object.Destroy(base.gameObject)` on every client, the master included (:515-527, :529-561).
  - **Why the cache stays:** `PhotonView.OnDestroy` only cleans locally (pun/PhotonView.cs:277-283), so the cached 202 remains for the rest of the level.
  - **Correction:** coverage-rpc9 says the DestroyRPC row is "the host's network destroy". That is wrong for this path.
- **Symptom:** every shot that ended this way before the join is re-created on the joiner. The projectile:
  - hangs where it was fired (`moveDirection` stays zero, because `LaunchRPC` is not cached; Update :100-115);
  - glows, emits particles, and plays its travel loop forever;
  - has an active hurt collider (Start :95-98) that can damage the local joiner on contact, because a client's HurtCollider hurts its own player (acs/HurtCollider.cs:729-760). How much depends on the prefab, so this becomes high if the prefab deals player damage.

  Only the master auto-destroys a projectile (:362), and the master no longer has it.
- **Fix (host side; no vanilla RPC needed for future joiners):** in a host-only prefix on `SlowProjectile.DestroyLogic`, when `photonView.isRuntimeInstantiated && ViewID == InstantiationId && IsMine`, do what `ChildDestroyLog.CleanRootCache` does (src/Host/Cache/ChildDestroys.cs:130-147): RaiseEvent 202 `RemoveFromRoomCache` with `{7: InstantiationId}`, plus `OpCleanRpcBuffer` for the root's views. Clients that already have the projectile are unaffected, since they got the live `DestroyRPC`.
- **Fix for a joiner already in the room:** it still needs the live `DestroyRPC`, and vanilla delivers it. If a host copy is gone but a joiner got the cached instance in between, use the raw RPC event the way ChildDestroys does. `DestroyRPC(Vector3, bool)`:
  - **Guard:** `MasterOnlyRPC && !destroyed`.
  - **Side effects:** light fade, particle stop and Object.Destroy. There is no shake with `_hit = false`, and no spawn on non-masters.
- **Evidence:** the acs lines above. A grep of src for `SlowProjectile` finds nothing. ChildDestroys only patches `DestroyPhysGrabObjectRPC`, `DestroyObjectRPC` and `DestroyPhysGrabObject`, and SlowProjectile is not a PhysGrabObject.

### GAP 2. Exploded Valuable Egg comes back (`ValuableEgg.Explode`), medium, PLAUSIBLE
- **State:** the egg is a room-object valuable (acs/ValuableDirector.cs:592).
  - The master's `SetStateRPC(Explode)` (All) makes every client run `Explode()` in Update (acs/ValuableEgg.cs:97-103, 149-169, 189-191).
  - `Explode()` sets `physGrabObject.dead = true` and then calls `Object.Destroy(base.gameObject)` in the same call (:196-201).
  - The network destroy that removes the 202 happens only if the master's `PhysGrabObject.Update` sees `dead && playerGrabbing.Count == 0` before the end of that frame (acs/PhysGrabObject.cs:2046-2048 → 2128-2145).
- **When it fails:** this fails when `PhysGrabObject.Update` ran earlier in that frame (component order is undefined: no `DefaultExecutionOrder` on either class), or when someone is holding the screaming egg at the explosion. In both cases the cached 202 stays.
- **Symptom:** the joiner sees an intact egg (State1 look) at its spawn spot. It is kinematic, and it never moves or changes, because the host has no view to serialize. It cannot be grabbed (the master has no view for the grab request), and it carries the default value.
- **Fix (host side):** in a host-only prefix on `ValuableEgg.Explode`, do the same root-cache clean as GAP 1. This is harmless if `DestroyPhysGrabObject` also runs. Do **not** call `DestroyPhysGrabObject` early: the 204 could reach clients before their own `Explode()`, which would skip their local explosion and its damage.
- **Generic alternative:** a host hook on `PhotonView.OnDestroy` for runtime-root, master-owned views destroyed outside a scene unload. That hook covers GAP 1, GAP 2 and coverage-rpc4 GAP 1 (Dynamite) at once.
- **Evidence:** the acs lines above. A grep of src for `ValuableEgg` finds only StickyValuablesStep (State2-4 replay), which cannot help once the host's egg is gone.

### GAP 3. A rejoining player's equipped items are stranded, medium
- **State:**
  - **On leave:** vanilla `PlayerObjectsLeave` cleans up only the leaver's death head and tumble (acs/NetworkManager.cs:250-281). The only `ForceUnequip` runs on the owner's own client at death (acs/PlayerAvatar.cs:1629-1641; acs/Inventory.cs:149-173).
  - **On the host after that:** the leaver's equipped items stay `Equipped`, with `ownerPlayerId` pointing at the destroyed avatar view. `StateEquipped` keeps calling `OverrideDeactivate` (acs/ItemEquippable.cs:742-780), so they stay parked at (0,3000,0) for the rest of the level.
  - **When the player rejoins:** their new avatar has a new view id. `EquippedItemsStep` skips these items because `PlayerAvatarGetFromPhotonID(owner)` is null (src/Host/Steps/Players/EquippedItemsStep.cs:28-30).
  - **Until next level:** nothing releases them. The next level re-equips them by steamID (acs/PunManager.cs:262-303).
- **Symptom:** the rejoined player (the mod supports rejoin, E6) has empty inventory slots, and nobody can reach their weapons or tools until the next level. Host and joiner agree, so this is lost gameplay state, not a visual desync.
- **Fix (host side, vanilla RPC):** at the rejoiner's Generated stage, or better on `OnPlayerLeftRoom`, handle every `ItemEquippable` with `currentState == Equipped` whose owner avatar is gone. On the host:
  1. Set `isForceUnequipping = true`. This stops the host's `AnimateUnequip` from arming `forceGrabTimer`, which would make the host force-grab the item (acs/ItemEquippable.cs:518-523, 536-561).
  2. Set `teleportPosition` (for example the rejoiner's avatar position or `TruckSafetySpawnPoint`) and `teleportPositionForcedTimer = 0.1f`.
  3. Call `physGrabObject.Teleport(pos, rot)` and set `rb.isKinematic = false`, mirroring `RPC_CompleteUnequip` (:404-430).
  4. Broadcast `RPC_UpdateItemState(int 3, int -1, int hostAvatarViewId)` to All.

  On the receiver:
  - **Signature:** `RPC_UpdateItemState(int state, int spotIndex, int ownerId, PhotonMessageInfo)` (:234).
  - **Guard:** `PhotonView.Find(ownerId)?.GetComponent<PlayerAvatar>()` must resolve, so the host avatar is used. Then `MasterAndOwnerOnlyRPC` passes for the master sender (acs/SemiFunc.cs:4010-4015).
  - **Side effects:** state 3 runs `equippedSpot?.UnequipItem()` (null everywhere) and sets Unequipping. `AnimateUnequip` restores scale and colliders. `soundUnequip` plays at the parked point (inaudible). The master's mass ramps back up. Then the item goes Idle.

  The item then streams from its new pose. Vanilla joiners need nothing else.
- **Evidence:** the acs lines above. A grep of src for `OnPlayerLeftRoom` finds only JoinTracker bookkeeping (src/Core/JoinTracker.cs:477). Nothing in src unequips orphaned items.

### Already reported elsewhere (not counted here)
- RockSlideRock size from `LaunchRPC` (coverage-rpc2 G-c, low): a physics rock at prefab scale.
- Ghost Explosive Tower dynamite (coverage-rpc4 GAP 1, medium): the same cache pattern as GAP 1 and GAP 2.
- `physRidingDisabled` on objects resting on an intact breakable floor (coverage-rpc6 gap 3, low).
- Vehicle ValuableBox and final destruction stage (coverage-rpc3 G-rpc3-5).

## 4. Residuals (not gaps)
- **R1, stale window.** Between the joiner's scene load and W15 (Generated + 1 s + the steps at Orders 90-998), every object that moved before the join and is now at rest shows at its cached spawn pose. It is kinematic, so the joiner's controller collides with it (for example a cart that was parked in the truck). This is transient. The views already exist at InScene (src/Core/CatchUp.cs:12), so a second reset at the end of InScene would shrink the window. Keep the Generated reset as well, in case the joiner's own generation moves anything after InScene.
- **R2, vanilla prop switches.** A vanilla joiner can show `PropParent` where the host shows the valuable side. If that decor holds networked physics props, they are host-inactive views. They never get data and stay kinematic at the prefab pose (pun/PhotonNetwork.cs:3659). This is the known lossy W3 for vanilla joiners. Modded joiners are exact.
- **R3, equip order.** E-P8 (Order 120) arrives before W15 (999). The joiner's `AnimateEquip` then wakes rigidbodies around the item's stale spawn pose (acs/ItemEquippable.cs:567-581). This is harmless: the joiner's bodies are kinematic or driven by the network.
