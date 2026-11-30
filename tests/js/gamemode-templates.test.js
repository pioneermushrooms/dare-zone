// node --test tests/js/*.test.js   (no packages needed)
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const T = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-templates.js");
const R = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-rules.js");
const G = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-ships.js");
const { specs, shipSpecs, outOfSpec } = require("./fixtures/gamemode-specs.js");

const byId = (id) => T.find(id);

test("list has the five in order", () => {
  assert.deepEqual(T.list().map((t) => t.id), ["ctf", "rabbit", "turf", "powerball", "duel"]);
  for (const t of T.list()) { assert.ok(t.name && t.blurb); assert.equal(typeof t.needs, "string"); }
});

test("every template's settings stay within spec", () => {
  for (const t of T.list()) {
    assert.deepEqual(outOfSpec(R.settings(t.game, specs()), specs()), [], t.id);
    assert.deepEqual(outOfSpec(G.settings(t.ships, shipSpecs()), shipSpecs()), [], t.id);
  }
});

test("classic ctf", () => {
  const t = byId("ctf"), out = R.settings(t.game, specs());
  assert.equal(out["GameMode:Rule"], "Ctf");
  assert.equal(out["GameMode:WinScore"], "3");
  assert.equal(out["GameMode:RoundTime"], "120000");
  assert.equal(out["GameMode:CtfReturnSec"], "30");
  assert.equal(out["GameMode:CaptureReward"], "1000");
  assert.equal(t.ships.roles.Spider, "flagrunner");
  assert.equal(t.ships.roles.Warbird, G.defaults().roles.Warbird);
});

test("rabbit is free for all with a 60 s hold", () => {
  const t = byId("rabbit"), out = R.settings(t.game, specs());
  assert.equal(t.game.objective, "rabbit");
  assert.equal(t.game.teams.count, 0);
  assert.equal(out["Flag:WinDelay"], "6000");
  assert.equal(out["GameMode:RoundTime"], "90000");
});

test("turf", () => {
  const out = R.settings(byId("turf").game, specs());
  assert.equal(out["Periodic:RewardPoints"], "100");
  assert.equal(out["Periodic:RewardDelay"], "6000");
  assert.equal(out["Team:MaxPerTeam"], "10");
});

test("powerball counts goals", () => {
  const t = byId("powerball"), out = R.settings(t.game, specs());
  assert.equal(out["GameMode:WinScore"], "5");
  assert.equal(out["Soccer:Mode"], "LeftRight");
  // absolute scoring: the server's soccer game must not end on the first goal ("steal" points, the default 1)
  assert.equal(out["Soccer:CapturePoints"], "-5");
  assert.ok(R.attach(t.game).includes("Balls"));
  assert.match(R.summary(t.game), /First to 5 goals/);
});

test("duel", () => {
  const t = byId("duel"), out = R.settings(t.game, specs());
  assert.equal(out["GameMode:Lives"], "10");
  assert.equal(out["Team:MaxPerTeam"], "4");
  assert.equal(out["Misc:ShipChangeInterval"], "1000");
  for (const s of G.SHIPS) assert.equal(t.ships.roles[s], "standard", s);
});

test("powerball without a goal target never ends the soccer game early", () => {
  const out = R.settings(R.withDefaults({ objective: "powerball", scoring: { winScore: 0 } }), specs());
  assert.equal(out["Soccer:CapturePoints"], "-1000");
});

test("needs", () => {
  assert.equal(byId("ctf").needs, "A base and a flag spot for each team.");
  assert.equal(byId("turf").needs, "Flag tiles on the map.");
  assert.equal(byId("powerball").needs, "Goal tiles on the map.");
  assert.equal(byId("rabbit").needs, "");
  assert.equal(byId("duel").needs, "");
  assert.equal(R.needs({ objective: "holdbase" }), "A base.");
  assert.equal(R.needs({ objective: "fight" }), "");
});

test("find unknown is null; list gives fresh objects", () => {
  assert.equal(T.find("nope"), null);
  T.list()[0].game.teams.count = 99;
  assert.equal(T.list()[0].game.teams.count, 2);
});
