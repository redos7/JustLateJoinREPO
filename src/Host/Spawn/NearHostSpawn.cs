using LateJoin.Core;
using UnityEngine;
using UnityEngine.AI;

namespace LateJoin.Host.Spawn
{
    // Cfg.Spawn == NearHost: pick a floor spot next to the host for the joiner's own SpawnRPC.
    // Conservative on purpose: any doubt (host dead, tumbling, off the navmesh, cramped, no room volume) means
    // the caller keeps the level's truck spawn point.
    internal static class NearHostSpawn
    {
        private static readonly float[] Rings = { 1.5f, 2.5f, 1f, 3.5f };
        private const int Directions = 12;
        private const float MaxRise = 1f;

        internal static bool TryChoose(PlayerAvatar joiner, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            var host = PlayerAvatar.instance;
            if (host == null || host == joiner || !host.spawned || host.isDisabled || host.deadSet || host.isTumbling) return false;
            // The game samples the navmesh under every avatar each frame; a stale sample means the host is airborne,
            // on furniture, or somewhere enemies cannot path to.
            if (host.LastNavMeshPositionTimer > 0.5f) return false;

            Vector3 origin = host.LastNavmeshPosition;
            Vector3 forward = (host.playerTransform != null ? host.playerTransform : host.transform).forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude < 0.001f ? Vector3.forward : forward.normalized;

            Transform self = joiner.transform.parent != null ? joiner.transform.parent : joiner.transform;
            foreach (float r in Rings)
            {
                for (int i = 0; i < Directions; i++)
                {
                    float yaw = ((i + 1) / 2) * 30f * (i % 2 == 0 ? 1f : -1f);
                    Vector3 candidate = origin + Quaternion.Euler(0f, yaw, 0f) * forward * r;
                    if (!IsSafe(origin, candidate, self, out var ground)) continue;

                    Vector3 look = origin - ground;
                    look.y = 0f;
                    position = ground;
                    rotation = look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look.normalized) : Quaternion.LookRotation(forward);
                    return true;
                }
            }
            return false;
        }

        private static bool IsSafe(Vector3 origin, Vector3 candidate, Transform self, out Vector3 ground)
        {
            ground = candidate;
            Vector3 up = Vector3.up;

            // No spawning through walls or closed doors.
            int wallMask = LayerMask.GetMask("Default", "PhysGrabObjectHinge", "StaticGrabObject");
            if (Physics.Linecast(origin + up, candidate + up, wallMask, QueryTriggerInteraction.Ignore)) return false;

            // Same floor probe the game uses for LastNavmeshPosition (PlayerAvatar.Update).
            int floorMask = LayerMask.GetMask("Default", "NavmeshOnly", "PlayerOnlyCollision");
            if (!Physics.Raycast(candidate + up * 1.2f, Vector3.down, out var hit, 2.4f, floorMask, QueryTriggerInteraction.Ignore)) return false;
            if (hit.normal.y < 0.75f || Mathf.Abs(hit.point.y - origin.y) > MaxRise) return false;
            if (!NavMeshProbe.Sample(hit.point, 0.5f, out var nav)) return false;
            Vector3 d = nav - hit.point;
            d.y = 0f;
            if (d.sqrMagnitude > 0.16f) return false;
            ground = hit.point + up * 0.05f;

            if (!HasRoom(ground, self)) return false;

            // Must be inside the level (a room volume), and not inside an extraction zone.
            bool inRoom = false;
            var vols = Physics.OverlapSphere(ground + up, 0.3f, LayerMask.GetMask("RoomVolume"), QueryTriggerInteraction.Collide);
            foreach (var c in vols)
            {
                var rv = c.GetComponentInParent<RoomVolume>();
                if (rv == null) continue;
                if (rv.Extraction) return false;
                inRoom = true;
            }
            return inRoom;
        }

        private static bool HasRoom(Vector3 ground, Transform self)
        {
            float radius = 0.4f, height = 1.8f;
            int mask = SemiFunc.LayerMaskGetShouldHits();
            var stand = PlayerCollisionStand.instance;
            var capsule = stand != null ? stand.Collider : null;
            if (capsule != null)
            {
                radius = capsule.radius;
                height = capsule.height;
                mask |= stand.LayerMask;
            }
            radius += 0.1f;
            Vector3 a = ground + Vector3.up * (radius + 0.1f);
            Vector3 b = ground + Vector3.up * Mathf.Max(height - radius, radius + 0.1f);
            foreach (var c in Physics.OverlapCapsule(a, b, radius, mask, QueryTriggerInteraction.Ignore))
            {
                if (self == null || !c.transform.IsChildOf(self)) return false;
            }
            return true;
        }
    }

    internal static class NavMeshProbe
    {
        internal static bool Sample(Vector3 pos, float maxDistance, out Vector3 result)
        {
            result = pos;
            if (!NavMesh.SamplePosition(pos, out var hit, maxDistance, NavMesh.AllAreas)) return false;
            result = hit.position;
            return true;
        }
    }
}
