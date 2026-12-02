// node --test tests/js/*.test.js   (no packages needed)
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const T = require("../../src/Dare.Arenas/Web/wwwroot/script.js");

test("statusOf: running, off, staff lock, no script", () => {
  assert.equal(T.statusOf({ on: true, enabled: true, source: "x" }).kind, "running");
  const staff = T.statusOf({ on: false, enabled: false, offReason: "switched off by staff (Dare)", staffLock: { by: "Dare" } });
  assert.equal(staff.kind, "staff");
  assert.match(staff.text, /staff \(Dare\)/);
  assert.equal(T.statusOf({ on: true, enabled: true, staffLock: { by: "Dare" } }).kind, "staff"); // the lock wins
  const off = T.statusOf({ on: false, enabled: false, offReason: "switched off by Ann", source: "x" });
  assert.equal(off.kind, "off"); assert.equal(off.text, "Switched off by Ann");
  const idle = T.statusOf({ on: false, enabled: true, source: "x" });
  assert.equal(idle.kind, "idle"); assert.equal(idle.text, "Runs when someone is in the arena");
  assert.equal(T.statusOf({ on: false, enabled: false, offReason: "x", staffLock: { by: "Dare" } }).text, "X");
  assert.equal(T.statusOf({ on: false, enabled: false, offReason: "x y", staffLock: { by: "Dare" } }).kind, "staff");
  assert.equal(T.statusOf({ on: false, enabled: true, source: "" }).kind, "none");
  assert.equal(T.statusOf(null).kind, "none");
});
test("statusOf capitalises the staff-lock reason like the others", () => {
  assert.equal(T.statusOf({ enabled: false, offReason: "switched off by staff (Dare)", staffLock: { by: "Dare" } }).text, "Switched off by staff (Dare)");
});
test("toggleWants: the switch follows 'switched on', not 'running'", () => {
  assert.deepEqual(T.toggleView({ on: false, enabled: true, source: "x" }), { label: "Switch off", send: false, reload: false });
  assert.deepEqual(T.toggleView({ on: true, enabled: true, source: "x" }), { label: "Switch off", send: false, reload: true });
  assert.deepEqual(T.toggleView({ on: false, enabled: false, source: "x" }), { label: "Switch on", send: true, reload: false });
});
test("resolved name: an arena built from its draft is shown and wiped as the draft", () => {
  assert.equal(T.resolvedName("foo", { arena: "#foo" }), "#foo");
  assert.equal(T.resolvedName("foo", { arena: "foo" }), "foo");
  assert.equal(T.resolvedName("foo", null), "foo");
  assert.match(T.draftNote("foo", { arena: "#foo" }), /built from its draft #foo.*this is #foo's script.*\?publish/);
  assert.equal(T.draftNote("foo", { arena: "foo" }), "");
  assert.equal(T.draftNote("#foo", { arena: "#foo" }), "");
  assert.equal(T.wipeNeedsConfirm(T.resolvedName("foo", { arena: "#foo" })), false);
  assert.equal(T.wipeNeedsConfirm(T.resolvedName("foo", { arena: "foo" })), true);
});
test("publicNote points at the draft and the privacy switch", () => {
  assert.match(T.publicNote("foo", true), /Open its draft #foo to test a script/);
  assert.match(T.publicNote("foo", true), /private/);
  assert.match(T.publicNote("foo", false), /Make this arena private to test a script, or make a draft with \?draft foo/);
  assert.doesNotMatch(T.publicNote("foo", false), /Open its draft/);
});
test("normalizeSource turns CRLF into LF", () => {
  assert.equal(T.normalizeSource("a\r\nb\r\n"), "a\nb\n");
  assert.equal(T.normalizeSource(null), "");
});
test("limits mention saved data", () => {
  assert.ok(T.LIMITS.some(l => /64 KB per arena, 4 KB per pilot, saved at most every 5 s/.test(l)));
});
test("example 4 is a bonus", () => {
  assert.equal(T.EXAMPLES[3].title, "Last team standing bonus");
});
test("errorLine reads 'game.lua line N' only", () => {
  assert.equal(T.errorLine("game.lua line 12: x"), 12);
  assert.equal(T.errorLine("Not saved: game.lua line 3: unexpected symbol"), 3);
  assert.equal(T.errorLine("busy"), null);
  assert.equal(T.errorLine("line 4"), null);
  assert.equal(T.errorLine(null), null);
});
test("logLines marks errors and keeps text exactly (never parsed as HTML)", () => {
  const rows = T.logLines(["loaded game.lua (3.0 KB)", "game.lua line 12: attempt to call a nil value", "<img src=x onerror=alert(1)>", "script failed to load"]);
  assert.deepEqual(rows.map(r => r.error), [false, true, false, true]);
  assert.deepEqual(rows.map(r => r.line), [null, 12, null, null]);
  assert.equal(rows[2].text, "<img src=x onerror=alert(1)>");
  assert.deepEqual(T.logLines(null), []);
});
test("lineRef finds just the 'game.lua line N' part", () => {
  const t = "14:06 game.lua line 12: oops";
  const [a, b] = T.lineRef(t);
  assert.equal(t.slice(a, b), "game.lua line 12");
  assert.equal(T.lineRef("nothing"), null);
});
test("sizeText, draftKey, wipeNeedsConfirm", () => {
  assert.equal(T.sizeText(3174), "3.1 KB of 64 KB");
  assert.equal(T.sizeText(0), "0.0 KB of 64 KB");
  assert.equal(T.draftKey("race"), "script-draft:race");
  assert.equal(T.wipeNeedsConfirm("#race"), false);
  assert.equal(T.wipeNeedsConfirm("race"), true);
});
test("public arenas get only the note; drafts and private arenas get the tab", () => {
  assert.equal(T.isPublic({ arena: "race", private: false }), true);
  assert.equal(T.isPublic({ arena: "race", private: true }), false);
  assert.equal(T.isPublic({ arena: "#race", private: false }), false);
});
test("a reply is dropped when the arena or the visit it was asked for is gone", () => {
  const st = { shown: true, gen: 3, arena: "race" };
  assert.equal(T.fresh(st, 3, "race"), true);
  assert.equal(T.fresh(st, 2, "race"), false);          // left the view and came back
  assert.equal(T.fresh(st, 3, "other"), false);          // asked for another arena
  assert.equal(T.fresh({ ...st, arena: "other" }, 3, "race"), false); // switched arenas while it was in flight
  assert.equal(T.fresh({ ...st, shown: false }, 3, "race"), false);
});
test("the log polls only while shown and visible", () => {
  assert.equal(T.shouldPoll(true, "visible"), true);
  assert.equal(T.shouldPoll(true, "hidden"), false);
  assert.equal(T.shouldPoll(false, "visible"), false);
});
test("startText restores a different stored draft and ignores a matching one", () => {
  assert.deepEqual(T.startText("a", "b"), { text: "b", restored: true });
  assert.deepEqual(T.startText("a", "a"), { text: "a", restored: false });
  assert.deepEqual(T.startText("a", null), { text: "a", restored: false });
  assert.deepEqual(T.startText("a", ""), { text: "", restored: true }); // the owner emptied it and never saved
});
test("filterRef matches the name or the doc, any case", () => {
  const items = [{ name: "timer", doc: "timer(name) gives a timer" }, { name: "pilot.killed", doc: "Event: killer, killed." }, { name: "score", doc: "add n to a team's score" }];
  assert.deepEqual(T.filterRef(items, "TIMER").map(i => i.name), ["timer"]);
  assert.deepEqual(T.filterRef(items, "killer").map(i => i.name), ["pilot.killed"]);
  assert.deepEqual(T.filterRef(items, "  ").length, 3);
  assert.deepEqual(T.filterRef(items, "zzz"), []);
});
test("statsText and the lists", () => {
  assert.equal(T.statsText({ msLastSecond: 0.44, memory: 1258291 }), "0.4 ms in the last second · 1.2 MB of 16 MB");
  assert.equal(T.statsText(null), "");
  assert.deepEqual(T.EXAMPLES.map(e => e.file), ["streak-bonus", "kill-credits", "season-ladder", "last-team-standing", "capture-bonus"]);
  assert.ok(T.EVENTS.some(e => e.name === "pilot.killed" && /killer, killed/.test(e.doc)));
});

test("logKey changes only when the lines do", () => {
  assert.equal(T.logKey(["a", "b"]), T.logKey(["a", "b"]));
  assert.notEqual(T.logKey(["a", "b"]), T.logKey(["a", "b", "c"]));
  assert.notEqual(T.logKey(["a\nb"]), T.logKey(["a", "b"]));
  assert.equal(T.logKey(null), T.logKey([]));
});
