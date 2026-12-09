// Foundation arena pages: public list, player hub (/arena/me), staff view (/arena/staff).
// All data is inserted with textContent (never innerHTML).
"use strict";

const API = "/arena/api";
const HDR = { "X-Requested-With": "dare-arena" };

function el(tag, props, ...children) {
  const e = document.createElement(tag);
  if (props) for (const [k, v] of Object.entries(props)) {
    if (k === "class") e.className = v; else if (k === "text") e.textContent = v; else e.setAttribute(k, v);
  }
  for (const c of children) if (c != null) e.append(c);
  return e;
}
const $ = (id) => document.getElementById(id);
const when = (t) => t ? new Date(t).toISOString().slice(0, 16).replace("T", " ") + " UTC" : "";
function fill(list, items, render, empty) {
  list.replaceChildren(...(items.length ? items.map(render) : [el("li", { class: "dim", text: empty })]));
}
function msg(node, text, ok) { node.textContent = text || ""; node.className = "msg " + (ok ? "ok" : "bad"); }

async function getJson(url) {
  const r = await fetch(url, { credentials: "same-origin" });
  let body = null;
  try { body = await r.json(); } catch { /* not json */ }
  return { status: r.status, body };
}
async function post(url, body, type, signal) {
  const headers = Object.assign({}, HDR);
  if (type) headers["Content-Type"] = type;
  const r = await fetch(url, { method: "POST", credentials: "same-origin", headers, body, signal });
  let data = null;
  try { data = await r.json(); } catch { data = { ok: false, message: "HTTP " + r.status }; }
  return { status: r.status, body: data };
}
const postJson = (path, obj, signal) => post(API + path, JSON.stringify(obj), "application/json", signal);

// ---- views: the side menu shows one <section data-view> at a time (location.hash) ----------------
function showView(name, fallback) {
  const views = [...document.querySelectorAll("section[data-view]")];
  const allowed = (v) => !document.querySelector(`nav.side a[data-view="${v}"]`)?.hidden;
  if (!views.some((s) => s.dataset.view === name) || !allowed(name)) name = fallback;
  for (const s of views) s.hidden = s.dataset.view !== name;
  for (const a of document.querySelectorAll("nav.side a[data-view]"))
    if (a.dataset.view === name) a.setAttribute("aria-current", "page"); else a.removeAttribute("aria-current");
  return name;
}

// ---- public page ------------------------------------------------------------------------------
async function publicPage() {
  const { body } = await getJson(API + "/public");
  if (!body) return;
  fill($("arenas"), body.arenas, (a) => el("li", null,
      el("b", { class: "name", text: a.name }), " ", el("span", { class: "tag " + a.status, text: a.status }),
      el("div", { class: "dim", text: `owner ${a.owner}` + (a.coMods.length ? ` · co-mods ${a.coMods.join(", ")}` : "")
        + (a.status === "Active" ? ` · ${a.players} playing` : "") })), "No player-owned arenas yet. Make the first one.");
  // Arenas launch without approval now; a request only waits when it could not go live.
  if ($("pendingpanel")) $("pendingpanel").hidden = !body.pending.length;
  fill($("pending"), body.pending, (r) => el("li", null,
      el("b", { class: "name", text: r.arena }), ` by ${r.player} · ${when(r.at)}`,
      el("div", { text: r.pitch })), "Nothing waiting.");
  fill($("decisions"), body.decisions, (r) => {
    const launched = r.status === "Approved" && r.decidedBy && r.decidedBy.toLowerCase() === r.player.toLowerCase();
    return el("li", null,
      el("b", { class: "name", text: r.arena }), " ",
      el("span", { class: "tag " + r.status, text: launched ? "Launched" : r.status }),
      launched ? ` by ${r.player} · ${when(r.at)}` : ` ${r.player} · by ${r.decidedBy || "?"}`,
      r.pitch && launched ? el("div", { text: r.pitch }) : null,
      r.reason ? el("div", { class: "dim", text: r.reason }) : null);
  }, "No arenas yet.");
  fill($("events"), body.events, eventItem, "No events yet.");
}

const eventItem = (e) => el("li", null,
  el("span", { class: "dim", text: when(e.at) + " " }), el("b", { class: "name", text: e.arena }),
  ` ${e.kind} by ${e.actor}`, e.detail ? el("div", { class: "dim", text: e.detail }) : null);

// ---- player hub -------------------------------------------------------------------------------
let current = null; // /api/me body

// Sign-in that comes back here: /account/login?next=<this page>, plus a short-lived dare_next
// cookie so a ?weblogin link (opened from the game) lands here too.
function signInHref(page = "/account/login") {
  const here = location.pathname + location.search + location.hash;
  try {
    document.cookie = "dare_next=" + encodeURIComponent(here) + "; Path=/; Max-Age=600; SameSite=Lax"
      + (location.protocol === "https:" ? "; Secure" : "");
  } catch { /* no cookies */ }
  return page + "?next=" + encodeURIComponent(here);
}
function signedIn() {
  if (document.cookie.includes("dare_next=")) {
    try { document.cookie = "dare_next=; Path=/; Max-Age=0; SameSite=Lax"; } catch { /* no cookies */ }
  }
}

async function mePage(arena) {
  const { status, body } = await getJson(API + "/me" + (arena ? "?arena=" + encodeURIComponent(arena) : ""));
  if (status === 401) {
    $("signin").hidden = false; $("hub").hidden = true;
    for (const a of $("signin").querySelectorAll('a[href="/account/login"], a[href="/account/signup"]'))
      a.href = signInHref(a.getAttribute("href"));
    return;
  }
  if (!body) return;
  signedIn();
  current = body;
  $("signin").hidden = true;
  $("hub").hidden = false;
  $("who").textContent = body.player;
  const staff = body.staff || {};
  $("stafflink").hidden = !(staff.approve || staff.decline || staff.create || staff.admin);
  $("staffcreate").hidden = !staff.create;

  const hasArena = !!body.arena;
  for (const a of document.querySelectorAll('nav.side a[data-needs="arena"]')) a.hidden = !hasArena;
  $("arena-context").hidden = !hasArena;
  $("botnav").hidden = !hasArena || body.role !== "owner" || body.status !== "Active" || body.arena.startsWith("#");
  if (hasArena) renderArena(body); else renderNoArena(body);
  route();
}

function route() {
  if (!current) return;
  const want = location.hash.slice(1);
  // leaving the Script tab with unsaved changes asks first; "stay" puts the address back
  if (typeof ScriptTab !== "undefined" && ScriptTab.isShown() && want !== "script" && !ScriptTab.canLeave()) {
    history.replaceState(history.state, "", "#script"); // not location.hash: that would push another history entry
    return;
  }
  const shown = showView(want, current.arena ? "overview" : "make");
  $("arena-context").hidden = !current.arena || shown === "make";
  if (shown === "bots") loadBots(current.arena);
  if (shown === "overview") loadBotSummary(current.arena);
  if (shown === "map") loadLibrary();
  if (shown === "graphics") loadGraphics();
  if (shown === "tiles") openTiles();
  if (shown === "lvz") openLvz();
  if (shown === "gamemode" && typeof GameModeTab !== "undefined") GameModeTab.show();
  if (typeof ScriptTab !== "undefined") {
    if (shown === "script" && current.arena) ScriptTab.show({
      arena: current.arena, private: !!current.private, role: current.role, owner: current.owner,
      hasDraft: (current.arenas || []).some((a) => a.name === "#" + current.arena),
      canPrivacy: canChangePrivacy(current), zoneArena: !current.owner,
    });
    else ScriptTab.hide();
  }
}

/**
 * "Make an arena": open while the account owns fewer than its limit (all its names together,
 * drafts named #... don't count); at the limit, "Request more arenas" asks staff for a higher one.
 */
function renderMake(body) {
  const max = body.maxPerPilot || 10;
  const owned = body.ownedCount ?? 0;
  const full = owned >= max;
  $("maketitle").textContent = full ? `You own ${max} arenas` : "Make an arena";
  $("makeinfo").textContent = full
    ? "That's your limit, for all your pilot names together. Discard one, or ask staff for more."
    : `It's yours at once. Your account owns ${owned} of ${max}.`;
  $("requestform").hidden = full;
  const lr = body.limitRequest || {};
  $("morebox").hidden = !full;
  $("moreform").hidden = !full || !!lr.pending;
  $("morewanted").min = String(max + 1);
  $("morewanted").max = String(lr.maxLimit || 200);
  if (!$("morewanted").value) $("morewanted").value = String(max + 5);
  $("morereason").maxLength = lr.maxReason || 300;
  $("morestate").textContent = lr.pending
    ? `You asked for up to ${lr.pending.wanted} on ${when(lr.pending.at)}. Staff will answer here and in game.`
    : lr.last?.status === "Declined" ? `Staff declined your last request: ${lr.last.note || ""}`
    : lr.last?.status === "Approved" ? `Staff raised your limit to ${lr.last.granted}.`
    : "";
}

function renderNoArena(body) {
  renderMake(body);
  // an old request (from before arenas launched without approval): offer the same name
  if (body.pendingRequest && !$("reqname").value) {
    $("reqname").value = body.pendingRequest.arena;
    $("reqpitch").value = body.pendingRequest.pitch || "";
  }
}

// Whether the signed-in pilot may switch this arena public/private and discard it (script.js has the rule and its tests).
const canChangePrivacy = (body) => typeof ScriptTabCore !== "undefined" ? ScriptTabCore.canChangePrivacy(body) : body?.role === "owner";

function renderArena(body) {
  const owner = body.role === "owner";
  $("arenatitle").textContent = arenaLabel(body.arena);
  const st = $("arenastatus");
  st.textContent = body.status || ""; st.className = "tag " + (body.status || "");
  $("arenameta").textContent = `${owner ? "You own it" : "You are a co-mod"} · owner ${body.owner}`
    + ` · last visited ${when(body.lastEntered)}`;
  $("gocmd").textContent = `?go ${playName(body.arena)}`;
  const pick = $("arenapick");
  $("overview-comods").textContent = body.coMods.join(", ") || "None";
  $("overview-map").textContent = body.map || "No map";
  $("overview-graphics").textContent = String(body.levelFiles.length);
  $("botstile").hidden = $("botnav").hidden;
  $("overview-bots-label").hidden = $("botnav").hidden;
  $("overview-bots").hidden = $("botnav").hidden;
  pick.replaceChildren(...body.arenas.map((a) => {
    const o = el("option", { value: a.name, text: `${arenaLabel(a.name)} (${a.staff ? "staff" : a.role})` });
    if (a.name === body.arena) o.selected = true;
    return o;
  }));
  renderMake(body);

  // owner: public/private switch and discard
  $("ownerbox").hidden = !canChangePrivacy(body);
  showPrivacy(!!body.private);

  // map
  $("maptitle").textContent = body.map || "No map yet";
  $("curmap").textContent = body.map || "(none)";
  $("mapowner").hidden = !owner;
  $("maponly").hidden = owner;
  // graphics
  renderLvz(body.levelFiles, body.limits.maxLevelFiles, owner);
  $("lvzdrop").hidden = !owner;
  $("lvzonly").hidden = owner;
  // settings
  lastSettings = body.settings || [];
  renderSettings(lastSettings);
  loadSettingSets();
  if (body.configMissing) msg($("setmsg"), "This arena's settings file is missing; ask staff.", false);
  // crew
  renderCrew(body.coMods, owner);
  const editor = "/arena/map?arena=" + encodeURIComponent(body.arena);
  $("openeditor").href = editor; $("viewmap").href = editor;
  drawThumb(body.arena);
  renderRestart(body);
  editingForChat(body.arena);
}

// The docked chat (chat.js) follows the arena being edited: "" is the public arenas (arena 0); a draft has no
// public chat, so the chat stays where it is.
function editingForChat(arena) {
  const name = arena === PUBLIC ? "" : arena.startsWith("#") ? null : arena;
  if (name == null) delete document.documentElement.dataset.editingArena;
  else document.documentElement.dataset.editingArena = name;
  dispatchEvent(new CustomEvent("foundation:editing", { detail: { arena: name } }));
}

// ---- restart and enter: the top bar's buttons, the "not live yet" notes, the two dialogs ----------
const PUBLIC = "(public)"; // the public arenas' shared folder; in game it is arena 0
const playName = (arena) => arena === PUBLIC ? "0" : arena;
const arenaLabel = (arena) => arena === PUBLIC ? "Public (0)" : arena;
const enterUrl = (arena) => "/fly.html?arena=" + encodeURIComponent(playName(arena)) + "&enter=1"; // the play page presses Enter
const plural = (n, word) => `${n} ${word}${n === 1 ? "" : "s"}`;
const andList = (xs) => xs.length < 2 ? xs.join("") : xs.slice(0, -1).join(", ") + " and " + xs[xs.length - 1];
let planTimer = 0;

function renderRestart(body) {
  const owner = body.role === "owner";
  const r = body.restart || { running: false, online: 0, onlineNames: [], pending: [], plan: null };
  const pending = owner && r.pending.length > 0;
  $("enterarena").href = enterUrl(body.arena);
  $("ctxonline").textContent = !r.running ? "Nobody in it" : r.online ? `${plural(r.online, "pilot")} in it` : "Only you in it";
  $("restartenter").hidden = !owner;
  $("restartenter").disabled = !pending;
  $("restartenter").title = pending
    ? `Restart so the running arena uses your saved ${andList(r.pending)}, then enter`
    : "Nothing saved is waiting for a restart";
  for (const n of document.querySelectorAll("[data-restart-note]")) {
    n.hidden = !pending;
    if (pending) n.querySelector("span").textContent = `Saved. The running arena isn't using your new ${andList(r.pending)} yet.`;
  }
  clearInterval(planTimer);
  $("restartplan").hidden = !r.plan;
  $("restartcancel").hidden = !owner;
  if (r.plan) {
    const at = new Date(r.plan.at);
    const tick = () => {
      const left = Math.max(0, Math.round((at - Date.now()) / 1000));
      const inText = left >= 3600 ? `${Math.floor(left / 3600)}h ${Math.round(left % 3600 / 60)}m`
        : left >= 60 ? `${Math.floor(left / 60)}m ${left % 60}s` : `${left}s`;
      $("restartplantext").textContent = `Restart scheduled for ${at.toLocaleString()} (in ${inText}) by ${r.plan.by}.`;
      if (left === 0) { clearInterval(planTimer); setTimeout(refreshRestart, 3000); }
    };
    tick();
    planTimer = setInterval(tick, 1000);
  }
}

