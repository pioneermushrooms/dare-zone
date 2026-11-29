// The tutorial arena's generated files: node --test tests/js
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");

const ROOT = path.join(__dirname, "../..");
const Lvz = require(path.join(ROOT, "src/Dare.Arenas/Web/wwwroot/lvz.js"));
const Build = require(path.join(ROOT, "tools/tutorial-lvz/build.js"));
const TrainingMap = require(path.join(ROOT, "tools/tutorial-lvz/map.js"));
const Font = require(path.join(ROOT, "tools/tutorial-lvz/font.js"));
const Portrait = require(path.join(ROOT, "tools/tutorial-lvz/portrait.js"));

const ARENA = path.join(ROOT, "deploy/arenas/#training");
const script = JSON.parse(fs.readFileSync(path.join(ROOT, "src/Dare.Arenas/tutorial/script.json"), "utf8"));
// AllLines(): step lines in file order, then prompts; Index from 0
const lines = [...script.steps.flatMap((s) => s.lines.map((text) => ({ text }))), ...script.prompts.map((p) => ({ text: p.text, id: p.id }))]
  .map((l, index) => ({ ...l, index }));
const SC = 5; // ServerControlled
const TOPMOST = 7;

let built;
const model = async () => (built ??= await Build.buildLvz(script));
const byId = (lvz, id) => lvz.objects.filter((o) => o.id === id);
const imageOf = async (lvz, o) => {
  const im = lvz.images[o.image];
  const f = lvz.files.find((x) => x.name === im.file);
  return Lvz.decodeBmp(await Lvz.fileData(f));
};
const overlaps = (a, b) => a[0] < b[2] && b[0] < a[2] && a[1] < b[3] && b[1] < a[3];

// ---- where the HUD really is ------------------------------------------------------------------------
// The Dare client's layout, copied from crates/oss-client/src/game/hud.rs in dare-client (UI scale 1), whose
// anchors were measured against Continuum at 1888x1016 (hud.rs the_lvz_anchors_match_continuum_at_1888x1016).
// If hud.rs changes, change these and re-check the placements in build.js.
const RADAR_MARGIN = 6; // hud.rs RADAR_MARGIN
const radarDim = (w) => (Math.floor(Math.floor(w / 6) / 4) * 8) / 2; // hud.rs small_radar_dim (u32 maths)
const iconsTop = (h) => Math.floor(h * 0.57 + 1 - 100) - 20; // hud.rs icons_top, ICONS_TOP_MEASURED_SHIFT 20
const ICON_PITCH = 25, SPECIALS = 7, WEAPONS = 6, ICON = [26, 24]; // hud.rs draw_items (icons 26x24, 25 apart)
const COUNT_TAB_RIGHT = 23 + 11; // draw_items: the icondoor count, 11 wide at x 23
const BAR_HALF = 240, GAUGE_H = 28; // hud.rs BAR_HALF; the hlthbar frame, 116x28 at y 0
const DIGIT = [16, 24], ENERGY_DIGITS = 4; // draw_energy's engyfont; this arena's Warbird has 1200, 2000 at most
const RADAR_TEXT_UP = 16, GLYPH = [8, 12]; // draw_radar: the clock line's top 16px above the radar, 8x12 font
const LONGEST_RADAR_LINE = "12:59pm  T20"; // radar_text: clock_text, two spaces, map_coordinate
// chat.rs visible_rows (no chat-lines setting); sandbox.rs: chat_top = view_h - 16 - rows * 12
const chatTopOf = (h) => h - 16 - (Math.floor(h / 100) + 1) * 12;
const chatRight = (w) => 4 + 8 * Math.max(16, Math.floor((w - radarDim(w) - 12) / 8)); // sandbox.rs draw_log, chat_width
// statbox.rs, Names view: BORDER 3, HEADER_HEIGHT 14, ROW 12, width 108; sandbox.rs draw_statbox puts reference 3
// at (x + w + 3, y + h): (114, 19 + 12 * rows)
const statboxCorner = (rows) => [3 + 108 + 3, 3 + 14 + 2 + 12 * rows];
const TUTORIAL_PILOTS = 8; // the player, the target, the 5-bot swarm and the teammate

/** The twelve anchors (hud.rs screen_refs) and each HUD part's rectangles [x0, y0, x1, y1] on a w x h screen.
 *  `over` swaps in Continuum's own numbers where they differ. */
function hud(w, h, over = {}) {
  const dim = radarDim(w), rx = w - dim - RADAR_MARGIN, ry = h - dim - RADAR_MARGIN, top = iconsTop(h), cx = Math.floor(w / 2);
  const corner = over.statbox ?? statboxCorner(TUTORIAL_PILOTS), chatTop = over.chatTop ?? chatTopOf(h);
  const line = over.radarLine ?? LONGEST_RADAR_LINE, textLeft = rx + dim - GLYPH[0] * line.length;
  const refs = [[0, 0], [cx, Math.floor(h / 2)], [w, h], corner, [26, top], [26, top + SPECIALS * ICON_PITCH], [cx, GAUGE_H],
    [0, chatTop], [rx, ry], [textLeft, ry - RADAR_TEXT_UP], [w - 26, top], [w - 26, top + WEAPONS * ICON_PITCH]];
  const parts = {
    radar: [Math.min(rx - 1, textLeft), ry - RADAR_TEXT_UP, rx + dim + 1, ry + dim + 1], // with its border and clock line
    energy: [cx - BAR_HALF, 0, cx + BAR_HALF, GAUGE_H],
    energynumber: [w - DIGIT[0] * ENERGY_DIGITS, 0, w, DIGIT[1]],
    statbox: [over.statbox ? 0 : 3, over.statbox ? 0 : 3, corner[0], corner[1]],
    items: [0, top, over.countTabRight ?? COUNT_TAB_RIGHT, top + (SPECIALS - 1) * ICON_PITCH + ICON[1]],
    weapons: [w - ICON[0], top, w, top + (WEAPONS - 1) * ICON_PITCH + ICON[1]],
    chat: [0, chatTop, chatRight(w), h],
  };
  // the room for three more chat lines above them, which the mentor box leaves free (build.js UPPER_CHAT_Y)
  const upperChat = [0, chatTop - 3 * GLYPH[1], chatRight(w), chatTop];
  return { w, h, refs, parts, upperChat };
}
// Continuum, as measured at 1888x1016 (hud.rs the_lvz_anchors_match_continuum_at_1888x1016): the player list's
// corner at (109, 29), the chat's top at 992 and the clock line "4:53pm  A1"; its specials count tab reaches 37
// (hud.rs screen_refs: "icon (26) plus the count tab beside it").
const continuum = () => hud(1888, 1016, { statbox: [109, 29], chatTop: 992, radarLine: "4:53pm  A1", countTabRight: 37 });
const LAYOUTS = [["Dare 1024x768", () => hud(1024, 768)], ["Dare 1920x1080", () => hud(1920, 1080)], ["Continuum 1888x1016", continuum]];

const rect = async (lvz, o, layout) => {
  const im = await imageOf(lvz, o);
  const x = layout.refs[o.xRef][0] + o.x, y = layout.refs[o.yRef][1] + o.y;
  return [x, y, x + im.width / (lvz.images[o.image].cols || 1), y + im.height / (lvz.images[o.image].rows || 1)];
};
const onScreen = (r, L) => [Math.max(0, r[0]), Math.max(0, r[1]), Math.min(L.w, r[2]), Math.min(L.h, r[3])];

