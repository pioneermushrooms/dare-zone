// The play pages' loading screen (site/loading.js), its DOM-free half, and the markup both pages that run it
// carry: the Foundation zone's site/fly.html and Wormhole's deploy/test-zone/site/index.html.
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const Loading = require("../../site/loading.js");

const ROOT = path.join(__dirname, "../..");
const PAGES = { fly: "site/fly.html", wormhole: "deploy/test-zone/site/index.html" };
const read = (file) => fs.readFileSync(path.join(ROOT, file), "utf8");

// a page with a <template id="loader-tips">, as far as pageTips looks at it
const fakeDoc = (tips) => ({
  getElementById: (id) => (id === "loader-tips" && tips
    ? { content: { querySelectorAll: () => tips.map((html) => ({ innerHTML: html })) } } : null),
});

test("a page's own tips replace the built-in ones; none, or empty ones, leave them", () => {
  assert.deepEqual(Loading.pageTips(fakeDoc(["Type <b>?go</b>.", "  Second.  "])), ["Type <b>?go</b>.", "Second."]);
  assert.equal(Loading.pageTips(fakeDoc(null)), Loading.TIPS);
  assert.equal(Loading.pageTips(fakeDoc(["", "  "])), Loading.TIPS);
  assert.equal(Loading.pageTips(undefined), Loading.TIPS);
});

test("the warp names the arena as the page shows it, then as Enter sends it, then public", () => {
  assert.equal(Loading.arenaName("public 1", "1"), "public 1");
  assert.equal(Loading.arenaName(" duel ", ""), "duel");
  assert.equal(Loading.arenaName("", "turf"), "turf");
  assert.equal(Loading.arenaName(undefined, undefined), "public");
  assert.equal(Loading.arenaName("  ", ""), "public");
});

test("Enter back as it was, with no sign-in box up and no game, is a cancel", () => {
  const idle = { disabled: false, downloading: false, label: "Enter", signingIn: false, playing: false };
  assert.equal(Loading.cancelled(idle), true);
  // Wormhole: Enter stays pressable while its sign-in box is up; that is not a cancel until the box closes
  assert.equal(Loading.cancelled({ ...idle, signingIn: true }), false);
  // Dare: Enter is disabled while it asks; the game downloading or started is never a cancel
  assert.equal(Loading.cancelled({ ...idle, disabled: true }), false);
  assert.equal(Loading.cancelled({ ...idle, downloading: true, label: "Loading 40%" }), false);
  assert.equal(Loading.cancelled({ ...idle, label: "Loading 40%" }), false);
  assert.equal(Loading.cancelled({ ...idle, playing: true }), false);
});

test("a stage while the game is on and no warp is up opens it again; playing and prompt don't", () => {
  for (const name of ["connect", "signin", "enter", "download"]) {
    assert.equal(Loading.reopens(name, { active: false, playing: true }), true, name);
    assert.equal(Loading.reopens(name, { active: true, playing: true }), false, name);
    assert.equal(Loading.reopens(name, { active: false, playing: false }), false, name);
  }
  assert.equal(Loading.reopens("playing", { active: false, playing: true }), false);
  assert.equal(Loading.reopens("prompt", { active: false, playing: true }), false);
});

test("the line only moves forward, stays short of the next step's share, and runs out at the end", () => {
  const stages = ["game", "connect", "signin", "enter", "download"];
  let shown = 0;
  for (const [i, stage] of stages.entries()) {
    const next = Loading.STEPS[stages[i + 1]];
    const [, hi] = Loading.STEPS[stage];
    const cap = next ? hi + (next[1] - hi) * 0.5 : 0.985;
    for (let t = 0; t < 120; t += 0.05) {
      const after = Loading.advanceLine(shown, { stage, percent: null, since: t, dt: 0.05, ending: 0 });
      assert.ok(after >= shown, `${stage} at ${t}s went back`);
      assert.ok(after <= cap + 1e-9, `${stage} passed its cap`);
      shown = after;
    }
  }
  // a step's downloads say where it is; going back in bytes never takes the line back
  const at = Loading.advanceLine(0.5, { stage: "download", percent: 0, since: 0, dt: 1, ending: 0 });
  assert.ok(at >= 0.5);
  // into the arena: on to the end
  let end = 0.9;
  for (let i = 0; i < 60; i++) end = Loading.advanceLine(end, { stage: "download", percent: null, since: 0, dt: 0.05, ending: 1 });
  assert.ok(end > 0.999);
});

test("each step has the ship's preparations, none twice, and the shares cover the line in order", () => {
  let lo = 0;
  const all = new Set();
  for (const [name, [from, to, list]] of Object.entries(Loading.STEPS)) {
    assert.equal(from, lo, `${name} starts where the last ended`);
    assert.ok(to > from);
    assert.ok(list.length > 0);
    for (const p of list) { assert.ok(!all.has(p), `${p} twice`); all.add(p); }
    lo = to;
  }
  assert.equal(lo, 1);
});

test("both pages carry the loading screen's markup and load the script", () => {
  const src = read("site/loading.js");
  const ids = new Set([...src.matchAll(/\$\("(loader[a-z-]*)"\)/g)].map((m) => m[1]));
  assert.ok(ids.has("loader") && ids.has("loader-warp") && ids.has("loader-back"));
  for (const [name, file] of Object.entries(PAGES)) {
    const html = read(file);
    for (const id of ids) assert.ok(html.includes(`id="${id}"`), `${name} lacks #${id}`);
    for (const id of ["start", "start-label", "status", "destname"]) assert.ok(html.includes(`id="${id}"`), `${name} lacks #${id}`);
    assert.match(html, /<script type="module" src="\/?loading\.js(\?v=\d+)?"><\/script>/, `${name} doesn't load loading.js`);
  }
});

test("Wormhole lists its own tips, and the deploy copies loading.js in", () => {
  const html = read(PAGES.wormhole);
  const tips = /<template id="loader-tips">([\s\S]*?)<\/template>/.exec(html);
  assert.ok(tips, "no #loader-tips");
  const lines = [...tips[1].matchAll(/<p>([\s\S]*?)<\/p>/g)].map((m) => m[1]);
  assert.ok(lines.length >= 3);
  // none of the Foundation zone's own features, which Wormhole's page and client don't have
  for (const line of lines) assert.doesNotMatch(line, /Arena Editor|Graphics|Pilot<\/b> account|quirky/);
  assert.match(read("deploy/deploy-test-zone.sh"), /site\/loading\.js:loading\.js/);
});