// /api/me again, but only the restart part is redrawn (keeps the settings list as it is)
async function refreshRestart() {
  const arena = current?.arena;
  if (!arena) return null;
  const { body } = await getJson(API + "/me?arena=" + encodeURIComponent(arena));
  if (!body || current?.arena !== arena) return null;
  current.restart = body.restart;
  renderRestart(current);
  return body.restart;
}

// The web hides the in-game "?recyclearena" advice: the Restart button is right there.
function webMessage(text) {
  if (current?.role !== "owner") return text;
  return (text || "").replace(/\s+The running arena isn't using[^.]*\?recyclearena\./, "")
    .replace(/[;.]\s*[^;.]*\?recyclearena[^.]*\./, ".");
}

async function startRestart(enter) {
  msg($("ctxmsg"), "", true);
  const r = await refreshRestart();
  if (!r) return msg($("ctxmsg"), "Could not reach the server.", false);
  if (!r.running || r.online === 0) return restartNow(enter, null); // nobody to warn: just do it
  openRestartDialog(r, enter);
}

async function restartNow(enter, message) {
  const arena = current.arena;
  const { body } = await postJson("/restart", { arena, message });
  if (body?.ok && enter) { location.href = enterUrl(arena); return true; }
  msg($("ctxmsg"), body?.message || "Could not restart.", !!body?.ok);
  await refreshRestart();
  return !!body?.ok;
}

let restartEnter = false;
function openRestartDialog(r, enter) {
  restartEnter = enter;
  const names = r.onlineNames || [];
  const more = r.online > names.length ? ` and ${r.online - names.length} more` : "";
  $("restarttitle").textContent = `Restart ${current.arena}?`;
  $("restartwho").textContent = `${plural(r.online, "pilot")} ${r.online === 1 ? "is" : "are"} in the arena right now`
    + (names.length ? ` (${names.join(", ")}${more})` : "")
    + ". Restarting disconnects them from the arena for a moment; they're put straight back in with your changes.";
  $("restartnow").textContent = enter ? "Restart now and enter" : "Restart now";
  if (!$("restartat").value) {
    const d = new Date(Date.now() + 15 * 60000 - new Date().getTimezoneOffset() * 60000);
    $("restartat").value = d.toISOString().slice(0, 16);
  }
  msg($("restartdlgmsg"), "", true);
  $("restartdlg").showModal();
  $("restartnow").focus();
}

function wireRestart() {
  $("restartenter").addEventListener("click", () => startRestart(true));
  for (const b of document.querySelectorAll("[data-restart]")) b.addEventListener("click", () => startRestart(false));
  for (const b of document.querySelectorAll("dialog [data-close]")) b.addEventListener("click", () => b.closest("dialog").close());

  $("enterarena").addEventListener("click", (e) => {
    const r = current?.restart;
    if (current?.role !== "owner" || !r?.pending?.length) return; // nothing waiting: just go
    e.preventDefault();
    $("entertext").textContent = `Your saved ${andList(r.pending)} isn't live in the running arena yet.`
      + (r.online ? ` ${plural(r.online, "pilot")} ${r.online === 1 ? "is" : "are"} in it.` : "")
      + " Restart it first?";
    $("enterdlg").showModal();
    $("enterrestart").focus();
  });
  $("enterrestart").addEventListener("click", () => { $("enterdlg").close(); startRestart(true); });
  $("enteranyway").addEventListener("click", () => { location.href = enterUrl(current.arena); });

  $("restartnow").addEventListener("click", async () => {
    $("restartnow").disabled = true;
    try {
      const ok = await restartNow(restartEnter, $("restartmsg").value.trim() || null);
      if (ok) { $("restartdlg").close(); $("restartmsg").value = ""; }
      else msg($("restartdlgmsg"), $("ctxmsg").textContent, false);
    } finally { $("restartnow").disabled = false; }
  });
  $("restartat").addEventListener("input", () => { document.querySelector('input[name="when"][value="at"]').checked = true; });
  $("restartin").addEventListener("input", () => { document.querySelector('input[name="when"][value="in"]').checked = true; });
  $("restartschedule").addEventListener("click", async () => {
    const mode = document.querySelector('input[name="when"]:checked').value;
    const at = mode === "in" ? new Date(Date.now() + Number($("restartin").value) * 60000) : new Date($("restartat").value);
    if (isNaN(at) || at - Date.now() < 10000) return msg($("restartdlgmsg"), "Pick a time in the future.", false);
    if (mode === "in" && !(Number($("restartin").value) >= 1)) return msg($("restartdlgmsg"), "Enter at least 1 minute.", false);
    $("restartschedule").disabled = true;
    try {
      const { body } = await postJson("/restart", { arena: current.arena, message: $("restartmsg").value.trim() || null,
        at: at.toISOString(), every: Number($("restartevery").value) });
      if (!body?.ok) return msg($("restartdlgmsg"), body?.message || "Could not schedule it.", false);
      $("restartdlg").close();
      $("restartmsg").value = "";
      msg($("ctxmsg"), body.message, true);
      await refreshRestart();
    } finally { $("restartschedule").disabled = false; }
  });
  $("restartcancel").addEventListener("click", async () => {
    const { body } = await postJson("/restart/cancel", { arena: current.arena });
    msg($("ctxmsg"), body?.message, !!body?.ok);
    await refreshRestart();
  });
}

// The arena's map, whole, on the overview (flat chart colours; lvl.js).
async function drawThumb(arena, c = $("thumb")) {
  const ctx = c.getContext("2d");
  ctx.fillStyle = "#04070e"; ctx.fillRect(0, 0, c.width, c.height);
  try {
    const r = await fetch(API + "/map?arena=" + encodeURIComponent(arena), { credentials: "same-origin" });
    if (!r.ok || current?.arena !== arena) return;
    const bytes = new Uint8Array(await r.arrayBuffer());
    if (current?.arena !== arena) return;
    const grid = Lvl.parse(bytes).grid;
    if (c.id === "botmap") {
      botMapGrid = grid;
      drawBotWaypoints();
    } else Lvl.drawOverview(c, grid, true);
    return true;
  } catch { /* leave it dark */ }
}

async function loadBotSummary(arena) {
  if ($("botnav").hidden) return;
  const summary = $("overview-bots");
  summary.textContent = "Loading…";
  try {
    const { body } = await getJson(API + "/bots?arena=" + encodeURIComponent(arena));
    if (current?.arena !== arena) return;
    summary.textContent = body?.ok
      ? `${body.bots.filter(bot => bot.deployed).length} deployed / ${body.bots.length} saved`
      : "Unavailable";
  } catch {
    if (current?.arena === arena) summary.textContent = "Unavailable";
  }
}

let botsArena = "";
let botMapGrid = null;
function drawBotWaypoints() {
  if (!botMapGrid) return;
  const c = $("botmap");
  Lvl.drawOverview(c, botMapGrid, false);
  const ctx = c.getContext("2d");
  const points = botLines($("botpoints").value);
  const shown = $("botmode").value === "sentry" ? points.slice(0, 1) : points;
  ctx.font = "bold 10px sans-serif";
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  for (const [i, point] of shown.entries()) {
    const xy = point.split(/\s+/).map(Number);
    if (xy.length !== 2 || xy.some(n => !Number.isInteger(n) || n < 0 || n > 1023)) continue;
    const x = Math.max(8, Math.min(c.width - 8, xy[0] * c.width / 1024));
    const y = Math.max(8, Math.min(c.height - 8, xy[1] * c.height / 1024));
    ctx.fillStyle = "#68e7fa";
    ctx.beginPath();
    ctx.arc(x, y, 7, 0, 2 * Math.PI);
    ctx.fill();
    ctx.fillStyle = "#06101a";
    ctx.fillText(String(i + 1), x, y);
  }
}
async function loadBots(arena) {
  if (botsArena !== arena) {
    botsArena = arena;
    botMapGrid = null;
    $("botform").reset();
    $("botlist").replaceChildren();
    msg($("botmsg"), "", true);
  }
  $("botmap").dataset.arena = "";
  try {
    const { body } = await getJson(API + "/bots?arena=" + encodeURIComponent(arena));
    if (current?.arena !== arena) return;
    if (!body?.ok) return msg($("botmsg"), body?.message || "Could not load bots.", false);
    fill($("botlist"), body.bots, (bot) => {
      const edit = el("button", { type: "button", text: bot.label });
      const remove = el("button", { type: "button", class: "small danger", text: "Remove",
        "aria-label": "Remove " + bot.label });
      edit.onclick = () => editBot(bot);
      remove.onclick = () => changeBot("remove", { arena, label: bot.label });
      edit.className = "bot-name";
      const input = el("input", { type: "checkbox", role: "switch", "aria-label": "Deploy " + bot.label });
      input.checked = bot.deployed;
      const status = el("span", { class: "dim", text: bot.deployed ? "Deployed" : "Stopped" });
      input.onchange = async () => {
        input.disabled = true;
        if (!await changeBot(input.checked ? "deploy" : "stop", { arena, label: bot.label })) {
          input.checked = bot.deployed;
          input.disabled = false;
        }
      };
      const toggle = el("label", { class: "switch bot-switch" }, input, el("span", { class: "track", "aria-hidden": "true" }), status);
      return el("li", { class: "bot-row" }, edit, toggle, remove);
    }, "No bots configured.");
    if (await drawThumb(arena, $("botmap"))) $("botmap").dataset.arena = arena;
  } catch {
    if (current?.arena === arena) msg($("botmsg"), "Could not load bots.", false);
  }
}
const botLines = (value) => value.split(/\r?\n/).map(line => line.trim()).filter(Boolean);
function botFields() {
  const mode = $("botmode").value;
  $("botrangefield").hidden = mode !== "sentry";
  $("botwaypointsfield").hidden = mode === "idle";
  $("botwaypointhint").textContent = {
    patrol: "The bot flies the points in order, then loops.",
    sentry: "The first point is the guard post. Without one, it guards its spawn.",
    fighter: "The bot follows this route when there are no enemies to chase.",
  }[mode] || "";
  $("botchatfields").hidden = !$("botcasual").checked;
  $("botactivitylabel").textContent = ["Rare", "Occasional", "Regular", "Frequent", "Chatty"][$("botactivity").value - 1];
  drawBotWaypoints();
}
function editBot(bot) {
  $("botform").reset();
  $("botpriority").value = ""; // a hidden field is not cleared by reset
  $("botlabel").value = bot.label;
  for (const line of botLines(bot.script)) {
    const [, key, value] = /^(\S+) +(.*)$/.exec(line) || [];
    switch (key) {
      case "ship": $("botship").value = value; break;
      case "team": $("botteam").value = value; break;
      case "priority": $("botpriority").value = value; break; // set by ?bots; kept through a web save
      case "behaviour": $("botmode").value = value; break;
      case "range": $("botrange").value = value; break;
      case "greet": $("botgreet").value = value; break;
      case "botchat": $("botchat").checked = value === "on"; break;
      case "casual":
        [$("botactivity").value, $("botpersonality").value] = value.split(/\s+/);
        $("botcasual").checked = true;
        break;
      case "point": case "reply": {
        const field = $(key === "point" ? "botpoints" : "bot" + key);
        field.value = [field.value, key === "point" ? value : value.replace(/\s+/, " | ")].filter(Boolean).join("\n");
        break;
      }
    }
  }
  botFields();
}
async function changeBot(action, payload) {
  try {
    const { body } = await postJson("/bots/" + action, payload);
    if (current?.arena !== payload.arena) return false;
    msg($("botmsg"), body?.message, body?.ok);
    if (body?.ok) await loadBots(payload.arena);
    return !!body?.ok;
  } catch {
    if (current?.arena === payload.arena) msg($("botmsg"), "Could not update bots.", false);
    return false;
  }
}
function wireBots() {
  for (const id of ["botmode", "botcasual", "botactivity"]) $(id).addEventListener("input", botFields);
  $("botpoints").addEventListener("input", drawBotWaypoints);
  $("botform").addEventListener("reset", () => { $("botpriority").value = ""; setTimeout(botFields, 0); });
  botFields();
  $("botform").onsubmit = (event) => {
    event.preventDefault();
    const script = ["ship " + $("botship").value, "behaviour " + $("botmode").value, "team " + ($("botteam").value || 0)];
    if ($("botpriority").value) script.push("priority " + $("botpriority").value);
    for (const point of botLines($("botpoints").value)) script.push("point " + point);
    if ($("botrange").value) script.push("range " + $("botrange").value);
    if ($("botgreet").value.trim()) script.push("greet " + $("botgreet").value.trim());
    if ($("botcasual").checked) script.push("casual " + $("botactivity").value + " " + $("botpersonality").value);
    if ($("botcasual").checked && $("botchat").checked) script.push("botchat on");
    for (const line of botLines($("botreply").value)) {
      const match = /^(\S+)\s*\|\s*(.+)$/.exec(line);
      if (!match) return msg($("botmsg"), "Use | between the trigger and the custom message.", false);
      if (match[1].length > 24) return msg($("botmsg"), "A reply trigger can be at most 24 characters: " + match[1].slice(0, 24) + "…", false);
      script.push("reply " + match[1] + " " + match[2]);
    }
    changeBot("save", { arena: current.arena, label: $("botlabel").value, script: script.join("\n") });
  };
  $("botmap").onclick = (event) => {
    const c = $("botmap");
    if (c.dataset.arena !== current?.arena) return;
    const r = c.getBoundingClientRect();
    const tile = (v, origin, size) => Math.max(0, Math.min(1023, Math.floor((v - origin) * 1024 / size)));
    const point = tile(event.clientX, r.left, r.width) + " " + tile(event.clientY, r.top, r.height);
    const settings = $("botpoints");
    const points = botLines(settings.value);
    settings.value = ($("botmode").value === "sentry" ? [point, ...points.slice(1)] : [...points, point]).join("\n");
    drawBotWaypoints();
  };
}

// ---- game graphics: a card per replaceable picture (current thumbnail, upload, generate, reset) ----
const GEN_LABELS = { recolor: "Recolour", new: "Random", prompt: "Prompt", ship: "Random", "ship-prompt": "Prompt" };
/** What Generate offers for a picture: Random and Prompt, plus Recolour where Random draws something new. */
function genItems(slot) {
  const g = slot.generate;
  if (isShipSlot(slot.name)) return [{ value: "ship", text: "Random" }, { value: "ship-prompt", text: "Prompt", title: "Describe it and it's painted for you" }];
  const random = g.includes("new") ? "new" : g.includes("recolor") ? "recolor" : null;
  const items = [];
  if (random) items.push({ value: random, text: "Random", title: random === "new" ? "A new look, drawn for you" : "The picture in new colours" });
  if (g.includes("prompt")) items.push({ value: "prompt", text: "Prompt", title: "Describe it and it's painted for you" });
  if (g.includes("recolor") && random !== "recolor") items.push({ value: "recolor", text: "Recolour", title: "This picture in new colours" });
  return items;
}
const PROMPTED = new Set(["prompt", "ship-prompt"]);
let gfxArena = "";

// What you make here is also kept on your account, as in the game's Graphics overlay: weapons in
// your Armory (ships in its Ships section, the shipyard API; everything else in /account/api/armory),
// so you can wear it, download it, or put it
// on another arena later. Other graphics are only the arena's.
const ACCT = "/account/api";
let saved = null; // { armory: items[], ships: ships[], sets: [{ id, name }] } of the signed-in pilot, or null
const isShipSlot = (name) => /^ship[1-8]$/.test(name);
const keepsOnAccount = () => true; // every picture an arena can replace has a home in the Armory
const slug = (text) => String(text).toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 40);

