// The training arena's map: a walled 200x200 play area in the middle of the 1024x1024 grid with
// the tutorial's places. SPOTS are tile coordinates; script.json (its "spots", warps, cast points) and
// deploy/arenas/#training/arena.conf (spawns, flag and ball) use the same numbers, and
// tests/js/tutorial-lvz.test.js checks they agree.
//
//   start  - where the Warbird spawns (Spawn:Team0-X/Y), south of the base
//   beacon - the spot to fly to (LVZ map object 4200), open space between the start and the base door
//   target - where the shooting-practice Javelin is put, near the beacon
//   base   - the enemy base: a walled room (base.room, 50x36 tiles, walls two thick) round the flag, its
//            one door in the south wall, facing the start. The base spot is just inside the door, the
//            centre of the mission's Reach check (radius 7 in script.json: the door's row is in it).
//            The bots (Spawn:Team1) spawn in it and the ambush swarm is put round the flag.
//   door   - just inside the door, where a skipped mission puts the player (script.json warpOnSkip)
//   doorWall - the door's gap in the base's south wall (both wall rows, the door's columns): the tiles the
//            zone bricks over while the fight has the engines off (script.json doorWall), so the player can't drift out
//   flag   - Flag:SpawnX/Y of the one carried flag, inside the base
//   green  - the green field: open space at the map centre, where Continuum puts greens
//            (Prize:MinimumVirtual tiles around the centre)
//   safe   - a block of safe-zone tiles
//   ball   - Soccer:SpawnX/Y of the one ball; the goal is a mouth in the east wall nearby
//   home   - where the flag step wants the flag brought: open space in the start area, just north of the spawn
"use strict";

const path = require("node:path");
const fs = require("node:fs");

const N = 1024;
const WWW = path.join(__dirname, "../../src/Dare.Arenas/Web/wwwroot");
const WALL = 1, SAFE = 171, GOAL = 172;
const BOUNDS = { lo: 412, hi: 611 };
const SPOTS = {
  start: { x: 450, y: 562 },
  beacon: { x: 450, y: 512 },
  target: { x: 458, y: 506 },
  base: { x: 450, y: 452, room: { x0: 425, y0: 424, x1: 474, y1: 459 } },
  door: { x: 450, y: 455 },
  doorWall: { x0: 447, y0: 458, x1: 453, y1: 459 },
  flag: { x: 450, y: 440 },
  green: { x: 512, y: 512 }, greenRadius: 20,
  safe: { x: 570, y: 450 },
  ball: { x: 560, y: 585 },
  goal: { x: 608, y: 585 },
  home: { x: 450, y: 556 },
};

function build() {
  const g = new Uint8Array(N * N);
  const set = (x, y, t) => { g[y * N + x] = t; };
  const rect = (x0, y0, x1, y1, t) => { for (let y = y0; y <= y1; y++) for (let x = x0; x <= x1; x++) set(x, y, t); };
  const { lo, hi } = BOUNDS;

  // border, two tiles thick
  rect(lo, lo, hi, lo + 1, WALL); rect(lo, hi - 1, hi, hi, WALL);
  rect(lo, lo, lo + 1, hi, WALL); rect(hi - 1, lo, hi, hi, WALL);

  // the enemy base: walls two thick round the room, a door in the south wall facing the start
  const { room: B } = SPOTS.base;
  rect(B.x0, B.y0, B.x1, B.y0 + 1, WALL); rect(B.x0, B.y1 - 1, B.x1, B.y1, WALL);
  rect(B.x0, B.y0, B.x0 + 1, B.y1, WALL); rect(B.x1 - 1, B.y0, B.x1, B.y1, WALL);
  const D = SPOTS.doorWall;
  rect(D.x0, D.y0, D.x1, D.y1, 0);

  // safe zone, in a three-sided bay
  const s = SPOTS.safe;
  rect(s.x - 4, s.y - 4, s.x + 4, s.y + 4, SAFE);
  rect(s.x - 6, s.y - 6, s.x + 6, s.y - 6, WALL);
  rect(s.x + 6, s.y - 6, s.x + 6, s.y + 6, WALL);
  rect(s.x - 6, s.y + 6, s.x + 6, s.y + 6, WALL);

  // the goal: a mouth in the east wall with posts either side
  const gl = SPOTS.goal;
  rect(gl.x, gl.y - 8, gl.x + 1, gl.y + 8, GOAL);
  rect(gl.x - 8, gl.y - 10, gl.x + 1, gl.y - 9, WALL);
  rect(gl.x - 8, gl.y + 9, gl.x + 1, gl.y + 10, WALL);

  // a few rocks so it doesn't read as an empty box
  rect(520, 436, 524, 439, WALL);
  rect(428, 510, 430, 517, WALL);
  rect(590, 486, 594, 488, WALL);
  rect(480, 590, 486, 592, WALL);
  rect(536, 548, 538, 551, WALL);

  // walls get the standard tile layout's pieces (as the map editor does)
  globalThis.window ??= globalThis;
  require(path.join(WWW, "autotile.js"));
  const spec = JSON.parse(fs.readFileSync(path.join(WWW, "tile-layout.json"), "utf8"));
  const layout = window.Autotile.fromSpec(spec).layouts[0];
  if (!layout) throw new Error("tile-layout.json has no layout");
  window.Autotile.tidy(g, layout, [lo, lo, hi, hi]);
  return g;
}

/**
 * The map as .lvl bytes, with the standard tileset (standard-tiles.bmp, the art the layout's tile numbers
 * are slots of) in front: on Continuum's default tileset the same numbers are other pieces and the walls
 * don't join. A .bmp's own size field is where the tile data starts, so the file goes in as it is.
 */
function lvl(grid = build()) {
  globalThis.window ??= globalThis;
  require(path.join(WWW, "lvl.js"));
  return window.Lvl.serialize(grid, new Uint8Array(fs.readFileSync(path.join(WWW, "standard-tiles.bmp"))));
}

module.exports = { BOUNDS, SPOTS, build, lvl };
