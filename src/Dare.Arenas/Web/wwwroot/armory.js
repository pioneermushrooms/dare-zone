// The pilot's Armory page (/account/armory): everything they made or kept to fly with, by section.
//   Ships: the shipyard API (/account/api/shipyard), each flown as one of the eight ships.
//   Weapons, Items, Effects, Map, Screen, Banners: /account/api/armory, worn on every ship (per-ship
//   weapons are set in the game's overlay). Each kind is a group: its own Upload and Generate, the
//   game's own picture (Default) first, then yours; the one you wear says so.
//   Tilesets: the Tile Editor's library (/arena/api/tilesets), put into maps from the map editor.
// Cards, type grids and Watch it fly come from armory-kit.js, as on the arena editor's Armory tab.
// Text goes in with textContent only.
"use strict";
(() => {
  const Kit = window.ArmoryKit;
  const ACCT = "/account/api", ARENA = "/arena/api";
  const HDR = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
  const SECTIONS = [
    { key: "ships", label: "Ships" }, { key: "Weapons", label: "Weapons" }, { key: "Items", label: "Items" },
    { key: "Effects", label: "Effects" }, { key: "Map", label: "Map art" }, { key: "Screen", label: "Screen" },
    { key: "HUD", label: "HUD" }, { key: "Banners", label: "Banners" }, { key: "tilesets", label: "Tilesets" },
  ];
  const $ = (id) => document.getElementById(id);
  const el = (tag, props, ...kids) => {
    const e = document.createElement(tag);
    if (props) for (const [k, v] of Object.entries(props)) { if (k === "text") e.textContent = v; else if (k === "class") e.className = v; else e.setAttribute(k, v); }
    for (const k of kids) if (k != null) e.append(k);
    return e;
  };
  const say = (text, ok = true) => { $("msg").textContent = text || ""; $("msg").className = "msg " + (ok ? "ok" : "bad"); };

  let armory = null, yard = null, sets = null;
  let section = "Weapons", kind = "bombs";
  let pending = null; // { bytes, kind, title, source, prompt, name, again }
  let busy = false;

  async function get(url) {
    const r = await fetch(url, { credentials: "same-origin", cache: "no-store" });
    if (r.status === 401) throw Object.assign(new Error("Sign in first."), { status: 401 });
    const body = await r.json().catch(() => ({}));
    if (!r.ok || body.ok === false) throw new Error(body.message || "That didn't work.");
    return body;
  }
  async function post(url, data, signal) {
    const r = await fetch(url, { method: "POST", credentials: "same-origin", headers: HDR, body: JSON.stringify(data), signal });
    const body = await r.json().catch(() => ({}));
    if (!r.ok || body.ok === false) throw new Error(body.message || "That didn't work.");
    return body;
  }
  function b64(bytes) {
    let s = "";
    for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
    return btoa(s);
  }
  const fromB64 = (text) => Uint8Array.from(atob(text), (c) => c.charCodeAt(0));

  const artFor = (url, name, label) => (Kit.hasTypes(name) ? Kit.types(url, name, label) : Kit.sprite(url, name, label));

  // ---- loading ---------------------------------------------------------------------------------
  async function load() {
    try {
      [armory, yard] = await Promise.all([get(ACCT + "/armory"), get(ACCT + "/shipyard")]);
    } catch (e) {
      if (e.status === 401) { $("signin").hidden = false; $("body").hidden = true; return false; }
      say(e.message, false); return false;
    }
    try { sets = await get(ARENA + "/tilesets"); } catch { sets = { tilesets: [], max: 0 }; }
    $("signin").hidden = true; $("body").hidden = false;
    return true;
  }
  const kindsIn = (key) => (armory?.kinds ?? []).filter((k) => (k.group ?? "Weapons") === key);
  const kindOf = (name) => armory?.kinds.find((k) => k.name === name);
  function countOf(key) {
    if (key === "ships") return yard?.ships.length ?? 0;
    if (key === "tilesets") return sets?.tilesets.length ?? 0;
    const names = new Set(kindsIn(key).map((k) => k.name));
    return (armory?.items ?? []).filter((i) => names.has(i.kind)).length;
  }

  // ---- the page ----------------------------------------------------------------------------------
  function renderNav() {
    $("sections").replaceChildren(...SECTIONS.filter((s) => s.key === "ships" || s.key === "tilesets" || kindsIn(s.key).length).map((s) => {
      const b = el("button", { type: "button", "aria-pressed": String(s.key === section) }, el("span", { text: s.label }), el("i", { text: String(countOf(s.key)) }));
      b.addEventListener("click", () => { if (busy) return; section = s.key; location.hash = s.key.toLowerCase(); say(""); render(); });
      return b;
    }));
    $("capacity").textContent = armory ? `${armory.items.length} of ${armory.max} pictures, ${yard?.ships.length ?? 0} of ${yard?.max ?? 24} ships` : "";
  }

  function genItems(k) {
    const g = k === "ship" ? ["random", "prompt"] : kindOf(k)?.generate ?? [];
    return [
      ...(g.includes("random") ? [{ value: "random", text: "Random", title: "Made for you" }] : []),
      ...(g.includes("prompt") ? [{ value: "prompt", text: "Prompt", title: "Describe it and it's painted for you" }] : []),
    ];
  }

  function groupHead(k, label, note = "") {
    const up = el("button", { type: "button", class: "small", text: "Upload…" });
    up.addEventListener("click", () => { kind = k; $("file").accept = k === "tileset" ? ".bmp,.bm2,image/bmp" : ".png,.bmp,.bm2,image/png,image/bmp"; $("file").click(); });
    const acts = el("div", { class: "armacts" }, up);
    // Sheets of many small pictures (icons, digits...) are made cell by cell: Generate opens that,
    // starting from the one you wear (or the default).
    const cellItems = Kit.hasCells(k) ? [{ value: "cells", text: "Cell by cell…", title: "Prompt, colour or upload each cell (digits keep their shapes)" }] : [];
    const items = k === "tileset" ? [] : [...cellItems, ...genItems(k)];
    if (items.length) {
      const gen = el("button", { type: "button", class: "small", text: "Generate" });
      window.Dropdown?.menu(gen, items, (mode) => {
        kind = k;
        if (mode === "cells") { const id = armory?.slots?.[k]?.[0]; openCells(k, label, id ? `${ACCT}/armory/sheet?id=${id}` : `${ACCT}/graphics/image?slot=${k}&stock=1`); }
        else if (mode === "random") void generate("random");
        else openPrompt(k === "ship" ? "ship" : label.toLowerCase());
      });
      acts.append(gen);
    }
    if (k === "tileset") acts.append(el("a", { class: "small linkbtn", href: "/arena/me#tiles", text: "Draw one" }));
    return el("div", { class: "grouphead" }, el("div", { class: "gtitle" }, el("h3", { text: label }), note ? el("span", { class: "dim small", text: note }) : null), acts);
  }

  const dl = (url, stem) => Kit.downloadButton(`Download ${stem}`, () => void download(url, stem));
  function removeBtn(label, onClick) {
    const b = el("button", { type: "button", class: "akicon akdel", title: `Remove ${label}`, "aria-label": `Remove ${label}`, text: "✕" });
    b.addEventListener("click", onClick);
    return b;
  }
  function flyBtn(opts) {
    const b = el("button", { type: "button", class: "small ghost", text: "Watch it fly" });
    b.addEventListener("click", () => void Kit.watch({ boomUrl, ...opts }));
    return b;
  }
  const boomUrl = (name) => { const id = armory?.slots?.[name]?.[0]; return id ? `${ACCT}/armory/sheet?id=${id}` : `${ACCT}/graphics/image?slot=${name}&stock=1`; };

  /** Publish to Foundry: shares one of yours (a copy) for every pilot to see, keep and download. */
  function publishBtn(from, it, kind) {
    const b = el("button", { type: "button", class: "small ghost", text: "Publish", title: "Share it on the Foundry, for every pilot to keep" });
    b.addEventListener("click", async () => {
      if (busy || !confirm(`Publish ${it.name} to the Foundry? Every pilot will be able to see, keep and download it. You can take it down there.`)) return;
      busy = true; say(`Publishing ${it.name}…`);
      try {
        const r = await post(ACCT + "/gallery/add", { from, id: it.id, kind, name: it.name, keywords: it.prompt || "" });
        say(`${r.message || `${it.name} is on the Foundry.`} `);
        $("msg").append(el("a", { href: `/foundry.html#d${r.id}`, text: "See it on the Foundry" }));
      } catch (e) { say(e.message, false); }
      finally { busy = false; }
    });
    return b;
  }

  function shipCard(s) {
    const c = Kit.sprite(`${ACCT}/shipyard/sheet?id=${s.id}`, "ship", s.name);
    const on = (yard.slots ?? []).map((id, i) => (id === s.id ? SHIPS[i] : "")).filter(Boolean);
    const fly = el("select", { "aria-label": `Fly ${s.name} as`, "data-dd": "" },
      el("option", { value: "", text: "Fly as…" }), ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })));
    fly.addEventListener("change", () => { const n = Number(fly.value); if (n) void wearShip(s, n); });
    const card = Kit.card({ name: s.name, badge: on.length ? `As ${on.join(", ")}` : "", badgeKind: "on", art: c,
      buttons: [fly, publishBtn("shipyard", s, "ship"), dl(`${ACCT}/shipyard/sheet?id=${s.id}`, s.name), removeBtn(s.name, () => void removeShip(s))] });
    queueMicrotask(() => window.Dropdown?.enhance(fly));
    return card;
  }

  /** "Wearing" on every ship, else the ships it is on. */
  function wornBadge(k, id) {
    const row = armory.slots?.[k] ?? [];
    if ((row[0] || 0) === id) return k === "banner" ? (id ? "Your banner" : "") : "Wearing";
    const ships = row.map((x, s) => (s && x === id && id ? SHIPS[s - 1] : "")).filter(Boolean);
    return ships.length ? `On ${ships.join(", ")}` : "";
  }

  /** The cell editor for sheets of many small pictures: edit cell by cell, then keep it as a new picture. */
  function openCells(kind, label, sheetUrl) {
    void Kit.editCells({
      kind, title: `${label}: cells`, sheetUrl, name: `My ${label.toLowerCase()}`, doorUrl: boomUrl("icondoor"), pictureUrl: ACCT + "/armory/picture",
      actions: [{ label: "Add to Armory", primary: true, run: async (bytes, name) => {
        await post(ACCT + "/armory/add", { kind, name, source: "uploaded", sheet: b64(bytes) });
        return `${name} is in your Armory. Wear it whenever you like.`;
      } }],
      done: async (note) => { say(note); await load(); render(); },
    });
  }
  function cellsBtn(kind, label, sheetUrl) {
    const b = el("button", { type: "button", class: "small ghost", text: "Edit…", title: "Change it cell by cell: prompt, colour, upload" });
    b.addEventListener("click", () => openCells(kind, label, sheetUrl));
    return b;
  }

  function itemCard(it) {
    const url = `${ACCT}/armory/sheet?id=${it.id}`;
    const wearing = (armory.slots?.[it.kind]?.[0] || 0) === it.id;
    const buttons = [];
    if (!wearing) { const w = el("button", { type: "button", class: "small", text: "Wear" }); w.addEventListener("click", () => void wearItem(it, it.id)); buttons.push(w); }
    if (Kit.flies(it.kind)) buttons.push(flyBtn({ title: it.name, kind: it.kind, sheetUrl: url }));
    if (Kit.hasCells(it.kind)) buttons.push(cellsBtn(it.kind, kindOf(it.kind)?.label ?? it.kind, url));
    if (it.kind !== "gradient") buttons.push(publishBtn("armory", it, it.kind)); // the gradient is a colour table: not shared
    buttons.push(dl(url, it.name), removeBtn(it.name, () => void removeItem(it)));
    return Kit.card({ name: it.name, badge: wornBadge(it.kind, it.id), badgeKind: "on", art: artFor(url, it.kind, it.name), buttons });
  }

  function defaultCard(k) {
    const url = `${ACCT}/graphics/image?slot=${k.name}&stock=1`;
    const wearing = !(armory.slots?.[k.name]?.[0]);
    const buttons = [];
    if (!wearing) { const w = el("button", { type: "button", class: "small", text: "Wear" }); w.addEventListener("click", () => void wearItem({ kind: k.name, name: `The default ${k.label.toLowerCase()}` }, 0)); buttons.push(w); }
    if (Kit.flies(k.name)) buttons.push(flyBtn({ title: `Default ${k.label.toLowerCase()}`, kind: k.name, sheetUrl: url }));
    if (Kit.hasCells(k.name)) buttons.push(cellsBtn(k.name, k.label, url));
    buttons.push(dl(url, k.name));
    return Kit.card({ name: "Default", badge: wornBadge(k.name, 0), badgeKind: "on", art: artFor(url, k.name, "Default"), buttons, cls: "default" });
  }

  function group(k, label, cards, wide = false, note = "") {
    return el("section", { class: "armgroup", "aria-label": label }, groupHead(k, label, note), el("ul", { class: "armgrid" + (wide ? " wide" : "") }, ...cards));
  }
  const empty = (text) => el("li", { class: "empty", text });

  function render() {
    renderNav();
    const out = [];
    if (section === "ships") {
      const cards = (yard?.ships ?? []).map(shipCard);
      out.push(group("ship", "Ships", cards.length ? cards : [empty("Ships you make or keep land here.")]));
    } else if (section === "tilesets") {
      const cards = (sets?.tilesets ?? []).map((t) => Kit.card({ name: t.name,
        art: el("img", { src: `${ARENA}/tilesets/file?id=${t.id}`, alt: "", loading: "lazy" }),
        buttons: [dl(`${ARENA}/tilesets/file?id=${t.id}`, t.name), removeBtn(t.name, () => void removeTileset(t))] }));
      out.push(group("tileset", "Tilesets", cards.length ? cards : [empty("Tilesets you draw, upload or keep from the Foundry land here.")], true,
        "Put one in a map from the map editor's Tile art menu."));
    } else {
      for (const k of kindsIn(section)) {
        const mine = (armory?.items ?? []).filter((i) => i.kind === k.name).map(itemCard);
        const cards = k.name === "banner" ? mine : [defaultCard(k), ...mine];
        out.push(group(k.name, k.label, cards.length ? cards : [empty("Banners you upload or keep from the Foundry land here.")], Kit.hasTypes(k.name)));
      }
    }
    $("groups").replaceChildren(...out);
  }

  // ---- actions ---------------------------------------------------------------------------------
  async function act(text, fn) {
    if (busy) return;
    busy = true; say(text);
    try { const m = await fn(); say(m || "Done."); }
    catch (e) { if ($("gendlg").open) { genNote(e.message, false); say(""); } else say(e.message, false); }
    finally { busy = false; await load(); render(); }
  }
  const wearShip = (s, n) => act(`Flying ${s.name} as ${SHIPS[n - 1]}…`, async () => { await post(ACCT + "/shipyard/slot", { slot: n, id: s.id }); return `${s.name} flies as ${SHIPS[n - 1]} now.`; });
  const wearItem = (it, id) => act(`Wearing ${it.name}…`, async () => {
    await post(ACCT + "/armory/slot", { kind: it.kind, ship: 0, id });
    return `You wear ${it.name} now${id ? " (in the game while Use my own is on)" : ""}.`;
  });
  const removeItem = (it) => confirm(`Remove ${it.name} from your Armory?`) && act(`Removing ${it.name}…`, async () => (await post(ACCT + "/armory/remove", { id: it.id })).message);
  const removeShip = (s) => confirm(`Remove ${s.name} from your Armory?`) && act(`Removing ${s.name}…`, async () => (await post(ACCT + "/shipyard/remove", { id: s.id })).message);
  const removeTileset = (t) => confirm(`Remove ${t.name} from your tilesets?`) && act(`Removing ${t.name}…`, async () => (await post(ARENA + "/tilesets/remove", { id: String(t.id) })).message);

  async function download(url, stem) {
    try {
      const r = await fetch(url, { credentials: "same-origin" });
      if (!r.ok) throw new Error();
      const bytes = new Uint8Array(await r.arrayBuffer());
      const png = bytes[0] === 0x89;
      const a = el("a", { href: URL.createObjectURL(new Blob([bytes], { type: png ? "image/png" : "image/bmp" })), download: `${stem.replace(/[^\w-]+/g, "-")}.${png ? "png" : "bmp"}` });
      document.body.append(a); a.click(); a.remove();
      setTimeout(() => URL.revokeObjectURL(a.href), 10000);
    } catch { say(`Couldn't download ${stem}.`, false); }
  }

  // ---- making new ones: Upload, Generate (Random, Prompt); shown before it's kept -----------------
  const genNote = (text, ok = true) => { $("genmsg").textContent = text || ""; $("genmsg").className = "msg " + (ok ? "ok" : "bad"); };
  /** The new-picture window at its first step: what to draw. */
  function openPrompt(what) {
    pending = null;
    $("reviewtitle").textContent = `New ${what}: describe it`;
    $("promptlabel").textContent = `Describe your ${what}`;
    $("promptform").hidden = false; $("review").hidden = true; $("keep").hidden = true; $("again").hidden = true;
    $("discard").textContent = "Cancel"; genNote("");
    if (!$("gendlg").open) $("gendlg").showModal();
    $("prompt").focus();
  }
  async function paintReview(bytes) {
    const img = Kit.keyBlack(await createImageBitmap(new Blob([bytes])));
    const c = $("reviewcanvas"), k = Math.max(1, Math.min(4, Math.floor(Math.min(640 / img.width, 360 / img.height)) || 1));
    c.width = img.width * k; c.height = img.height * k;
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.drawImage(img, 0, 0, c.width, c.height);
  }
  /** The new-picture window showing the picture, to keep or not; null closes it. */
  async function showReview(next) {
    pending = next;
    if (!next) { if ($("gendlg").open) $("gendlg").close(); return; }
    $("promptform").hidden = true; $("review").hidden = false; $("keep").hidden = false;
    $("discard").textContent = "Discard"; genNote(next.note || "");
    if (!$("gendlg").open) $("gendlg").showModal();
    await paintReview(next.bytes);
    $("reviewname").value = next.name;
    $("reviewtitle").textContent = next.title;
    next.turned = Kit.turnChoice($("turnbox"), $("turn"), next.source === "uploaded" ? "" : next.kind, next.bytes, ACCT + "/armory/turn", HDR);
    $("again").hidden = !next.again;
    $("keep").focus();
  }

  async function generate(mode, prompt = "", batch = null) {
    if (busy) return;
    const ships = kind === "ship", what = ships ? "ship" : kindOf(kind)?.label.toLowerCase() ?? kind;
    busy = true; say("");
    const pop = Kit.busy(mode === "prompt" ? `Drawing your ${what}…` : `Making ${what}…`, mode === "prompt" ? "usually 20–60 s" : ships ? "a fresh batch takes a few minutes" : "");
    try {
      const req = ships ? { mode, prompt: prompt || undefined, batch: batch || undefined } : { kind, mode, prompt: prompt || undefined, batch: batch || undefined };
      const body = await post(ACCT + (ships ? "/shipyard/generate" : "/armory/generate"), req, pop.signal);
      const forKind = kind;
      await showReview({ bytes: fromB64(body.sheet), kind: forKind, title: `New ${what}`, source: mode === "prompt" ? "generated" : "random", prompt,
        name: `New ${what}`, again: () => { kind = forKind; return generate(mode, prompt, body.batch || null); } });
      say("");
    } catch (e) {
      const text = Kit.aborted(e) ? "Cancelled." : e.message;
      if ($("gendlg").open) genNote(text, Kit.aborted(e)); else say(text, Kit.aborted(e));
    }
    finally { pop.done(); busy = false; }
  }

  async function keep() {
    if (!pending || busy) return;
    const p = pending, name = $("reviewname").value.trim();
    await act("Keeping it…", async () => {
      if (p.kind === "tileset") {
        const r = await fetch(`${ARENA}/tilesets/save?name=${encodeURIComponent(name || "tileset")}`, { method: "POST", credentials: "same-origin", headers: HDR, body: JSON.stringify({ bmp: b64(p.bytes), roles: null }) });
        const body = await r.json().catch(() => ({}));
        if (!r.ok || body.ok === false) throw new Error(body.message || "Couldn't keep that tileset.");
        showReview(null); return `${name || "It"} is in your tilesets.`;
      }
      const data = { name, source: p.source, sheet: b64(p.bytes) };
      if (p.prompt) data.prompt = p.prompt;
      if (p.kind === "ship") await post(ACCT + "/shipyard/add", data);
      else await post(ACCT + "/armory/add", { ...data, kind: p.kind });
      showReview(null);
      return `${name || "It"} is in your Armory.`;
    });
  }

  // ---- wiring ----------------------------------------------------------------------------------
  $("file").addEventListener("change", async () => {
    const f = $("file").files[0]; $("file").value = "";
    if (!f) return;
    const bytes = new Uint8Array(await f.arrayBuffer());
    const what = kind === "ship" ? "ship" : kind === "tileset" ? "tileset" : kindOf(kind)?.label.toLowerCase() ?? kind;
    try { await showReview({ bytes, kind, title: `Upload: ${what}`, source: "uploaded", prompt: "", name: f.name.replace(/\.[^.]+$/, "").slice(0, 40), again: null, note: kind === "tileset" ? "" : "It must keep the game's size and frame layout." }); }
    catch { say("That file isn't a picture the browser can read.", false); }
  });
  $("promptform").addEventListener("submit", (e) => {
    e.preventDefault();
    const text = $("prompt").value.trim();
    if (!text) { genNote("Describe what to draw.", false); return; }
    void generate("prompt", text);
  });
  $("turn").addEventListener("change", async () => {
    const p = pending, how = $("turn").value;
    if (!p?.turned) return;
    $("turn").disabled = true; $("keep").disabled = true;
    try { p.bytes = await p.turned(how); if (pending === p) { await paintReview(p.bytes); genNote(""); } }
    catch (e) { if (pending === p) genNote(e.message, false); }
    finally { $("turn").disabled = false; $("keep").disabled = false; }
  });
  $("keep").addEventListener("click", () => void keep());
  $("again").addEventListener("click", () => { const a = pending?.again; void a?.(); });
  $("discard").addEventListener("click", () => { const had = !!pending; void showReview(null); if (had) say("Discarded. Nothing was kept."); });
  $("gendlg").addEventListener("close", () => { pending = null; });

  (async () => {
    const want = location.hash.slice(1).toLowerCase();
    const s = SECTIONS.find((x) => x.key.toLowerCase() === want);
    if (s) section = s.key;
    if (await load()) render();
  })();
})();