async function loadSaved() {
  const [a, y] = await Promise.all([getJson(ACCT + "/armory"), getJson(ACCT + "/shipyard")]);
  saved = a.body?.ok || y.body?.ok ? { armory: a.body?.ok ? a.body.items : [], ships: y.body?.ok ? y.body.ships : [], sets: a.body?.ok ? a.body.sets ?? [] : [] } : null;
}

/** The pilot's saved items that fit `slot`: Armory items of its kind, or any of their ships. */
function savedFor(slot) {
  if (!saved) return [];
  if (!isShipSlot(slot.name)) return saved.armory.filter((i) => i.kind === slot.name).map((i) => ({ ...i, url: `${ACCT}/armory/sheet?id=${i.id}` }));
  if (isShipSlot(slot.name)) return saved.ships.map((s) => ({ ...s, url: `${ACCT}/shipyard/sheet?id=${s.id}` }));
  return [];
}

function toBase64(bytes) {
  let s = "";
  for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(s);
}

/** Adds a picture to the pilot's Armory (ships through the shipyard API); returns a note for the message. */
async function keepOnAccount(slot, bytes, name, source, prompt = "", cells = undefined, onAdded = null) {
  const ship = isShipSlot(slot.name);
  const api = ship ? "shipyard" : "armory", where = "Armory";
  const payload = { name: (name || slot.label).slice(0, 40), source, sheet: toBase64(bytes) };
  if (prompt) payload.prompt = prompt; // kept, so shared ones can be found by it
  if (!ship) payload.kind = slot.name;
  if (cells) payload.cells = cells; // just those icons (armory-icons.js)
  try {
    const { status, body } = await post(`${ACCT}/${api}/add`, JSON.stringify(payload), "application/json");
    if (status === 401) return ` Sign in to the site to keep it in your ${where} as well.`;
    if (!body?.ok) return ` It wasn't added to your ${where}: ${body?.message || "try again"}`;
    await loadSaved();
    onAdded?.(body.id);
    return ` Added to your ${where}.`;
  } catch {
    return ` It wasn't added to your ${where}.`;
  }
}

