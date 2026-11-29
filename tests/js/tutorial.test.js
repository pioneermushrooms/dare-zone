// The home page's tutorial box (site/tutorial.js), its DOM-free half: node --test tests/js
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const Tutorial = require("../../site/tutorial.js");

const KEYS = { gun: "Ctrl", bomb: "Tab", afterburner: "Shift", repel: "Shift+Ctrl" };
const keyFor = (action) => KEYS[action] ?? "";

test("placeholders take the player's own keys", () => {
  assert.equal(Tutorial.fillKeys("Press {gun} to fire, {bomb} to bomb.", keyFor), "Press Ctrl to fire, Tab to bomb.");
  assert.equal(Tutorial.fillKeys("Hold {afterburner}. {afterburner} again!", keyFor), "Hold Shift. Shift again!");
  assert.equal(Tutorial.fillKeys("{repel}", keyFor), "Shift+Ctrl");
  assert.equal(Tutorial.fillKeys("No keys here.", keyFor), "No keys here.");
});

test("an action the game can't name, or no game yet, reads as the action", () => {
  assert.equal(Tutorial.fillKeys("Press {warp}.", keyFor), "Press warp.");
  assert.equal(Tutorial.fillKeys("Press {gun}.", undefined), "Press gun.");
  assert.equal(Tutorial.fillKeys("Press {gun}.", () => { throw new Error("no game"); }), "Press gun.");
  // braces that aren't a placeholder stay as they are
  assert.equal(Tutorial.fillKeys("a {not one} b {}", keyFor), "a {not one} b {}");
});

test("the player's keys go on keycaps; an action the game can't name is plain text", () => {
  assert.deepEqual(Tutorial.keySegments("{repel}! Shove them off you.", keyFor), [{ t: "Shift+Ctrl", key: true }, { t: "! Shove them off you.", key: false }]);
  assert.deepEqual(Tutorial.keySegments("{left} and {right} turn.", (a) => ({ left: "Left", right: "Right" })[a]),
    [{ t: "Left", key: true }, { t: " and ", key: false }, { t: "Right", key: true }, { t: " turn.", key: false }]);
  assert.deepEqual(Tutorial.keySegments("Press {warp} now.", keyFor), [{ t: "Press warp now.", key: false }]);
  assert.deepEqual(Tutorial.keySegments("", keyFor), []);
  // fillKeys reads the same runs as one string
  assert.equal(Tutorial.fillKeys("{repel}! Shove them off you.", keyFor), "Shift+Ctrl! Shove them off you.");
});

test("each button sends its one command", () => {
  assert.equal(Tutorial.commandFor("skip"), "?skip");
  assert.equal(Tutorial.commandFor("leave"), "?leave");
  assert.equal(Tutorial.commandFor("try"), "?tutorial");
  assert.equal(Tutorial.commandFor("go", "duel2"), "?go duel2");
  assert.equal(Tutorial.commandFor("go", "#mine"), "?go #mine");
  // the page's own name for the main public arena is "", the zone's is 0
  assert.equal(Tutorial.commandFor("go", ""), "?go 0");
});

test("nothing else becomes a command", () => {
  assert.equal(Tutorial.commandFor("kill"), null);
  assert.equal(Tutorial.commandFor("go", "a b"), null);
  assert.equal(Tutorial.commandFor("go", "duel;?kill"), null);
  assert.equal(Tutorial.commandFor("go", "abcdefghijklmnopq"), null);
  assert.equal(Tutorial.commandFor("go", undefined), "?go 0");
});

