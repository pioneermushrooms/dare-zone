// Wormhole's page around oss-client's play.mjs: the Foundation front page's panels for the Wormhole zone.
// - config.json (the file play.mjs reads): the zone's address for desktop clients, and its arena: the one picked when
//   the URL names none (as play.mjs does).
// - api/ (the zone's webstatus module, behind the web server): the arenas with their pilot counts, the pilots in the
//   picked arena and its public chat, polled every 5 s, one round at a time. Without it the panels say so, nothing is
//   made up, and it is asked again only once a minute.
// - Enter opens the sign-in window; its form is play.mjs's #login, so submitting it starts the game in the picked arena.
// The DOM-free helpers are exported for tests (tests/js/wormhole-page.test.js).

const POLL_MS = 5000;
const OFF_MS = 60000;      // between tries while api/ does not answer
const SORT_KEY = "wormhole.arenasort";

/** The name players see: ASSS-style public arenas are numbers ("0" is "public", "1" is "public 1"). */
export function arenaLabel(name) {
  const n = String(name ?? "");
  if (n === "" || n === "0") return "public";
  return /^\d+$/.test(n) ? `public ${n}` : n;
}

/** What to send as the arena on Enter: "" for the main public arena, the name otherwise. */
export function arenaValue(name) {
  const n = String(name ?? "");
  return n === "0" ? "" : n;
}

/** Arenas from api/arenas, cleaned and sorted: by pilots (busiest first, then A–Z) or by name. */
export function sortArenas(list, by = "players") {
  const rows = (Array.isArray(list) ? list : [])
    .filter((a) => a && typeof a.name === "string")
    .map((a) => ({ name: a.name, label: arenaLabel(a.name), players: Math.max(0, Number(a.players) || 0) }));
  const byName = (a, b) => a.label.localeCompare(b.label, undefined, { numeric: true });
  return rows.sort(by === "name" ? byName : (a, b) => b.players - a.players || byName(a, b));
}

/** The line under the arena's name: how many are flying there. */
export function metaLine(players) {
  const n = Number(players) || 0;
  return n === 0 ? "Nobody flying yet" : n === 1 ? "1 pilot flying" : `${n} pilots flying`;
}

/** Pilots from api/players grouped by frequency, spectators last (ship 8 or "spec"). */
export function groupPlayers(list) {
  const groups = new Map();
  for (const p of Array.isArray(list) ? list : []) {
    if (!p || typeof p.name !== "string") continue;
    const spec = p.ship === 8 || p.ship === "spec" || p.ship == null;
    const key = spec ? "spec" : String(Number(p.freq) || 0);
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push({ name: p.name, ship: spec ? "" : SHIPS[Number(p.ship)] ?? "" });
  }
  const keys = [...groups.keys()].sort((a, b) => (a === "spec") - (b === "spec") || Number(a) - Number(b));
  return keys.map((k) => ({ title: k === "spec" ? "Spectating" : `Team ${k}`,
    players: groups.get(k).sort((a, b) => a.name.localeCompare(b.name)) }));
}
const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];

/** New chat lines onto what is shown: by id, in order, at most `keep`. */
export function mergeLines(shown, incoming, keep = 200) {
  const byId = new Map((Array.isArray(shown) ? shown : []).map((l) => [l.id, l]));
  for (const l of Array.isArray(incoming) ? incoming : []) if (l && l.id != null) byId.set(l.id, l);
  return [...byId.values()].sort((a, b) => a.id - b.id).slice(-keep);
}

