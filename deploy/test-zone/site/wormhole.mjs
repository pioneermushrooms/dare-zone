// Wormhole's page around oss-client's play.mjs: the Foundation front page's panels for the Wormhole zone.
// - config.json (the file play.mjs reads): the zone's address for desktop clients, and its arena: the one picked when
//   the URL names none (as play.mjs does).
// - api/ (the zone's webstatus module, behind the web server): the arenas with their pilot counts, the pilots in the
//   picked arena and its public chat, polled every 5 s, one round at a time. Without it the panels say so, nothing is
//   made up, and it is asked again only once a minute.
// - Enter opens the sign-in window; its form is play.mjs's #login, so submitting it starts the game in the picked arena.
//   On the central biller (config.json "logins": "site") the window says to sign up on the site (play.mjs links it
//   from links.register), or fly as a guest: "Fly as a guest" logs in as guest with no password. If the zone refuses
//   that (the site's biller doesn't take guests yet), the page says guests aren't on yet.
// - Signing in with a Foundation account (config.json "logins": "site"): the sign-in window leads with "Sign in with
//   your Foundation account", a link to the site's /sign-in/pass/ page with this page as `return`. The site signs the player
//   in if needed, gets a single-use game pass (60 s) for one of their pilot names, and comes back here with
//   #name=…&pass=…&exp=… in the address. The page takes it out of the address and history at once, waits for the game
//   to be ready, and logs in with it: one sign-in, on the site. It flies on its own only when this tab set out for the
//   site (TRIP_KEY, set on the way out); a pass that arrives any other way (a link someone sent, which would log the
//   visitor in as someone else's pilot) waits for a click on "Fly as <name>". A pass too close to running out by then
//   (timed from its arrival, not the server's clock) is swapped for a fresh one, once; one that fails says so. The pass
//   goes to play.mjs in a hidden field, so the browser never offers to save it over the player's password. "Make an
//   account" goes through the same page, so a new pilot lands in the zone too. Name and password, and the guest, work.
// - Chat joins the picked arena's chat from the page: api/chat/ws carries the zone's own chat protocol (LOGIN, GO,
//   SEND:PUB; the zone checks the name and password as in the game). While joined the chat comes live from it; on
//   leaving, the page goes back to reading api/chat.
// The DOM-free helpers are exported for tests (tests/js/wormhole-page.test.js).

const POLL_MS = 5000;
const OFF_MS = 60000;      // between tries while api/ does not answer
const SORT_KEY = "wormhole.arenasort";
const GUEST_KEY = "wormhole.guest";   // sessionStorage: "Fly as a guest" started the game (play.mjs reloads when it ends)
export const GUEST_NAME = "guest";
const PASS_KEY = "wormhole.pass";     // sessionStorage: a game pass started the game (play.mjs reloads when it ends)
const BOUNCE_KEY = "wormhole.passbounce"; // sessionStorage: a fresh pass was already fetched once for this arrival
const TRIP_KEY = "wormhole.passtrip";  // sessionStorage: when this tab left for the site's pass page (ms)
/** How long a trip to the site may take and still fly on its own when it comes back (ms): signing in, or signing up. */
export const TRIP_MS = 30 * 60 * 1000;
/** A pass's life, counted from its arrival here (the site makes it just before sending it): 60 s, less a margin for
 *  the redirect. Not from its `exp`, which is the server's clock and may differ from this computer's. */
export const PASS_TTL_S = 55;
const OPEN_NOTE = "New here? Pick a name: the password you first use keeps it yours.";
const SITE_NOTE = "Or your pilot name and password. New here? Make an account on the site, or fly as a guest.";
/** The Foundation site, when config.json's links do not say (they come from the deploy). */
export const SITE_ORIGIN = "https://subspacefoundation.com";
/** A pass with less than this left (seconds) when the game is ready is swapped for a fresh one. */
export const PASS_MARGIN_S = 10;