/** Saves bytes as a file in the browser's downloads (PNG or BMP, by what they are). */
function saveFile(bytes, stem) {
  const png = bytes[0] === 0x89 && bytes[1] === 0x50;
  const url = URL.createObjectURL(new Blob([bytes], { type: png ? "image/png" : "image/bmp" }));
  const a = el("a", { href: url, download: `${stem}.${png ? "png" : "bmp"}` });
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

/** The picture a card shows, as a file: a stock ship is cut out of the shared ships sheet. */
async function downloadGraphic(arena, slot) {
  try {
    const r = await fetch(`${API}/graphics/image?arena=${encodeURIComponent(arena)}&name=${slot.name}`, { credentials: "same-origin" });
    if (!r.ok) throw new Error();
    const ship = /^ship([1-8])$/.exec(slot.name);
    const stem = ship ? `${slug(slot.label) || slot.name}-rotations` : slot.name;
    if (ship && r.headers.get("X-Graphic-Source") === "stock") {
      const img = await createImageBitmap(await r.blob());
      const h = img.height / 8, c = el("canvas", { width: String(img.width), height: String(h) });
      c.getContext("2d").drawImage(img, 0, (Number(ship[1]) - 1) * h, img.width, h, 0, 0, img.width, h);
      const blob = await new Promise((done) => c.toBlob(done, "image/png"));
      saveFile(new Uint8Array(await blob.arrayBuffer()), stem);
    } else {
      saveFile(new Uint8Array(await r.arrayBuffer()), stem);
    }
  } catch {
    msg($("gfxmsg"), `Couldn't download ${slot.label}.`, false);
  }
}

// ---- icons: /arena/sprites.js, shared across the site: a still first frame that plays on hover ----
const iconCanvas = (size, label) => window.DareSprites.iconCanvas(size, label);
const keyBlack = (img) => window.DareSprites.keyBlack(img);
/** Shows `img` (the part `src` of it, if given) on `canvas` as graphic `name`, black keyed out. */
const showIcon = (canvas, img, name, src = null) => window.DareSprites.showIcon(canvas, keyBlack(img), name, src);
/** Nothing to let go of: an icon only plays while the pointer is over it. */
function sweepIcons() {}

// ---- the Armory tab: a section per group (Ships, Weapons, Items, Effects, Map, Screen, Tilesets) ----
// Each section has one bar (which picture, Upload, Generate) and, for ships and weapons, one shelf
// of the pilot's own Armory for that section; each picture's card keeps only its Download (and Reset).
const gfxPick = new Map(); // group -> the slot name its bar acts on
let tilesets = null; // { max, tilesets: [] } of the signed-in pilot, or null

async function loadTilesets() {
  const { body } = await getJson(API + "/tilesets");
  tilesets = body?.ok ? { max: body.max, tilesets: body.tilesets } : null;
}

/** A Download button drawn as an icon (an arrow into a tray); `label` is its name and tooltip. */
function dlButton(label, extra = "") {
  const b = el("button", { type: "button", class: ("dlicon " + extra).trim(), title: label, "aria-label": label });
  const ns = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(ns, "svg");
  svg.setAttribute("viewBox", "0 0 16 16"); svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS(ns, "path");
  path.setAttribute("d", "M8 2v8M4.5 6.5 8 10l3.5-3.5M2.5 11.5v2h11v-2");
  for (const [k, v] of [["fill", "none"], ["stroke", "currentColor"], ["stroke-width", "1.6"], ["stroke-linecap", "round"], ["stroke-linejoin", "round"]]) path.setAttribute(k, v);
  svg.append(path);
  b.append(svg);
  return b;
}

/** Puts one of the pilot's saved items on the arena's `slot`. */
async function useSaved(arena, slot, item) {
  msg($("gfxmsg"), `Putting ${item.name} on ${slot.label}…`, true);
  // single icons (armory-icons.js) go over the arena's own sheet: only their icons change
  if (window.ArmoryIcons?.isPatch(item)) {
    try {
      const bytes = await window.ArmoryIcons.compose(slot.name, imageUrl(arena, slot.name), [{ url: item.url, cells: item.cells }]);
      await setGraphic(arena, slot, new Blob([bytes], { type: "image/png" }));
    } catch (e) { msg($("gfxmsg"), e.message || `Couldn't put ${item.name} on.`, false); }
    return;
  }
  const r = await fetch(item.url, { credentials: "same-origin" });
  if (!r.ok) return msg($("gfxmsg"), `Couldn't load ${item.name}.`, false);
  await setGraphic(arena, slot, await r.blob());
}

async function downloadUrl(url, stem, what) {
  try {
    const r = await fetch(url, { credentials: "same-origin" });
    if (!r.ok) throw new Error();
    saveFile(new Uint8Array(await r.arrayBuffer()), slug(stem) || "graphic");
  } catch {
    msg($("gfxmsg"), `Couldn't download ${what}.`, false);
  }
}

async function loadGraphics() {
  const arena = current?.arena;
  if (!arena) return;
  const host = $("gfxgroups");
  if (gfxArena !== arena) { host.replaceChildren(el("p", { class: "dim", text: "Loading…" })); gfxArena = arena; sweepIcons(); }
  const [{ body }] = await Promise.all([getJson(API + "/graphics?arena=" + encodeURIComponent(arena)), loadSaved(), loadTilesets()]);
  if (current?.arena !== arena) return;
  if (!body?.ok) { host.replaceChildren(el("p", { class: "msg bad", text: body?.message || "Couldn't load the graphics." })); return; }
  const owner = current.role === "owner";
  const groups = new Map();
  gfxSlots = body.graphics.slots;
  for (const slot of body.graphics.slots) {
    if (!groups.has(slot.group)) groups.set(slot.group, []);
    groups.get(slot.group).push(slot);
  }
  host.replaceChildren(...(owner ? [setsBar(arena)] : []), ...[...groups].map(([group, slots]) => gfxSection(arena, group, slots, owner)), tilesetSection(arena));
  sweepIcons();
}

/** One group: its bar (owner only), its shelf of the pilot's own, then a card per picture. */
function gfxSection(arena, group, slots, owner) {
  let pick = slots.find((s) => s.name === gfxPick.get(group)) ?? slots[0];
  const cards = new Map(slots.map((s) => [s.name, gfxCard(arena, s, owner)]));
  const sec = el("section", { class: "gfxsection", "aria-label": group });
  const head = el("div", { class: "gfxsechead" }, el("h3", { text: group }));
  sec.append(head);
  let shelf = null;
  const choose = (slot) => {
    pick = slot;
    gfxPick.set(group, slot.name);
    for (const [name, card] of cards) card.classList.toggle("picked", owner && name === slot.name);
    if (owner && which) which.value = slot.name;
    if (owner) gen.disabled = !genItems(pick).length;
    if (shelf && isShipSlot(slot.name)) shelf.replaceWith(shelf = savedShelf(arena, slots, pick));
  };
  const ships = isShipSlot(slots[0].name);
  let which = null, gen = null;
  if (owner) {
    // Ships need no choice first: a new ship is put on whichever ship you like afterwards.
    if (!ships && slots.length > 1) {
      which = el("select", { "aria-label": `Which ${group.toLowerCase()} picture`, "data-dd": "" },
        ...slots.map((s) => el("option", { value: s.name, text: s.label })));
      which.addEventListener("change", () => choose(slots.find((s) => s.name === which.value)));
    }
    const file = el("input", { type: "file", accept: ".png,.bmp,.bm2,image/png,image/bmp", hidden: "" });
    const up = el("button", { type: "button", class: "small", text: "Upload…" });
    up.addEventListener("click", () => file.click());
    file.addEventListener("change", async () => {
      const f = file.files[0]; file.value = "";
      if (f) openUpload(arena, pick, f);
    });
    gen = el("button", { type: "button", class: "small", text: "Generate" });
    // Sheets of many small pictures (icons, digits...) are made cell by cell: Generate offers that first.
    window.Dropdown?.menu(gen, () => [
      ...(window.ArmoryKit?.hasCells(pick.name) ? [{ value: "cells", text: "Cell by cell…", title: "Prompt, colour or upload each cell (digits keep their shapes)" }] : []),
      ...genItems(pick)], (mode) => (mode === "cells" ? openArenaCells(arena, pick) : openGenerator(arena, pick, mode)));
    head.append(el("div", { class: "gfxbar" }, which, up, gen, file));
    if (which) window.Dropdown?.enhance(which);
    for (const [name, card] of cards) {
      card.addEventListener("click", (e) => { if (!e.target.closest("button, select, input, a")) choose(slots.find((s) => s.name === name)); });
    }
    if (keepsOnAccount(slots[0])) sec.append(shelf = savedShelf(arena, slots, pick));
  }
  sec.append(el("div", { class: "gfxgrid" }, ...cards.values()));
  choose(pick);
  return sec;
}

/** The pilot's own Armory for this section (its ships, weapons, items...), once: click one to put it on. */
function savedShelf(arena, slots, pick) {
  const ships = isShipSlot(slots[0].name);
  const mine = ships ? savedFor(slots[0]) : slots.flatMap((s) => savedFor(s).map((i) => ({ ...i, slot: s })));
  // Only when there is something of yours; the section's own title says what it is.
  const box = el("div", { class: "saved" });
  if (!mine.length) { box.hidden = true; return box; }
  const list = el("ul", { class: "savedlist", "aria-label": `Yours, from your Armory` });
  box.append(el("span", { class: "savedtag", text: "Yours" }), list);
  for (const it of mine) {
    const slot = it.slot ?? pick;
    let art;
    if (window.ArmoryIcons?.isPatch(it)) art = window.ArmoryIcons.cellsArt(it.url, it.kind, it.cells, 1); // just its icons
    else {
      art = iconCanvas(40, it.name);
      const img = new Image();
      img.addEventListener("load", () => showIcon(art, img, slot.name));
      img.src = it.url;
    }
    const partOf = window.ArmorySets?.partOf(saved?.sets, it.set) ?? "";
    const b = el("button", { type: "button", class: "savedthumb", title: `${it.name}: put it on ${slot.label}${window.ArmoryIcons?.isPatch(it) ? ", over this arena's icons" : ""}${partOf ? ` (${partOf})` : ""}` }, art, el("span", { class: "name", text: it.name }),
      partOf ? el("span", { class: "set", text: partOf }) : null);
    b.addEventListener("click", () => void useSaved(arena, slot, it));
    const dl = dlButton(`Download ${it.name}`, "savedget");
    dl.addEventListener("click", () => void downloadUrl(it.url, it.name, it.name));
    list.append(el("li", null, b, dl));
  }
  return box;
}

// ---- sets: the pilot's own pictures linked under a name (made on the Armory page, armory-sets.js) ----
/** The owner's bar over the sections: Use set on this arena, for each of their sets. */
function setsBar(arena) {
  const sets = (saved?.sets ?? []).filter((x) => window.ArmorySets.members(x.id, saved.armory, saved.ships).length);
  const bar = el("div", { class: "gfxsetbar" }, el("h3", { text: "Sets" }));
  if (!sets.length) {
    bar.append(el("span", { class: "dim small", text: saved ? "Link pictures of yours into a set in your Armory, then put the whole set on this arena at once." : "Sign in to use sets from your Armory." }),
      el("a", { class: "btn small ghost", href: "/account/armory#sets", text: "Sets in your Armory" }));
    return bar;
  }
  const use = el("button", { type: "button", class: "small", text: "Use set on this arena" });
  window.Dropdown?.menu(use, sets.map((x) => ({ value: String(x.id), text: x.name })), (v) => void useSet(arena, sets.find((x) => x.id === Number(v))));
  bar.append(use, el("a", { class: "small", href: "/account/armory#sets", text: "Edit sets" }));
  return bar;
}

/** Puts each picture of a set on its arena slot (a ship on the ship picked), after showing what it replaces. */
async function useSet(arena, set) {
  const Sets = window.ArmorySets;
  if (!set) return;
  const list = Sets.members(set.id, saved.armory, saved.ships);
  const custom = (name) => findSlot(name)?.source === "arena";
  const go = await Sets.confirm({
    title: `Use set on this arena: ${set.name}`, list, ok: "Use set",
    whose: "this arena has now",
    replacedNote: "This arena's own picture is not kept anywhere: Download it first if you want it.",
    env: {
      label: (k) => findSlot(k)?.label ?? k,
      usable: (k) => (findSlot(k) ? true : "arenas don't have this"),
      wornItem: (k) => (custom(k) ? { name: `this arena's own ${(findSlot(k)?.label ?? k).toLowerCase()}` } : null),
      // single icons go over this arena's sheet: when it's the arena's own, those icons of it are lost
      wornPatches: (k) => (custom(k) && window.ArmoryIcons?.holdsCells(k)
        ? [{ id: 0, name: "those icons of this arena's own", cells: Array.from({ length: window.ArmoryIcons.gridOf(k).count }, (_, i) => i) }] : []),
      wornShip: (n) => (custom(`ship${n}`) ? { name: `this arena's own ${SHIPS[n - 1]}` } : null),
    },
  });
  if (!go) return;
  const done = [], failed = [];
  for (const s of go.steps) {
    const slot = s.member.what === "ship" ? findSlot(`ship${s.slot}`) : findSlot(s.kind);
    msg($("gfxmsg"), `Putting ${s.member.name} on ${slot.label}…`, true);
    try {
      const url = s.member.what === "ship" ? `${ACCT}/shipyard/sheet?id=${s.member.id}` : `${ACCT}/armory/sheet?id=${s.member.id}`;
      const item = s.member.what === "ship" ? null : saved?.armory.find((i) => i.id === s.member.id);
      let blob;
      if (window.ArmoryIcons?.isPatch(item)) blob = new Blob([await window.ArmoryIcons.compose(slot.name, imageUrl(arena, slot.name), [{ url, cells: item.cells }])]); // over the arena's own icons
      else {
        const r = await fetch(url, { credentials: "same-origin" });
        if (!r.ok) throw new Error(`Couldn't load ${s.member.name}.`);
        blob = await r.blob();
      }
      const { body } = await post(`${API}/graphics/set?arena=${encodeURIComponent(arena)}&name=${slot.name}`, blob, "application/octet-stream");
      if (!body?.ok) throw new Error(webMessage(body?.message) || "It wasn't saved.");
      done.push(`${s.member.name} as ${slot.label}`);
    } catch (e) { failed.push(`${s.member.name}: ${e.message}`); }
  }
  const text = (done.length ? `${set.name} is on this arena: ${done.join(", ")}.` : "") + (failed.length ? ` Not put on: ${failed.join("; ")}` : "");
  msg($("gfxmsg"), text.trim(), !failed.length);
  await loadGraphics();
  if (done.length) { msg($("gfxmsg"), text.trim(), !failed.length); refreshRestart(); }
}

/** The cell editor on one of the arena's sheets of many small pictures: used on the arena, or kept. */
function openArenaCells(arena, slot) {
  void window.ArmoryKit.editCells({
    kind: slot.name, title: `${slot.label}: cells`, sheetUrl: imageUrl(arena, slot.name), name: `${arena} ${slot.label.toLowerCase()}`.slice(0, 40),
    doorUrl: imageUrl(arena, "icondoor"), pictureUrl: API + "/graphics/picture",
    actions: [
      { label: "Use on this arena", primary: true, run: async (bytes, name) => {
        if (!await setGraphic(arena, slot, new Blob([bytes], { type: "image/png" }), { name, source: "uploaded" })) throw new Error($("gfxmsg").textContent || "Couldn't save it.");
        return $("gfxmsg").textContent;
      } },
      { label: "Add to Armory", keeps: true, run: async (bytes, name, { cells } = {}) => {
        const note = (await keepOnAccount(slot, bytes, name, "uploaded", "", cells)).trim();
        if (!note.startsWith("Added")) throw new Error(note || "It wasn't added to your Armory.");
        return `${name} is in your Armory; this arena is unchanged.`;
      } },
    ],
    done: (note) => { msg($("gfxmsg"), note, true); loadGraphics(); },
  });
}

/** The type editor on one of the arena's sheets of types: one type, a row or all of it restyled, then used on the arena or kept. */
function openArenaTypes(arena, slot) {
  const Kit = window.ArmoryKit, stock = `${API}/graphics/image?arena=${encodeURIComponent(arena)}&name=${slot.name}&stock=1`;
  void Kit.editTypes({
    kind: slot.name, title: `${slot.label}: types`, sheetUrl: imageUrl(arena, slot.name), name: `${arena} ${slot.label.toLowerCase()}`.slice(0, 40),
    restyleUrl: API + "/graphics/restyle", fields: { arena, name: slot.name },
    refs: [{ name: "This arena's picture", url: imageUrl(arena, slot.name) }, ...(slot.source === "stock" ? [] : [{ name: "Default", url: stock }])],
    boomUrl: (n) => imageUrl(arena, n), speedFor: (section, key) => Number(findSetting(section, key)?.value) || 0,
    actions: [
      { label: "Use on this arena", primary: true, run: async (bytes, name) => {
        if (!await setGraphic(arena, slot, new Blob([bytes], { type: "image/png" }), { name, source: "generated" })) throw new Error($("gfxmsg").textContent || "Couldn't save it.");
        return $("gfxmsg").textContent;
      } },
      { label: "Add to Armory", run: async (bytes, name) => {
        const note = (await keepOnAccount(slot, bytes, name, "generated", "")).trim();
        if (!note.startsWith("Added")) throw new Error(note || "It wasn't added to your Armory.");
        return `${name} is in your Armory; this arena is unchanged.`;
      } },
    ],
    done: (note) => { msg($("gfxmsg"), note, true); loadGraphics(); },
  });
}

// A picture's card, drawn by armory-kit.js like the Armory page's: name and where it comes from on
// top, the picture (a sheet's every type, or its animation), then Watch it fly, Download, Reset.
const imageUrl = (arena, name) => `${API}/graphics/image?arena=${encodeURIComponent(arena)}&name=${name}`;
function gfxCard(arena, slot, owner) {
  const Kit = window.ArmoryKit;
  const badge = slot.source === "arena" ? "This arena's" : slot.source === "lvz" ? "From " + slot.lvzFile : "Default";
  let art;
  if (Kit.hasTypes(slot.name)) art = Kit.types(imageUrl(arena, slot.name), slot.name, slot.label);
  else if (isShipSlot(slot.name)) { art = el("span", { class: "akwait" }); void shipSprite(art, arena, slot); }
  else art = Kit.sprite(imageUrl(arena, slot.name), slot.name, slot.label);
  const buttons = [];
  if (Kit.flies(slot.name) || isShipSlot(slot.name)) {
    // a ship is flown with the keys, at this arena's speed, thrust and turn rate for it
    const ship = isShipSlot(slot.name);
    const fly = el("button", { type: "button", class: "small ghost", text: "Watch it fly", title: ship ? `Fly ${slot.label} at the game's own size and speed` : `${slot.label} at the game's own size and speed` });
    fly.addEventListener("click", () => void Kit.watch({ title: slot.label, kind: ship ? "ship" : slot.name,
      ...(ship ? { sheet: shipSheet(arena, slot), ship: Number(slot.name.slice(4)) } : { sheetUrl: imageUrl(arena, slot.name) }),
      boomUrl: (n) => imageUrl(arena, n), speedFor: (section, key) => Number(findSetting(section, key)?.value) || 0 }));
    buttons.push(fly);
  }
  if (owner && Kit.hasCells(slot.name)) {
    const cells = el("button", { type: "button", class: "small ghost", text: "Edit…", title: "Change it cell by cell: prompt, colour, upload" });
    cells.addEventListener("click", () => openArenaCells(arena, slot));
    buttons.push(cells);
  }
  if (owner && Kit.hasTypes(slot.name) && (slot.generate ?? []).includes("prompt")) {
    const edit = el("button", { type: "button", class: "small ghost", text: "Edit…", title: "Restyle one type, a row (every level) or all of it: prompt, colour, upload" });
    edit.addEventListener("click", () => openArenaTypes(arena, slot));
    buttons.push(edit);
  }
  buttons.push(Kit.downloadButton(`Download ${slot.label}`, () => void downloadGraphic(arena, slot)));

  if (owner && slot.source === "arena") {
    const reset = el("button", { type: "button", class: "small danger", text: "Reset" });
    reset.addEventListener("click", async () => {
      if (!await Dlg.confirm(`Put ${slot.label} back to the default picture?`, { title: "Reset picture", ok: "Reset", danger: true })) return;
      const { body } = await postJson("/graphics/clear", { arena, name: slot.name });
      msg($("gfxmsg"), webMessage(body?.message), body?.ok);
      if (body?.ok) { loadGraphics(); refreshRestart(); }
    });
    buttons.push(reset);
  }
  return Kit.card({ tag: "div", cls: "gfxcard" + (slot.source === "stock" ? " default" : ""), name: slot.label, badge,
    badgeKind: slot.source === "arena" ? "arena" : "", art, buttons });
}

/** Tilesets: the pilot's own (the Tile Editor's library, the map editor's Tile art). An arena
 *  gets one inside its map, so they're put on from the map editor, not here. */
function tilesetSection(arena) {
  const editor = "/arena/map?arena=" + encodeURIComponent(arena);
  const sec = el("section", { class: "gfxsection", "aria-label": "Tilesets" });
  const file = el("input", { type: "file", accept: ".bmp,.bm2,image/bmp", hidden: "" });
  const up = el("button", { type: "button", class: "small", text: "Upload…" });
  up.addEventListener("click", () => { if (tilesets) file.click(); else msg($("gfxmsg"), "Sign in to keep tilesets.", false); });
  file.addEventListener("change", async () => {
    const f = file.files[0]; file.value = "";
    if (f) await uploadTileset(f);
  });
  const make = el("a", { class: "btn small ghost", href: "#tiles", text: "Draw one" });
  const gen = el("a", { class: "btn small ghost", href: editor, text: "Generate… (map editor)", title: "The map editor's Tile art draws a whole new tileset in a style" });
  sec.append(el("div", { class: "gfxsechead" }, el("h3", { text: "Tilesets" }), el("div", { class: "gfxbar" }, up, make, gen, file)));
  const list = el("ul", { class: "savedlist", "aria-label": "Your tilesets" });
  const sets = tilesets?.tilesets ?? [];
  if (!sets.length) list.append(el("li", { class: "empty", text: tilesets ? "Tilesets you draw, upload or keep from the Foundry land here." : "Sign in to keep tilesets." }));
  for (const t of sets) {
    const url = `${API}/tilesets/file?id=${t.id}`;
    const img = el("img", { class: "tilethumb", src: url, alt: "", loading: "lazy" });
    const open = el("a", { class: "savedthumb", href: editor, title: `${t.name}: put it in the map from Tile art` }, img, el("span", { class: "name", text: t.name }));
    const dl = dlButton(`Download ${t.name} (.bmp)`, "savedget");
    dl.addEventListener("click", () => void downloadUrl(url, t.name, t.name));
    list.append(el("li", null, open, dl));
  }
  sec.append(el("div", { class: "saved tilesets" }, list));
  return sec;
}

async function uploadTileset(f) {
  const bytes = new Uint8Array(await f.arrayBuffer());
  const name = f.name.replace(/\.[^.]+$/, "").slice(0, 40) || "tileset";
  msg($("gfxmsg"), `Keeping ${name}…`, true);
  const { body } = await post(`${API}/tilesets/save?name=${encodeURIComponent(name)}`, JSON.stringify({ bmp: toBase64(bytes), roles: null }), "application/json");
  msg($("gfxmsg"), body?.ok ? `${name} is in your tilesets. Put it in the map from the map editor's Tile art menu.` : (body?.message || "Couldn't keep that tileset."), !!body?.ok);
  if (body?.ok) loadGraphics();
}

const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];

/** A ship's card picture: the arena's own sheet, or its row of the shared stock ships sheet. */
/** A ship slot's 40 headings, black see-through (the stock picture holds all eight ships: its own row of them). */
async function shipSheet(arena, slot) {
  const r = await fetch(imageUrl(arena, slot.name), { credentials: "same-origin" });
  if (!r.ok) throw new Error("Couldn't load the ship.");
  let img = await createImageBitmap(await r.blob());
  if (r.headers.get("X-Graphic-Source") === "stock") {
    const n = Number(slot.name.slice(4)), h = img.height / 8, c = el("canvas", { width: String(img.width), height: String(h) });
    c.getContext("2d").drawImage(img, 0, (n - 1) * h, img.width, h, 0, 0, img.width, h);
    img = c;
  }
  return window.ArmoryKit.keyBlack(img);
}
async function shipSprite(holder, arena, slot) {
  try { holder.replaceWith(window.ArmoryKit.sprite(await shipSheet(arena, slot), "ship", slot.label)); } catch { /* left blank */ }
}

