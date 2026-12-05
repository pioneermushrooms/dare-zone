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
test("publicNote: the owner is pointed at the switch, a co-mod at the owner, a zone arena is only readable", () => {
  const own = T.publicNote("foo", { canPrivacy: true });
  assert.match(own, /public: it runs only a published copy of its script, and it's read-only here/);
  assert.match(own, /make the arena private with the switch below, then type \?script publish there/);
  assert.match(own, /back to public when you're done; an unpublished script stops then/);
  assert.doesNotMatch(own, /\?draft/); // an existing arena can't get a draft: never suggest one
  assert.match(T.publicNote("foo", { canPrivacy: false, owner: "Ann" }), /ask the owner \(Ann\) to make it private/);
  assert.match(T.publicNote("foo", {}), /ask the owner to make it private/);
  assert.match(T.publicNote("turf", { zoneArena: true }), /Scripts don't run in zone arenas\. You can read turf's game\.lua, the examples and the reference/);
  assert.doesNotMatch(T.publicNote("turf", { zoneArena: true, canPrivacy: false }), /private/);
});
test("the zone's answer decides the public view; before it, a public arena without a draft is public", () => {
  const info = { arena: "race", private: false };
  assert.equal(T.publicView(info, null), true);
  assert.equal(T.publicView({ ...info, hasDraft: true }, null), false); // "race" means its draft #race
  assert.equal(T.publicView(info, { arena: "race", publicArena: true }), true);
  assert.equal(T.publicView(info, { arena: "#race", publicArena: false }), false);
  assert.equal(T.publicView({ arena: "race", private: true }, { arena: "race" }), false);
});
test("noteKind: public view, the owner's private arena (with the switch), nothing for drafts and co-mods", () => {
  assert.equal(T.noteKind({ arena: "race", private: false, canPrivacy: true }, { arena: "race", publicArena: true }), "public");
  assert.equal(T.noteKind({ arena: "race", private: true, canPrivacy: true }, { arena: "race" }), "private");
  assert.equal(T.noteKind({ arena: "race", private: true, canPrivacy: false }, { arena: "race" }), "");
  assert.equal(T.noteKind({ arena: "#race", private: false, canPrivacy: false }, { arena: "#race" }), "");
  assert.equal(T.noteKind({ arena: "race", private: false, hasDraft: true, canPrivacy: true }, { arena: "#race" }), "");
  assert.match(T.privateNote, /private, so its script runs.*public when you're done testing; the script stops then/);
});
test("privacyText says what the arena is now and what the switch does", () => {
  assert.deepEqual(T.privacyText(false), { label: "Public", note: "Runs only a published script. Switch on to make it private and test a script." });
  assert.equal(T.privacyText(true).label, "Private");
  assert.match(T.privacyText(true).note, /its script runs\. Switch off to make it public/);
});
test("examples: 'Use this' where you can save, 'Read' where you can't", () => {
  assert.equal(T.exampleButton(false), "Use this");
  assert.equal(T.exampleButton(true), "Read");
});
test("canChangePrivacy: the real owner only, never staff running someone else's arena, a zone arena or a draft", () => {
  const me = (o) => Object.assign({ arena: "race", role: "owner", owner: "Ann", arenas: [{ name: "race", role: "owner", staff: false }] }, o);
  assert.equal(T.canChangePrivacy(me({})), true);
  assert.equal(T.canChangePrivacy(me({ role: "comod" })), false);
  assert.equal(T.canChangePrivacy(me({ arenas: [{ name: "race", role: "owner", staff: true }] })), false); // staff admin
  assert.equal(T.canChangePrivacy(me({ arena: "(public)", owner: null, arenas: [{ name: "(public)", role: "owner", staff: true }] })), false);
  assert.equal(T.canChangePrivacy(me({ arena: "#race", arenas: [{ name: "#race", role: "owner", staff: false }] })), false);
  assert.equal(T.canChangePrivacy(null), false);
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
test("isPublic: a public arena with no draft; drafts, private arenas and arenas with a draft are not", () => {
  assert.equal(T.isPublic({ arena: "race", private: false }), true);
  assert.equal(T.isPublic({ arena: "race", private: false, hasDraft: true }), false);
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
