using System;
using System.Collections.Generic;
using HarmonyLib;
using LateJoin.Core;
using Photon.Pun;
using Photon.Realtime;
using UnityEngine;

namespace LateJoin.Shared
{
    /// <summary>
    /// Keeps a loading player's avatar at its spawn point (Cfg.HoldSpawnPosition).
    /// The host spawns a late avatar as soon as it appears, but the joiner runs that SpawnRPC only after its room cache, up
    /// to several seconds later. Until then its game streams where its own player object stands before any spawn (the avatar's
    /// Awake position, (0, 0, 2), acs/PlayerAvatar.cs:357, :424-427), 25 times a second. So on every screen the avatar jumped
    /// from the spawn point to that spot and back, and a mod that corrects positions (RepoBridge's SpawnBoundary) threw it
    /// back and forth every 0.75 s (field logs 2026-12-17 to 12-20).
    ///
    /// A player who is still loading cannot move: before Generated FixedUpdate pins them to spawnPosition (:742-762), after
    /// it PlayerController does nothing outside gameState.Main. So until their stream first reports the spawn point, every
    /// other position in it is stale. This machine keeps the avatar at the spawn point meanwhile.
    ///
    /// Clients without the mod draw whatever the stream says. For them the host sends the first SpawnRPC to the joiner only,
    /// and to the others once the joiner is there: they see one move instead of there, back and there again.
    /// </summary>
    internal static class SpawnHold
    {
        private sealed class Held
        {
            internal float Since;
            /// <summary>Host: players who did not get the SpawnRPC yet.</summary>
            internal List<Player> Withheld;
        }

        /// <summary>A streamed position this close to the spawn point means the owner has applied its spawn.</summary>
        private const float AtSpawn = 1.5f;
        /// <summary>A re-spawn this close to where a loading player already stands changes nothing.</summary>
        private const float SameSpotRange = 1f;

        private static readonly Dictionary<PlayerAvatar, Held> Avatars = new Dictionary<PlayerAvatar, Held>();

        static SpawnHold()
        {
            JoinTracker.NewLevel += () => Avatars.Clear();
        }

        private static bool On => Cfg.HoldSpawnPosition != null && Cfg.HoldSpawnPosition.Value;

        internal static bool Any => Avatars.Count > 0;

        /// <summary>A SpawnRPC ran on this machine for <paramref name="a"/>. A later one just moves the held spot (spawnPosition).</summary>
        internal static void OnSpawned(PlayerAvatar a)
        {
            if (!On || !a.spawned || SemiFunc.MenuLevel() || Avatars.ContainsKey(a) || !LoadingPlayers.IsLoading(a)) return;
            Avatars[a] = new Held { Since = Time.realtimeSinceStartup };
        }

        /// <summary>The avatar is held and its next streamed position must be checked. Lets go of it when it no longer applies.</summary>
        internal static bool Holds(PlayerAvatar a)
        {
            if (!Avatars.ContainsKey(a)) return false;
            // Playing, or something on this side moves the avatar (a tumble drives clientPosition itself).
            if (On && LoadingPlayers.IsLoading(a) && !a.isTumbling && !a.deadSet && !a.isDisabled) return true;
            Release(a, a.clientPosition, a.clientRotation, "not loading any more");
            return false;
        }

        /// <summary>A stream packet for a held avatar was read; clientPosition and clientRotation are what it said.</summary>
        internal static void OnStream(PlayerAvatar a, bool positionRead)
        {
            if (positionRead)
            {
                if ((a.clientPosition - a.spawnPosition).sqrMagnitude <= AtSpawn * AtSpawn)
                {
                    Release(a, a.spawnPosition, a.spawnRotation, "is at the spawn point");
                    return;
                }
                // Only a player in Main can walk (acs/PlayerController.cs:662-667): never hold back someone who plays.
                if (a.isMoving)
                {
                    Release(a, a.clientPosition, a.clientRotation, "moves");
                    return;
                }
            }
            a.clientPosition = a.spawnPosition;
            a.clientRotation = a.spawnRotation;
            a.clientPhysRiding = false; // would drag the visuals to whatever the stale spot stands on
        }

