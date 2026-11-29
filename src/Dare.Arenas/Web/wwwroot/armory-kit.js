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


  // ---- Cells: sheets of many small pictures, each with a job in the game ----
  // What each cell does, from the game client (oss-client hud.rs). Cells the game never draws say so.
  const lvName = (n) => `level ${n + 1}`;
  function iconCells() {
    const c = [];
    for (let i = 0; i < 18; i++) {
      const k = i % 9, fire = k < 3 ? "single fire" : k < 6 ? "multifire on" : "multifire off", b = i >= 9;
      c[i] = { group: "Guns", name: `Guns ${lvName(k % 3)}`, use: `Your guns at ${lvName(k % 3)}, ${fire}${b ? ", bouncing bullets" : ""}.` };
    }
    const bk = ["plain", "proximity", "shrapnel", "proximity and shrapnel"];
    for (let i = 18; i < 30; i++) { const k = i - 18; c[i] = { group: "Bombs", name: `Bombs ${lvName(k % 3)}`, use: `Your bombs at ${lvName(k % 3)}, ${bk[Math.floor(k / 3)]}.` }; }
    for (const [i, n] of [[30, "Burst"], [31, "Repel"], [40, "Decoy"], [41, "Thor"], [42, "Brick"], [43, "Rocket"], [46, "Portal"]])
      c[i] = { group: "Counted items", name: n, use: `Down the left while you carry ${n.toLowerCase()}s, with a count beside it from 2.` };
    for (const [i, n] of [[32, "Stealth"], [34, "Cloak"], [36, "X-radar"], [38, "Antiwarp"]]) {
      c[i] = { group: "Toggles", name: `${n} on`, use: `${n} switched on.` };
      c[i + 1] = { group: "Toggles", name: `${n} off`, use: `You have ${n.toLowerCase()}, switched off.` };
    }
    c[44] = { group: "Extra art", name: "Rocket (second picture)", use: "The game shows cell 43 for rockets and never draws this one.", unused: true };
    c[45] = { group: "Extra art", name: "Key", use: "No item uses it, and the game never draws it.", unused: true };
    c[48] = { group: "Empty slots", name: "Empty slot", use: "The thin marker for an empty slot in the right column is cut from this cell." };
    c[50] = { group: "Extra art", name: "Empty box", use: "The game cuts its empty-slot marker for the left column from this row, but never draws the whole cell.", unused: true };
    for (const i of [47, 49, 51, 52, 53]) c[i] = { group: "Extra art", name: "Blank", use: "Empty, and never drawn.", unused: true };
    return c;
  }
  const CELLMAPS = {
    icons: { w: 26, h: 24, cols: 9, cells: iconCells(), hud: true },
    engyfont: { w: 16, h: 24, cols: 10, cells: Array.from({ length: 10 }, (_, d) => ({ group: "Digits", name: `Digit ${d}`, use: `The energy readout's ${d}.` })) },
    icondoor: { w: 11, h: 13, cols: 12, cells: Array.from({ length: 24 }, (_, i) => (i >= 2 && i <= 10
      ? { group: "Counts", name: `Count ${i}`, use: `Beside an item icon when you carry ${i}${i === 10 ? " or more" : ""}.` }
      : { group: "Never drawn", name: i < 12 ? `Count ${i}` : `Cell ${i}`, use: "The game never shows this cell.", unused: true })) },
    hlthbar: { w: 116, h: 28, cols: 2, cells: [
      { group: "Energy bar", name: "Bar frame", use: "Drawn over the middle of the energy bar." },
      { group: "Energy bar", name: "Second half", use: "The game never draws this half.", unused: true }] },
  };
  const hasCells = (kind) => !!CELLMAPS[kind];

  function hueShift(data, deg) {
    const p = data.data, k = deg / 360;
    for (let i = 0; i < p.length; i += 4) {
      let r = p[i] / 255, g = p[i + 1] / 255, b = p[i + 2] / 255;
      if (!p[i] && !p[i + 1] && !p[i + 2]) continue; // black stays see-through
      const max = Math.max(r, g, b), min = Math.min(r, g, b), l = (max + min) / 2;
      if (max === min) continue; // greys keep their grey
      const d = max - min, sat = l > 0.5 ? d / (2 - max - min) : d / (max + min);
      let h = max === r ? (g - b) / d + (g < b ? 6 : 0) : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
      h = (h / 6 + k) % 1;
      const q = l < 0.5 ? l * (1 + sat) : l + sat - l * sat, pp = 2 * l - q;
      const f = (t) => { t = (t + 1) % 1; return t < 1 / 6 ? pp + (q - pp) * 6 * t : t < 1 / 2 ? q : t < 2 / 3 ? pp + (q - pp) * (2 / 3 - t) * 6 : pp; };
      p[i] = Math.round(f(h + 1 / 3) * 255); p[i + 1] = Math.round(f(h) * 255); p[i + 2] = Math.round(f(h - 1 / 3) * 255);
    }
    return data;
  }

  let cdlg = null, ced = null; // the cell editor and its state
  function cellDialog() {
    if (cdlg) return cdlg;
    cdlg = el("dialog", { class: "akcells", "aria-labelledby": "akcelltitle" },
      el("div", { class: "akcellhead" }, el("h3", { id: "akcelltitle" }), el("span", { class: "dim small", id: "akcellcount" })),
      el("div", { class: "akcellbody" },
        el("div", { class: "akcellleft" },
          el("label", { class: "akcellshow" }, "Show ", el("select", { id: "akcellgroup", "data-dd": "" })),
          el("div", { class: "akcellgrid", id: "akcellgrid", role: "group", "aria-label": "Cells" }),
          el("div", { class: "akhud", id: "akhud", hidden: "", "aria-label": "How the icons look in the game" })),
        el("div", { class: "akcellright", id: "akcellright" })),
      el("div", { class: "akcellfoot" },
        el("label", null, "Name ", el("input", { id: "akcellname", maxlength: "40", autocomplete: "off" })),
        el("span", { id: "akcellacts", class: "akcellacts" }),
        el("button", { type: "button", class: "ghost", id: "akcellclose" }, "Cancel")),
      el("p", { class: "msg", id: "akcellmsg", role: "status" }),
      el("input", { type: "file", id: "akcellfile", accept: "image/png,image/bmp,image/gif,.png,.bmp,.gif", hidden: "" }));
    document.body.append(cdlg);
    const q = (id) => cdlg.querySelector("#" + id);
    q("akcellclose").addEventListener("click", () => cdlg.close());
    q("akcellgroup").addEventListener("change", renderCellGrid);
    q("akcellfile").addEventListener("change", async () => {
      const f = q("akcellfile").files[0]; q("akcellfile").value = "";
      if (!f || !ced) return;
      try { const img = await createImageBitmap(f); putInCell(ced.pick, img); cellNote(`${f.name} put in ${ced.map.cells[ced.pick].name}.`); }
      catch { cellNote("That file isn't a picture the browser can read.", false); }
    });
    cdlg.addEventListener("close", () => { ced = null; });
    window.Dropdown?.enhance(q("akcellgroup"));
    return cdlg;
  }
  const $c = (id) => cdlg.querySelector("#" + id);
  function cellNote(text, ok = true) { $c("akcellmsg").textContent = text; $c("akcellmsg").className = "msg " + (ok ? "ok" : "bad"); }

  /** Draws cell `i` of the working sheet onto a canvas at `scale`, black see-through. */
  function cellCanvas(i, scale) {
    const m = ced.map, c = el("canvas", { width: String(m.w * scale), height: String(m.h * scale) });
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false;
    g.drawImage(ced.keyed, (i % m.cols) * m.w, Math.floor(i / m.cols) * m.h, m.w, m.h, 0, 0, c.width, c.height);
    return c;
  }
  function refreshKeyed() { ced.keyed = keyBlack(ced.sheet); }
  const changedCount = () => ced.changed.size;

  function putInCell(i, img) {
    const m = ced.map, x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h, g = ced.sheet.getContext("2d");
    g.imageSmoothingEnabled = false;
    g.fillStyle = "#000"; g.fillRect(x, y, m.w, m.h);
    const s = Math.min(m.w / img.width, m.h / img.height), w = Math.max(1, Math.round(img.width * s)), h = Math.max(1, Math.round(img.height * s));
    g.drawImage(img, x + ((m.w - w) >> 1), y + ((m.h - h) >> 1), w, h);
    ced.changed.add(i); refreshKeyed(); renderCells();
  }
  function copyCell(from, to) {
    const m = ced.map, g = ced.sheet.getContext("2d");
    g.drawImage(ced.sheet, (from % m.cols) * m.w, Math.floor(from / m.cols) * m.h, m.w, m.h, (to % m.cols) * m.w, Math.floor(to / m.cols) * m.h, m.w, m.h);
    ced.changed.add(to); refreshKeyed(); renderCells();
  }
  function resetCell(i) {
    const m = ced.map, x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h, g = ced.sheet.getContext("2d");
    g.clearRect(x, y, m.w, m.h); g.drawImage(ced.original, x, y, m.w, m.h, x, y, m.w, m.h);
    ced.changed.delete(i); refreshKeyed(); renderCells();
  }
  function recolourCell(i, deg) {
    const m = ced.map, x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h, g = ced.sheet.getContext("2d");
    g.putImageData(hueShift(g.getImageData(x, y, m.w, m.h), deg), x, y);
    ced.changed.add(i); refreshKeyed(); renderCells();
  }

  function renderCellGrid() {
    const m = ced.map, want = $c("akcellgroup").value || "All";
    const scale = m.w >= 60 ? 1 : m.w >= 20 ? 2 : 3;
    $c("akcellgrid").style.gridTemplateColumns = `repeat(${m.cols}, minmax(0, ${m.w * scale}px))`;
    $c("akcellgrid").replaceChildren(...m.cells.map((cell, i) => {
      const b = el("button", { type: "button", class: "akcell" + (cell.unused ? " unused" : "") + (ced.changed.has(i) ? " changed" : "") + (want !== "All" && cell.group !== want ? " faded" : ""),
        "aria-pressed": String(i === ced.pick), "aria-label": `${cell.name}${cell.unused ? " (never drawn)" : ""}`, title: cell.name }, cellCanvas(i, scale));
      b.addEventListener("click", () => { ced.pick = i; renderCells(); });
      return b;
    }));
  }

  function renderCellDetail() {
    const m = ced.map, cell = m.cells[ced.pick], box = $c("akcellright");
    const big = cellCanvas(ced.pick, Math.max(1, Math.floor(156 / Math.max(m.w, m.h)))); big.className = "akcellbig";
    const tags = el("div", { class: "akcelltags" }, el("span", { class: "akbadge" + (cell.unused ? "" : " on"), text: cell.unused ? "Never drawn" : cell.group }),
      ced.changed.has(ced.pick) ? el("span", { class: "akbadge arena", text: "Changed" }) : null);
    const up = el("button", { type: "button", class: "small", text: "Upload…" });
    up.addEventListener("click", () => $c("akcellfile").click());
    const hue = el("input", { type: "range", min: "0", max: "359", step: "1", value: "120", "aria-label": "How far round the colour wheel" });
    const rec = el("button", { type: "button", class: "small", text: "Recolour" });
    rec.addEventListener("click", () => { recolourCell(ced.pick, Number(hue.value)); cellNote(`${cell.name} recoloured.`); });
    const from = el("select", { "data-dd": "", "aria-label": "Copy another cell here" }, el("option", { value: "", text: "Copy from…" }),
      ...m.cells.map((c, i) => (i === ced.pick ? null : el("option", { value: String(i), text: c.name + (c.unused ? " (never drawn)" : "") }))).filter(Boolean));
    from.addEventListener("change", () => { const i = Number(from.value); if (from.value !== "") { copyCell(i, ced.pick); cellNote(`${m.cells[i].name} copied to ${cell.name}.`); } });
    const reset = el("button", { type: "button", class: "small ghost", text: "Reset" });
    reset.disabled = !ced.changed.has(ced.pick);
    reset.addEventListener("click", () => { resetCell(ced.pick); cellNote(`${cell.name} is back to how it was.`); });
    box.replaceChildren(big, el("h4", { text: cell.name }), tags, el("p", { class: "dim small", text: cell.use }),
      el("div", { class: "akcellops" }, up, from, reset),
      el("div", { class: "akcellhue" }, el("span", { class: "dim small", text: "Colour" }), hue, rec));
    window.Dropdown?.enhance(from);
  }

  // The item icons as the game lays them out: counted items down the left (with counts),
  // guns, bombs and toggles down the right; the empty-slot markers where nothing is carried.
  function renderHud() {
    const host = $c("akhud");
    host.hidden = !ced.map.hud;
    if (!ced.map.hud) return;
    const k = 2, W = 420, H = 7 * 25 * k + 8, c = el("canvas", { width: String(W), height: String(H) });
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.fillStyle = "#000"; g.fillRect(0, 0, W, H);
    const icon = (i, x, y) => g.drawImage(ced.keyed, (i % 9) * 26, Math.floor(i / 9) * 24, 26, 24, x, y, 26 * k, 24 * k);
    [[30, 3], [31, 2], [40, 0], [41, 1], [42, 5], [43, 0], [46, 2]].forEach(([i, n], r) => {
      const y = 4 + r * 25 * k;
      if (!n) { g.drawImage(ced.keyed, 152, 120, 4, 24, 4, y, 4 * k, 24 * k); return; }
      icon(i, 4, y);
      if (n > 1 && ced.door) g.drawImage(ced.door, n * 11, 0, 11, 13, 4 + 23 * k, y + 5 * k, 11 * k, 13 * k);
    });
    [13, 23, 32, 35, 36, null, 39].forEach((i, r) => {
      const y = 4 + r * 25 * k;
      if (i == null) g.drawImage(ced.keyed, 78, 120, 4, 24, W - 4 * k - 4, y, 4 * k, 24 * k); else icon(i, W - 26 * k - 4, y);
    });
    host.replaceChildren(c);
  }

  function renderCells() {
    renderCellGrid(); renderCellDetail(); renderHud();
    $c("akcellcount").textContent = changedCount() ? `${changedCount()} changed` : "";
    for (const b of $c("akcellacts").querySelectorAll("button")) b.disabled = !changedCount();
  }

  /**
   * Opens the cell editor. opts: { kind, title, sheetUrl, name, doorUrl?, actions: [{ label, primary?,
   * run(bytes, name) -> Promise<string> }] }. Each action gets the edited sheet as PNG bytes.
   */
  async function editCells(opts) {
    cellDialog();
    const m = CELLMAPS[opts.kind];
    $c("akcelltitle").textContent = opts.title;
    $c("akcellname").value = opts.name;
    cellNote("Loading…");
    const groups = ["All", ...new Set(m.cells.map((c) => c.group))];
    $c("akcellgroup").replaceChildren(...groups.map((g) => el("option", { value: g, text: g })));
    $c("akcellacts").replaceChildren(...opts.actions.map((a) => {
      const b = el("button", { type: "button", class: a.primary ? "hot" : "", text: a.label });
      b.addEventListener("click", async () => {
        if (!ced) return;
        for (const x of $c("akcellacts").querySelectorAll("button")) x.disabled = true;
        cellNote("Saving…");
        try {
          const blob = await new Promise((done) => ced.sheet.toBlob(done, "image/png"));
          const note = await a.run(new Uint8Array(await blob.arrayBuffer()), $c("akcellname").value.trim() || opts.name);
          cdlg.close(); opts.done?.(note);
        } catch (e) { cellNote(e.message || "Couldn't save it.", false); for (const x of $c("akcellacts").querySelectorAll("button")) x.disabled = false; }
      });
      return b;
    }));
    cdlg.showModal();
    try {
      const r = await fetch(opts.sheetUrl, { credentials: "same-origin" });
      if (!r.ok) throw new Error("Couldn't load the picture.");
      const bmp = await createImageBitmap(await r.blob());
      const sheet = el("canvas", { width: String(bmp.width), height: String(bmp.height) }); sheet.getContext("2d").drawImage(bmp, 0, 0);
      const original = el("canvas", { width: String(bmp.width), height: String(bmp.height) }); original.getContext("2d").drawImage(bmp, 0, 0);
      const door = opts.doorUrl ? await load(opts.doorUrl).catch(() => null) : null;
      ced = { map: m, sheet, original, keyed: keyBlack(sheet), door, pick: m.cells.findIndex((c) => !c.unused), changed: new Set() };
      cellNote("");
      renderCells();
    } catch (e) { cellNote(e.message, false); }
  }

  return { TYPES, CELLS, CELLMAPS, hasTypes, hasCells, editCells, types, sprite, card, downloadButton, watch, flies: (kind) => FLIES.has(kind), keyBlack, load };
})();
