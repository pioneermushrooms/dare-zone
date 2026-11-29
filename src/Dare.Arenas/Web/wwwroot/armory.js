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
    g.drawImage(a.img, (f % a.cols) * a.fw, Math.floor(f / a.cols) * a.fh, a.fw, a.fh, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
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

  // ---- the page --------------------------------------------------------------------------------
  function renderNav() {
    $("sections").replaceChildren(...SECTIONS.filter((s) => s.key === "ships" || s.key === "tilesets" || kindsIn(s.key).length).map((s) => {
      const b = el("button", { type: "button", "aria-pressed": String(s.key === section) }, el("span", { text: s.label }), el("i", { text: String(countOf(s.key)) }));
      b.addEventListener("click", () => { if (busy) return; section = s.key; location.hash = s.key.toLowerCase(); say(""); showReview(null); render(); });
      return b;
    }));
  }

  function renderBar() {
    const s = SECTIONS.find((x) => x.key === section);
    $("title").textContent = s.label;
    const ships = section === "ships", tiles = section === "tilesets";
    const kinds = ships || tiles ? [] : kindsIn(section);
    if (kinds.length && !kinds.some((k) => k.name === kind)) kind = kinds[0].name;
    $("kindbox").hidden = kinds.length < 2;
    $("kind").replaceChildren(...kinds.map((k) => el("option", { value: k.name, text: k.label })));
    if (kinds.length) $("kind").value = kind;
    const k = kindOf(kind);
    const gen = ships ? ["random", "prompt"] : tiles ? [] : k?.generate ?? [];
    $("random").hidden = !gen.includes("random");
    $("promptbtn").hidden = !gen.includes("prompt");
    $("tilelink").hidden = !tiles;
    $("file").accept = tiles ? ".bmp,.bm2,image/bmp" : ".png,.bmp,.bm2,image/png,image/bmp";
    $("hint").textContent = ships ? "40 headings in 10 columns and 4 rows; frame 0 points up. Pick which ship each one flies as."
      : tiles ? `${sets?.tilesets.length ?? 0} of ${sets?.max ?? 0}. Put one in a map from the map editor's Tile art menu, or open it in the Tile Editor.`
      : (k ? `${k.label}: ${k.hint}` : "") + (armory ? `  ${armory.items.length} of ${armory.max} kept.` : "");
  }

  function tile(art, name, badges, buttons) {
    return el("li", { class: "armtile" }, art, el("span", { class: "name", text: name, title: name }),
      badges.length ? el("span", { class: "worn", text: badges.join(" · ") }) : null, el("div", { class: "tacts" }, ...buttons));
  }
  function iconBtn(label, glyph, onClick, extra = "") {
    const b = el("button", { type: "button", class: ("icon " + extra).trim(), title: label, "aria-label": label, text: glyph });
    b.addEventListener("click", onClick);
    return b;
  }
  const dl = (url, stem) => iconBtn(`Download ${stem}`, "⤓", () => void download(url, stem));

  function renderGrid() {
    const grid = $("grid");
    let tiles = [];
    if (section === "ships") {
      tiles = (yard?.ships ?? []).map((s) => {
        const c = el("canvas", { width: "96", height: "96", "aria-hidden": "true" });
        void animate(c, `${ACCT}/shipyard/sheet?id=${s.id}`, "ship");
        const on = (yard.slots ?? []).map((id, i) => (id === s.id ? SHIPS[i] : "")).filter(Boolean);
        const fly = el("select", { "aria-label": `Fly ${s.name} as` },
          el("option", { value: "", text: "Fly as…" }), ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })));
        fly.addEventListener("change", () => { const n = Number(fly.value); fly.value = ""; if (n) void wearShip(s, n); });
        return tile(c, s.name, on.map((n) => `as ${n}`), [fly, dl(`${ACCT}/shipyard/sheet?id=${s.id}`, s.name), iconBtn(`Remove ${s.name}`, "✕", () => void removeShip(s), "danger")]);
      });
    } else if (section === "tilesets") {
      tiles = (sets?.tilesets ?? []).map((t) => {
        const img = el("img", { src: `${ARENA}/tilesets/file?id=${t.id}`, alt: "", loading: "lazy", class: "tileimg" });
        return tile(img, t.name, [], [dl(`${ARENA}/tilesets/file?id=${t.id}`, t.name), iconBtn(`Remove ${t.name}`, "✕", () => void removeTileset(t), "danger")]);
      });
    } else {
      const names = new Set(kindsIn(section).map((k) => k.name));
      tiles = (armory?.items ?? []).filter((i) => names.has(i.kind)).map((it) => {
        const k = kindOf(it.kind);
        const c = el("canvas", { width: "96", height: "96", "aria-hidden": "true" });
        void animate(c, `${ACCT}/armory/sheet?id=${it.id}`, it.kind);
        const row = armory.slots?.[it.kind] ?? [];
        const badges = [];
        if (row[0] === it.id) badges.push(it.kind === "banner" ? "your banner" : "worn");
        const ships = row.map((id, s) => (s && id === it.id ? SHIPS[s - 1] : "")).filter(Boolean);
        if (ships.length) badges.push(`on ${ships.join(", ")}`);
        const wearing = row[0] === it.id;
        const wear = el("button", { type: "button", class: "small" + (wearing ? " ghost" : ""), text: wearing ? "Take off" : "Wear" });
        wear.addEventListener("click", () => void wearItem(it, wearing ? 0 : it.id));
        return tile(c, it.name, [k?.label ?? it.kind, ...badges], [wear, dl(`${ACCT}/armory/sheet?id=${it.id}`, it.name), iconBtn(`Remove ${it.name}`, "✕", () => void removeItem(it), "danger")]);
      });
    }
    const empty = section === "ships" ? "Ships you make or keep land here."
      : section === "tilesets" ? "Tilesets you draw, upload or keep from the Foundry land here." : "Pictures you make or keep land here.";
    grid.replaceChildren(...(tiles.length ? tiles : [el("li", { class: "empty", text: empty })]));
  }

  function render() { renderNav(); renderBar(); renderGrid(); }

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
    $("again").hidden = !next.again;
    $("keep").focus();
  }

  async function generate(mode, prompt = "", batch = null) {
    if (busy) return;
    const ships = section === "ships", k = kindOf(kind), what = ships ? "ship" : k?.label.toLowerCase() ?? kind;
    busy = true; say(mode === "prompt" ? `Painting your ${what}… usually 20–60 s.` : `Making a ${what}…`);
    try {
      const req = ships ? { mode, prompt: prompt || undefined, batch: batch || undefined } : { kind, mode, prompt: prompt || undefined, batch: batch || undefined };
      const body = await post(ACCT + (ships ? "/shipyard/generate" : "/armory/generate"), req);
      const forKind = kind;
      await showReview({ bytes: fromB64(body.sheet), source: mode === "prompt" ? "generated" : "random", prompt, name: prompt ? prompt.slice(0, 40) : `${mode === "random" ? "Random" : "New"} ${what}`,
        again: () => { kind = forKind; return generate(mode, prompt, body.batch || null); } });
      say("Keep it, try again, or discard it.");
    } catch (e) { say(e.message, false); }
    finally { busy = false; }
  }

  async function keep() {
    if (!pending || busy) return;
    const p = pending, name = $("reviewname").value.trim();
    await act("Keeping it…", async () => {
      if (section === "tilesets") {
        const r = await fetch(`${ARENA}/tilesets/save?name=${encodeURIComponent(name || "tileset")}`, { method: "POST", credentials: "same-origin", headers: HDR, body: JSON.stringify({ bmp: b64(p.bytes), roles: null }) });
        const body = await r.json().catch(() => ({}));
        if (!r.ok || body.ok === false) throw new Error(body.message || "Couldn't keep that tileset.");
        showReview(null); return `${name || "It"} is in your tilesets.`;
      }
      const sheet = b64(p.bytes), data = { name, source: p.source, sheet };
      if (p.prompt) data.prompt = p.prompt;
      if (section === "ships") await post(ACCT + "/shipyard/add", data);
      else await post(ACCT + "/armory/add", { ...data, kind });
      showReview(null);
      return `${name || "It"} is in your Armory.`;
    });
  }

  // ---- wiring ----------------------------------------------------------------------------------
  $("kind").addEventListener("change", () => { kind = $("kind").value; showReview(null); renderBar(); });
  $("upload").addEventListener("click", () => $("file").click());
  $("file").addEventListener("change", async () => {
    const f = $("file").files[0]; $("file").value = "";
    if (!f) return;
    const bytes = new Uint8Array(await f.arrayBuffer());
    try { await showReview({ bytes, source: "uploaded", prompt: "", name: f.name.replace(/\.[^.]+$/, "").slice(0, 40), again: null }); say("Check it, then keep it. It must keep the game's size and frame layout."); }
    catch { say("That file isn't a picture the browser can read.", false); }
  });
  $("random").addEventListener("click", () => void generate("random"));
  $("promptbtn").addEventListener("click", () => { $("promptform").hidden = false; $("prompt").focus(); });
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
