# Late-joiner sync coverage

This folder answers, for every piece of networked state in R.E.P.O. (build 2026-10-29), how a player who joins late gets it. Each file below is a table that gives one category per item and says where that state is covered.

| File | Scope |
|---|---|
| `coverage-rpc0.md` … `coverage-rpc9.md` | All 690 `[PunRPC]` methods in the game, 69 per file |
| `coverage-voice.md` | Voice chat: persistent voice objects, linking, spatial voice, mute and volume, death heads, walkies |
| `coverage-props.md` | Positions and physics of every networked object: valuables, items, carts, doors, held and destroyed objects |
| `coverage-map.md` | The map: explored rooms, geometry, icons for valuables, extraction points, players and enemies |
| `coverage-nonrpc.md` | Everything outside RPCs: the 25 serializers, raw events, room and player properties, Steam lobby data, ownership |

## Categories

- **cache**: the joiner gets this state automatically when it joins. It is replayed from Photon's room cache (cached instantiations and buffered RPCs). The mod wipes the old level's cache at each level change, so only the current level is replayed.
- **serialization**: the state is streamed continuously. The mod also forces one full resend once the joiner's level is built, so objects at rest are included.
- **mod**: one of the mod's catch-up steps sends it to the joiner (`src/Host/Steps/**`). For joiners who run the mod, this also includes the data sent through `ModChannel`.
- **self-healing**: the host re-sends it on its own, or the joiner asks for it.
- **transient**: a sound, effect or impulse with no lasting state.
- **gap**: lasting state that the joiner would never get.

## Result

| Category | Count |
|---|---|
| mod | 234 |
| transient | 346 |
| self-healing | 96 |
| cache | 68 |
| serialization | 27 |
| gap (reported) | 51 |

All 51 reported gaps were checked independently.
- 47 were confirmed.
- 44 of those are now fixed (`src/Host/Steps/Objects/*`, the new player steps, and the client handlers).
- The other 3 cannot be fixed from the host for a vanilla joiner, because no vanilla message carries the state. They are already fixed for joiners who run the mod:
  - explored-room fog on the map;
  - the charging-station crystal count;
  - the map floors of extraction points that were already used.

Some fixes are cosmetic and exact only for joiners who run the mod; for vanilla joiners the mod keeps the safe side and replays nothing destructive. These are the popped blender's cap, wrecked vehicles, and the voice mixer of a dead player whose death could not be replayed. Each step's header comment says which case it is in.

Update: the three items above are now also delivered to vanilla joiners from the host (charging crystals through a cached stats entry, map fog through a host-avatar tour behind the loading screen, extraction floors through an ordered replay). See ../vanilla-sync-research.md.

These tables were written before the 44 fixes, so a row marked **gap** there may now be covered.
