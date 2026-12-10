// node --test tests/js/*.test.js
// Capture the flag on a map (dare-zone#106): the wizard's check takes a classic map's own flags and team regions
// as well as the map editor's labels, and "Make labels from this map's flags" writes them for the owner.
// tests/ctf-layout-vectors.json is shared with the server's CtfLayoutTests, so the two checks agree.
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const R = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-rules.js");
const L = require("../../src/Dare.Arenas/Web/wwwroot/labels-layer.js");
const E = require("../../src/Dare.Arenas/Web/wwwroot/elvl.js");

const VECTORS = JSON.parse(fs.readFileSync(path.join(__dirname, "..", "ctf-layout-vectors.json"), "utf8"));

/** A vector's regions as the wizard reads them: eLVL regions through GameLabels.fromRegions. */
function labelsOf(regions) {
  return L.fromRegions(regions.map((r) => {
    const meta = r.label ? { v: 1, ...r.label } : null;
    return { name: r.name, tiles: E.rect(...r.rect), base: !!r.base, meta };
  }));
}
const ctf = (teams) => ({ objective: "ctf", teams: { count: teams } });

for (const c of VECTORS.cases) {
  test(`ctf layout: ${c.name}`, () => {
    const lay = R.ctfLayout(c.teams, labelsOf(c.regions), c.flags);
    const got = lay.teams.map((o) => ({
      base: o.base ? o.base.name : null, baseFrom: o.base ? o.base.from : null,
      spot: o.spot ? [o.spot.x, o.spot.y] : null, spotFrom: o.spot ? o.spot.from : null,
    }));
    assert.deepEqual(got, c.expect);
    const check = R.labelCheck(ctf(c.teams), labelsOf(c.regions), c.flags);
    assert.equal(check.ok, c.missing === null);
    if (c.missing !== null) assert.equal(check.lines.join(" "), c.missing);
  });
}

test("a classic map passes the wizard and says what it uses", () => {
  const c = VECTORS.cases[0];
  assert.deepEqual(R.labelCheck(ctf(2), labelsOf(c.regions), c.flags), { ok: true, lines: [
    "Using the map's own flags and bases: Red's base is Red Base, its flag at 110, 510; Blue's base is Blue Base, its flag at 910, 508.",
  ] });
});

test("team names: colours, numbers from 0 or 1, letters; anything else names none", () => {
  for (const [name, want] of [["Red Base", 0], ["blue", 1], ["GREEN_home", 2], ["Team0", 0], ["freq 1", 1], ["Base-A", 0], ["side b", 1],
    ["Redwood", -1], ["Bored", -1], ["Middle", -1], ["Team 12", -1]]) assert.equal(R.teamOfName(name, false), want, name);
  assert.equal(R.teamOfName("Team 1", true), 0);
});

test("Make labels from this map's flags: a flag spot on each flag and a base around it, kept to the map", () => {
  const flags = [[120, 500], [1020, 3]];
  const r = L.ctfLabelsFromFlags([], flags, R);
  assert.equal(r.made, 4);
  assert.deepEqual(r.missing, []);
  assert.deepEqual(r.labels.map((l) => [l.kind, l.team, l.name, l.x, l.y, l.w, l.h]), [
    ["flagspot", 0, "Red flag", 120, 500, undefined, undefined],
    ["base", 0, "Red base", 116, 496, 9, 9],
    ["flagspot", 1, "Blue flag", 1020, 3, undefined, undefined],
    ["base", 1, "Blue base", 1015, 0, 9, 9],
  ]);
  // Made labels pass the check, and survive a trip through the map's regions.
  const back = L.fromRegions(L.toRegions(r.labels));
  assert.equal(R.labelCheck(ctf(2), back, flags).ok, true);
  assert.equal(R.labelCheck(ctf(2), back, []).ok, true, "the labels alone are enough");
  assert.deepEqual(L.ctfLabelsFromFlags(back, flags, R).made, 0, "nothing more to make");
});

test("Make labels keeps a team's region base, gives a loose flag spot its team, and says what it couldn't place", () => {
  const labels = labelsOf([
    { name: "Red Base", rect: [100, 100, 20, 20] },
    { name: "Flag 1", rect: [110, 110, 1, 1], label: { kind: "flagspot", x: 110, y: 110 } },
  ]);
  const r = L.ctfLabelsFromFlags(labels, [[110, 110]], R);
  assert.deepEqual(r.missing, ["Blue"]);
  assert.equal(r.made, 1, "only the loose flag spot's team");
  assert.equal(r.labels.find((l) => l.name === "Flag 1").team, 0);
  assert.equal(r.labels.filter((l) => l.kind === "base").length, 0, "Red Base is the map's own");
});

test("flag tiles come from the map's grid", () => {
  const grid = new Uint8Array(1024 * 1024);
  grid[500 * 1024 + 120] = 170; grid[3 * 1024 + 1020] = 170; grid[9] = 172;
  assert.deepEqual(L.flagTilesOf(grid), [[1020, 3], [120, 500]]);
});