test("every script line has an object 5000+index and an image", async () => {
  const lvz = await model();
  assert.ok(lines.length > 20);
  for (const l of lines) {
    const objs = byId(lvz, 5000 + l.index);
    assert.equal(objs.length, 1, `line ${l.index}`);
    const o = objs[0];
    assert.equal(o.map, false);
    const im = await imageOf(lvz, o);
    assert.equal(im.width, Build.TEXT_W);
    // popup prompts are just the two rows; box lines have the step's row above them
    assert.equal(im.height, ["skip_popup", "try_tutorial"].includes(l.id) ? Build.TEXT_H : Build.LINE_H, `line ${l.index} height`);
    assert.ok(im.rgba.some((v, i) => i % 4 === 3 && v), `line ${l.index} has visible text`);
  }
  assert.equal(byId(lvz, 5000 + lines.length).length, 0);
});

test("every line wraps into two lines of the bubble at most", () => {
  for (const l of lines) {
    const rows = Build.layoutLine(l.text, script.continuumKeys);
    assert.ok(rows.length >= 1 && rows.length <= 2, `${l.text} -> ${JSON.stringify(rows)}`);
    for (const r of rows) assert.ok(r.length * Font.W <= Build.TEXT_W, r);
  }
});

test("no HUD covers: nothing in 4000-4099 (they hid the stars and made the start choppy)", async () => {
  const lvz = await model();
  assert.deepEqual(lvz.objects.filter((o) => o.id >= 4000 && o.id < 4100).map((o) => o.id), []);
  assert.ok(!lvz.images.some((im) => im.file.startsWith("cover_")), "no cover images");
});

test("the HUD model is hud.rs's: it gives the anchors measured against Continuum", () => {
  // hud.rs the_lvz_anchors_match_continuum_at_1888x1016, with the same inputs
  const L = hud(1888, 1016, { statbox: [109, 29], chatTop: 992, radarLine: "4:53pm  A1" });
  assert.equal(radarDim(1888), 312);
  assert.deepEqual(L.refs, [[0, 0], [944, 508], [1888, 1016], [109, 29], [26, 460], [26, 635], [944, 28], [0, 992],
    [1570, 698], [1802, 682], [1862, 460], [1862, 610]]);
});

test("mentor objects are server-controlled and start off", async () => {
  const lvz = await model();
  const ids = [4100, 4101, 4102, 4110, 4111, 4200, ...lines.map((l) => 5000 + l.index)];
  for (const id of ids) {
    const objs = byId(lvz, id);
    assert.equal(objs.length, 1, `object ${id}`);
    assert.equal(objs[0].mode, SC, `object ${id} mode`);
    assert.equal(objs[0].time, 0, `object ${id} stays until turned off`);
  }
  assert.ok(lvz.objects.every((o) => o.mode === SC), "every object is server-controlled");
  assert.ok(lvz.objects.every((o) => !Lvz.isReserved(o.id)), "no game-mode ids");
  // the box: bottom-left, pinned to the chat anchor, above the chat lines
  const box = byId(lvz, 4100)[0];
  assert.deepEqual([box.xRef, box.yRef], [7, 7]);
  assert.ok(box.y < 0);
  for (const id of [4101, 4102, ...lines.filter((l) => !l.id || l.id === "arena_pointer").map((l) => 5000 + l.index)]) {
    const o = byId(lvz, id)[0];
    assert.deepEqual([o.xRef, o.yRef, o.layer], [7, 7, TOPMOST], `object ${id}`);
    const [r, b] = [await rect(lvz, o, hud(1024, 768)), await rect(lvz, box, hud(1024, 768))];
    assert.ok(r[0] >= b[0] && r[1] >= b[1] && r[2] <= b[2] && r[3] <= b[3], `object ${id} inside the box`);
  }
  // the box covers nothing meant to be seen: not the radar, items, chat (nor the band above it) or ship
  for (const [name, layoutOf] of LAYOUTS) {
    const L = layoutOf(), b = await rect(lvz, box, L);
    for (const part of ["radar", "items", "weapons", "chat", "statbox", "energy"]) assert.ok(!overlaps(b, L.parts[part]), `${name}: box ${b} over the ${part}`);
    assert.ok(!overlaps(b, L.upperChat), `${name}: box over the room above the chat lines`);
    assert.ok(b[0] >= 0 && b[1] > L.refs[1][1] + 40, `${name}: box ${b} clear of the ship`);
  }
  // popup prompts sit inside their popups
  for (const [pid, popup] of [["skip_popup", 4110], ["try_tutorial", 4111]]) {
    const l = lines.find((x) => x.id === pid);
    const [r, p] = [await rect(lvz, byId(lvz, 5000 + l.index)[0], hud(1024, 768)), await rect(lvz, byId(lvz, popup)[0], hud(1024, 768))];
    assert.ok(r[0] >= p[0] && r[1] >= p[1] && r[2] <= p[2] && r[3] <= p[3], `${pid} inside popup ${popup}`);
  }
  // portrait frames: same spot, different pictures
  const [a, b] = [byId(lvz, 4101)[0], byId(lvz, 4102)[0]];
  assert.deepEqual([a.x, a.y], [b.x, b.y]);
  assert.notDeepEqual((await imageOf(lvz, a)).rgba, (await imageOf(lvz, b)).rgba);
  // the beacon is a map object on the beacon spot
  const beacon = byId(lvz, 4200)[0];
  assert.equal(beacon.map, true);
  const size = (await imageOf(lvz, beacon)).height; // square frames side by side
  const spot = TrainingMap.SPOTS.beacon;
  assert.equal(beacon.x + size / 2, spot.x * 16 + 8);
  assert.equal(beacon.y + size / 2, spot.y * 16 + 8);
});

test("placeholders are filled with Continuum keys", () => {
  const shoot = lines.find((l) => l.text.includes("{gun}"));
  const rows = Build.layoutLine(shoot.text, script.continuumKeys).join(" ");
  assert.match(rows, /Ctrl/);
  assert.doesNotMatch(rows, /[{}]/);
  assert.equal(Build.forContinuum("{gun} and {nope}", { gun: "Ctrl" }), "Ctrl and {nope}");
  assert.match(Build.layoutLine("Now {repel}: go", script.continuumKeys).join(" "), /Shift\+Ctrl/);
});

test("the font draws every printable ASCII character, each one different", () => {
  const seen = new Set();
  for (let c = 33; c <= 126; c++) {
    const bits = Font.glyph(String.fromCharCode(c));
    assert.equal(bits.length, Font.W * Font.H);
    assert.ok(bits.some(Boolean), `char ${c} draws something`);
    const key = bits.join("");
    assert.ok(!seen.has(key), `char ${String.fromCharCode(c)} is unique`);
    seen.add(key);
  }
  assert.ok(Font.glyph(" ").every((v) => !v));
  assert.deepEqual(Font.wrap("aaa bbb ccc", 7), ["aaa bbb", "ccc"]);
  assert.deepEqual(Font.wrap("abcdefghij", 4), ["abcd", "efgh", "ij"]);
});