async function drawGraphic(canvas, arena, slot) {
  try {
    const r = await fetch(`${API}/graphics/image?arena=${encodeURIComponent(arena)}&name=${slot.name}`, { credentials: "same-origin" });
    if (!r.ok) return;
    const img = await createImageBitmap(await r.blob());
    const ship = /^ship([1-8])$/.exec(slot.name);
    const h = img.height / 8; // a stock ship is one of the eight in the shared sheet
    showIcon(canvas, img, slot.name, ship && r.headers.get("X-Graphic-Source") === "stock" ? { sx: 0, sy: (Number(ship[1]) - 1) * h, sw: img.width, sh: h } : null);
  } catch { /* leave it blank */ }
}

function paintSheet(canvas, img, sx = 0, sy = 0, sw = img.width, sh = img.height) {
  const k = Math.max(1, Math.min(4, Math.floor(Math.min(640 / sw, 480 / sh)) || 1));
  canvas.width = sw * k; canvas.height = sh * k;
  const ctx = canvas.getContext("2d");
  ctx.imageSmoothingEnabled = false;
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(keyBlack(img), sx, sy, sw, sh, 0, 0, sw * k, sh * k);
}

/** Saves a picture to the arena; a new one (`keep`: { name, source }) is also kept on the pilot's account. */
async function setGraphic(arena, slot, blob, keep = null) {
  msg($("gfxmsg"), `Saving ${slot.label}…`, true);
  const { body } = await post(`${API}/graphics/set?arena=${encodeURIComponent(arena)}&name=${slot.name}`, blob, "application/octet-stream");
  const note = body?.ok && keep ? await keepOnAccount(slot, new Uint8Array(await blob.arrayBuffer()), keep.name, keep.source, keep.prompt) : "";
  msg($("gfxmsg"), webMessage(body?.message) + note, body?.ok);
  if (body?.ok) { loadGraphics(); refreshRestart(); }
  return !!body?.ok;
}

// Generate: a preview first; "Use this" saves it to the arena.
let gfxSlots = []; // the arena's graphic slots, as last loaded
const findSlot = (name) => gfxSlots.find((s) => s.name === name);
let gen = null; // { arena, slot, mode, prompt, png }
/** Fills the dialog's "Use on" ship choice (ships only), starting at `slot`. */
function targetFor(slot) {
  const ship = isShipSlot(slot.name);
  $("gfxtargetbox").hidden = !ship;
  if (ship) {
    $("gfxtarget").replaceChildren(...SHIPS.map((n, i) => el("option", { value: `ship${i + 1}`, text: n })));
    $("gfxtarget").value = slot.name;
  }
}
/** The Generate window's picture as the site shows it (a grid of types, or one picture playing), not the raw sheet. */
async function showGenerated(slot, bytes) {
  const img = keyBlack(await createImageBitmap(new Blob([bytes])));
  window.ArmoryKit.preview($("gfxart"), img, isShipSlot(slot.name) ? "ship" : slot.name, slot.label);
}
// The prompt starts empty for each new picture; Up and Down step through earlier prompts (shared with the Armory page).
let gfxPrompts = null;
function openGenerator(arena, slot, mode) {
  gen = { arena, slot, mode, prompt: "", png: null };
  gfxPrompts ??= window.ArmoryKit.promptBox($("gfxprompt"));
  gfxPrompts.clear();
  $("gfxdraw").textContent = "Draw";
  $("gfxdlgtitle").textContent = isShipSlot(slot.name) ? `New ship: ${GEN_LABELS[mode]}` : `New ${slot.label.toLowerCase()}: ${GEN_LABELS[mode]}`;
  $("gfxpromptform").hidden = !PROMPTED.has(mode);
  // how the prompt is used: Start clean (the default) or the game's look, for sheets that offer it
  // Make: anything, a new one, or Restyle (which opens the picture picker: a default or Armory picture); Palette below
  gen.guideOf = PROMPTED.has(mode) ? window.ArmoryKit.guideChoice($("gfxguidebox"), slot.name) : async () => ({});
  gen.lookOf = PROMPTED.has(mode) ? window.ArmoryKit.lookChoice($("gfxlookbox"), slot.name, gen.guideOf) : () => ({});
  if (!PROMPTED.has(mode)) { $("gfxlookbox").hidden = true; $("gfxguidebox").hidden = true; }
  $("gfxagain").hidden = false;
  // A prompt's Again is another take of the same description (most are drawn already); change the words and Draw for a new one.
  $("gfxagain").textContent = PROMPTED.has(mode) ? "Another take" : "Again";
  $("gfxagain").title = PROMPTED.has(mode) ? "Another version of the same description" : "";
  targetFor(slot);
  $("gfxturnbox").hidden = true;
  $("gfxfront").hidden = true; $("gfxfront").replaceChildren();
  $("gfxfly").hidden = true;
  $("gfxart").replaceChildren();
  $("gfxuse").disabled = true; $("gfxkeep").disabled = $("gfxpublish").disabled = true; $("gfxagain").disabled = true;
  msg($("gfxdlgmsg"), PROMPTED.has(mode) ? "Describe it, then Draw. It takes up to a minute." : "", true);
  $("gfxdlg").showModal();
  if (PROMPTED.has(mode)) $("gfxprompt").focus(); else runGenerator();
}

/** Watch it fly in the Generate window: shown once there's a draft of something that flies (a ship, bullets, bombs...). */
function showFly() { $("gfxfly").hidden = !(gen?.png && (isShipSlot(gen.slot.name) || window.ArmoryKit.flies(gen.slot.name))); }

async function runGenerator() {
  if (!gen) return;
  const run = gen;
  const dlg = $("gfxdlg");
  let guide = {};
  if (PROMPTED.has(run.mode) && !run.batch) {
    try { guide = await run.guideOf(); } catch (e) { msg($("gfxdlgmsg"), e.message, false); return; }
  }
  dlg.classList.add("busy");
  $("gfxuse").disabled = true; $("gfxkeep").disabled = $("gfxpublish").disabled = true; $("gfxagain").disabled = true; $("gfxdraw").disabled = true;
  msg($("gfxdlgmsg"), "", true);
  const stopWait = waitingFor(run);
  try {
    // Again on a prompt continues its run (run.batch): the generator shows a take unlike the ones shown.
    const { body } = await postJson("/graphics/generate", run.batch
      ? { arena: run.arena, name: run.slot.name, mode: run.mode, batch: run.batch }
      : { arena: run.arena, name: run.slot.name, mode: run.mode, prompt: run.prompt || null, ...(run.lookOf?.() ?? {}), ...guide }, stopWait.signal);
    if (gen !== run) return;
    if (!body?.ok || !body.sheet) { run.batch = null; msg($("gfxdlgmsg"), body?.message || "Couldn't draw that.", false); return; }
    run.batch = body.batch || null;
    run.png = Uint8Array.from(atob(body.sheet), (ch) => ch.charCodeAt(0));
    run.turned = turnChoiceFor(run);
    await showGenerated(run.slot, run.png);
    $("gfxfront").dataset.open = ""; // a new draft starts with Realign front closed
    frontFor(run);
    if (PROMPTED.has(run.mode)) $("gfxdraw").textContent = "Draw again";
    msg($("gfxdlgmsg"), PROMPTED.has(run.mode) ? "Use it on this arena, just add it to your Armory, change the words and Draw again, or get Another take." : "Use it on this arena, just add it to your Armory, or try Again.", true);
    $("gfxuse").disabled = false; $("gfxkeep").disabled = $("gfxpublish").disabled = false; showFly();
  } catch (e) {
    msg($("gfxdlgmsg"), window.ArmoryKit.aborted(e) ? "Cancelled." : "Couldn't reach the generator.", window.ArmoryKit.aborted(e));
  } finally {
    stopWait();
    dlg.classList.remove("busy");
    $("gfxagain").disabled = PROMPTED.has(run.mode) && !run.prompt;
    $("gfxdraw").disabled = false;
  }
}

/** The dialog's Turn choice for a generated picture: a tumbling item's axis, or a ship relit (not for recolours). */
const turnChoiceFor = (run) => window.ArmoryKit.turnChoice($("gfxturnbox"), run.mode === "recolor" ? "" : run.slot.name, run.png, API + "/graphics/turn", HDR, (how) => void turnGenerated(run, how));
/** A ship's front: click the frame that points up (armory-kit frontChoice); the Turn toggles then start from it. */
function frontFor(run) {
  const box = $("gfxfront");
  if (!isShipSlot(run.slot.name)) { box.hidden = true; box.replaceChildren(); return; }
  void window.ArmoryKit.frontChoice(box, run.png, async (bytes) => {
    if (gen !== run) return;
    run.png = bytes; run.type = "image/png";
    if (run.mode !== "upload") run.turned = turnChoiceFor(run);
    await showGenerated(run.slot, run.png);
  });
}
/** The dialog's picture turned another way (the Turn toggles). */
async function turnGenerated(run, how) {
  if (!run?.turned || gen !== run) return;
  run.turned.busy(true); $("gfxuse").disabled = true; $("gfxkeep").disabled = $("gfxpublish").disabled = true;
  try {
    if (!("madeType" in run)) run.madeType = run.type;
    run.png = await run.turned(how);
    run.type = how === run.turned.made ? run.madeType : "image/png";
    if (gen === run) { await showGenerated(run.slot, run.png); frontFor(run); msg($("gfxdlgmsg"), "", true); }
  } catch (e) { if (gen === run) msg($("gfxdlgmsg"), e.message, false); }
  finally { run.turned.busy(false); $("gfxuse").disabled = false; $("gfxkeep").disabled = $("gfxpublish").disabled = false; showFly(); }
}

/** Upload: shown first, like a generated one, then used on this arena or just kept. */
async function openUpload(arena, slot, file) {
  const bytes = new Uint8Array(await file.arrayBuffer());
  gen = { arena, slot, mode: "upload", prompt: "", png: bytes, type: file.type || "image/png", name: file.name.replace(/\.[^.]+$/, "").slice(0, 40) };
  $("gfxturnbox").hidden = true; // an upload keeps its own frames
  $("gfxdlgtitle").textContent = isShipSlot(slot.name) ? `Upload a ship: ${file.name}` : `Upload ${slot.label.toLowerCase()}: ${file.name}`;
  $("gfxpromptform").hidden = true; $("gfxlookbox").hidden = true; $("gfxguidebox").hidden = true; $("gfxfly").hidden = true;
  $("gfxagain").hidden = true;
  targetFor(slot);
  $("gfxdlg").showModal();
  try {
    await showGenerated(slot, bytes);
    $("gfxfront").dataset.open = ""; // a new draft starts with Realign front closed
    frontFor(gen);
    msg($("gfxdlgmsg"), "Use it on this arena, or just add it to your Armory. It must keep the game's size and frame layout.", true);
    $("gfxuse").disabled = false; $("gfxkeep").disabled = $("gfxpublish").disabled = false; showFly();
  } catch {
    msg($("gfxdlgmsg"), "That file isn't a picture the browser can read.", false);
    $("gfxuse").disabled = true; $("gfxkeep").disabled = $("gfxpublish").disabled = true;
  }
}

// The drawing popup while the generator works (armory-kit busy): what it's doing, the time so far,
// and Cancel. Returns a function that closes it, carrying the fetch's abort signal.
function waitingFor(run) {
  const prompted = PROMPTED.has(run.mode);
  const what = run.mode === "ship" ? "Building a random ship" : run.mode === "ship-prompt" ? "Painting your ship"
    : run.mode === "recolor" ? "Recolouring" : run.mode === "new" ? `Drawing a new ${run.slot.label.toLowerCase()}` : `Painting your ${run.slot.label.toLowerCase()}`;
  const pop = window.ArmoryKit.busy(what + "…", prompted ? "usually 20–60 s" : "");
  const stop = () => pop.done();
  stop.signal = pop.signal;
  return stop;
}

function wireGraphics() {
  $("gfxpromptform").addEventListener("submit", (e) => {
    e.preventDefault();
    if (!gen) return;
    gen.prompt = $("gfxprompt").value.trim();
    gen.batch = null; // Draw starts a new run of tries
    if (!gen.prompt) return msg($("gfxdlgmsg"), "Describe what to draw.", false);
    gfxPrompts?.remember(gen.prompt);
    runGenerator();
  });
  $("gfxagain").addEventListener("click", runGenerator);
  const keepInfo = () => gen.mode === "upload" ? { name: gen.name, source: "uploaded", prompt: "" }
    : { name: `New ${isShipSlot(gen.slot.name) ? "ship" : gen.slot.label.toLowerCase()}`, source: PROMPTED.has(gen.mode) ? "generated" : "random", prompt: PROMPTED.has(gen.mode) ? gen.prompt : "" };
  $("gfxuse").addEventListener("click", async () => {
    if (!gen?.png) return;
    $("gfxuse").disabled = true;
    const slot = isShipSlot(gen.slot.name) ? (findSlot($("gfxtarget").value) ?? gen.slot) : gen.slot;
    if (await setGraphic(gen.arena, slot, new Blob([gen.png], { type: gen.type || "image/png" }), keepInfo())) { gen.done = true; $("gfxdlg").close(); }
    else { msg($("gfxdlgmsg"), $("gfxmsg").textContent, false); $("gfxuse").disabled = false; }
  });
  // Add to Armory; Publish also shares that copy on the Foundry (ArmoryKit.publishKept). The arena is unchanged.
  const keepIt = async (publish) => {
    if (!gen?.png) return;
    $("gfxkeep").disabled = $("gfxpublish").disabled = true;
    const k = keepInfo(), ship = isShipSlot(gen.slot.name);
    let id = 0;
    const note = (await keepOnAccount(gen.slot, gen.png, k.name, k.source, k.prompt, undefined, (x) => { id = x; })).trim();
    if (!note.startsWith("Added")) { msg($("gfxdlgmsg"), note, false); $("gfxkeep").disabled = $("gfxpublish").disabled = false; return; }
    let text = `${k.name || "It"} is in your Armory; this arena is unchanged.`;
    if (publish) {
      try { await window.ArmoryKit.publishKept(ship ? "shipyard" : "armory", id, ship ? "ship" : gen.slot.name, k.name); text = `${k.name || "It"} is in your Armory and on the Foundry; this arena is unchanged.`; }
      catch (e) { text = `${k.name || "It"} is in your Armory, but it wasn't published: ${e.message}`; }
    }
    gen.done = true; msg($("gfxmsg"), text, !text.includes("wasn't")); $("gfxdlg").close(); loadGraphics();
  };
  $("gfxkeep").addEventListener("click", () => void keepIt(false));
  $("gfxpublish").addEventListener("click", () => void keepIt(true));
  // Watch it fly: the draft itself (gen.png as it is now), at this arena's speeds; a ship flies as the one it's for
  $("gfxfly").addEventListener("click", async () => {
    if (!gen?.png) return;
    const ship = isShipSlot(gen.slot.name), arena = gen.arena;
    const slot = ship ? (findSlot($("gfxtarget").value) ?? gen.slot) : gen.slot;
    try {
      await window.ArmoryKit.watch({ title: `New ${ship ? "ship" : gen.slot.label.toLowerCase()}`, kind: ship ? "ship" : gen.slot.name,
        sheet: keyBlack(await createImageBitmap(new Blob([gen.png]))), ...(ship ? { ship: Number(slot.name.slice(4)) || 1 } : {}),
        boomUrl: (n) => imageUrl(arena, n), speedFor: (section, key) => Number(findSetting(section, key)?.value) || 0 });
    } catch { msg($("gfxdlgmsg"), "That picture can't be flown.", false); }
  });
  $("gfxdlg").addEventListener("close", () => { gen = null; });
  // A drawn picture not yet used or kept: closing the window (Esc, Cancel, leaving the page) asks first.
  window.ArmoryKit.guardDraft($("gfxdlg"), { dirty: () => !!(gen?.png && !gen.done && gen.mode !== "upload"), save: () => keepIt(false) });
}

