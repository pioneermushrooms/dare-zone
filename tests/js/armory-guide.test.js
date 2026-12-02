// Use a reference (src/Dare.Arenas/Web/wwwroot/armory-kit.js guidedBy): which kinds may guide which must
// match what the ship service accepts (ships/palettes.py guided_by), or the picker offers pictures the
// server refuses. node --test tests/js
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

/** The frozensets SPRITES, EFFECTS and TILES in palettes.py, as arrays. */
function pythonSets() {
  const py = fs.readFileSync(path.join(root, "ships/palettes.py"), "utf8");
  const out = {};
  for (const name of ["SPRITES", "EFFECTS", "TILES"]) {
    const m = py.match(new RegExp(`^${name} = frozenset\\(\\{([^}]*)\\}\\)`, "m"));
    assert.ok(m, name);
    out[name] = [...m[1].matchAll(/"(\w+)"/g)].map((x) => x[1]).sort();
  }
  return out;
}
const sorted = (a) => [...a].sort();

test("the picker's rules are the ship service's", () => {
  const { SPRITES, EFFECTS, TILES } = pythonSets();
  for (const k of SPRITES) assert.deepEqual(sorted(Kit.guidedBy(k)), SPRITES, k);
  for (const k of EFFECTS) assert.deepEqual(sorted(Kit.guidedBy(k)), sorted([...EFFECTS, ...SPRITES]), k);
  for (const k of TILES) assert.deepEqual(sorted(Kit.guidedBy(k)), sorted([...TILES, ...SPRITES]), k);
});

test("its own kind comes first; ship slots count as ships; fonts, digits and the HUD take none", () => {
  assert.equal(Kit.guidedBy("bombs")[0], "bombs");
  assert.ok(Kit.guidedBy("bombs").includes("ship"));
  assert.ok(Kit.guidedBy("ship").includes("bombs"));
  assert.equal(Kit.guidedBy("ship3")[0], "ship");
  assert.ok(Kit.guidedBy("explode2").includes("bombs"));
  assert.ok(!Kit.guidedBy("bombs").includes("explode2"));
  for (const k of ["engyfont", "tallfont", "icons", "colors", "tileset", "banner", "hlthbar"]) assert.equal(Kit.guidedBy(k).length, 0, k);
});
