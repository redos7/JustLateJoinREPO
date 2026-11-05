using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;

namespace LateJoin.Host.Steps
{
    // Shop props. All receivers are MasterOnlyRPC; the host sends them targeted.
    internal sealed class GimmickSyncShopStep : ICatchUpStep
    {
        public GimmickSyncShopStep() => GimmickSync.Init();

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 775;
        public string Name => "Gimmick.Shop";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // [26]/[27]: the host's Start picks the song with RandomClipOnAwakeRPC and every impact sends PlayNewClipRPC with
            // the health (both All, unbuffered, acs/ShopRadio.cs:51-69, 136-150); the joiner kept the prefab clip and no
            // smoke. Below half health (the smoke test, :89) PlayNewClipRPC carries both, with one glitch sound, spark and
            // pitch wobble, like a hit. Otherwise RandomClipOnAwakeRPC only swaps the clip. Index = the clip playing on the
            // host. Sent at Generated: the joiner's Start resets syncedHealth (:69) and sets physGrabObject. Skipped when
            // the joiner's generated radio already got the host's last PlayNewClipRPC (clip and health are right there).
            foreach (var r in StickyUtil.All<ShopRadio>())
            {
                if (r == null || GimmickSync.ReachedGenerated(e, WorldClock.At(r, "clip"))) continue;
                yield return () => Radio(r, e);
            }

            // [19]: only WakeUpRPC lights the power switch and its light on clients (acs/ShopKeeper.cs:7005-7020); the
            // buffered state is right but the switch stayed dim. Sent while the host's light is on and the keeper awake.
            // UpdateState(WakeUp) is master-only (:1829-1835); the joiner gets the power-on and switch sounds and a 10 m
            // shake once, and only clears its (empty) ruckus warnings. Its own guard drops it in a ruckus or item flow.
            foreach (var sk in StickyUtil.All<ShopKeeper>())
            {
                if (sk == null || sk.onOffSwitchLight == null || GimmickSync.ReachedGenerated(e, WorldClock.At(sk, "wake"))) continue;
                yield return () =>
                {
                    if (!StickyUtil.Live(sk) || sk.onOffSwitchLight == null || !sk.onOffSwitchLight.activeSelf) return;
                    if (sk.currentState == ShopKeeper.State.Sleeping || sk.InRuckusFlow() || sk.InItemReactionFlow()) return;
                    Net.Rpc(sk, "WakeUpRPC", e.Player);
                };
            }
        }

        // Read untyped: AudioClip lives in UnityEngine.AudioModule, which this project does not reference.
        private static readonly FieldInfo SoundClips = AccessTools.Field(typeof(Sound), "Sounds");
        private static readonly FieldInfo RadioClips = AccessTools.Field(typeof(ShopRadio), "shopMusicClips");

