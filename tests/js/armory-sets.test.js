// Armory sets (src/Dare.Arenas/Web/wwwroot/armory-sets.js), its DOM-free half: node --test tests/js
"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const Sets = require("../../src/Dare.Arenas/Web/wwwroot/armory-sets.js");

const SETS = [{ id: 7, name: "Money" }, { id: 8, name: "Gold" }];
const ITEMS = [
  { id: 1, kind: "bullets", name: "Coins", set: 7, setPos: 3 },
  { id: 2, kind: "bombs", name: "Money bags", set: 7, setPos: 1 },
  { id: 3, kind: "bombs", name: "Plasma", set: 0, setPos: 0 },
  { id: 4, kind: "bombs", name: "Piggy bank", set: 7, setPos: 5 },
  { id: 5, kind: "banner", name: "Dollar", set: 7, setPos: 6 },
];
const SHIPS = [
  { id: 10, name: "Gold ship", set: 7, setPos: 2 },
  { id: 11, name: "Vault", set: 7, setPos: 4 },
  { id: 12, name: "Other", set: 8, setPos: 1 },
];
const LABELS = { bullets: "Bullets", bombs: "Bombs", banner: "Banner" };

test("a picture says which set it is part of", () => {
  assert.equal(Sets.partOf(SETS, 7), "Part of set: Money");
  assert.equal(Sets.partOf(SETS, 0), "");
  assert.equal(Sets.partOf(SETS, 99), "");
  assert.equal(Sets.partOf(undefined, 7), "");
});

test("members come in the order they were put in, items and ships together", () => {
  const list = Sets.members(7, ITEMS, SHIPS);
  assert.deepEqual(list.map((m) => m.name), ["Money bags", "Gold ship", "Coins", "Vault", "Piggy bank", "Dollar"]);
  assert.deepEqual(list.map((m) => m.what), ["item", "ship", "item", "ship", "item", "item"]);
  assert.equal(Sets.counts(ITEMS, SHIPS).get(7), 6);
  assert.equal(Sets.counts(ITEMS, SHIPS).get(8), 1);
});

test("ships default to ship 1, 2... in the order they were put in", () => {
  const slots = Sets.defaultShipSlots(Sets.members(7, ITEMS, SHIPS));
  assert.deepEqual([...slots], [[10, 1], [11, 2]]);
});

const own = (env) => ({
  label: (k) => LABELS[k],
  usable: () => true,
  wornItem: () => null,
  wornShip: () => null,
  ...env,
});

test("the plan lists what each picture replaces, and what is already on", () => {
  const list = Sets.members(7, ITEMS, SHIPS);
  const p = Sets.plan(list, Sets.defaultShipSlots(list), own({
    wornItem: (k) => (k === "bombs" ? { id: 3, name: "Plasma" } : k === "bullets" ? { id: 1, name: "Coins" } : null),
    wornShip: (n) => (n === 2 ? { id: 99, name: "Old Javelin" } : null),
  }));
  assert.equal(p.error, "");
  const by = Object.fromEntries(p.steps.map((s) => [s.member.name, s]));
  assert.equal(by["Money bags"].replaces, "Plasma");
  assert.equal(by["Coins"].same, true);
  assert.equal(by["Coins"].replaces, "");
  assert.equal(by["Gold ship"].where, "Warbird");
  assert.equal(by["Gold ship"].replaces, "");
  assert.equal(by["Vault"].where, "Javelin");
  assert.equal(by["Vault"].replaces, "Old Javelin");
  // a second picture of one kind is left out: the first one put in is the set's
  assert.deepEqual(p.skipped.map((k) => k.member.name), ["Piggy bank"]);
  assert.match(p.skipped[0].why, /Money bags/);
});

test("two ships on one ship is an error; a ship left out is skipped", () => {
  const list = Sets.members(7, ITEMS, SHIPS);
  assert.match(Sets.plan(list, new Map([[10, 3], [11, 3]]), own()).error, /both on the Spider/);
  const p = Sets.plan(list, new Map([[10, 0], [11, 4]]), own());
  assert.equal(p.error, "");
  assert.ok(p.skipped.some((k) => k.member.name === "Gold ship"));
  assert.equal(p.steps.find((s) => s.member.name === "Vault").slot, 4);
});

test("on an arena, what it doesn't have is left out with why", () => {
  const list = Sets.members(7, ITEMS, SHIPS);
  const p = Sets.plan(list, Sets.defaultShipSlots(list), own({
    usable: (k) => (k === "banner" ? "arenas don't have this" : true),
    wornItem: (k) => (k === "bullets" ? { name: "this arena's own bullets" } : null),
  }));
  assert.ok(p.skipped.some((k) => k.member.name === "Dollar" && k.why === "arenas don't have this"));
  assert.equal(p.steps.find((s) => s.member.name === "Coins").replaces, "this arena's own bullets");
});

test("single icons go over the sheet: they don't take the kind's place, and replace only worn icons they share", () => {
  const items = [
    { id: 20, kind: "icons", name: "Gold set icons", set: 9, setPos: 1, cells: [] },
    { id: 21, kind: "icons", name: "Gold gun", set: 9, setPos: 2, cells: [13] },
    { id: 22, kind: "icons", name: "Gold bombs", set: 9, setPos: 3, cells: [23, 18] },
    { id: 23, kind: "icons", name: "Other gun", set: 9, setPos: 4, cells: [13, 30] },
  ];
  const list = Sets.members(9, items, []);
  assert.deepEqual(list.find((m) => m.id === 21).cells, [13]);
  assert.equal(list.find((m) => m.id === 20).cells, undefined); // a whole sheet
  const p = Sets.plan(list, new Map(), {
    label: () => "Item icons", usable: () => true, wornShip: () => null,
    wornItem: () => ({ id: 5, name: "Old icons" }),
    wornPatches: () => [{ id: 6, name: "Silver gun", cells: [13] }, { id: 22, name: "Gold bombs", cells: [18, 23] }, { id: 7, name: "Key", cells: [45] }],
  });
  assert.equal(p.error, "");
  assert.deepEqual(p.steps.map((s) => s.member.name), ["Gold set icons", "Gold gun", "Gold bombs"]); // the sheet first
  const by = Object.fromEntries(p.steps.map((s) => [s.member.name, s]));
  assert.equal(by["Gold set icons"].replaces, "Old icons");
  assert.equal(by["Gold gun"].replaces, "Silver gun"); // not the whole sheet, nor the key
  assert.equal(by["Gold gun"].over, true);
  assert.equal(by["Gold gun"].where, "Over item icons");
  assert.equal(by["Gold bombs"].same, true);
  assert.deepEqual(p.skipped.map((k) => [k.member.name, k.why]), [["Other gun", "Gold gun is the set's icon there"]]);
});
