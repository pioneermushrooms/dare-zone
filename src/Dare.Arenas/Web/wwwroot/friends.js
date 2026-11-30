// Your friends (/account/friends): who's online and where, requests to answer, and asking someone new.
// Data from /account/api/friends; everything is inserted with textContent.
"use strict";

const API = "/account/api";
const $ = (id) => document.getElementById(id);
const el = (tag, cls, text) => {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text != null) n.textContent = text;
  return n;
};

async function getJson(url) {
  try {
    const r = await fetch(url, { credentials: "same-origin" });
    return { status: r.status, body: await r.json() };
  } catch { return { status: 0, body: null }; }
}

async function post(path, body) {
  try {
    const r = await fetch(API + path, {
      method: "POST", credentials: "same-origin",
      headers: { "Content-Type": "application/json", "X-Requested-With": "dare-arena" },
      body: JSON.stringify(body),
    });
    return await r.json();
  } catch { return { ok: false, message: "Could not reach the server; try again." }; }
}

function msg(text, ok) { $("addmsg").textContent = text || ""; $("addmsg").className = "msg " + (ok ? "ok" : "bad"); }

function pilotLink(name) {
  const a = el("a", null, name);
  a.href = "/pilot/" + encodeURIComponent(name);
  return a;
}

function button(text, cls, onClick) {
  const b = el("button", "small " + (cls || ""), text);
  b.type = "button";
  b.addEventListener("click", onClick);
  return b;
}

async function act(path, name) {
  const r = await post(path, { name });
  msg(r.message, r.ok);
  await load();
}

async function load() {
  const { status, body } = await getJson(`${API}/friends`);
  $("loading").hidden = true;
  if (status === 401 || (body && !body.ok && status !== 0)) { $("signin").hidden = false; return; }
  if (!body) { $("loading").hidden = false; $("loading").firstElementChild.textContent = "Could not load your friends; try again."; return; }
  $("page").hidden = false;

  $("incoming").replaceChildren(...body.incoming.map((f) => {
    const li = el("li");
    li.append(pilotLink(f.name), el("span", "dim", "wants to be friends"),
      button("Accept", "", () => act("/friends/add", f.name)), button("Decline", "ghost", () => act("/friends/remove", f.name)));
    return li;
  }));
  $("incomingbox").hidden = body.incoming.length === 0;

  const online = body.friends.filter((f) => f.online).length;
  $("friendshead").textContent = body.friends.length ? `Friends (${online} of ${body.friends.length} online)` : "Friends";
  $("friends").replaceChildren(...body.friends.map((f) => {
    const li = el("li");
    li.append(el("span", "res " + (f.online ? "won" : "lost"), f.online ? "Online" : "Offline"), pilotLink(f.name));
    if (f.online) li.append(el("span", "dim", f.arena ? `in ${f.arena} · ?join ${f.name}` : "in a private arena"));
    if (f.names.length > 1) li.append(el("span", "dim", `also ${f.names.filter((n) => n !== f.name).join(", ")}`));
    li.append(button("Remove", "ghost", () => { if (confirm(`Remove ${f.name} from your friends?`)) act("/friends/remove", f.name); }));
    return li;
  }));
  $("none").hidden = body.friends.length > 0;

  $("outgoing").replaceChildren(...body.outgoing.map((f) => {
    const li = el("li");
    li.append(pilotLink(f.name), button("Withdraw", "ghost", () => act("/friends/remove", f.name)));
    return li;
  }));
  $("outgoingbox").hidden = body.outgoing.length === 0;
}

$("addform").addEventListener("submit", async (e) => {
  e.preventDefault();
  const name = $("addname").value.trim();
  if (!name) return;
  const r = await post("/friends/add", { name });
  msg(r.message, r.ok);
  if (r.ok) $("addname").value = "";
  await load();
});
globalThis.foundationMentions?.($("addname"));
load();
setInterval(() => { if (!document.hidden) load(); }, 30000);
