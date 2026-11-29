// The in-game Armory overlay's tab bar (Ships, Weapons, Items & effects) and its "Use my own" switch.
//
// Everything a pilot makes or keeps lives in their Armory: ships (graphics.js, the shipyard API)
// and weapons, items, effects, map art and banners (graphics-armory.js, /account/api/armory).
// Weapons and Items & effects are one panel showing different sections; the bar says which
// (dialog.dataset.armoryGroup) and tells the panels with a "gfx-tab" event.
// "Use my own" off shows the arena's ships and graphics instead, without forgetting the pilot's,
// so switching back is instant. The game is reached through globalThis.dareGraphics (play/start.mjs).
const API = "/account/api/graphics";
const JSON_HEADERS = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };

const $ = (id) => document.getElementById(id);
const dialog = $("graphics");
const useOwnBox = $("gfx-useown");

let signedIn = false;

async function loadUseOwn() {
  try {
    const response = await fetch(API, { credentials: "same-origin", cache: "no-store" });
    if (!response.ok) { signedIn = false; return null; }
    const data = await response.json();
    signedIn = true;
    return !!data.useOwn;
  } catch {
    return null;
  }
}

/** Puts the pilot's switch into the game as it starts. */
async function applyUseOwn() {
  const on = await loadUseOwn();
  if (on === null) return;
  globalThis.dareGraphics?.useOwn(on);
  useOwnBox.checked = on;
}
globalThis.addEventListener("dare-ships-ready", () => void applyUseOwn());

async function setUseOwn(on) {
  globalThis.dareGraphics?.useOwn(on); // at once, signed in or not
  if (!signedIn) return;
  try {
    await fetch(`${API}/use`, { method: "POST", credentials: "same-origin", headers: JSON_HEADERS, body: JSON.stringify({ own: on }) });
  } catch { /* the game already shows it; the account catches up next time */ }
}

/** Shows one tab's panel and tells the panels which (Weapons and Items & effects share one). */
function showTab(tab) {
  const tabs = [...document.querySelectorAll("#graphics .gfxtabs .tab")];
  for (const t of tabs) t.setAttribute("aria-current", t === tab ? "page" : "false");
  for (const id of new Set(tabs.map((t) => t.dataset.panel))) $(id).hidden = id !== tab.dataset.panel;
  dialog.dataset.armoryGroup = tab.dataset.group ?? "";
  dialog.dispatchEvent(new CustomEvent("gfx-tab", { detail: tab.dataset.panel }));
}

for (const tab of document.querySelectorAll("#graphics .gfxtabs .tab")) tab.addEventListener("click", () => showTab(tab));
useOwnBox.addEventListener("change", () => void setUseOwn(useOwnBox.checked));
// Opening the overlay refreshes the switch from the account.
new MutationObserver(() => { if (dialog.open) void loadUseOwn().then((on) => { if (on !== null) useOwnBox.checked = on; }); })
  .observe(dialog, { attributes: true, attributeFilter: ["open"] });
