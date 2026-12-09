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
});
test("publicNote: the switch runs a script in public, editing is elsewhere, never 'only drafts or private arenas'", () => {
  const own = T.publicNote("foo", { canPrivacy: true });
  assert.match(own, /Each script runs here while its switch is On\. Switching one On publishes the copy shown/);
  assert.match(own, /make the arena private on Overview/);
  assert.doesNotMatch(own, /switch below/);
  assert.doesNotMatch(own, /only (in )?drafts/i);
  assert.match(T.publicNote("foo", { canPrivacy: false, owner: "Ann" }), /ask the owner \(Ann\)/);
  assert.match(T.publicNote("turf", { zoneArena: true }), /Scripts don't run in zone arenas\. You can read turf's scripts/);
});
test("the zone's answer decides the public view; before it, a public arena without a draft is public", () => {
  const info = { arena: "race", private: false };
  assert.equal(T.publicView(info, null), true);
  assert.equal(T.publicView({ ...info, hasDraft: true }, null), false); // "race" means its draft #race
  assert.equal(T.publicView(info, { arena: "race", publicArena: true }), true);
  assert.equal(T.publicView(info, { arena: "#race", publicArena: false }), false);
  assert.equal(T.publicView({ arena: "race", private: true }, { arena: "race" }), false);
});
test("noteKind: only a live public arena gets a note; the tab has no privacy switch", () => {
  assert.equal(T.noteKind({ arena: "race", private: false, canPrivacy: true }, { arena: "race", publicArena: true }), "public");
  assert.equal(T.noteKind({ arena: "race", private: true, canPrivacy: true }, { arena: "race" }), "");
  assert.equal(T.noteKind({ arena: "#race", private: false }, { arena: "#race" }), "");
  assert.equal(T.privacyText, undefined);
  assert.equal(T.privateNote, undefined);
});
test("scriptRows: one row per script, its switch is the server's switchOn, its status says why it isn't running", () => {
  const rows = T.scriptRows({ scripts: [
    { name: "game", file: "game.lua", on: true, enabled: true, switchOn: true, why: null },
    { name: "ladder", file: "scripts/ladder.lua", on: false, enabled: true, switchOn: false, why: "Script ladder changed since it was published" },
    { name: "old", file: "scripts/old.lua", hasFile: false, why: "Removed: its saved data is kept until it is deleted." },
    { name: "eco", file: "scripts/eco.lua", switchOn: false, staffLock: { by: "Dare" }, why: "Switched off by staff (Dare)" },
  ] });
  assert.deepEqual(rows.map(r => [r.name, r.on, r.removed, r.locked]), [["game", true, false, false], ["ladder", false, false, false], ["old", false, true, false], ["eco", false, false, true]]);
  assert.equal(T.rowStatus(rows[0]), "Running");
  assert.match(T.rowStatus(rows[1]), /changed since it was published/);
  assert.deepEqual(T.scriptRows(null), []);
});
test("a co-mod's switch in a public arena is disabled, with why, when switching on would publish", () => {
  const [pub, unpub, changed] = T.scriptRows({ scripts: [
    { name: "game", file: "game.lua", on: true, switchOn: true, pin: null },
    { name: "ladder", file: "scripts/ladder.lua", switchOn: false, pin: "unpublished" },
    { name: "eco", file: "scripts/eco.lua", switchOn: false, pin: "changed" },
  ] });
  assert.equal(unpub.pin, "unpublished");
  assert.equal(T.switchBlock(pub, "comod", true), null);              // published: a co-mod switches it
  assert.match(T.switchBlock(unpub, "comod", true), /isn't published.*only the arena's owner/);
  assert.match(T.switchBlock(changed, "comod", true), /changed since it was published.*only the arena's owner/);
  assert.equal(T.switchBlock(unpub, "owner", true), null);            // the owner's On publishes
  assert.equal(T.switchBlock(unpub, "comod", false), null);           // a draft or private arena: no publishing
  assert.equal(T.switchBlock({ ...changed, on: true }, "comod", true), null); // switching off is never blocked
  assert.equal(T.scriptRows({ scripts: [{ name: "x", pin: "bogus" }] })[0].pin, null);
});
test("the owner confirms before an On publishes a changed copy", () => {
  const changed = { name: "eco", on: false, pin: "changed" };
  assert.equal(T.publishConfirm(changed, "owner", true, true), "Publish the arena's current file?");
  assert.equal(T.publishConfirm(changed, "owner", true, false), null);  // switching off
  assert.equal(T.publishConfirm({ ...changed, pin: null }, "owner", true, true), null);
  assert.equal(T.publishConfirm(changed, "owner", false, true), null);  // not a public arena
  assert.equal(T.publishConfirm(changed, "comod", true, true), null);   // a co-mod's switch is disabled instead
});
test("newScriptProblem and fileOf", () => {
  assert.equal(T.newScriptProblem("ladder", ["game"], 8), null);
  assert.match(T.newScriptProblem("Ladder", [], 8), /lowercase/);
  assert.match(T.newScriptProblem("game", ["game"], 8), /already/);
  assert.match(T.newScriptProblem("x", ["a", "b"], 2), /at most 2/);
  assert.equal(T.fileOf("game"), "game.lua");
  assert.equal(T.fileOf("ladder"), "scripts/ladder.lua");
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
  assert.equal(T.errorLine("scripts/ladder.lua line 7: oops"), 7);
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
test("sizeText, draftKey, deleteConfirmOf", () => {
  assert.equal(T.sizeText(3174), "3.1 KB of 64 KB");
  assert.equal(T.sizeText(0), "0.0 KB of 64 KB");
  assert.equal(T.draftKey("race"), "script-draft:race");
  assert.equal(T.draftKey("race", "game"), "script-draft:race");
  assert.equal(T.draftKey("race", "ladder"), "script-draft:race/ladder");
  assert.equal(T.deleteConfirmOf({ deleteConfirm: "race/ladder" }), "race/ladder");
  assert.equal(T.deleteConfirmOf({ deleteConfirm: null }), null);
  assert.equal(T.deleteConfirmOf(null), null);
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
  assert.deepEqual(T.EXAMPLES.map(e => e.file), ["streak-bonus", "kill-credits", "season-ladder", "last-team-standing", "capture-bonus", "escort"]);
  assert.ok(T.EVENTS.some(e => e.name === "pilot.killed" && /killer, killed/.test(e.doc)));
});

test("logKey changes only when the lines do", () => {
  assert.equal(T.logKey(["a", "b"]), T.logKey(["a", "b"]));
  assert.notEqual(T.logKey(["a", "b"]), T.logKey(["a", "b", "c"]));
  assert.notEqual(T.logKey(["a\nb"]), T.logKey(["a", "b"]));
  assert.equal(T.logKey(null), T.logKey([]));
});