/** The sign-in window's line for config.json: what a new player does, and whether "Fly as a guest" is offered. */
export function signinNote(config) {
  return config?.logins === "site" ? { text: SITE_NOTE, guest: true } : { text: OPEN_NOTE, guest: false };
}

/** The Foundation site's origin, from config.json's sign-up link (https only); SITE_ORIGIN otherwise. */
export function siteOrigin(config) {
  try {
    const u = new URL(config?.links?.register ?? "");
    if (u.protocol === "https:") return u.origin;
  } catch {}
  return SITE_ORIGIN;
}

/** This page's address to come back to: no fragment, the picked arena in ?arena= ("" = the main public one). */
export function backUrl(href, arena) {
  const u = new URL(href);
  u.hash = "";
  if (arena) u.searchParams.set("arena", arena); else u.searchParams.delete("arena");
  return u.href;
}

/** The site's game pass page, sending the pass back to `back`. */
export function passPage(site, back) {
  const u = new URL("/sign-in/pass/", site);
  u.searchParams.set("return", back);
  return u.href;
}

/** The site's sign-up page, which goes on to the game pass page and so back here, signed in. */
export function signUpPage(site, back) {
  const u = new URL("/sign-up/", site);
  u.searchParams.set("return", passPage(site, back));
  return u.href;
}

