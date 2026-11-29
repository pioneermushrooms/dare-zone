// The pilot's Armory page (/account/armory): everything they made or kept to fly with, by section.
//   Ships: the shipyard API (/account/api/shipyard), worn per ship.
//   Weapons, Items, Effects, Map, Screen, Banners: /account/api/armory, worn on every ship (per-ship
//   weapons are set in the game's overlay).
//   Tilesets: the Tile Editor's library (/arena/api/tilesets), put into maps from the map editor.
// Upload or generate (Random, From a description) shows the picture first; Keep it adds it here.
// Text goes in with textContent only.
"use strict";
(() => {
  const ACCT = "/account/api", ARENA = "/arena/api";
  const HDR = { "Content-Type": "application/json", "X-Requested-With": "dare-arena" };
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
  const SECTIONS = [
    { key: "ships", label: "Ships" }, { key: "Weapons", label: "Weapons" }, { key: "Items", label: "Items" },
    { key: "Effects", label: "Effects" }, { key: "Map", label: "Map art" }, { key: "Screen", label: "Screen" },
    { key: "Banners", label: "Banners" }, { key: "tilesets", label: "Tilesets" },
  ];
  // Frame cells and what plays (a row's frames, or every frame), as the game cuts each sheet.
  const CELLS = {
    bullets: [5, 5, 4], bombs: [16, 16, 10], mines: [16, 16, 10], shrapnel: [8, 8, 10], repel: [96, 96, 0], rocket: [24, 24, 0],
    banner: [12, 8, 1], prizes: [16, 16, 10], powerb: [16, 16, 10], flag: [16, 16, 10], goal: [16, 16, 9],
    explode0: [16, 16, 0], explode1: [48, 48, 0], explode2: [80, 80, 0], empburst: [80, 80, 0], warp: [48, 48, 0],
    warppnt: [16, 16, 10], exhaust: [16, 16, 19], shield: [16, 16, 10], super: [16, 16, 10],
    over1: [16, 16, 0], over2: [32, 32, 0], over3: [16, 16, 0], over4: [96, 96, 0], over5: [80, 80, 0],
    wall: [16, 16, 10], gradient: [14, 8, 1],
  };

  // A sheet's rows by what they are in the game (as the client cuts them): [row, tag] per chip, grouped.
  const lv = (from, n) => Array.from({ length: n }, (_, i) => [from + i, String(i + 1)]);
  const TYPES = {
    bullets: [["Levels", lv(0, 4)], ["Bouncing", lv(5, 4)], ["Burst", [[4, "item"], [9, "going off"]]]],
    bombs: [["Levels", lv(0, 4)], ["EMP", lv(4, 4)], ["Bouncing", lv(8, 4)], ["Thor", [[12, ""]]]],
    mines: [["Levels", lv(0, 4)], ["EMP", lv(4, 4)]],
    shrapnel: [["Levels", lv(0, 3)], ["Bouncing", lv(3, 3)]],
    powerb: [["Ball", [[0, "normal"], [1, "phased"]]]],
    flag: [["Flag", [[0, "theirs"], [1, "yours"]]]],
    goal: [["Goal", [[0, "theirs"], [1, "yours"]]]],
  };
  const FLIES = new Set(["bullets", "bombs"]);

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
  let pending = null; // { bytes, source, prompt, again, kind }
  let busy = false;

  async function get(url) {
    const r = await fetch(url, { credentials: "same-origin", cache: "no-store" });
    if (r.status === 401) throw Object.assign(new Error("Sign in first."), { status: 401 });
    const body = await r.json().catch(() => ({}));
    if (!r.ok || body.ok === false) throw new Error(body.message || "That didn't work.");
    return body;
  }
  async function post(url, data) {
    const r = await fetch(url, { method: "POST", credentials: "same-origin", headers: HDR, body: JSON.stringify(data) });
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

  // ---- animated thumbnails ------------------------------------------------------------------
  const anims = new Map(); // canvas -> { img, fw, fh, cols, first, n }
  let tick = 0;
  const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
  function keyBlack(img) {
    const c = el("canvas", { width: String(img.width), height: String(img.height) });
    const g = c.getContext("2d"); g.drawImage(img, 0, 0);
    const d = g.getImageData(0, 0, c.width, c.height), p = d.data;
    for (let i = 0; i < p.length; i += 4) if (!p[i] && !p[i + 1] && !p[i + 2]) p[i + 3] = 0;
    g.putImageData(d, 0, 0);
    return c;
  }
  function layout(name, img) {
    if (name === "ship") return { fw: img.width / 10, fh: img.height / 4, cols: 10, n: 40 };
    const [w, h, row] = CELLS[name] ?? [img.width, img.height, 1];
    const cols = Math.max(1, Math.floor(img.width / w)), rows = Math.max(1, Math.floor(img.height / h));
    return { fw: w, fh: h, cols, n: row ? Math.min(row, cols) : cols * rows };
  }
  function draw(c, a) {
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.clearRect(0, 0, c.width, c.height);
    const f = tick % a.n;
    let s = Math.min(c.width / a.fw, c.height / a.fh) * (a.fw <= 8 ? 0.6 : 0.9);
    if (s >= 1) s = Math.floor(s);
    const w = Math.round(a.fw * s), h = Math.round(a.fh * s);
    g.drawImage(a.img, (f % a.cols) * a.fw, (a.sy ?? 0) + Math.floor(f / a.cols) * a.fh, a.fw, a.fh, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  async function animate(c, url, name) {
    try {
      const r = await fetch(url, { credentials: "same-origin" });
      if (!r.ok) return;
      const img = keyBlack(await createImageBitmap(await r.blob()));
      const a = { img, ...layout(name, img) };
      anims.set(c, a); draw(c, a);
    } catch { /* left blank */ }
  }
  /** A many-row sheet as chips: each row the game draws, animated, grouped by what the rows are. */
  async function animateRows(box, url, name) {
    try {
      const r = await fetch(url, { credentials: "same-origin" });
      if (!r.ok) return;
      const img = keyBlack(await createImageBitmap(await r.blob()));
      const [w, h] = CELLS[name];
      const cols = Math.max(1, Math.floor(img.width / w));
      for (const [label, chips] of TYPES[name]) {
        const line = el("div", { class: "chips" });
        for (const [row, tag] of chips) {
          const c = el("canvas", { width: "48", height: "48", role: "img", "aria-label": `${label}${tag ? " " + tag : ""}` });
          const a = { img, fw: w, fh: h, cols, n: cols, sy: row * h };
          anims.set(c, a); draw(c, a);
          line.append(el("span", { class: "chip" }, c, tag ? el("span", { text: tag }) : null));
        }
        box.append(el("div", { class: "trow" }, el("span", { class: "lab", text: label }), line));
      }
    } catch { /* left blank */ }
  }

  if (!still) setInterval(() => { tick++; for (const [c, a] of anims) if (c.isConnected) draw(c, a); else anims.delete(c); }, 80);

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

  function tile(art, name, badges, buttons) {
    return el("li", { class: "armtile" }, el("div", { class: "art" }, art), el("span", { class: "name", text: name, title: name }),
      el("span", { class: "worn", text: badges.join(" · ") }), el("div", { class: "tacts" }, ...buttons));
  }
  function iconBtn(label, glyph, onClick, extra = "") {
    const b = el("button", { type: "button", class: ("icon " + extra).trim(), title: label, "aria-label": label, text: glyph });
    b.addEventListener("click", onClick);
    return b;
  }
  const dl = (url, stem) => iconBtn(`Download ${stem}`, "⤓", () => void download(url, stem));

  // ---- the page: a group per kind (its heading, Upload and Generate), the game's own first ----
  const sectionLabel = (key) => SECTIONS.find((x) => x.key === key)?.label ?? key;
  function renderNav() {
    $("sections").replaceChildren(...SECTIONS.filter((s) => s.key === "ships" || s.key === "tilesets" || kindsIn(s.key).length).map((s) => {
      const b = el("button", { type: "button", "aria-pressed": String(s.key === section) }, el("span", { text: s.label }), el("i", { text: String(countOf(s.key)) }));
      b.addEventListener("click", () => { if (busy) return; section = s.key; location.hash = s.key.toLowerCase(); say(""); showReview(null); $("promptform").hidden = true; render(); });
      return b;
    }));
    $("capacity").textContent = armory ? `${armory.items.length + (yard?.ships.length ?? 0)} kept · up to ${armory.max} pictures and ${yard?.max ?? 24} ships` : "";
  }

  /** What Generate offers for a kind: Random and Prompt where the generator can. */
  function genItems(k) {
    const g = k === "ship" ? ["random", "prompt"] : kindOf(k)?.generate ?? [];
    return [
      ...(g.includes("random") ? [{ value: "random", text: "Random", title: "Made for you" }] : []),
      ...(g.includes("prompt") ? [{ value: "prompt", text: "Prompt", title: "Describe it and it's painted for you" }] : []),
    ];
  }

  /** A kind's heading row: its name, a short line on its layout, Upload and Generate. */
  function groupHead(k, label, note) {
    const up = el("button", { type: "button", class: "small", text: "Upload…" });
    up.addEventListener("click", () => { kind = k; $("file").accept = k === "tileset" ? ".bmp,.bm2,image/bmp" : ".png,.bmp,.bm2,image/png,image/bmp"; $("file").click(); });
    const acts = el("div", { class: "armacts" }, up);
    const items = k === "tileset" ? [] : genItems(k);
    if (items.length) {
      const gen = el("button", { type: "button", class: "small", text: "Generate" });
      window.Dropdown?.menu(gen, items, (mode) => {
        kind = k;
        if (mode === "random") void generate("random");
        else { $("promptlabel").textContent = `Describe your ${k === "ship" ? "ship" : label.toLowerCase()}`; $("promptform").hidden = false; $("prompt").focus(); }
      });
      acts.append(gen);
    }
    if (k === "tileset") acts.append(el("a", { class: "small linkbtn", href: "/arena/me#tiles", text: "Draw one" }));
    return el("div", { class: "grouphead" }, el("div", { class: "gtitle" }, el("h3", { text: label }), note ? el("span", { class: "dim small", text: note }) : null), acts);
  }

  /** A short line on a kind's layout: the first sentence of its hint, without the label. */
  const shortHint = (k) => (k?.hint ?? "").split(/(?<=\.)\s/)[0];

  function shipTile(s) {
    const c = el("canvas", { width: "96", height: "96", "aria-hidden": "true" });
    void animate(c, `${ACCT}/shipyard/sheet?id=${s.id}`, "ship");
    const on = (yard.slots ?? []).map((id, i) => (id === s.id ? SHIPS[i] : "")).filter(Boolean);
    const fly = el("select", { "aria-label": `Fly ${s.name} as`, "data-dd": "" },
      el("option", { value: "", text: "Fly as…" }), ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })));
    fly.addEventListener("change", () => { const n = Number(fly.value); if (n) void wearShip(s, n); });
    const t = tile(c, s.name, on.length ? [`flies as ${on.join(", ")}`] : [], [fly, dl(`${ACCT}/shipyard/sheet?id=${s.id}`, s.name), iconBtn(`Remove ${s.name}`, "✕", () => void removeShip(s), "danger")]);
    queueMicrotask(() => window.Dropdown?.enhance(fly));
    return t;
  }

  function itemTile(it) {
    const url = `${ACCT}/armory/sheet?id=${it.id}`;
    const art = artFor(url, it.kind);
    const row = armory.slots?.[it.kind] ?? [];
    const badges = [];
    if (row[0] === it.id) badges.push(it.kind === "banner" ? "your banner" : "worn");
    const ships = row.map((id, s) => (s && id === it.id ? SHIPS[s - 1] : "")).filter(Boolean);
    if (ships.length) badges.push(`on ${ships.join(", ")}`);
    const wearing = row[0] === it.id;
    const wear = el("button", { type: "button", class: "small" + (wearing ? " ghost" : ""), text: wearing ? "Take off" : "Wear" });
    wear.addEventListener("click", () => void wearItem(it, wearing ? 0 : it.id));
    const buttons = [wear];
    if (FLIES.has(it.kind)) buttons.push(flyBtn(() => openFlight(it)));
    buttons.push(dl(url, it.name), iconBtn(`Remove ${it.name}`, "✕", () => void removeItem(it), "danger"));
    return tile(art, it.name, badges, buttons);
  }

  function stockTile(k) {
    const url = `${ACCT}/graphics/image?slot=${k.name}&stock=1`;
    const buttons = [];
    if (FLIES.has(k.name)) buttons.push(flyBtn(() => openFlight({ name: `The game's own ${k.label.toLowerCase()}`, kind: k.name, url })));
    buttons.push(dl(url, k.name));
    const t = tile(artFor(url, k.name), "The game's own", [], buttons);
    t.classList.add("stock");
    return t;
  }

  function artFor(url, name) {
    if (TYPES[name]) { const box = el("div", { class: "types" }); void animateRows(box, url, name); return box; }
    const c = el("canvas", { width: "96", height: "96", "aria-hidden": "true" }); void animate(c, url, name); return c;
  }
  function flyBtn(onClick) {
    const b = el("button", { type: "button", class: "small ghost", text: "Watch it fly" });
    b.addEventListener("click", () => void onClick());
    return b;
  }

  function group(k, label, note, tiles, wide = false) {
    const list = el("ul", { class: "armgrid" + (wide ? " wide" : "") }, ...tiles);
    return el("section", { class: "armgroup", "aria-label": label }, groupHead(k, label, note), list);
  }

  function render() {
    renderNav();
    const out = [];
    if (section === "ships") {
      const tiles = (yard?.ships ?? []).map(shipTile);
      out.push(group("ship", "Ships", "40 headings, 10 across and 4 down; frame 0 points up. Choose which ship each one flies as.",
        tiles.length ? tiles : [el("li", { class: "empty", text: "Ships you make or keep land here." })]));
    } else if (section === "tilesets") {
      const tiles = (sets?.tilesets ?? []).map((t) => {
        const img = el("img", { src: `${ARENA}/tilesets/file?id=${t.id}`, alt: "", loading: "lazy", class: "tileimg" });
        return tile(img, t.name, [], [dl(`${ARENA}/tilesets/file?id=${t.id}`, t.name), iconBtn(`Remove ${t.name}`, "✕", () => void removeTileset(t), "danger")]);
      });
      out.push(group("tileset", "Tilesets", `${sets?.tilesets.length ?? 0} of ${sets?.max ?? 0}. Put one in a map from the map editor's Tile art menu.`,
        tiles.length ? tiles : [el("li", { class: "empty", text: "Tilesets you draw, upload or keep from the Foundry land here." })], true));
    } else {
      for (const k of kindsIn(section)) {
        const mine = (armory?.items ?? []).filter((i) => i.kind === k.name).map(itemTile);
        const tiles = k.name === "banner" ? mine : [stockTile(k), ...mine];
        out.push(group(k.name, k.label, shortHint(k), tiles.length ? tiles : [el("li", { class: "empty", text: `${k.label}s you make or keep land here.` })], !!TYPES[k.name]));
      }
    }
    $("groups").replaceChildren(...out);
  }

  // ---- actions ---------------------------------------------------------------------------------
  async function act(text, fn) {
    if (busy) return;
    busy = true; say(text);
    try { const m = await fn(); say(m || "Done."); } catch (e) { say(e.message, false); }
    finally { busy = false; await load(); render(); }
  }
  const wearShip = (s, n) => act(`Flying ${s.name} as ${SHIPS[n - 1]}…`, async () => { await post(ACCT + "/shipyard/slot", { slot: n, id: s.id }); return `${s.name} flies as ${SHIPS[n - 1]} now.`; });
  const wearItem = (it, id) => act(id ? `Wearing ${it.name}…` : `Taking off ${it.name}…`, async () => {
    await post(ACCT + "/armory/slot", { kind: it.kind, ship: 0, id });
    return id ? `${it.name} is on. You see it in the game while Use my own is on.` : `${it.name} is off; the arena's shows.`;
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

  // ---- making new ones: Upload, Random, From a description; shown before it's kept --------------
  async function showReview(next) {
    pending = next;
    $("review").hidden = !next;
    if (!next) return;
    const img = await createImageBitmap(new Blob([next.bytes]));
    const c = $("reviewcanvas"), k = Math.max(1, Math.min(4, Math.floor(Math.min(640 / img.width, 360 / img.height)) || 1));
    c.width = img.width * k; c.height = img.height * k;
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.drawImage(keyBlack(img), 0, 0, c.width, c.height);
    $("reviewname").value = next.name;
    $("reviewtitle").textContent = next.title;
    $("again").hidden = !next.again;
    $("keep").focus();
  }

  async function generate(mode, prompt = "", batch = null) {
    if (busy) return;
    const ships = kind === "ship", k = kindOf(kind), what = ships ? "ship" : k?.label.toLowerCase() ?? kind;
    busy = true; say(mode === "prompt" ? `Painting your ${what}… usually 20–60 s.` : `Making a ${what}…`);
    try {
      const req = ships ? { mode, prompt: prompt || undefined, batch: batch || undefined } : { kind, mode, prompt: prompt || undefined, batch: batch || undefined };
      const body = await post(ACCT + (ships ? "/shipyard/generate" : "/armory/generate"), req);
      const forKind = kind;
      await showReview({ bytes: fromB64(body.sheet), kind: forKind, title: `New ${what}`, source: mode === "prompt" ? "generated" : "random", prompt, name: prompt ? prompt.slice(0, 40) : `Random ${what}`,
        again: () => { kind = forKind; return generate(mode, prompt, body.batch || null); } });
      say("");
    } catch (e) { say(e.message, false); }
    finally { busy = false; }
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
      const sheet = b64(p.bytes), data = { name, source: p.source, sheet };
      if (p.prompt) data.prompt = p.prompt;
      if (p.kind === "ship") await post(ACCT + "/shipyard/add", data);
      else await post(ACCT + "/armory/add", { ...data, kind: p.kind });
      showReview(null);
      return `${name || "It"} is in your Armory.`;
    });
  }

  // ---- Watch it fly: one shot at the game's own size and speed ----------------------------------
  // The client's timings (oss-client view.rs, sandbox.rs): bullets 4 frames every 0.15 s, bombs 10 a
  // second; a bullet goes off as explode0 (16 px, 0.4 s), a bomb or thor as explode2 (80 px, 1.25 s),
  // an EMP bomb as empburst (80 px, 0.5 s). Speeds are pixels per 10 seconds, as arena settings give them.
  // The explosions shown are the ones you wear, else the game's own.
  const BOOM = { explode0: [16, 16, 0.4], explode2: [80, 80, 1.25], empburst: [80, 80, 0.5] };
  let flight = null;
  function flightShots(name) {
    if (name === "bullets") return [
      ...[0, 1, 2, 3].map((l) => ({ label: `Level ${l + 1}`, first: l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `Bouncing level ${l + 1}`, first: 20 + l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" }))];
    return [
      ...[0, 1, 2, 3].map((l) => ({ label: `Level ${l + 1}`, first: l * 10, n: 10, dur: 1, w: 16, boom: "explode2" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `EMP level ${l + 1}`, first: 40 + l * 10, n: 10, dur: 1, w: 16, boom: "empburst" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `Bouncing level ${l + 1}`, first: 80 + l * 10, n: 10, dur: 1, w: 16, boom: "explode2" })),
      { label: "Thor", first: 120, n: 10, dur: 1, w: 16, boom: "explode2" }];
  }
  async function sheet(url) {
    const r = await fetch(url, { credentials: "same-origin" });
    if (!r.ok) throw new Error("Couldn't load a picture for the demo.");
    return keyBlack(await createImageBitmap(await r.blob()));
  }
  const boomUrl = (name) => { const id = armory?.slots?.[name]?.[0]; return id ? `${ACCT}/armory/sheet?id=${id}` : `${ACCT}/graphics/image?slot=${name}&stock=1`; };
  async function openFlight(it) {
    $("flytitle").textContent = `${it.name}: watch it fly`;
    $("flyshot").replaceChildren(...flightShots(it.kind).map((s, i) => el("option", { value: String(i), text: s.label })));
    $("flyspeed").value = "2000";
    flight = { kind: it.kind, sheet: null, booms: {}, shot: null, zoom: flight?.zoom ?? 1, raf: 0 };
    $("flymsg").textContent = "Loading…";
    $("flydlg").showModal();
    try {
      const run = flight;
      const [s, ...b] = await Promise.all([sheet(it.url ?? `${ACCT}/armory/sheet?id=${it.id}`), ...Object.keys(BOOM).map((n) => sheet(boomUrl(n)))]);
      if (flight !== run) return;
      run.sheet = s; Object.keys(BOOM).forEach((n, i) => { run.booms[n] = b[i]; });
      fire(); run.raf = requestAnimationFrame(flyFrame);
    } catch (e) { $("flymsg").textContent = e.message; }
  }
  function fire() {
    if (!flight?.sheet) return;
    const s = flightShots(flight.kind)[Number($("flyshot").value) || 0];
    const speed = Math.max(100, Math.min(20000, Number($("flyspeed").value) || 2000));
    flight.shot = { ...s, pxs: speed / 10, t0: performance.now(), boomAt: 0 };
    const [bw, , bdur] = BOOM[s.boom];
    $("flymsg").textContent = `${speed} is ${speed / 10} pixels a second (set it to your arena's ${flight.kind === "bullets" ? "BulletSpeed" : "BombSpeed"}). `
      + `The shot is ${s.w}×${s.w} pixels, ${s.n} frames every ${s.dur} s; its explosion is ${bw} pixels across and lasts ${bdur} s.`;
  }
  function flyFrame(now) {
    const run = flight;
    if (!run || !$("flydlg").open) return;
    const stage = $("flystage"), r = stage.getBoundingClientRect();
    const W = Math.max(1, Math.round(r.width / run.zoom)), H = Math.max(1, Math.round(r.height / run.zoom));
    if (stage.width !== W || stage.height !== H) { stage.width = W; stage.height = H; }
    const g = stage.getContext("2d"); g.imageSmoothingEnabled = false;
    g.fillStyle = "#000"; g.fillRect(0, 0, W, H);
    for (let i = 0; i < 90; i++) { g.fillStyle = i % 6 ? "#2b3850" : "#8193b3"; g.fillRect((i * 97) % W, (i * 53) % H, 1, 1); }
    const wall = W - 40;
    g.fillStyle = "#3a4558";
    for (let y = 0; y < H; y += 16) g.fillRect(wall, y + 1, 16, 14);
    const s = run.shot;
    if (s) {
      const t = (now - s.t0) / 1000, x = 12 + t * s.pxs, cy = H >> 1;
      if (x + s.w < wall) {
        const f = s.first + Math.floor((t / s.dur) * s.n) % s.n, cols = Math.round(run.sheet.width / s.w);
        g.drawImage(run.sheet, (f % cols) * s.w, Math.floor(f / cols) * s.w, s.w, s.w, Math.round(x), cy - (s.w >> 1), s.w, s.w);
      } else {
        s.boomAt ||= now;
        const [bw, bh, bdur] = BOOM[s.boom], img = run.booms[s.boom];
        const cols = Math.round(img.width / bw), n = cols * Math.round(img.height / bh), bt = (now - s.boomAt) / 1000;
        if (bt < bdur) { const f = Math.min(n - 1, Math.floor((bt / bdur) * n)); g.drawImage(img, (f % cols) * bw, Math.floor(f / cols) * bh, bw, bh, wall - (bw >> 1), cy - (bh >> 1), bw, bh); }
        else if (bt > bdur + 0.9) fire();
      }
    }
    run.raf = requestAnimationFrame(flyFrame);
  }
  $("flyshot").addEventListener("change", fire);
  $("flyspeed").addEventListener("change", fire);
  $("flyagain").addEventListener("click", fire);
  for (const [id, z] of [["flyz1", 1], ["flyz2", 2]]) $(id).addEventListener("click", () => {
    if (flight) flight.zoom = z;
    $("flyz1").setAttribute("aria-pressed", String(z === 1)); $("flyz2").setAttribute("aria-pressed", String(z === 2));
  });
  $("flyclose").addEventListener("click", () => $("flydlg").close());
  $("flydlg").addEventListener("close", () => { if (flight) cancelAnimationFrame(flight.raf); flight = null; });

  // ---- wiring ----------------------------------------------------------------------------------
    $("file").addEventListener("change", async () => {
    const f = $("file").files[0]; $("file").value = "";
    if (!f) return;
    const bytes = new Uint8Array(await f.arrayBuffer());
    const what = kind === "ship" ? "ship" : kind === "tileset" ? "tileset" : kindOf(kind)?.label.toLowerCase() ?? kind;
    try { await showReview({ bytes, kind, title: `Upload: ${what}`, source: "uploaded", prompt: "", name: f.name.replace(/\.[^.]+$/, "").slice(0, 40), again: null }); say(kind === "tileset" ? "" : "It must keep the game's size and frame layout."); }
    catch { say("That file isn't a picture the browser can read.", false); }
  });
  $("promptcancel").addEventListener("click", () => { $("promptform").hidden = true; });
  $("promptform").addEventListener("submit", (e) => {
    e.preventDefault();
    const text = $("prompt").value.trim();
    if (!text) { say("Describe what to draw.", false); return; }
    $("promptform").hidden = true;
    void generate("prompt", text);
  });
  $("keep").addEventListener("click", () => void keep());
  $("again").addEventListener("click", () => { const a = pending?.again; void showReview(null); void a?.(); });
  $("discard").addEventListener("click", () => { void showReview(null); say("Discarded. Nothing was kept."); });

  (async () => {
    const want = location.hash.slice(1).toLowerCase();
    const s = SECTIONS.find((x) => x.key.toLowerCase() === want);
    if (s) section = s.key;
    if (await load()) render();
  })();
})();
