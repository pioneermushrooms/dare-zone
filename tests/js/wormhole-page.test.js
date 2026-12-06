// Wormhole's browser page (deploy/test-zone/site): wormhole.mjs's DOM-free helpers, and the ids play.mjs needs.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");
const fs = require("node:fs");
const { pathToFileURL } = require("node:url");

const SITE = path.join(__dirname, "../../deploy/test-zone/site");
const load = () => import(pathToFileURL(path.join(SITE, "wormhole.mjs")).href);

test("public arenas read as players know them; Enter sends \"\" for the main one", async () => {
  const { arenaLabel, arenaValue } = await load();
  assert.equal(arenaLabel("0"), "public");
  assert.equal(arenaLabel(""), "public");
  assert.equal(arenaLabel("1"), "public 1");
  assert.equal(arenaLabel("duel"), "duel");
  assert.equal(arenaValue("0"), "");
  assert.equal(arenaValue("1"), "1");
  assert.equal(arenaValue("duel"), "duel");
});

test("arenas sort busiest first (ties A–Z), or by name; junk is dropped", async () => {
  const { sortArenas } = await load();
  const list = [{ name: "turf", players: 0 }, { name: "0", players: 3 }, { name: "duel", players: 3 }, { name: "2", players: "x" }, null, { players: 4 }];
  assert.deepEqual(sortArenas(list).map((a) => a.label), ["duel", "public", "public 2", "turf"]);
  assert.deepEqual(sortArenas(list, "name").map((a) => a.label), ["duel", "public", "public 2", "turf"]);
  assert.equal(sortArenas(list).find((a) => a.name === "2").players, 0);
  assert.deepEqual(sortArenas(undefined), []);
});

test("the line under Next stop counts pilots", async () => {
  const { metaLine } = await load();
  assert.equal(metaLine(0), "Nobody flying yet");
  assert.equal(metaLine(1), "1 pilot flying");
  assert.equal(metaLine(5), "5 pilots flying");
});

test("pilots group by team, spectators last, with their ship", async () => {
  const { groupPlayers } = await load();
  const g = groupPlayers([{ name: "b", ship: 1, freq: 1 }, { name: "z", ship: 8, freq: 8025 }, { name: "a", ship: 0, freq: 1 }, { name: "c", ship: 7, freq: 0 }, { ship: 2 }]);
  assert.deepEqual(g.map((x) => x.title), ["Team 0", "Team 1", "Spectating"]);
  assert.deepEqual(g[1].players, [{ name: "a", ship: "Warbird" }, { name: "b", ship: "Javelin" }]);
  assert.deepEqual(g[0].players, [{ name: "c", ship: "Shark" }]);
  assert.deepEqual(g[2].players, [{ name: "z", ship: "" }]);
});

test("chat lines merge by id, in order, keeping the newest", async () => {
  const { mergeLines } = await load();
  const shown = [{ id: 1, text: "a" }, { id: 2, text: "b" }];
  const merged = mergeLines(shown, [{ id: 3, text: "c" }, { id: 2, text: "b" }, { text: "no id" }]);
  assert.deepEqual(merged.map((l) => l.id), [1, 2, 3]);
  assert.deepEqual(mergeLines(merged, [{ id: 4 }], 2).map((l) => l.id), [3, 4]);
});

test("times read as hh:mm, nothing for a bad one", async () => {
  const { clock } = await load();
  assert.match(clock(Date.UTC(2026, 11, 5, 9, 3)), /^\d\d:\d\d$/);
  assert.equal(clock("x"), "");
});

test("the page has every element oss-client's play.mjs looks up, and the GPL notice", () => {
  const html = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  for (const id of ["entry", "login", "zone-name", "zone-blurb", "name", "password", "arena", "start", "start-label", "status", "links", "source"]) {
    assert.match(html, new RegExp(`id="${id}"`), id);
  }
  assert.match(html, /<script type="module" src="play\.mjs"><\/script>/);
  assert.match(html, /href="LICENSE\.txt"/);
  assert.match(html, /<link rel="stylesheet" href="play\.css">/); // the Foundation site's, copied in by the deploy
});
