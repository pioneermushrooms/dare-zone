// The in-game Armory overlay's tab bar (Ships, Weapons, Items & effects) and its "Use my own" switch.
//
// Everything a pilot makes or keeps lives in their Armory: ships (the shipyard API) and weapons,
// items, effects, map art and banners (/account/api/armory). The three tabs are one panel
// (graphics.js) showing different groups; the bar tells it which with a "gfx-tab" event
// (detail: "ships", "Weapons" or "other").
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

/** Marks one tab current and tells the panel (graphics.js) which. */
function showTab(tab) {
  for (const t of document.querySelectorAll("#graphics .gfxtabs .tab")) t.setAttribute("aria-current", t === tab ? "page" : "false");
  dialog.dispatchEvent(new CustomEvent("gfx-tab", { detail: tab.dataset.tab }));
}

for (const tab of document.querySelectorAll("#graphics .gfxtabs .tab")) tab.addEventListener("click", () => showTab(tab));
useOwnBox.addEventListener("change", () => void setUseOwn(useOwnBox.checked));
// Opening the overlay refreshes the switch from the account.
new MutationObserver(() => { if (dialog.open) void loadUseOwn().then((on) => { if (on !== null) useOwnBox.checked = on; }); })
  .observe(dialog, { attributes: true, attributeFilter: ["open"] });