test("hint lines read the same as the game reads them", () => {
  assert.deepEqual(Tutorial.parseHint("~tut~ say 3/20 Press {gun} to fire."), { kind: "say", step: 3, of: 20, text: "Press {gun} to fire." });
  assert.deepEqual(Tutorial.parseHint("~tut~ reveal radar"), { kind: "reveal", part: "radar" });
  assert.deepEqual(Tutorial.parseHint("~tut~ prompt skip"), { kind: "prompt", prompt: "skip" });
  assert.deepEqual(Tutorial.parseHint("~tut~ prompt try"), { kind: "prompt", prompt: "try" });
  assert.deepEqual(Tutorial.parseHint("~tut~ end list"), { kind: "end", list: true });
  assert.deepEqual(Tutorial.parseHint("~tut~ end none"), { kind: "end", list: false });
  for (const junk of ["", "say 1/2 hi", "~tut~ say 0/2 hi", "~tut~ say 3/2 hi", "~tut~ say x/2 hi", "~tut~ reveal map",
    "~tut~ prompt later", "~tut~ end maybe", "~tut~ dance", null, undefined, 7]) {
    assert.equal(Tutorial.parseHint(junk), null, String(junk));
  }
});

test("the chooser offers the open arenas, busiest first, and not the training ones", () => {
  const rows = [
    { value: "", name: "public", players: 3, mine: false },
    { value: "duel", name: "duel", players: 5, mine: false },
    { value: "#training2", name: "#training2", players: 1, mine: false },
    { value: "#mine", name: "#mine", players: null, mine: true },
    { value: "quiet", name: "quiet", players: 0, mine: false },
  ];
  assert.deepEqual(Tutorial.arenaChoices(rows), [
    { name: "duel", players: 5, command: "?go duel" },
    { name: "public", players: 3, command: "?go 0" },
    { name: "quiet", players: 0, command: "?go quiet" },
  ]);
  assert.deepEqual(Tutorial.arenaChoices(undefined), []);
});

test("the mentor's name is in one place, and the call sign matches Continuum's box", () => {
  assert.equal(Tutorial.MENTOR, "Vex");
  assert.equal(Tutorial.CALL_SIGN, require("../../tools/tutorial-lvz/build.js").CALL_SIGN);
});

test("the new hint lines read the same as the game reads them", () => {
  assert.deepEqual(Tutorial.parseHint("~tut~ objective Shoot down the target: {gun}"), { kind: "objective", text: "Shoot down the target: {gun}" });
  // the clear: no text, no trailing space
  assert.deepEqual(Tutorial.parseHint("~tut~ objective"), { kind: "objective", text: "" });
  assert.deepEqual(Tutorial.parseHint("~tut~ waypoint 450 440"), { kind: "waypoint", at: { x: 450, y: 440 } });
  assert.deepEqual(Tutorial.parseHint("~tut~ waypoint none"), { kind: "waypoint", at: null });
  for (const part of ["radar", "energy", "statbox", "items", "chat"]) {
    assert.deepEqual(Tutorial.parseHint(`~tut~ point ${part}`), { kind: "point", part });
  }
  assert.deepEqual(Tutorial.parseHint("~tut~ countdown 10"), { kind: "countdown", seconds: 10 });
  for (const junk of ["~tut~ waypoint", "~tut~ waypoint 450", "~tut~ waypoint 1 2 3", "~tut~ waypoint a b", "~tut~ waypoint 1024 2",
    "~tut~ point map", "~tut~ point", "~tut~ countdown", "~tut~ countdown soon", "~tut~ countdown -1", "~tut~ countdown 1.5"]) {
    assert.equal(Tutorial.parseHint(junk), null, junk);
  }
});

test("the countdown's Go now leaves, and its words count down", () => {
  assert.equal(Tutorial.commandFor("gonow"), "?leave");
  assert.equal(Tutorial.countdownText(10), "Heading out in 10");
  assert.equal(Tutorial.countdownText(0), "Heading out in 0");
  assert.equal(Tutorial.countdownText(-2), "Heading out in 0");
});

