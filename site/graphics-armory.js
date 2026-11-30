// The in-game Armory overlay's link to the game: what the pilot wears goes into the game as it
// starts, and again at once whenever the overlay (graphics.js) or a set (graphics-sets.js) changes it.
//
// Ships: the shipyard (/account/api/shipyard), each of the eight ship slots wearing one of the
// pilot's sheets (40 frames, 10 by 4). Through globalThis.dareShips (play/start.mjs).
// Weapons, items, effects, map art, the HUD: the Armory (/account/api/armory), one picture per kind
// for every ship; bullets, bombs, mines and shrapnel can also wear one just for shots fired from one
// ship (over the every-ship one). Through globalThis.dareGraphics: `bombs` is the sheet for every
// ship, `bombs@3` the one for ship 3's shots.
// Banners are the picture beside the pilot's name: the server sets it as they enter an arena, so
// the game isn't told.
// Single icons (/account/armory-icons.js): items holding just some cells of the item icons, worn
// over the sheet in use. The game takes whole sheets, so they're laid over the worn sheet (else the
// game's own) here and the game gets that.
export const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
export const ACCT = "/account/api";
export const HEADERS = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };
export const shipUrl = (id) => `${ACCT}/shipyard/sheet?id=${id}`;
export const itemUrl = (id) => `${ACCT}/armory/sheet?id=${id}`;
export const stockUrl = (kind) => `${ACCT}/graphics/image?slot=${encodeURIComponent(kind)}&stock=1`;
export const gameName = (kind, ship) => (ship ? `${kind}@${ship}` : kind);
const Icons = () => globalThis.ArmoryIcons;
export const holdsCells = (kind) => !!Icons()?.holdsCells(kind);

/** GET a listing: the body, or throws (status 401: signed out). */
export async function getJson(path) {
  const r = await fetch(ACCT + path, { credentials: "same-origin", cache: "no-store" });
  const body = await r.json().catch(() => ({}));
  if (r.status === 401) throw Object.assign(new Error("Sign in to keep an Armory."), { status: 401 });
  if (!r.ok || body.ok === false) throw new Error(body.message || "That didn't work. Try again.");
  return body;
}
export async function postJson(path, data, signal) {
  const r = await fetch(ACCT + path, { method: "POST", credentials: "same-origin", headers: HEADERS, body: JSON.stringify(data), signal });
  const body = await r.json().catch(() => ({}));
  if (r.status === 401) throw new Error("Sign in to keep an Armory.");
  if (!r.ok || body.ok === false) throw new Error(body.message || "That didn't work. Try again.");
  return body;
}
export async function bytesOf(url) {
  const r = await fetch(url, { credentials: "same-origin" });
  if (!r.ok) throw new Error("Couldn't load a picture.");
  return new Uint8Array(await r.arrayBuffer());
}

/** Gives the game what `armory` says is worn for `kind` (one that holds single icons): the sheet with its icons over it. */
export async function applyCells(armory, kind) {
  const game = globalThis.dareGraphics;
  if (!game || !armory) return;
  const patches = Icons()?.wornPatches(armory, kind) ?? [];
  const id = armory.slots?.[kind]?.[0] || 0;
  if (patches.length) {
    const base = await bytesOf(id ? itemUrl(id) : stockUrl(kind));
    game.set(kind, await Icons().compose(kind, base, patches.map((p) => ({ url: itemUrl(p.id), cells: p.cells }))));
  } else if (id) game.set(kind, await bytesOf(itemUrl(id)));
  else game.clear(kind);
}

/** The game wears what `armory` (just loaded, after the change) says for `kind` on `ship` (0: every ship). */
export async function wearKind(armory, kind, ship = 0) {
  if (kind === "banner") return;
  if (holdsCells(kind)) { await applyCells(armory, kind); return; }
  const game = globalThis.dareGraphics;
  if (!game) return;
  const id = armory?.slots?.[kind]?.[ship] || 0;
  if (id) game.set(gameName(kind, ship), await bytesOf(itemUrl(id)));
  else game.clear(gameName(kind, ship));
}

/** The game's ship `slot` (1..8) wears saved ship `id`, or its own (0). */
export async function wearShip(slot, id) {
  const ships = globalThis.dareShips;
  if (!ships) return;
  if (id) ships.set(slot, await bytesOf(shipUrl(id)));
  else ships.clear(slot);
}

/** Puts everything the pilot wears on, as the game starts. */
async function applyAll() {
  let armory = null, yard = null;
  try { [armory, yard] = await Promise.all([getJson("/armory").catch(() => null), getJson("/shipyard").catch(() => null)]); } catch { /* signed out */ }
  const jobs = [];
  if (yard) yard.slots.forEach((id, i) => { if (id) jobs.push(wearShip(i + 1, id).catch((e) => console.warn(`ship ${i + 1}:`, e))); });
  if (armory) for (const [kind, row] of Object.entries(armory.slots ?? {})) {
    if (kind === "banner") continue;
    if (holdsCells(kind)) { jobs.push(applyCells(armory, kind).catch((e) => console.warn(`${kind}:`, e))); continue; }
    row.forEach((id, s) => { if (id) jobs.push(bytesOf(itemUrl(id)).then((b) => globalThis.dareGraphics?.set(gameName(kind, s), b)).catch((e) => console.warn(`${gameName(kind, s)}:`, e))); });
  }
  await Promise.all(jobs);
}
globalThis.addEventListener("dare-ships-ready", () => void applyAll());
// A set worn from graphics-sets.js puts single icons on through this too.
globalThis.dareArmoryCells = async (kind) => { await applyCells(await getJson("/armory"), kind); };
