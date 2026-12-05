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
function fakePage(opts = {}) {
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
  Node.prototype.all = function (pred, out = []) {
    if (pred(this)) out.push(this);
    for (const c of this.children) c.all?.(pred, out);
    return out;
  };
  const text = (t) => ({ textContent: t });
  const body = new Node("body");
  body.className = opts.playing === false ? "" : "playing";
  const sent = [];
  const storage = () => {
    const m = new Map();
    return { m, getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), removeItem: (k) => m.delete(k) };
  };
  const fetched = [];
  const assigned = [];
  const started = [];
  const loaderArena = new Node("h2");
  loaderArena._text = "public";
  const win = {
    document: { body, createElement: (tag) => new Node(tag), createTextNode: text,
      getElementById: (id) => (id === "loader-arena" ? loaderArena : null) },
    MutationObserver: class { observe() {} },
    dareTutorial: { command: (cmd) => sent.push(cmd), keyFor: (a) => KEYS[a] ?? "" },
    localStorage: storage(),
    sessionStorage: storage(),
    location: { assign: (url) => assigned.push(url) },
    foundationArenaRows: () => opts.rows ?? [],
    dareStartTraining: async (...args) => { started.push(args); },
  };
  if (opts.fetch) {
    win.fetch = async (url, init = {}) => {
      fetched.push({ url, init });
      const answer = opts.fetch(url, init);
      if (answer instanceof Error) throw answer;
      const { status = 200, body: data = "" } = answer ?? { status: 404 };
      return { ok: status >= 200 && status < 300, status, json: async () => JSON.parse(data), text: async () => String(data),
        arrayBuffer: async () => new Uint8Array([...String(data)].map((c) => c.charCodeAt(0))).buffer };
    };
  }
  Tutorial.mount(win);
  const buttonNamed = (label) => body.all((n) => n.tag === "button" && n.textContent === label)[0];
  return { win, body, sent, fetched, assigned, started, loaderArena, find: (cls) => body.find(cls), buttonNamed };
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

// ---- the offline training ----------------------------------------------------------------------
test("a newcomer is a guest this browser hasn't trained, or an account the site says never played", () => {
  assert.equal(Tutorial.isNewcomer({ localDone: false, profile: null }), true);
  assert.equal(Tutorial.isNewcomer({ localDone: true, profile: null }), false);
  assert.equal(Tutorial.isNewcomer({ localDone: false, profile: { name: "Rook", tutorialDone: false } }), true);
  assert.equal(Tutorial.isNewcomer({ localDone: false, profile: { name: "Rook", tutorialDone: true } }), false);
  // a site that doesn't say: done
  assert.equal(Tutorial.isNewcomer({ localDone: false, profile: { name: "Rook" } }), false);
  assert.equal(Tutorial.isNewcomer({ localDone: true, profile: { name: "Rook", tutorialDone: false } }), false);
});

test("the keycap strip shows the player's own keys, each action once", () => {
  assert.deepEqual(Tutorial.keycaps(["gun", "bomb", "gun"], keyFor), [{ action: "gun", key: "Ctrl" }, { action: "bomb", key: "Tab" }]);
  assert.deepEqual(Tutorial.keycaps(["repel"], keyFor), [{ action: "repel", key: "Shift+Ctrl" }]);
  // no answer from the game: the action's name
  assert.deepEqual(Tutorial.keycaps(["warp"], keyFor), [{ action: "warp", key: "warp" }]);
  assert.deepEqual(Tutorial.keycaps(["gun"], () => { throw new Error("no game"); }), [{ action: "gun", key: "gun" }]);
  assert.deepEqual(Tutorial.keycaps(["<b>", ""], keyFor), []);
  assert.deepEqual(Tutorial.keycaps(undefined, keyFor), []);
});

test("the step dots: done, now, next", () => {
  assert.deepEqual(Tutorial.stepDots(3, 5), ["done", "done", "now", "next", "next"]);
  assert.deepEqual(Tutorial.stepDots(1, 1), ["now"]);
  assert.equal(Tutorial.stepDots(1, 20).length, 20);
});

