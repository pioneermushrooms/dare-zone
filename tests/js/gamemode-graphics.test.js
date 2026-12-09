// node --test tests/js/*.test.js   (no packages needed)
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const Gfx = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-graphics.js");
const R = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-rules.js");
const Art = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-art.js");

const game = (objective) => ({ objective });

test("each objective lists the graphics it uses", () => {
  const ids = (o) => Gfx.slotsFor(game(o)).map((s) => s.id);
  for (const o of ["carryall", "ownall", "rabbit", "turf", "ctf"]) assert.deepEqual(ids(o), ["flag"], o);
  assert.deepEqual(ids("powerball"), ["powerb", "goal"]);
  for (const o of ["fight", "king", "holdbase", "lives"]) assert.deepEqual(ids(o), [], o);
  assert.deepEqual(ids("escort"), ["beacon"]);
  assert.deepEqual(Gfx.slotsFor(null), []);
});

test("every slot's objective is one the wizard knows, or Escort (its own PR)", () => {
  const known = new Set(R.OBJECTIVES.map((o) => o.id));
  for (const s of Gfx.SLOTS) for (const o of s.objectives) assert.ok(known.has(o), `${s.id}: ${o}`);
});

test("game-graphic slots take the Foundry's stock-size kinds; the beacon is a map object with a stock default", () => {
  for (const s of Gfx.SLOTS.filter((x) => x.type === "graphic")) assert.equal(s.kind, s.id);
  const beacon = Gfx.find("beacon");
  assert.deepEqual([beacon.type, beacon.kind], ["object", "object"]);
  assert.ok(Art.ITEMS.some((i) => i.kind === "object" && i.file === beacon.stock), "the stock beacon exists");
  assert.equal(Gfx.url(beacon, { from: "stock" }), "/arena/gamemode-art/escort-beacon.bmp");
  assert.equal(Gfx.url(Gfx.find("flag"), { from: "stock" }), null);
});

test("picks are cleaned, filled in with stock, and dropped for slots the objective doesn't use", () => {
  const picks = Gfx.normalise({ flag: { from: "foundry", id: 12, name: "Gold flag" }, powerb: { from: "mine", id: 3 } }, game("ctf"));
  assert.deepEqual(picks, { flag: { from: "foundry", id: 12, name: "Gold flag" } });
  assert.deepEqual(Gfx.normalise(undefined, game("powerball")), { powerb: { from: "stock" }, goal: { from: "stock" } });
  for (const bad of [{ from: "mine" }, { from: "mine", id: -1 }, { from: "foundry", id: 1.5 }, { from: "web", id: 2 }, "flag", null])
    assert.deepEqual(Gfx.cleanPick(bad), { from: "stock" }, JSON.stringify(bad));
  assert.equal(Gfx.cleanPick({ from: "mine", id: 4, name: "x".repeat(60) }).name.length, 40);
});

test("Apply sets each picked game graphic on the arena; stock and map objects are left alone", () => {
  const plan = Gfx.applyPlan({ powerb: { from: "mine", id: 7, name: "Plasma" }, goal: { from: "stock" } }, game("powerball"));
  assert.deepEqual(plan, [{ slot: "powerb", name: "powerb", url: "/account/api/armory/sheet?id=7", from: "mine" }]);
  assert.deepEqual(Gfx.applyPlan({ flag: { from: "foundry", id: 9 } }, game("ctf")),
    [{ slot: "flag", name: "flag", url: "/account/api/gallery/image?id=9", from: "foundry" }]);
  assert.deepEqual(Gfx.applyPlan({ beacon: { from: "foundry", id: 5 } }, game("escort")), []);
  assert.deepEqual(Gfx.applyPlan({ flag: { from: "foundry", id: 9 } }, game("fight")), []);
});

test("a pick says where it came from", () => {
  const flag = Gfx.find("flag"), beacon = Gfx.find("beacon");
  assert.equal(Gfx.describe(flag, { from: "stock" }), "The game's own");
  assert.equal(Gfx.describe(beacon, undefined), "The stock one");
  assert.equal(Gfx.describe(flag, { from: "mine", id: 2, name: "Gold" }), "Gold, from your Armory");
  assert.equal(Gfx.describe(flag, { from: "foundry", id: 2 }), "Flag, from the Foundry");
});

