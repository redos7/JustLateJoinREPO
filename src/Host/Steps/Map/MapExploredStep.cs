using System;
using System.Collections.Generic;
using LateJoin.Core;
using UnityEngine;

namespace LateJoin.Host.Steps
{
    // W16: a room is revealed on a player's map only when some avatar walks through it on that player's screen
    // (RoomVolumeCheck -> RoomVolume.SetExplored, local, no RPC). Rooms explored before the join stay fogged for
    // the joiner. No vanilla message can reveal them, so the host sends its explored rooms (by position: every
    // client instantiates the same modules at the same place) over the mod channel; a joiner running the mod
    // applies them (Client/MapExploredSync). Vanilla joiners ignore the event.
    internal sealed class MapExploredStep : ICatchUpStep
    {
        public CatchUpStage Stage => CatchUpStage.Generated;
        public int Order => 850;
        public string Name => "Map.Explored";

        public IEnumerable<Action> Build(JoinEntry e)
        {
            if (!Net.IsHost || !(SemiFunc.RunIsLevel() || SemiFunc.RunIsLobby())) yield break;
            yield return () =>
            {
                var rooms = UnityEngine.Object.FindObjectsByType<RoomVolume>(FindObjectsSortMode.None);
                var pos = new List<float>();
                foreach (var rv in rooms)
                {
                    // [18]: the rooms RoomVolume.Setup gave a MapModule (acs/RoomVolume.cs:95). Not `MapModule == null`: once
                    // revealed, MapModule.HideAnimation destroys it (acs/MapModule.cs:36-45), so every finished room read as null.
                    if (rv == null || !rv.Explored || rv.Truck || rv.Extraction || rv.Module == null || rv.Module.StartRoom) continue;
                    var p = rv.transform.position;
                    pos.Add(p.x); pos.Add(p.y); pos.Add(p.z);
                }
                if (pos.Count == 0) return;
                var level = RunManager.instance != null && RunManager.instance.levelCurrent != null ? RunManager.instance.levelCurrent.name : "";
                if (ModChannel.Send(ModChannel.Kind.ExploredRooms, new object[] { level, pos.ToArray() }, e.Player))
                    Log.Debug($"map: sent {pos.Count / 3} explored rooms to {e.Name}");
            };
        }
    }
}
