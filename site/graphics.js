// The in-game Armory overlay (in the game: Esc then G, or F8), laid out as the Armory page
// (/account/armory): a group per kind, each with its own Upload and Generate, then its cards: the
// game's own picture (Default) first, then the pilot's; the one worn says so. Tabs (graphics-other.js):
//   Ships: the shipyard, worn on the ship picked in the bar above (1 Warbird … 8 Shark).
//   Weapons: bullets, bombs, mines, shrapnel, repel, rocket; the bar picks Every ship or one ship
//     (bullets, bombs, mines and shrapnel can wear one just for that ship's shots).
//   Items & effects: everything else the Armory keeps, by section (Items, Effects, Map art, Screen, HUD, Banners).
// Cards, type grids, Watch it fly, the opened card, the cell editor, the drawing popup and the new
// picture's preview come from /account/armory-kit.js (window.ArmoryKit), the same as the Armory page.
// Wearing reaches the game at once through graphics-armory.js. Text goes in with textContent only.
import { SHIPS, ACCT, HEADERS, shipUrl, itemUrl, stockUrl, holdsCells, getJson, postJson, bytesOf, wearKind, wearShip } from "./graphics-armory.js?v=31";
import { noteSets, partOf } from "./graphics-sets.js?v=3";

const Kit = () => window.ArmoryKit, Icons = () => window.ArmoryIcons, Sets = () => window.ArmorySets;
const $ = (id) => document.getElementById(id);
const dialog = $("graphics");
const gen = $("gfx-gen");
const el = (tag, props, ...kids) => {
  const e = document.createElement(tag);
  if (props) for (const [k, v] of Object.entries(props)) { if (k === "text") e.textContent = v; else if (k === "class") e.className = v; else e.setAttribute(k, v); }
  for (const k of kids) if (k != null) e.append(k);
  return e;
};
// Items & effects, by section (the Armory page's order).
const SECTIONS = [["Items", "Items"], ["Effects", "Effects"], ["Map", "Map art"], ["Screen", "Screen"], ["HUD", "HUD"], ["Banners", "Banners"]];

let tab = "ships"; // "ships", "Weapons" or "other" (Items & effects)
let section = "Items"; // the Items & effects section shown
let shipPick = 1; // Ships: the ship (1..8) that Wear puts a ship on
let weaponPick = 0; // Weapons: 0 = every ship, else the ship (1..8) whose shots wear it
let armory = null, yard = null, signedIn = true;
let pending = null; // the new picture in the window: { bytes, kind, title, source, prompt, name, again, note, sheet? }
let busy = false;
const stockShips = new Map(); // ship slot -> the game's own sheet (a canvas), learnt while it shows