        private static void Radio(ShopRadio r, JoinEntry e)
        {
            if (!StickyUtil.Live(r) || r.shopMusic == null || SoundClips == null || RadioClips == null) return;
            if (!(SoundClips.GetValue(r.shopMusic) is Array playing) || playing.Length == 0) return;
            if (!(RadioClips.GetValue(r) is IList clips)) return;
            int idx = clips.IndexOf(playing.GetValue(0));
            if (idx < 0) return;
            var nv = r.notValuableObject;
            if (nv != null && r.syncedHealth < nv.healthMax / 2)
                Net.Rpc(r, "PlayNewClipRPC", e.Player, idx, r.syncedHealth);
            else
                Net.Rpc(r, "RandomClipOnAwakeRPC", e.Player, idx);
        }
    }

    // Level gimmicks the Sticky.Gimmicks step leaves out.
    internal sealed class GimmickSyncLevelStep : ICatchUpStep
    {
        public GimmickSyncLevelStep() => GimmickSync.Init();

        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 780;
        public string Name => "Gimmick.Level";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost) yield break;

            // [34]: an intact BreakableFloor makes the objects on it unrideable (PhysRidingDisabledSet, sent once per object,
            // acs/BreakableFloor.cs:265-272); the joiner's PlayerCollisionGrounded let it ride them. The receiver only
            // assigns the flag (acs/PhysGrabObject.cs:2363-2370). A floor in Break or Broken cleared it (:197).
            foreach (var f in StickyUtil.All<BreakableFloor>())
            {
                if (f == null || f.physGrabObjects == null) continue;
                if (f.stateCurrent != BreakableFloor.State.Idle && f.stateCurrent != BreakableFloor.State.Breaking) continue;
                foreach (var pgo in f.physGrabObjects)
                {
                    if (pgo == null || !pgo.physRidingDisabled) continue;
                    var p = pgo;
                    yield return () =>
                    {
                        if (p != null && p.physRidingDisabled && p.photonView != null) Net.Rpc(p.photonView, "PhysRidingDisabledRPC", e.Player, true);
                    };
                }
            }

            // [40] (X22): a show in progress (no IPunObservable; ActivateRPC and NextClipRPC are All, unbuffered,
            // acs/AnimatronicScene.cs:314-335). ActivateRPC resets activeIndex to -1 (:449-466), so it plus activeIndex+1
            // NextClipRPCs leaves the joiner on the host's clip, and the host's next live NextClipRPCs (including the end
            // branch, :476-483) line up. All in one action, so no live NextClipRPC from the host's Update lands between.
            // The joiner hears the button press, its button hides after 0.25 s like the host's, the intermediate
            // crossfades are overwritten in the same frame, and the current clip's sounds and texts restart from its start.
            // Investigation and the clip timer are master-only. Skipped when the joiner's generated scene got the start live.
            foreach (var sc in StickyUtil.All<AnimatronicScene>())
            {
                if (sc == null || !sc.active || GimmickSync.ReachedGenerated(e, WorldClock.At(sc, "activate"))) continue;
                yield return () =>
                {
                    if (!StickyUtil.Live(sc) || !sc.active || sc.clips == null) return;
                    int n = sc.activeIndex + 1;
                    if (n <= 0 || n > sc.clips.Count) return;
                    if (!Net.Rpc(sc, "ActivateRPC", e.Player)) return;
                    for (int i = 0; i < n; i++) Net.Rpc(sc, "NextClipRPC", e.Player);
                };
            }

            // [13]/[41] (X21): Halloween only. Runs after World.Extraction (220), whose StateSetRPC(Active) sets the joiner's
            // tower up and enables it (acs/ExtractionPoint.cs:2953-2957, 1094-1104); both receivers drop anything before
            // that (acs/ExtractionHalloweenTower.cs:2098-2112). The reward machine itself is still never replayed.
            if (!SemiFunc.GameEventIsHalloween() || !SemiFunc.RunIsLevel()) yield break;
            foreach (var t in StickyUtil.All<ExtractionHalloweenTower>())
            {
                if (t == null) continue;
                yield return () => Tower(t, e);
            }
        }

        // [13]: after a reward the host is back in Idle with its pillars cleared (PillarClear -> Reward -> Idle); the
        // joiner, which has rewardUsed && !rewardAccepted from the buffered Accepted/Commit RPCs, still showed the full
        // tower. 10 (PillarClear) runs BreakStart(0); 11 then hits the PillarClear -> Reward special case and drops every
        // row at once (BreakTick(BreakDuration) + Settle, :2116-2120); 1 skips Restore because rewardUsed is set
        // (:2125). The joiner ends like the host: Idle, no segments, not Retired, Idle loop. Side effects: one burst of
        // break particles and sounds; IsApproved is true only within that one dispatch. On pillars that are already
        // down BreakStart/BreakTick do nothing, so a joiner that saw the reward live is unchanged. Never (0) Inactive:
        // BreakAll retires the pillars and hides the beams. Before any reward only (1) is sent: the Idle loop; Restore
        // is a no-op on full pillars. Mid-sequence states (Settle through RewardPending) are never touched.
        // [41]: HalloweenPillarLightsRPC only sets the lit segment count (:2098-2105; Pillars.LightCountSet).
        private static void Tower(ExtractionHalloweenTower t, JoinEntry e)
        {
            if (!StickyUtil.Live(t) || !t.isActiveAndEnabled || !t.setup) return;
            if (t.currentState == ExtractionHalloweenTower.State.Idle && !t.rewardAccepted)
            {
                double now = PhotonNetwork.Time;
                if (t.rewardUsed)
                {
                    Net.Rpc(t, "HalloweenStateRPC", e.Player, (int)ExtractionHalloweenTower.State.PillarClear, now);
                    Net.Rpc(t, "HalloweenStateRPC", e.Player, (int)ExtractionHalloweenTower.State.Reward, now);
                }
                Net.Rpc(t, "HalloweenStateRPC", e.Player, (int)ExtractionHalloweenTower.State.Idle, t.stateStartedTime);
            }
            if (t.pillarLightCount >= 0) Net.Rpc(t, "HalloweenPillarLightsRPC", e.Player, t.pillarLightCount);
        }
    }
}
