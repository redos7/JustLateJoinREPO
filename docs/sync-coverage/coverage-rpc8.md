# Late-join sync coverage: chunk 8 (69 RPCs)

Categories: (1) room cache, (2) serialization, (3) mod catch-up step, (4) self-healing, (5) transient, (6) gap.
File references: `acs/` = game decompile, `src/` = mod source. The send-site lists in chunk8 merge RPCs that share a name across classes. Each row classifies only the receiver class it names, using that class's own send site.

| rpc | cat | reason / where covered |
|---|---|---|
| AmbienceBreakers.PlaySoundRPC | 5 | One-shot ambience sound at a position (acs/AmbienceBreakers.cs:157-174). |
| AnimatronicScene.ActivateRPC | 6 | Starts the show: `active`, `activeIndex=-1`, button pressed and hidden after 0.25 s (acs/AnimatronicScene.cs:449-466). It is not replayed on purpose (X22, src/Host/Steps/Sticky/StickyGimmicksStep.cs:10). See the GAP notes. |
| AnimatronicScene.NextClipRPC | 6 | `activeIndex++` and a crossfade to `clips[activeIndex]`. The end branch runs only when `activeIndex >= clips.Count` (acs/AnimatronicScene.cs:469-508). A joiner that joins mid-show starts at index 0, so it plays the wrong clips, misses the end branch and is left in a wrong pose. See the GAP notes. |
| Enemy.FreezeRPC | 3 | Sticky.Enemies X32 sends the remaining `FreezeTimer` (src/Host/Steps/Sticky/StickyEnemiesStep.cs:105-113). |
| Enemy.EnemyTeleportedRPC | 2 | Snaps the position. Afterwards the Enemy serializer streams the position (acs/Enemy.cs:455-466, 483-497). |
| EnemyBang.UpdateStateRPC | 4 | Sent All on every host state change (acs/EnemyBang.cs:651-665). Clients use it only for animation (EnemyBangAnim.cs:143-252). The Idle/Roam/Move states cycle. |
| EnemyBang.FuseRPC | 5 | The fuse lasts at most 15 s (`fuseLerp += dt/15`) and ends in the explosion and Despawn (acs/EnemyBang.cs:770-792). It only drives the fuse loop sound pitch on clients. |
| EnemyBang.ExplodeRPC | 5 | Particles plus a short-lived explosion hurt collider (acs/EnemyBang.cs:972-984). The despawn arrives separately. |
| EnemyBang.TalkBreakerRPC | 5 | Voice sound (acs/EnemyBang.cs:987-1000). |
| EnemyBang.ExplosionTellRPC | 5 | 2 s stun-loop pause plus a sound (acs/EnemyBang.cs:1003-1010). |
| EnemyBang.SetHeadRPC | 3 | Sticky.Enemies [33] BangHead sends the one remaining head index (src/Host/Steps/Sticky/StickyEnemiesStep.cs:115-121,156-167). The live copy is tracked through src/Host/Steps/Sticky/StickyUtil.cs:67-72. |
| EnemyBang.SetVoicePitchRPC | 3 | Sticky.Enemies sends `soundIdleBreaker.Pitch` (src/Host/Steps/Sticky/StickyEnemiesStep.cs:122-126). |
| EnemyHunter.UpdateStateRPC | 4 | Sent All on every change (acs/EnemyHunter.cs:715-721). The receiver only sets state and triggers the spawn anim or humming stop (:960-974). |
| EnemyHunter.UpdateVerticalAimRPC | 4 | Re-sent at most once a second whenever the aim changes (acs/EnemyHunter.cs:788-796). |
| EnemyHunter.ShootRPC | 5 | Tracer, a 0.25 s hurt collider, effects and sounds (acs/EnemyHunter.cs:986-1026). |
| EnemyHunter.UpdateInvestigationPoint | 4 | Re-sent Others before every Investigate or Aim transition (acs/EnemyHunter.cs:652,673,689,705). |
| EnemyRobe.UpdateStateRPC | 4 | Sent All on every change (acs/EnemyRobe.cs:572-585). Animation only (:841-852). |
| EnemyRobe.TargetPlayerRPC | 4 | Re-sent on every new target (acs/EnemyRobe.cs:630,685). Clients use it only for the DoNotLook effect when the target is local (:188-191). A target picked before the join cannot be the joiner. |
| EnemyRobe.UpdateOnScreenRPC | 4 | Sent on change, and false when leaving TargetPlayer (acs/EnemyRobe.cs:179-185,728-734). Only matters with a local target, which is always sent live. |
| EnemyRobe.AttackImpulseRPC | 5 | One-frame animation trigger (acs/EnemyRobe.cs:881-887). |
| EnemyRobe.LookUnderAttackImpulseRPC | 5 | One-frame animation trigger (acs/EnemyRobe.cs:890-896). |
| EnemyRobe.IdleBreakRPC | 5 | One-frame animation trigger (acs/EnemyRobe.cs:899-905). |
| EnemyValuableThrower.UpdateStateRPC | 4 | Sent All on every change (acs/EnemyValuableThrower.cs:595-602). Clients use it only for the PlayerEyesOverride band (:60-69). |
| EnemyValuableThrower.NoticeRPC | 5 | Only calls `anim.NoticeSet` (acs/EnemyValuableThrower.cs:727-733). |
| EnemyValuableThrower.UpdatePlayerTargetRPC | 4 | Re-sent Others on every target change (acs/EnemyValuableThrower.cs:532-537,570-575). Clients never read `playerTarget`, because Update returns early for non-masters (:70-73). |
| FrogTrap.FrogJumpRPC | 5 | Jump sound and a feet animation impulse. Force is applied only on the owner (acs/FrogTrap.cs:142-182). |
| FrogTrap.GrabReleaseRPC | 5 | Camera shake plus a 1 s `grabDisableTimer` (acs/FrogTrap.cs:237-245). |
| GumballValuable.PlayerStateChangedRPC | 4 | Per-player sight flags, re-sent on every sight change. All are cleared to false when the gumball goes idle (acs/GumballValuable.cs:366-412). The list sizing is X16 (src/Host/Spawn/GumballPlayerLists.cs). The comment is in src/Host/Steps/Sticky/StickyValuablesStep.cs:11. |
| Larva.StateSetRPC | 3 | Covered by Larva.OnPlayerEnteredRoom -> StateSnapshotRPC, which World.VanillaSnapshots re-runs at Generated (acs/Larva.cs:569-575; src/Host/Steps/World/SnapshotSteps.cs:24). |
| Larva.StateSnapshotRPC | 3 | Sent to `_newPlayer` by vanilla (acs/Larva.cs:573). World.VanillaSnapshots re-runs it after the joiner is Generated (src/Host/Steps/World/SnapshotSteps.cs:24,34-41). |
| Larva.TargetSetRPC | 3 | The snapshot carries `playerTargetViewID` (acs/Larva.cs:573,1093-). It is re-run by World.VanillaSnapshots. |
| LightManager.FlickeringLightBurstStartRPC | 5 | A timed flicker burst (acs/LightManager.cs:541-547). |
| PaperInteraction.SyncPaperVisual | 1 | AllBuffered from Start (acs/PaperInteraction.cs:34). This level's copy survives the wipe (src/Host/Cache/LevelCacheWipe.cs). Legacy class, only PaperPick/PickerController refer to it. |
| PaperInteraction.DestroyPaper | 1 | A request to MasterClient. The host then calls PhotonNetwork.Destroy, which runs ServerCleanInstantiateAndDestroy and cleans the room cache (acs/PaperInteraction.cs:54,75-82; pun PhotonNetwork.cs:3114-3117). |
| PhysGrabHinge.CloseImpulseRPC | 3 | `closed` defaults to true (acs/PhysGrabHinge.cs:56). World.Hinges sends Open, Break or Destroy for every hinge that is not closed (src/Host/Steps/World/ItemSteps.cs:109-135). |
| PhysGrabHinge.OpenImpulseRPC | 3 | World.Hinges sends it when `!closed` (src/Host/Steps/World/ItemSteps.cs:132-133). |
| PhysGrabHinge.HingeBreakRPC | 3 | World.Hinges sends it when `broken` (src/Host/Steps/World/ItemSteps.cs:127-130). |
| PhysGrabHinge.DestroyHingeRPC | 3 | World.Hinges sends it when `dead` (src/Host/Steps/World/ItemSteps.cs:122-125). |
| PlayerTumble.SetupRPC | 1 | OthersBuffered (acs/PlayerTumble.cs:144). P3 delays it until the steamID is known (src/Host/Spawn/SetupSteamIdWait.cs:75-). The link is recorded by PlayerLinks (src/Host/Steps/Players/PlayerLinks.cs:147-155). |
| PlayerTumble.TumbleImpactRPC | 5 | A hurt freeze of 0.15 s, particles and shake (acs/PlayerTumble.cs:572-618). |
| PlayerTumble.TumbleOverrideRPC | 3 | Players.State E-P3 sends `TumbleOverrideRPC(true)` (src/Host/Steps/Players/PlayerStateStep.cs:58-69). |
| PlayerTumble.TumbleOverrideTimeRPC | 5 | Sent to MasterClient. The timer is read only by the host's TumbleRequestRPC check (acs/PlayerTumble.cs:654-664). |
| PlayerTumble.TumbleStunTimeRPC | 5 | Sent to MasterClient. Its receiver is host-only (acs/PlayerTumble.cs:675-686). |
| PlayerTumble.TumbleForceRPC | 5 | Sent to MasterClient. A force impulse (acs/PlayerTumble.cs:695-705). |
| PlayerTumble.TumbleTorqueRPC | 5 | Sent to MasterClient. A torque impulse (acs/PlayerTumble.cs:714-724). |
| PlayerTumble.TumbleRequestRPC | 5 | Owner-to-master request. The resulting state travels in TumbleSetRPC (acs/PlayerTumble.cs:755-765). |
| PlayerTumble.TumbleSetRPC | 3 | Players.State E-P3 sends `TumbleSetRPC(true,false,rev)` for tumbling players (src/Host/Steps/Players/PlayerStateStep.cs:67). |
| PlayerTumble.ImpactHurtSetRPC | 5 | Sent only to the owner. A short `impactHurtTimer` (acs/PlayerTumble.cs:916-940). |
| PlayerTumble.BreakFreeRPC | 5 | Shake, TumbleBreakFree and the pull-distance nudge (acs/PlayerTumble.cs:952-968). |
| RockSlide.RockSlideRPC | 5 | Sound and shake. The rocks are host InstantiateRoomObjects, so they come from the cache (acs/RockSlide.cs:312-324). |
| RoundDirector.StartRoundRPC | 3 | World.Round sends `haulGoal` (src/Host/Steps/World/RoundSteps.cs:22-23). |
| RoundDirector.RequestExtractionPointActivationRPC | 5 | Client-to-master request. The state travels in ExtractionPointActivateRPC (acs/RoundDirector.cs:182-200). |
| RoundDirector.ExtractionPointActivateRPC | 3 | World.Extraction sends it for the current point (src/Host/Steps/World/RoundSteps.cs:177-185). |
| RoundDirector.ExtractionPointsUnlockRPC | 3 | World.Extraction sends it when no point is active (src/Host/Steps/World/RoundSteps.cs:196-197). |
| RoundDirector.ExtractionCompletedAllRPC | 3 | World.Extraction W17 sends it unless the joiner saw it live (src/Host/Steps/World/RoundSteps.cs:199-201). |
| TrapTypeIdentifier.DestroyTrigger | 1 | AllBuffered at level setup (acs/TrapDirector.cs:108,139). It is this level's, so it survives the wipe. |
| TrapTypeIdentifier.DestroyTrap | 1 | AllBuffered at level setup (acs/TrapDirector.cs:117,148). |
| TruckScreenText.InitializeTextTypingRPC | 3 | World.TruckScreen W12 sends it when the screen `started` (src/Host/Steps/World/ShopTruckSteps.cs:19-22). |
| TruckScreenText.StartChatRPC | 5 | `chatActive` while a player holds the screen to type. It ends on its own or through ReleaseChatRPC (acs/TruckScreenText.cs:894-900, 935-960). |
| TruckScreenText.NextLineRPC | 4 | Carries `_currentLineIndex`, which a client adopts (acs/TruckScreenText.cs:1046-1055). Each new line resyncs the joiner after World.TruckScreen sets the page. |
| TruckScreenText.SelfDestructPlayersOutsideTruckRPC | 3 | World.TruckScreen sends it when `selfDestructingPlayers` is set (src/Host/Steps/World/ShopTruckSteps.cs:34-36). |
| TruckScreenText.ChatMessageSendRPC | 5 | Sets the nickname for the next line, fires `onChatMessage` and starts a 3 s cooldown (acs/TruckScreenText.cs:1074-1081,1106-1112). The page it leads to is covered by GotoPageRPC. |
| TruckScreenText.EngineStartRPC | 5 | Sound (acs/TruckScreenText.cs:1141-1147). |
| TruckScreenText.MessageSendCustomRPC | 5 | Appends one line (chat, heal or race countdown) to a scrolling 12-line log (acs/TruckScreenText.cs:1176-1220, 501-511). It is history, not state. |
| TruckScreenText.GotoPageRPC | 3 | World.TruckScreen sends `currentPageIndex` (src/Host/Steps/World/ShopTruckSteps.cs:24-27). |
| TruckScreenText.ReleaseChatRPC | 5 | Clears the chat box (acs/TruckScreenText.cs:1313-1322). |
| TruckScreenText.PlayerChatBoxStateUpdateRPC | 3 | World.TruckScreen sends it when the state is not Idle (src/Host/Steps/World/ShopTruckSteps.cs:28-29). |
| ValuableDesertExplosiveTower.StateSetRPC | 5 | Trigger lasts at most 3 s and then goes to Reset (0.2 s) or Explode, after which the object is destroyed (acs/ValuableDesertExplosiveTower.cs:138-262). Not replayed on purpose (src/Host/Steps/Sticky/StickyValuablesStep.cs:7-8). |
| ValuableWizardTimeGlass.SetStateRPC | 4 | Active exactly while grabbed. The host sends Idle on release (acs/ValuableWizardTimeGlass.cs:85-92,117-120,138-158). This is the grab-driven re-sync noted in src/Host/Steps/Sticky/StickyValuablesStep.cs:8. Residual: a joiner that grabs a glass someone else already holds gets no slow-time effect until the glass goes Idle and Active again. |

