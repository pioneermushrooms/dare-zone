// The leaderboard (/account/leaderboard): one tab per playlist, 20 pilots a page. Data from /account/api/leaderboard;
// everything is inserted with textContent. ?playlist=&page= in the address picks the tab and page.
"use strict";

const API = "/account/api";
const $ = (id) => document.getElementById(id);
const el = (tag, cls, text) => {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text != null) n.textContent = text;
  return n;
};

let state = { playlist: null, page: 1, pages: 1 };
let me = null;

async function getJson(url) {
  try {
    const r = await fetch(url, { credentials: "same-origin" });
    return await r.json();
  } catch { return null; }
}

async function load(playlist, page, push) {
  const q = new URLSearchParams();
  if (playlist) q.set("playlist", playlist);
  if (page > 1) q.set("page", String(page));
  const body = await getJson(`${API}/leaderboard?${q}`);
  $("loading").hidden = true;
  if (!body || !body.ok) {
    $("loading").hidden = false;
    $("loading").firstElementChild.textContent = "Could not load the leaderboard; try again.";
    return;
  }
  $("page").hidden = false;
  state = { playlist: body.playlist, page: body.page, pages: body.pages };
  if (push) history.pushState(state, "", body.playlist ? `?${new URLSearchParams({ playlist: body.playlist, ...(body.page > 1 ? { page: body.page } : {}) })}` : location.pathname);
  $("mingames").textContent = String(body.minGames);

  $("tabs").replaceChildren(...body.playlists.map((p) => {
    const b = el("button", "settab", p);
    b.type = "button";
    b.setAttribute("role", "tab");
    b.setAttribute("aria-selected", String(p === body.playlist));
    b.addEventListener("click", () => load(p, 1, true));
    return b;
  }));
  $("arenas").textContent = body.arenas.length ? `Arenas: ${body.arenas.join(", ")}` : "";

  $("rows").replaceChildren(...body.rows.map((r) => {
    const tr = el("tr", r.name === me ? "me" : null);
    const who = el("td");
    const a = el("a", null, r.name);
    a.href = "/pilot/" + encodeURIComponent(r.name);
    who.append(a);
    tr.append(el("td", "num", String(r.rank)), who, el("td", "num", `${r.rating} ±${r.rd}`), el("td", "num", String(r.games)),
      el("td", "num", `${r.wins}-${r.losses}-${r.draws}`));
    return tr;
  }));
  const empty = body.rows.length === 0;
  $("board").hidden = empty;
  $("none").hidden = !empty;
  $("none").textContent = !body.playlist ? "No arenas are ranked yet." : `Nobody has ${body.minGames} rated games in ${body.playlist} yet.`;
  $("pageof").textContent = body.pages > 1 ? `Page ${body.page} of ${body.pages}` : "";
  $("prev").hidden = body.page <= 1;
  $("next").hidden = body.page >= body.pages;
}

$("prev").addEventListener("click", () => load(state.playlist, state.page - 1, true));
$("next").addEventListener("click", () => load(state.playlist, state.page + 1, true));
addEventListener("popstate", () => {
  const q = new URLSearchParams(location.search);
  load(q.get("playlist"), Number(q.get("page")) || 1, false);
});

(async () => {
  me = (await getJson(`${API}/me`))?.name ?? null;
  const q = new URLSearchParams(location.search);
  load(q.get("playlist"), Number(q.get("page")) || 1, false);
})();
