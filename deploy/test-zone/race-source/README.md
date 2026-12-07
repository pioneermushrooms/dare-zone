# Sources of the `race` arena

**Witch Doom race map and tileset by ZiGNoTZaG** ([zignotzag.net](http://zignotzag.net)). No
licence is stated; used on Wormhole by the owner's choice, credited, and kept in this repository
only.

| File | What it is |
|---|---|
| `WitchDoomRace.png` | The race map as ZiGNoTZaG's site has it: a render at one pixel per tile. |
| `arctos_Zg.bmp` | The Witch Doom tileset, 304×160, the standard 19×10 tiles of 16 px. |
| `convert.py` | Rebuilds `../arenas/race/race.lvl` from the two and checks it against the render. |
| `courses.py` | Traces the three Time Trial courses through `race.lvl` and prints their gates. |

They sit outside `../arenas/` so the deploy installs only the arena's own files. How the
conversion works and what it checked: [`../arenas/race/README.md`](../arenas/race/README.md).