test("output round-trips through lvz.js and matches the checked-in file", async () => {
  const lvz = await model();
  const back = await Lvz.read(await Lvz.write(lvz));
  assert.deepEqual(back.warnings, []);
  assert.equal(back.objects.length, lvz.objects.length);
  assert.ok(back.images.length <= 256);
  const shape = async (m) => ({
    objects: m.objects.map(({ map, id, x, y, xRef, yRef, image, layer, mode, time }) => ({ map, id, x, y, xRef, yRef, image, layer, mode, time })),
    images: m.images.map(({ file, cols, rows, time }) => ({ file, cols, rows, time })),
    files: await Promise.all(m.files.map(async (f) => [f.name, Buffer.from(await Lvz.fileData(f)).toString("base64")])),
  });
  const want = await shape(lvz);
  assert.deepEqual(await shape(back), want);
  const disk = await Lvz.read(new Uint8Array(fs.readFileSync(path.join(ARENA, "tutorial.lvz"))));
  assert.deepEqual(await shape(disk), want, "deploy/arenas/#training/tutorial.lvz is stale: run node tools/tutorial-lvz/build.js");
});

test("the portrait is the browser's SVG, two frames that differ only in the eye glow", async () => {
  const lvz = await model();
  const svg = fs.readFileSync(path.join(ROOT, "site/tutorial-vex.svg"), "utf8");
  const shapes = Portrait.parseSvg(svg);
  assert.ok(shapes.length > 20);
  assert.equal(shapes.filter((x) => x.glow).length, 2, "two eye glows");
  // every shape is one portrait.js draws: a polygon with a fill, or a line with a stroke
  assert.equal((svg.match(/<(polygon|polyline|line)\b/g) || []).length, shapes.length);
  for (const x of shapes) assert.ok(x.kind === "fill" ? x.fill : x.stroke, JSON.stringify(x));
  const [bright, dim] = await Promise.all([4101, 4102].map((id) => imageOf(lvz, byId(lvz, id)[0])));
  assert.deepEqual([bright.width, bright.height], [Portrait.SIZE, Portrait.SIZE]);
  const red = (im, i) => im.rgba[i] - im.rgba[i + 1];
  let differ = 0;
  for (let i = 0; i < bright.rgba.length; i += 4) {
    if (bright.rgba[i] === dim.rgba[i] && bright.rgba[i + 1] === dim.rgba[i + 1] && bright.rgba[i + 2] === dim.rgba[i + 2]) continue;
    differ++;
    const [x, y] = [(i / 4) % Portrait.SIZE, Math.floor(i / 4 / Portrait.SIZE)];
    assert.ok(x >= 33 && x <= 63 && y >= 38 && y <= 48, `frames differ outside the eyes at ${x},${y}`);
    assert.ok(red(bright, i) > red(dim, i), `the bright frame is redder at ${x},${y}`);
  }
  assert.ok(differ > 20, `${differ} eye pixels change`);
});

test("the box, popups, portrait and lines use only colours Continuum shows (black is see-through)", async () => {
  const lvz = await model();
  const black565 = (im, i) => (im.rgba[i] >> 3) + (im.rgba[i + 1] >> 2) + (im.rgba[i + 2] >> 3) === 0;
  for (const id of [4100, 4101, 4102, 4110]) {
    const im = await imageOf(lvz, byId(lvz, id)[0]);
    for (let y = 0; y < im.height; y++) for (let x = 0; x < im.width; x++) {
      // only the corners the hard shadow leaves empty (top-right and bottom-left) are see-through
      const corner = id !== 4101 && id !== 4102 && ((x >= im.width - 4 && y < 4) || (x < 4 && y >= im.height - 4));
      const i = (y * im.width + x) * 4;
      if (corner) assert.equal(im.rgba[i + 3], 0, `object ${id} corner ${x},${y}`);
      else assert.ok(im.rgba[i + 3] === 255 && !black565(im, i), `object ${id} pixel ${x},${y} would show through`);
    }
  }
  // the box: the amber border and its shadow, as in the browser
  const box = await imageOf(lvz, byId(lvz, 4100)[0]);
  const at = (x, y) => [...box.rgba.subarray((y * box.width + x) * 4, (y * box.width + x) * 4 + 3)];
  assert.deepEqual(at(1, 1), Build.COL.edge);
  assert.deepEqual(at(box.width - 2, box.height - 2), Build.COL.shadow);
});

test("keys sit on amber keycaps in the Continuum lines", async () => {
  const lvz = await model();
  assert.deepEqual(Build.keySpans("Press {gun} now", { gun: "Ctrl" }), [{ row: 0, from: 6, to: 10 }]);
  assert.deepEqual(Build.keySpans("{nope} and plain", { gun: "Ctrl" }), []);
  // a key keeps its place through the wrap
  const long = `${"x".repeat(40)} then {repel}!`;
  assert.deepEqual(Build.layoutLine(long, script.continuumKeys), ["x".repeat(40) + " then", "Shift+Ctrl!"]);
  assert.deepEqual(Build.keySpans(long, script.continuumKeys), [{ row: 1, from: 0, to: 10 }]);
  // in the built image: the keycap's amber behind the key, dark keycap text on it
  const l = lines.find((x) => x.text.startsWith("{repel}"));
  const im = await imageOf(lvz, byId(lvz, 5000 + l.index)[0]);
  const top = Build.LINE_H - Build.TEXT_H; // the first row, below the step's row
  const colours = new Set();
  for (let y = top; y < top + Font.H; y++) for (let x = 0; x < 10 * Font.W; x++) colours.add(im.rgba.subarray((y * im.width + x) * 4, (y * im.width + x) * 4 + 3).join());
  assert.ok(colours.has(Build.COL.keycap.join()) && colours.has(Build.COL.keycapText.join()), [...colours].join(" "));
  // ...and the step it is said in, at the right of the row above
  assert.ok(im.rgba.subarray(0, im.width * 4 * Font.H).some((v, i) => i % 4 === 3 && v), "step number drawn");
});