test("the page loads the module and the server serves it", () => {
  const root = path.join(__dirname, "../../src/Dare.Arenas");
  assert.match(fs.readFileSync(path.join(root, "Web/wwwroot/arena.html"), "utf8"), /<script src="\/arena\/gamemode-graphics\.js" defer><\/script>/);
  assert.match(fs.readFileSync(path.join(root, "Web/WebServer.cs"), "utf8"), /case "\/gamemode-graphics\.js"/);
});

test("escort: route point 1 in pixels, the template filled in for the beacon, and the .lvz that places it", async () => {
  const Lvz = require("../../src/Dare.Arenas/Web/wwwroot/lvz.js");
  assert.equal(Gfx.routeStart([]), null);
  assert.equal(Gfx.routeStart([{ kind: "stage", x: 1, y: 1, index: 0 }]), null);
  assert.deepEqual(Gfx.routeStart([{ kind: "route", index: 2, x: 90, y: 90 }, { kind: "route", index: 1, x: 62, y: 500 }]), { x: 1000, y: 8008 });

  const template = fs.readFileSync(path.join(__dirname, "../../src/Dare.Arenas/Web/wwwroot/script-examples/escort.lua"), "utf8");
  const filled = Gfx.escortScript(template, 48);
  assert.match(filled, /^local BEACON = 31000 /m);
  assert.match(filled, /^local HALF = 48 /m);
  assert.equal(filled.split("\n").length, template.split("\n").length);

  // the stock beacon is a BMP strip: its frames are read from the header like a PNG's
  const bmp = fs.readFileSync(path.join(__dirname, "../../src/Dare.Arenas/Web/wwwroot/gamemode-art/escort-beacon.bmp"));
  assert.deepEqual(Lvz.imageSize(bmp), { w: 2880, h: 144 });
  assert.deepEqual(Lvz.stripFrames(bmp), { cols: 20, rows: 1, time: 200 });

  const lvz = Gfx.escortLvz(Lvz, { file: "escort-beacon.bmp", bytes: new Uint8Array(bmp), frames: 20, size: 144, at: { x: 1000, y: 8008 } });
  const back = await Lvz.read(await Lvz.write(lvz));
  assert.deepEqual(back.images.map((i) => [i.file, i.cols, i.rows, i.time]), [["escort-beacon.bmp", 20, 1, 200]]);
  assert.equal(back.objects.length, 1);
  const o = back.objects[0];
  assert.deepEqual([o.map, o.id, o.x, o.y, o.image], [true, 31000, 928, 7936, 0]); // centred on the route point
});

test("applying Escort with a Mine or Foundry pick: the .lvz shows that picture, made LVZ-ready, at the script's beacon id", async () => {
  const Lvz = require("../../src/Dare.Arenas/Web/wwwroot/lvz.js");
  // a picked PNG strip: 3 frames of 64 (its header is all escortSetup reads; toBmp stands in for the browser's decoder)
  const png = new Uint8Array(64); png.set([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a], 0);
  new DataView(png.buffer).setUint32(16, 192); new DataView(png.buffer).setUint32(20, 64);
  let converted = null;
  const toBmp = async (bytes) => {
    assert.equal(bytes, png);
    const rgba = new Uint8ClampedArray(192 * 64 * 4).fill(255); // white, opaque
    return (converted = Lvz.keyedBmp(rgba, 192, 64));
  };
  const template = fs.readFileSync(path.join(__dirname, "../../src/Dare.Arenas/Web/wwwroot/script-examples/escort.lua"), "utf8");
  const labels = [{ kind: "route", index: 1, x: 100, y: 200 }, { kind: "route", index: 2, x: 140, y: 200 }];

  assert.deepEqual(await Gfx.escortSetup(Lvz, { labels: [], bytes: png, template, toBmp }), { error: "the map has no Escort route points (map editor, Labels)." });
  const setup = await Gfx.escortSetup(Lvz, { labels, bytes: png, template, toBmp });
  const id = +/^local BEACON = (\d+)/m.exec(setup.source)[1];
  assert.match(setup.source, /^local HALF = 32 /m);

  const lvz = await Lvz.read(setup.lvz);
  assert.deepEqual(lvz.images.map((i) => [i.file, i.cols]), [["escort-beacon.bmp", 3]]);
  const file = lvz.files.find((f) => f.name === "escort-beacon.bmp");
  assert.deepEqual(await Lvz.fileData(file), converted); // the picked picture, converted
  assert.deepEqual(lvz.objects.map((o) => [o.id, o.map, o.x, o.y, o.image]), [[id, true, 100 * 16 + 8 - 32, 200 * 16 + 8 - 32, 0]]);
});
