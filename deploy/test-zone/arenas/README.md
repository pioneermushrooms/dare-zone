# Wormhole's arenas

`deploy/deploy-test-zone.sh` installs each `<name>/` folder here as the test zone's
`arenas/<name>/`: its top-level files (`arena.conf` and the map it names), not its subfolders.
Arenas whose files are kept out of this public repository come from the folder named by
`TEST_ZONE_EXTRA_ARENAS` instead, installed the same way. See `deploy/README.md`, "Arenas".

## `race`: the Witch Doom race map

**Witch Doom race map and tileset by ZiGNoTZaG** ([zignotzag.net](http://zignotzag.net)).

ZiGNoTZaG's site states no licence for the map. The product owner chose to use it on Wormhole,
credited, and to keep its files out of public repositories. So `race` is an extra arena: its
`race.lvl` and `arena.conf` are not in this repository, and the deploy installs them from
`TEST_ZONE_EXTRA_ARENAS`. Players get the map from the zone when they enter the arena, as with
any map.

- **The map.** `race.lvl` is the race map rebuilt tile for tile from ZiGNoTZaG's render (one
  pixel per tile), with the Witch Doom tileset embedded at its front as classic maps carry
  theirs. Rendered back, it matches the render exactly.
- **The arena.** `arena.conf` makes it a race arena: no guns, bombs, mines or prizes, so no
  kills; every ship starts at its top speed, thrust and turning; the hub's doors stay open; and
  everyone spawns in the hub.
- **The courses.** The Time Trial pack (`foundation.time-trial`, oss-client
  `examples/time-trial`) times its three courses. Its `courses.lua` lists them under `race`:
  West, East and South, each from its START bar round the track to its FINISH bar. Between
  laps the pack's panel shows the credit line. oss-server has no arena greeting, so the credit
  is on that panel.
