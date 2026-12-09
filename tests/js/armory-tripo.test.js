// Tripo (3D) ships in the Armory (src/Dare.Arenas/Web/wwwroot/armory-kit.js shipGenerators, tripoNext):
// offered only when the shipyard list says so, and every answer of the ship service leads somewhere.
// node --test tests/js
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const root = path.join(__dirname, "..", "..");
const ctx = { window: { addEventListener() {} }, document: { addEventListener() {} }, console, setInterval: () => 0, clearInterval() {}, setTimeout: () => 0, matchMedia: () => ({ matches: false, addEventListener() {} }) };
vm.runInNewContext(fs.readFileSync(path.join(root, "src/Dare.Arenas/Web/wwwroot/armory-kit.js"), "utf8"), ctx);
const Kit = ctx.window.ArmoryKit;
// Values from the page's own realm, as plain data (deepEqual compares prototypes).
const plain = (v) => JSON.parse(JSON.stringify(v));
const values = (items) => plain(items.map((i) => i.value));

test("3D ships are offered only when the shipyard list says the account may have them", () => {
  assert.deepEqual(values(Kit.shipGenerators(null)), ["random", "prompt"]);
  assert.deepEqual(values(Kit.shipGenerators({ tripo: false })), ["random", "prompt"]);
  assert.deepEqual(values(Kit.shipGenerators({ tripo: "yes" })), ["random", "prompt"]);
  const items = Kit.shipGenerators({ tripo: true });
  assert.deepEqual(values(items), ["random", "prompt", "tripo"]);
  assert.match(items[2].title, /paid/);
});

test("a made ship is shown", () => {
  assert.deepEqual(plain(Kit.tripoNext(true, { ok: true, sheet: "AAAA", batch: "t1", engine: "tripo" })), { sheet: "AAAA", batch: "t1" });
});

test("a ship still being made is asked for again with its token", () => {
  assert.deepEqual(plain(Kit.tripoNext(true, { ok: true, pending: true, batch: "t1" })), { wait: "t1" });
});

test("a failure the service can fix for free offers its token; others only say why", () => {
  assert.deepEqual(plain(Kit.tripoNext(false, { ok: false, message: "It didn't render.", batch: "t1" })), { error: "It didn't render.", retry: "t1" });
  assert.deepEqual(plain(Kit.tripoNext(false, { ok: false, message: "Tripo is out of credits." })), { error: "Tripo is out of credits.", retry: null });
  assert.deepEqual(plain(Kit.tripoNext(false, {})), { error: "The 3D ship didn't come out.", retry: null });
  // a 200 that is neither a sheet nor pending is not shown as a ship
  assert.equal(Kit.tripoNext(true, { ok: true }).sheet, undefined);
});
