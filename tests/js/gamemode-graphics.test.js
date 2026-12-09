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
  const known = new Set([...R.OBJECTIVES.map((o) => o.id), "escort"]);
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
