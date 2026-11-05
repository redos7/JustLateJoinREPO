using System.Collections;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Client
{
    // W16 (client side of Host/Steps/Map/MapExploredStep): reveal the rooms the host had explored before we joined.
    internal static class MapExploredSync
    {
        private const float Tolerance = 0.05f;

        internal static void Init() => ModChannel.Register(ModChannel.Kind.ExploredRooms, OnRooms);

        private static void OnRooms(object payload)
        {
            if (!(payload is object[] data) || data.Length != 2 || !(data[0] is string level) || !(data[1] is float[] pos) || pos.Length % 3 != 0) return;
            if (Plugin.Instance != null) Plugin.Instance.StartCoroutine(Apply(level, pos, LevelGenerator.Instance));
        }

        private static IEnumerator Apply(string level, float[] pos, LevelGenerator lg)
        {
            // The message lands about a second after our level is built; wait for the room fog to exist anyway.
            float until = Time.realtimeSinceStartup + 30f;
            while (Time.realtimeSinceStartup < until)
            {
                if (lg == null || LevelGenerator.Instance != lg) yield break; // level changed
                if (lg.Generated && Map.Instance != null) break;
                yield return new WaitForSecondsRealtime(0.25f);
            }
            yield return new WaitForSecondsRealtime(0.5f);
            if (lg == null || LevelGenerator.Instance != lg || RunManager.instance == null || RunManager.instance.levelCurrent == null) yield break;
            if (RunManager.instance.levelCurrent.name != level) yield break;

            var rooms = Object.FindObjectsByType<RoomVolume>(FindObjectsSortMode.None);
            int revealed = 0;
            for (int i = 0; i < pos.Length; i += 3)
            {
                var p = new Vector3(pos[i], pos[i + 1], pos[i + 2]);
                foreach (var rv in rooms)
                {
                    if (rv == null || (rv.transform.position - p).sqrMagnitude > Tolerance * Tolerance) continue;
                    if (rv.SetExplored()) revealed++;
                }
            }
            Log.Info($"client: revealed {revealed} map rooms the team had already explored");
        }
    }
}