test("Fly in Foundation goes to the busiest open arena, or the arena list when nobody is on", () => {
  const rows = [
    { value: "", name: "public", players: 3, mine: false },
    { value: "duel 2", name: "duel 2", players: 9, mine: false }, // not a name ?go takes
    { value: "duel", name: "duel", players: 5, mine: false },
    { value: "#training2", name: "#training2", players: 40, mine: false },
    { value: "#mine", name: "#mine", players: null, mine: true },
  ];
  assert.equal(Tutorial.flyUrl(rows), "/fly.html?arena=duel&enter=1");
  assert.equal(Tutorial.flyUrl([{ value: "", name: "public", players: 2, mine: false }]), "/fly.html?arena=&enter=1");
  assert.equal(Tutorial.flyUrl([{ value: "#lounge", name: "#lounge", players: 1, mine: false }]), "/fly.html?arena=%23lounge&enter=1");
  assert.equal(Tutorial.flyUrl([{ value: "", name: "public", players: 0, mine: false }]), "/fly.html");
  assert.equal(Tutorial.flyUrl(undefined), "/fly.html");
});

test("the training's hint lines read the same as the game sends them", () => {
  assert.deepEqual(Tutorial.parseHint("~tut~ steps 8 20 THE AMBUSH"), { kind: "steps", step: 8, of: 20, act: "THE AMBUSH" });
  assert.deepEqual(Tutorial.parseHint("~tut~ steps 1 20"), { kind: "steps", step: 1, of: 20, act: "" });
  assert.deepEqual(Tutorial.parseHint("~tut~ keys left right"), { kind: "keys", actions: ["left", "right"] });
  assert.deepEqual(Tutorial.parseHint("~tut~ keys"), { kind: "keys", actions: [] });
  assert.deepEqual(Tutorial.parseHint("~tut~ finished"), { kind: "finished" });
  assert.deepEqual(Tutorial.parseHint("~tut~ welcome"), { kind: "welcome" });
  assert.deepEqual(Tutorial.parseHint("~tut~ offline"), { kind: "offline" });
  for (const junk of ["~tut~ steps", "~tut~ steps 0 20 X", "~tut~ steps 21 20 X", "~tut~ steps a b", "~tut~ finished now", "~tut~ offline x"]) {
    assert.equal(Tutorial.parseHint(junk), null, junk);
  }
});

const FILES = { "/tutorial/script.json": '{"steps":[]}', "/tutorial/training.lvl": "BM", "/tutorial/settings.json": '{"Warbird:InitialEnergy":1200}' };
const site = (me, done = { status: 200, body: '{"ok":true}' }) => (url, init) => {
  if (url === "/account/api/me") return me ? { body: JSON.stringify(me) } : { status: 401, body: "{}" };
  if (url === "/arena/api/tutorial/done" && init.method === "POST") return done;
  if (url in FILES) return { body: FILES[url] };
  return { status: 404 };
};
const tick = () => new Promise((resolve) => setImmediate(resolve));

test("a newcomer's Play shows the welcome card, and START TRAINING starts the training with its three files", async () => {
  const page = fakePage({ playing: false, fetch: site(null) });
  const gate = page.win.foundationTrainingGate();
  await tick();
  const card = page.find("tut-welcome");
  assert.equal(page.find("tut-shade").hidden, false);
  assert.equal(page.find("tut-title").textContent, "WELCOME, PILOT");
  assert.equal(page.find("tut-who").textContent, "VEX — WING LEADER");
  assert.equal(card.find("tut-line").textContent, "Five minutes of training before you fly. Vex is waiting.");
  assert.ok(page.buttonNamed("Skip, I've played before"));
  page.buttonNamed("START TRAINING").click();
  assert.equal(await gate, "train");
  assert.equal(page.find("tut-shade").hidden, true);
  assert.deepEqual(page.fetched.map((f) => f.url).filter((u) => u.startsWith("/tutorial/")), Tutorial.TRAINING_FILES);
  assert.equal(page.started.length, 1);
  const [script, level, settings] = page.started[0];
  assert.equal(script, FILES["/tutorial/script.json"]);
  assert.ok(level instanceof Uint8Array);
  assert.deepEqual([...level], [66, 77]);
  assert.equal(settings, FILES["/tutorial/settings.json"]);
  // the loading screen (opened on Enter, naming the picked arena) says where the pilot is going
  assert.equal(page.loaderArena.textContent, "training");
  assert.equal(page.find("tut-skipall").hidden, false);
  assert.equal(page.find("tut-skipall").textContent, "Skip tutorial →");
});

