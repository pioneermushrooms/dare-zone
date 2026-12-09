// Game mode graphics, with no DOM: which graphics each objective uses (its slots), the owner's pick for each
// (data.graphics), and what Apply does with them. Shared by the Game mode tab and node tests.
// A slot is either a game graphic the arena replaces (flag, powerball, goal: the Graphics tab's own call) or a
// map object (an LVZ picture the mode places on the map, AccountStore's MapObjectFile).
// A pick: { from: "stock" } (the game's own, or the slot's stock object), { from: "mine", id, name } (an item of the
// picker's Armory) or { from: "foundry", id, name } (a Foundry item, anyone's to use).
"use strict";

(function (root, factory) {
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GameModeGraphics = api;
})(typeof self !== "undefined" ? self : this, () => {
  const ARMORY_SHEET = "/account/api/armory/sheet?id=";
  const FOUNDRY_IMAGE = "/account/api/gallery/image?id=";
  const STOCK_ART = "/arena/gamemode-art/";

  /** Every slot: id, label, type (graphic or object), the Armory and Foundry kind it takes, the objectives that use it. */
  const SLOTS = [
    { id: "flag", label: "Flag", type: "graphic", kind: "flag", objectives: ["carryall", "ownall", "rabbit", "turf", "ctf"],
      hint: "The flags on the map and on a carrier." },
    { id: "powerb", label: "Ball", type: "graphic", kind: "powerb", objectives: ["powerball"], hint: "The powerball." },
    { id: "goal", label: "Goal", type: "graphic", kind: "goal", objectives: ["powerball"], hint: "The goal tiles." },
    { id: "beacon", label: "Beacon", type: "object", kind: "object", objectives: ["escort"], stock: "escort-beacon.bmp",
      hint: "The beacon the attackers push along the route." },
  ];

  const find = (id) => SLOTS.find((s) => s.id === id) || null;
  /** The slots `game` (its objective) uses, in table order; none without a game. */
  const slotsFor = (game) => (game ? SLOTS.filter((s) => s.objectives.includes(game.objective)) : []);

  const goodId = (v) => Number.isSafeInteger(v) && v > 0;
  /** One pick made safe: a known source, a positive id for mine and foundry, a short name; else stock. */
  function cleanPick(p) {
    if (!p || typeof p !== "object") return { from: "stock" };
    if ((p.from === "mine" || p.from === "foundry") && goodId(p.id))
      return { from: p.from, id: p.id, name: String(p.name ?? "").slice(0, 40) };
    return { from: "stock" };
  }

  /** Picks for the slots `game` uses, every one present (stock when not picked); picks for other slots are dropped. */
  function normalise(graphics, game) {
    const out = {};
    for (const s of slotsFor(game)) out[s.id] = cleanPick(graphics && graphics[s.id]);
    return out;
  }

  /** Where a pick's picture is: the Armory, the Foundry, or for stock the slot's stock object (null: the game's own). */
  function url(slot, pick) {
    const p = cleanPick(pick);
    if (p.from === "mine") return ARMORY_SHEET + p.id;
    if (p.from === "foundry") return FOUNDRY_IMAGE + p.id;
    return slot.stock ? STOCK_ART + slot.stock : null;
  }

  /** How a pick reads on the card. */
  function describe(slot, pick) {
    const p = cleanPick(pick);
    if (p.from === "mine") return `${p.name || slot.label}, from your Armory`;
    if (p.from === "foundry") return `${p.name || slot.label}, from the Foundry`;
    return slot.stock ? "The stock one" : "The game's own";
  }

  /**
   * What Apply does: each game-graphic slot picked from the Armory or the Foundry is set on the arena
   * ({ slot, name, url, from }); stock leaves the arena's graphic as it is. Map objects are placed by the
   * mode itself, not here.
   */
  function applyPlan(graphics, game) {
    const picks = normalise(graphics, game);
    return slotsFor(game).filter((s) => s.type === "graphic" && picks[s.id].from !== "stock")
      .map((s) => ({ slot: s.id, name: s.kind, url: url(s, picks[s.id]), from: picks[s.id].from }));
  }

  // ---- Escort: applying the mode puts its beacon on the map and runs its script ------------------------------------------
  /** What applying an Escort game mode adds to the arena: its own .lvz (the beacon) and its own script, beside the owner's. */
  const ESCORT = { lvz: "escort.lvz", script: "escort", beaconId: 31000, template: "/arena/script-examples/escort.lua" };

  /** Route point 1 (the lowest Order) of the map's labels, in pixels at its tile's middle; null without route points. */
  function routeStart(labels) {
    const route = (Array.isArray(labels) ? labels : []).filter((l) => l.kind === "route" && l.x >= 0 && l.y >= 0)
      .sort((a, b) => (a.index ?? 0) - (b.index ?? 0));
    return route.length ? { x: route[0].x * 16 + 8, y: route[0].y * 16 + 8 } : null;
  }

  /** The Escort template for this beacon: its object id, and half its frame so it sits centred on the route. */
  function escortScript(template, half, id = ESCORT.beaconId) {
    return String(template)
      .replace(/^local BEACON = \d+/m, `local BEACON = ${id}`)
      .replace(/^local HALF = \d+/m, `local HALF = ${Math.max(0, Math.round(half))}`);
  }

  /**
   * The .lvz with the beacon: one image (a strip of `frames` square frames of `size` pixels, a tenth of a second each) and
   * one map object showing it, centred on `at` (pixels). `Lvz` is lvz.js; `file` and `bytes` the LVZ-ready picture.
   */
  function escortLvz(Lvz, { file, bytes, frames, size, at, id = ESCORT.beaconId }) {
    const lvz = Lvz.blank();
    Lvz.putFile(lvz, file, bytes);
    lvz.images.push({ file, cols: frames, rows: 1, time: frames * 10 });
    const half = Math.round(size / 2);
    lvz.objects.push(Lvz.newObject({ id, x: Math.max(0, at.x - half), y: Math.max(0, at.y - half), image: 0 }));
    return lvz;
  }

  /**
   * What applying Escort uploads, from the map's labels, the beacon picked (its file bytes: the stock BMP, or an Armory or
   * Foundry PNG) and the template: { lvz (bytes of escort.lvz), source (the "escort" script) }, or { error } (a sentence).
   * `toBmp(bytes)` makes a PNG LVZ-ready (lvz.js keyedBmpOf in the browser).
   */
  async function escortSetup(Lvz, { labels, bytes, template, toBmp }) {
    const at = routeStart(labels);
    if (!at) return { error: "the map has no Escort route points (map editor, Labels)." };
    const strip = Lvz.stripFrames(bytes), size = Lvz.imageSize(bytes);
    if (!strip || !size) return { error: "the beacon isn't a strip of square frames." };
    const bmp = bytes[0] === 0x42 && bytes[1] === 0x4d ? bytes : await toBmp(bytes);
    const lvz = escortLvz(Lvz, { file: "escort-beacon.bmp", bytes: bmp, frames: strip.cols, size: size.h, at });
    return { lvz: await Lvz.write(lvz), source: escortScript(template, size.h / 2) };
  }

  return { SLOTS, find, slotsFor, cleanPick, normalise, url, describe, applyPlan, ESCORT, routeStart, escortScript, escortLvz, escortSetup };
});