test("the map has the training features and matches the checked-in .lvl", () => {
  global.window ??= globalThis;
  require(path.join(ROOT, "src/Dare.Arenas/Web/wwwroot/lvl.js"));
  const grid = TrainingMap.build();
  const disk = window.Lvl.parse(new Uint8Array(fs.readFileSync(path.join(ARENA, "training.lvl")))).grid;
  assert.deepEqual(disk, grid, "training.lvl is stale: run node tools/tutorial-lvz/build.js");
  const at = (x, y) => grid[y * 1024 + x];
  const { lo, hi } = TrainingMap.BOUNDS;
  assert.ok(hi - lo >= 180 && hi - lo <= 220);
  for (let i = lo; i <= hi; i++) for (const [x, y] of [[i, lo], [i, hi], [lo, i], [hi, i]]) assert.ok(at(x, y) >= 1 && at(x, y) <= 161, `border ${x},${y}`);
  let tiles = 0;
  grid.forEach((t, i) => { if (t) { tiles++; const x = i % 1024, y = (i / 1024) | 0; assert.ok(x >= lo && x <= hi && y >= lo && y <= hi, `tile outside ${x},${y}`); } });
  assert.ok(tiles > 0);
  const S = TrainingMap.SPOTS;
  const open = (p, r) => { for (let y = p.y - r; y <= p.y + r; y++) for (let x = p.x - r; x <= p.x + r; x++) if (at(x, y) && at(x, y) !== 171) return false; return true; };
  for (const k of ["start", "beacon", "target", "flag", "ball", "green", "door", "home"]) assert.ok(open(S[k], 3), `${k} is in open space`);
  assert.equal(at(S.safe.x, S.safe.y), 171);
  assert.ok(grid.some((t) => t === 172), "a goal");
  assert.ok(!grid.some((t) => t === 170), "the flag is a carried flag (Flag:SpawnX/Y), not a turf tile");
  // the enemy base: a walled room about 50x36 round the flag, its one door facing the start
  const B = S.base.room;
  assert.ok(B.x1 - B.x0 + 1 >= 46 && B.x1 - B.x0 + 1 <= 54 && B.y1 - B.y0 + 1 >= 32 && B.y1 - B.y0 + 1 <= 40, `base ${JSON.stringify(B)}`);
  assert.ok(S.flag.x > B.x0 && S.flag.x < B.x1 && S.flag.y > B.y0 && S.flag.y < B.y1, "the flag is in the base");
  const ring = [];
  for (let x = B.x0; x <= B.x1; x++) ring.push([x, B.y0], [x, B.y1]);
  for (let y = B.y0 + 1; y < B.y1; y++) ring.push([B.x0, y], [B.x1, y]);
  const gaps = ring.filter(([x, y]) => !at(x, y));
  assert.ok(gaps.length >= 5 && gaps.length <= 9, `door ${gaps.length} tiles`);
  assert.ok(gaps.every(([, y]) => y === B.y1), "the door is in the wall facing the start (south)");
  assert.ok(S.start.y > B.y1 && Math.abs(S.start.x - (B.x0 + B.x1) / 2) < 25, "the start is south of the base");
  // the beacon is in open space between the start and the base door
  assert.ok(S.beacon.y < S.start.y && S.beacon.y > B.y1 + 20, "beacon between start and base");
  assert.ok(S.beacon.x < B.x1 && S.beacon.x > B.x0, "beacon on the way to the door");
});

test("the map's walls use the standard tile layout, on the standard tileset in the .lvl", () => {
  global.window ??= globalThis;
  require(path.join(ROOT, "src/Dare.Arenas/Web/wwwroot/lvl.js"));
  require(path.join(ROOT, "src/Dare.Arenas/Web/wwwroot/autotile.js"));
  const www = path.join(ROOT, "src/Dare.Arenas/Web/wwwroot");
  const disk = window.Lvl.parse(new Uint8Array(fs.readFileSync(path.join(ARENA, "training.lvl"))));
  // the layout's tile numbers are slots in the standard tileset: without it Continuum's default tiles don't join
  assert.deepEqual(Buffer.from(disk.prefix), fs.readFileSync(path.join(www, "standard-tiles.bmp")), "training.lvl carries standard-tiles.bmp");
  const layout = window.Autotile.fromSpec(JSON.parse(fs.readFileSync(path.join(www, "tile-layout.json"), "utf8"))).layouts[0];
  const grid = disk.grid;
  let walls = 0;
  for (let i = 0; i < grid.length; i++) {
    if (!window.Autotile.isPlainWall(grid[i])) continue;
    walls++;
    const x = i % 1024, y = (i - x) / 1024;
    assert.equal(grid[i], window.Autotile.resolve(layout, window.Autotile.roleAt(grid, x, y), x, y), `wall ${x},${y} is its role's piece`);
  }
  assert.ok(walls > 1000, `${walls} walls`);
});