test("a guest's Skip, I've played before marks this browser done, asks the site nothing, and flies", async () => {
  const page = fakePage({ playing: false, fetch: site(null) });
  const gate = page.win.foundationTrainingGate();
  await tick();
  page.buttonNamed("Skip, I've played before").click();
  assert.equal(await gate, "play");
  assert.equal(page.win.localStorage.getItem(Tutorial.DONE_KEY), "1");
  // the zone hears it from the first signed-in pilot to fly in
  assert.equal(page.win.localStorage.getItem(Tutorial.UNRECORDED_KEY), "1");
  assert.equal(page.fetched.some((f) => f.url === "/arena/api/tutorial/done"), false);
  assert.equal(page.started.length, 0);
});

test("an account's Skip marks the person done on the site", async () => {
  const page = fakePage({ playing: false, fetch: site({ name: "Rook", tutorialDone: false }) });
  const gate = page.win.foundationTrainingGate();
  await tick();
  page.buttonNamed("Skip, I've played before").click();
  assert.equal(await gate, "play");
  const post = page.fetched.find((f) => f.url === "/arena/api/tutorial/done");
  assert.equal(post.init.method, "POST");
  assert.equal(post.init.headers["X-Requested-With"], "dare-arena");
  assert.equal(post.init.credentials, "same-origin");
  assert.equal(page.win.localStorage.getItem(Tutorial.DONE_KEY), "1");
  assert.equal(page.win.localStorage.getItem(Tutorial.UNRECORDED_KEY), null);
});

test("the site failing to record it is no matter: the zone is told on the way in instead", async () => {
  for (const done of [{ status: 500, body: "{}" }, new Error("offline")]) {
    const page = fakePage({ playing: false, fetch: site({ name: "Rook", tutorialDone: false }, done) });
    const gate = page.win.foundationTrainingGate();
    await tick();
    page.buttonNamed("Skip, I've played before").click();
    assert.equal(await gate, "play");
    assert.equal(page.win.localStorage.getItem(Tutorial.DONE_KEY), "1");
    assert.equal(page.win.localStorage.getItem(Tutorial.UNRECORDED_KEY), "1");
  }
});

test("no card for a pilot who has played, or a browser that has trained", async () => {
  for (const me of [{ name: "Ace", tutorialDone: true }, { name: "Ace" }]) {
    const page = fakePage({ playing: false, fetch: site(me) });
    assert.equal(await page.win.foundationTrainingGate(), "play");
    assert.equal(page.find("tut-shade").hidden, true);
  }
  const page = fakePage({ playing: false, fetch: site(null) });
  page.win.localStorage.setItem(Tutorial.DONE_KEY, "1");
  assert.equal(await page.win.foundationTrainingGate(), "play");
  assert.equal(page.fetched.some((f) => f.url === "/account/api/me"), false);
});

test("a training that can't start (a file missing) falls back to flying", async () => {
  const page = fakePage({ playing: false, fetch: (url, init) => (url === "/tutorial/training.lvl" ? { status: 404 } : site(null)(url, init)) });
  const warn = console.warn;
  console.warn = () => {};
  try {
    const gate = page.win.foundationTrainingGate();
    await tick();
    page.buttonNamed("START TRAINING").click();
    assert.equal(await gate, "play");
  } finally { console.warn = warn; }
  assert.equal(page.started.length, 0);
  assert.equal(page.find("tut-skipall").hidden, true);
});

