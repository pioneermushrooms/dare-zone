// Features (/features.html): the milestone path, and the board of suggestions pilots vote on (/account/api/features).
// Anyone reads it. Signed in, pilots suggest features and vote each card up or down (one vote per pilot, changeable).
// Zone staff move cards between columns with a short note, edit and merge them, and edit the path.
// Everything from the server is inserted with textContent: nothing pilots type is ever read as HTML.
const API = "/account/api/features";
const HEADERS = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };
const COLUMNS = {
  suggested: ["Suggested", "Under review"],
  planned: ["Planned", "We mean to do these"],
  progress: ["In progress", "Being built now"],
  shipped: ["Shipped", "Done and live"],
  declined: ["Declined", "Not for now, and why"],
};
const STATES = { done: "Done", now: "Now", next: "Next" };

const $ = (id) => document.getElementById(id);
let data = { cards: [], milestones: [], me: null, staff: false, max: { title: 100, body: 1000, note: 140 } };
let editing = null; // the card in the edit dialog

function el(tag, props, text) {
  const n = document.createElement(tag);
  for (const [k, v] of Object.entries(props ?? {})) {
    if (k === "class") n.className = v;
    else if (v !== false && v != null) n.setAttribute(k, v === true ? "" : v);
  }
  if (text != null) n.textContent = text;
  return n;
}

function say(node, text, kind) {
  node.textContent = text ?? "";
  node.className = "status" + (kind ? " " + kind : "");
}

async function api(path, body) {
  const r = await fetch(API + path, body === undefined
    ? { cache: "no-store", credentials: "same-origin" }
    : { method: "POST", credentials: "same-origin", headers: HEADERS, body: JSON.stringify(body) });
  let j = null;
  try { j = await r.json(); } catch {}
  if (!j) j = { ok: false, message: r.status === 404 ? "The features board isn't on this server yet." : "Something went wrong. Try again." };
  if (r.status === 401) j.signin = true;
  return j;
}

const when = (iso) => {
  const d = new Date(iso);
  return isNaN(d) ? "" : d.toLocaleDateString(undefined, { year: "numeric", month: "short", day: "numeric" });
};

// ---- the path ------------------------------------------------------------------------------------------------
function drawPath() {
  const ol = $("steps");
  ol.replaceChildren(...data.milestones.map((m) => {
    const li = el("li", { class: "step " + m.state });
    li.append(el("b", null, m.title), el("span", { class: "state" }, STATES[m.state] ?? m.state));
    if (m.note) li.append(el("small", null, m.note));
    return li;
  }));
  if (!data.milestones.length) ol.append(el("li", { class: "empty" }, "No steps yet."));
  $("editpath").hidden = !data.staff;
}

// ---- the board -----------------------------------------------------------------------------------------------
function matches(c, q) {
  if (!q) return true;
  const hay = (c.title + " " + c.body + " " + c.note + " " + c.author + " #" + c.id).toLowerCase();
  return q.toLowerCase().split(/\s+/).filter(Boolean).every((w) => hay.includes(w));
}