/** hh:mm for a line's time (ms since 1970), in the reader's time zone. */
export function clock(at) {
  const d = new Date(Number(at));
  return Number.isNaN(d.getTime()) ? "" : `${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
}

// ---- the page ------------------------------------------------------------------------------------------------
function page() {
  const $ = (id) => document.getElementById(id);
  const here = (p) => new URL(p, import.meta.url);
  const getJson = (p) => fetch(here(p), { cache: "no-store" }).then((r) => (r.ok ? r.json() : Promise.reject(r.status)));
  const el = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; if (text != null) n.textContent = text; return n; };

  let arenas = [];          // last api/arenas, sorted
  const fromUrl = new URLSearchParams(location.search).get("arena");
  let picked = arenaValue(fromUrl ?? ""); // the arena Enter goes to, as play.mjs takes it ("" = the main public one)
  let chosen = fromUrl != null;           // the URL or the reader picked it; config.json's arena does not override that
  let sort = (() => { try { return localStorage.getItem(SORT_KEY) || "players"; } catch { return "players"; } })();
  let lines = [];
  let after = 0;
  let live = true;          // false while api/arenas does not answer (no webstatus): polled only every OFF_MS then
  let busy = null;          // the round of requests in flight; a slow api/ never gets a second one beside it
  let again = false;        // an arena was picked during a round: refresh its panels when the round ends

  // config.json: the address for desktop clients
  getJson("config.json").then((c) => {
    $("zone-address").textContent = c?.zone ? String(c.zone) : "not set";
    if (!chosen && c?.arena != null && String(c.arena) !== "") { picked = arenaValue(c.arena); renderArenas(); showDest(); refreshArena(); }
  }).catch(() => {});

  // ---- Next stop, and Enter --------------------------------------------------------------------------------
  const current = () => arenas.find((a) => arenaValue(a.name) === picked) ?? { name: picked || "0", label: arenaLabel(picked), players: 0 };
  function showDest() {
    const a = current();
    $("destname").textContent = a.label;
    $("signin-arena").textContent = a.label;
    $("chatarena").textContent = a.label;
    const meta = $("destmeta");
    meta.textContent = live ? metaLine(a.players) : " ";
    meta.classList.toggle("live", live && a.players > 0);
    $("chatcount").textContent = live ? `· ${a.players ? metaLine(a.players).replace(" flying", "") : "nobody here"}` : "";
    $("arena").value = picked;
  }
  // play.mjs drives #start (disabled until the game can load, "Loading n%" while it downloads); Enter asks for the name
  const start = $("start");
  new MutationObserver(() => start.classList.toggle("downloading", /^Loading/.test($("start-label").textContent)))
    .observe($("start-label"), { childList: true, characterData: true, subtree: true });
  const dialog = $("signin");
  start.addEventListener("click", () => {
    $("arena").value = picked;
    dialog.showModal();
    ($("name").value ? $("password") : $("name")).focus();
  });
  $("signin-cancel").addEventListener("click", () => dialog.close());
  $("login").addEventListener("submit", () => { if (dialog.open) dialog.close(); }); // play.mjs handles the submit itself

  // ---- the arena list ------------------------------------------------------------------------------------
  const list = $("arenalist");
  function pick(value) {
    picked = value; chosen = true;
    try { history.replaceState(null, "", value ? `?arena=${encodeURIComponent(value)}` : location.pathname); } catch {}
    lines = []; after = 0; $("chatlines").replaceChildren();
    renderArenas(); showDest(); refreshArena();
  }
  function renderArenas() {
    list.replaceChildren();
    if (!live) { list.append(el("li", "group", "Not available")); return; }
    for (const a of arenas) {
      const li = el("li"); li.setAttribute("role", "option");
      const value = arenaValue(a.name);
      li.id = `arena-opt-${a.name.replace(/[^\w-]/g, "_")}`;
      li.setAttribute("aria-selected", String(value === picked));
      if (value === picked) li.classList.add("current");
      li.append(el("span", "aname", a.label), el("span", `acount${a.players > 0 ? " live" : ""}`, String(a.players)));
      li.addEventListener("click", () => pick(value));
      list.append(li);
    }
    if (!arenas.length) list.append(el("li", "group", "No arenas open"));
  }
  list.addEventListener("keydown", (e) => {
    if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
    e.preventDefault();
    const i = arenas.findIndex((a) => arenaValue(a.name) === picked);
    const next = arenas[Math.max(0, Math.min(arenas.length - 1, i + (e.key === "ArrowDown" ? 1 : -1)))];
    if (next) pick(arenaValue(next.name));
  });
  for (const b of document.querySelectorAll(".sortby button")) {
    b.setAttribute("aria-pressed", String(b.dataset.sort === sort));
    b.addEventListener("click", () => {
      sort = b.dataset.sort;
      try { localStorage.setItem(SORT_KEY, sort); } catch {}
      for (const o of document.querySelectorAll(".sortby button")) o.setAttribute("aria-pressed", String(o === b));
      arenas = sortArenas(arenas, sort); renderArenas();
    });
  }

  // ---- players and chat of the picked arena --------------------------------------------------------------
  function renderPlayers(players) {
    const ul = $("chatplayers");
    ul.replaceChildren();
    for (const g of groupPlayers(players)) {
      ul.append(el("li", "freq", g.title));
      for (const p of g.players) {
        const li = el("li");
        const b = el("button", "player"); b.type = "button";
        b.append(el("span", null, p.name), el("span", "ship", p.ship));
        li.append(b); ul.append(li);
      }
    }
  }
  function renderLines() {
    const ol = $("chatlines");
    const atBottom = ol.scrollHeight - ol.scrollTop - ol.clientHeight < 40;
    ol.replaceChildren();
    for (const l of lines) {
      const li = el("li", `line k-${l.kind === "arena" ? "arena" : "pub"}`);
      const t = el("time", null, clock(l.at)); t.dateTime = new Date(Number(l.at) || 0).toISOString();
      li.append(t);
      if (l.name) li.append(el("span", "from", l.name));
      li.append(el("span", "text", l.text ?? ""));
      ol.append(li);
    }
    if (!lines.length) ol.append(el("li", "line k-arena", live ? "Nothing said here yet." : "Chat isn't available for this zone yet."));
    if (atBottom) ol.scrollTop = ol.scrollHeight;
  }
  function refreshArena() {
    if (busy) { again = true; return busy; }
    busy = arenaRound().finally(() => { busy = null; if (again) { again = false; refreshArena(); } });
    return busy;
  }
  async function arenaRound() {
    if (!live) { lines = []; renderPlayers([]); renderLines(); return; }
    const arena = current().name;
    const q = `arena=${encodeURIComponent(arena)}`;
    const [players, chat] = await Promise.all([
      getJson(`api/players?${q}`).catch(() => null),
      getJson(`api/chat?${q}&after=${after}`).catch(() => null),
    ]);
    if (current().name !== arena) return; // picked another meanwhile
    if (players) renderPlayers(players);
    if (chat && Array.isArray(chat.lines)) {
      lines = mergeLines(lines, chat.lines);
      after = Number(chat.next) || after;
    }
    renderLines();
  }
  function refresh() {
    if (busy) return busy;
    busy = (async () => {
      try {
        arenas = sortArenas(await getJson("api/arenas"), sort);
        live = true;
      } catch {
        live = false; arenas = [];
      }
      renderArenas(); showDest();
      await arenaRound();
    })().finally(() => { busy = null; if (again) { again = false; refreshArena(); } });
    return busy;
  }

  $("chatfold").addEventListener("click", () => {
    const folded = $("chat").classList.toggle("folded");
    $("chatfold").textContent = folded ? "Show" : "Hide";
    $("chatfold").setAttribute("aria-expanded", String(!folded));
  });

  // the next round starts only after this one ends: every POLL_MS, or every OFF_MS while api/ does not answer
  (async function poll() {
    if (!document.hidden && !document.body.classList.contains("playing")) await refresh();
    setTimeout(poll, live ? POLL_MS : OFF_MS);
  })();
}

if (typeof document !== "undefined") page();