async function inTraining(opts = {}) {
  const page = fakePage({ fetch: site(opts.me ?? null), rows: opts.rows });
  page.win.sessionStorage.setItem(Tutorial.TRAIN_KEY, "1"); // straight in, no card
  assert.equal(await page.win.foundationTrainingGate(), "train");
  return page;
}

test("in the training: step dots and act title, the step's keys on big keycaps, the objective dim under them", async () => {
  const page = await inTraining();
  const { win, find } = page;
  win.foundationTutorial("~tut~ steps 3 20 CONTROLS");
  assert.equal(find("tut-steps").hidden, false);
  assert.equal(find("tut-act").textContent, "CONTROLS");
  const dots = find("tut-dots").children.map((d) => d.className);
  assert.equal(dots.length, 20);
  assert.deepEqual(dots.slice(0, 4), ["tut-dot done", "tut-dot done", "tut-dot now", "tut-dot next"]);
  win.foundationTutorial("~tut~ keys gun afterburner");
  assert.equal(find("tut-keys").hidden, false);
  assert.deepEqual(find("tut-caps").children.map((c) => c.find("tut-bigkey").textContent), ["Ctrl", "Shift"]);
  win.foundationTutorial("~tut~ objective Shoot down the target: {gun}");
  assert.equal(find("tut-keysgoal").textContent, "Shoot down the target: Ctrl");
  // the objective is under the keycaps now, not on Vex's box
  assert.equal(find("tut-objective").hidden, true);
  // a step with no key: just the objective
  win.foundationTutorial("~tut~ keys");
  assert.equal(find("tut-caps").children.length, 0);
  assert.equal(find("tut-keys").hidden, false);
  win.foundationTutorial("~tut~ objective");
  assert.equal(find("tut-keys").hidden, true);
  // Vex's box still talks
  win.foundationTutorial("~tut~ say 3/20 Hello");
  assert.equal(find("tut-box").hidden, false);
});

test("finished shows the end card; Train again restarts, Fly in Foundation marks done and flies to the busiest arena", async () => {
  const rows = [{ value: "", name: "public", players: 1, mine: false }, { value: "duel", name: "duel", players: 4, mine: false }];
  const page = await inTraining({ me: { name: "Rook", tutorialDone: false }, rows });
  const { win, find } = page;
  const end = find("tut-end");
  win.foundationTutorial("~tut~ countdown 10");
  win.foundationTutorial("~tut~ finished");
  assert.equal(find("tut-countdown").hidden, true);
  assert.equal(end.find("tut-title").textContent, "You're ready, rookie.");
  const shade = page.body.all((n) => n.className === "tut-shade" && n.children.includes(end))[0];
  assert.equal(shade.hidden, false);
  page.buttonNamed("Train again").click();
  assert.deepEqual(page.sent, ["again"]);
  assert.equal(shade.hidden, true);
  win.foundationTutorial("~tut~ finished");
  page.buttonNamed("Fly in Foundation").click();
  await tick(); await tick();
  assert.ok(page.fetched.some((f) => f.url === "/arena/api/tutorial/done" && f.init.method === "POST"));
  assert.equal(win.localStorage.getItem(Tutorial.DONE_KEY), "1");
  assert.deepEqual(page.assigned, ["/fly.html?arena=duel&enter=1"]);
});

test("Skip tutorial marks a guest done in this browser and goes to Play", async () => {
  const page = await inTraining();
  page.buttonNamed("Skip tutorial →").click();
  await tick(); await tick();
  assert.equal(page.win.localStorage.getItem(Tutorial.DONE_KEY), "1");
  assert.equal(page.fetched.some((f) => f.url === "/arena/api/tutorial/done"), false);
  assert.deepEqual(page.assigned, [Tutorial.PLAY_URL]);
});