        private static void Release(PlayerAvatar a, Vector3 position, Quaternion rotation, string why)
        {
            if (!Avatars.TryGetValue(a, out var h)) return;
            Avatars.Remove(a);
            Log.Debug($"spawn hold: {a.playerName} {why} ({Time.realtimeSinceStartup - h.Since:0.0}s after the spawn)");
            SendWithheld(a, h.Withheld, position, rotation);
        }

        private static void SendWithheld(PlayerAvatar a, List<Player> withheld, Vector3 position, Quaternion rotation)
        {
            if (withheld == null || !Net.IsHost) return;
            foreach (var p in withheld) Net.Rpc(a.photonView, "SpawnRPC", p, position, rotation, false);
        }

        /// <summary>
        /// Host: replaces PlayerAvatar.Spawn's send to All for a late joiner's first spawn in a running level. Returns false
        /// when nothing was sent; the caller then runs the original.
        /// </summary>
        internal static bool SendFirstSpawn(PlayerAvatar a, Vector3 position, Quaternion rotation, bool debug)
        {
            var lg = LevelGenerator.Instance;
            if (!On || !Net.IsHost || a.spawned || lg == null || !lg.Generated || !LoadingPlayers.IsLoading(a)) return false;
            var owner = a.photonView.Owner; // not null: IsLoading looked it up
            var withheld = new List<Player>();
            // A client with the mod holds the avatar itself, and needs the SpawnRPC to know where.
            bool sent = Net.TargetedFanout(a.photonView, "SpawnRPC", p =>
            {
                if (p.ActorNumber == owner.ActorNumber || ModChannel.ModdedActors.Contains(p.ActorNumber)) return false;
                withheld.Add(p);
                return true;
            }, position, rotation, debug);
            if (!sent) return false;
            // The fan-out's local half has just run OnSpawned. Without a hold nothing would ever send the rest.
            if (Avatars.TryGetValue(a, out var h)) h.Withheld = withheld;
            else SendWithheld(a, withheld, position, rotation);
            return true;
        }

        /// <summary>Host: a re-spawn of a loading player to where they already are. It moves nobody here, but on other screens it
        /// is one more jump, and it can pull the joiner back when they have just started to walk.</summary>
        internal static bool IsNoOpRespawn(PlayerAvatar a, Vector3 position) =>
            On && a.spawned && LoadingPlayers.IsLoading(a) && (position - a.spawnPosition).sqrMagnitude <= SameSpotRange * SameSpotRange;
    }

    [HarmonyPatch(typeof(PlayerAvatar), "SpawnRPC")]
    internal static class SpawnHoldStart
    {
        [HarmonyPostfix]
        [HarmonyWrapSafe]
        private static void Postfix(PlayerAvatar __instance)
        {
            if (__instance != null) SpawnHold.OnSpawned(__instance);
        }
    }

    [HarmonyPatch(typeof(PlayerAvatar), nameof(PlayerAvatar.OnPhotonSerializeView))]
    internal static class SpawnHoldStream
    {
        // Outside anything the game reads from a stream (clamped to 1000 m). Tells a packet the game refused, which leaves
        // clientPosition alone, from one that says "at the spawn point".
        private const float UnreadY = -1000000f;

        [HarmonyPrefix]
        private static void Prefix(PlayerAvatar __instance, PhotonStream stream, bool __runOriginal, out bool __state)
        {
            __state = false;
            if (!__runOriginal || !SpawnHold.Any) return;
            try
            {
                if (__instance == null || stream == null || stream.IsWriting || !SpawnHold.Holds(__instance)) return;
                __instance.clientPosition = new Vector3(0f, UnreadY, 0f);
                __state = true;
            }
            catch (Exception e) { Log.Warn("spawn hold failed: " + e.GetBaseException().Message); }
        }

        // A finalizer, so the marker never stays in clientPosition, even when the game's own read throws.
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception, PlayerAvatar __instance, bool __state)
        {
            if (__state)
            {
                bool read = __instance.clientPosition.y > UnreadY * 0.5f;
                try { SpawnHold.OnStream(__instance, read); }
                catch (Exception e)
                {
                    if (!read) __instance.clientPosition = __instance.spawnPosition;
                    Log.Warn("spawn hold failed: " + e.GetBaseException().Message);
                }
            }
            return __exception;
        }
    }
}