function renderLvz(files, max, owner) {
  $("lvzcount").textContent = `${files.length} of ${max} files.`;
  fill($("lvzlist"), files, (f) => {
    const li = el("li", null, el("span", { class: "name", text: f }));
    if (owner) {
      const b = el("button", { type: "button", class: "small danger", text: "Remove" });
      b.setAttribute("aria-label", `Remove ${f}`);
      b.addEventListener("click", () => removeLvz(f));
      li.append(b);
    }
    return li;
  }, "No graphics yet.");
}

function renderCrew(coMods, owner) {
  fill($("comodlist"), coMods, (name) => {
    const li = el("li", null, el("span", { class: "name", text: name }));
    if (owner) {
      const b = el("button", { type: "button", class: "small danger", text: "Remove" });
      b.setAttribute("aria-label", `Remove ${name} as co-mod`);
      b.addEventListener("click", () => changeCoMod("remove", name));
      li.append(b);
    }
    return li;
  }, "No co-mods yet.");
  $("comodform").hidden = !owner || coMods.length >= 5;
  $("crewonly").hidden = owner;
}

async function changeCoMod(action, name) {
  if (action === "remove" && !await Dlg.confirm(`Remove ${name} as co-mod of ${current.arena}?`, { title: "Remove co-mod", ok: "Remove", danger: true })) return;
  const { body } = await postJson("/comod", { arena: current.arena, action, player: name });
  msg($("comodmsg"), body.message, body.ok);
  if (body.ok) { $("comodname").value = ""; mePage(current.arena); }
}

// ---- settings: grouped into tabs. Switches for on/off settings, a slider and number box for numbers with a
// known range, a list for named choices, text otherwise. Each setting's help shows on hover, focus or tap. ----
const SHIP_SECTIONS = ["All", "Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark", "LegalShip"];
const SETTING_TABS = [
  { id: "ships", label: "Ships", sections: SHIP_SECTIONS },
  { id: "weapons", label: "Weapons", sections: ["Bullet", "Bomb", "Mine", "Burst", "Repel", "Rocket", "Brick", "Decoy", "Shrapnel", "Thor", "Portal"] },
  { id: "prizes", label: "Prizes and buying", sections: ["Prize", "PrizeWeight", "DPrizeWeight", "Cost", "Buy"] },
  { id: "game", label: "Game rules", sections: ["General", "Misc", "Kill", "Team", "Spawn", "Spectator", "Periodic", "Radar", "Toggle", "Door", "Wormhole", "Notify"] },
  { id: "flags", label: "Flags and balls", sections: ["Flag", "Soccer", "King", "Koth", "Bounty"] },
  { id: "chat", label: "Chat and voice", sections: ["Chat", "Message", "Voice"] },
  { id: "net", label: "Lag and network", sections: ["Lag", "Latency", "Net", "Routing", "Security"] },
];
const isMessageKey = (section, key) => section.toLowerCase() === "misc" && /^(greetmessage|periodicmessage\d)$/i.test(key);
const tabOf = (section) => SETTING_TABS.find((t) => t.sections.some((x) => x.toLowerCase() === section.toLowerCase()))?.id ?? "other";
let settingTab = "all";
const isInt = (v) => v != null && v !== "" && /^-?\d+$/.test(String(v).trim());
const isTrue = (v) => /^(1|true|yes|on|-?[1-9]\d*)$/i.test(String(v ?? "").trim());
const isBoolSetting = (st) => st.type === "bool" || /^(true|false)$/i.test(String(st.default ?? "")) || (String(st.min) === "0" && String(st.max) === "1");
// the value a setting has, normalised so "True" and "1" compare equal
const norm = (st, v) => (isBoolSetting(st) ? (isTrue(v) ? "1" : "0") : String(v ?? "").trim());
const isChanged = (st) => st.value != null && st.default != null && norm(st, st.value) !== norm(st, st.default);

async function saveSetting(section, key, value, node) {
  const { body } = await postJson("/settings", { arena: current.arena, section, key, value });
  msg(node, webMessage(body.message), body.ok);
  if (body.ok) {
    const st = findSetting(section, key);
    if (st) st.value = value;
  }
  if (body.ok && /recyclearena/.test(body.message || "")) refreshRestart();
  return body.ok;
}
const findSetting = (section, key) => lastSettings.find((x) => x.section.toLowerCase() === section.toLowerCase())
  ?.settings.find((x) => x.key.toLowerCase() === key.toLowerCase());

function settingInput(s, st, saveBtn, row) {
  const label = `${s.section}:${st.key}`;
  const shown = st.value != null && st.value.trim() !== "" ? st.value : st.default;
  if (isBoolSetting(st)) {
    const box = el("input", { type: "checkbox", role: "switch", "aria-label": label });
    box.checked = isTrue(shown);
    const wrap = el("label", { class: "switch bot-switch" }, box, el("span", { class: "track", "aria-hidden": "true" }));
    box.addEventListener("change", async () => {
      box.disabled = true;
      if (!await saveSetting(s.section, st.key, box.checked ? "1" : "0", $("setmsg"))) box.checked = !box.checked;
      box.disabled = false;
      row.classList.toggle("changed", isChanged(st));
    });
    saveBtn.hidden = true;
    return { node: wrap, value: () => (box.checked ? "1" : "0") };
  }
  const dirty = (v) => { saveBtn.disabled = v === (st.value ?? ""); };
  const onEnter = (e) => { if (e.key === "Enter" && !saveBtn.disabled) { e.preventDefault(); saveBtn.click(); } };
  if (st.choices && st.choices.length) {
    const sel = el("select", { "aria-label": label });
    const opts = [...st.choices];
    if (shown && !opts.some((c) => c.toLowerCase() === String(shown).toLowerCase())) opts.unshift(shown);
    for (const c of opts) sel.append(el("option", { value: c, text: c }));
    sel.value = opts.find((c) => c.toLowerCase() === String(shown ?? "").toLowerCase()) ?? opts[0];
    sel.addEventListener("change", () => dirty(sel.value));
    sel.addEventListener("keydown", onEnter);
    saveBtn.disabled = true;
    return { node: sel, value: () => sel.value };
  }
  const numeric = st.type === "int" || isInt(st.min) || isInt(st.max) || (isInt(st.default) && (st.value == null || isInt(st.value)));
  const input = el("input", { type: numeric ? "number" : "text", value: st.value ?? "", maxlength: "64", "aria-label": label,
    placeholder: st.default != null ? String(st.default) : "" });
  input.addEventListener("keydown", onEnter);
  input.addEventListener("input", () => dirty(input.value));
  saveBtn.disabled = true;
  if (!numeric) { input.className = "textval"; return { node: input, value: () => input.value }; }
  input.step = "1";
  if (isInt(st.min)) input.min = st.min;
  if (isInt(st.max)) input.max = st.max;
  input.className = "numval";
  if (!(isInt(st.min) && isInt(st.max) && +st.max > +st.min)) return { node: input, value: () => input.value };
  // a known range: a slider next to the number box, kept in step with it
  const slider = el("input", { type: "range", min: st.min, max: st.max, step: "1", "aria-label": label + " slider", tabindex: "-1" });
  const toSlider = () => { const v = isInt(input.value) ? input.value : isInt(shown) ? shown : st.min; slider.value = v; };
  toSlider();
  slider.addEventListener("input", () => { input.value = slider.value; dirty(input.value); });
  input.addEventListener("input", toSlider);
  return { node: el("span", { class: "rangeval" }, slider, input), value: () => input.value };
}

let tipSeq = 0;
function settingTip(s, st) {
  const range = st.min != null || st.max != null ? `${st.min ?? ""}–${st.max ?? ""}` : st.range || "";
  const parts = [range && `Range ${range}`, st.default != null && st.default !== "" ? `Default ${st.default}` : "",
    st.choices?.length ? `Choices: ${st.choices.join(", ")}` : ""].filter(Boolean);
  return el("span", { class: "tip", role: "tooltip", id: "tip" + (++tipSeq) },
    el("span", { class: "tipname", text: `${s.section}:${st.key}` }),
    el("span", { text: st.description || "No description from the server." }),
    parts.length ? el("span", { class: "tipmeta", text: parts.join(" · ") }) : null);
}

function renderSettings(sections) {
  renderMessages(sections);
  sections = sections.map((s) => ({ ...s, settings: s.settings.filter((st) => !isMessageKey(s.section, st.key)) }))
    .filter((s) => s.settings.length);
  const host = $("settings");
  const open = new Set([...host.querySelectorAll("details.section[open]")].map((d) => d.dataset.section));
  host.replaceChildren(...sections.map((s) => {
    const d = el("details", { class: "section", "data-tab": tabOf(s.section), "data-section": s.section },
      el("summary", { text: `${s.section} (${s.settings.length})` }));
    const grid = el("div", { class: "setgrid" });
    for (const st of s.settings) {
      const save = el("button", { type: "button", class: "small setsave", text: "Save", "aria-label": `Save ${s.section}:${st.key}` });
      const row = el("div", { class: "setting" + (isChanged(st) ? " changed" : ""),
        "data-search": `${s.section} ${st.key} ${st.description || ""}`.toLowerCase(), "data-key": `${s.section}:${st.key}` });
      const input = settingInput(s, st, save, row);
      const tip = settingTip(s, st);
      const key = el("button", { type: "button", class: "key", "aria-describedby": tip.id, "aria-expanded": "false" },
        el("span", { class: "keyname", text: st.key }), el("span", { class: "i", "aria-hidden": "true", text: "i" }));
      // tap (touch) or click pins the help open; hover and keyboard focus show it too (CSS)
      key.addEventListener("click", () => {
        const on = !row.classList.contains("tipopen");
        for (const r of host.querySelectorAll(".setting.tipopen")) { r.classList.remove("tipopen"); r.querySelector(".key").setAttribute("aria-expanded", "false"); }
        row.classList.toggle("tipopen", on); key.setAttribute("aria-expanded", String(on));
      });
      key.addEventListener("keydown", (e) => { if (e.key === "Escape" && row.classList.contains("tipopen")) { e.stopPropagation(); key.click(); } });
      row.append(key, input.node, save, tip);
      save.addEventListener("click", async () => {
        save.disabled = true;
        if (await saveSetting(s.section, st.key, input.value(), $("setmsg"))) { st.value = input.value(); row.classList.toggle("changed", isChanged(st)); }
        else save.disabled = false;
      });
      grid.append(row);
    }
    d.append(grid);
    return d;
  }));
  renderSettingTabs(sections);
  applyFilter();
  for (const d of host.querySelectorAll("details.section")) if (open.has(d.dataset.section) && !d.hidden) d.open = true; // a redraw keeps what was open
}

function renderSettingTabs(sections) {
  const count = (id) => sections.filter((s) => id === "all" || tabOf(s.section) === id).reduce((n, s) => n + s.settings.length, 0);
  const tabs = [{ id: "all", label: "All" }, ...SETTING_TABS, { id: "other", label: "Other" }].filter((t) => count(t.id) > 0);
  if (!tabs.some((t) => t.id === settingTab)) settingTab = "all";
  $("settabs").replaceChildren(...tabs.map((t) => {
    const b = el("button", { type: "button", role: "tab", class: "settab", "aria-selected": String(t.id === settingTab) },
      t.label, el("span", { class: "count", text: String(count(t.id)) }));
    b.addEventListener("click", () => { settingTab = t.id; renderSettingTabs(sections); applyFilter(); });
    return b;
  }));
}

function applyFilter() {
  const q = $("filter").value.trim().toLowerCase().split(/\s+/).filter(Boolean);
  for (const d of document.querySelectorAll("details.section")) {
    const inTab = q.length > 0 || settingTab === "all" || d.dataset.tab === settingTab; // a search looks in every tab
    let any = false;
    for (const row of d.querySelectorAll(".setting")) {
      const show = inTab && q.every((w) => row.dataset.search.includes(w));
      row.hidden = !show; any = any || show;
    }
    d.hidden = !any;
    d.open = (q.length > 0 || settingTab !== "all") && any;
  }
}

// ---- settings sets (saved to the pilot's account) and settings files ------------------------------
let settingSets = [];

async function loadSettingSets(selectId) {
  const { body } = await getJson(API + "/settingsets");
  if (!body?.ok) return;
  settingSets = body.sets || [];
  const list = $("setlist");
  const keep = selectId != null ? String(selectId) : list.value;
  list.replaceChildren(...(settingSets.length
    ? settingSets.map((s) => el("option", { value: String(s.id), text: `${s.name} (${s.count})` }))
    : [el("option", { value: "", text: "No sets yet" })]));
  if (settingSets.some((s) => String(s.id) === keep)) list.value = keep;
  for (const id of ["setapply", "setrename", "setdelete"]) $(id).disabled = !settingSets.length;
}
const pickedSet = () => settingSets.find((s) => String(s.id) === $("setlist").value);

