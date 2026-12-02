// node --test tests/js/*.test.js   (no packages needed)
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const T = require("../../src/Dare.Arenas/Web/wwwroot/gamemode-timers.js");

// The same list dare-zone's HudTimersTests.Json checks on the zone side.
const JSON_LIST = `[ { "id": "warmup", "label": "Warm-up", "seconds": 30, "start": ["round.started"], "end": ["banner:GO!", "start:match"] },
  { "id": "match", "label": "Match", "seconds": 600, "anchor": 6, "dy": 20, "stop": ["flag.hold.won"], "end": ["endround", "message:Time!"] },
  { "id": "hold", "label": "Hold", "seconds": 60, "team": 1, "start": ["flag.hold.started"], "stop": ["flag.hold.cancelled"], "restart": ["flag.taken"] } ]`;

test("round trips the HUD timers shape", () => {
  const list = T.fromJson(JSON_LIST);
  assert.equal(list.length, 3);
  assert.deepEqual(list[0], { id: "warmup", label: "Warm-up", seconds: 30, anchor: 6, dx: 0, dy: 0, style: 1, colour: "#ffffff", team: null,
    start: ["round.started"], stop: [], restart: [], end: ["banner:GO!", "start:match"] });
  assert.equal(list[2].team, 1);
  assert.deepEqual(T.fromJson(T.toJson(list)), list);
  const back = JSON.parse(T.toJson(list));
  assert.equal(back[1].dy, 20);
  assert.equal(back[0].team, undefined); // everyone: left out, as the zone reads it
});

test("reads the zone's reply too (rgba numbers instead of a colour)", () => {
  const list = T.fromApi([{ id: "a", label: "A", seconds: 5, anchor: 3, dx: 1, dy: 2, style: 0, rgba: 0xff8800ff, team: 2, start: ["x"], stop: [], restart: [], end: [] }]);
  assert.equal(list[0].colour, "#ff8800");
  assert.equal(list[0].team, 2);
  assert.deepEqual(T.fromJson("not json"), []);
  assert.deepEqual(T.fromJson("{}"), []);
});

test("validate matches the zone", () => {
  const ok = T.fromJson(JSON_LIST);
  assert.equal(T.validate(ok), null);
  assert.match(T.validate([{ ...ok[0], id: "" }]), /needs a name/);
  assert.match(T.validate([ok[0], { ...ok[1], id: "WARMUP" }]), /Two timers are called WARMUP/);
  assert.match(T.validate(Array.from({ length: 17 }, (_, i) => ({ ...ok[0], id: "t" + i }))), /at most 16/);
  assert.match(T.validate([{ ...ok[0], seconds: 0 }]), /between 1 second and 24 hours/);
  assert.match(T.validate([{ ...ok[0], end: ["start:nobody"] }]), /no timer called nobody/);
});

test("events include Phase 4's and each timer's end", () => {
  for (const e of ["round.started", "flag.captured", "flag.returned", "base.held", "base.contested", "pilot.out", "team.out", "score.reached", "round.won"])
    assert.ok(T.EVENTS.some((x) => x.id === e), e);
  const ids = T.eventsFor(T.fromJson(JSON_LIST)).map((x) => x.id);
  assert.ok(ids.includes("timer.ended:warmup"));
  assert.ok(ids.includes("timer.ended:hold"));
});

test("end actions read and write as words", () => {
  assert.deepEqual(T.action("message:Time!"), { kind: "message", arg: "Time!" });
  assert.deepEqual(T.action("endround"), { kind: "endround", arg: "" });
  assert.equal(T.actionText({ kind: "start", arg: "match" }), "start:match");
  assert.equal(T.actionText({ kind: "endround", arg: "x" }), "endround");
  assert.equal(T.describe(T.fromJson(JSON_LIST)[0]), "Warm-up: 0:30, starts on round start; then banner “GO!”, start match.");
});

test("keeps look styles (look x 2 + large, 0-9)", () => {
  assert.equal(T.fromApi([{ id: "a", style: 8 }])[0].style, 8);
  assert.equal(T.fromApi([{ id: "a", style: 12 }])[0].style, 9);
  assert.equal(T.fromApi([{ id: "a" }])[0].style, 1);
  assert.equal(JSON.parse(T.toJson(T.fromApi([{ id: "a", style: 6 }])))[0].style, 6);
});