// ---- small things ----------------------------------------------------------------------------------
function say(text, ok = true) { $("gfx-msg").textContent = text || ""; $("gfx-msg").className = "msg " + (ok ? "ok" : "bad"); }
const genNote = (text, ok = true) => { $("gfx-genmsg").textContent = text || ""; $("gfx-genmsg").className = "msg " + (ok ? "ok" : "bad"); };
const nextFrame = () => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
const kindOf = (name) => armory?.kinds.find((k) => k.name === name);
const groupOf = (k) => k.group ?? "Weapons";
const labelOf = (name) => (name === "ship" ? "Ship" : kindOf(name)?.label ?? name);
const what = (name) => labelOf(name).toLowerCase();
const shipLabel = (s) => (s ? SHIPS[s - 1] : "every ship");
/** The ship a kind's Wear is for: the Weapons bar's pick for per-ship weapons, else every ship (0). */
const targetOf = (name) => (kindOf(name)?.perShip ? weaponPick : 0);
function b64(bytes) {
  let s = "";
  for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(s);
}
const fromB64 = (text) => Uint8Array.from(atob(text), (c) => c.charCodeAt(0));
const slug = (text) => String(text).toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 40) || "picture";
function saveFile(bytes, stem) {
  const png = bytes[0] === 0x89 && bytes[1] === 0x50;
  const a = el("a", { href: URL.createObjectURL(new Blob([bytes], { type: png ? "image/png" : "image/bmp" })), download: `${slug(stem)}.${png ? "png" : "bmp"}` });
  document.body.append(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
}
async function download(url, stem) {
  try { saveFile(url instanceof HTMLCanvasElement ? await pngOf(url) : await bytesOf(url), stem); }
  catch { say(`Couldn't download ${stem}.`, false); }
}
async function pngOf(canvas) {
  const blob = await new Promise((r) => canvas.toBlob(r, "image/png"));
  return new Uint8Array(await blob.arrayBuffer());
}
function canvasOf(w, h) { const c = document.createElement("canvas"); c.width = w; c.height = h; return c; }
/** Pure black see-through, as the game draws it. */
async function keyed(bytes) { return Kit().keyBlack(await createImageBitmap(new Blob([bytes]))); }

// ---- loading -----------------------------------------------------------------------------------------
async function load() {
  try {
    [armory, yard] = await Promise.all([getJson("/armory"), getJson("/shipyard")]);
    signedIn = true;
    noteSets(armory.sets);
  } catch (e) {
    armory = null; yard = null;
    signedIn = e.status !== 401;
    if (signedIn) say(e.message, false);
  }
}

/** The game's own sheet for ship `n` (a canvas), as the game draws it while none of the pilot's is on it. */
function stockShip(n) {
  if (!(yard?.slots?.[n - 1])) {
    const drawn = globalThis.dareShips?.sheet(n);
    if (drawn) {
      const c = canvasOf(drawn.width, drawn.height);
      c.getContext("2d").putImageData(new ImageData(new Uint8ClampedArray(drawn.rgba), drawn.width, drawn.height), 0, 0);
      stockShips.set(n, Kit().keyBlack(c));
    }
  }
  return stockShips.get(n) ?? null;
}

// ---- buttons ---------------------------------------------------------------------------------------
function button(text, onClick, cls = "small", title = "") {
  const b = el("button", { type: "button", class: cls, text });
  if (title) b.title = title;
  b.addEventListener("click", onClick);
  return b;
}
const dlBtn = (url, stem) => Kit().downloadButton(`Download ${stem}`, () => void download(url, stem));
function removeBtn(label, onClick) {
  const b = el("button", { type: "button", class: "akicon akdel", title: `Remove ${label}`, "aria-label": `Remove ${label}`, text: "✕" });
  b.addEventListener("click", onClick);
  return b;
}
const boomUrl = (name) => { const id = armory?.slots?.[name]?.[0]; return id ? itemUrl(id) : stockUrl(name); };
const flyBtn = (opts) => button("Watch it fly", () => void Kit().watch({ boomUrl, ...opts }), "small ghost");
const cellsBtn = (kind, sheetUrl, patch = null) => button("Edit…", () => openCells(kind, sheetUrl, patch), "small ghost", "Change it cell by cell: prompt, colour, upload");
/** Sheets of types the type editor restyles (bombs, bullets, the powerball…): one type, a row of them or all of it. */
const restyles = (k) => !!Kit().editTypes && Kit().hasTypes(k) && (kindOf(k)?.generate ?? []).includes("prompt");
const typesBtn = (kind, sheetUrl) => button("Edit…", () => openTypes(kind, sheetUrl), "small ghost", "Restyle one type, a row (every level) or all of it: prompt, colour, upload");
const artFor = (url, kind, label) => (Kit().hasTypes(kind) ? Kit().types(url, kind, label) : Kit().sprite(url, kind, label));

// ---- ships -------------------------------------------------------------------------------------------
const shipsOn = (id) => (yard?.slots ?? []).map((x, i) => (x === id ? SHIPS[i] : "")).filter(Boolean);
function shipBadge(id) {
  if ((yard?.slots?.[shipPick - 1] || 0) === id) return "Wearing";
  if (!id) return "";
  const on = shipsOn(id);
  return on.length ? `On ${on.join(", ")}` : "";
}
function shipButtons(s) {
  const out = [];
  if ((yard.slots[shipPick - 1] || 0) !== s.id) out.push(button("Wear", () => void act(`Putting ${s.name} on the ${SHIPS[shipPick - 1]}…`, () => putShip(s, shipPick)), "small", `Fly it as the ${SHIPS[shipPick - 1]}`));
  out.push(flyBtn({ title: s.name, kind: "ship", sheetUrl: shipUrl(s.id), ship: shipPick }));
  out.push(dlBtn(shipUrl(s.id), `${s.name} rotations`), removeBtn(s.name, () => void removeShip(s)));
  return out;
}
function shipCard(s) {
  return Kit().card({ name: s.name, badge: shipBadge(s.id), badgeKind: "on", art: Kit().sprite(shipUrl(s.id), "ship", s.name),
    set: partOf(s.set), buttons: shipButtons(s), open: () => openCard(`ship:${s.id}`) });
}
function defaultShipButtons() {
  const out = [];
  if (yard.slots[shipPick - 1]) out.push(button("Wear", () => void act(`Back to the game's own ${SHIPS[shipPick - 1]}…`, () => putShip(null, shipPick))));
  const sheet = stockShip(shipPick);
  if (sheet) out.push(flyBtn({ title: `The game's ${SHIPS[shipPick - 1]}`, kind: "ship", sheet, ship: shipPick }), dlBtn(sheet, `${SHIPS[shipPick - 1]} rotations`));
  return out;
}
function defaultShipCard() {
  const sheet = stockShip(shipPick);
  const art = sheet ? Kit().sprite(sheet, "ship", SHIPS[shipPick - 1]) : el("span", { class: "dim small gfxnoart", text: "Shows once the game has drawn it" });
  return Kit().card({ name: "Default", badge: shipBadge(0), badgeKind: "on", art, cls: "default", buttons: defaultShipButtons(),
    open: sheet ? () => openCard("default:ship") : null });
}
async function putShip(s, slot) {
  await postJson("/shipyard/slot", { slot, id: s?.id ?? 0 });
  await wearShip(slot, s?.id ?? 0);
  await nextFrame();
  return s ? `${s.name} flies as the ${SHIPS[slot - 1]} now.` : `The ${SHIPS[slot - 1]} is the game's own again.`;
}
async function removeShip(s) {
  if (busy || !confirm(`Remove ${s.name} from your Armory?`)) return;
  const slots = yard.slots.map((id, i) => (id === s.id ? i + 1 : 0)).filter(Boolean);
  await act(`Removing ${s.name}…`, async () => {
    const r = await postJson("/shipyard/remove", { id: s.id });
    for (const n of slots) await wearShip(n, 0);
    return r.message || `Removed ${s.name}.`;
  });
}

// ---- weapons, items, effects -------------------------------------------------------------------------
/** What kind `k` shows on the bar's ship: that ship's own, else the every-ship one, else the default (0). */
function shownId(k) { const row = armory.slots?.[k] ?? [], s = targetOf(k); return (s && row[s]) || row[0] || 0; }
function wornBadge(k, id) {
  if (shownId(k) === id) return k === "banner" ? (id ? "Your banner" : "") : "Wearing";
  if (!id) return "";
  const row = armory.slots?.[k] ?? [];
  const on = [row[0] === id ? "Every ship" : "", ...row.map((x, s) => (s && x === id ? SHIPS[s - 1] : ""))].filter(Boolean);
  return on.length ? (on[0] === "Every ship" ? on.join(", ") : `On ${on.join(", ")}`) : "";
}
/** Wear item `id` of kind `k` (0: the default) on the bar's ship. On one ship, the every-ship one is worn by clearing that ship's own. */
function wearItem(k, id, name) {
  const row = armory.slots?.[k] ?? [], s = targetOf(k);
  const put = s && id && id === row[0] ? 0 : id;
  return act(`Wearing ${name}…`, async () => {
    const r = await postJson("/armory/slot", { kind: k, ship: s, id: put });
    await load();
    await wearKind(armory, k, s);
    await nextFrame();
    if (Icons()?.isPatch({ cells: armory.items.find((i) => i.id === id)?.cells })) return r.message || `${name} is on.`;
    if (k === "banner") return id ? `${name} is your banner now.` : "No banner now.";
    return `You wear ${name}${s ? ` on the ${SHIPS[s - 1]}` : ""} now.`;
  });
}
function itemButtons(it) {
  const url = itemUrl(it.id);
  if (Icons()?.isPatch(it)) {
    const on = Icons().wearing(armory, it);
    return [
      on ? button("Take off", () => void act(`Taking off ${it.name}…`, async () => {
        const r = await postJson("/armory/patch/off", { id: it.id }); await load(); await wearKind(armory, it.kind); return r.message;
      })) : button("Wear", () => void wearItem(it.kind, it.id, it.name), "small", "Over the icons you wear"),
      cellsBtn(it.kind, wornSheetUrl(it.kind), it), dlBtn(url, it.name), removeBtn(it.name, () => void removeItem(it))];
  }
  const out = [];
  if (shownId(it.kind) !== it.id) out.push(button("Wear", () => void wearItem(it.kind, it.id, it.name), "small", it.kind === "banner" ? "Wear it as your banner" : `On ${shipLabel(targetOf(it.kind))}`));
  if (Kit().flies(it.kind)) out.push(flyBtn({ title: it.name, kind: it.kind, sheetUrl: url }));
  if (Kit().hasCells(it.kind)) out.push(cellsBtn(it.kind, url));
  if (restyles(it.kind)) out.push(typesBtn(it.kind, url));
  out.push(dlBtn(url, it.name), removeBtn(it.name, () => void removeItem(it)));
  return out;
}
const patchBadge = (it) => (Icons().wearing(armory, it) ? "Wearing over" : Icons().describe(it.cells, Kit().CELLMAPS[it.kind]?.cells.map((c) => c.name)));
const wornSheetUrl = (k) => { const id = armory?.slots?.[k]?.[0]; return id ? itemUrl(id) : stockUrl(k); };
function itemCard(it) {
  const url = itemUrl(it.id), patch = !!Icons()?.isPatch(it);
  return Kit().card({ name: it.name, badge: patch ? patchBadge(it) : wornBadge(it.kind, it.id), badgeKind: patch && !Icons().wearing(armory, it) ? "" : "on",
    art: patch ? Icons().cellsArt(url, it.kind, it.cells) : artFor(url, it.kind, it.name), buttons: itemButtons(it),
    set: partOf(it.set), open: () => openCard(`item:${it.id}`) });
}
function defaultButtons(k) {
  const url = stockUrl(k.name), row = armory.slots?.[k.name] ?? [], s = targetOf(k.name);
  const out = [];
  // On one ship with an every-ship picture worn, the game's own can't show on that ship alone.
  if (shownId(k.name) && !(s && row[0])) out.push(button("Wear", () => void wearItem(k.name, 0, `the default ${k.label.toLowerCase()}`)));
  if (Kit().flies(k.name)) out.push(flyBtn({ title: `Default ${k.label.toLowerCase()}`, kind: k.name, sheetUrl: url }));
  if (Kit().hasCells(k.name)) out.push(cellsBtn(k.name, url));
  if (restyles(k.name)) out.push(typesBtn(k.name, url));
  out.push(dlBtn(url, k.name));
  return out;
}
function defaultCard(k) {
  return Kit().card({ name: "Default", badge: wornBadge(k.name, 0), badgeKind: "on", art: artFor(stockUrl(k.name), k.name, "Default"),
    buttons: defaultButtons(k), cls: "default", open: () => openCard(`default:${k.name}`) });
}
async function removeItem(it) {
  if (busy || !confirm(`Remove ${it.name} from your Armory?`)) return;
  const on = (armory.slots[it.kind] ?? []).map((id, s) => (id === it.id ? s : -1)).filter((s) => s >= 0);
  await act(`Removing ${it.name}…`, async () => {
    const r = await postJson("/armory/remove", { id: it.id });
    await load();
    if (holdsCells(it.kind)) await wearKind(armory, it.kind);
    else for (const s of on) await wearKind(armory, it.kind, s);
    return r.message || `Removed ${it.name}.`;
  });
}

// ---- an opened card: big, each of its pictures to enlarge, every action, and Rename -------------------
function openCard(key) {
  const i = key.indexOf(":"), kind = key.slice(0, i), ref = key.slice(i + 1);
  const setBtns = (what, p) => (Sets() ? [setBtn(what, p)] : []);
  if (kind === "item") {
    const it = armory?.items.find((x) => x.id === Number(ref));
    if (!it) return false;
    const patch = !!Icons()?.isPatch(it);
    void Kit().detail({ key, name: it.name, badge: patch ? patchBadge(it) : wornBadge(it.kind, it.id), set: partOf(it.set), prompt: it.prompt,
      url: itemUrl(it.id), kind: it.kind, buttons: [...itemButtons(it), ...setBtns("item", it)], rename: () => void rename("item", it),
      art: patch ? Icons().cellsArt(itemUrl(it.id), it.kind, it.cells, 6) : null });
  } else if (kind === "ship") {
    const s = yard?.ships.find((x) => x.id === Number(ref));
    if (!s) return false;
    void Kit().detail({ key, name: s.name, badge: shipBadge(s.id), set: partOf(s.set), prompt: s.prompt, url: shipUrl(s.id), kind: "ship",
      buttons: [...shipButtons(s), ...setBtns("ship", s)], rename: () => void rename("ship", s) });
  } else if (ref === "ship") {
    const sheet = stockShip(shipPick);
    if (!sheet) return false;
    void Kit().detail({ key, name: `The game's ${SHIPS[shipPick - 1]}`, badge: shipBadge(0), url: sheet, kind: "ship", buttons: defaultShipButtons() });
  } else {
    const k = kindOf(ref);
    if (!k) return false;
    void Kit().detail({ key, name: `Default ${k.label.toLowerCase()}`, badge: wornBadge(k.name, 0), url: stockUrl(k.name), kind: k.name, buttons: defaultButtons(k) });
  }
  return true;
}
async function rename(kind, p) {
  if (busy || !Sets()) return;
  const name = await Sets().askName(`Rename ${p.name}`, p.name, "Rename");
  if (name && name !== p.name) await act("Renaming…", async () => (await postJson(kind === "ship" ? "/shipyard/rename" : "/armory/rename", { id: p.id, name })).message);
}
/** An opened card's Set menu: put it in one of the pilot's sets (or a new one), or take it out of its own. */
function setBtn(kind, p) {
  const b = el("button", { type: "button", class: "small ghost", text: "Set", title: p.set ? partOf(p.set) : "Put it in a set, to wear with others" });
  window.Dropdown?.menu(b, () => [
    ...(armory?.sets ?? []).filter((x) => x.id !== p.set).map((x) => ({ value: `put:${x.id}`, text: `Put in ${x.name}` })),
    { value: "new", text: "New set…", title: "Make a set and put this in it" },
    ...(p.set ? [{ value: "out", text: `Take out of ${Sets().nameOf(armory?.sets, p.set)}` }] : []),
  ], async (v) => {
    if (v === "new") {
      const name = await Sets().askName(`New set with ${p.name}`, "", "Make set");
      if (name) await act(`Making ${name}…`, async () => { const r = await postJson("/armory/sets/new", { name }); await postJson("/armory/sets/put", { what: kind, id: p.id, set: r.id }); return `Made ${name} with ${p.name} in it.`; });
    } else {
      const set = v === "out" ? 0 : Number(v.slice(4));
      await act(set ? `Putting ${p.name} in a set…` : `Taking ${p.name} out…`, async () => {
        const r = await postJson("/armory/sets/put", { what: kind, id: p.id, set });
        return set ? `${p.name}: ${r.message}` : `${p.name} is in no set now (it's still in your Armory).`;
      });
    }
  });
  return b;
}

// ---- the cell editor (item icons, digits, counts, the energy bar) -------------------------------------
function openCells(kind, sheetUrl, patch = null) {
  const label = labelOf(kind);
  const add = async (bytes, name, cells) => postJson("/armory/add", { kind, name, source: "uploaded", sheet: b64(bytes), cells });
  void Kit().editCells({
    kind, title: `${label}: cells`, sheetUrl, name: patch?.name ?? `My ${label.toLowerCase()}`, doorUrl: boomUrl("icondoor"), pictureUrl: ACCT + "/armory/picture",
    patch: patch && { url: itemUrl(patch.id), cells: patch.cells },
    actions: [
      { label: "Add and wear", primary: true, keeps: true, run: async (bytes, name, { cells } = {}) => {
        const r = await add(bytes, name, cells);
        await postJson("/armory/slot", { kind, ship: 0, id: r.id });
        await load(); await wearKind(armory, kind);
        return cells ? `${name} is in your Armory and on, over the icons you use.` : `${name} is in your Armory and on.`;
      } },
      { label: "Add to Armory", keeps: true, run: async (bytes, name, { cells } = {}) => {
        await add(bytes, name, cells);
        return `${name} is in your Armory. Wear it whenever you like.`;
      } }],
    done: async (note) => { say(note); await load(); render(); },
  });
}

// ---- the type editor (sheets of types: bombs level 1, Thor, a whole EMP row, or all of it) ---------------
/** As the Armory page's: it starts on the type picked in an opened card; Use a reference offers the pilot's others. */
function openTypes(kind, sheetUrl) {
  const label = labelOf(kind), stock = stockUrl(kind);
  const refs = [{ name: "This picture", url: sheetUrl }, ...(sheetUrl === stock ? [] : [{ name: "Default", url: stock }]),
    ...(armory?.items ?? []).filter((i) => i.kind === kind && !Icons()?.isPatch(i) && itemUrl(i.id) !== sheetUrl).map((i) => ({ name: i.name, url: itemUrl(i.id) }))];
  const add = (bytes, name) => postJson("/armory/add", { kind, name, source: "generated", sheet: b64(bytes) });
  const s = targetOf(kind);
  void Kit().editTypes({
    kind, title: `${label}: types`, sheetUrl, name: `My ${label.toLowerCase()}`, restyleUrl: ACCT + "/armory/restyle", fields: { kind }, refs, boomUrl,
    actions: [
      { label: "Add and wear", primary: true, run: async (bytes, name) => {
        const r = await add(bytes, name);
        await postJson("/armory/slot", { kind, ship: s, id: r.id });
        await load(); await wearKind(armory, kind, s);
        return `${name} is in your Armory and on ${s ? `the ${SHIPS[s - 1]}` : "every ship"}.`;
      } },
      { label: "Add to Armory", run: async (bytes, name) => { await add(bytes, name); return `${name} is in your Armory. Wear it whenever you like.`; } }],
    done: async (note) => { say(note); await load(); render(); },
  });
}

// ---- the overlay -------------------------------------------------------------------------------------
function groupHead(k, title, note = "") {
  const acts = el("div", { class: "armacts" });
  acts.append(button("Upload…", () => { if (busy) return; pickKind = k; $("gfx-file").click(); }));
  const g = k === "ship" ? ["random", "prompt"] : kindOf(k)?.generate ?? [];
  const items = [
    ...(Kit().hasCells(k) ? [{ value: "cells", text: "Cell by cell…", title: "Prompt, colour or upload each cell (digits keep their shapes)" }] : []),
    ...(g.includes("random") ? [{ value: "random", text: "Random", title: "Made for you" }] : []),
    ...(g.includes("prompt") ? [{ value: "prompt", text: "Prompt", title: "Describe it and it's painted for you" }] : []),
  ];
  if (items.length) {
    const b = el("button", { type: "button", class: "small", text: "Generate" });
    window.Dropdown?.menu(b, items, (mode) => {
      if (busy) return;
      pickKind = k;
      if (mode === "cells") openCells(k, wornSheetUrl(k));
      else if (mode === "random") { $("gfx-lookbox").hidden = true; lookOf = () => ({}); void generate(k, "random"); }
      else openPrompt(k);
    });
    acts.append(b);
  }
  if (k === "banner" && armory?.slots?.banner?.[0]) acts.append(button("No banner", () => void wearItem("banner", 0, "no banner"), "small ghost"));
  return el("div", { class: "grouphead" }, el("div", { class: "gtitle" }, el("h3", { text: title }), note ? el("span", { class: "dim small", text: note }) : null), acts);
}
const group = (k, title, cards, wide, note) => el("section", { class: "armgroup", "aria-label": title }, groupHead(k, title, note),
  el("ul", { class: "armgrid" + (wide ? " wide" : "") }, ...cards));
const empty = (text) => el("li", { class: "empty", text });

function renderBar() {
  const bar = $("gfx-bar"), list = $("gfx-for");
  bar.hidden = !armory || tab === "other";
  if (bar.hidden) return;
  if (tab === "ships") {
    $("gfx-forlabel").textContent = "Wear on";
    list.replaceChildren(...SHIPS.map((n, i) => {
      const b = el("button", { type: "button", "aria-pressed": String(shipPick === i + 1), title: yard?.slots?.[i] ? `The ${n} wears one of yours` : `The ${n}` }, el("b", { text: String(i + 1) }), ` ${n}`);
      if (yard?.slots?.[i]) b.classList.add("has");
      b.addEventListener("click", () => { shipPick = i + 1; say(""); render(); });
      return b;
    }));
  } else {
    $("gfx-forlabel").textContent = "For";
    const perShip = (armory?.kinds ?? []).filter((k) => k.perShip);
    list.replaceChildren(...[0, 1, 2, 3, 4, 5, 6, 7, 8].map((s) => {
      const b = el("button", { type: "button", "aria-pressed": String(weaponPick === s) }, ...(s ? [el("b", { text: String(s) }), ` ${SHIPS[s - 1]}`] : ["Every ship"]));
      if (s && perShip.some((k) => armory.slots?.[k.name]?.[s])) { b.classList.add("has"); b.title = `The ${SHIPS[s - 1]} has weapons of its own`; }
      b.addEventListener("click", () => { weaponPick = s; say(""); render(); });
      return b;
    }));
  }
}

function renderNav() {
  const nav = $("gfx-sections");
  nav.hidden = !armory || tab !== "other";
  if (nav.hidden) return;
  const shown = SECTIONS.filter(([key]) => armory.kinds.some((k) => groupOf(k) === key));
  if (!shown.some(([key]) => key === section) && shown.length) section = shown[0][0];
  nav.replaceChildren(...shown.map(([key, label]) => {
    const names = new Set(armory.kinds.filter((k) => groupOf(k) === key).map((k) => k.name));
    const b = el("button", { type: "button", "aria-pressed": String(key === section) }, el("span", { text: label }), el("i", { text: String(armory.items.filter((i) => names.has(i.kind)).length) }));
    b.addEventListener("click", () => { if (busy) return; section = key; say(""); render(); $("gfx-main").scrollTop = 0; });
    return b;
  }));
}

function render() {
  $("gfx-signedout").hidden = !!armory || signedIn;
  $("gfx-capacity").textContent = armory ? `${armory.items.length} of ${armory.max} pictures, ${yard?.ships.length ?? 0} of ${yard?.max ?? 24} ships` : "";
  renderBar();
  renderNav();
  const out = [];
  if (armory) {
    if (tab === "ships") {
      const cards = [defaultShipCard(), ...(yard?.ships ?? []).map(shipCard)];
      out.push(group("ship", "Ships", cards, false, `Wear puts one on the ${SHIPS[shipPick - 1]}.`));
      if (!yard?.ships.length) out[0].querySelector("ul").append(empty("Ships you make or keep land here."));
    } else {
      const kinds = armory.kinds.filter((k) => (tab === "Weapons" ? groupOf(k) === "Weapons" : groupOf(k) === section));
      for (const k of kinds) {
        const mine = armory.items.filter((i) => i.kind === k.name).map(itemCard);
        const cards = k.name === "banner" ? mine : [defaultCard(k), ...mine];
        const note = tab === "Weapons" ? (k.perShip ? (weaponPick ? `On the ${SHIPS[weaponPick - 1]}` : "On every ship") : "Every ship") : "";
        out.push(group(k.name, k.label, cards.length ? cards : [empty("Banners you upload or keep from the Foundry land here.")], Kit().hasTypes(k.name), note));
      }
    }
  }
  $("gfx-groups").replaceChildren(...out);
  const open = Kit().detailKey(); // an opened card shows what changed, or closes when it's gone
  if (open && !openCard(open)) Kit().closeDetail();
}

async function refresh() {
  await load();
  render();
}

/** Runs one change: busy until done, then the overlay shows what's worn now. */
async function act(text, fn) {
  if (busy) return;
  busy = true; dialog.classList.add("busy"); say(text);
  try { say((await fn()) || "Done."); }
  catch (e) { if (gen.open) { genNote(e.message, false); say(""); } else say(e.message, false); }
  finally { busy = false; dialog.classList.remove("busy"); await refresh(); }
}

// ---- new pictures: Upload, Generate (Random, Prompt); shown in a window before it's kept --------------
let pickKind = "ship";
let prompts = null; // Kit.promptBox on the prompt field
let lookOf = () => ({}); // the prompt's look choice (Kit.lookChoice), for the kind being drawn
let guideOf = async () => ({}); // the picture to restyle and the palette (Kit.guideChoice), for the kind being drawn
/** The new-picture window's "Wear on": the ships for a ship, every ship or one for a per-ship weapon, else hidden. */
function fillWearOn(kind) {
  const sel = $("gfx-wearon"), per = kind === "ship" || !!kindOf(kind)?.perShip;
  $("gfx-wearonbox").hidden = !per;
  const opts = kind === "ship" ? SHIPS.map((n, i) => [i + 1, n]) : [[0, "Every ship"], ...SHIPS.map((n, i) => [i + 1, n])];
  sel.replaceChildren(...opts.map(([v, t]) => el("option", { value: String(v), text: t })));
  sel.value = String(kind === "ship" ? shipPick : targetOf(kind));
}
function openPrompt(kind) {
  pending = null;
  $("gfx-gentitle").textContent = `New ${what(kind)}: describe it`;
  $("gfx-promptlabel").textContent = `Describe your ${what(kind)}`;
  $("gfx-drawbtn").textContent = "Draw it";
  prompts.clear();
  // how the prompt is used: Start clean (the default) or the game's look, for sheets that offer it
  // Make: anything, a new one, or Restyle (which opens the picture picker); Palette below
  guideOf = Kit().guideChoice ? Kit().guideChoice($("gfx-guidebox"), kind) : async () => ({});
  lookOf = Kit().lookChoice ? Kit().lookChoice($("gfx-lookbox"), kind, guideOf) : () => ({});
  $("gfx-promptform").hidden = false; $("gfx-review").hidden = true;
  for (const id of ["gfx-wear", "gfx-keep", "gfx-publish", "gfx-fly", "gfx-again"]) $(id).hidden = true;
  $("gfx-discard").textContent = "Cancel"; genNote("");
  pending = { kind, prompting: true };
  if (!gen.open) gen.showModal();
  $("gfx-prompt").focus();
}
async function paintReview(p) {
  Kit().preview($("gfx-reviewart"), p.sheet ?? await keyed(p.bytes), p.kind, p.name);
}
/** The Turn toggles for a drawn picture (an upload keeps its own frames). */
function turnFor(p) {
  p.turned = p.source === "uploaded" ? null
    : Kit().turnChoice($("gfx-turnbox"), p.kind, p.bytes, ACCT + "/armory/turn", HEADERS, (how) => void turnTo(p, how));
  if (!p.turned) $("gfx-turnbox").hidden = true;
}
/** A new ship's front: click the frame that points up (Kit.frontChoice); the Turn toggles then start from it. */
function frontFor(p) {
  const box = $("gfx-frontbox");
  if (p.kind !== "ship" || !Kit().frontChoice) { box.hidden = true; box.replaceChildren(); return; }
  void Kit().frontChoice(box, p.bytes, async (bytes) => {
    if (pending !== p) return;
    p.bytes = bytes; p.sheet = null;
    await paintReview(p);
    turnFor(p);
  });
}
async function showReview(next) {
  pending = next;
  if (!next) { if (gen.open) gen.close(); return; }
  const prompted = next.source === "generated";
  $("gfx-promptform").hidden = !prompted; $("gfx-review").hidden = false;
  if (prompted) { $("gfx-prompt").value = next.prompt; $("gfx-promptlabel").textContent = "Change the description to draw it again"; $("gfx-drawbtn").textContent = "Draw again"; }
  $("gfx-wear").hidden = false; $("gfx-keep").hidden = false; $("gfx-publish").hidden = false;
  $("gfx-fly").hidden = !Kit().flies(next.kind);
  $("gfx-wear").textContent = next.kind === "banner" ? "Add and wear as banner" : "Add and wear";
  $("gfx-discard").textContent = "Discard"; genNote(next.note || "");
  fillWearOn(next.kind);
  if (!gen.open) gen.showModal();
  await paintReview(next);
  $("gfx-reviewname").value = next.name;
  $("gfx-gentitle").textContent = next.title;
  turnFor(next);
  $("gfx-frontbox").dataset.open = ""; // a new draft starts with Realign front closed
  frontFor(next);
  $("gfx-again").hidden = !next.again;
  $("gfx-again").textContent = prompted ? "Another take" : "Try again";
  $("gfx-again").title = prompted ? "Another version of the same description" : "";
  $("gfx-wear").focus();
}
async function turnTo(p, how) {
  if (!p?.turned || pending !== p) return;
  p.turned.busy(true); $("gfx-wear").disabled = $("gfx-keep").disabled = $("gfx-publish").disabled = true;
  try { p.bytes = await p.turned(how); p.sheet = null; if (pending === p) { await paintReview(p); frontFor(p); genNote(""); } }
  catch (e) { if (pending === p) genNote(e.message, false); }
  finally { p.turned.busy(false); $("gfx-wear").disabled = $("gfx-keep").disabled = $("gfx-publish").disabled = false; }
}

async function generate(kind, mode, prompt = "", batch = null) {
  if (busy) return;
  const ship = kind === "ship", w = what(kind);
  let guide = {};
  if (mode === "prompt" && !batch) {
    try { guide = await guideOf(); } catch (e) { genNote(e.message, false); return; }
  }
  busy = true;
  const pop = Kit().busy(mode === "prompt" ? `Drawing your ${w}…` : batch ? "Finding a different one…" : `Making ${ship ? "a ship" : w}…`,
    mode === "prompt" ? (ship ? "can take a few minutes" : "usually 20–60 s") : ship ? "a fresh batch takes a few minutes" : "");
  try {
    // Draw it as (lookOf): a sheet's { look }, a ship's { creative } for just what's described
    const req = { mode, prompt: prompt || undefined, batch: batch || undefined, ...(ship ? {} : { kind }), ...(mode === "prompt" ? lookOf() : {}), ...guide };
    const body = await postJson(ship ? "/shipyard/generate" : "/armory/generate", req, pop.signal);
    await showReview({ bytes: fromB64(body.sheet), kind, title: `New ${w}`, source: mode === "prompt" ? "generated" : "random", prompt,
      name: mode === "random" ? `Random ${w}` : `New ${w}`, // named, never the prompt
      again: () => generate(kind, mode, prompt, body.batch || null) });
  } catch (e) {
    const text = Kit().aborted(e) ? "Cancelled." : e.message;
    if (gen.open) genNote(text, Kit().aborted(e)); else say(text, Kit().aborted(e));
  } finally { pop.done(); busy = false; }
}

/** A banner as a 24-bit BMP (clear pixels black): the server turns it into the game's 8-bit file. */
function bannerBmp(sheet) {
  const px = sheet.getContext("2d").getImageData(0, 0, 12, 8).data;
  const out = new Uint8Array(54 + 36 * 8), v = new DataView(out.buffer);
  out[0] = 0x42; out[1] = 0x4d;
  v.setUint32(2, out.length, true); v.setUint32(10, 54, true); v.setUint32(14, 40, true);
  v.setInt32(18, 12, true); v.setInt32(22, 8, true); v.setUint16(26, 1, true); v.setUint16(28, 24, true);
  for (let y = 0; y < 8; y++) for (let x = 0; x < 12; x++) {
    const s = (y * 12 + x) * 4, d = 54 + (7 - y) * 36 + x * 3;
    if (px[s + 3] < 128) continue;
    out[d] = px[s + 2]; out[d + 1] = px[s + 1]; out[d + 2] = px[s];
  }
  return out;
}

async function upload(file) {
  if (!file) return;
  const kind = pickKind, bytes = new Uint8Array(await file.arrayBuffer());
  let sheet;
  try { sheet = await keyed(bytes); } catch { say("That file isn't a picture the browser can read.", false); return; }
  if (kind === "ship") {
    if (!(sheet.width >= 80 && sheet.width % 10 === 0 && sheet.height === (sheet.width / 10) * 4)) {
      say(`A ship sheet is 40 square frames in 10 columns and 4 rows (360×144 for stock ships). That one is ${sheet.width}×${sheet.height}.`, false); return;
    }
  } else {
    const k = kindOf(kind);
    if (k?.width && (sheet.width !== k.width || sheet.height !== k.height)) {
      say(`A ${k.label.toLowerCase()} sheet is ${k.width}×${k.height}, laid out like the game's own (Download the Default to see it). That one is ${sheet.width}×${sheet.height}.`, false); return;
    }
  }
  await showReview({ bytes, sheet, kind, title: `Upload: ${what(kind)}`, source: "uploaded", prompt: "", name: file.name.replace(/\.[^.]+$/, "").slice(0, 40) || `My ${what(kind)}`,
    again: null, note: "" });
}

/** Keeps the new picture in the Armory; `wear` also puts it on (Wear on); `publish` shares that copy on the Foundry. */
async function keep(wear, publish = false) {
  if (!pending?.bytes || busy) return;
  const p = pending, name = $("gfx-reviewname").value.trim() || p.name, on = Number($("gfx-wearon").value) || 0;
  await act(publish ? "Publishing it…" : wear ? "Adding it and putting it on…" : "Adding it to your Armory…", async () => {
    const bytes = p.kind === "banner" ? bannerBmp(p.sheet ?? await keyed(p.bytes)) : p.bytes;
    const data = { name, source: p.source, sheet: b64(bytes), ...(p.prompt ? { prompt: p.prompt } : {}) };
    let msg, added;
    if (p.kind === "ship") {
      added = await postJson("/shipyard/add", data);
      if (wear) { const slot = on || shipPick; await postJson("/shipyard/slot", { slot, id: added.id }); await wearShip(slot, added.id); shipPick = slot; msg = `${name} is in your Armory and flies as the ${SHIPS[slot - 1]}.`; }
    } else {
      added = await postJson("/armory/add", { ...data, kind: p.kind });
      if (wear) {
        const s = kindOf(p.kind)?.perShip ? on : 0;
        await postJson("/armory/slot", { kind: p.kind, ship: s, id: added.id });
        await load(); await wearKind(armory, p.kind, s);
        if (kindOf(p.kind)?.perShip) weaponPick = s;
        msg = p.kind === "banner" ? `${name} is in your Armory and is your banner now.` : `${name} is in your Armory and on ${s ? `the ${SHIPS[s - 1]}` : "every ship"}.`;
      }
    }
    void showReview(null);
    await nextFrame();
    if (publish) {
      try { await Kit().publishKept(p.kind === "ship" ? "shipyard" : "armory", added.id, p.kind, name); return `${name} is in your Armory and on the Foundry.`; }
      catch (e) { return `${name} is in your Armory, but it wasn't published: ${e.message}`; }
    }
    return msg || `${name} is in your Armory. Wear it whenever you like.`;
  });
}

// ---- wiring ----------------------------------------------------------------------------------------
$("gfx-file").addEventListener("change", () => { const f = $("gfx-file").files?.[0]; $("gfx-file").value = ""; void upload(f); });
$("gfx-promptform").addEventListener("submit", (e) => {
  e.preventDefault();
  const text = $("gfx-prompt").value.trim();
  if (!text) { genNote("Describe what to draw.", false); return; }
  prompts.remember(text);
  void generate(pending?.kind ?? pickKind, "prompt", text);
});
$("gfx-wear").addEventListener("click", () => void keep(true));
$("gfx-keep").addEventListener("click", () => void keep(false));
$("gfx-publish").addEventListener("click", () => void keep(false, true));
// Watch it fly: the draft itself, as it is now (after a turn or a new front); a ship flies as the one it's worn on
$("gfx-fly").addEventListener("click", async () => {
  const p = pending;
  if (!p?.bytes) return;
  try {
    await Kit().watch({ title: $("gfx-reviewname").value.trim() || p.name, kind: p.kind, sheet: p.sheet ?? await keyed(p.bytes), boomUrl,
      ...(p.kind === "ship" ? { ship: Number($("gfx-wearon").value) || shipPick } : {}) });
  } catch { genNote("That picture can't be flown.", false); }
});
$("gfx-again").addEventListener("click", () => { const a = pending?.again; void a?.(); });
$("gfx-discard").addEventListener("click", () => { const had = !!pending?.bytes; void showReview(null); if (had) say("Discarded. Nothing was kept."); });
gen.addEventListener("close", () => { pending = null; });
$("gfx-signin").addEventListener("click", async () => { await globalThis.foundationSignIn?.(); await refresh(); });
$("gfx-close").addEventListener("click", () => dialog.close());
dialog.addEventListener("cancel", (e) => { if (busy) e.preventDefault(); });
dialog.addEventListener("close", () => { if (gen.open) gen.close(); document.querySelector("body > canvas")?.focus(); }); // back to flying
// The tab bar (graphics-other.js) says which tab is showing.
dialog.addEventListener("gfx-tab", (e) => { tab = e.detail; say(""); render(); $("gfx-main").scrollTop = 0; });
// A set was put on (graphics-sets.js): show what's worn now.
dialog.addEventListener("gfx-armory-changed", () => void refresh());
dialog.addEventListener("gfx-sets-known", () => { if (armory) render(); });
function start() {
  prompts = Kit().promptBox($("gfx-prompt"));
  // A drawn picture not yet kept: closing the window (Esc, Cancel, leaving the page) asks first.
  Kit().guardDraft?.(gen, { dirty: () => !!(pending?.bytes && pending.source !== "uploaded"), save: () => keep(false) });
  window.Dropdown?.enhance($("gfx-wearon"));
}
if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", start); else start();

/** Called by the game (Esc then G, or F8). */
globalThis.foundationOpenGraphics = () => {
  if (!dialog.open) {
    say("");
    dialog.showModal();
    $("gfx-close").focus();
    void refresh();
  }
  return true;
};
