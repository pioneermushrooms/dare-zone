// Single icons (src/Dare.Arenas/Web/wwwroot/armory-icons.js), its DOM-free half: node --test tests/js
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const Icons = require("../../src/Dare.Arenas/Web/wwwroot/armory-icons.js");

const G = Icons.GRIDS.icons, W = G.width, H = G.height;
/** A sheet whose every pixel is `[r, g, b, 255]`. */
const sheet = (r, g = 0, b = 0) => { const a = new Uint8ClampedArray(W * H * 4); for (let k = 0; k < a.length; k += 4) a.set([r, g, b, 255], k); return a; };
const px = (rgba, x, y) => Array.from(rgba.subarray((y * W + x) * 4, (y * W + x) * 4 + 4));
/** The top-left pixel of cell i. */
const at = (i) => [(i % G.cols) * G.w, Math.floor(i / G.cols) * G.h];

test("the item icons sheet is 9 by 6 cells of 26×24, as the store says", () => {
  assert.equal(G.cols * G.w, W);
  assert.equal(G.count, (W / G.w) * (H / G.h));
  assert.ok(Icons.holdsCells("icons"));
  assert.ok(!Icons.holdsCells("bombs"));
});

test("keeping cells clears everything else to see-through", () => {
  const kept = Icons.keepCells(sheet(200), W, G, [13]);
  const [x, y] = at(13);
  assert.deepEqual(px(kept, x, y), [200, 0, 0, 255]);
  assert.deepEqual(px(kept, x + G.w - 1, y + G.h - 1), [200, 0, 0, 255]); // the cell's far corner
  assert.deepEqual(px(kept, x + G.w, y), [0, 0, 0, 0]); // the next cell
  assert.deepEqual(px(kept, x, y + G.h), [0, 0, 0, 0]); // the cell below
  assert.deepEqual(px(kept, 0, 0), [0, 0, 0, 0]);
});

test("laying single icons over a sheet changes only their cells, later on top", () => {
  const base = sheet(10);
  const gun = { rgba: Icons.keepCells(sheet(100), W, G, [13]), cells: [13] };
  const bombs = { rgba: Icons.keepCells(sheet(0, 100), W, G, [13, 23]), cells: [13, 23] };
  const out = Icons.layOver(base, W, G, [gun, bombs]);
  assert.deepEqual(px(out, ...at(13)), [0, 100, 0, 255]); // the later one wins the cell
  assert.deepEqual(px(out, ...at(23)), [0, 100, 0, 255]);
  assert.deepEqual(px(out, ...at(0)), [10, 0, 0, 255]); // the rest is the sheet underneath
  assert.deepEqual(px(out, ...at(53)), [10, 0, 0, 255]);
  assert.deepEqual(px(base, ...at(13)), [10, 0, 0, 255]); // the base itself is left alone
});

test("a cell's see-through pixels replace the sheet's: an icon goes on whole", () => {
  const patch = Icons.keepCells(sheet(100), W, G, [5]);
  const [x, y] = at(5);
  patch.set([0, 0, 0, 0], (y * W + x) * 4); // a hole in the icon
  const out = Icons.layOver(sheet(10), W, G, [{ rgba: patch, cells: [5] }]);
  assert.deepEqual(px(out, x, y), [0, 0, 0, 0]);
  assert.deepEqual(px(out, x + 1, y), [100, 0, 0, 255]);
});

test("worn single icons come in the order they were put on, of the kind asked", () => {
  const armory = {
    items: [
      { id: 1, kind: "icons", name: "Whole", cells: [] },
      { id: 2, kind: "icons", name: "Gun", cells: [13] },
      { id: 3, kind: "icons", name: "Bombs", cells: [18, 23] },
      { id: 4, kind: "bombs", name: "Plasma", cells: [] },
    ],
    patches: [3, 2, 99],
  };
  assert.deepEqual(Icons.wornPatches(armory, "icons").map((i) => i.name), ["Bombs", "Gun"]);
  assert.deepEqual(Icons.wornPatches(armory, "bombs"), []);
  assert.deepEqual(Icons.wornPatches(null, "icons"), []);
  assert.ok(Icons.wearing(armory, armory.items[1]));
  assert.ok(!Icons.wearing(armory, armory.items[0]));
  assert.ok(Icons.isPatch(armory.items[1]));
  assert.ok(!Icons.isPatch(armory.items[0]));
  assert.ok(!Icons.isPatch({ id: 5, kind: "icons" })); // listed before single icons existed
});

test("single icons are named after their icon", () => {
  const names = ["Guns level 1", "Guns level 2"];
  assert.equal(Icons.describe([1], names), "Guns level 2");
  assert.equal(Icons.describe([0, 1], names), "2 icons");
  assert.equal(Icons.describe([7], names), "1 icon");
  assert.equal(Icons.suggestName([1], names), "My guns level 2");
  assert.equal(Icons.suggestName([0, 1], names), "My 2 icons");
});
