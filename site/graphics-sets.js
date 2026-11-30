// The in-game Armory overlay's sets (Esc, then G): the pilot's own pictures linked under a name on
// the Armory page (/account/armory#sets). "Wear set" in the overlay's header puts a whole set on:
// weapons, items and effects on every ship, each ship on the ship the pilot picks (at first in the
// order they were put in the set). Before anything changes it lists what will be replaced and asks.
// The plan and that window are /account/armory-sets.js (globalThis.ArmorySets), as on the Armory
// page and the arena editor. The other tabs show "Part of set: …" from partOf() here, redraw on the
// dialog's "gfx-sets-known" event, and refresh on "gfx-armory-changed" once a set is on.
const ACCT = "/account/api";
const HEADERS = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };

const $ = (id) => document.getElementById(id);
const dialog = $("graphics");
const wearBtn = $("gfx-wearset");
const menu = $("gfx-setmenu");

let sets = []; // [{ id, name }] of the signed-in pilot

async function getJson(path) {
  const r = await fetch(ACCT + path, { credentials: "same-origin", cache: "no-store" });
  const data = await r.json().catch(() => ({}));
  if (!r.ok || data.ok === false) throw new Error(data.message || "That didn't work. Try again.");
  return data;
}
async function postJson(path, body) {
  const r = await fetch(ACCT + path, { method: "POST", credentials: "same-origin", headers: HEADERS, body: JSON.stringify(body) });
  const data = await r.json().catch(() => ({}));
  if (!r.ok || data.ok === false) throw new Error(data.message || "That didn't work. Try again.");
  return data;
}
async function bytesOf(url) {
  const r = await fetch(url, { credentials: "same-origin" });
  if (!r.ok) throw new Error("Couldn't load a picture of the set.");
  return new Uint8Array(await r.arrayBuffer());
}

/** "Part of set: Money" for a picture's `set` id, or "". Uses the sets last loaded by any tab. */
export const partOf = (id) => globalThis.ArmorySets?.partOf(sets, id) ?? "";
/** Keeps the sets the Armory listing gave (graphics-armory.js loads it anyway). */
export function noteSets(list) {
  const was = JSON.stringify(sets);
  sets = list ?? [];
  renderButton();
  // a tab drawn before the sets were known shows its "Part of set" lines now
  if (JSON.stringify(sets) !== was) dialog.dispatchEvent(new CustomEvent("gfx-sets-known"));
}

function renderButton() {
  wearBtn.hidden = !sets.length;
}

function say(text, bad = false) {
  // the status line of whichever tab is showing
  const line = [$("gfx-status"), $("gfx-a-status")].find((l) => l && !l.closest("[hidden]"));
  if (!line) return;
  line.textContent = text;
  line.classList.toggle("bad", bad);
}

function openMenu() {
  if (!menu.hidden) { menu.hidden = true; return; }
  menu.replaceChildren(...sets.map((s) => {
    const b = document.createElement("button");
    b.type = "button";
    b.textContent = s.name;
    b.addEventListener("click", () => { menu.hidden = true; void wearSet(s); });
    return b;
  }));
  menu.hidden = false;
  menu.querySelector("button")?.focus();
}

async function wearSet(set) {
  const Sets = globalThis.ArmorySets;
  if (!Sets) return say("Sets didn't load. Reload the page.", true);
  let armory, yard;
  try { [armory, yard] = await Promise.all([getJson("/armory"), getJson("/shipyard")]); }
  catch (error) { return say(error.message, true); }
  noteSets(armory.sets);
  const kind = (k) => armory.kinds.find((x) => x.name === k);
  const list = Sets.members(set.id, armory.items, yard.ships);
  if (!list.length) return say(`${set.name} is empty. Put pictures in it on the Armory page.`, true);
  const go = await Sets.confirm({
    title: `Wear set: ${set.name}`, list, ok: "Wear set",
    replacedNote: "What it replaces stays in your Armory.",
    env: {
      label: (k) => kind(k)?.label ?? k,
      usable: (k) => (kind(k) ? true : "the Armory doesn't keep this any more"),
      wornItem: (k) => { const id = armory.slots?.[k]?.[0] || 0; return id ? { id, name: armory.items.find((i) => i.id === id)?.name ?? "one of yours" } : null; },
      wornPatches: (k) => globalThis.ArmoryIcons?.wornPatches(armory, k) ?? [],
      wornShip: (n) => { const id = yard.slots?.[n - 1] || 0; return id ? { id, name: yard.ships.find((s) => s.id === id)?.name ?? "one of yours" } : null; },
    },
  });
  if (!go) return;
  say(`Wearing ${set.name}…`);
  const done = [];
  try {
    for (const s of go.steps) {
      if (s.member.what === "ship") {
        await postJson("/shipyard/slot", { slot: s.slot, id: s.member.id });
        globalThis.dareShips?.set(s.slot, await bytesOf(`${ACCT}/shipyard/sheet?id=${s.member.id}`));
        done.push(`${s.member.name} as the ${s.where}`);
      } else {
        await postJson("/armory/slot", { kind: s.kind, ship: 0, id: s.member.id });
        // single icons go over the sheet in use, so graphics-armory.js composes that kind afresh
        if (globalThis.ArmoryIcons?.holdsCells(s.kind) && globalThis.dareArmoryCells) await globalThis.dareArmoryCells(s.kind);
        else if (s.kind !== "banner") globalThis.dareGraphics?.set(s.kind, await bytesOf(`${ACCT}/armory/sheet?id=${s.member.id}`));
        done.push(`${s.member.name} ${s.over ? "" : "as "}${s.where.toLowerCase()}`);
      }
    }
    say(`You wear ${set.name} now: ${done.join(", ")}.`);
  } catch (error) {
    say(`${done.length ? `Put on ${done.join(", ")}; then: ` : ""}${error.message}`, true);
  } finally {
    dialog.dispatchEvent(new CustomEvent("gfx-armory-changed"));
  }
}

wearBtn.addEventListener("click", openMenu);
menu.addEventListener("keydown", (e) => { if (e.key === "Escape") { e.stopPropagation(); e.preventDefault(); menu.hidden = true; wearBtn.focus(); } });
document.addEventListener("click", (e) => { if (!menu.hidden && !menu.contains(e.target) && e.target !== wearBtn) menu.hidden = true; });
dialog.addEventListener("close", () => { menu.hidden = true; });
// Opening the overlay learns the pilot's sets (signed out: none, and no button).
new MutationObserver(() => {
  if (dialog.open) void getJson("/armory").then((a) => noteSets(a.sets), () => noteSets([]));
}).observe(dialog, { attributes: true, attributeFilter: ["open"] });