// settings the page shows as Section:Key -> value, for "Save as a set"
function currentSettings(which) {
  const out = {};
  for (const s of lastSettings) for (const st of s.settings) {
    if (st.value == null) continue;
    if (which === "changed" && !isChanged(st)) continue;
    if (which === "shown") {
      const row = document.querySelector(`.setting[data-key="${CSS.escape(`${s.section}:${st.key}`)}"]`);
      if (!row || row.hidden || row.closest("details").hidden) continue;
    }
    out[`${s.section}:${st.key}`] = st.value;
  }
  return out;
}

function openSaveSet(fixed) {
  const dlg = $("savesetdlg");
  const counts = { changed: Object.keys(currentSettings("changed")).length, shown: Object.keys(currentSettings("shown")).length,
    all: Object.keys(currentSettings("all")).length };
  $("savesetwhich").hidden = !!fixed;
  if (fixed) $("savesetsub").textContent = `${Object.keys(fixed).length} settings from ${$("diffsub").dataset.source || "the file"}.`;
  else {
    $("savesetsub").textContent = `From ${current.arena}.`;
    for (const k of Object.keys(counts)) $("savesetcount-" + k).textContent = String(counts[k]);
    if (!counts.changed) document.querySelector('input[name="savesetwhich"][value="all"]').checked = true;
  }
  const replace = $("savesetreplace");
  replace.replaceChildren(el("option", { value: "", text: "A new set" }),
    ...settingSets.map((s) => el("option", { value: String(s.id), text: `Replace ${s.name}` })));
  $("savesetname").value = fixed ? ($("diffsub").dataset.name || "") : current.arena + " settings";
  msg($("savesetmsg"), "", true);
  dlg._fixed = fixed || null;
  dlg.showModal();
  $("savesetname").select();
}

async function saveSetSubmit(e) {
  e.preventDefault();
  const dlg = $("savesetdlg");
  const which = document.querySelector('input[name="savesetwhich"]:checked')?.value || "changed";
  const settings = dlg._fixed || currentSettings(which);
  if (!Object.keys(settings).length) { msg($("savesetmsg"), "There are no settings to save in that choice.", false); return; }
  const replace = $("savesetreplace").value;
  if (replace && !await Dlg.confirm(`Replace ${settingSets.find((s) => String(s.id) === replace)?.name} with these ${Object.keys(settings).length} settings?`,
    { title: "Replace set", ok: "Replace", danger: true })) return;
  const { body } = await postJson("/settingsets/save", { name: $("savesetname").value, settings, id: replace || undefined });
  if (!body.ok) { msg($("savesetmsg"), body.message, false); return; }
  dlg.close();
  msg($("setsmsg"), body.message, true);
  if ($("diffdlg").open) msg($("diffmsg"), body.message, true); // saved from a file: say so where the pilot is looking
  await loadSettingSets(body.id);
}

// The diff dialog: what a set, a file or a list of settings would change, applied to the chosen arena.
const diff = { source: null, rows: [], fileSkipped: [], out: null };

// outNode: where messages go when the dialog isn't open (the Settings tab's by default).
async function openDiff(source, title, name, outNode) {
  diff.source = source;
  diff.out = outNode || null;
  $("difftitle").textContent = title;
  $("diffsub").dataset.source = title.replace(/^Apply /, "");
  $("diffsub").dataset.name = name || "";
  const target = $("difftarget");
  target.replaceChildren(...current.arenas.map((a) => el("option", { value: a.name, text: a.name + (a.name === current.arena ? " (this arena)" : "") })));
  target.value = current.arena;
  msg($("diffmsg"), "", true);
  if (!await previewDiff()) return;
  if (!$("diffdlg").open) $("diffdlg").showModal();
}

async function previewDiff() {
  const dlg = $("diffdlg");
  dlg.classList.add("busy");
  const { body } = await postJson("/settings/preview", { arena: $("difftarget").value, ...diff.source });
  dlg.classList.remove("busy");
  if (!body?.ok) {
    if (dlg.open) msg($("diffmsg"), body?.message || "That didn't work.", false);
    else msg(diff.out || $("setsmsg"), body?.message || "That didn't work.", false);
    return false;
  }
  diff.rows = body.rows; diff.fileSkipped = body.fileSkipped || [];
  msg($("diffmsg"), "", true);
  renderDiff();
  return true;
}

function renderDiff() {
  const changes = diff.rows.filter((r) => r.status === "change");
  const same = diff.rows.filter((r) => r.status === "same");
  const skipped = diff.rows.filter((r) => r.status === "skipped");
  const show = (v) => (v == null ? "(unset)" : v === "" ? "(off)" : v);
  $("diffrows").replaceChildren(...(changes.length ? changes.map((r) => {
    const box = el("input", { type: "checkbox", "aria-label": `Apply ${r.section}:${r.key}` });
    box.checked = true; box.dataset.key = `${r.section}:${r.key}`;
    box.addEventListener("change", diffCount);
    return el("tr", null, el("td", null, box), el("td", { class: "dkey", text: `${r.section}:${r.key}` }),
      el("td", { class: "dold", text: show(r.old) }), el("td", { class: "dnew", text: show(r.value) }));
  }) : [el("tr", null, el("td", { colspan: "4", class: "dim", text: "Nothing would change: the arena already has every one of these values." }))]));
  $("diffall").checked = true;
  $("diffall").disabled = !changes.length;
  $("diffsame").hidden = !same.length;
  $("diffsamesum").textContent = `${same.length} already the same`;
  $("diffsamelist").replaceChildren(...same.map((r) => el("li", { text: `${r.section}:${r.key} = ${show(r.value)}` })));
  const skipName = (r) => (r.key ? `${r.section}:${r.key}` : r.section);
  const skips = [...skipped.map((r) => (r.reason.startsWith(skipName(r)) ? r.reason : `${skipName(r)}: ${r.reason}`)),
    ...diff.fileSkipped.map((s) => `Line ${s.line}, ${s.text}: ${s.reason}`)];
  $("diffskipped").hidden = !skips.length;
  $("diffskipsum").textContent = `${skips.length} skipped`;
  $("diffskiplist").replaceChildren(...skips.map((t) => el("li", { text: t })));
  $("diffsub").textContent = [`${changes.length} would change`, same.length && `${same.length} already the same`,
    skips.length && `${skips.length} skipped`].filter(Boolean).join(", ") + (changes.length > 1 ? ". Untick any you want to leave as they are." : ".");
  $("diffsaveset").hidden = !("text" in diff.source); // a set is already saved; a file can become one
  diffCount();
}

function diffChecked() {
  const keys = new Set([...$("diffrows").querySelectorAll("input[type=checkbox]:checked")].map((b) => b.dataset.key));
  return diff.rows.filter((r) => r.status === "change" && keys.has(`${r.section}:${r.key}`));
}
function diffCount() {
  const n = diffChecked().length;
  const total = diff.rows.filter((r) => r.status === "change").length;
  $("diffall").checked = n === total && total > 0;
  $("diffall").indeterminate = n > 0 && n < total;
  $("diffapply").disabled = n === 0;
  $("diffapply").textContent = n === 0 ? "Apply" : `Apply ${n} change${n === 1 ? "" : "s"}`;
}

async function applyDiff(e) {
  e.preventDefault();
  const rows = diffChecked();
  if (!rows.length) return;
  const arena = $("difftarget").value;
  const settings = Object.fromEntries(rows.map((r) => [`${r.section}:${r.key}`, r.value]));
  $("diffapply").disabled = true;
  const mode = diff.source?.gameModeId ? { gameModeId: diff.source.gameModeId } : {}; // the arena then plays that game mode
  const { body } = await postJson("/settings/apply", { arena, settings, ...mode });
  if (!body.ok) { msg($("diffmsg"), webMessage(body.message), false); diffCount(); return; }
  $("diffdlg").close();
  const out = diff.out || $("setsmsg"), applied = webMessage(body.message);
  msg(out, applied, true);
  if (diff.source?.after) {
    // e.g. a game mode's graphics, set once its settings are in: its lines are added to the settings message, and a
    // failure there never stops the settings view from showing what was applied
    let extra;
    try { extra = await diff.source.after(arena); } catch { extra = [{ text: "The rest couldn't be set: the site didn't answer.", ok: false }]; }
    if (extra?.length) msg(out, [applied, ...extra.map((l) => l.text)].join(" "), extra.every((l) => l.ok));
  }
  if (arena === current.arena) {
    for (const r of body.rows || []) if (r.status === "change") { const st = findSetting(r.section, r.key); if (st) st.value = r.value; }
    renderSettings(lastSettings);
    refreshRestart();
  }
}

async function readSettingsFile(file) {
  if (!file) return;
  if (!/\.(conf|cfg|ini|set|txt)$/i.test(file.name)) { msg($("setsmsg"), "Drop a settings file: .conf, .cfg, .ini or .set.", false); return; }
  if (file.size > 256 * 1024) { msg($("setsmsg"), "A settings file must be 256 KB or smaller.", false); return; }
  const text = await file.text();
  if (text.includes("\u0000")) { msg($("setsmsg"), "That file isn't text; a settings file has [Section] and Key=Value lines.", false); return; }
  msg($("setsmsg"), "", true);
  await openDiff({ text }, `Apply ${file.name}`, file.name.replace(/\.[^.]+$/, ""));
}

function wireSettingSets() {
  const drop = $("setdrop"), input = $("setfile");
  drop.addEventListener("dragover", (e) => { e.preventDefault(); drop.classList.add("over"); });
  drop.addEventListener("dragleave", () => drop.classList.remove("over"));
  drop.addEventListener("drop", (e) => { e.preventDefault(); drop.classList.remove("over"); readSettingsFile(e.dataTransfer.files[0]); });
  drop.addEventListener("keydown", (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); input.click(); } });
  input.addEventListener("change", () => { readSettingsFile(input.files[0]); input.value = ""; });
  $("setsave").addEventListener("click", () => openSaveSet(null));
  $("savesetform").addEventListener("submit", saveSetSubmit);
  $("setapply").addEventListener("click", () => { const s = pickedSet(); if (s) openDiff({ set: s.id }, `Apply ${s.name}`, s.name); });
  $("setrename").addEventListener("click", async () => {
    const s = pickedSet(); if (!s) return;
    const name = await Dlg.prompt(`New name for ${s.name}:`, { title: "Rename set", ok: "Rename", value: s.name, maxLength: 40 });
    if (name == null || !name.trim()) return;
    const { body } = await postJson("/settingsets/rename", { id: s.id, name });
    msg($("setsmsg"), body.message, body.ok);
    if (body.ok) loadSettingSets(s.id);
  });
  $("setdelete").addEventListener("click", async () => {
    const s = pickedSet(); if (!s) return;
    if (!await Dlg.confirm(`Delete ${s.name} (${s.count} settings) from your sets? Arenas keep the settings they have.`, { title: "Delete set", ok: "Delete", danger: true })) return;
    const { body } = await postJson("/settingsets/remove", { id: s.id });
    msg($("setsmsg"), body.message, body.ok);
    if (body.ok) loadSettingSets();
  });
  $("difftarget").addEventListener("change", previewDiff);
  $("diffall").addEventListener("change", () => {
    for (const b of $("diffrows").querySelectorAll("input[type=checkbox]")) b.checked = $("diffall").checked;
    diffCount();
  });
  $("diffform").addEventListener("submit", applyDiff);
  $("diffsaveset").addEventListener("click", () => {
    // what the file sets that this zone lets owners change: the checked changes and the ones already the same
    const rows = [...diffChecked(), ...diff.rows.filter((r) => r.status === "same")];
    if (!rows.length) { msg($("diffmsg"), "None of the file's settings can be saved: every one was skipped.", false); return; }
    openSaveSet(Object.fromEntries(rows.map((r) => [`${r.section}:${r.key}`, r.value])));
  });
  // a tapped-open help closes when tapping elsewhere
  document.addEventListener("click", (e) => {
    if (e.target.closest?.(".setting .key")) return;
    for (const r of document.querySelectorAll(".setting.tipopen")) { r.classList.remove("tipopen"); r.querySelector(".key").setAttribute("aria-expanded", "false"); }
  });
}

// ---- messages: Misc:GreetMessage and Misc:PeriodicMessage0-9 ("<every> <first after> <text>", minutes) ----
const PERIODIC_SLOTS = 10;
let lastSettings = [];
function parsePeriodic(v) {
  const m = /^\s*(-?\d+)\s+(-?\d+)\s+(.*\S)\s*$/.exec(v || "");
  return m ? { every: +m[1], first: +m[2], text: m[3] } : null;
}

function renderMessages(sections) {
  const misc = sections.find((s) => s.section.toLowerCase() === "misc")?.settings || [];
  const value = (key) => misc.find((st) => st.key.toLowerCase() === key.toLowerCase())?.value ?? "";
  const writable = misc.some((st) => /^greetmessage$/i.test(st.key));
  $("greetform").hidden = !writable;
  $("greettext").value = value("GreetMessage");
  const list = $("periodiclist");
  const slots = [];
  for (let i = 0; i < PERIODIC_SLOTS; i++) {
    const key = `PeriodicMessage${i}`;
    if (!misc.some((st) => st.key.toLowerCase() === key.toLowerCase())) continue;
    const raw = value(key);
    slots.push({ i, key, raw, parsed: parsePeriodic(raw) });
  }
  const rows = slots.filter((s) => s.raw.trim() !== "").map((s) => periodicRow(s, false));
  const free = slots.filter((s) => s.raw.trim() === "");
  if (free.length) {
    const add = el("button", { type: "button", class: "small", text: "Add a timed message" });
    add.addEventListener("click", () => { add.replaceWith(periodicRow(free[0], true)); });
    rows.push(el("div", { class: "row" }, add));
  }
  if (!writable) rows.unshift(el("p", { class: "dim", text: "This arena's messages can't be changed here." }));
  list.replaceChildren(...rows);
}

