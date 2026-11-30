// node --test tests/js/*.test.js   (no packages needed)
// The map editor's HUD panel (hud-layer.js): its layout model, against the zone's defaults (ArenaOwnership.Hud.cs)
// and our client's drawing sizes (oss-client hud_looks.rs).
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
global.LvzScreen = require("../../src/Dare.Arenas/Web/wwwroot/lvz-screen.js");
const H = require("../../src/Dare.Arenas/Web/wwwroot/hud-layer.js");

test("style round trip", () => {
  assert.equal(H.style(4, true), 9);
  assert.equal(H.style(0, true), 1);
  assert.deepEqual([H.lookOf(9), H.largeOf(9)], [4, true]);
  assert.deepEqual([H.lookOf(12), H.largeOf(12)], [6, false]);
});

test("defaults match the zone", () => {
  const d = Object.fromEntries(H.BUILT_INS.map((b) => [b.key, b.def]));
  assert.deepEqual(d.round, { show: true, anchor: 6, dx: 0, dy: 0, style: 0, colour: "#ffffff" });
  assert.deepEqual(d.flaghold, { show: true, anchor: 6, dx: 0, dy: 18, style: 1, colour: "#ffd84a" });
  assert.deepEqual(d.score, { show: true, anchor: 6, dx: 0, dy: 40, style: 0, colour: "#ffffff" });
  assert.deepEqual(d.lives, { show: true, anchor: 6, dx: 0, dy: 56, style: 0, colour: "#ffffff" });
  assert.deepEqual(d.bases, { show: true, anchor: 6, dx: 0, dy: 74, style: 0, colour: "#ffd84a" });
  assert.deepEqual(d.banner, { show: true, anchor: null, dx: 0, dy: 0, style: 1, colour: "#ffd84a" });
});

test("placeAt/positionOf round trip at 640x480, 1024x768, 1920x1080", () => {
  const item = H.itemFor("score", H.BUILT_INS.find((b) => b.key === "score").def);
  for (const [w, h] of [[640, 480], [1024, 768], [1920, 1080]]) {
    const refs = LvzScreen.anchors(w, h);
    const p = H.placeAt(item, 100, 200, refs);
    const [x, y] = H.positionOf({ ...item, ...p }, refs, w, h);
    assert.deepEqual([x, y], [100, 200], `${w}x${h}`);
  }
});

test("placeAt picks the nearest anchor when nothing snapped", () => {
  const refs = LvzScreen.anchors(1024, 768);
  const item = H.itemFor("score", H.BUILT_INS.find((b) => b.key === "score").def);
  const { w } = H.boxOf(item);
  assert.equal(H.placeAt(item, 1010 - w / 2, 745, refs).anchor, 2); // bottom-right corner
  assert.equal(H.placeAt(item, 512 - w / 2, 300, refs).anchor, 1);  // near the centre
});

test("placeAt follows a guide that belongs to a HUD part", () => {
  const refs = LvzScreen.anchors(1024, 768);
  const item = H.itemFor("score", H.BUILT_INS.find((b) => b.key === "score").def);
  const snap = { gx: null, gy: { line: { ref: 6 } } };
  assert.equal(H.placeAt(item, 30, 28, refs, snap).anchor, 6);
});

test("offsets clamp", () => {
  const refs = LvzScreen.anchors(1024, 768);
  const item = H.itemFor("score", H.BUILT_INS.find((b) => b.key === "score").def);
  const p = H.placeAt(item, 99999, -99999, refs, { gx: { line: { ref: 0 } } });
  assert.equal(p.dx, 2047);
  assert.equal(p.dy, -2048);
});

test("a banner without a place sits 30% down, centred", () => {
  const refs = LvzScreen.anchors(1024, 768);
  const item = H.itemFor("banner", H.BUILT_INS.find((b) => b.key === "banner").def, "Red wins");
  const { w } = H.boxOf(item);
  assert.deepEqual(H.positionOf(item, refs, 1024, 768), [512 - w / 2, Math.floor(768 * 0.3)]);
});