test("the training's end (Leave in Vex's box) marks done and goes to Play", async () => {
  const page = await inTraining({ me: { name: "Rook", tutorialDone: false } });
  page.win.foundationTutorial("~tut~ end none");
  await tick(); await tick();
  assert.equal(page.win.localStorage.getItem(Tutorial.DONE_KEY), "1");
  assert.ok(page.fetched.some((f) => f.url === "/arena/api/tutorial/done"));
  assert.deepEqual(page.assigned, [Tutorial.PLAY_URL]);
});

test("online, the zone's offline hint (?tutorial typed) reloads into the training", () => {
  const page = fakePage({ fetch: site(null) });
  page.win.foundationTutorial("~tut~ offline");
  assert.equal(page.win.sessionStorage.getItem(Tutorial.TRAIN_KEY), "1");
  assert.deepEqual(page.assigned, [Tutorial.PLAY_URL]);
});

// The page's layout over the game (site/tutorial.css): read as text, there being no layout engine here.
test("the training's overlays keep clear of the HUD and line up with Vex's box", () => {
  const css = require("node:fs").readFileSync(require("node:path").join(__dirname, "../../site/tutorial.css"), "utf8");
  const rule = (selector) => {
    const m = css.match(new RegExp(`^\\${selector} \\{([^}]*)\\}`, "m"));
    assert.ok(m, `${selector} has a rule`);
    return m[1];
  };
  // the step dots start below the game's energy bar (its frame is 28 px tall at the usual HUD size)
  const top = Number(rule(".tut-steps").match(/(?:^|[\s;])top:\s*(\d+)px/)[1]);
  assert.ok(top >= 32, `the dots start at ${top}px, on the energy bar`);
  // the objective popup's bottom edge is the box's: the same --tut-bottom, beside the box and left of the radar
  assert.match(rule(".tut"), /bottom:\s*var\(--tut-bottom\)/);
  const keys = rule(".tut-keys");
  assert.match(keys, /bottom:\s*var\(--tut-bottom\)/);
  assert.match(keys, /left:\s*calc\(32px \+ var\(--tut-width\)\)/);
  assert.match(keys, /right:\s*calc\(100vw \/ 6/);
  // Vex and the training's HUD stay under the loading screen's warp until it opens onto the game
  assert.match(css, /body\.loading-game \.tut, body\.loading-game \.tut-hud \{ visibility: hidden; \}/);
});

test("the home page's enter=1 presses Enter only once tutorial.js can answer whether to train", () => {
  const html = require("node:fs").readFileSync(require("node:path").join(__dirname, "../../site/fly.html"), "utf8");
  const from = html.indexOf("(function () {\n  var q = new URLSearchParams(location.search);");
  const code = html.slice(from, html.indexOf("})();", from) + 5);
  assert.ok(from > 0 && code.includes('q.get("enter")'));
  let tick = null;
  let clicks = 0;
  const button = { disabled: false, click: () => { clicks++; } };
  const ctx = {
    URLSearchParams, location: { search: "?enter=1", pathname: "/fly.html", hash: "" },
    history: { replaceState() {} },
    document: { getElementById: (id) => (id === "start" ? button : null) },
    setInterval: (fn) => { tick = fn; return 1; }, clearInterval: () => { tick = null; },
  };
  ctx.window = ctx;
  ctx.foundationSignIn = () => {};
  require("node:vm").runInNewContext(code, ctx);
  for (let i = 0; i < 5; i++) tick();
  assert.equal(clicks, 0, "not before the training gate is there");
  ctx.foundationTrainingGate = async () => "play";
  tick();
  assert.equal(clicks, 1);
  assert.equal(tick, null);
});

test("?tutorial's reload: the loading screen says training at once, before the files are fetched", async () => {
  let release;
  const page = fakePage({ playing: false, fetch: (url) => (url.startsWith("/tutorial/") ? undefined : site(null)(url)) });
  page.win.sessionStorage.setItem(Tutorial.TRAIN_KEY, "1");
  page.win.fetch = () => new Promise((r) => { release = r; });
  void page.win.foundationTrainingGate();
  assert.equal(page.loaderArena.textContent, "training");
  release?.({ ok: false, status: 500 });
});
