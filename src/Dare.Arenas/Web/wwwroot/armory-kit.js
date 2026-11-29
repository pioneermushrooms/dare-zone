// What the Armory page (/account/armory) and the arena editor's Armory tab draw the same way, so the
// two stay alike: a picture's card (name on top, a badge beside it, the picture, its buttons), a
// many-row sheet as a grid of its types (levels across the top once, a row per kind of shot), and
// Watch it fly (bullets, bombs and the rocket at the game's own size and speed).
// Timings and frame cells are the game client's (oss-client view.rs, sandbox.rs).
// Text goes in with textContent only.
"use strict";

window.ArmoryKit = (() => {
  const el = (tag, props, ...kids) => {
    const e = document.createElement(tag);
    if (props) for (const [k, v] of Object.entries(props)) { if (k === "text") e.textContent = v; else if (k === "class") e.className = v; else e.setAttribute(k, v); }
    for (const k of kids) if (k != null) e.append(k);
    return e;
  };

  // A sheet's types: column headings, then [row label, sheet rows]. Rows the game never draws are left out.
  const TYPES = {
    bullets: { w: 5, h: 5, cols: ["1", "2", "3", "4"], rows: [["Regular", [0, 1, 2, 3]], ["Bouncing", [5, 6, 7, 8]]] },
    bombs: { w: 16, h: 16, cols: ["1", "2", "3", "4"], rows: [["Regular", [0, 1, 2, 3]], ["EMP", [4, 5, 6, 7]], ["Bouncing", [8, 9, 10, 11]], ["Thor", [12]]] },
    mines: { w: 16, h: 16, cols: ["1", "2", "3", "4"], rows: [["Regular", [0, 1, 2, 3]], ["EMP", [4, 5, 6, 7]]] },
    shrapnel: { w: 8, h: 8, cols: ["1", "2", "3"], rows: [["Regular", [0, 1, 2]], ["Bouncing", [3, 4, 5]]] },
    powerb: { w: 16, h: 16, cols: ["Normal", "Phased"], rows: [["", [0, 1]]], big: true },
    flag: { w: 16, h: 16, cols: ["Theirs", "Yours"], rows: [["", [0, 1]]], big: true },
    goal: { w: 16, h: 16, cols: ["Yours", "Theirs"], rows: [["", [0, 1]]], big: true },
    wall: { w: 16, h: 16, cols: ["Theirs", "Yours"], rows: [["", [0, 1]]], big: true },
  };
  // A single picture's frame cells and what it plays (a row's frames, or 0 for every frame).
  const CELLS = {
    bullets: [5, 5, 4], bombs: [16, 16, 10], mines: [16, 16, 10], shrapnel: [8, 8, 10], repel: [96, 96, 0], rocket: [24, 24, 0],
    banner: [12, 8, 1], prizes: [16, 16, 10], powerb: [16, 16, 10], flag: [16, 16, 10], goal: [16, 16, 9],
    explode0: [16, 16, 0], explode1: [48, 48, 0], explode2: [80, 80, 0], empburst: [80, 80, 0], warp: [48, 48, 0],
    warppnt: [16, 16, 10], exhaust: [16, 16, 19], shield: [16, 16, 10], super: [16, 16, 10],
    over1: [16, 16, 0], over2: [32, 32, 0], over3: [16, 16, 0], over4: [96, 96, 0], over5: [80, 80, 0],
    wall: [16, 16, 10], gradient: [14, 8, 1],
    // The HUD: the energy digits count 0 to 9; the rest show whole (a font, a set of icons, a palette).
    hlthbar: [232, 28, 1], engyfont: [16, 24, 0], icons: [234, 144, 1], icondoor: [132, 26, 1], tallfont: [384, 192, 1], colors: [128, 40, 1],
  };
  // How big a picture shows: whole game pixels, the same scale for pictures of the same size, so a
  // 16-pixel item is smaller than a 32-pixel asteroid, and nothing outgrows the box (112 px).
  const BOX = 112;
  // A sheet wider than the box (a font, the item icons) is shrunk to fit it instead.
  const scaleFor = (fw, fh) => (Math.max(fw, fh) > BOX ? BOX / Math.max(fw, fh) : Math.min(3, Math.floor(BOX / Math.max(fw, fh))));
  const hasTypes = (kind) => !!TYPES[kind];

  /** Pure black is see-through in SubSpace art. */
  function keyBlack(img) {
    const c = el("canvas", { width: String(img.width), height: String(img.height) });
    const g = c.getContext("2d"); g.drawImage(img, 0, 0);
    const d = g.getImageData(0, 0, c.width, c.height), p = d.data;
    for (let i = 0; i < p.length; i += 4) if (!p[i] && !p[i + 1] && !p[i + 2]) p[i + 3] = 0;
    g.putImageData(d, 0, 0);
    return c;
  }
  async function load(url) {
    const r = await fetch(url, { credentials: "same-origin" });
    if (!r.ok) throw new Error("Couldn't load a picture.");
    return keyBlack(await createImageBitmap(await r.blob()));
  }

  // ---- the type grid: every row animated on one timer ----
  const chips = new Map(); // canvas -> { img, w, h, sy, n }
  let tick = 0;
  const still = matchMedia("(prefers-reduced-motion: reduce)").matches;
  function drawChip(c, a) {
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.clearRect(0, 0, c.width, c.height);
    const s = Math.max(1, Math.floor(Math.min(c.width / a.w, c.height / a.h) * (a.w <= 8 ? 0.6 : 0.9)));
    const w = a.w * s, h = a.h * s, f = tick % a.n;
    g.drawImage(a.img, (f % a.cols) * a.w, a.sy + Math.floor(f / a.cols) * a.h, a.w, a.h, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  // Single pictures: drawn at their game scale (scaleFor), on a canvas of twice the CSS size.
  function drawSprite(c, a) {
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.clearRect(0, 0, c.width, c.height);
    const k = c.width / BOX, s = scaleFor(a.w, a.h) * k, w = a.w * s, h = a.h * s, f = tick % a.n;
    g.drawImage(a.img, (f % a.cols) * a.w, Math.floor(f / a.cols) * a.h, a.w, a.h, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  if (!still) setInterval(() => {
    tick++;
    for (const [c, a] of chips) if (c.isConnected) (a.sprite ? drawSprite : drawChip)(c, a); else chips.delete(c);
  }, 80);

  /** A single picture (`url`), animated as the game plays it, at its game scale. kind "ship": 40 headings. */
  function sprite(url, kind, label = "") {
    const c = el("canvas", { class: "aksprite", width: String(BOX * 2), height: String(BOX * 2), role: "img", "aria-label": label || kind });
    (async () => {
      try {
        const img = typeof url === "string" ? await load(url) : url;
        let a;
        if (kind === "ship") a = { w: img.width / 10, h: img.height / 4, cols: 10, n: 40 };
        else {
          const [w, h, row] = CELLS[kind] ?? [img.width, img.height, 1];
          const cols = Math.max(1, Math.floor(img.width / w)), rows = Math.max(1, Math.floor(img.height / h));
          a = { w, h, cols, n: row ? Math.min(row, cols) : cols * rows };
        }
        Object.assign(a, { img, sprite: true });
        chips.set(c, a); drawSprite(c, a);
      } catch { /* left blank */ }
    })();
    return c;
  }

  /** A many-row sheet (at `url`, or an image already loaded) as a grid of its types. */
  function types(source, kind, label = "") {
    const t = TYPES[kind];
    const grid = el("div", { class: "aktypes" + (t.big ? " big" : ""), role: "table", "aria-label": label ? `${label}: every type` : "Every type" });
    grid.style.gridTemplateColumns = `${t.rows.some(([r]) => r) ? "auto " : ""}repeat(${t.cols.length}, minmax(26px, max-content))`;
    const labelled = t.rows.some(([r]) => r);
    if (labelled) grid.append(el("span", { class: "akcorner" }));
    for (const c of t.cols) grid.append(el("span", { class: "akcol", text: c }));
    const cells = [];
    for (const [name, rows] of t.rows) {
      if (labelled) grid.append(el("span", { class: "akrow", text: name }));
      for (let i = 0; i < t.cols.length; i++) {
        if (i >= rows.length) { grid.append(el("span")); continue; }
        const c = el("canvas", { width: t.big ? "96" : "52", height: t.big ? "96" : "52", role: "img", "aria-label": `${name || t.cols[i]}${name ? " " + t.cols[i] : ""}` });
        cells.push([c, rows[i]]);
        grid.append(c);
      }
    }
    (async () => {
      try {
        const img = typeof source === "string" ? await load(source) : source;
        const n = Math.max(1, Math.floor(img.width / t.w));
        for (const [c, row] of cells) { const a = { img, w: t.w, h: t.h, sy: row * t.h, n, cols: n }; chips.set(c, a); drawChip(c, a); }
      } catch { /* left blank */ }
    })();
    return grid;
  }

  /** A picture's card: the name on top with an optional badge, the picture, then its buttons. */
  function card({ name, badge = "", badgeKind = "", art, buttons = [], tag = "li", cls = "" }) {
    const head = el("div", { class: "akhead" }, el("b", { class: "akname", text: name, title: name }),
      badge ? el("span", { class: "akbadge" + (badgeKind ? " " + badgeKind : ""), text: badge }) : null);
    return el(tag, { class: ("akcard " + cls).trim() }, head, el("div", { class: "akart" }, art), el("div", { class: "akacts" }, ...buttons));
  }

  /** A Download button drawn as an icon. */
  function downloadButton(label, onClick) {
    const b = el("button", { type: "button", class: "akicon", title: label, "aria-label": label });
    const ns = "http://www.w3.org/2000/svg", svg = document.createElementNS(ns, "svg"), path = document.createElementNS(ns, "path");
    svg.setAttribute("viewBox", "0 0 16 16"); svg.setAttribute("aria-hidden", "true");
    path.setAttribute("d", "M8 2v8M4.5 6.5 8 10l3.5-3.5M2.5 11.5v2h11v-2");
    for (const [k, v] of [["fill", "none"], ["stroke", "currentColor"], ["stroke-width", "1.6"], ["stroke-linecap", "round"], ["stroke-linejoin", "round"]]) path.setAttribute(k, v);
    svg.append(path); b.append(svg);
    b.addEventListener("click", onClick);
    return b;
  }

  // ---- Watch it fly ----
  // Bullets: 4 frames every 0.15 s, explode0 (16 px, 0.4 s). Bombs and thor: 10 frames a second,
  // explode2 (80 px, 1.25 s); EMP bombs go off as empburst (80 px, 0.5 s). The rocket: the ship
  // flies at the rocket's speed and leaves its trail, each puff playing the sheet once in 0.3 s.
  // Speeds are pixels per 10 seconds, as arena settings give them.
  const FLIES = new Set(["bullets", "bombs", "rocket", "powerb", "exhaust"]);
  const BOOM = { explode0: [16, 16, 0.4], explode2: [80, 80, 1.25], empburst: [80, 80, 0.5] };
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
  const SPEED_KEY = { bullets: ["", "BulletSpeed"], bombs: ["", "BombSpeed"], rocket: ["Rocket", "RocketSpeed"], powerb: ["", "SoccerBallSpeed"], exhaust: ["", "MaximumSpeed"] };
  const DEFAULT_SPEED = { bullets: 2000, bombs: 2000, rocket: 3000, powerb: 2000, exhaust: 3000 };
  function shots(kind) {
    if (kind === "bullets") return [
      ...[0, 1, 2, 3].map((l) => ({ label: `Level ${l + 1}`, first: l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `Bouncing level ${l + 1}`, first: 20 + l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" }))];
    // The rocket's trail plays all 26 frames per puff; a ship's exhaust only the first row's 19.
    if (kind === "rocket") return [{ label: "Rocket", trail: true, w: 24, frames: 26, every: 1000 / 30 }];
    if (kind === "exhaust") return [{ label: "Exhaust", trail: true, w: 16, frames: 19, every: 1000 / 12 }];
    // The ball rolls, playing its row 10 frames a second, and bounces off both ends.
    if (kind === "powerb") return [{ label: "Normal", roll: true, first: 0, n: 10, dur: 1, w: 16 }, { label: "Phased", roll: true, first: 10, n: 10, dur: 1, w: 16 }];
    return [
      ...[0, 1, 2, 3].map((l) => ({ label: `Level ${l + 1}`, first: l * 10, n: 10, dur: 1, w: 16, boom: "explode2" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `EMP level ${l + 1}`, first: 40 + l * 10, n: 10, dur: 1, w: 16, boom: "empburst" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `Bouncing level ${l + 1}`, first: 80 + l * 10, n: 10, dur: 1, w: 16, boom: "explode2" })),
      { label: "Thor", first: 120, n: 10, dur: 1, w: 16, boom: "explode2" }];
  }

  let dlg = null, run = null;
  function dialog() {
    if (dlg) return dlg;
    dlg = el("dialog", { class: "akfly", "aria-labelledby": "akflytitle" },
      el("h3", { id: "akflytitle" }),
      el("div", { class: "akstage" }, el("canvas", { id: "akstage", "aria-label": "The shot at the game's own size" })),
      el("div", { class: "akctl" },
        el("label", { id: "akshotbox" }, "Shot ", el("select", { id: "akshot", "data-dd": "" })),
        el("label", { id: "akshipbox", hidden: "" }, "Fired by ", el("select", { id: "akship", "data-dd": "" }, ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })))),
        el("label", { class: "akspeedbox", title: "Pixels per 10 seconds, as the arena's setting gives it" },
          el("span", null, "Speed ", el("b", { id: "akspeedval" })),
          el("input", { id: "akspeed", type: "range", min: "200", max: "10000", step: "100" })),
        el("button", { type: "button", class: "small ghost", id: "akz1", "aria-pressed": "true", title: "One game pixel to one screen pixel, as pilots see it" }, "1×"),
        el("button", { type: "button", class: "small ghost", id: "akz2", "aria-pressed": "false" }, "2×"),
        el("button", { type: "button", class: "small", id: "akagain" }, "Fire again")),
      el("p", { class: "dim small", id: "akmsg", role: "status" }),
      el("div", { class: "akfoot" }, el("button", { type: "button", class: "ghost", id: "akclose" }, "Close")));
    document.body.append(dlg);
    const q = (id) => dlg.querySelector("#" + id);
    q("akshot").addEventListener("change", fire);
    q("akspeed").addEventListener("input", () => { q("akspeedval").textContent = q("akspeed").value; });
    q("akspeed").addEventListener("change", fire);
    q("akship").addEventListener("change", () => { fillSpeed(); fire(); });
    q("akagain").addEventListener("click", fire);
    for (const [id, z] of [["akz1", 1], ["akz2", 2]]) q(id).addEventListener("click", () => {
      if (run) run.zoom = z;
      q("akz1").setAttribute("aria-pressed", String(z === 1)); q("akz2").setAttribute("aria-pressed", String(z === 2));
    });
    q("akclose").addEventListener("click", () => dlg.close());
    // "close" arrives a moment later; if the window was opened again meanwhile, that run stays.
    dlg.addEventListener("close", () => { if (dlg.open) return; if (run) cancelAnimationFrame(run.raf); run = null; });
    window.Dropdown?.enhance(q("akshot")); window.Dropdown?.enhance(q("akship"));
    return dlg;
  }
  const $d = (id) => dlg.querySelector("#" + id);

  function fillSpeed() {
    const [section, key] = SPEED_KEY[run.kind];
    const ship = SHIPS[(Number($d("akship").value) || 1) - 1];
    const v = run.speedFor?.(section || ship, key);
    $d("akspeed").value = String(v || run.defaultSpeed);
    $d("akspeedval").textContent = $d("akspeed").value;
    $d("akspeed").title = v ? `${section ? "" : ship + "'s "}${key} in this arena` : `${key} isn't set here, so this starts at ${run.defaultSpeed}`;
  }

  /** Opens Watch it fly. opts: { title, kind, sheetUrl, boomUrl(name), speedFor?(section, key) } */
  async function watch(opts) {
    dialog();
    $d("akflytitle").textContent = `${opts.title}: watch it fly`;
    const list = shots(opts.kind);
    $d("akshot").replaceChildren(...list.map((s, i) => el("option", { value: String(i), text: s.label })));
    $d("akshotbox").hidden = list.length < 2;
    $d("akshipbox").hidden = !opts.speedFor || opts.kind === "rocket";
    run = { kind: opts.kind, speedFor: opts.speedFor, defaultSpeed: DEFAULT_SPEED[opts.kind] ?? 2000, sheet: null, booms: {}, shot: null, zoom: run?.zoom ?? 1, raf: 0 };
    fillSpeed();
    $d("akmsg").textContent = "";
    dlg.showModal();
    try {
      const mine = run;
      const names = [...new Set(list.map((s) => s.boom).filter(Boolean))];
      const [sheet, ...booms] = await Promise.all([load(opts.sheetUrl), ...names.map((n) => load(opts.boomUrl(n)))]);
      if (run !== mine) return;
      mine.sheet = sheet; names.forEach((n, i) => { mine.booms[n] = booms[i]; });
      fire();
      mine.raf = requestAnimationFrame(frame);
    } catch (e) { $d("akmsg").textContent = e.message; }
  }

  function fire() {
    if (!run?.sheet) return;
    const s = shots(run.kind)[Number($d("akshot").value) || 0];
    const speed = Math.max(100, Math.min(20000, Number($d("akspeed").value) || run.defaultSpeed));
    run.shot = { ...s, pxs: speed / 10, t0: performance.now(), boomAt: 0, puffs: [], x: 12, dir: 1, last: performance.now() };
  }

  function frame(now) {
    if (!run || !dlg.open) return;
    const stage = $d("akstage"), r = stage.getBoundingClientRect();
    const W = Math.max(1, Math.round(r.width / run.zoom)), H = Math.max(1, Math.round(r.height / run.zoom));
    if (stage.width !== W || stage.height !== H) { stage.width = W; stage.height = H; }
    const g = stage.getContext("2d"); g.imageSmoothingEnabled = false;
    g.fillStyle = "#000"; g.fillRect(0, 0, W, H);
    for (let i = 0; i < 90; i++) { g.fillStyle = i % 6 ? "#2b3850" : "#8193b3"; g.fillRect((i * 97) % W, (i * 53) % H, 1, 1); }
    const s = run.shot, cy = H >> 1;
    if (s?.trail) {
      // A trail: a puff every `every` ms where the ship is; each plays its frames once in 0.3 s.
      const t = (now - s.t0) / 1000, x = 12 + t * s.pxs, w = s.w, cols = Math.round(run.sheet.width / w), n = Math.min(s.frames, cols * Math.round(run.sheet.height / w));
      if (x < W - 12 && (!s.puffs.length || now - s.puffs[s.puffs.length - 1].at > s.every)) s.puffs.push({ x, at: now });
      s.puffs = s.puffs.filter((p) => now - p.at < 300);
      for (const p of s.puffs) {
        const f = Math.min(n - 1, Math.floor(((now - p.at) / 300) * n));
        g.drawImage(run.sheet, (f % cols) * w, Math.floor(f / cols) * w, w, w, Math.round(p.x) - (w >> 1), cy - (w >> 1), w, w);
      }
      if (x >= W - 12 && !s.puffs.length) fire();
    } else if (s?.roll) {
      // The ball rolls at its speed, bouncing off both ends.
      const dt = Math.min(0.05, (now - s.last) / 1000); s.last = now;
      s.x += s.dir * s.pxs * dt;
      if (s.x > W - 12 - s.w) { s.x = W - 12 - s.w; s.dir = -1; } else if (s.x < 12) { s.x = 12; s.dir = 1; }
      const t = (now - s.t0) / 1000, f = s.first + Math.floor((t / s.dur) * s.n) % s.n, cols = Math.round(run.sheet.width / s.w);
      g.drawImage(run.sheet, (f % cols) * s.w, Math.floor(f / cols) * s.w, s.w, s.w, Math.round(s.x), cy - (s.w >> 1), s.w, s.w);
    } else if (s) {
      const wall = W - 40;
      g.fillStyle = "#3a4558";
      for (let y = 0; y < H; y += 16) g.fillRect(wall, y + 1, 16, 14);
      const t = (now - s.t0) / 1000, x = 12 + t * s.pxs;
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
    run.raf = requestAnimationFrame(frame);
  }

  return { TYPES, CELLS, hasTypes, types, sprite, card, downloadButton, watch, flies: (kind) => FLIES.has(kind), keyBlack, load };
})();