test("boxes follow the client's sizes", () => {
  const b = (key, extra) => H.boxOf(H.itemFor(key, { ...H.BUILT_INS.find((x) => x.key === key).def, ...extra }));
  assert.deepEqual(b("round"), { w: 40, h: 24 });            // "Round" over "12:40", small
  assert.deepEqual(b("flaghold", { style: 1 }), { w: 80, h: 36 }); // large: 2x digits
  assert.deepEqual(b("round", { style: 6 }), { w: 120, h: 23 }); // bar
  assert.deepEqual(b("round", { style: 8 }), { w: 56, h: 68 });  // ring
  assert.deepEqual(b("score"), { w: 112, h: 12 });           // "Red 2 · Blue 1"
});

test("fromApi fills defaults and toJson writes only what changed", () => {
  const st = H.fromApi({ v: 1, items: { score: { anchor: 0, dx: 10, dy: 20 }, "timer:hold": { show: false } }, map: [{ id: "m1", show: "round", at: { x: 5, y: 6 } }] });
  assert.equal(st.items.round.dy, 0);
  assert.equal(st.items.score.anchor, 0);
  assert.equal(st.hidden.has("hold"), true);
  st.items.lives.style = 2; // Digital
  assert.deepEqual(JSON.parse(H.toJson(st)), {
    v: 1,
    items: { score: { anchor: 0, dx: 10, dy: 20 }, lives: { style: 2 }, "timer:hold": { show: false } },
    map: [{ id: "m1", show: "round", at: { x: 5, y: 6 }, style: 0 }],
  });
});

test("an untouched layout saves as {}", () => {
  assert.equal(H.toJson(H.fromApi({})), "{}");
});

test("mergeTimers copies only placement", () => {
  const fresh = [{ id: "Hold", label: "Hold", seconds: 30, anchor: 6, dx: 0, dy: 0, style: 1, colour: "#ffffff", start: ["base.started"] }];
  const { list, skipped } = H.mergeTimers(fresh, { hold: { anchor: 1, dx: 5, dy: -7, style: 9, colour: "#ff0000", seconds: 999 } });
  assert.deepEqual(skipped, []);
  assert.deepEqual(list[0], { ...fresh[0], anchor: 1, dx: 5, dy: -7, style: 9, colour: "#ff0000" });
});

test("mergeTimers skips deleted", () => {
  const { list, skipped } = H.mergeTimers([], { gone: { anchor: 1, dx: 0, dy: 0, style: 1, colour: "#ffffff" } });
  assert.deepEqual(list, []);
  assert.deepEqual(skipped, ["gone"]);
});

test("a map object without a colour keeps none (score boards show each team in its colour)", () => {
  const st = H.fromApi({ map: [{ id: "m2", show: "score", at: { x: 1, y: 2 } }] });
  assert.equal(st.map[0].colour, null);
  assert.deepEqual(JSON.parse(H.toJson(st)).map[0], { id: "m2", show: "score", at: { x: 1, y: 2 }, style: 0 });
  assert.equal(H.newMapObject("score", { x: 1, y: 2 }, "m3").colour, null);
  assert.equal(H.newMapObject("bases", { label: "Red base" }, "m4").colour, "team");
  assert.equal(H.newMapObject("timer:hold", { x: 1, y: 2 }, "m5").colour, null);
});

test("'its own colour' goes back to the item's default (nothing written)", () => {
  const def = H.BUILT_INS.find((b) => b.key === "flaghold").def;
  assert.equal(H.colourFor("item", "#ff0000", def.colour), "#ffd84a");
  assert.equal(H.colourFor("item", "#ff0000", null), null);
  assert.equal(H.colourFor("team", "#ff0000", def.colour), "team");
  assert.equal(H.colourFor("pick", "team", def.colour), "#ffd84a");
  assert.equal(H.colourChoice("#ffd84a", def.colour), "item");
  assert.equal(H.colourChoice("team", def.colour), "team");
  assert.equal(H.colourChoice("#123456", def.colour), "pick");
  assert.equal(H.colourChoice(null, null), "item");
});

test("owner timers can't take the team colour (timers.json has no such colour)", () => {
  assert.deepEqual(H.colourOptions({ key: "timer:hold" }).map((o) => o[0]), ["item", "pick"]);
  assert.deepEqual(H.colourOptions({ key: "flaghold" }).map((o) => o[0]), ["item", "team", "pick"]);
});