Counts: cache 5, serialization 1, mod 20, self-healing 12, transient 29, gap 2 (69 total).

## GAP notes

- **AnimatronicScene show in progress (low, cosmetic: wrong animatronic pose).** One gap, made of ActivateRPC and NextClipRPC.
  - State: `active` and `activeIndex`, the current clip (acs/AnimatronicScene.cs:176-180). The class has no serializer, and both RPCs are RpcTarget.All, unbuffered (:318, :330).
  - Symptom: a joiner who joins mid-show has `active=false` and `activeIndex=0`. The live NextClipRPCs then crossfade the animator to clips 1, 2, ... while the host plays clip k+1, k+2, ... No clip sounds or texts play, because ActiveLogic returns when `!active` (:338-343). The host's last NextClipRPC never reaches `activeIndex >= clips.Count` on the joiner, so the end branch (:476-483) does not run. The joiner is left in a mid-show pose that differs from the host's, and stays that way until the button is pressed again. The joiner's button object is never hidden, but grabbing it does nothing harmful.
  - Host-side vanilla fix: yes. When `scene.active` is true on the host, send in one action: `Net.Rpc(scene, "ActivateRPC", e.Player)` (`private void ActivateRPC(PhotonMessageInfo)`, no args, guard `SemiFunc.MasterOnlyRPC`), then `Net.Rpc(scene, "NextClipRPC", e.Player)` (`private void NextClipRPC(PhotonMessageInfo)`, no args, guard `MasterOnlyRPC`) `scene.activeIndex + 1` times.
    - ActivateRPC sets `activeIndex=-1`, so the joiner then lands on the host's index. The host's later live NextClipRPCs line up, including the end branch.
    - Side effects: ActivateRPC plays the button-press sound and spring and hides the button after 0.25 s. Each NextClipRPC crossfades (the in-between ones are overwritten within the same frame) and restarts the current clip's sound and text schedule from the clip start. So the joiner hears or sees the current clip's remaining cues offset by the time already elapsed.
    - Read `activeIndex` inside the action so no live NextClip can interleave. This contradicts the X22 note's claim that a replay "would restart the show from clip 0": stepping NextClip avoids that.
  - Evidence: acs/AnimatronicScene.cs:252-256 (master-only start), 314-335 (send sites), 338-350 (master-only clip advance), 449-508 (receivers). In src, nothing replays it: grep for AnimatronicScene finds only the skip comment in src/Host/Steps/Sticky/StickyGimmicksStep.cs:10.