// ---- the page, on a small stand-in for the DOM (just what mount uses) --------------------------
function fakePage() {
  class Node {
    constructor(tag) { this.tag = tag; this.children = []; this.attrs = {}; this.listeners = {}; this.hidden = false; this._text = ""; this.className = "";
      const self = this;
      this.classList = { add: (c) => self._cls().add(c) && self._setCls(), remove: (c) => (self._cls().delete(c), self._setCls()),
        toggle: (c) => (self._cls().has(c) ? self._cls().delete(c) : self._cls().add(c), self._setCls()), contains: (c) => self._cls().has(c) }; }
    _cls() { return (this.__cls ??= new Set(this.className.split(/\s+/).filter(Boolean))); }
    _setCls() { this.className = [...this._cls()].join(" "); return true; }
    set textContent(t) { this.children = []; this._text = String(t); }
    get textContent() { return this._text + this.children.map((c) => c.textContent).join(""); }
    setAttribute(k, v) { this.attrs[k] = String(v); }
    append(...nodes) { this.children.push(...nodes); }
    replaceChildren(...nodes) { this._text = ""; this.children = nodes; }
    remove() {}
    addEventListener(type, fn) { (this.listeners[type] ??= []).push(fn); }
    insertAdjacentHTML() {}
    click() { for (const fn of this.listeners.click ?? []) fn({ preventDefault() {} }); }
    find(cls) {
      if (this.className.split(" ").includes(cls)) return this;
      for (const c of this.children) { const f = c.find?.(cls); if (f) return f; }
      return null;
    }
  }
  const text = (t) => ({ textContent: t });
  const body = new Node("body");
  body.className = "playing";
  const sent = [];
  const win = {
    document: { body, createElement: (tag) => new Node(tag), createTextNode: text },
    MutationObserver: class { observe() {} },
    dareTutorial: { command: (cmd) => sent.push(cmd), keyFor: (a) => KEYS[a] ?? "" },
    localStorage: { setItem() {} },
  };
  Tutorial.mount(win);
  return { win, body, sent, find: (cls) => body.find(cls) };
}

test("the objective tracker shows the line with the player's keys, and an empty one clears it", () => {
  const { win, find } = fakePage();
  const tracker = find("tut-objective");
  assert.equal(tracker.hidden, true);
  win.foundationTutorial("~tut~ objective Shoot down the target: {gun}");
  assert.equal(tracker.hidden, false);
  assert.equal(find("tut-label").textContent, "Objective");
  const goal = find("tut-goal");
  assert.equal(goal.textContent, "Shoot down the target: Ctrl");
  assert.deepEqual(goal.children.map((c) => c.className ?? "text"), ["text", "tut-key"]);
  win.foundationTutorial("~tut~ objective");
  assert.equal(tracker.hidden, true);
  // leaving the arena clears it too
  win.foundationTutorial("~tut~ objective Fly to the beacon");
  win.foundationTutorial("");
  assert.equal(tracker.hidden, true);
});

test("the countdown shows the seconds, Go now sends ?leave, and the end takes it all down", (t) => {
  t.mock.timers.enable({ apis: ["setInterval", "setTimeout"] });
  const { win, sent, find } = fakePage();
  const box = find("tut-countdown");
  assert.equal(box.hidden, true);
  win.foundationTutorial("~tut~ objective Fly to the beacon");
  win.foundationTutorial("~tut~ countdown 10");
  assert.equal(box.hidden, false);
  assert.equal(find("tut-digits").textContent, "10");
  assert.equal(find("tut-heading").textContent, "Heading out in 10");
  t.mock.timers.tick(3000);
  assert.equal(find("tut-digits").textContent, "7");
  t.mock.timers.tick(20000);
  assert.equal(find("tut-digits").textContent, "0");
  const goNow = box.children.find((c) => c.tag === "button");
  assert.equal(goNow.textContent, "Go now");
  goNow.click();
  assert.deepEqual(sent, ["?leave"]);
  win.foundationTutorial("~tut~ end none");
  assert.equal(box.hidden, true);
  assert.equal(find("tut-objective").hidden, true);
});