function periodicRow(slot, fresh) {
  const p = slot.parsed || { every: 5, first: 0, text: slot.raw.trim() };
  const on = el("input", { type: "checkbox", role: "switch", "aria-label": `Message ${slot.i + 1} on` });
  on.checked = fresh || p.every > 0;
  const every = el("input", { type: "number", min: "1", max: "1440", step: "1", value: String(Math.abs(p.every) || 5), "aria-label": "Every (minutes)" });
  const first = el("input", { type: "number", min: "0", max: "1440", step: "1", value: String(Math.max(0, p.first)), "aria-label": "First after (minutes)" });
  const text = el("input", { type: "text", maxlength: "190", value: p.text, placeholder: "What to say", "aria-label": "Message text" });
  const save = el("button", { type: "button", class: "small", text: "Save" });
  const remove = el("button", { type: "button", class: "small danger", text: fresh ? "Cancel" : "Remove" });
  const row = el("div", { class: "pmsg" + (on.checked ? "" : " off") },
    el("label", { class: "switch bot-switch", title: "On or off" }, on, el("span", { class: "track", "aria-hidden": "true" })),
    el("label", { class: "num" }, "Every", every, "min"),
    el("label", { class: "num" }, "First after", first, "min"),
    el("span"), save, remove, text);
  const write = async (v) => {
    save.disabled = remove.disabled = on.disabled = true;
    const ok = await saveSetting("Misc", slot.key, v, $("msgmsg"));
    save.disabled = remove.disabled = on.disabled = false;
    if (ok) { slot.raw = v; slot.parsed = parsePeriodic(v); }
    return ok;
  };
  const compose = () => {
    const n = Math.round(+every.value), f = Math.round(+first.value), t = text.value.trim();
    if (!t) { msg($("msgmsg"), "Write the message first.", false); return null; }
    if (!(n >= 1) || !(f >= 0)) { msg($("msgmsg"), "Every must be at least 1 minute and First after 0 or more.", false); return null; }
    return `${on.checked ? n : -n} ${f} ${t}`; // the server skips an interval of 0 or less: off, but remembered
  };
  save.addEventListener("click", async () => {
    const v = compose();
    if (v && await write(v) && fresh) renderMessages(lastSettings);
  });
  text.addEventListener("keydown", (e) => { if (e.key === "Enter") save.click(); });
  on.addEventListener("change", async () => {
    row.classList.toggle("off", !on.checked);
    if (fresh && slot.raw.trim() === "") return; // not saved yet: Save writes it
    const v = compose();
    if (!v || !await write(v)) { on.checked = !on.checked; row.classList.toggle("off", !on.checked); }
  });
  remove.addEventListener("click", async () => {
    if (fresh && slot.raw.trim() === "") { renderMessages(lastSettings); return; }
    if (!await Dlg.confirm(`Remove timed message ${slot.i + 1}?`, { title: "Remove message", ok: "Remove", danger: true })) return;
    if (await write("")) renderMessages(lastSettings);
  });
  return row;
}

async function removeLvz(name) {
  if (!await Dlg.confirm(`Remove ${name} from ${current.arena}? The file is deleted.`, { title: "Remove graphics file", ok: "Remove", danger: true })) return;
  const { body } = await postJson("/rmlvz", { arena: current.arena, name });
  msg($("lvzmsg"), webMessage(body.message), body.ok);
  if (body.ok) mePage(current.arena);
}

// ---- Tile Editor tab: the tile studio (tile-studio.js), mounted on the first visit --------------------
let studio = null;
function openTiles() {
  if (!window.TileStudio || !current?.arena) return;
  if (!studio) studio = TileStudio.mount($("tilestudio"), { arena: current.arena, onMapSaved: () => loadLibrary() });
  $("tilespage").href = "/arena/tiles?arena=" + encodeURIComponent(current.arena);
  studio.setArena(current.arena, { open: true });
}

// ---- LVZ tab: the LVZ editor (lvz-studio.js), mounted on the first visit ----------------------------
let lvzStudio = null;
function openLvz() {
  if (!window.LvzStudio || !current?.arena) return;
  if (!lvzStudio) lvzStudio = LvzStudio.mount($("lvzstudio"), {
    arena: current.arena, owner: current.role === "owner", levelFiles: current.levelFiles,
    onPublished: async () => { await mePage(current.arena); startRestart(false); }, // nobody inside: restarts at once
  });
  lvzStudio.setArena(current.arena, { owner: current.role === "owner", levelFiles: current.levelFiles });
}

// ---- your maps: a dropped .lvl goes to the pilot's collection and opens as a draft in the editor ----
const editorUrl = (arena, id) => "/arena/map?arena=" + encodeURIComponent(arena) + (id ? "&lib=" + id : "");
const kb = (n) => n >= 1024 * 1024 ? (n / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(n / 1024)) + " KB";

async function loadLibrary() {
  const list = $("maplib");
  if (!list || $("mapowner").hidden) return;
  const { body } = await getJson(API + "/library");
  if (!body?.ok) { list.replaceChildren(el("li", { class: "dim", text: "Couldn't load your maps." })); return; }
  const arena = current.arena;
  const applied = await appliedMapId(arena, body.maps);
  if (current?.arena !== arena) return;
  fill(list, body.maps, (m) => {
    const open = el("a", { class: "btn small", href: editorUrl(current.arena, m.id), text: "Open in editor" });
    let apply;
    if (m.id === applied) apply = el("span", { class: "tag Active", text: "Applied", title: `${arena} is using this map` });
    else {
      apply = el("button", { type: "button", class: "small", text: "Apply", "aria-label": `Apply ${m.name} to ${arena}` });
      apply.addEventListener("click", () => applyLibraryMap(m, apply));
    }
    const rm = el("button", { type: "button", class: "small danger", text: "Remove", "aria-label": "Remove " + m.name });
    rm.addEventListener("click", async () => {
      if (!await Dlg.confirm(`Remove ${m.name} from your maps? Arenas using it keep their copy.`, { title: "Remove map", ok: "Remove", danger: true })) return;
      const { body: r } = await postJson("/library/remove", { id: m.id });
      msg($("mapmsg"), r?.message, r?.ok);
      loadLibrary();
    });
    return el("li", null, el("span", { class: "name", text: m.name }),
      el("span", { class: "dim grow", text: `${kb(m.size)} · ${when(m.updated)}` }), apply, open, rm);
  }, "No maps yet. Maps you drop here, or add, download or publish in the editor, are kept here.");
}

// Which library map the arena is using now: the one whose bytes match the arena's map file
// (Publish copies the bytes in as <arena>.lvl, so no name links them). Only same-size maps are fetched.
async function appliedMapId(arena, maps) {
  try {
    const r = await fetch(API + "/map?arena=" + encodeURIComponent(arena), { credentials: "same-origin" });
    if (!r.ok) return null;
    const live = new Uint8Array(await r.arrayBuffer());
    for (const m of maps) {
      if (m.size !== live.length) continue;
      const f = await fetch(API + "/library/file?id=" + encodeURIComponent(m.id), { credentials: "same-origin" });
      if (!f.ok) continue;
      const bytes = new Uint8Array(await f.arrayBuffer());
      if (bytes.length === live.length && bytes.every((b, i) => b === live[i])) return m.id;
    }
  } catch { /* unknown: every map shows Apply */ }
  return null;
}

// Apply: the map editor's Publish without opening the editor (save as <arena>.lvl, then restart).
async function applyLibraryMap(m, button) {
  const arena = current.arena;
  if (!await Dlg.confirm(`Apply ${m.name} to ${arena}? It replaces the arena's current map, then the arena restarts so it loads.`, { title: "Apply map", ok: "Apply and restart" })) return;
  button.disabled = true;
  msg($("mapmsg"), `Applying ${m.name}…`, true);
  try {
    const f = await fetch(API + "/library/file?id=" + encodeURIComponent(m.id), { credentials: "same-origin" });
    if (!f.ok) { msg($("mapmsg"), "Couldn't open that map from your maps.", false); return; }
    const name = arena.replace(/^#/, "") + ".lvl";
    const { body } = await post(`${API}/upload?kind=map&arena=${encodeURIComponent(arena)}&name=${encodeURIComponent(name)}`,
      await f.arrayBuffer(), "application/octet-stream");
    msg($("mapmsg"), body?.ok ? `Applied ${m.name}.` : webMessage(body?.message), body?.ok);
    if (!body?.ok) return;
    await mePage(arena);
    startRestart(false); // nobody inside: restarts at once; pilots inside: the restart dialog asks
  } finally { button.disabled = false; }
}

async function addToLibrary(file, out) {
  if (!file.name.toLowerCase().endsWith(".lvl")) { msg(out, "Choose a .lvl file.", false); return; }
  msg(out, `Adding ${file.name} to your maps…`, true);
  const { body } = await post(`${API}/library/save?name=${encodeURIComponent(file.name)}`, file, "application/octet-stream");
  msg(out, body?.message, body?.ok);
  if (body?.ok) location.href = editorUrl(current.arena, body.id); // a draft: nothing is published yet
  else loadLibrary();
}

async function upload(file, kind, out) {
  if (kind === "map") return addToLibrary(file, out);
  const lower = file.name.toLowerCase();
  if (!lower.endsWith(".lvz")) { msg(out, "Choose a .lvz file.", false); return; }
  msg(out, `Uploading ${file.name}…`, true);
  const url = `${API}/upload?kind=${kind}&arena=${encodeURIComponent(current.arena)}&name=${encodeURIComponent(file.name)}`;
  const { body } = await post(url, file, "application/octet-stream");
  msg(out, webMessage(body.message), body.ok);
  if (body.ok) mePage(current.arena);
}

function wireDrop(drop, input, kind, out) {
  drop.addEventListener("dragover", (e) => { e.preventDefault(); drop.classList.add("over"); });
  drop.addEventListener("dragleave", () => drop.classList.remove("over"));
  drop.addEventListener("drop", (e) => {
    e.preventDefault(); drop.classList.remove("over");
    if (e.dataTransfer.files.length) upload(e.dataTransfer.files[0], kind, out);
  });
  input.addEventListener("change", (e) => { if (e.target.files.length) upload(e.target.files[0], kind, out); });
}

async function createArena(form, nameInput, ownerInput, out, after) {
  const { body } = await postJson("/staff/create", { arena: nameInput.value, owner: ownerInput.value.trim() || null });
  msg(out, body.message, body.ok);
  if (body.ok) { form.reset(); after(); }
}

function showPrivacy(isPrivate) {
  $("privacy").checked = isPrivate;
  $("privacylabel").textContent = isPrivate ? "Private" : "Public";
  $("privacynote").textContent = isPrivate
    ? "Left off the site's lists; its script runs. Anyone who knows the name can still enter."
    : "Listed on the site for everyone. Scripts don't run in public arenas.";
}

/** Overview's switch and the Script tab's: one request, and both show the result. Resolves to the reply ({ok, message}). */
async function setArenaPrivate(want) {
  const arena = current.arena;
  const { body } = await postJson("/visibility", { arena, private: want });
  const ok = !!(body && body.ok);
  msg($("ownermsg"), body && body.message, ok);
  if (current?.arena !== arena) return body || { ok: false };
  showPrivacy(ok ? want : !!current.private);
  if (ok) {
    current.private = want;
    if (typeof ScriptTab !== "undefined" && ScriptTab.isShown()) route(); // the Script view follows the new privacy
  }
  return body || { ok: false };
}

function wireHub() {
  $("privacy").addEventListener("change", (e) => setArenaPrivate(e.target.checked));
  window.setArenaPrivate = setArenaPrivate; // the Script tab's own switch
  $("discardform").addEventListener("submit", async (e) => {
    e.preventDefault();
    const { body } = await postJson("/discard", { arena: current.arena, confirm: $("discardname").value.trim() });
    msg($("ownermsg"), body.message, body.ok);
    if (body.ok) setTimeout(() => { location.hash = ""; mePage(); }, 1200);
  });
  window.addEventListener("hashchange", route);
  $("filter").addEventListener("input", applyFilter);
  $("greetform").addEventListener("submit", (e) => { e.preventDefault(); saveSetting("Misc", "GreetMessage", $("greettext").value, $("msgmsg")); });
  $("greetclear").addEventListener("click", async () => {
    if (await saveSetting("Misc", "GreetMessage", "", $("msgmsg"))) $("greettext").value = "";
  });
  $("arenapick").addEventListener("change", async (e) => {
    const pick = e.currentTarget;
    const arena = pick.value;
    pick.value = current.arena;
    if (typeof ScriptTab !== "undefined" && !ScriptTab.canLeave()) return;
    pick.disabled = true;
    try {
      await mePage(arena);
      if (current?.arena === arena) {
        const url = new URL(location.href);
        url.searchParams.set("arena", arena);
        history.replaceState(null, "", url);
      }
    } finally {
      pick.disabled = false;
    }
  });
  wireDrop($("mapdrop"), $("mapfile"), "map", $("mapmsg"));
  wireDrop($("lvzdrop"), $("lvzfile"), "lvz", $("lvzmsg"));
  $("comodform").addEventListener("submit", (e) => { e.preventDefault(); changeCoMod("add", $("comodname").value.trim()); });
  $("requestform").addEventListener("submit", async (e) => {
    e.preventDefault();
    const { body } = await postJson("/request", { arena: $("reqname").value, pitch: $("reqpitch").value });
    msg($("reqmsg"), body.message, body.ok);
    if (body.ok) { location.hash = "#overview"; mePage(); }
  });
  $("moreform").addEventListener("submit", async (e) => {
    e.preventDefault();
    const { body } = await postJson("/arenas/more", { wanted: Number($("morewanted").value), reason: $("morereason").value });
    msg($("moremsg"), body.message, body.ok);
    if (body.ok) mePage(current?.arena || undefined);
  });
  $("createform").addEventListener("submit", (e) => {
    e.preventDefault();
    createArena(e.target, $("crname"), $("crowner"), $("crmsg"), () => mePage());
  });
}

document.addEventListener("DOMContentLoaded", () => {
  const page = document.body.dataset.page;
  // /arena/me?arena=%23name (from the builder page) opens that arena, e.g. your draft
  if (page === "me") { wireBots(); wireHub(); wireRestart(); wireGraphics(); wireSettingSets(); mePage(new URLSearchParams(location.search).get("arena") || undefined); }
  else publicPage();
});