function drawBoard() {
  const q = $("q").value.trim();
  const board = $("board");
  board.replaceChildren(...Object.entries(COLUMNS).map(([key, [name, sub]]) => {
    const cards = data.cards.filter((c) => c.status === key && matches(c, q));
    const col = el("section", { class: "col " + key, "aria-label": name });
    const head = el("header");
    const h = el("h3", null, name);
    h.append(el("small", null, sub));
    head.append(h, el("span", { class: "count", title: "Cards in this column" }, String(cards.length)));
    const ul = el("ul", { class: "cards" });
    ul.append(...cards.map(drawCard));
    if (!cards.length) ul.append(el("li", { class: "empty" }, q ? "Nothing matches." : "Nothing here yet."));
    col.append(head, ul);
    return col;
  }));
  // a link to one card (#f12) scrolls to it
  const hash = location.hash.match(/^#f(\d+)$/);
  if (hash) document.getElementById("f" + hash[1])?.classList.add("linked");
}

function drawCard(c) {
  const li = el("li", { class: "card " + c.status, id: "f" + c.id });
  const title = el("p", { class: "title" }, c.title + " ");
  title.append(el("a", { class: "id", href: "#f" + c.id, title: "Link to this card" }, "#" + c.id));
  li.append(title);
  if (c.body) {
    const body = el("p", { class: "body clamped" }, c.body);
    li.append(body);
    if (c.body.length > 220 || c.body.split("\n").length > 4) {
      const more = el("button", { type: "button", class: "more" }, "Show all");
      more.addEventListener("click", () => {
        const open = body.classList.toggle("clamped");
        more.textContent = open ? "Show all" : "Show less";
      });
      li.append(more);
    }
  }
  if (c.note) li.append(el("p", { class: "note" }, c.note));
  if (c.merged?.length) li.append(el("p", { class: "dups" }, "Also asked as: " + c.merged.map((m) => `#${m.id} ${m.title}`).join("; ")));
  const by = el("p", { class: "by" }, "by ");
  by.append(el("a", { href: "/pilot/" + encodeURIComponent(c.author) }, c.author), " · " + when(c.created));
  li.append(by);

  const foot = el("div", { class: "foot" });
  const votes = el("div", { class: "votes", role: "group", "aria-label": `Votes: ${c.up} up, ${c.down} down` });
  const closed = !c.canVote;
  const up = el("button", { type: "button", class: "vote up", "aria-pressed": String(c.myVote === 1), disabled: closed,
    title: closed ? "Voting closed: it shipped" : c.myVote === 1 ? "Take back your up vote" : "Vote up" }, "▲ " + c.up);
  const down = el("button", { type: "button", class: "vote down", "aria-pressed": String(c.myVote === -1), disabled: closed,
    title: closed ? "Voting closed: it shipped" : c.myVote === -1 ? "Take back your down vote" : "Vote down" }, "▼ " + c.down);
  up.setAttribute("aria-label", `Vote up (${c.up} up)`);
  down.setAttribute("aria-label", `Vote down (${c.down} down)`);
  const net = el("span", { class: "net" + (c.net > 0 ? " pos" : c.net < 0 ? " neg" : ""), title: "Score: up minus down" }, (c.net > 0 ? "+" : "") + c.net);
  up.addEventListener("click", () => vote(c, c.myVote === 1 ? 0 : 1));
  down.addEventListener("click", () => vote(c, c.myVote === -1 ? 0 : -1));
  votes.append(up, net, down);
  foot.append(votes);
  if (c.canEdit) {
    const edit = el("button", { type: "button", class: "btn small" }, data.staff ? "Manage" : "Edit");
    edit.addEventListener("click", () => openManage(c));
    foot.append(edit);
  }
  li.append(foot);
  return li;
}

function replaceCard(card) {
  if (!card) return;
  const i = data.cards.findIndex((x) => x.id === card.id);
  if (i >= 0) data.cards[i] = card; else data.cards.push(card);
  sortCards();
}

const order = Object.keys(COLUMNS);
function sortCards() {
  data.cards.sort((a, b) => order.indexOf(a.status) - order.indexOf(b.status) || b.net - a.net || b.up - a.up || b.id - a.id);
}

async function vote(c, v) {
  if (!data.me) { signIn(); return; }
  const r = await api("/vote", { id: c.id, vote: v });
  if (r.signin) { signIn(); return; }
  if (!r.ok) { say($("status"), r.message, "bad"); return; }
  say($("status"), "");
  replaceCard(r.card);
  drawBoard();
  document.querySelector(`#f${c.id} .vote.${v === -1 || (v === 0 && c.myVote === -1) ? "down" : "up"}`)?.focus();
}

function signIn() {
  location.href = "/account/login?next=" + encodeURIComponent("/features.html" + location.hash);
}

// ---- suggesting ----------------------------------------------------------------------------------------------
function counter(input, out, max) {
  const update = () => { out.textContent = `${input.value.length}/${max}`; };
  input.addEventListener("input", update);
  update();
}

function columnOptions(select, chosen) {
  select.replaceChildren(...Object.entries(COLUMNS).map(([k, [name]]) => {
    const o = el("option", { value: k }, name);
    if (k === chosen) o.selected = true;
    return o;
  }));
}

$("suggest").addEventListener("click", () => {
  if (!data.me) { signIn(); return; }
  $("stitle").maxLength = data.max.title;
  $("sbody").maxLength = data.max.body;
  $("scolfield").hidden = !data.staff;
  columnOptions($("scol"), "suggested");
  say($("sstatus"), "");
  $("suggestbox").showModal();
  counter($("stitle"), $("tcount"), data.max.title);
  counter($("sbody"), $("bcount"), data.max.body);
  $("stitle").focus();
});

$("suggestform").addEventListener("submit", async (e) => {
  e.preventDefault();
  const send = $("ssend");
  send.disabled = true;
  say($("sstatus"), "Adding…");
  const r = await api("", { title: $("stitle").value, body: $("sbody").value, status: data.staff ? $("scol").value : undefined });
  send.disabled = false;
  if (r.signin) { signIn(); return; }
  if (!r.ok) { say($("sstatus"), r.message, "bad"); return; }
  $("suggestbox").close();
  $("stitle").value = $("sbody").value = "";
  replaceCard(r.card);
  $("q").value = "";
  drawBoard();
  say($("status"), r.message, "good");
  const card = document.getElementById("f" + r.card.id);
  card?.classList.add("linked");
  card?.scrollIntoView({ block: "nearest", behavior: "smooth" });
});

// ---- editing and staff ---------------------------------------------------------------------------------------
function openManage(c) {
  editing = c;
  $("manage-title").textContent = `Edit card #${c.id}`;
  $("mtitle").value = c.title;
  $("mbody").value = c.body;
  $("mstaff").hidden = !data.staff;
  columnOptions($("mcol"), c.status);
  $("mnote").value = c.note;
  $("minto").value = "";
  say($("mstatus"), "");
  $("managebox").showModal();
}

$("manageform").addEventListener("submit", async (e) => {
  e.preventDefault();
  const c = editing;
  if (!c) return;
  say($("mstatus"), "Saving…");
  if ($("mtitle").value !== c.title || $("mbody").value !== c.body) {
    const r = await api("/edit", { id: c.id, title: $("mtitle").value, body: $("mbody").value });
    if (!r.ok) { say($("mstatus"), r.message, "bad"); return; }
    replaceCard(r.card);
  }
  if (data.staff && ($("mcol").value !== c.status || $("mnote").value.trim() !== c.note)) {
    const r = await api("/move", { id: c.id, status: $("mcol").value, note: $("mnote").value });
    if (!r.ok) { say($("mstatus"), r.message, "bad"); return; }
    replaceCard(r.card);
  }
  $("managebox").close();
  drawBoard();
  say($("status"), "Saved.", "good");
});

$("mmerge").addEventListener("click", async () => {
  const c = editing;
  const into = parseInt($("minto").value.replace(/^#/, ""), 10);
  if (!c || !into) { say($("mstatus"), "Type the number of the card to keep (shown after its title).", "bad"); return; }
  const r = await api("/merge", { id: c.id, into });
  if (!r.ok) { say($("mstatus"), r.message, "bad"); return; }
  data.cards = data.cards.filter((x) => x.id !== c.id);
  replaceCard(r.card);
  $("managebox").close();
  drawBoard();
  say($("status"), r.message, "good");
});

$("mremove").addEventListener("click", async () => {
  const c = editing;
  if (!c || !confirm(`Take card #${c.id} off the board?`)) return;
  const r = await api("/remove", { id: c.id });
  if (!r.ok) { say($("mstatus"), r.message, "bad"); return; }
  data.cards = data.cards.filter((x) => x.id !== c.id);
  $("managebox").close();
  drawBoard();
  say($("status"), r.message, "good");
});

// ---- editing the path (staff) ----------------------------------------------------------------------------------
function pathRow(m) {
  const li = el("li");
  const title = el("input", { class: "ptitle", maxlength: "60", value: m.title, "aria-label": "Step", placeholder: "Step" });
  const state = el("select", { class: "pstate", "aria-label": "State" });
  state.append(...Object.entries(STATES).map(([k, v]) => { const o = el("option", { value: k }, v); if (k === m.state) o.selected = true; return o; }));
  const note = el("input", { class: "pnote", maxlength: "140", value: m.note, "aria-label": "Note", placeholder: "Note (optional)" });
  li.append(title, state, note);
  return li;
}

$("editpath").addEventListener("click", () => {
  $("pathrows").replaceChildren(...data.milestones.map(pathRow));
  say($("pstatus"), "");
  $("pathbox").showModal();
});
$("addstep").addEventListener("click", () => {
  if ($("pathrows").children.length >= 12) { say($("pstatus"), "At most 12 steps.", "bad"); return; }
  $("pathrows").append(pathRow({ title: "", state: "next", note: "" }));
  $("pathrows").lastElementChild.querySelector("input").focus();
});
$("pathform").addEventListener("submit", async (e) => {
  e.preventDefault();
  const milestones = [...$("pathrows").children].map((li) => ({
    title: li.querySelector(".ptitle").value, state: li.querySelector(".pstate").value, note: li.querySelector(".pnote").value,
  }));
  const r = await api("/milestones", { milestones });
  if (!r.ok) { say($("pstatus"), r.message, "bad"); return; }
  data.milestones = r.milestones;
  $("pathbox").close();
  drawPath();
});

for (const b of document.querySelectorAll("[data-close]")) b.addEventListener("click", () => b.closest("dialog").close());
$("q").addEventListener("input", drawBoard);

// ---- start ---------------------------------------------------------------------------------------------------
async function load() {
  say($("status"), "Loading…");
  const r = await api("");
  if (!r.ok) { say($("status"), r.message, "bad"); return; }
  data = r;
  sortCards();
  say($("status"), "");
  $("suggest").textContent = data.me ? "Suggest a feature" : "Sign in to suggest";
  drawPath();
  drawBoard();
  if (location.hash) document.querySelector(location.hash.replace(/[^#\w-]/g, ""))?.scrollIntoView({ block: "center" });
}
load();
