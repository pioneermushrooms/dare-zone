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
    powerb: { w: 16, h: 16, cols: ["Normal", "Phased"], rows: [["", [0, 1]]] },
    flag: { w: 16, h: 16, cols: ["Theirs", "Yours"], rows: [["", [0, 1]]] },
    goal: { w: 16, h: 16, cols: ["Theirs", "Yours"], rows: [["", [0, 1]]] },
  };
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
    g.drawImage(a.img, f * a.w, a.sy, a.w, a.h, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  if (!still) setInterval(() => { tick++; for (const [c, a] of chips) if (c.isConnected) drawChip(c, a); else chips.delete(c); }, 80);

  /** A many-row sheet (at `url`, or an image already loaded) as a grid of its types. */
  function types(source, kind, label = "") {
    const t = TYPES[kind];
    const grid = el("div", { class: "aktypes", role: "table", "aria-label": label ? `${label}: every type` : "Every type" });
    grid.style.gridTemplateColumns = `${t.rows.some(([r]) => r) ? "auto " : ""}repeat(${t.cols.length}, minmax(26px, max-content))`;
    const labelled = t.rows.some(([r]) => r);
    if (labelled) grid.append(el("span", { class: "akcorner" }));
    for (const c of t.cols) grid.append(el("span", { class: "akcol", text: c }));
    const cells = [];
    for (const [name, rows] of t.rows) {
      if (labelled) grid.append(el("span", { class: "akrow", text: name }));
      for (let i = 0; i < t.cols.length; i++) {
        if (i >= rows.length) { grid.append(el("span")); continue; }
        const c = el("canvas", { width: "52", height: "52", role: "img", "aria-label": `${name || t.cols[i]}${name ? " " + t.cols[i] : ""}` });
        cells.push([c, rows[i]]);
        grid.append(c);
      }
    }
    (async () => {
      try {
        const img = typeof source === "string" ? await load(source) : source;
        const n = Math.max(1, Math.floor(img.width / t.w));
        for (const [c, row] of cells) { const a = { img, w: t.w, h: t.h, sy: row * t.h, n }; chips.set(c, a); drawChip(c, a); }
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
  const FLIES = new Set(["bullets", "bombs", "rocket"]);
  const BOOM = { explode0: [16, 16, 0.4], explode2: [80, 80, 1.25], empburst: [80, 80, 0.5] };
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
  const SPEED_KEY = { bullets: ["", "BulletSpeed"], bombs: ["", "BombSpeed"], rocket: ["Rocket", "RocketSpeed"] };
  function shots(kind) {
    if (kind === "bullets") return [
      ...[0, 1, 2, 3].map((l) => ({ label: `Level ${l + 1}`, first: l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `Bouncing level ${l + 1}`, first: 20 + l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" }))];
    if (kind === "rocket") return [{ label: "Rocket", trail: true, w: 24 }];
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
        el("label", { title: "Pixels per 10 seconds, as the arena's setting gives it" }, "Speed ", el("input", { id: "akspeed", type: "number", min: "100", max: "20000", step: "100" })),
        el("button", { type: "button", class: "small ghost", id: "akz1", "aria-pressed": "true", title: "One game pixel to one screen pixel, as pilots see it" }, "1×"),
        el("button", { type: "button", class: "small ghost", id: "akz2", "aria-pressed": "false" }, "2×"),
        el("button", { type: "button", class: "small", id: "akagain" }, "Fire again")),
      el("p", { class: "dim small", id: "akmsg", role: "status" }),
      el("div", { class: "akfoot" }, el("button", { type: "button", class: "ghost", id: "akclose" }, "Close")));
    document.body.append(dlg);
    const q = (id) => dlg.querySelector("#" + id);
    q("akshot").addEventListener("change", fire);
    q("akspeed").addEventListener("change", fire);
    q("akship").addEventListener("change", () => { fillSpeed(); fire(); });
    q("akagain").addEventListener("click", fire);
    for (const [id, z] of [["akz1", 1], ["akz2", 2]]) q(id).addEventListener("click", () => {
      if (run) run.zoom = z;
      q("akz1").setAttribute("aria-pressed", String(z === 1)); q("akz2").setAttribute("aria-pressed", String(z === 2));
    });
    q("akclose").addEventListener("click", () => dlg.close());
    dlg.addEventListener("close", () => { if (run) cancelAnimationFrame(run.raf); run = null; });
    window.Dropdown?.enhance(q("akshot")); window.Dropdown?.enhance(q("akship"));
    return dlg;
  }
  const $d = (id) => dlg.querySelector("#" + id);

  function fillSpeed() {
    const [section, key] = SPEED_KEY[run.kind];
    const ship = SHIPS[(Number($d("akship").value) || 1) - 1];
    const v = run.speedFor?.(section || ship, key);
    run.speedNote = v ? `${section ? "" : ship + "'s "}${key} in this arena` : `${key} isn't set here, so this uses ${run.defaultSpeed}`;
    $d("akspeed").value = String(v || run.defaultSpeed);
  }

  /** Opens Watch it fly. opts: { title, kind, sheetUrl, boomUrl(name), speedFor?(section, key) } */
  async function watch(opts) {
    dialog();
    $d("akflytitle").textContent = `${opts.title}: watch it fly`;
    const list = shots(opts.kind);
    $d("akshot").replaceChildren(...list.map((s, i) => el("option", { value: String(i), text: s.label })));
    $d("akshotbox").hidden = list.length < 2;
    $d("akshipbox").hidden = !opts.speedFor || opts.kind === "rocket";
    run = { kind: opts.kind, speedFor: opts.speedFor, defaultSpeed: opts.kind === "rocket" ? 3000 : 2000, sheet: null, booms: {}, shot: null, zoom: run?.zoom ?? 1, raf: 0, speedNote: "" };
    fillSpeed();
    $d("akmsg").textContent = "Loading…";
    dlg.showModal();
    try {
      const mine = run;
      const names = opts.kind === "rocket" ? [] : [...new Set(list.map((s) => s.boom))];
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
    run.shot = { ...s, pxs: speed / 10, t0: performance.now(), boomAt: 0, puffs: [] };
    const note = run.speedNote && Number($d("akspeed").value) === speed ? ` (${run.speedNote})` : "";
    if (s.trail) {
      $d("akmsg").textContent = `${speed}${note} is ${speed / 10} pixels a second. Each puff of the trail is 24×24 pixels and plays once in 0.3 s.`;
    } else {
      const [bw, , bdur] = BOOM[s.boom];
      $d("akmsg").textContent = `${speed}${note} is ${speed / 10} pixels a second. The shot is ${s.w}×${s.w} pixels, ${s.n} frames every ${s.dur} s; its explosion is ${bw} pixels across and lasts ${bdur} s.`;
    }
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
      // The rocket: a puff every 1/30 s where the ship is; each plays the sheet once in 0.3 s.
      const t = (now - s.t0) / 1000, x = 12 + t * s.pxs, cols = Math.round(run.sheet.width / 24), n = cols * Math.round(run.sheet.height / 24);
      if (x < W - 12 && (!s.puffs.length || now - s.puffs[s.puffs.length - 1].at > 1000 / 30)) s.puffs.push({ x, at: now });
      s.puffs = s.puffs.filter((p) => now - p.at < 300);
      for (const p of s.puffs) {
        const f = Math.min(n - 1, Math.floor(((now - p.at) / 300) * n));
        g.drawImage(run.sheet, (f % cols) * 24, Math.floor(f / cols) * 24, 24, 24, Math.round(p.x) - 12, cy - 12, 24, 24);
      }
      if (x >= W - 12 && !s.puffs.length) fire();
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

  return { TYPES, hasTypes, types, card, downloadButton, watch, flies: (kind) => FLIES.has(kind), keyBlack, load };
})();