/** Whether an address fragment carries a game pass (it is cleared from the address either way). */
export function hasPass(hash) {
  return /(?:^#?|&)pass=/.test(String(hash ?? ""));
}

/** The game pass in an address fragment from the site (#name=…&pass=…&exp=…), checked: a pilot name (1 to 20
 *  characters, no control characters or colon), a pass of 16 to 64 URL-safe characters, and its expiry (Unix s).
 *  null when there is none or it does not read right. */
export function readPass(hash) {
  let q;
  try { q = new URLSearchParams(String(hash ?? "").replace(/^#/, "")); } catch { return null; }
  const name = (q.get("name") ?? "").trim();
  const pass = q.get("pass") ?? "";
  const exp = Number(q.get("exp"));
  if (!name || name.length > 20 || /[\x00-\x1f\x7f:]/.test(name)) return null;
  if (!/^[A-Za-z0-9_-]{16,64}$/.test(pass)) return null;
  if (!Number.isFinite(exp) || exp <= 0) return null;
  return { name, pass, exp };
}

/** Seconds a pass that arrived at `arrivedAt` (ms, this computer's clock) has left at `now` (ms). */
export function passLeft(arrivedAt, now) {
  return PASS_TTL_S - Math.floor((now - arrivedAt) / 1000);
}

/** Whether a pass arriving now should fly on its own: this tab set out for the site (`trip`, ms, from TRIP_KEY) within
 *  TRIP_MS. Anything else (no trip: a link from someone else) waits for a click. */
export function tripStarted(trip, now) {
  const t = Number(trip);
  return trip != null && trip !== "" && Number.isFinite(t) && t > 0 && now - t >= 0 && now - t < TRIP_MS;
}

/** After a game started with a pass ended with `reason`: the line to show instead when the zone refused the pass
 *  (it ran out, or was used already), or null when the game ended some other way. */
export function passRefused(reason) {
  const r = String(reason ?? "").trim();
  if (!r || !/refused|login|password|unknown name|not allowed/i.test(r)) return null;
  return "Your Foundation sign-in ran out before the game started. Press Enter and sign in with Foundation again: it is quick while the site remembers you.";
}

/** After a guest flight ended with `reason` (play.mjs's #status): the line to show instead when the zone refused the
 *  guest login, or null when it ended some other way (left, or the connection was lost). */
export function guestRefused(reason) {
  const r = String(reason ?? "").trim();
  if (!r || !/refused|login|password|account|unknown name|not allowed/i.test(r)) return null;
  return `Guests aren't on yet: make an account on the site to fly. (${r})`;
}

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

/** One line from the zone's chat protocol (api/chat/ws), as the page uses it; null for lines it ignores. */
export function parseChat(line) {
  const s = String(line ?? "");
  const i = s.indexOf(":");
  const type = i < 0 ? s : s.slice(0, i);
  const rest = i < 0 ? "" : s.slice(i + 1);
  const field = (n) => { // the first n fields, then the rest (which may hold colons)
    const out = []; let r = rest;
    for (let k = 0; k < n; k++) { const j = r.indexOf(":"); if (j < 0) return null; out.push(r.slice(0, j)); r = r.slice(j + 1); }
    out.push(r); return out;
  };
  switch (type) {
    case "LOGINOK": return { type: "loginok", name: rest };
    case "LOGINBAD": return { type: "loginbad", reason: rest || "The zone refused the login." };
    case "INARENA": { const f = field(1); return f && { type: "inarena", arena: f[0] }; }
    case "ENTERING": case "LEAVING": case "PLAYER": return { type: "players" };
    case "MSG": {
      const f = field(1); if (!f) return null;
      const [kind, body] = f;
      if (kind === "ARENA" || kind === "SYSOP") return { type: "line", kind: "arena", name: "", text: body };
      if (kind === "PUB" || kind === "PUBM" || kind === "PRIV" || kind === "FREQ") {
        const j = body.indexOf(":"); if (j < 0) return null;
        return { type: "line", kind: kind === "PRIV" ? "priv" : kind === "FREQ" ? "team" : "pub", name: body.slice(0, j), text: body.slice(j + 1) };
      }
      return null;
    }
    default: return null;
  }
}

/** The chat protocol's login line for a name and password from the page (no line breaks; no colon in the name). */
export function loginLine(name, password) {
  const clean = (v) => String(v ?? "").replace(/[\r\n]/g, "");
  return `LOGIN:1;Wormhole web:${clean(name).replace(/:/g, "")}:${clean(password)}`;
}

/** The chat protocol's GO line for an arena name (no line breaks, no colon: one line, one field). */
export function goLine(arena) {
  return `GO:${String(arena ?? "").replace(/[\r\n:]/g, "")}`;
}

/** The chat socket's address for the page's api/chat/ws URL: wss for an https page; plain ws only on localhost
 *  (a password must not cross the network in the clear); null otherwise. */
export function chatSocketUrl(api) {
  const url = new URL(api);
  if (url.protocol === "https:") { url.protocol = "wss:"; return url; }
  const local = url.hostname === "localhost" || url.hostname.endsWith(".localhost") || url.hostname === "[::1]" || /^127\./.test(url.hostname);
  if (url.protocol === "http:" && local) { url.protocol = "ws:"; return url; }
  return null;
}

/** hh:mm for a line's time (ms since 1970), in the reader's time zone. */
export function clock(at) {
  const d = new Date(Number(at));
  return Number.isNaN(d.getTime()) ? "" : `${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
}

// ---- the page ------------------------------------------------------------------------------------------------
function page() {
  const $ = (id) => document.getElementById(id);
  // A game pass from the site (#name=…&pass=…&exp=…) leaves the address and the history entry at once, before
  // anything else runs: never in a bookmark, a shared link, or Back. It is never logged. (A fragment is never sent
  // to a server, nor in a Referer.)
  const arrived = hasPass(location.hash) ? readPass(location.hash) : null;
  const arrivedAt = Date.now();
  if (hasPass(location.hash)) { try { history.replaceState(history.state, "", location.pathname + location.search); } catch {} }
  // did this tab set out for the site? (used up either way)
  let trip = null;
  try { trip = sessionStorage.getItem(TRIP_KEY); sessionStorage.removeItem(TRIP_KEY); } catch {}
  const ownTrip = tripStarted(trip, arrivedAt);
  const setOut = () => { try { sessionStorage.setItem(TRIP_KEY, String(Date.now())); } catch {} };
  let site = SITE_ORIGIN;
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
  let sock = null;          // api/chat/ws while joined (or joining): the chat comes live from it, not from api/chat
  let joined = false;       // in the arena on sock
  let localId = 0;          // ids for lines that came over sock (below api/chat's, which are milliseconds)
  let busy = null;          // the round of requests in flight; a slow api/ never gets a second one beside it
  let again = false;        // an arena was picked during a round: refresh its panels when the round ends

  // a guest flight that ended: if the zone refused the login, say guests aren't on yet in place of play.mjs's line
  let guestTried = false;
  try { guestTried = sessionStorage.getItem(GUEST_KEY) !== null; sessionStorage.removeItem(GUEST_KEY); } catch {}
  if (guestTried) {
    const status = $("status");
    const watch = new MutationObserver(() => {
      if (!status.classList.contains("error") || !status.textContent) return;
      watch.disconnect();
      const line = guestRefused(status.textContent);
      if (line) status.textContent = line;
    });
    watch.observe(status, { childList: true, characterData: true, subtree: true, attributes: true });
    setTimeout(() => watch.disconnect(), 30000);
  }

  // a game started with a pass that ended: if the zone refused the pass (it ran out), say so in place of play.mjs's line
  let passTried = false;
  try { passTried = sessionStorage.getItem(PASS_KEY) !== null; sessionStorage.removeItem(PASS_KEY); } catch {}
  if (passTried) {
    const status = $("status");
    const watch = new MutationObserver(() => {
      if (!status.classList.contains("error") || !status.textContent) return;
      watch.disconnect();
      const line = passRefused(status.textContent);
      if (line) status.textContent = line;
      try { sessionStorage.removeItem(BOUNCE_KEY); } catch {}
    });
    watch.observe(status, { childList: true, characterData: true, subtree: true, attributes: true });
    setTimeout(() => watch.disconnect(), 30000);
  }

  // config.json: the address for desktop clients, and how new players get in (the sign-in window's line)
  getJson("config.json").then((c) => {
    const note = signinNote(c);
    site = siteOrigin(c);
    $("signin-note").textContent = note.text;
    $("signin-guest").hidden = !note.guest;
    $("signin-site").hidden = !note.guest;
    if (note.guest) signUpThroughPass();
    $("signin-site").addEventListener("click", setOut);
    if (arrived) flyWithPass(arrived);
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
    $("signin-site").href = passPage(site, backUrl(location.href, picked));
    dialog.showModal();
    (!$("signin-site").hidden ? $("signin-site") : $("name").value ? $("password") : $("name")).focus();
  });
  // play.mjs makes the "Make an account" link from config.json; send it through the game pass page, so a new pilot
  // comes back here signed in
  function signUpThroughPass() {
    const fix = () => {
      for (const a of $("links").querySelectorAll("a")) {
        if (a.textContent === "Make an account" && !a.dataset.pass) {
          a.dataset.pass = "1";
          a.addEventListener("click", setOut);
          // in this tab, like the Foundation sign-in: the trip mark is this tab's, so a new pilot flies straight in
          // (play.mjs opens its links in a new tab, which would have no mark and ask for a click instead)
          a.removeAttribute("target");
          a.removeAttribute("rel");
        }
        if (a.textContent === "Make an account") a.href = signUpPage(site, backUrl(location.href, picked));
      }
    };
    fix();
    new MutationObserver(fix).observe($("links"), { childList: true });
    $("links").addEventListener("click", fix, true); // the arena may have changed since
  }
  // Fly with a pass from the site: once the game has loaded (a pass lasts 60 s, and the download may take a while),
  // log in with it. One too close to running out is swapped for a fresh one, once. A pass this tab did not set out for
  // waits for the player's click.
  function flyWithPass(pass) {
    if (!ownTrip) {
      const status = $("status");
      status.textContent = `A Foundation sign-in arrived for the pilot ${pass.name}. Fly as ${pass.name} only if that is you. `;
      const b = el("button", "passfly", `Fly as ${pass.name}`);
      b.type = "button";
      b.addEventListener("click", () => { b.remove(); status.textContent = ""; whenReady(pass); });
      status.append(b);
      return;
    }
    whenReady(pass);
  }
  function whenReady(pass) {
    $("name").value = pass.name;
    $("status").textContent = `Signed in as ${pass.name}. Starting the game…`;
    let sawLoading = false;
    const label = $("start-label");
    const ready = () => !start.disabled && (sawLoading ? !/^Loading/.test(label.textContent) : false);
    const go = () => {
      if (passLeft(arrivedAt, Date.now()) < PASS_MARGIN_S) {
        let bounced = false;
        try { bounced = sessionStorage.getItem(BOUNCE_KEY) !== null; } catch {}
        if (!bounced) {
          try { sessionStorage.setItem(BOUNCE_KEY, "1"); } catch {}
          setOut();
          location.replace(passPage(site, backUrl(location.href, picked)));
          return;
        }
        try { sessionStorage.removeItem(BOUNCE_KEY); } catch {}
        $("status").textContent = passRefused("login") ?? "";
        return;
      }
      try { sessionStorage.removeItem(BOUNCE_KEY); sessionStorage.setItem(PASS_KEY, "1"); } catch {}
      $("arena").value = picked;
      // The pass goes to play.mjs in a hidden field: with no password field in the form, the browser has nothing to
      // offer to save, so the player's real saved password is never replaced by a dead pass. play.mjs reads it and
      // empties it once the game has loaded; if loading fails instead, it is emptied here.
      const pw = $("password");
      const kept = { type: pw.type, auto: pw.getAttribute("autocomplete") };
      const putBack = () => {
        pw.value = "";
        pw.type = kept.type;
        if (kept.auto == null) pw.removeAttribute("autocomplete"); else pw.setAttribute("autocomplete", kept.auto);
      };
      pw.type = "hidden";
      pw.setAttribute("autocomplete", "off");
      pw.value = pass.pass;
      const status = $("status");
      const after = new MutationObserver(() => {
        if (document.body.classList.contains("playing") && !pw.value) { after.disconnect(); putBack(); }
        else if (status.classList.contains("error") && status.textContent) { after.disconnect(); putBack(); }
      });
      after.observe(document.body, { attributes: true, attributeFilter: ["class"] });
      after.observe(status, { childList: true, characterData: true, subtree: true, attributes: true });
      setTimeout(() => { after.disconnect(); putBack(); }, 120000);
      $("login").requestSubmit();
    };
    let done = false;
    const check = () => {
      if (done) return;
      if (/^Loading/.test(label.textContent)) sawLoading = true;
      if (ready()) { done = true; watch.disconnect(); go(); }
    };
    const watch = new MutationObserver(check);
    watch.observe(label, { childList: true, characterData: true, subtree: true });
    watch.observe(start, { attributes: true, attributeFilter: ["disabled"] });
    // the game may be loaded from the cache before the first look, or never show progress: go once Enter is on
    setTimeout(() => { if (!done && !start.disabled && !sawLoading) { done = true; watch.disconnect(); go(); } }, 3000);
    setTimeout(() => { if (!done && !start.disabled) { done = true; watch.disconnect(); go(); } }, 45000);
    check();
  }
  $("signin-cancel").addEventListener("click", () => dialog.close());
  $("signin-guest").addEventListener("click", () => {
    $("name").value = GUEST_NAME;
    $("password").value = "";
    try { sessionStorage.setItem(GUEST_KEY, "1"); } catch {}
    $("login").requestSubmit();
  });
  $("login").addEventListener("submit", () => { if (dialog.open) dialog.close(); }); // play.mjs handles the submit itself

  // ---- the arena list ------------------------------------------------------------------------------------
  const list = $("arenalist");
  function pick(value) {
    picked = value; chosen = true;
    try { history.replaceState(null, "", value ? `?arena=${encodeURIComponent(value)}` : location.pathname); } catch {}
    lines = []; after = 0; $("chatlines").replaceChildren();
    if (sock && joined) sock.send(goLine(picked));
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
      const li = el("li", `line k-${l.kind === "arena" ? "arena" : l.kind === "priv" ? "priv" : "pub"}`);
      const t = el("time", null, clock(l.at)); t.dateTime = new Date(Number(l.at) || 0).toISOString();
      li.append(t);
      if (l.name) li.append(el("span", "from", l.kind === "priv" ? `${l.name} (private)` : l.kind === "team" ? `${l.name} (team)` : l.name));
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
      sock ? null : getJson(`api/chat?${q}&after=${after}`).catch(() => null), // joined: the chat comes over sock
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
      renderArenas(); showDest(); chatState();
      await arenaRound();
    })().finally(() => { busy = null; if (again) { again = false; refreshArena(); } });
    return busy;
  }

  // ---- talking: the zone's chat protocol over api/chat/ws -----------------------------------------------------
  const note = (t) => { $("chatnote").textContent = t; };
  function chatState() {
    $("chatform").hidden = !joined;
    $("chatjoin").hidden = joined;
    $("chatgo").disabled = !live || !!sock;
    if (!live && !sock) note("Chat isn't available for this zone yet.");
  }
  function addLine(l) {
    lines = mergeLines(lines, [{ id: ++localId, at: Date.now(), ...l }]);
    renderLines();
  }
  function leave(why) {
    const s = sock; sock = null; joined = false;
    if (s) { try { s.close(); } catch {} }
    lines = []; after = 0; // back to api/chat, from the start, so nothing is shown twice
    note(why || "Read along, or join to talk.");
    chatState(); refreshArena();
  }
  function join(name, password) {
    let url;
    try { url = chatSocketUrl(here("api/chat/ws")); } catch { return; }
    if (!url) { note("Talking from the page needs https."); return; }
    note("Joining…");
    const s = new WebSocket(url);
    sock = s; chatState();
    let ok = false;
    s.addEventListener("open", () => s.send(loginLine(name, password)));
    s.addEventListener("message", (e) => {
      if (s !== sock) return;
      const m = parseChat(e.data);
      if (!m) return;
      if (m.type === "loginok") { ok = true; s.send(goLine(picked)); }
      else if (m.type === "loginbad") leave(m.reason);
      else if (m.type === "inarena") {
        if (!joined) { joined = true; lines = []; renderLines(); }
        note(""); chatState(); $("chatinput").focus();
      } else if (m.type === "line" && joined) addLine(m);
    });
    s.addEventListener("close", () => {
      if (s === sock) leave(ok ? "Chat closed." : "Talking from the page isn't available here.");
    });
  }
  // on a phone the on-screen keyboard covers the bottom of the screen: keep the input and Send in view above it
  const sayInput = $("chatinput");
  const keepSayInView = () => { if (document.activeElement === sayInput) $("chatform").scrollIntoView({ block: "end" }); };
  sayInput.addEventListener("focus", () => setTimeout(keepSayInView, 300));
  globalThis.visualViewport?.addEventListener("resize", keepSayInView);
  const chatDialog = $("chatdialog");
  $("chatgo").addEventListener("click", () => {
    $("chatdialog-arena").textContent = current().label;
    if (!$("chatname").value) $("chatname").value = $("name").value;
    if (!$("chatpass").value) $("chatpass").value = $("password").value;
    chatDialog.showModal();
    ($("chatname").value ? $("chatpass") : $("chatname")).focus();
  });
  $("chatlogin-cancel").addEventListener("click", () => chatDialog.close());
  $("chatlogin").addEventListener("submit", () => join($("chatname").value.trim(), $("chatpass").value));
  $("chatleave").addEventListener("click", () => leave());
  $("chatform").addEventListener("submit", (e) => {
    e.preventDefault();
    const text = $("chatinput").value.replace(/[\r\n]/g, " ").trim();
    if (!text || !sock || !joined) return;
    sock.send(`SEND:PUB:${text}`);
    if (!/^[?*]/.test(text)) addLine({ kind: "pub", name: $("chatname").value.trim(), text }); // the zone doesn't echo it
    $("chatinput").value = "";
  });
  // the game logs in with the same name: leave the page's chat first
  $("login").addEventListener("submit", () => { if (sock) leave(); });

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
