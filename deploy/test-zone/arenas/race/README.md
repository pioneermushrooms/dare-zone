# `race`: the Witch Doom race map

**Witch Doom race map and tileset by ZiGNoTZaG** ([zignotzag.net](http://zignotzag.net)).

The map and tileset come from ZiGNoTZaG's site. No licence is stated there; the owner chose to
use them on Wormhole, credited. They are kept in this repository only, never in the
subspace-foundation repositories.

| File | What it is |
|---|---|
| `race.lvl` | The map, 1024×1024 tiles, with the Witch Doom tileset (`arctos_Zg.bmp`) embedded at its front as classic maps carry theirs. |
| `arena.conf` | A race arena: no guns, bombs, mines or prizes; every ship at its top speed, thrust and turning; the hub's doors open; everyone spawns in the hub. |

The Time Trial pack (`foundation.time-trial`, from oss-client's `examples/time-trial`) times the
three courses. Its `courses.lua` lists them under `race`: West, East and South, each from its
START bar round the track to its FINISH bar. Between laps the pack's panel shows the credit
line. oss-server has no arena greeting, so the credit is on that panel, here and in
`arena.conf`.

## How `race.lvl` was made

The map survives only as a render at one pixel per tile, `../../race-source/WitchDoomRace.png`
(1027×1026). `../../race-source/convert.py` turns it back into tiles:

- **Origin.** The drawing spans x 4..1023 and y 0..1022, so the map's top edge is row 0 and
  its left edge is one of columns 0 to 3. The hub's west and east doors (x = 345 and 679)
  sit symmetric about tile 512 only with the left edge at column 0. So the origin is (0, 0)
  and the render's three extra columns and two extra rows are black margin.
- **Colours.** The render has exactly five colours:

  | Colour | Tile |
  |---|---|
  | black | empty |
  | grey (192,192,192) | wall: tile 23 (grey bolted plate), or tile 2 (small framed gem) for a lone pixel, as in the starfields |
  | cyan (0,255,255) | decoration: fly-under tile 183 (dotted blue plate), not solid |
  | green (0,255,0) | START and FINISH bars and the hub's logo: safe zone, tile 171, not solid |
  | blue (0,0,255) | doors across the ENTER lanes and START bars: tile 162 (vertical) or 166 (horizontal), kept open by `Door:DoorMode = 0` |

- **One pixel, one tile.** Nothing is added, removed or smoothed, so every lane open in the
  render is open in the map, and no wall is added to any lane.
- **Check.** The script reads back the `.lvl` it wrote, renders it at one pixel per tile with
  the same colours and compares that with the source, margins included:
  **0 mismatched pixels** (83,057 tiles: 70,274 walls, 2,505 lone-dot walls, 9,193
  fly-under, 908 safe, 177 doors).

`../../race-source/courses.py` traces each course through `race.lvl`, the junction room shut
off so the route goes round the track, keeping to the middle of the corridors. It places a
checkpoint every 150 tiles and prints the `race` entry for `courses.lua` (31, 39 and 41
checkpoints for West, East and South).

To rebuild (needs Pillow):

```sh
cd deploy/test-zone/race-source
python3 convert.py          # writes ../arenas/race/race.lvl and prints the mismatch count
python3 courses.py          # prints the courses.lua entry
```