test("script coordinates and arena.conf point at the map's spots", () => {
  const S = TrainingMap.SPOTS;
  const grid = TrainingMap.build();
  const isOpen = (x, y) => grid[y * 1024 + x] === 0 || grid[y * 1024 + x] === 171;
  const tile = (what, v) => {
    const m = /^(\d+) (\d+)$/.exec(v);
    assert.ok(m, `${what} "${v}" is "x y"`);
    return [+m[1], +m[2]];
  };
  // every named spot in the script is the map's spot of that name, on an open tile
  assert.ok(Object.keys(script.spots).length >= 6 && Object.keys(script.spots).length <= 10, "at most 10 spots (map markers 4210-4219)");
  for (const [name, v] of Object.entries(script.spots)) {
    const [x, y] = tile(`spot ${name}`, v);
    assert.ok(S[name], `spot ${name} is in map.js SPOTS`);
    assert.deepEqual([x, y], [S[name].x, S[name].y], `spot ${name}`);
    assert.ok(isOpen(x, y), `spot ${name} ${x} ${y} is open`);
  }
  for (const s of script.steps) {
    if (s.waypoint !== undefined) assert.ok(script.spots[s.waypoint], `${s.id}: waypoint ${s.waypoint} is a spot`);
    if (s.check.spot !== undefined) assert.ok(script.spots[s.check.spot], `${s.id}: check spot ${s.check.spot} is a spot`);
  }
  assert.equal(script.steps.find((s) => s.id === "fly").check.spot, "beacon");
  // the mission's reach: anyone through the door is in it
  const mission = script.steps.find((s) => s.id === "mission");
  assert.equal(mission.check.spot, "base");
  const B = S.base.room;
  assert.ok(B.y1 - S.base.y <= mission.check.radius, "the door row is within the base check");
  // a skipped mission puts the player at the base door, inside the base check
  const [dx, dy] = tile("mission warpOnSkip", mission.warpOnSkip);
  assert.deepEqual([dx, dy], [S.door.x, S.door.y]);
  assert.ok(Math.hypot(dx - S.base.x, dy - S.base.y) <= mission.check.radius, "the door is in the base check");
  // the door the zone bricks shut during the fight: script.json's doorWall is map.js's, it is the whole gap in the
  // south wall (both wall rows; wall on either side), and the player's stop spot (the door spot) is inside, clear of it
  const D = S.doorWall;
  assert.deepEqual([tile("doorWall from", script.doorWall.from), tile("doorWall to", script.doorWall.to)], [[D.x0, D.y0], [D.x1, D.y1]]);
  assert.deepEqual([D.y0, D.y1], [B.y1 - 1, B.y1], "the door wall covers both rows of the south wall");
  for (let y = D.y0; y <= D.y1; y++) {
    for (let x = D.x0; x <= D.x1; x++) assert.ok(isOpen(x, y), `door tile ${x} ${y} is open`);
    assert.ok(!isOpen(D.x0 - 1, y) && !isOpen(D.x1 + 1, y), `wall either side of the door on row ${y}`);
  }
  assert.ok(S.door.y < D.y0 && S.door.x >= D.x0 && S.door.x <= D.x1, "the door spot is just inside the bricks");
  // the shooting bots: points and warps near the beacon in open space, where the brains (no pathfinding) reach the player
  for (const s of script.steps) for (const c of [...(s.cast || []), ...(s.leanCast || [])]) {
    for (const m of c.script.matchAll(/^point (\d+) (\d+)$/gm))
      assert.ok(Math.hypot(+m[1] - S.beacon.x, +m[2] - S.beacon.y) < 15, `${s.id}: point ${m[1]} ${m[2]} near the beacon`);
  }
  const spots = [];
  for (const s of script.steps) {
    if (s.warpPlayer !== undefined) spots.push([s.id, "warpPlayer", s.warpPlayer]);
    if (s.warpOnSkip !== undefined) spots.push([s.id, "warpOnSkip", s.warpOnSkip]);
    for (const c of [...(s.cast || []), ...(s.leanCast || [])]) if (c.at !== undefined) spots.push([s.id, c.role, c.at]);
  }
  assert.ok(spots.length >= 14, `${spots.length} warp spots`);
  for (const [id, what, v] of spots) {
    const [x, y] = tile(`${id}: ${what}`, v);
    for (let ddy = -1; ddy <= 1; ddy++) for (let ddx = -1; ddx <= 1; ddx++)
      assert.equal(grid[(y + ddy) * 1024 + x + ddx], 0, `${id}: ${what} ${x} ${y} is open`);
    if (what === "swarm") {
      // round the flag, inside the base, clear of the door the player comes in by
      assert.ok(x > B.x0 + 1 && x < B.x1 - 1 && y > B.y0 + 1 && y < B.y1 - 1, `${id}: swarm ${x} ${y} is inside the base`);
      assert.ok(Math.hypot(x - S.flag.x, y - S.flag.y) <= 14, `${id}: swarm ${x} ${y} is round the flag`);
      assert.ok(Math.hypot(x - S.door.x, y - S.door.y) >= 8, `${id}: swarm ${x} ${y} isn't on top of the door`);
    } else if (what === "target" || what === "warpPlayer") {
      assert.ok(Math.hypot(x - S.beacon.x, y - S.beacon.y) < 15, `${id}: ${what} ${x} ${y} near the beacon`);
    }
  }
  // the bots the pilot shoots fly Javelins, the ship arena.conf makes weak
  for (const s of script.steps) for (const c of [...(s.cast || []), ...(s.leanCast || [])])
    if (c.role !== "teammate") assert.match(c.script, /^ship 2$/m, `${s.id}: ${c.role} flies a Javelin`);
  const conf = fs.readFileSync(path.join(ARENA, "arena.conf"), "utf8");
  const get = (sec, key) => {
    let cur = "";
    for (const raw of conf.split(/\r?\n/)) {
      const line = raw.replace(/;.*$/, "").trim();
      const m = /^\[\s*(.+?)\s*\]$/.exec(line);
      if (m) cur = m[1].toLowerCase();
      else if (cur === sec.toLowerCase()) { const kv = /^([^=]+?)\s*=\s*(.*)$/.exec(line); if (kv && kv[1].toLowerCase() === key.toLowerCase()) return kv[2]; }
    }
    return undefined;
  };
  assert.match(conf, /^#include conf\/svs\/svs\.conf$/m);
  assert.equal(get("General", "Map"), "training.lvl");
  assert.equal(get("General", "LevelFiles"), "tutorial.lvz");
  assert.deepEqual([+get("Spawn", "Team0-X"), +get("Spawn", "Team0-Y")], [S.start.x, S.start.y]);
  assert.deepEqual([+get("Flag", "SpawnX"), +get("Flag", "SpawnY")], [S.flag.x, S.flag.y]);
  assert.deepEqual([+get("Soccer", "SpawnX"), +get("Soccer", "SpawnY")], [S.ball.x, S.ball.y]);
  assert.equal(+get("Flag", "FlagCount"), 1);
  assert.equal(+get("Soccer", "BallCount"), 1);
  // Team1 (the bots) spawn in the base
  const t1 = [+get("Spawn", "Team1-X"), +get("Spawn", "Team1-Y")], r1 = +get("Spawn", "Team1-Radius");
  assert.ok(t1[0] - r1 > B.x0 && t1[0] + r1 < B.x1 && t1[1] - r1 > B.y0 && t1[1] + r1 < B.y1, "Team1 spawns inside the base");
  assert.ok(S.flag.x > B.x0 && S.flag.x < B.x1 && S.flag.y > B.y0 && S.flag.y < B.y1 && +get("Flag", "SpawnRadius") <= 2, "the flag spawns in the base");
  // the fight (energy per 10 s for recharge, fire delays in 1/100 s, damage = level + upgrade x (gun level - 1)):
  // the Warbird starts weak, with level 1 guns and bombs and no items
  const W = (k) => +get("Warbird", k), J = (k) => +get("Javelin", k);
  assert.equal(W("InitialGuns"), 1);
  assert.equal(W("InitialBombs"), 1);
  for (const item of ["Repel", "Burst", "Brick", "Rocket", "Thor", "Decoy", "Portal"]) assert.ok(get("Warbird", `Initial${item}`) === undefined || W(`Initial${item}`) === 0, item);
  assert.ok(W("InitialEnergy") >= 1100 && W("InitialEnergy") <= 1300, "about 1200 energy");
  assert.ok(W("InitialRecharge") >= 80 && W("InitialRecharge") <= 140, "recharge a quarter to a third of the standard 400");
  // no spawn prizes: svs's InitialBounty 70 maxed the Warbird (and fed the Javelins) before the fight
  assert.equal(W("InitialBounty"), 0, "the Warbird spawns with no random prizes");
  assert.equal(J("InitialBounty"), 0, "the Javelins spawn with no random prizes");
  // firing nonstop empties a full bar in about 5 s
  const drain = (100 / W("BulletFireDelay")) * W("BulletFireEnergy") - W("InitialRecharge") / 10;
  const empty = W("InitialEnergy") / drain;
  assert.ok(empty >= 4 && empty <= 6, `nonstop fire empties the bar in ${empty.toFixed(1)} s`);
  // five Javelins firing nonstop at the stopped Warbird take it from full to red (30%) in 6-8 s; the hit rate was
  // measured on a local zone (about 0.54 of their shots land once they are round it)
  for (const HIT of [0.54]) {
    const swarmDps = 5 * (100 / J("BulletFireDelay")) * HIT * +get("Bullet", "BulletDamageLevel") - W("InitialRecharge") / 10;
    const red = (W("InitialEnergy") * 0.7) / swarmDps;
    assert.ok(red >= 6 && red <= 8, `the swarm (${HIT} hitting) takes the Warbird to red in ${red.toFixed(1)} s`);
  }
  assert.ok(J("InitialGuns") === 1 && J("MaxGuns") === 1, "the swarm's guns stay level 1");
  assert.ok(J("MaximumEnergy") <= 4 * +get("Bullet", "BulletDamageLevel") && J("MaximumEnergy") > 3 * +get("Bullet", "BulletDamageLevel"), "a Javelin goes down in four level 1 hits");
  // a Javelin can keep firing on its own recharge
  assert.ok(J("InitialRecharge") / 10 >= (100 / J("BulletFireDelay")) * J("BulletFireEnergy"), "the swarm never runs dry");
  // greens: gun, bomb, thrust, speed, energy and recharge, each a big step
  const PW = (k) => +(get("PrizeWeight", k) ?? 0);
  const favoured = ["Gun", "Bomb", "Thruster", "TopSpeed", "Energy", "QuickCharge"];
  const others = ["Rotation", "Stealth", "Cloak", "XRadar", "Warp", "BouncingBullets", "Recharge", "Glue", "MultiFire", "Proximity",
    "AllWeapons", "Shields", "Shrapnel", "AntiWarp", "Repel", "Burst", "Decoy", "Thor", "MultiPrize", "Brick", "Rocket", "Portal"];
  for (const k of others) assert.ok(get("PrizeWeight", k) !== undefined, `PrizeWeight:${k} set here, not left to svs`);
  const minFav = Math.min(...favoured.map(PW)), maxOther = Math.max(...others.map(PW));
  assert.ok(minFav >= 2 * maxOther && minFav > 0, `favoured ${minFav} vs others ${maxOther}`);
  for (const k of ["Warp", "Portal", "Glue", "MultiPrize"]) assert.equal(PW(k), 0, k);
  assert.ok(W("UpgradeEnergy") >= 0.15 * W("InitialEnergy") && W("MaximumEnergy") > W("InitialEnergy"), "energy greens");
  assert.ok(W("UpgradeRecharge") >= 0.5 * W("InitialRecharge") && W("MaximumRecharge") > W("InitialRecharge"), "recharge greens");
  assert.ok(W("UpgradeThrust") >= 0.2 * W("InitialThrust") && W("MaximumThrust") > W("InitialThrust"), "thrust greens");
  assert.ok(W("UpgradeSpeed") >= 0.2 * W("InitialSpeed") && W("MaximumSpeed") > W("InitialSpeed"), "speed greens");
  assert.ok(W("MaxGuns") >= 2 && W("MaxBombs") >= 2 && +get("Bullet", "BulletDamageUpgrade") >= +get("Bullet", "BulletDamageLevel"), "gun and bomb greens");
  // the shutdown is short and renewed by the zone, so the engines come back by themselves (ShutdownRenew 2 s)
  assert.ok(+get("Prize", "EngineShutdownTime") > 200 && +get("Prize", "EngineShutdownTime") <= 300, "a timed shutdown of at most 3 s, longer than the 2 s renewal");
  // the fight's Shields and Super run out soon after it (they can't be taken back): ticks, Super random up to SuperTime
  assert.ok(W("ShieldsTime") >= 3000 && W("ShieldsTime") <= 6000, "Shields last 30-60 s");
  assert.ok(W("SuperTime") >= 3000 && W("SuperTime") <= 6000, "Super lasts at most 30-60 s");
  // a carried flag never drops by itself (0 = never): the flag step wants it brought home
  assert.equal(+get("Flag", "FlagDropDelay"), 0);
  // greens appear around the map centre (Prize:MinimumVirtual tiles): that is the green field
  assert.ok(Math.hypot(S.green.x - 512, S.green.y - 512) <= 2 && +get("Prize", "MinimumVirtual") <= S.greenRadius);
  assert.ok(+get("Team", "MaxFrequency") < +get("Team", "PrivFreqStart"), "no private freqs");
  assert.equal(+get("Kill", "FixedKillReward"), 0);
});

// ---- Draft 3 guidance: objectives, waypoint arrows and markers, HUD pointers, the countdown ------------------
// The ids the zone toggles (src/Dare.Arenas.Core/TutorialHint.cs TutorialLvz), pinned here as TutorialLvzTests pins them
const OBJECTIVE_INDEX = { turn: 0, fly: 1, shoot: 2, bomb: 3, mission: 4, ambush: 5, repel: 6, shootswarm: 7, super: 8, flag: 9,
  green: 10, safezone: 11, chat: 12, ship: 13, ball: 14, end: 15 };
const MARKER_OF = { beacon: 4210, target: 4211, base: 4212, flag: 4213, safe: 4214, ball: 4215, home: 4216 };
const POINTER_OF = { radar: 4320, energy: 4321, statbox: 4322, items: 4323, chat: 4324 }; // 4320 + HudPart
// TutorialLvz.ObjectiveIndex: the number of earlier steps that have an objective
const objectiveIndex = (i) => (script.steps[i].objective == null ? null : script.steps.slice(0, i).filter((s) => s.objective != null).length);
const objectiveSteps = script.steps.map((s, i) => [s, objectiveIndex(i)]).filter(([, k]) => k !== null);
const inside = (a, b) => a[0] >= b[0] && a[1] >= b[1] && a[2] <= b[2] && a[3] <= b[3];
const centreOf = (r) => [(r[0] + r[2]) / 2, (r[1] + r[3]) / 2];
const DIRS = [[0, -1], [1, -1], [1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1]]; // N NE E SE S SW W NW, y down

test("the id mapping matches the zone's TutorialLvz for the shipped script", () => {
  for (const [id, k] of Object.entries(OBJECTIVE_INDEX)) assert.equal(objectiveIndex(script.steps.findIndex((s) => s.id === id)), k, id);
  assert.equal(objectiveSteps.length, Object.keys(OBJECTIVE_INDEX).length);
  assert.deepEqual(Build.objectives(script).map((o) => [o.id, o.text]), objectiveSteps.map(([s, k]) => [6000 + k, s.objective]));
  assert.deepEqual(Object.fromEntries(Build.markers(script).map((m) => [m.spot, m.id])), MARKER_OF);
  assert.deepEqual(Object.keys(MARKER_OF), Object.keys(script.spots), "marker = 4210 + the spot's place in script.json's spots");
  assert.ok(lines.length < 1000, "lines 5000+index stay below the objectives at 6000");
});

test("every new id range has its objects, server-controlled, starting off, and nothing past them", async () => {
  const lvz = await model();
  const ranges = [
    ["arrows", 4300, 16], ["markers", 4210, Object.keys(script.spots).length], ["pointers", 4320, 5],
    ["objectives", 6000, objectiveSteps.length], ["countdown digits", 4400, 11],
  ];
  for (const [what, from, n] of ranges) {
    for (let id = from; id < from + n; id++) {
      const objs = byId(lvz, id);
      assert.equal(objs.length, 1, `${what}: object ${id}`);
      assert.equal(objs[0].mode, SC, `${what}: ${id} mode`);
      assert.equal(objs[0].time, 0, `${what}: ${id} stays until turned off`);
      assert.ok(!Lvz.isReserved(id) && (id < 2000 || id > 2999), `${what}: ${id} outside 2000-2999`);
      const im = await imageOf(lvz, objs[0]);
      assert.ok(im.rgba.some((v, i) => i % 4 === 3 && v), `${what}: ${id} has something to see`);
    }
    assert.equal(byId(lvz, from + n).length, 0, `${what}: nothing at ${from + n}`);
  }
  for (const id of [...Object.values(POINTER_OF), 4300, 4400, 6000]) assert.equal(byId(lvz, id)[0].map, false, `${id} is a screen object`);
});

test("objective strips: OBJECTIVE plus the text with Continuum keys, dim, on top of the mentor box as one unit", async () => {
  const lvz = await model();
  const keys = script.continuumKeys;
  assert.equal(Build.objectiveText("Shoot down the target: {gun}", keys), "Shoot down the target: Ctrl");
  assert.equal(Build.objectiveText("Push them back: {repel}", keys), "Push them back: Shift+Ctrl");
  assert.equal(Build.objectiveText("{nope} stays", keys), "{nope} stays");
  const box = byId(lvz, 4100)[0];
  for (const [s, k] of objectiveSteps) {
    const o = byId(lvz, 6000 + k)[0];
    assert.equal(o.layer, TOPMOST, `${s.id} layer`);
    assert.deepEqual([o.xRef, o.yRef, o.x], [box.xRef, box.yRef, box.x], `${s.id}: anchored with the mentor box, same left edge`);
    const im = await imageOf(lvz, o);
    assert.deepEqual([im.width, im.height], [Build.BOX_W, Build.OBJ_H], `${s.id}: the box's width, one row high`);
    assert.ok(Build.OBJ_H <= 20, "smaller than the box: one row");
    assert.deepEqual(im.rgba, Lvz.decodeBmp(Build.bmp(Build.objectiveImage(s.objective, keys))).rgba, `${s.id} image`);
    const text = Build.objectiveText(s.objective, keys);
    assert.doesNotMatch(text, /[{}]/, `${s.id}: ${text}`);
    // dim amber on the panel's dark, a 1px border; nothing in the box's bright amber
    const colours = new Set();
    for (let i = 0; i < im.rgba.length; i += 4) colours.add(im.rgba.subarray(i, i + 3).join());
    assert.ok(colours.has(Build.COL.dim.join()) && colours.has(Build.COL.panel.join()), `${s.id}: dim amber on dark`);
    assert.ok(!colours.has(Build.COL.edge.join()) && !colours.has(Build.COL.text.join()), `${s.id}: dimmer than the box`);
    const px = (x, y) => im.rgba.subarray((y * im.width + x) * 4, (y * im.width + x) * 4 + 3).join();
    assert.equal(px(0, 5), Build.COL.dim.join(), `${s.id}: border`);
    assert.notEqual(px(1, 5), Build.COL.dim.join(), `${s.id}: a 1px border`);
    assert.ok(im.rgba.every((v, i) => i % 4 !== 3 || v === 255), `${s.id}: opaque (no see-through black)`);
    // keys on keycaps, as in the lines
    assert.equal(colours.has(Build.COL.keycapText.join()), /\{\w+\}/.test(s.objective), `${s.id} keycaps`);
    for (const [name, layoutOf] of LAYOUTS) {
      const L = layoutOf(), r = await rect(lvz, o, L), b = await rect(lvz, box, L);
      assert.equal(r[0], b[0], `${name}: ${s.id} left edge`);
      assert.equal(r[3], b[1], `${name}: ${s.id} sits right on top of the box`);
      for (const part of Object.keys(L.parts)) assert.ok(!overlaps(r, L.parts[part]), `${name}: ${s.id} over the ${part}`);
      const [cx, cy] = L.refs[1];
      assert.ok(!overlaps(r, [cx - 40, cy - 40, cx + 40, cy + 40]), `${name}: ${s.id} near the ship`);
      for (const id of [4110, 4111]) assert.ok(!overlaps(r, await rect(lvz, byId(lvz, id)[0], L)), `${name}: ${s.id} over popup ${id}`);
      for (const p of Build.POINTERS) assert.ok(!overlaps(r, await rect(lvz, byId(lvz, p.id)[0], L)), `${name}: ${s.id} over pointer ${p.part}`);
    }
  }
  assert.equal(Build.OBJECTIVE_LABEL, "OBJECTIVE");
});

// The arrows' and pointers' amber family (tools/tutorial-lvz/arrows.js): body, light and shade, and the dark outline
const ARROW_COLOURS = () => { const A = require(path.join(ROOT, "tools/tutorial-lvz/arrows.js")).COL; return [A.body, A.light, A.shade, A.line].map((c) => c.join()); };

test("waypoint arrows: 16 pulsing amber arrowheads with a dark outline, on a wide ring round the ship (closer in below, over the mentor box)", async () => {
  const lvz = await model();
  const images = [];
  for (let d = 0; d < 16; d++) {
    const o = byId(lvz, 4300 + d)[0];
    assert.deepEqual([o.xRef, o.yRef, o.layer], [1, 1, TOPMOST], `arrow ${d}`);
    const sheet = await imageOf(lvz, o), meta = lvz.images[o.image];
    // a 2-frame pulse, side by side, cycling in under a second
    assert.deepEqual([meta.cols, meta.rows || 1], [2, 1], `arrow ${d} has two frames`);
    assert.ok(meta.time >= 30 && meta.time <= 100, `arrow ${d} pulses every ${meta.time / 100} s`);
    const fw = sheet.width / 2;
    const frame = (f) => {
      const rgba = new Uint8Array(fw * sheet.height * 4);
      for (let y = 0; y < sheet.height; y++) rgba.set(sheet.rgba.subarray((y * sheet.width + f * fw) * 4, (y * sheet.width + f * fw + fw) * 4), y * fw * 4);
      return { width: fw, height: sheet.height, rgba };
    };
    images.push(sheet.rgba.join());
    const [ux, uy] = Build.arrowDir(d);
    // the arrow's ink centre along its way, per frame: frame 1 is further out (the pulse pushes the way it points)
    const along = [];
    for (const f of [0, 1]) {
      const im = frame(f);
      const colours = new Set();
      for (let i = 0; i < im.rgba.length; i += 4) if (im.rgba[i + 3]) colours.add(im.rgba.subarray(i, i + 3).join());
      for (const c of [...ARROW_COLOURS(), Build.COL.red.join()]) assert.ok(colours.has(c), `arrow ${d} has ${c}: ${[...colours]}`);
      // it points its way: the ink reaches further out ahead than behind, and is narrow ahead and wide behind
      let ahead = 0, behind = 0, wideAhead = 0, wideBehind = 0, sum = 0, n = 0;
      const mid = (f ? 1 : -1) * Build.ARROW_PULSE / 2; // each frame's arrow sits this far out from the frame's middle
      for (let y = 0; y < im.height; y++) for (let x = 0; x < im.width; x++) {
        if (!im.rgba[(y * im.width + x) * 4 + 3]) continue;
        const px = x + 0.5 - im.width / 2, py = y + 0.5 - im.height / 2, u = px * ux + py * uy - mid, v = Math.abs(py * ux - px * uy);
        sum += px * ux + py * uy; n++;
        if (u > 0) { ahead = Math.max(ahead, u); if (u > 6) wideAhead = Math.max(wideAhead, v); } else { behind = Math.max(behind, -u); wideBehind = Math.max(wideBehind, v); }
      }
      assert.ok(wideAhead < wideBehind / 2, `arrow ${d} points its way (${ahead} ${behind} ${wideAhead} ${wideBehind})`);
      along.push(sum / n);
    }
    assert.ok(Math.abs(along[1] - along[0] - Build.ARROW_PULSE) < 1, `arrow ${d} pulses ${Build.ARROW_PULSE} px outward (${along})`);
    for (const [name, layoutOf] of LAYOUTS) {
      const L = layoutOf(), r = await rect(lvz, o, L), [cx, cy] = L.refs[1], [mx, my] = centreOf(r);
      const dist = Math.hypot(mx - cx, my - cy);
      assert.ok(Math.abs(dist - Build.arrowRadius(d)) <= 2, `${name}: arrow ${d} at ${dist.toFixed(1)} px`);
      assert.ok(dist >= (Math.abs(d - 8) <= 1 ? 60 : 85), `${name}: arrow ${d} well clear of the ship (${dist.toFixed(1)} px)`);
      assert.ok(!overlaps(r, [cx - 24, cy - 24, cx + 24, cy + 24]), `${name}: arrow ${d} over the ship (32 px, plus a margin)`);
      for (const id of [4100, 4110, 4111, 6000]) { const q = await rect(lvz, byId(lvz, id)[0], L); assert.ok(!overlaps(r, q), `${name}: arrow ${d} ${r} over ${id} ${q} (centre ${cx},${cy})`); }
      assert.ok(((mx - cx) * ux + (my - cy) * uy) / dist > 0.999, `${name}: arrow ${d} is in its direction`);
    }
  }
  assert.equal(new Set(images).size, 16, "sixteen different arrows");
  assert.ok(Build.ARROW_RADIUS >= 90 && Build.ARROW_RADIUS <= 100, "the ring is 90-100 px out");
});

test("waypoint markers: a reticle on the map at each spot, centred on its tile", async () => {
  const lvz = await model();
  for (const [name, id] of Object.entries(MARKER_OF)) {
    const o = byId(lvz, id)[0];
    assert.equal(o.map, true, `marker ${name} is a map object`);
    const im = await imageOf(lvz, o);
    const [tx, ty] = script.spots[name].split(" ").map(Number);
    assert.deepEqual([o.x + im.width / 2, o.y + im.height / 2], [tx * 16 + 8, ty * 16 + 8], `marker ${name}`);
    // a ring: ink round the edge, the space between ring and centre see-through
    const a = (x, y) => im.rgba[(y * im.width + x) * 4 + 3];
    const c = im.width / 2;
    assert.ok(a(c, c) === 255 && a(c + 6, c) === 0, `marker ${name}: a centre dot inside an empty ring`);
  }
});

test("HUD pointers sit next to their part and point at it, in the Dare client and Continuum", async () => {
  const lvz = await model();
  const box = byId(lvz, 4100)[0];
  for (const [what, id] of Object.entries(POINTER_OF)) {
    const o = byId(lvz, id)[0], dir = Build.POINTERS.find((p) => p.id === id).dir;
    assert.equal(o.layer, TOPMOST, `pointer ${what}`);
    const [ux, uy] = DIRS[dir].map((v) => v / Math.hypot(...DIRS[dir]));
    for (const [name, layoutOf] of LAYOUTS) {
      const L = layoutOf(), r = await rect(lvz, o, L), target = L.parts[what];
      assert.ok(inside(r, [0, 0, L.w, L.h]), `${name}: pointer ${what} ${r} on screen`);
      for (const [p, pr] of Object.entries(L.parts)) assert.ok(!overlaps(r, pr), `${name}: pointer ${what} over the ${p}`);
      assert.ok(!overlaps(r, await rect(lvz, box, L)), `${name}: pointer ${what} over the mentor box`);
      const [cx, cy] = L.refs[1];
      assert.ok(!overlaps(r, [cx - 40, cy - 40, cx + 40, cy + 40]), `${name}: pointer ${what} near the ship`);
      // a step its way from the pointer's middle reaches the part soon
      const [mx, my] = centreOf(r);
      let hit = null;
      for (let t = 0; t <= 72 && hit === null; t++) { const [x, y] = [mx + ux * t, my + uy * t]; if (x >= target[0] && x < target[2] && y >= target[1] && y < target[3]) hit = t; }
      assert.ok(hit !== null, `${name}: pointer ${what} at ${r} points at ${target}`);
    }
  }
  const colours = new Set(), im = await imageOf(lvz, byId(lvz, 4320)[0]);
  for (let i = 0; i < im.rgba.length; i += 4) if (im.rgba[i + 3]) colours.add(im.rgba.subarray(i, i + 3).join());
  for (const c of ARROW_COLOURS()) assert.ok(colours.has(c), `pointer has ${c}: ${[...colours]}`);
});

test("countdown digits 0-10: large amber numbers centred under the energy bar", async () => {
  const lvz = await model();
  const seen = new Set();
  for (let n = 0; n <= 10; n++) {
    const o = byId(lvz, 4400 + n)[0];
    assert.equal(o.layer, TOPMOST);
    const im = await imageOf(lvz, o);
    seen.add(im.rgba.join());
    assert.ok(im.height >= 40, `digit ${n} is large`);
    const colours = new Set();
    for (let i = 0; i < im.rgba.length; i += 4) if (im.rgba[i + 3]) colours.add(im.rgba.subarray(i, i + 3).join());
    assert.ok(colours.has(Build.COL.edge.join()), `digit ${n} amber`);
    for (const [name, layoutOf] of LAYOUTS) {
      const L = layoutOf(), r = await rect(lvz, o, L);
      assert.ok(Math.abs(centreOf(r)[0] - L.refs[1][0]) <= 3, `${name}: digit ${n} centred`);
      assert.ok(r[1] >= L.parts.energy[3] && r[1] <= L.parts.energy[3] + 20, `${name}: digit ${n} under the energy bar`);
      for (const part of Object.keys(L.parts)) assert.ok(!overlaps(r, L.parts[part]), `${name}: digit ${n} over the ${part}`);
      const [cx, cy] = L.refs[1];
      assert.ok(!overlaps(r, [cx - 40, cy - 40, cx + 40, cy + 40]), `${name}: digit ${n} near the ship`);
      for (const d of [0, 1, 2, 14, 15]) assert.ok(!overlaps(r, await rect(lvz, byId(lvz, 4300 + d)[0], L)), `${name}: digit ${n} over arrow ${d}`);
    }
  }
  assert.equal(seen.size, 11);
});

test("the guidance draws over the mentor box and the popups", async () => {
  const lvz = await model();
  const at = (id) => lvz.objects.findIndex((o) => o.id === id);
  const guidance = [6000, 4400, 4410, ...Object.values(POINTER_OF), ...Array.from({ length: 16 }, (_, d) => 4300 + d)];
  for (const id of guidance) for (const under of [4100, 4110, 4111]) assert.ok(at(under) < at(id), `${under} before ${id}`);
});

test("settings.json is the arena's settings (arena.conf over its #included svs), as Section:Key numbers, up to date", () => {
  const conf = fs.readFileSync(path.join(ARENA, "arena.conf"), "utf8");
  const settings = Build.settingsJson(conf, Build.readZoneConf);
  assert.equal(settings["Warbird:InitialEnergy"], 1200, "arena.conf wins over svs");
  assert.equal(settings["Bullet:BulletDamageLevel"], 13, "arena.conf Bullet");
  assert.equal(settings["Spawn:Team0-X"], 450);
  assert.equal(settings["Flag:SpawnY"], 440);
  assert.equal(settings["PrizeWeight:Gun"], 100);
  assert.equal(settings["Bomb:BombDamageLevel"], 750, "from svs/misc");
  assert.equal(settings["Warbird:InitialBounty"], 0, "arena.conf wins over svs/ship-warbird (70)");
  assert.deepEqual(JSON.parse(fs.readFileSync(path.join(ARENA, "settings.json"), "utf8")), settings,
    "run node tools/tutorial-lvz/build.js");
  const files = { "a.conf": "[A]\nB = 1\nE = 5\n" };
  assert.deepEqual(Build.settingsJson("#include a.conf\n; c\n[A]\nB = 3 ; note\nC = text\nD=-2\n", (n) => files[n]),
    { "A:E": 5, "A:B": 3, "A:D": -2 });
  assert.deepEqual(Build.settingsJson("[Warbird]\ninitialenergy=1000\n[warbird]\nInitialEnergy=1200\n"), { "warbird:InitialEnergy": 1200 });
});
