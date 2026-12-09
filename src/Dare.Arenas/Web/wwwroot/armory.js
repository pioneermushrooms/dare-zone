// The pilot's Armory page (/account/armory): everything they made or kept to fly with, by section.
//   Ships: the shipyard API (/account/api/shipyard), each flown as one of the eight ships.
//   Weapons, Items, Effects, Map, Screen, Banners: /account/api/armory, worn on every ship (per-ship
//   weapons are set in the game's overlay). Each kind is a group: its own Upload and Generate, the
//   game's own picture (Default) first, then yours; the one you wear says so.
//   Tilesets: the Tile Editor's library (/arena/api/tilesets), put into maps from the map editor.
//   Game modes: the account's game modes (/arena/api/gamemodes): made in the Arena Editor or kept from the
//   Foundry; Publish shares one there, Edit opens it in the Arena Editor.
//   Sets: your own pictures linked under a name (armory-sets.js); Wear set puts them all on at once,
//   after showing what it replaces. Any card's Set menu puts it in a set or takes it out.
// Cards, type grids and Watch it fly come from armory-kit.js, as on the arena editor's Armory tab.
// Text goes in with textContent only.
"use strict";
(() => {
  const Kit = window.ArmoryKit, Sets = window.ArmorySets, Icons = window.ArmoryIcons;
  const ACCT = "/account/api", ARENA = "/arena/api";
  const HDR = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
  const SECTIONS = [
    { key: "sets", label: "Sets" }, { key: "ships", label: "Ships" }, { key: "Weapons", label: "Weapons" }, { key: "Items", label: "Items" },
    { key: "Effects", label: "Effects" }, { key: "Map", label: "Map art" }, { key: "Map objects", label: "Map objects" }, { key: "Screen", label: "Screen" },
    { key: "HUD", label: "HUD" }, { key: "Banners", label: "Banners" }, { key: "tilesets", label: "Tilesets" }, { key: "gamemodes", label: "Game modes" },
  ];
  const $ = (id) => document.getElementById(id);
  const el = (tag, props, ...kids) => {
    const e = document.createElement(tag);
    if (props) for (const [k, v] of Object.entries(props)) { if (k === "text") e.textContent = v; else if (k === "class") e.className = v; else e.setAttribute(k, v); }
    for (const k of kids) if (k != null) e.append(k);
    return e;
  };
  const say = (text, ok = true) => { $("msg").textContent = text || ""; $("msg").className = "msg " + (ok ? "ok" : "bad"); };

  let armory = null, yard = null, sets = null, modes = null;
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
    try { modes = await get(ARENA + "/gamemodes"); } catch { modes = { modes: [], max: 25 }; }
    $("signin").hidden = true; $("body").hidden = false;
    return true;
  }
  const kindsIn = (key) => (armory?.kinds ?? []).filter((k) => (k.group ?? "Weapons") === key);
  const kindOf = (name) => armory?.kinds.find((k) => k.name === name);
  function countOf(key) {
    if (key === "ships") return yard?.ships.length ?? 0;
    if (key === "sets") return armory?.sets?.length ?? 0;
    if (key === "tilesets") return sets?.tilesets.length ?? 0;
    if (key === "gamemodes") return modes?.modes.length ?? 0;
    const names = new Set(kindsIn(key).map((k) => k.name));
    return (armory?.items ?? []).filter((i) => names.has(i.kind)).length;
  }

  // ---- the page ----------------------------------------------------------------------------------
  function renderNav() {
    $("sections").replaceChildren(...SECTIONS.filter((s) => s.key === "ships" || s.key === "sets" || s.key === "tilesets" || s.key === "gamemodes" || kindsIn(s.key).length).map((s) => {
      const b = el("button", { type: "button", "aria-pressed": String(s.key === section) }, el("span", { text: s.label }), el("i", { text: String(countOf(s.key)) }));
      b.addEventListener("click", () => { if (busy) return; section = s.key; location.hash = s.key.toLowerCase(); say(""); render(); });
      return b;
    }));
    $("capacity").textContent = armory ? `${armory.items.length} of ${armory.max} pictures, ${yard?.ships.length ?? 0} of ${yard?.max ?? 24} ships` : "";
  }

  function genItems(k) {
    if (k === "ship") return Kit.shipGenerators(yard);
    const g = kindOf(k)?.generate ?? [];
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
        else openPrompt(k === "ship" ? (mode === "tripo" ? "3D ship" : "ship") : label.toLowerCase(), mode === "tripo" ? "tripo" : "prompt");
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

  const shipBadge = (s) => { const on = (yard.slots ?? []).map((id, i) => (id === s.id ? SHIPS[i] : "")).filter(Boolean); return on.length ? `As ${on.join(", ")}` : ""; };
  function shipButtons(s) {
    const fly = el("select", { "aria-label": `Fly ${s.name} as`, "data-dd": "" },
      el("option", { value: "", text: "Fly as…" }), ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })));
    fly.addEventListener("change", () => { const n = Number(fly.value); if (n) void wearShip(s, n); });
    queueMicrotask(() => window.Dropdown?.enhance(fly));
    return [fly, flyBtn({ title: s.name, kind: "ship", sheetUrl: `${ACCT}/shipyard/sheet?id=${s.id}` }), setBtn("ship", s), publishBtn("shipyard", s, "ship"),
      dl(`${ACCT}/shipyard/sheet?id=${s.id}`, s.name), removeBtn(s.name, () => void removeShip(s))];
  }
  function shipCard(s) {
    const c = Kit.sprite(`${ACCT}/shipyard/sheet?id=${s.id}`, "ship", s.name);
    return Kit.card({ name: s.name, badge: shipBadge(s), badgeKind: "on", art: c, set: Sets.partOf(armory?.sets, s.set),
      buttons: shipButtons(s), open: () => openCard(`ship:${s.id}`) });
  }

  /** "Wearing" on every ship, else the ships it is on. */
  function wornBadge(k, id) {
    const row = armory.slots?.[k] ?? [];
    if ((row[0] || 0) === id) return k === "banner" ? (id ? "Your banner" : "") : "Wearing";
    const ships = row.map((x, s) => (s && x === id && id ? SHIPS[s - 1] : "")).filter(Boolean);
    return ships.length ? `On ${ships.join(", ")}` : "";
  }

  /**
   * The cell editor for sheets of many small pictures: edit cell by cell, then keep it as a new picture,
   * for item icons either the entire sheet or just the icons changed (armory-icons.js). `patch` is a
   * single-icon item to edit, opened over the sheet at sheetUrl.
   */
  function openCells(kind, label, sheetUrl, patch = null) {
    void Kit.editCells({
      kind, title: `${label}: cells`, sheetUrl, name: patch?.name ?? `My ${label.toLowerCase()}`, doorUrl: boomUrl("icondoor"), pictureUrl: ACCT + "/armory/picture",
      patch: patch && { url: `${ACCT}/armory/sheet?id=${patch.id}`, cells: patch.cells },
      actions: [{ label: "Add to Armory", primary: true, keeps: true, run: async (bytes, name, { cells } = {}) => {
        await post(ACCT + "/armory/add", { kind, name, source: "uploaded", sheet: b64(bytes), cells });
        return cells ? `${name} is in your Armory: wear it to change just ${cells.length === 1 ? "that icon" : `those ${cells.length} icons`} over the icons you use.`
          : `${name} is in your Armory. Wear it whenever you like.`;
      } }],
      done: async (note) => { say(note); await load(); render(); },
    });
  }
  /**
   * The type editor for sheets of types (bombs, bullets, the powerball...): one type, a row of them or the
   * whole sheet restyled with a prompt, an upload or a colour, then kept as a new picture. It starts on the
   * type picked in the opened card, if any.
   */
  function openTypes(kind, label, sheetUrl) {
    const stock = `${ACCT}/graphics/image?slot=${kind}&stock=1`;
    const refs = [{ name: "This picture", url: sheetUrl }, ...(sheetUrl === stock ? [] : [{ name: "Default", url: stock }]),
      ...(armory?.items ?? []).filter((i) => i.kind === kind && !Icons?.isPatch(i) && `${ACCT}/armory/sheet?id=${i.id}` !== sheetUrl)
        .map((i) => ({ name: i.name, url: `${ACCT}/armory/sheet?id=${i.id}` }))];
    void Kit.editTypes({
      kind, title: `${label}: types`, sheetUrl, name: `My ${label.toLowerCase()}`, restyleUrl: ACCT + "/armory/restyle", fields: { kind },
      refs, boomUrl,
      actions: [{ label: "Add to Armory", primary: true, run: async (bytes, name) => {
        await post(ACCT + "/armory/add", { kind, name, source: "generated", sheet: b64(bytes) });
        return `${name} is in your Armory. Wear it whenever you like.`;
      } }],
      done: async (note) => { say(note); await load(); render(); },
    });
  }
  const restyles = (k) => Kit.hasTypes(k) && (kindOf(k)?.generate ?? []).includes("prompt");
  function typesBtn(kind, label, sheetUrl) {
    const b = el("button", { type: "button", class: "small ghost", text: "Edit…", title: "Restyle one type, a row (every level) or all of it: prompt, colour, upload" });
    b.addEventListener("click", () => openTypes(kind, label, sheetUrl));
    return b;
  }
  function cellsBtn(kind, label, sheetUrl) {
    const b = el("button", { type: "button", class: "small ghost", text: "Edit…", title: "Change it cell by cell: prompt, colour, upload" });
    b.addEventListener("click", () => openCells(kind, label, sheetUrl));
    return b;
  }

  /** A single-icon item's buttons: worn over the sheet in use (and taken off on its own), edited over the icons you wear, not published. */
  function patchButtons(it) {
    const url = `${ACCT}/armory/sheet?id=${it.id}`, label = kindOf(it.kind)?.label ?? it.kind, on = Icons.wearing(armory, it);
    const wear = el("button", { type: "button", class: "small", text: on ? "Take off" : "Wear" });
    wear.addEventListener("click", () => void (on ? takeOffPatch(it) : wearItem(it, it.id)));
    const edit = el("button", { type: "button", class: "small ghost", text: "Edit…", title: "Change its icons, over the icons you wear" });
    edit.addEventListener("click", () => openCells(it.kind, label, wornSheetUrl(it.kind), it));
    return [wear, edit, setBtn("item", it), dl(url, it.name), removeBtn(it.name, () => void removeItem(it))];
  }
  /** "Wearing over" for a worn single-icon item, else what it holds ("Guns level 2"). */
  const patchBadge = (it) => (Icons.wearing(armory, it) ? "Wearing over" : Icons.describe(it.cells, Kit.CELLMAPS[it.kind]?.cells.map((c) => c.name)));
  /** The whole sheet of `kind` worn now (or the default), which single icons go over. */
  const wornSheetUrl = (k) => { const id = armory?.slots?.[k]?.[0]; return id ? `${ACCT}/armory/sheet?id=${id}` : `${ACCT}/graphics/image?slot=${k}&stock=1`; };

  function itemButtons(it) {
    if (Icons?.isPatch(it)) return patchButtons(it);
    const url = `${ACCT}/armory/sheet?id=${it.id}`;
    // a map object isn't worn: an arena places it (the Arena Editor's LVZ panel)
    const wearing = it.kind === "object" || (armory.slots?.[it.kind]?.[0] || 0) === it.id;
    const buttons = [];
    if (!wearing) { const w = el("button", { type: "button", class: "small", text: "Wear" }); w.addEventListener("click", () => void wearItem(it, it.id)); buttons.push(w); }
    if (Kit.flies(it.kind)) buttons.push(flyBtn({ title: it.name, kind: it.kind, sheetUrl: url }));
    if (Kit.hasCells(it.kind)) buttons.push(cellsBtn(it.kind, kindOf(it.kind)?.label ?? it.kind, url));
    if (restyles(it.kind)) buttons.push(typesBtn(it.kind, kindOf(it.kind)?.label ?? it.kind, url));
    buttons.push(setBtn("item", it));
    if (it.kind !== "gradient") buttons.push(publishBtn("armory", it, it.kind)); // the gradient is a colour table: not shared
    buttons.push(dl(url, it.name), removeBtn(it.name, () => void removeItem(it)));
    return buttons;
  }
  function itemCard(it) {
    const url = `${ACCT}/armory/sheet?id=${it.id}`, patch = !!Icons?.isPatch(it);
    return Kit.card({ name: it.name, badge: patch ? patchBadge(it) : wornBadge(it.kind, it.id), badgeKind: patch && !Icons.wearing(armory, it) ? "" : "on",
      art: patch ? Icons.cellsArt(url, it.kind, it.cells) : artFor(url, it.kind, it.name), buttons: itemButtons(it),
      set: Sets.partOf(armory.sets, it.set), open: () => openCard(`item:${it.id}`) });
  }

  function defaultButtons(k) {
    const url = `${ACCT}/graphics/image?slot=${k.name}&stock=1`;
    const wearing = !(armory.slots?.[k.name]?.[0]);
    const buttons = [];
    if (!wearing) { const w = el("button", { type: "button", class: "small", text: "Wear" }); w.addEventListener("click", () => void wearItem({ kind: k.name, name: `The default ${k.label.toLowerCase()}` }, 0)); buttons.push(w); }
    if (Kit.flies(k.name)) buttons.push(flyBtn({ title: `Default ${k.label.toLowerCase()}`, kind: k.name, sheetUrl: url }));
    if (Kit.hasCells(k.name)) buttons.push(cellsBtn(k.name, k.label, url));
    if (restyles(k.name)) buttons.push(typesBtn(k.name, k.label, url));
    buttons.push(dl(url, k.name));
    return buttons;
  }
  function defaultCard(k) {
    const url = `${ACCT}/graphics/image?slot=${k.name}&stock=1`;
    return Kit.card({ name: "Default", badge: wornBadge(k.name, 0), badgeKind: "on", art: artFor(url, k.name, "Default"), buttons: defaultButtons(k), cls: "default",
      open: () => openCard(`default:${k.name}`) });
  }

  // ---- an opened card: big, each picture of it to enlarge, every action, and Rename ----------------
  /** Opens (or, after the page redraws, refreshes) the card `key` ("item:12", "ship:3", "default:bombs"); false when it's gone. */
  function openCard(key) {
    const [what, ref] = [key.slice(0, key.indexOf(":")), key.slice(key.indexOf(":") + 1)];
    if (what === "item") {
      const it = armory?.items.find((i) => i.id === Number(ref));
      if (!it) return false;
      void Kit.detail({ key, name: it.name, badge: Icons?.isPatch(it) ? patchBadge(it) : wornBadge(it.kind, it.id), set: Sets.partOf(armory.sets, it.set), prompt: it.prompt,
        url: `${ACCT}/armory/sheet?id=${it.id}`, kind: it.kind, buttons: itemButtons(it), rename: () => void renameItem("item", it),
        // a single-icon patch (armory-icons.js, when loaded) shows as its icons over the sheet
        art: window.ArmoryIcons?.isPatch?.(it) ? window.ArmoryIcons.cellsArt(`${ACCT}/armory/sheet?id=${it.id}`, it.kind, it.cells, 6) : null });
    } else if (what === "ship") {
      const s = yard?.ships.find((x) => x.id === Number(ref));
      if (!s) return false;
      void Kit.detail({ key, name: s.name, badge: shipBadge(s), set: Sets.partOf(armory?.sets, s.set), prompt: s.prompt,
        url: `${ACCT}/shipyard/sheet?id=${s.id}`, kind: "ship", buttons: shipButtons(s), rename: () => void renameItem("ship", s) });
    } else {
      const k = kindOf(ref);
      if (!k) return false;
      void Kit.detail({ key, name: `Default ${k.label.toLowerCase()}`, badge: wornBadge(k.name, 0), url: `${ACCT}/graphics/image?slot=${k.name}&stock=1`, kind: k.name, buttons: defaultButtons(k) });
    }
    return true;
  }
  async function renameItem(what, p) {
    if (busy) return;
    const name = await Sets.askName(`Rename ${p.name}`, p.name, "Rename");
    if (name && name !== p.name) await act("Renaming…", async () => (await post(ACCT + (what === "ship" ? "/shipyard/rename" : "/armory/rename"), { id: p.id, name })).message);
  }

  function group(k, label, cards, wide = false, note = "") {
    return el("section", { class: "armgroup", "aria-label": label }, groupHead(k, label, note), el("ul", { class: "armgrid" + (wide ? " wide" : "") }, ...cards));
  }
  const empty = (text) => el("li", { class: "empty", text });

  // ---- sets -------------------------------------------------------------------------------------
  /** A card's Set menu: put it in one of your sets (or a new one), or take it out of its own. */
  function setBtn(what, p) {
    const b = el("button", { type: "button", class: "small ghost", text: "Set", title: p.set ? Sets.partOf(armory?.sets, p.set) : "Put it in a set, to wear with others" });
    window.Dropdown?.menu(b, () => [
      ...(armory?.sets ?? []).filter((x) => x.id !== p.set).map((x) => ({ value: `put:${x.id}`, text: `Put in ${x.name}` })),
      { value: "new", text: "New set…", title: "Make a set and put this in it" },
      ...(p.set ? [{ value: "out", text: `Take out of ${Sets.nameOf(armory?.sets, p.set)}` }] : []),
    ], (v) => {
      if (v === "out") void putIn(what, p, 0);
      else if (v === "new") void newSet(what, p);
      else void putIn(what, p, Number(v.slice(4)));
    });
    return b;
  }

  const memberUrl = (m) => (m.what === "ship" ? `${ACCT}/shipyard/sheet?id=${m.id}` : `${ACCT}/armory/sheet?id=${m.id}`);
  function memberCard(set, m) {
    const url = memberUrl(m);
    const art = m.what === "ship" ? Kit.sprite(url, "ship", m.name) : artFor(url, m.kind, m.name);
    const out = el("button", { type: "button", class: "small ghost", text: "Take out", title: `Take ${m.name} out of ${set.name} (it stays in your Armory)` });
    out.addEventListener("click", () => void putIn(m.what, m, 0));
    return Kit.card({ name: m.name, badge: m.what === "ship" ? "Ship" : kindOf(m.kind)?.label ?? m.kind, art, buttons: [out], open: () => openCard(`${m.what}:${m.id}`) });
  }

  function setGroup(set) {
    const list = Sets.members(set.id, armory.items, yard?.ships);
    const wear = el("button", { type: "button", class: "small hot", text: "Wear set" });
    wear.disabled = !list.length;
    wear.addEventListener("click", () => void wearSet(set, list));
    const ren = el("button", { type: "button", class: "small ghost", text: "Rename…" });
    ren.addEventListener("click", () => void renameSet(set));
    const del = el("button", { type: "button", class: "small ghost", text: "Delete set", title: "The pictures stay in your Armory" });
    del.addEventListener("click", () => void deleteSet(set, list.length));
    const head = el("div", { class: "grouphead" },
      el("div", { class: "gtitle" }, el("h3", { text: set.name }), el("span", { class: "dim small", text: list.length === 1 ? "1 picture" : `${list.length} pictures` })),
      el("div", { class: "armacts" }, wear, ren, del));
    const cards = list.map((m) => memberCard(set, m));
    return el("section", { class: "armgroup", "aria-label": `Set: ${set.name}` }, head,
      el("ul", { class: "armgrid" }, ...(cards.length ? cards : [empty("Empty for now. Use Set on any picture of yours to put it in.")])));
  }

  function setsSection() {
    const add = el("button", { type: "button", class: "small", text: "New set…" });
    add.addEventListener("click", () => void newSet());
    const head = el("div", { class: "grouphead" },
      el("div", { class: "gtitle" }, el("h3", { text: "Sets" }), el("span", { class: "dim small", text: "Link pictures you made, then wear them together. A picture is in one set at most." })),
      el("div", { class: "armacts" }, add));
    const all = (armory?.sets ?? []).map(setGroup);
    return [el("section", { class: "armgroup", "aria-label": "Sets" }, head,
      all.length ? null : el("ul", { class: "armgrid" }, empty("No sets yet. Make one, or use Set on any picture of yours."))), ...all];
  }

  // ---- game modes ---------------------------------------------------------------------------------
  /** A game mode has no picture: its summary (and what the map needs), read when its card is drawn. */
  function modeArt(m) {
    const box = el("div", { class: "gmart" }, el("p", { class: "dim small", text: "…" }));
    get(`${ARENA}/gamemodes/get?id=${m.id}`).then((r) => {
      const d = r.data || {};
      box.replaceChildren(d.needs ? el("p", { class: "gmneeds small", text: "Map needs: " + d.needs }) : "",
        el("p", { class: "small", text: d.summary || "Open it in the Arena Editor to see its rules." }));
    }).catch(() => box.replaceChildren(el("p", { class: "dim small", text: "Couldn't read it." })));
    return box;
  }
  function modeCard(m) {
    const edit = el("a", { class: "small linkbtn", href: `/arena/me?gm=${m.id}#gamemode`, text: "Edit" });
    return Kit.card({ name: m.name, badge: m.madeBy ? `by ${m.madeBy}` : "", art: modeArt(m), cls: "gmcard",
      buttons: [edit, publishBtn("gamemode", m, "gamemode"), removeBtn(m.name, () => void removeMode(m))] });
  }
  function modesSection() {
    const make = el("a", { class: "small linkbtn", href: "/arena/me#gamemode", text: "Make one" });
    const browse = el("a", { class: "small linkbtn", href: "/foundry.html?kind=gamemode", text: "Browse the Foundry" });
    const head = el("div", { class: "grouphead" },
      el("div", { class: "gtitle" }, el("h3", { text: "Game modes" }),
        el("span", { class: "dim small", text: `Rules you apply to your arenas from the Arena Editor. ${modes?.modes.length ?? 0} of ${modes?.max ?? 25}.` })),
      el("div", { class: "armacts" }, make, browse));
    const cards = (modes?.modes ?? []).map(modeCard);
    return el("section", { class: "armgroup", "aria-label": "Game modes" }, head,
      el("ul", { class: "armgrid wide" }, ...(cards.length ? cards : [empty("Game modes you make in the Arena Editor or keep from the Foundry land here.")])));
  }
  const removeMode = (m) => confirm(`Delete the game mode ${m.name}? Arenas already playing it keep their settings.`)
    && act(`Deleting ${m.name}…`, async () => (await post(ARENA + "/gamemodes/remove", { id: String(m.id) })).message);

  function render() {
    renderNav();
    const out = [];
    if (section === "sets") {
      out.push(...setsSection());
    } else if (section === "ships") {
      const cards = (yard?.ships ?? []).map(shipCard);
      out.push(group("ship", "Ships", cards.length ? cards : [empty("Ships you make or keep land here.")]));
    } else if (section === "gamemodes") {
      out.push(modesSection());
    } else if (section === "tilesets") {
      const cards = (sets?.tilesets ?? []).map((t) => Kit.card({ name: t.name,
        art: el("img", { src: `${ARENA}/tilesets/file?id=${t.id}`, alt: "", loading: "lazy" }),
        buttons: [dl(`${ARENA}/tilesets/file?id=${t.id}`, t.name), removeBtn(t.name, () => void removeTileset(t))] }));
      out.push(group("tileset", "Tilesets", cards.length ? cards : [empty("Tilesets you draw, upload or keep from the Foundry land here.")], true,
        "Put one in a map from the map editor's Tile art menu."));
    } else {
      for (const k of kindsIn(section)) {
        const mine = (armory?.items ?? []).filter((i) => i.kind === k.name).map(itemCard);
        const cards = k.name === "banner" || k.name === "object" ? mine : [defaultCard(k), ...mine];
        const none = k.name === "object" ? "Map objects you keep from the Foundry land here. Put one on an arena's map from the Arena Editor's LVZ panel."
          : "Banners you upload or keep from the Foundry land here.";
        out.push(group(k.name, k.label, cards.length ? cards : [empty(none)], Kit.hasTypes(k.name)));
      }
    }
    $("groups").replaceChildren(...out);
    const open = Kit.detailKey(); // an opened card shows what changed, or closes when it's gone
    if (open && !openCard(open)) Kit.closeDetail();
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
    const r = await post(ACCT + "/armory/slot", { kind: it.kind, ship: 0, id });
    if (Icons?.isPatch(it)) return r.message; // over the sheet in use: the server says what it took off
    return `You wear ${it.name} now${id ? " (in the game while Use my own is on)" : ""}.`;
  });
  const takeOffPatch = (it) => act(`Taking off ${it.name}…`, async () => (await post(ACCT + "/armory/patch/off", { id: it.id })).message);
  // Sets: names are asked for in a small window; Wear set shows what it replaces first.
  async function newSet(what = "", p = null) {
    if (busy) return;
    const name = await Sets.askName(p ? `New set with ${p.name}` : "New set", "", "Make set");
    if (!name) return;
    await act(`Making ${name}…`, async () => {
      const r = await post(ACCT + "/armory/sets/new", { name });
      if (p) { await post(ACCT + "/armory/sets/put", { what, id: p.id, set: r.id }); return `Made ${name} with ${p.name} in it.`; }
      return `${r.message} Use Set on any picture of yours to put it in.`;
    });
  }
  const putIn = (what, p, set) => act(set ? `Putting ${p.name} in a set…` : `Taking ${p.name} out…`, async () => {
    const r = await post(ACCT + "/armory/sets/put", { what, id: p.id, set });
    return set ? `${p.name}: ${r.message}` : `${p.name} is in no set now (it's still in your Armory).`;
  });
  async function renameSet(set) {
    if (busy) return;
    const name = await Sets.askName(`Rename ${set.name}`, set.name, "Rename");
    if (name && name !== set.name) await act("Renaming…", async () => (await post(ACCT + "/armory/sets/rename", { id: set.id, name })).message);
  }
  const deleteSet = (set, n) => confirm(`Delete the set ${set.name}? ${n ? `Its ${n === 1 ? "picture stays" : `${n} pictures stay`} in your Armory, worn or not as now.` : ""}`.trim())
    && act(`Deleting ${set.name}…`, async () => (await post(ACCT + "/armory/sets/delete", { id: set.id })).message);

  /** Puts every picture of the set on (every ship for weapons and items; ships on the ship you pick), after asking. */
  async function wearSet(set, list) {
    if (busy) return;
    const itemName = (id) => armory.items.find((i) => i.id === id)?.name ?? "one of yours";
    const go = await Sets.confirm({
      title: `Wear set: ${set.name}`, list, ok: "Wear set",
      replacedNote: "What it replaces stays in your Armory.",
      env: {
        label: (k) => kindOf(k)?.label ?? k,
        usable: (k) => (kindOf(k) ? true : "the Armory doesn't keep this any more"),
        wornItem: (k) => { const id = armory.slots?.[k]?.[0] || 0; return id ? { id, name: itemName(id) } : null; },
        wornPatches: (k) => Icons?.wornPatches(armory, k) ?? [],
        wornShip: (n) => { const id = yard?.slots?.[n - 1] || 0; return id ? { id, name: yard.ships.find((s) => s.id === id)?.name ?? "one of yours" } : null; },
      },
    });
    if (!go) return;
    await act(`Wearing ${set.name}…`, async () => {
      for (const s of go.steps) {
        if (s.member.what === "ship") await post(ACCT + "/shipyard/slot", { slot: s.slot, id: s.member.id });
        else await post(ACCT + "/armory/slot", { kind: s.kind, ship: 0, id: s.member.id });
      }
      return `You wear ${set.name} now: ${go.steps.map((s) => `${s.member.name} ${s.over ? s.where.toLowerCase() : `as ${s.member.what === "ship" ? `the ${s.where}` : s.where.toLowerCase()}`}`).join(", ")} (in the game while Use my own is on).`;
    });
  }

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
  // The prompt starts empty for each new picture; Up brings back earlier prompts (Kit.promptBox).
  const prompts = Kit.promptBox($("prompt"));
  let lookOf = () => ({}); // how the prompt is used (Start clean or the game's look), for sheets that offer it
  let guideOf = async () => ({}); // the picture to restyle and the palette (Kit.guideChoice)
  // Who draws a prompt: "prompt" (PixelLab) or "tripo" (a 3D model, drawn by the ship service; ships only).
  let engine = "prompt";
  let retryTripo = null; // after a Tripo failure that asking again may fix: that (free) ask
  function openPrompt(what, eng = "prompt") {
    pending = null; engine = eng; retryTripo = null;
    if (engine === "tripo") {
      // A 3D model is drawn from the words alone: no restyle, look or palette.
      for (const box of [$("guidebox"), $("lookbox")]) { box.replaceChildren(); box.hidden = true; }
      guideOf = async () => ({}); lookOf = () => ({});
    } else {
      // Make: anything, a new one, or Restyle (which opens the picture picker); Palette below
      guideOf = Kit.guideChoice($("guidebox"), kind);
      lookOf = Kit.lookChoice($("lookbox"), kind, guideOf);
    }
    $("reviewtitle").textContent = `New ${what}: describe it`;
    $("promptlabel").textContent = `Describe your ${what}`;
    $("drawbtn").textContent = "Draw it";
    prompts.clear();
    $("promptform").hidden = false; $("review").hidden = true; $("keep").hidden = true; $("publish").hidden = true; $("fly").hidden = true; $("again").hidden = true;
    $("discard").textContent = "Cancel"; genNote("");
    if (!$("gendlg").open) $("gendlg").showModal();
    $("prompt").focus();
  }
  /** The picture as the site shows it (a grid of types, or one picture playing); a tileset as it is. */
  async function paintReview(bytes, kind, label) {
    const img = Kit.keyBlack(await createImageBitmap(new Blob([bytes])));
    Kit.preview($("reviewart"), img, kind, label, kind === "tileset");
  }
  /** The new-picture window showing the picture, to keep or not; null closes it. */
  async function showReview(next) {
    pending = next; retryTripo = null;
    if (!next) { if ($("gendlg").open) $("gendlg").close(); return; }
    // A prompted picture keeps its prompt in view, to change and draw again.
    const prompted = next.source === "generated";
    $("promptform").hidden = !prompted; $("review").hidden = false; $("keep").hidden = false; $("publish").hidden = next.kind === "tileset";
    $("fly").hidden = !Kit.flies(next.kind);
    if (prompted) { $("prompt").value = next.prompt; $("promptlabel").textContent = "Change the description to draw it again"; $("drawbtn").textContent = engine === "tripo" ? "Draw again (paid)" : "Draw again"; }
    $("discard").textContent = "Discard"; genNote(next.note || "");
    if (!$("gendlg").open) $("gendlg").showModal();
    await paintReview(next.bytes, next.kind, next.name);
    $("reviewname").value = next.name;
    $("reviewtitle").textContent = next.title;
    next.turned = Kit.turnChoice($("turnbox"), next.source === "uploaded" ? "" : next.kind, next.bytes, ACCT + "/armory/turn", HDR, (how) => void turnTo(next, how));
    $("frontbox").dataset.open = ""; // a new draft starts with Realign front closed
    showFront(next);
    $("again").hidden = !next.again;
    // A prompt's other takes come from the same drawing run (most are drawn already); Random makes a new one.
    $("again").textContent = engine === "tripo" && prompted ? "Another model (paid)" : prompted ? "Another take" : "Try again";
    $("again").title = engine === "tripo" && prompted ? "A new 3D model of the same description: each one is paid for"
      : prompted ? "Another version of the same description" : "";
    $("keep").focus();
  }

  /** The answer to a POST, even a refusal: { ok, body } (Tripo's refusals carry a token to ask again with). */
  async function postAnswer(url, data, signal) {
    const r = await fetch(url, { method: "POST", credentials: "same-origin", headers: HDR, body: JSON.stringify(data), signal });
    return { ok: r.ok, body: await r.json().catch(() => ({})) };
  }

  /**
   * A Tripo (3D) ship: a new model for `prompt` (paid), or with `job` the one already asked for (free).
   * While it's being made the zone answers "pending" and it's asked again for you.
   */
  async function generateTripo(prompt, job = null) {
    if (busy) return;
    busy = true; say(""); retryTripo = null; $("again").hidden = true;
    const pop = Kit.busy("Making your 3D ship…", "usually 2–4 min");
    try {
      for (;;) {
        const res = await postAnswer(ACCT + "/shipyard/generate", job ? { mode: "tripo", batch: job } : { mode: "tripo", prompt }, pop.signal);
        const next = Kit.tripoNext(res.ok, res.body);
        if (next.wait) { job = next.wait; continue; }
        if (next.error) {
          genNote(next.error, false);
          if (next.retry) {
            const token = next.retry;
            retryTripo = () => generateTripo(prompt, token);
            $("again").hidden = false; $("again").textContent = "Try again (free)"; $("again").title = "The same model again: nothing new is paid for";
          }
          if (!$("gendlg").open) say(next.error, false);
          return;
        }
        await showReview({ bytes: fromB64(next.sheet), kind: "ship", title: "New 3D ship", source: "generated", prompt,
          name: "New 3D ship", again: () => { kind = "ship"; engine = "tripo"; return generateTripo(prompt); } });
        say("");
        return;
      }
    } catch (e) {
      const text = Kit.aborted(e) ? "Cancelled." : e.message;
      if ($("gendlg").open) genNote(text, Kit.aborted(e)); else say(text, Kit.aborted(e));
    } finally { pop.done(); busy = false; }
  }

  async function generate(mode, prompt = "", batch = null) {
    if (busy) return;
    const ships = kind === "ship", what = ships ? "ship" : kindOf(kind)?.label.toLowerCase() ?? kind;
    let guide = {};
    if (mode === "prompt" && !batch) {
      try { guide = await guideOf(); } catch (e) { genNote(e.message, false); return; }
    }
    busy = true; say("");
    const pop = Kit.busy(mode === "prompt" ? `Drawing your ${what}…` : `Making ${what}…`, mode === "prompt" ? "usually 20–60 s" : ships ? "a fresh batch takes a few minutes" : "");
    try {
      const req = ships ? { mode, prompt: prompt || undefined, batch: batch || undefined, ...(mode === "prompt" ? lookOf() : {}), ...guide }
        : { kind, mode, prompt: prompt || undefined, batch: batch || undefined, ...(mode === "prompt" ? lookOf() : {}), ...guide };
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

  /** Add to Armory; with `publish`, also shares that copy on the Foundry (Kit.publishKept). */
  async function keep(publish = false) {
    if (!pending || busy) return;
    const p = pending, name = $("reviewname").value.trim();
    await act(publish ? "Publishing it…" : "Keeping it…", async () => {
      if (p.kind === "tileset") {
        const r = await fetch(`${ARENA}/tilesets/save?name=${encodeURIComponent(name || "tileset")}`, { method: "POST", credentials: "same-origin", headers: HDR, body: JSON.stringify({ bmp: b64(p.bytes), roles: null }) });
        const body = await r.json().catch(() => ({}));
        if (!r.ok || body.ok === false) throw new Error(body.message || "Couldn't keep that tileset.");
        showReview(null); return `${name || "It"} is in your tilesets.`;
      }
      const data = { name, source: p.source, sheet: b64(p.bytes) };
      if (p.prompt) data.prompt = p.prompt;
      const kept = p.kind === "ship" ? await post(ACCT + "/shipyard/add", data) : await post(ACCT + "/armory/add", { ...data, kind: p.kind });
      showReview(null);
      if (!publish) return `${name || "It"} is in your Armory.`;
      try {
        await Kit.publishKept(p.kind === "ship" ? "shipyard" : "armory", kept.id, p.kind, name);
        return `${name || "It"} is in your Armory and on the Foundry.`;
      } catch (e) { return `${name || "It"} is in your Armory, but it wasn't published: ${e.message}`; }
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
    prompts.remember(text);
    if (engine === "tripo") void generateTripo(text);
    else void generate("prompt", text);
  });
  /** The review's picture turned another way (the Turn toggles). */
  /**
   * A new ship's front: click the frame that points up (Kit.frontChoice). The Shine toggles then start
   * again from the turned ship.
   */
  function showFront(p) {
    if (p.kind !== "ship") { $("frontbox").hidden = true; $("frontbox").replaceChildren(); return; }
    void Kit.frontChoice($("frontbox"), p.bytes, async (bytes) => {
      if (pending !== p) return;
      p.bytes = bytes;
      await paintReview(p.bytes, p.kind, p.name);
      p.turned = Kit.turnChoice($("turnbox"), p.source === "uploaded" ? "" : p.kind, p.bytes, ACCT + "/armory/turn", HDR, (how) => void turnTo(p, how));
    });
  }
  async function turnTo(p, how) {
    if (!p?.turned || pending !== p) return;
    p.turned.busy(true); $("keep").disabled = $("publish").disabled = true;
    try { p.bytes = await p.turned(how); if (pending === p) { await paintReview(p.bytes, p.kind, p.name); showFront(p); genNote(""); } }
    catch (e) { if (pending === p) genNote(e.message, false); }
    finally { p.turned.busy(false); $("keep").disabled = $("publish").disabled = false; }
  }
  $("keep").addEventListener("click", () => void keep());
  $("publish").addEventListener("click", () => void keep(true));
  // Watch it fly: the draft itself, from its bytes as they are now (after a turn or a new front)
  $("fly").addEventListener("click", async () => {
    const p = pending;
    if (!p?.bytes) return;
    try { await Kit.watch({ title: $("reviewname").value.trim() || p.name, kind: p.kind, sheet: Kit.keyBlack(await createImageBitmap(new Blob([p.bytes]))), boomUrl }); }
    catch { genNote("That picture can't be flown.", false); }
  });
  $("again").addEventListener("click", () => { const a = retryTripo ?? pending?.again; retryTripo = null; void a?.(); });
  $("discard").addEventListener("click", () => { const had = !!pending; void showReview(null); if (had) say("Discarded. Nothing was kept."); });
  $("gendlg").addEventListener("close", () => { pending = null; });
  // A drawn or edited picture not yet kept: closing the window (Esc, Cancel, leaving the page) asks first.
  Kit.guardDraft($("gendlg"), { dirty: () => !!(pending?.bytes && pending.source !== "uploaded"), save: () => keep() });

  (async () => {
    const want = location.hash.slice(1).toLowerCase();
    const s = SECTIONS.find((x) => x.key.toLowerCase() === want);
    if (s) section = s.key;
    if (await load()) render();
  })();
})();
