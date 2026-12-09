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
    const w = a.w * s, h = a.h * s, f = (a.t ?? 0) % a.n;
    g.drawImage(a.img, (f % a.cols) * a.w, a.sy + Math.floor(f / a.cols) * a.h, a.w, a.h, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  // Single pictures: drawn at their game scale (scaleFor), on a canvas of twice the CSS size.
  function drawSprite(c, a) {
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.clearRect(0, 0, c.width, c.height);
    const k = c.width / BOX, s = Math.min(a.maxScale ?? Infinity, scaleFor(a.w, a.h)) * k, w = a.w * s, h = a.h * s, f = (a.t ?? 0) % a.n;
    g.drawImage(a.img, (f % a.cols) * a.w, Math.floor(f / a.cols) * a.h, a.w, a.h, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  // The site's rule for saved and shared pictures (as /arena/sprites.js): a still first frame (a ship
  // nose-up), playing only while the pointer is over its card or the card has keyboard focus.
  // A whole preview (.akplay) plays together while hovered; an enlarged picture (a.always) plays all the time.
  const hoverTarget = (c) => c.closest("button, .akplay, .akcard, .gfxcard, .card, li") ?? c;
  const playing = (c) => { const t = hoverTarget(c); return t.matches(":hover") || t.contains(document.activeElement); };
  const drawer = (a) => a.draw ?? (a.sprite ? drawSprite : drawChip);
  setInterval(() => {
    tick++;
    for (const [c, a] of chips) {
      if (!c.isConnected) { chips.delete(c); continue; }
      const on = !still && (a.always || playing(c));
      if (on) a.t = (a.t ?? 0) + 1;
      else if (a.t) a.t = 0; // back to the first frame
      else continue; // already still
      drawer(a)(c, a);
    }
  }, 80);

  /** How a picture plays: a row of a type grid (`row`), else the picture as the game plays it. */
  function animOf(img, kind, row = null) {
    const t = TYPES[kind];
    if (t && row != null) { const n = Math.max(1, Math.floor(img.width / t.w)); return { img, w: t.w, h: t.h, sy: row * t.h, n, cols: n }; }
    // A ship is several times a bomb's size in the game: drawn at 3x like the shots it would fill the
    // card and look bigger than it flies, so it stays at 2x (and 4x at most enlarged).
    if (kind === "ship") return { img, w: img.width / 10, h: img.height / 4, sy: 0, cols: 10, n: 40, maxScale: 2, zoomMax: 4 };
    // A map object: square frames side by side (MapObjectFile), already drawn at the size it shows on the map.
    if (kind === "object") { const n = Math.max(1, Math.floor(img.width / img.height)); return { img, w: img.height, h: img.height, sy: 0, cols: n, n, maxScale: 1, zoomMax: 2 }; }
    const [w, h, r] = CELLS[kind] ?? [img.width, img.height, 1];
    const cols = Math.max(1, Math.floor(img.width / w)), rows = Math.max(1, Math.floor(img.height / h));
    return { img, w, h, sy: 0, cols, n: r ? Math.min(r, cols) : cols * rows };
  }
  // An enlarged picture: the biggest whole-pixel scale that fits (shrunk only when it can't fit at 1x).
  function drawZoom(c, a) {
    const g = c.getContext("2d"); g.imageSmoothingEnabled = false; g.clearRect(0, 0, c.width, c.height);
    const fit = Math.min(c.width / a.w, c.height / a.h), s = fit >= 1 ? Math.min(a.zoomMax ?? Infinity, Math.max(1, Math.floor(fit * 0.92))) : fit;
    const w = Math.round(a.w * s), h = Math.round(a.h * s), f = (a.t ?? 0) % a.n;
    g.drawImage(a.img, (f % a.cols) * a.w, a.sy + Math.floor(f / a.cols) * a.h, a.w, a.h, (c.width - w) >> 1, (c.height - h) >> 1, w, h);
  }
  /** A big canvas playing one picture all the time (a type grid's `row`, or the whole picture). */
  function zoom(img, kind, row = null, label = "") {
    const c = el("canvas", { class: "akzoom", width: "320", height: "320", role: "img", "aria-label": label || kind });
    const a = { ...animOf(img, kind, row), always: true, draw: drawZoom };
    chips.set(c, a); drawZoom(c, a);
    return c;
  }

  /** A single picture (`url`), animated as the game plays it, at its game scale. kind "ship": 40 headings. */
  function sprite(url, kind, label = "") {
    const c = el("canvas", { class: "aksprite" + (kind === "ship" ? " akship" : ""), width: String(BOX * 2), height: String(BOX * 2), role: "img", "aria-label": label || kind });
    (async () => {
      try {
        const img = typeof url === "string" ? await load(url) : url;
        const a = { ...animOf(img, kind), sprite: true };
        chips.set(c, a); drawSprite(c, a);
      } catch { /* left blank */ }
    })();
    return c;
  }

  /**
   * A many-row sheet (at `url`, or an image already loaded) as a grid of its types. With `pick`, each
   * picture is a button: pick({ row, name, img }) when clicked (the first is picked to start).
   */
  function types(source, kind, label = "", pick = null) {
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
        const what = name ? `${name} ${/^\d+$/.test(t.cols[i]) ? "level " : ""}${t.cols[i]}` : t.cols[i];
        const c = el("canvas", { width: t.big ? "96" : "52", height: t.big ? "96" : "52", role: "img", "aria-label": what });
        cells.push([c, rows[i], what]);
        if (pick) {
          const b = el("button", { type: "button", class: "akpick", title: `See ${what} bigger`, "aria-pressed": "false" }, c);
          b.addEventListener("click", () => {
            for (const x of grid.querySelectorAll(".akpick")) x.setAttribute("aria-pressed", String(x === b));
            if (grid.img) pick({ row: rows[i], name: what, img: grid.img });
          });
          grid.append(b);
        } else grid.append(c);
      }
    }
    (async () => {
      try {
        const img = typeof source === "string" ? await load(source) : source;
        for (const [c, row] of cells) { const a = animOf(img, kind, row); chips.set(c, a); drawChip(c, a); }
        grid.img = img;
        if (pick) grid.querySelector(".akpick")?.click();
      } catch { /* left blank */ }
    })();
    return grid;
  }

  /** A picture's card: the name on top with an optional badge, the picture, then its buttons. */
  /** A picture's card. `set` is the line saying which set it is part of ("Part of set: Money"), if any. */
  /** With `open`, the card lights up under the pointer and a click on it (not on one of its buttons) or Enter opens it. */
  function card({ name, badge = "", badgeKind = "", art, buttons = [], tag = "li", cls = "", set = "", open = null }) {
    const head = el("div", { class: "akhead" }, el("b", { class: "akname", text: name, title: name }),
      badge ? el("span", { class: "akbadge" + (badgeKind ? " " + badgeKind : ""), text: badge }) : null);
    const c = el(tag, { class: ("akcard " + cls + (set ? " hasset" : "") + (open ? " akopen" : "")).trim() }, head, set ? el("p", { class: "akset", text: set }) : null,
      el("div", { class: "akart" }, art), el("div", { class: "akacts" }, ...buttons));
    if (open) {
      c.tabIndex = 0;
      c.title = `Open ${name}`;
      const own = (e) => !e.target.closest("button, a, select, input, label, .dd-btn, .dd-menu");
      c.addEventListener("click", (e) => { if (own(e)) open(); });
      c.addEventListener("keydown", (e) => { if (e.target === c && (e.key === "Enter" || e.key === " ")) { e.preventDefault(); open(); } });
    }
    return c;
  }

  // ---- an opened card: the picture big, each of its pictures to pick and enlarge, and every action ----
  let ddlg = null;
  function detailDialog() {
    if (ddlg) return ddlg;
    ddlg = el("dialog", { class: "akdetail", "aria-labelledby": "akdtitle" },
      el("div", { class: "akdhead" }, el("h3", { id: "akdtitle" }), el("span", { id: "akdbadge" }), el("span", { id: "akdren" })),
      el("p", { class: "akset", id: "akdset" }),
      el("div", { class: "akdbody" },
        el("figure", { class: "akdzoom" }, el("div", { id: "akdbig" }), el("figcaption", { class: "dim small", id: "akdcap" })),
        el("div", { class: "akdpick", id: "akdpick" })),
      el("p", { class: "dim small akdprompt", id: "akdprompt" }),
      el("div", { class: "akacts", id: "akdacts" }),
      el("div", { class: "akfoot" }, el("button", { type: "button", class: "ghost", id: "akdclose" }, "Close")));
    document.body.append(ddlg);
    ddlg.querySelector("#akdclose").addEventListener("click", () => ddlg.close());
    ddlg.addEventListener("close", () => { if (!ddlg.open) { ddlg.key = null; ddlg.querySelector("#akdbig").replaceChildren(); ddlg.querySelector("#akdpick").replaceChildren(); } });
    return ddlg;
  }
  const $o = (id) => ddlg.querySelector("#" + id);

  /**
   * Opens a picture's card big. opts: { key, name, badge?, set?, prompt?, url (or a loaded image), kind,
   * buttons, rename?(), art? }. `art` (an element) is shown big instead, as is. A sheet of types shows each to pick, the one picked enlarged and playing;
   * any other picture plays enlarged. Opening it again with the same key (after the page redraws)
   * keeps the picked type.
   */
  async function detail(opts) {
    detailDialog();
    const again = ddlg.open && ddlg.key === opts.key;
    ddlg.key = opts.key;
    if (!again) ddlg.img = null;
    $o("akdtitle").textContent = opts.name;
    $o("akdbadge").replaceChildren(...(opts.badge ? [el("span", { class: "akbadge on", text: opts.badge })] : []));
    let ren = null;
    if (opts.rename) { ren = el("button", { type: "button", class: "small ghost", text: "Rename…" }); ren.addEventListener("click", () => opts.rename()); }
    $o("akdren").replaceChildren(...(ren ? [ren] : []));
    $o("akdset").textContent = opts.set || ""; $o("akdset").hidden = !opts.set;
    $o("akdprompt").textContent = opts.prompt ? `Drawn from: “${opts.prompt}”` : ""; $o("akdprompt").hidden = !opts.prompt;
    $o("akdacts").replaceChildren(...opts.buttons);
    if (!ddlg.open) ddlg.showModal();
    if (again && ddlg.img) return; // the same picture: only the name, badge and buttons change
    $o("akdbig").replaceChildren(el("span", { class: "akwait" })); $o("akdcap").textContent = ""; $o("akdpick").replaceChildren();
    if (opts.art) { ddlg.img = true; $o("akdbig").replaceChildren(opts.art); return; }
    let img;
    try { img = typeof opts.url === "string" ? await load(opts.url) : opts.url; }
    catch (e) { if (ddlg.key === opts.key) $o("akdcap").textContent = e.message; return; }
    if (ddlg.key !== opts.key) return;
    ddlg.img = img;
    const show = (row, name) => { $o("akdbig").replaceChildren(zoom(img, opts.kind, row, name)); $o("akdcap").textContent = name; };
    if (hasTypes(opts.kind)) {
      $o("akdpick").replaceChildren(el("p", { class: "dim small", text: "Pick one to see it bigger. Watch it fly and Edit start from it." }),
        types(img, opts.kind, opts.name, ({ row, name }) => { show(row, name); lastPick = { kind: opts.kind, row }; }));
    } else {
      show(null, opts.kind === "ship" ? "Turning through its 40 headings" : "As the game plays it");
    }
  }
  const detailKey = () => (ddlg?.open ? ddlg.key : null);
  /** The sheet row picked in the opened card's type grid (null when no card of `kind` is open): where Watch it fly and Edit start. */
  let lastPick = null;
  const picked = (kind) => (ddlg?.open && lastPick?.kind === kind ? lastPick.row : null);
  const closeDetail = () => { if (ddlg?.open) ddlg.close(); };

  // ---- the prompt field: edits like any text box, and remembers what was drawn ----
  /**
   * Up steps back through earlier prompts (newest first) and Down forward again to what was being typed,
   * as a shell does. Home and End go to the start and end (Shift selects): Mac browsers scroll the page
   * with them instead. Returns { remember(text), clear() }; clear() empties it for a new picture.
   */
  function promptBox(input, storeKey = "dare.prompts") {
    const MAX = 30;
    const read = () => { try { const v = JSON.parse(localStorage.getItem(storeKey) || "[]"); return Array.isArray(v) ? v.filter((x) => typeof x === "string") : []; } catch { return []; } };
    let at = -1, draft = "";
    input.addEventListener("keydown", (e) => {
      if (e.isComposing || e.altKey || e.ctrlKey || e.metaKey) return;
      if (e.key === "Home" || e.key === "End") {
        e.preventDefault(); e.stopPropagation();
        const n = input.value.length;
        // Shift keeps the selection's fixed end (its anchor) and moves the other.
        const anchor = input.selectionDirection === "backward" ? input.selectionEnd : input.selectionStart;
        if (!e.shiftKey) { const to = e.key === "Home" ? 0 : n; input.setSelectionRange(to, to); }
        else if (e.key === "Home") input.setSelectionRange(0, anchor, "backward");
        else input.setSelectionRange(anchor, n, "forward");
        return;
      }
      if (e.key !== "ArrowUp" && e.key !== "ArrowDown" || e.shiftKey) return;
      const list = read();
      if (e.key === "ArrowUp") {
        if (!list.length || at >= list.length - 1) return;
        if (at === -1) draft = input.value;
        at++;
      } else {
        if (at === -1) return;
        at--;
      }
      e.preventDefault(); e.stopPropagation();
      input.value = at === -1 ? draft : list[at];
      input.setSelectionRange(input.value.length, input.value.length);
    });
    input.addEventListener("input", () => { at = -1; });
    return {
      remember(text) {
        text = String(text || "").trim();
        if (!text) return;
        try { localStorage.setItem(storeKey, JSON.stringify([text, ...read().filter((x) => x !== text)].slice(0, MAX))); } catch { /* private window: no history */ }
        at = -1;
      },
      clear() { input.value = ""; at = -1; draft = ""; },
    };
  }

  // ---- the new-picture window's preview: as the site shows it, not the raw sheet ----
  /**
   * Fills `host` with `img` (black already see-through) as a card shows it, bigger: a sheet of types as
   * its grid, anything else as one picture; all of it plays while the pointer is over it. "Show the sheet"
   * swaps in the whole sheet as it's saved. `kind` "ship" turns through the headings.
   */
  function preview(host, img, kind, label = "", startOnSheet = false) {
    // One still picture (a HUD sheet, a palette, a banner) or something that isn't art (a tileset): the sheet itself.
    const plain = startOnSheet || (!hasTypes(kind) && kind !== "ship" && animOf(img, kind).n === 1);
    const art = hasTypes(kind) ? types(img, kind, label) : sprite(img, kind, label);
    const view = el("div", { class: "akplay akpreview" + (hasTypes(kind) ? " typed" : "") , title: "Point at it to see it play" }, art);
    const sheet = el("canvas", { class: "aksheet", "aria-label": "The whole sheet", hidden: "" });
    const k = Math.max(1, Math.min(4, Math.floor(Math.min(640 / img.width, 360 / img.height)) || 1));
    sheet.width = img.width * k; sheet.height = img.height * k;
    const g = sheet.getContext("2d"); g.imageSmoothingEnabled = false; g.drawImage(img, 0, 0, sheet.width, sheet.height);
    const flip = el("button", { type: "button", class: "small ghost akflip", text: "Show the sheet", "aria-pressed": "false" });
    flip.addEventListener("click", () => {
      const raw = sheet.hidden;
      sheet.hidden = !raw; view.hidden = raw;
      flip.textContent = raw ? "Show it as it plays" : "Show the sheet"; flip.setAttribute("aria-pressed", String(raw));
    });
    if (plain) { view.hidden = true; sheet.hidden = false; flip.hidden = true; }
    // A ship's sheet is shown by Realign front (frontChoice), where its frames can be picked.
    if (kind === "ship") flip.hidden = true;
    host.replaceChildren(view, sheet, flip);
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
  const FLIES = new Set(["bullets", "bombs", "rocket", "powerb", "exhaust", "ship"]);
  const BOOM = { explode0: [16, 16, 0.4], explode2: [80, 80, 1.25], empburst: [80, 80, 0.5] };
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
  const SPEED_KEY = { bullets: ["", "BulletSpeed"], bombs: ["", "BombSpeed"], rocket: ["Rocket", "RocketSpeed"], powerb: ["", "SoccerBallSpeed"], exhaust: ["", "MaximumSpeed"] };
  const DEFAULT_SPEED = { bullets: 2000, bombs: 2000, rocket: 3000, powerb: 2000, exhaust: 3000 };
  // A ship, flown with the arrow keys or WASD, moving as the game moves it (oss-sim world.rs, fixed.rs):
  // each second thrust t adds t*10 px/s to its speed, which tops out at InitialSpeed/10 px/s, and it
  // turns InitialRotation/400 of a circle; it shows the nearest of its 40 headings (0 = up, clockwise).
  // While thrusting it leaves exhaust, a puff every 1/12 s playing 19 frames in 0.3 s.
  SPEED_KEY.ship = ["", "InitialSpeed"];
  DEFAULT_SPEED.ship = 2010;
  const SHIP_DEFAULTS = { InitialThrust: 15, InitialRotation: 200 };
  const FLY_KEYS = { arrowleft: "left", a: "left", arrowright: "right", d: "right", arrowup: "fwd", w: "fwd", arrowdown: "back", s: "back" };
  function shots(kind) {
    if (kind === "bullets") return [
      ...[0, 1, 2, 3].map((l) => ({ label: `Level ${l + 1}`, first: l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" })),
      ...[0, 1, 2, 3].map((l) => ({ label: `Bouncing level ${l + 1}`, first: 20 + l * 4, n: 4, dur: 0.15, w: 5, boom: "explode0" }))];
    // The rocket's trail plays all 26 frames per puff; a ship's exhaust only the first row's 19.
    if (kind === "rocket") return [{ label: "Rocket", trail: true, w: 24, frames: 26, every: 1000 / 30 }];
    if (kind === "ship") return [{ label: "Fly it", pilot: true }];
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
      el("div", { class: "akstage" }, el("canvas", { id: "akstage", "aria-label": "The shot at the game's own size" }), el("p", { class: "akflyhint", id: "akflyhint", hidden: "" })),
      el("div", { class: "akctl" },
        el("label", { id: "akshotbox" }, "Shot ", el("select", { id: "akshot", "data-dd": "" })),
        el("label", { id: "akshipbox", hidden: "" }, el("span", { id: "akshiplabel" }, "Fired by "), el("select", { id: "akship", "data-dd": "" }, ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })))),
        el("label", { class: "akspeedbox", title: "Pixels per 10 seconds, as the arena's setting gives it" },
          el("span", null, el("span", { id: "akspeedname" }, "Speed"), " ", el("b", { id: "akspeedval" })),
          el("input", { id: "akspeed", type: "range", min: "200", max: "10000", step: "10" })),
        el("button", { type: "button", class: "small ghost", id: "akz1", "aria-pressed": "true", title: "One game pixel to one screen pixel, as pilots see it" }, "1×"),
        el("button", { type: "button", class: "small ghost", id: "akz2", "aria-pressed": "false" }, "2×"),
        el("button", { type: "button", class: "small", id: "akagain" }, "Fire again")),
      el("p", { class: "dim small", id: "akmsg", role: "status" }),
      el("div", { class: "akfoot" }, el("button", { type: "button", class: "ghost", id: "akclose" }, "Close")));
    document.body.append(dlg);
    const q = (id) => dlg.querySelector("#" + id);
    q("akshot").addEventListener("change", fire);
    q("akspeed").addEventListener("input", () => { q("akspeedval").textContent = q("akspeed").value; });
    // A flown ship keeps flying when its speed or settings change; a shot fires again.
    const retune = () => {
      const p = run?.shot;
      if (!p?.pilot) { fire(); return; }
      p.pxs = Math.max(100, Math.min(20000, Number(q("akspeed").value) || run.defaultSpeed)) / 10;
      p.thrust = shipSetting("InitialThrust"); p.turn = shipSetting("InitialRotation");
    };
    q("akspeed").addEventListener("change", retune);
    q("akship").addEventListener("change", () => { fillSpeed(); retune(); });
    q("akagain").addEventListener("click", fire);
    for (const [id, z] of [["akz1", 1], ["akz2", 2]]) q(id).addEventListener("click", () => {
      if (run) run.zoom = z;
      q("akz1").setAttribute("aria-pressed", String(z === 1)); q("akz2").setAttribute("aria-pressed", String(z === 2));
    });
    q("akclose").addEventListener("click", () => dlg.close());
    // Flying a ship: the keys steer while the space has focus (click it); in the controls they do their own jobs.
    const stage = q("akstage");
    stage.tabIndex = 0;
    stage.addEventListener("pointerdown", () => stage.focus());
    const key = (e, down) => {
      const k = FLY_KEYS[e.key.toLowerCase()];
      if (!k || run?.kind !== "ship" || e.target !== stage || e.metaKey || e.ctrlKey || e.altKey) return;
      e.preventDefault();
      if (down) run.keys.add(k); else run.keys.delete(k);
      showHint();
    };
    stage.addEventListener("keydown", (e) => key(e, true));
    stage.addEventListener("keyup", (e) => key(e, false));
    stage.addEventListener("blur", () => { run?.keys?.clear(); showHint(); });
    stage.addEventListener("focus", showHint);
    // "close" arrives a moment later; if the window was opened again meanwhile, that run stays.
    dlg.addEventListener("close", () => { if (dlg.open) return; if (run) cancelAnimationFrame(run.raf); run = null; });
    window.Dropdown?.enhance(q("akshot")); window.Dropdown?.enhance(q("akship"));
    return dlg;
  }
  const $d = (id) => dlg.querySelector("#" + id);
  function showHint() {
    const h = $d("akflyhint"), on = run?.kind === "ship";
    h.hidden = !on || document.activeElement === $d("akstage");
    h.textContent = "Click here, then fly with the arrow keys or WASD";
  }
  /** A ship's setting from the arena (speedFor), else the game's default. */
  function shipSetting(key) {
    const v = run.speedFor?.(SHIPS[(Number($d("akship").value) || 1) - 1], key);
    return v || SHIP_DEFAULTS[key];
  }

  function fillSpeed() {
    const [section, key] = SPEED_KEY[run.kind];
    const ship = SHIPS[(Number($d("akship").value) || 1) - 1];
    const v = run.speedFor?.(section || ship, key);
    $d("akspeed").value = String(v || run.defaultSpeed);
    $d("akspeedval").textContent = $d("akspeed").value;
    $d("akspeed").title = v ? `${section ? "" : ship + "'s "}${key} in this arena` : `${key} isn't set here, so this starts at ${run.defaultSpeed}`;
  }

  /** The shot that plays sheet row `row` of `kind` (its first level when it's a row of levels), else 0. */
  function shotFor(kind, row) {
    const per = CELLS[kind]?.[2], i = row == null || !per ? -1 : shots(kind).findIndex((s) => s.first === row * per);
    return Math.max(0, i);
  }
  /**
   * Opens Watch it fly. opts: { title, kind, sheetUrl (or sheet: a picture already loaded), boomUrl(name), speedFor?(section, key),
   * row? }. It opens on the shot of sheet row `row`, else the type picked in the opened card (picked()), else the first.
   */
  async function watch(opts) {
    dialog();
    $d("akflytitle").textContent = `${opts.title}: watch it fly`;
    const list = shots(opts.kind);
    $d("akshot").replaceChildren(...list.map((s, i) => el("option", { value: String(i), text: s.label })));
    $d("akshot").value = String(shotFor(opts.kind, opts.row ?? picked(opts.kind)));
    $d("akshotbox").hidden = list.length < 2;
    const ship = opts.kind === "ship";
    $d("akshipbox").hidden = !opts.speedFor || opts.kind === "rocket";
    $d("akshiplabel").textContent = ship ? "Flies like the arena's " : "Fired by ";
    $d("akspeedname").textContent = ship ? "Top speed" : "Speed";
    $d("akagain").textContent = ship ? "Start over" : "Fire again";
    if (opts.ship) $d("akship").value = String(opts.ship);
    dlg.classList.toggle("akpilot", ship);
    run = { kind: opts.kind, speedFor: opts.speedFor, defaultSpeed: DEFAULT_SPEED[opts.kind] ?? 2000, sheet: null, booms: {}, shot: null, zoom: run?.zoom ?? 1, raf: 0, keys: new Set() };
    fillSpeed();
    $d("akmsg").textContent = "";
    dlg.showModal();
    showHint();
    if (ship) $d("akstage").focus();
    try {
      const mine = run;
      const names = [...new Set(list.map((s) => s.boom ?? (s.pilot ? "exhaust" : null)).filter(Boolean))];
      const [sheet, ...booms] = await Promise.all([opts.sheet ?? load(opts.sheetUrl), ...names.map((n) => load(opts.boomUrl(n)))]);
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
    if (s.pilot) {
      // starts in the middle, nose up, still
      Object.assign(run.shot, { x: null, y: null, vx: 0, vy: 0, rot: 0, thrust: shipSetting("InitialThrust"), turn: shipSetting("InitialRotation") });
      $d("akmsg").textContent = `Thrust ${run.shot.thrust}, rotation ${run.shot.turn} (${+(run.shot.turn / 400).toFixed(2)} of a turn a second)${run.speedFor ? "" : ", the game's defaults"}. 1× is one game pixel to one screen pixel, as pilots see it.`;
    }
  }

  /** One frame of a flown ship: steer, thrust, cap the speed, move (wrapping round the space), exhaust, then the ship. */
  function flyShip(g, s, now, W, H) {
    const dt = Math.min(0.05, (now - s.last) / 1000); s.last = now;
    const k = run.keys, sheet = run.sheet, fw = sheet.width / 10, fh = sheet.height / 4;
    if (s.x == null) { s.x = W / 2; s.y = H / 2; }
    const turn = s.turn / 400;
    if (k.has("left")) s.rot -= turn * dt;
    if (k.has("right")) s.rot += turn * dt;
    s.rot = ((s.rot % 1) + 1) % 1;
    const heading = Math.floor(s.rot * 40 + 1e-9) % 40, ang = (heading / 40) * Math.PI * 2;
    const dx = Math.sin(ang), dy = -Math.cos(ang);
    const thrusting = k.has("fwd") ? 1 : k.has("back") ? -1 : 0;
    if (thrusting) { s.vx += dx * s.thrust * 10 * thrusting * dt; s.vy += dy * s.thrust * 10 * thrusting * dt; }
    const v = Math.hypot(s.vx, s.vy);
    if (v > s.pxs) { s.vx *= s.pxs / v; s.vy *= s.pxs / v; }
    s.x = (((s.x + s.vx * dt) % W) + W) % W; s.y = (((s.y + s.vy * dt) % H) + H) % H;
    const ex = run.booms.exhaust;
    if (ex) {
      if (thrusting && (!s.puffs.length || now - s.puffs[s.puffs.length - 1].at > 1000 / 12))
        s.puffs.push({ x: s.x - dx * thrusting * fw * 0.45, y: s.y - dy * thrusting * fh * 0.45, at: now });
      s.puffs = s.puffs.filter((p) => now - p.at < 300);
      const cols = Math.max(1, Math.round(ex.width / 16)), n = Math.min(19, cols * Math.max(1, Math.round(ex.height / 16)));
      for (const p of s.puffs) {
        const f = Math.min(n - 1, Math.floor(((now - p.at) / 300) * n));
        g.drawImage(ex, (f % cols) * 16, Math.floor(f / cols) * 16, 16, 16, Math.round(p.x) - 8, Math.round(p.y) - 8, 16, 16);
      }
    }
    // the ship, and its copies across an edge it is crossing
    for (const ox of [0, -W, W]) for (const oy of [0, -H, H]) {
      const x = Math.round(s.x + ox - fw / 2), y = Math.round(s.y + oy - fh / 2);
      if (x > W || y > H || x + fw < 0 || y + fh < 0) continue;
      g.drawImage(sheet, (heading % 10) * fw, Math.floor(heading / 10) * fh, fw, fh, x, y, fw, fh);
    }
    $d("akspeedval").textContent = `${$d("akspeed").value} · now ${Math.round(Math.hypot(s.vx, s.vy) * 10)}`;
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
    if (s?.pilot) flyShip(g, s, now, W, H);
    else if (s?.trail) {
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
    engyfont: { w: 16, h: 24, cols: 10, digits: true, cells: Array.from({ length: 10 }, (_, d) => ({ group: "Digits", name: `Digit ${d}`, use: `The energy readout's ${d}.` })) },
    icondoor: { w: 11, h: 13, cols: 12, digits: true, cells: Array.from({ length: 24 }, (_, i) => (i >= 2 && i <= 10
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

  // ---- colour words: "gold and purple", "dark ice blue" -> colours (no drawing, no paid call) ----
  const COLOUR_WORDS = {
    red: [0, 0.8], crimson: [348, 0.8], scarlet: [5, 0.9], orange: [28, 0.9], amber: [40, 0.95], gold: [46, 0.85], golden: [46, 0.85],
    yellow: [56, 0.9], lime: [90, 0.8], toxic: [95, 0.95], green: [125, 0.7], emerald: [145, 0.75], teal: [175, 0.65], cyan: [188, 0.8],
    ice: [195, 0.55], sky: [205, 0.7], blue: [222, 0.75], navy: [228, 0.65], indigo: [250, 0.6], violet: [270, 0.65], purple: [280, 0.65],
    magenta: [305, 0.75], pink: [330, 0.65], rose: [345, 0.55], brown: [25, 0.5], bronze: [32, 0.55], copper: [20, 0.6], rust: [15, 0.65],
    white: [0, 0, 1.25], silver: [210, 0.08, 1.1], grey: [0, 0], gray: [0, 0], black: [0, 0, 0.55], steel: [210, 0.15],
  };
  /** The colours named in `text` ([hue, sat, lightness factor]) and modifiers, or null when it names none. */
  function colourWords(text) {
    const words = String(text).toLowerCase().match(/[a-z]+/g) ?? [];
    const cols = [], mod = { light: 1, sat: 1 };
    for (const w of words) {
      if (COLOUR_WORDS[w]) cols.push(COLOUR_WORDS[w]);
      else if (w === "dark" || w === "darker" || w === "deep") mod.light *= 0.75;
      else if (w === "bright" || w === "light" || w === "glowing" || w === "neon") { mod.light *= 1.2; mod.sat *= 1.15; }
      else if (w === "pale" || w === "muted" || w === "dull" || w === "faded") mod.sat *= 0.55;
    }
    return cols.length ? { cols, mod } : null;
  }
  const hsl2rgb = (h, s, l) => {
    const q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
    const f = (t) => { t = (t + 1) % 1; return t < 1 / 6 ? p + (q - p) * 6 * t : t < 1 / 2 ? q : t < 2 / 3 ? p + (q - p) * (2 / 3 - t) * 6 : p; };
    return [f(h + 1 / 3), f(h), f(h - 1 / 3)].map((v) => Math.round(Math.max(0, Math.min(1, v)) * 255));
  };
  /** Recolours the coloured pixels of `data` to the named colours: one colour throughout, or several by
   *  how light each pixel is (darkest to lightest), keeping every pixel's own lightness and shape. */
  function tint(data, spec) {
    const p = data.data, idx = [];
    for (let i = 0; i < p.length; i += 4) if (p[i + 3] && (p[i] || p[i + 1] || p[i + 2])) idx.push(i);
    const L = (i) => (Math.max(p[i], p[i + 1], p[i + 2]) + Math.min(p[i], p[i + 1], p[i + 2])) / 510;
    const order = idx.map((i) => [i, L(i)]).sort((a, b) => a[1] - b[1]);
    order.forEach(([i, l], n) => {
      const [h, s, lf = 1] = spec.cols[Math.min(spec.cols.length - 1, Math.floor((n / order.length) * spec.cols.length))];
      const rgb = hsl2rgb(h / 360, Math.min(1, s * spec.mod.sat), Math.min(0.97, l * lf * spec.mod.light));
      p[i] = rgb[0]; p[i + 1] = rgb[1]; p[i + 2] = rgb[2];
      if (!p[i] && !p[i + 1] && !p[i + 2]) p[i + 2] = 1; // never pure black: that would turn see-through
    });
    return data;
  }

  // ---- the item icons in layers: a frame and a background shared by every icon of a column, and each
  // icon's own picture on top. The sheet's two empty boxes (cells 48 and 50) are frame + background
  // with nothing in front; the green in them is the background, the rest the frame. ----
  const ICON_FAMILIES = [
    { name: "right column", template: 48, cells: [...Array(30).keys(), 32, 33, 34, 35, 36, 37, 38, 39, 48] },
    { name: "left column", template: 50, cells: [30, 31, 40, 41, 42, 43, 44, 45, 46, 50] },
  ];
  const greenish = (r, g, b) => g > r && g >= b && g > 20;

  function canvasOf(w, h) { return el("canvas", { width: String(w), height: String(h) }); }
  function cloneCanvas(c) { const d = canvasOf(c.width, c.height); d.getContext("2d").drawImage(c, 0, 0); return d; }

  function buildLayers() {
    const m = ced.map, og = ced.original.getContext("2d");
    const cellData = (i) => og.getImageData((i % m.cols) * m.w, Math.floor(i / m.cols) * m.h, m.w, m.h);
    const L = { fams: [], famOf: new Map(), content: [], originalContent: [] };
    ICON_FAMILIES.forEach((f, fi) => {
      const t = cellData(f.template), frame = new ImageData(m.w, m.h), bg = new ImageData(m.w, m.h);
      const frameMask = new Uint8Array(m.w * m.h), bgMask = new Uint8Array(m.w * m.h);
      let x0 = m.w, y0 = m.h, x1 = -1, y1 = -1;
      for (let k = 0; k < m.w * m.h; k++) {
        const r = t.data[k * 4], g = t.data[k * 4 + 1], b = t.data[k * 4 + 2];
        const target = greenish(r, g, b) ? bg : (r || g || b) ? frame : null;
        if (!target) continue;
        target.data.set([r, g, b, 255], k * 4);
        if (target === bg) { bgMask[k] = 1; const x = k % m.w, y = Math.floor(k / m.w); x0 = Math.min(x0, x); y0 = Math.min(y0, y); x1 = Math.max(x1, x); y1 = Math.max(y1, y); }
        else frameMask[k] = 1;
      }
      const fc = canvasOf(m.w, m.h); fc.getContext("2d").putImageData(frame, 0, 0);
      const bc = canvasOf(m.w, m.h); bc.getContext("2d").putImageData(bg, 0, 0);
      L.fams.push({ ...f, frame: fc, bg: bc, frameMask, bgMask, box: { x: x0, y: y0, w: x1 - x0 + 1, h: y1 - y0 + 1 }, originalFrame: cloneCanvas(fc), originalBg: cloneCanvas(bc) });
      for (const i of f.cells) {
        L.famOf.set(i, fi);
        const d = cellData(i), out = new ImageData(m.w, m.h);
        for (let k = 0; k < m.w * m.h; k++) {
          const a = k * 4;
          if (d.data[a] !== t.data[a] || d.data[a + 1] !== t.data[a + 1] || d.data[a + 2] !== t.data[a + 2]) out.data.set([d.data[a], d.data[a + 1], d.data[a + 2], 255], a);
        }
        const c = canvasOf(m.w, m.h); c.getContext("2d").putImageData(out, 0, 0);
        L.content[i] = c; L.originalContent[i] = cloneCanvas(c);
      }
    });
    ced.layers = L;
  }

  /** Redraws an icon from its layers: background, frame, then its own picture. */
  function compose(i) {
    const m = ced.map, L = ced.layers, f = L.fams[L.famOf.get(i)], g = ced.sheet.getContext("2d");
    const x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h;
    g.clearRect(x, y, m.w, m.h); g.fillStyle = "#000"; g.fillRect(x, y, m.w, m.h);
    g.drawImage(f.bg, x, y); g.drawImage(f.frame, x, y); g.drawImage(L.content[i], x, y);
  }
  function composeFamily(fi) { for (const i of ced.layers.fams[fi].cells) { compose(i); ced.changed.add(i); } }

  /** Keeps only the pixels of `c` inside `mask` (a part must stay in its place). */
  function maskTo(c, mask) {
    const g = c.getContext("2d"), d = g.getImageData(0, 0, c.width, c.height);
    for (let k = 0; k < mask.length; k++) if (!mask[k]) d.data[k * 4 + 3] = 0;
    g.putImageData(d, 0, 0); return c;
  }
  /** `img` drawn into a w x h canvas: fitted (kept whole, centred) or stretched to fill. */
  function placed(img, w, h, fill) {
    const c = canvasOf(w, h), g = c.getContext("2d"); g.imageSmoothingEnabled = false;
    if (fill) g.drawImage(img, 0, 0, w, h);
    else {
      const s = Math.min(w / img.width, h / img.height), dw = Math.max(1, Math.round(img.width * s)), dh = Math.max(1, Math.round(img.height * s));
      g.drawImage(img, (w - dw) >> 1, (h - dh) >> 1, dw, dh);
    }
    // black is see-through in this art
    const d = g.getImageData(0, 0, w, h);
    for (let k = 0; k < d.data.length; k += 4) if (!d.data[k] && !d.data[k + 1] && !d.data[k + 2]) d.data[k + 3] = 0;
    g.putImageData(d, 0, 0);
    return c;
  }

  // What the selected layer is, for the cell picked: "contents" (this icon), "background", "frame";
  // for digit sheets "digits" (all at once) or "digit" (this one); else the cell.
  const layered = () => !!(ced?.layers && ced.layers.famOf.has(ced.pick));
  function layerTarget() {
    const m = ced.map, L = ced.layers;
    if (m.digits) return { kind: ced.scope === "one" ? "digit" : "digits", w: m.w, h: m.h };
    if (!layered()) return { kind: "cell" };
    const fi = L.famOf.get(ced.pick), f = L.fams[fi];
    if (ced.layer === "background") return { kind: "background", fi, f, w: f.box.w, h: f.box.h };
    if (ced.layer === "frame") return { kind: "frame", fi, f, w: m.w, h: m.h };
    return { kind: "contents", fi, f, w: f.box.w, h: f.box.h };
  }

  // ---- digits: their shapes are locked (the original sheet's), only how they're filled changes ----
  const digitCells = () => ced.map.cells.map((_, i) => i);
  /** Fills cell i's original digit shape with `tex` (a cell-sized picture), keeping its shading. */
  function fillGlyph(i, tex) {
    const m = ced.map, x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h;
    const orig = ced.original.getContext("2d").getImageData(x, y, m.w, m.h).data;
    const t = tex.getContext("2d").getImageData(0, 0, m.w, m.h).data;
    const g = ced.sheet.getContext("2d"), out = g.createImageData(m.w, m.h);
    const lum = (a) => (Math.max(orig[a], orig[a + 1], orig[a + 2]) + Math.min(orig[a], orig[a + 1], orig[a + 2])) / 510;
    let sum = 0, n = 0;
    for (let a = 0; a < orig.length; a += 4) if (orig[a] || orig[a + 1] || orig[a + 2]) { sum += lum(a); n++; }
    const mean = n ? sum / n : 1;
    for (let a = 0; a < orig.length; a += 4) {
      out.data[a + 3] = 255;
      if (!(orig[a] || orig[a + 1] || orig[a + 2])) continue; // outside the digit: stays black (see-through)
      const k = Math.min(1.6, Math.max(0.35, lum(a) / mean));
      // where the drawing is see-through, the digit keeps its own colour
      const src = t[a + 3] ? [t[a], t[a + 1], t[a + 2]] : [orig[a], orig[a + 1], orig[a + 2]];
      for (let c = 0; c < 3; c++) out.data[a + c] = Math.min(255, Math.round(src[c] * (t[a + 3] ? k : 1)));
      if (!out.data[a] && !out.data[a + 1] && !out.data[a + 2]) out.data[a + 2] = 1;
    }
    g.putImageData(out, x, y);
    ced.changed.add(i);
  }
  function fillDigits(img, cells) {
    const tex = placed(img, ced.map.w, ced.map.h, true);
    // see-through picture pixels would leave holes; fill them from the picture's average colour
    const g = tex.getContext("2d"), d = g.getImageData(0, 0, tex.width, tex.height);
    let r = 0, gg = 0, b = 0, n = 0;
    for (let a = 0; a < d.data.length; a += 4) if (d.data[a + 3]) { r += d.data[a]; gg += d.data[a + 1]; b += d.data[a + 2]; n++; }
    if (n) for (let a = 0; a < d.data.length; a += 4) if (!d.data[a + 3]) d.data.set([r / n, gg / n, b / n, 255], a);
    g.putImageData(d, 0, 0);
    for (const i of cells) fillGlyph(i, tex);
  }

  /** Puts a picture (an upload or a drawing) into the selected layer or cell. */
  function putPicture(img, label) {
    const m = ced.map, t = layerTarget();
    if (t.kind === "digits" || t.kind === "digit") {
      fillDigits(img, t.kind === "digits" ? digitCells() : [ced.pick]);
      refreshKeyed(); renderCells(); cellNote(label); return;
    }
    if (t.kind === "cell") { putInCell(ced.pick, img); return; }
    if (t.kind === "contents") {
      const c = canvasOf(m.w, m.h); c.getContext("2d").drawImage(placed(img, t.w, t.h, false), t.f.box.x, t.f.box.y);
      ced.layers.content[ced.pick] = c; compose(ced.pick); ced.changed.add(ced.pick);
    } else if (t.kind === "background") {
      const c = canvasOf(m.w, m.h); c.getContext("2d").drawImage(placed(img, t.w, t.h, true), t.f.box.x, t.f.box.y);
      t.f.bg = maskTo(c, t.f.bgMask); composeFamily(t.fi);
    } else {
      t.f.frame = maskTo(placed(img, m.w, m.h, true), t.f.frameMask); composeFamily(t.fi);
    }
    refreshKeyed(); renderCells(); cellNote(label);
  }

  /** Applies a pixel operation (recolour, tint) to the selected layer or cell. */
  function recolourTarget(op, label) {
    const m = ced.map, t = layerTarget();
    const apply = (c) => { const g = c.getContext("2d"); g.putImageData(op(g.getImageData(0, 0, c.width, c.height)), 0, 0); };
    if (t.kind === "cell" || t.kind === "digit" || t.kind === "digits") {
      for (const i of t.kind === "digits" ? digitCells() : [ced.pick]) {
        const x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h, g = ced.sheet.getContext("2d");
        g.putImageData(op(g.getImageData(x, y, m.w, m.h)), x, y); ced.changed.add(i);
      }
    } else if (t.kind === "contents") { apply(ced.layers.content[ced.pick]); compose(ced.pick); ced.changed.add(ced.pick); }
    else if (t.kind === "background") { apply(t.f.bg); composeFamily(t.fi); }
    else { apply(t.f.frame); composeFamily(t.fi); }
    refreshKeyed(); renderCells(); cellNote(label);
  }

  function resetTarget() {
    const t = layerTarget();
    if (t.kind === "digits") {
      const g = ced.sheet.getContext("2d"); g.clearRect(0, 0, ced.sheet.width, ced.sheet.height); g.drawImage(ced.original, 0, 0);
      ced.changed.clear(); refreshKeyed(); renderCells(); cellNote("All digits put back as they were."); return;
    }
    if (t.kind === "cell" || t.kind === "digit") { resetCell(ced.pick); return; }
    if (t.kind === "contents") { ced.layers.content[ced.pick] = cloneCanvas(ced.layers.originalContent[ced.pick]); compose(ced.pick); }
    else if (t.kind === "background") { t.f.bg = cloneCanvas(t.f.originalBg); composeFamily(t.fi); }
    else { t.f.frame = cloneCanvas(t.f.originalFrame); composeFamily(t.fi); }
    refreshKeyed(); renderCells(); cellNote("Put back as it was.");
  }

  async function drawPicture(prompt) {
    const t = layerTarget(), m = ced.map;
    if (!ced.pictureUrl) { cellNote("Drawing isn't available here.", false); return; }
    // Digits: a fill for their locked shapes (drawn edge to edge); a cell: a picture in it; a layer: that part.
    const req = t.kind === "digits" || t.kind === "digit" ? { layer: "background", width: m.w, height: m.h }
      : t.kind === "cell" ? { layer: "contents", width: m.w, height: m.h } : { layer: t.kind, width: t.w, height: t.h };
    cellNote("");
    const pop = busy(`Drawing: ${prompt}`, "usually 10–40 s");
    try {
      const r = await fetch(ced.pictureUrl, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json", "X-Requested-With": "dare-arena" }, body: JSON.stringify({ ...req, prompt }), signal: pop.signal });
      const body = await r.json().catch(() => ({}));
      if (!r.ok || !body.ok || !body.sheet) throw new Error(body.message || "Couldn't draw that.");
      const img = await createImageBitmap(new Blob([Uint8Array.from(atob(body.sheet), (ch) => ch.charCodeAt(0))]));
      if (ced) return img;
    } catch (e) { cellNote(aborted(e) ? "Cancelled." : e.message, aborted(e)); }
    finally { pop.done(); }
    return null;
  }

  let cdlg = null, ced = null; // the cell editor and its state
  // The editors' own buttons (Add to Armory, Use on this arena...): closing with changes runs the Armory one.
  const armoryButton = (acts) => { const bs = [...acts.querySelectorAll("button")]; return bs.find((b) => /armory/i.test(b.textContent)) ?? bs.find((b) => b.classList.contains("hot")) ?? bs[0]; };
  const saveAction = (acts) => { armoryButton(acts)?.click(); };
  const saveLabelOf = (acts) => { const b = armoryButton(acts); return b && !/armory/i.test(b.textContent) ? b.textContent : "Save to Armory"; };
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
      // Add to Armory keeps: the entire sheet, or just the icons changed (armory-icons.js)
      el("fieldset", { class: "akkeep", id: "akcellkeep", hidden: "" }),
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
      try { putPicture(await createImageBitmap(f), `${f.name} put in.`); }
      catch { cellNote("That file isn't a picture the browser can read.", false); }
    });
    cdlg.addEventListener("close", () => { if (!cdlg.open) ced = null; });
    // changed cells not yet saved: closing asks (Save runs the window's Armory action, else its main one)
    guardDraft(cdlg, { dirty: () => !!(ced && ced.changed.size && !ced.saved), save: () => saveAction(cdlg.querySelector("#akcellacts")),
      get saveLabel() { return saveLabelOf(cdlg.querySelector("#akcellacts")); } });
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

  function putInCell(i, img) {
    const m = ced.map, x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h, g = ced.sheet.getContext("2d");
    g.fillStyle = "#000"; g.fillRect(x, y, m.w, m.h);
    g.drawImage(placed(img, m.w, m.h, false), x, y);
    ced.changed.add(i); refreshKeyed(); renderCells();
  }
  function copyCell(from, to) {
    const m = ced.map;
    if (layered() && ced.layers.famOf.has(from)) {
      const c = canvasOf(m.w, m.h); c.getContext("2d").drawImage(ced.layers.content[from], 0, 0);
      ced.layers.content[to] = c; compose(to);
    } else {
      const g = ced.sheet.getContext("2d");
      g.drawImage(ced.sheet, (from % m.cols) * m.w, Math.floor(from / m.cols) * m.h, m.w, m.h, (to % m.cols) * m.w, Math.floor(to / m.cols) * m.h, m.w, m.h);
    }
    ced.changed.add(to); refreshKeyed(); renderCells();
  }
  function resetCell(i) {
    const m = ced.map, x = (i % m.cols) * m.w, y = Math.floor(i / m.cols) * m.h, g = ced.sheet.getContext("2d");
    g.clearRect(x, y, m.w, m.h); g.drawImage(ced.original, x, y, m.w, m.h, x, y, m.w, m.h);
    ced.changed.delete(i); refreshKeyed(); renderCells(); cellNote("Put back as it was.");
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

  function layerPreview(t) {
    const m = ced.map, k = 5;
    const src = t.kind === "background" ? t.f.bg : t.kind === "frame" ? t.f.frame : ced.layers.content[ced.pick];
    const c = canvasOf(m.w * k, m.h * k), g = c.getContext("2d"); g.imageSmoothingEnabled = false;
    g.drawImage(src, 0, 0, c.width, c.height); c.className = "akcellbig";
    return c;
  }

  function renderCellDetail() {
    const m = ced.map, cell = m.cells[ced.pick], box = $c("akcellright"), t = layerTarget();
    const parts = [];
    if (t.kind === "digits" || t.kind === "digit") {
      const tabs = el("div", { class: "aklayers", role: "tablist", "aria-label": "Which digits" }, ...[["all", "All digits"], ["one", `${cell.name} only`]].map(([key, label]) => {
        const b = el("button", { type: "button", role: "tab", "aria-selected": String((ced.scope ?? "all") === key), text: label });
        b.addEventListener("click", () => { ced.scope = key; renderCellDetail(); });
        return b;
      }));
      const big = cellCanvas(ced.pick, Math.max(1, Math.floor(156 / Math.max(m.w, m.h)))); big.className = "akcellbig";
      parts.push(tabs, big, el("p", { class: "dim small", text: "The digits keep their shapes: a prompt or a picture fills them, keeping their shading, and a colour colours them. " + (t.kind === "digits" ? "This styles every digit the same way." : `This styles ${cell.name.toLowerCase()} only.`) }));
    } else if (t.kind !== "cell") {
      const n = t.f.cells.length;
      const tabs = el("div", { class: "aklayers", role: "tablist", "aria-label": "Part of the icon" }, ...[
        ["contents", "Picture", "This icon only"], ["background", "Background", `All ${n} icons of the ${t.f.name}`], ["frame", "Frame", `All ${n} icons of the ${t.f.name}`]].map(([key, label, title]) => {
        const b = el("button", { type: "button", role: "tab", "aria-selected": String(ced.layer === key), title, text: label });
        b.addEventListener("click", () => { ced.layer = key; renderCellDetail(); });
        return b;
      }));
      parts.push(tabs, layerPreview(t),
        el("p", { class: "dim small", text: t.kind === "contents" ? `${cell.name}: ${cell.use}` : `Shared by all ${n} icons of the ${t.f.name}: a change shows on every one.` }));
    } else {
      const big = cellCanvas(ced.pick, Math.max(1, Math.floor(156 / Math.max(m.w, m.h)))); big.className = "akcellbig";
      parts.push(big, el("h4", { text: cell.name }), el("p", { class: "dim small", text: cell.use }));
    }
    const tags = el("div", { class: "akcelltags" }, el("span", { class: "akbadge" + (cell.unused ? "" : " on"), text: cell.unused ? "Never drawn" : cell.group }),
      ced.changed.has(ced.pick) ? el("span", { class: "akbadge arena", text: "Changed" }) : null);
    // Prompt: drawn to size by the generator
    const prompt = el("input", { type: "text", maxlength: "300", placeholder: t.kind === "digits" || t.kind === "digit" ? "e.g. molten lava, chrome" : t.kind === "background" ? "e.g. dark steel plates" : t.kind === "frame" ? "e.g. gold riveted border" : "e.g. a golden key", "aria-label": "Describe what to draw" });
    const draw = el("button", { type: "button", class: "small", text: "Draw" });
    draw.addEventListener("click", async () => {
      const v = prompt.value.trim();
      if (!v) { cellNote("Describe what to draw.", false); return; }
      const img = await drawPicture(v);
      if (img && ced) putPicture(img, `Drawn: ${v}`);
    });
    prompt.addEventListener("keydown", (e) => { if (e.key === "Enter") draw.click(); });
    // Colour: by words, or round the wheel
    const words = el("input", { type: "text", maxlength: "80", placeholder: "e.g. gold and purple", "aria-label": "Colours to use" });
    const colour = el("button", { type: "button", class: "small", text: "Colour" });
    colour.addEventListener("click", () => {
      const spec = colourWords(words.value);
      if (!spec) { cellNote("Name a colour or two, like gold, ice blue or toxic green.", false); return; }
      recolourTarget((d) => tint(d, spec), `Coloured ${words.value.trim()}.`);
    });
    words.addEventListener("keydown", (e) => { if (e.key === "Enter") colour.click(); });
    const hue = el("input", { type: "range", min: "0", max: "359", step: "1", value: "120", "aria-label": "Shift round the colour wheel" });
    const shift = el("button", { type: "button", class: "small ghost", text: "Shift" });
    shift.addEventListener("click", () => recolourTarget((d) => hueShift(d, Number(hue.value)), "Colours shifted."));
    const up = el("button", { type: "button", class: "small", text: "Upload…" });
    up.addEventListener("click", () => $c("akcellfile").click());
    const reset = el("button", { type: "button", class: "small ghost", text: "Reset" });
    reset.addEventListener("click", resetTarget);
    const ops = el("div", { class: "akcellops" }, up, reset);
    if (t.kind === "cell" || t.kind === "contents") {
      const from = el("select", { "data-dd": "", "aria-label": "Copy another cell's picture here" }, el("option", { value: "", text: "Copy from…" }),
        ...m.cells.map((c, i) => (i === ced.pick ? null : el("option", { value: String(i), text: c.name + (c.unused ? " (never drawn)" : "") }))).filter(Boolean));
      from.addEventListener("change", () => { if (from.value !== "") { const i = Number(from.value); copyCell(i, ced.pick); cellNote(`${m.cells[i].name} copied here.`); } });
      ops.insertBefore(from, reset);
      queueMicrotask(() => window.Dropdown?.enhance(from));
    }
    box.replaceChildren(...parts, tags,
      el("div", { class: "akcellrow" }, el("span", { class: "dim small", text: "Prompt" }), prompt, draw),
      el("div", { class: "akcellrow" }, el("span", { class: "dim small", text: "Colour" }), words, colour),
      el("div", { class: "akcellrow" }, el("span", { class: "dim small", text: "Shift" }), hue, shift),
      ops);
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

  // ---- what Add to Armory keeps: the entire sheet, or just the icons changed ----
  /** The icons a single-icon save keeps: the ones changed here, and those of the item being edited. */
  const keptCells = () => [...new Set([...ced.keep, ...ced.changed])].sort((a, b) => a - b);
  const offersKeep = () => !!(ced?.keepsChoice && window.ArmoryIcons?.holdsCells(ced.kind));
  /** The sheet as it will be saved for `save` ("sheet" or "icons"), as PNG bytes. */
  async function savedBytes(save) {
    if (save === "icons") {
      const Icons = window.ArmoryIcons, g = ced.sheet.getContext("2d"), w = ced.sheet.width, h = ced.sheet.height;
      return Icons.pngOf(Icons.keepCells(g.getImageData(0, 0, w, h).data, w, Icons.gridOf(ced.kind), keptCells()), w, h);
    }
    const blob = await new Promise((done) => ced.sheet.toBlob(done, "image/png"));
    return new Uint8Array(await blob.arrayBuffer());
  }
  function keepArt(save) {
    const m = ced.map;
    if (save === "sheet") {
      const c = canvasOf(Math.round(ced.sheet.width / 2), Math.round(ced.sheet.height / 2)), g = c.getContext("2d");
      g.fillStyle = "#000"; g.fillRect(0, 0, c.width, c.height); g.drawImage(ced.keyed, 0, 0, c.width, c.height);
      return c;
    }
    const cells = keptCells(), shown = cells.slice(0, 8), k = shown.length <= 3 ? 2 : 1, gap = 3;
    const c = canvasOf(Math.max(1, shown.length * (m.w * k + gap) - gap), m.h * k), g = c.getContext("2d"); g.imageSmoothingEnabled = false;
    shown.forEach((i, n) => g.drawImage(ced.keyed, (i % m.cols) * m.w, Math.floor(i / m.cols) * m.h, m.w, m.h, n * (m.w * k + gap), 0, m.w * k, m.h * k));
    return c;
  }
  function renderKeep() {
    const box = $c("akcellkeep");
    box.hidden = !offersKeep();
    if (box.hidden) return;
    const cells = keptCells(), names = ced.map.cells.map((c) => c.name), Icons = window.ArmoryIcons;
    // just the icons changed, until the pilot picks (and only once there are some)
    if (!ced.saveChosen) ced.save = cells.length ? "icons" : "sheet";
    const what = Icons.describe(cells, names);
    const opt = (save, title, line, off) => {
      const input = el("input", { type: "radio", name: "akkeep", value: save });
      input.checked = ced.save === save; input.disabled = off;
      input.addEventListener("change", () => { ced.save = save; ced.saveChosen = true; renderKeep(); });
      return el("label", { class: "akkeepopt" + (ced.save === save ? " on" : "") + (off ? " off" : "") },
        input, el("span", { class: "akkeepart" }, keepArt(save)),
        el("span", { class: "akkeepwords" }, el("b", { text: title }), el("span", { class: "dim small", text: line })));
    };
    box.replaceChildren(el("legend", { class: "small", text: "Add to Armory keeps" }),
      opt("icons", cells.length ? (cells.length === 1 ? `Just this icon: ${what}` : `Just these ${what}`) : "Just the icons you change",
        cells.length ? "Worn over whatever icons you use: only these change in the game." : "Change an icon first.", !cells.length),
      opt("sheet", `The entire sheet (${ced.map.cells.length} icons)`, "All of them as shown here. Wearing it replaces your whole icons sheet.", false));
  }

  function renderCells() {
    renderCellGrid(); renderCellDetail(); renderHud(); renderKeep();
    $c("akcellcount").textContent = ced.changed.size ? `${ced.changed.size} changed` : "";
    for (const b of $c("akcellacts").querySelectorAll("button")) b.disabled = !ced.changed.size;
  }

  /**
   * Opens the cell editor. opts: { kind, title, sheetUrl, name, doorUrl?, pictureUrl?, actions: [{ label,
   * primary?, keeps?, run(bytes, name, { cells }) -> Promise<string> }], done?(note) }. Each action gets the
   * edited sheet as PNG bytes. An action with `keeps` (Add to Armory) follows the pilot's choice for an
   * icons sheet: the entire sheet (cells undefined), or just the icons changed (only those cells kept in
   * the picture, and `cells` lists them). patch: { url, cells } opens a single-icon item over the sheet
   * at sheetUrl, so saving its icons again keeps them. pictureUrl draws a part from a description
   * ({prompt, width, height, layer}).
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
          const icons = a.keeps && offersKeep() && ced.save === "icons", cells = icons ? keptCells() : undefined;
          let name = $c("akcellname").value.trim() || opts.name;
          if (icons && !opts.patch && name === opts.name) name = window.ArmoryIcons.suggestName(cells, ced.map.cells.map((c) => c.name));
          const note = await a.run(await savedBytes(icons ? "icons" : "sheet"), name, { cells });
          ced.saved = true; cdlg.close(); opts.done?.(note);
        } catch (e) { cellNote(e.message || "Couldn't save it.", false); for (const x of $c("akcellacts").querySelectorAll("button")) x.disabled = false; }
      });
      return b;
    }));
    cdlg.showModal();
    try {
      const r = await fetch(opts.sheetUrl, { credentials: "same-origin" });
      if (!r.ok) throw new Error("Couldn't load the picture.");
      const bmp = await createImageBitmap(await r.blob());
      const sheet = canvasOf(bmp.width, bmp.height); sheet.getContext("2d").drawImage(bmp, 0, 0);
      const original = canvasOf(bmp.width, bmp.height); original.getContext("2d").drawImage(bmp, 0, 0);
      const door = opts.doorUrl ? await load(opts.doorUrl).catch(() => null) : null;
      // a single-icon item being edited: its icons over the sheet, kept again when saved as icons
      const keep = opts.patch?.cells ?? [];
      if (keep.length) {
        const Icons = window.ArmoryIcons, grid = Icons.gridOf(opts.kind), p = await Icons.rgbaOf(opts.patch.url);
        for (const c of [sheet, original]) {
          const g = c.getContext("2d"), d = g.getImageData(0, 0, c.width, c.height);
          Icons.copyCells(d.data, p.rgba, c.width, grid, keep); g.putImageData(d, 0, 0);
        }
      }
      ced = { map: m, kind: opts.kind, sheet, original, keyed: keyBlack(sheet), door, pick: keep.length ? keep[0] : m.cells.findIndex((c) => !c.unused), changed: new Set(), layer: "contents", scope: "all", pictureUrl: opts.pictureUrl,
        keep: new Set(keep), keepsChoice: opts.actions.some((a) => a.keeps), save: "icons" };
      if (opts.kind === "icons" && bmp.width === 234 && bmp.height === 144) buildLayers();
      cellNote("");
      renderCells();
    } catch (e) { cellNote(e.message, false); }
  }

  // ---- how a prompt is read: Draw it as (graphics.Look on the ship service; "creative" for ships) ----
  // What I describe (Start clean): the pilot's subject drawn as described ("a white cat" is a white
  // cat), kept whole in every row. A bomb / a spaceship... (Keep the game's look): the description
  // shapes the sheet's own thing, each row styled as the stock rows are; a ship in the stock ships'
  // style. Use a reference is a separate choice on top of either (guideChoice; in the type editor, a
  // checkbox over one of the pilot's own pictures), and so is the palette.
  const LOOKS = [
    ["clean", "What I describe", "Draws just what you describe: \"a white cat\" is a white cat"],
    ["game", "The game's look", "Drawn as the game's own, each row styled like the stock ones (EMP crackle, bounce halo, level colours)"],
  ];
  // "The game's look" in words for the kind: what the description is drawn as.
  const DRAW_AS = { ship: "A spaceship", bullets: "A bullet", bombs: "A bomb", mines: "A mine", shrapnel: "Shrapnel", prizes: "A prize",
    powerb: "A powerball", flag: "A flag", shield: "A shield", super: "A power-up ring", warppnt: "A warp point", goal: "A goal tile", wall: "A wall brick" };
  const drawAs = (kind) => [LOOKS[0], ["game", DRAW_AS[kind] ?? LOOKS[1][1], kind === "ship"
    ? "A spaceship in the game's own style, shaped by your description" : LOOKS[1][2]]];
  // Sheets a drawing is kept whole in (Start clean makes sense): the sprite sheets, not effects or rocks.
  const LOOKABLE = new Set(["bullets", "bombs", "mines", "shrapnel", "prizes", "powerb", "flag", "shield", "super", "warppnt", "goal", "wall"]);
  const takesLook = (kind) => LOOKABLE.has(kind);

  /** One row of toggle buttons, exactly one pressed: [value, text, title]. */
  function toggles(label, options, picked, pick) {
    const row = el("div", { class: "turnrow", role: "group", "aria-label": label }, el("span", { class: "turnlabel", text: label }));
    for (const [value, text, title] of options) {
      const b = el("button", { type: "button", class: "turnbtn", "aria-pressed": String(value === picked), text });
      if (title) b.title = title;
      b.addEventListener("click", () => {
        for (const o of row.querySelectorAll(".turnbtn")) o.setAttribute("aria-pressed", String(o === b));
        pick(value);
      });
      row.append(b);
    }
    return row;
  }

  // The three ways a prompt is read in the new-picture windows: Make anything (just what's described: "a
  // white cat" is a white cat), New spaceship / New bomb... (the kind's own thing in the game's style,
  // shaped by the words) and Restyle (a picture of the game's or the pilot's redrawn in the words, keeping
  // its shape: PixelLab's edit-image). Restyle shows the picture picker (guideChoice).
  const NOUN = { ship: "spaceship", bullets: "bullet", bombs: "bomb", mines: "mine", shrapnel: "shrapnel", prizes: "prize",
    powerb: "powerball", flag: "flag", shield: "shield", super: "power-up ring", warppnt: "warp point", goal: "goal tile", wall: "wall brick" };
  /**
   * Fills `box` with Make: Make anything (the default), New <kind> (ships and the sprite sheets) and Restyle
   * (when `guide`, from guideChoice, can restyle this kind); hidden when there's only the one way. Switching
   * to Restyle opens guide's picker. Returns () => the request fields: { look } for a sheet; for a ship
   * { creative: true } when making anything.
   */
  function lookChoice(box, kind, guide = null) {
    const ship = isShipKind(kind);
    kind = ship ? "ship" : kind;
    const looks = ship || takesLook(kind);
    const modes = [["anything", "Make anything", "Draws just what you describe: \"a white cat\" is a white cat"]];
    if (looks) modes.push(["new", `New ${NOUN[kind] ?? "one"}`, ship ? "A new spaceship in the game's own style, shaped by your words"
      : `A new ${NOUN[kind] ?? "one"} in the game's own look, each row styled like the stock ones (EMP crackle, bounce halo, level colours)`]);
    if (guide?.canRestyle) modes.push(["restyle", ship ? "Restyle a ship" : `Restyle ${NOUN[kind] ? `a ${NOUN[kind]}` : "one"}`,
      "Pick one of the game's pictures or one of yours and redraw it in your words, keeping its shape"]);
    let mode = "anything";
    box.replaceChildren();
    box.hidden = modes.length < 2;
    guide?.setRestyle(false);
    if (!box.hidden) box.append(toggles("Make", modes, mode, (v) => { mode = v; guide?.setRestyle(v === "restyle"); }));
    return () => {
      if (ship) return mode === "anything" ? { creative: true } : {};
      return looks ? { look: mode === "new" ? "game" : "clean" } : {};
    };
  }

  // ---- the type editor: one type, a whole row of them (EMP, every level) or the whole sheet restyled ----
  // A prompt or an upload goes through the ship service (/graphic with "rows"), which animates it as
  // the rows it lands on; Colour, Shift and Reset are done here. Saved as a new picture, as the cell editor's.
  let tdlg = null, ted = null;
  function typeDialog() {
    if (tdlg) return tdlg;
    tdlg = el("dialog", { class: "akcells aktypedit", "aria-labelledby": "aktetitle" },
      el("div", { class: "akcellhead" }, el("h3", { id: "aktetitle" }), el("span", { class: "dim small", id: "aktecount" })),
      el("div", { class: "akcellbody" },
        el("div", { class: "akcellleft" },
          el("p", { class: "dim small", text: "Pick a type to change just it, a row's name to change every level of it, or the whole sheet." }),
          el("div", { id: "aktegrid" })),
        el("div", { class: "akcellright", id: "akteright" })),
      el("div", { class: "akcellfoot" },
        el("label", null, "Name ", el("input", { id: "aktename", maxlength: "40", autocomplete: "off" })),
        el("span", { id: "akteacts", class: "akcellacts" }),
        el("button", { type: "button", class: "ghost", id: "akteclose" }, "Cancel")),
      el("p", { class: "msg", id: "aktemsg", role: "status" }),
      el("input", { type: "file", id: "aktefile", accept: "image/png,image/bmp,image/gif,.png,.bmp,.gif", hidden: "" }));
    document.body.append(tdlg);
    const q = (id) => tdlg.querySelector("#" + id);
    q("akteclose").addEventListener("click", () => tdlg.close());
    q("aktefile").addEventListener("change", async () => {
      const f = q("aktefile").files[0]; q("aktefile").value = "";
      if (!f || !ted) return;
      let img;
      try { img = await createImageBitmap(f); } catch { typeNote("That file isn't a picture the browser can read.", false); return; }
      await restyle({ mode: "picture", picture: await pngB64(placed(img, Math.min(128, img.width), Math.min(128, img.height), false)) }, `${f.name} put in.`);
    });
    tdlg.addEventListener("close", () => { if (!tdlg.open) ted = null; });
    guardDraft(tdlg, { dirty: () => !!(ted && ted.changed.size && !ted.saved), save: () => saveAction(tdlg.querySelector("#akteacts")),
      get saveLabel() { return saveLabelOf(tdlg.querySelector("#akteacts")); } });
    return tdlg;
  }
  const $t = (id) => tdlg.querySelector("#" + id);
  function typeNote(text, ok = true) { $t("aktemsg").textContent = text; $t("aktemsg").className = "msg " + (ok ? "ok" : "bad"); }
  async function pngB64(canvas) {
    const blob = await new Promise((done) => canvas.toBlob(done, "image/png"));
    return toB64(new Uint8Array(await blob.arrayBuffer()));
  }

  /** What is picked: { rows (sheet rows, null for the whole sheet), name, row (the one shown big and flown) }. */
  function typeSel() {
    const t = ted.t, [label, rows] = t.rows[ted.group], row = rows[Math.min(ted.at, rows.length - 1)];
    const levels = t.cols.map((c) => (/^\d+$/.test(c) ? `level ${c}` : c));
    if (ted.scope === "sheet") return { rows: null, row, name: "The whole sheet", all: t.rows.flatMap(([, r]) => r) };
    if (ted.scope === "row") return { rows, row, name: `${label}: every level`, all: rows };
    const name = label ? `${label} ${levels[ted.at]}` : t.cols[ted.at];
    return { rows: [row], row, name, all: [row] };
  }
  /** The row kinds a pick covers (EMP, Bouncing...), to offer only the decorations that apply. */
  const selLabels = (sel) => new Set(ted.t.rows.filter(([, r]) => r.some((x) => sel.all.includes(x))).map(([l]) => l));
  /** The decorations a pick starts with: a row or type restyled on its own keeps its design (no ring, no
   *  crackle, its own colours); the whole sheet is told apart the way the game's rows are. */
  function decoDefaults() {
    const whole = ted.scope === "sheet", game = ted.look === "game";
    ted.deco = { halo: whole || game, crackle: whole || game, tints: ted.scope !== "type" };
  }

  function refreshTypes() { ted.keyed = keyBlack(ted.sheet); }

  /** Changes the pixels of `rows` (null: the whole sheet) of the working sheet with op(ImageData). */
  function typeOp(rows, op) {
    const g = ted.sheet.getContext("2d"), W = ted.sheet.width, h = ted.t.h;
    for (const [y, hh] of rows ? rows.map((r) => [r * h, h]) : [[0, ted.sheet.height]]) {
      if (y + hh > ted.sheet.height) continue;
      g.putImageData(op(g.getImageData(0, y, W, hh)), 0, y);
    }
  }
  /** `rows` of `from` (a picture of the sheet's size) copied onto the working sheet; null copies all of it. */
  function copyRows(from, rows) {
    const g = ted.sheet.getContext("2d"), W = ted.sheet.width, h = ted.t.h;
    if (!rows) { g.clearRect(0, 0, W, ted.sheet.height); g.drawImage(from, 0, 0); return; }
    for (const r of rows) { g.clearRect(0, r * h, W, h); g.drawImage(from, 0, r * h, W, h, 0, r * h, W, h); }
  }
  function markChanged(sel, on = true) {
    for (const r of sel.rows ?? sel.all) on ? ted.changed.add(r) : ted.changed.delete(r);
  }

  /** Sends the pick to the ship service: a prompt (body.prompt or a batch for another take) or an upload. */
  async function restyle(body, label) {
    const sel = typeSel();
    if (!ted.restyleUrl) { typeNote("Restyling isn't available here.", false); return; }
    // Use a reference: that picture (one frame of it) is restyled in the words (PixelLab's edit-image), then
    // made into the rows picked as Draw it as says.
    const req = { ...ted.fields, ...body, base: await pngB64(ted.sheet), look: ted.look,
      halo: ted.deco.halo, crackle: ted.deco.crackle, tints: ted.deco.tints };
    if (sel.rows) req.rows = sel.rows;
    if (body.mode === "prompt" && !body.batch && ted.useRef && ted.ref) {
      try {
        const frame = guideFrame(await load(ted.ref), ted.kind);
        const blob = await new Promise((done) => frame.toBlob(done, "image/png"));
        req.guide = toB64(new Uint8Array(await blob.arrayBuffer())); req.guideKind = ted.kind;
      } catch { typeNote("Couldn't load that reference.", false); return; }
    }
    const mine = ted, drawing = body.mode === "prompt";
    typeNote("");
    $t("akteright").classList.add("busy");
    const pop = busy(drawing ? `Drawing ${sel.name.toLowerCase()}: ${body.prompt ?? "another take"}` : `Putting it in ${sel.name.toLowerCase()}…`, drawing ? "usually 10–40 s" : "");
    try {
      const r = await fetch(ted.restyleUrl, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json", "X-Requested-With": "dare-arena" }, body: JSON.stringify(req), signal: pop.signal });
      const reply = await r.json().catch(() => ({}));
      if (!r.ok || !reply.ok || !reply.sheet) throw new Error(reply.message || "Couldn't do that.");
      const img = await createImageBitmap(new Blob([Uint8Array.from(atob(reply.sheet), (ch) => ch.charCodeAt(0))]));
      if (ted !== mine) return;
      const c = canvasOf(img.width, img.height); c.getContext("2d").drawImage(img, 0, 0);
      copyRows(c, sel.rows); // only the rows picked: what was changed elsewhere since stays
      markChanged(sel);
      ted.take = drawing ? { batch: reply.batch || null, key: JSON.stringify([ted.scope, ted.group, ted.at]) } : null;
      refreshTypes(); renderTypes(); typeNote(label);
    } catch (e) { if (ted === mine) typeNote(aborted(e) ? "Cancelled." : e.message, aborted(e)); }
    finally { pop.done(); $t("akteright")?.classList.remove("busy"); }
  }

  function renderTypeGrid() {
    const t = ted.t, sel = typeSel(), labelled = t.rows.some(([r]) => r);
    const grid = el("div", { class: "aktypes big akteditgrid", role: "group", "aria-label": "Types" });
    grid.style.gridTemplateColumns = `${labelled ? "auto " : ""}repeat(${t.cols.length}, minmax(26px, max-content))`;
    if (labelled) grid.append(el("span", { class: "akcorner" }));
    for (const c of t.cols) grid.append(el("span", { class: "akcol", text: c }));
    t.rows.forEach(([name, rows], g) => {
      if (labelled) {
        const b = el("button", { type: "button", class: "akrow akrowpick", text: name, title: `Restyle every level of ${name}`, "aria-pressed": String(ted.scope === "row" && ted.group === g) });
        b.addEventListener("click", () => { ted.group = g; ted.at = 0; ted.scope = rows.length > 1 ? "row" : "type"; decoDefaults(); renderTypes(); });
        grid.append(b);
      }
      for (let i = 0; i < t.cols.length; i++) {
        if (i >= rows.length) { grid.append(el("span")); continue; }
        const what = name ? `${name} ${/^\d+$/.test(t.cols[i]) ? "level " : ""}${t.cols[i]}` : t.cols[i];
        const c = el("canvas", { width: "96", height: "96", role: "img", "aria-label": what });
        const a = { ...animOf(ted.keyed, ted.kind, rows[i]), always: true }; chips.set(c, a); drawChip(c, a);
        const inSel = sel.all.includes(rows[i]);
        const b = el("button", { type: "button", class: "akpick" + (inSel && ted.scope !== "type" ? " insel" : "") + (ted.changed.has(rows[i]) ? " changed" : ""),
          title: `Restyle just ${what}`, "aria-pressed": String(ted.scope === "type" && ted.group === g && ted.at === i) }, c);
        b.addEventListener("click", () => { ted.group = g; ted.at = i; ted.scope = "type"; decoDefaults(); renderTypes(); });
        grid.append(b);
      }
    });
    const whole = el("button", { type: "button", class: "small ghost", text: "Whole sheet", "aria-pressed": String(ted.scope === "sheet"), title: "Restyle every type at once" });
    whole.addEventListener("click", () => { ted.scope = "sheet"; decoDefaults(); renderTypes(); });
    $t("aktegrid").replaceChildren(grid, el("div", { class: "akcellops" }, whole));
  }

  function renderTypeDetail() {
    const sel = typeSel(), labels = selLabels(sel), t = ted.t, box = $t("akteright");
    const big = zoom(ted.keyed, ted.kind, sel.row, sel.name);
    const parts = [big, el("h4", { text: sel.name })];
    if (sel.rows === null || sel.all.length > 1) parts.push(el("p", { class: "dim small", text: "One drawing goes on every level of it, the levels told apart as the game's are." }));
    const acts = el("div", { class: "akcellops" });
    if (FLIES.has(ted.kind)) {
      const fly = el("button", { type: "button", class: "small ghost", text: "Watch it fly", title: `${sel.name} at the game's own size and speed` });
      fly.addEventListener("click", () => void watch({ title: ted.title, kind: ted.kind, sheet: ted.keyed, boomUrl: ted.boomUrl, speedFor: ted.speedFor, row: sel.row }));
      acts.append(fly);
    }
    // the scope: this type, its row, or everything
    const scopes = [["type", "This type"]];
    if (t.rows[ted.group][1].length > 1 && t.rows[ted.group][0]) scopes.push(["row", `All of ${t.rows[ted.group][0]}`]);
    scopes.push(["sheet", "Whole sheet"]);
    const tabs = el("div", { class: "aklayers", role: "tablist", "aria-label": "What to change" }, ...scopes.map(([key, label]) => {
      const b = el("button", { type: "button", role: "tab", "aria-selected": String(ted.scope === key), text: label });
      b.addEventListener("click", () => { ted.scope = key; decoDefaults(); renderTypes(); });
      return b;
    }));
    // Prompt, and how it is used
    const prompt = el("input", { type: "text", maxlength: "300", placeholder: "e.g. a white cat, a spear", "aria-label": `Describe ${sel.name.toLowerCase()}` });
    prompt.value = ted.draft ?? "";
    prompt.addEventListener("input", () => { ted.draft = prompt.value; });
    const draw = el("button", { type: "button", class: "small hot", text: "Draw" });
    draw.addEventListener("click", () => {
      const v = prompt.value.trim();
      if (!v) { typeNote("Describe what to draw.", false); return; }
      ted.prompts?.remember(v);
      void restyle({ mode: "prompt", prompt: v }, `Drawn: ${v}`);
    });
    prompt.addEventListener("keydown", (e) => { if (e.key === "Enter") draw.click(); });
    ted.prompts = promptBox(prompt);
    const use = toggles("Draw it as", drawAs(ted.kind), ted.look, (v) => { ted.look = v; decoDefaults(); renderTypes(); });
    const refOn = el("input", { type: "checkbox" }); refOn.checked = !!ted.useRef;
    refOn.addEventListener("change", () => { ted.useRef = refOn.checked; renderTypes(); });
    const refRow = el("div", { class: "turnrow" }, el("label", { class: "akdeco", title: "Start from one of your pictures (or the Default), so it keeps that one's shape" }, refOn, " Use a reference"));
    const lookRows = [use, refRow];
    if (ted.useRef) {
      const pick = el("select", { "data-dd": "", "aria-label": "The picture to start from" }, ...ted.refs.map((r) => el("option", { value: r.url, text: r.name })));
      pick.value = ted.ref; pick.addEventListener("change", () => { ted.ref = pick.value; });
      refRow.append(pick);
    }
    // the decorations that apply to the pick, each optional
    const deco = [];
    const check = (key, text, title) => {
      const input = el("input", { type: "checkbox" }); input.checked = ted.deco[key];
      input.addEventListener("change", () => { ted.deco[key] = input.checked; });
      deco.push(el("label", { class: "akdeco", title }, input, " " + text));
    };
    if (labels.has("Bouncing")) check("halo", "Bounce ring", ted.look === "game" ? "The game's halo around bouncing shots" : "A thin light ring around bouncing shots");
    if (labels.has("EMP")) check("crackle", "EMP crackle", ted.look === "game" ? "The game's electric arcs" : "A few faint arcs at the edge, new every frame");
    if (sel.all.length > 1) check("tints", "Level colours", "Each level coloured apart, as the game's are (the first as drawn)");
    const another = el("button", { type: "button", class: "small ghost", text: "Another take", title: "Another version of the same description, for the same pick" });
    another.hidden = !(ted.take?.batch && ted.take.key === JSON.stringify([ted.scope, ted.group, ted.at]));
    another.addEventListener("click", () => void restyle({ mode: "prompt", batch: ted.take.batch }, "Another take."));
    // Colour and Shift: done here, on the pick's rows only
    const words = el("input", { type: "text", maxlength: "80", placeholder: "e.g. gold and purple", "aria-label": "Colours to use" });
    const colour = el("button", { type: "button", class: "small", text: "Colour" });
    colour.addEventListener("click", () => {
      const spec = colourWords(words.value);
      if (!spec) { typeNote("Name a colour or two, like gold, ice blue or toxic green.", false); return; }
      typeOp(sel.rows, (d) => tint(d, spec)); markChanged(sel); refreshTypes(); renderTypes(); typeNote(`Coloured ${words.value.trim()}.`);
    });
    words.addEventListener("keydown", (e) => { if (e.key === "Enter") colour.click(); });
    const hue = el("input", { type: "range", min: "0", max: "359", step: "1", value: "120", "aria-label": "Shift round the colour wheel" });
    const shift = el("button", { type: "button", class: "small ghost", text: "Shift" });
    shift.addEventListener("click", () => { typeOp(sel.rows, (d) => hueShift(d, Number(hue.value))); markChanged(sel); refreshTypes(); renderTypes(); typeNote("Colours shifted."); });
    const up = el("button", { type: "button", class: "small", text: "Upload…", title: `A picture of yours for ${sel.name.toLowerCase()}, animated as the game plays it` });
    up.addEventListener("click", () => $t("aktefile").click());
    const reset = el("button", { type: "button", class: "small ghost", text: "Reset", title: `${sel.name} back as it was` });
    reset.addEventListener("click", () => { copyRows(ted.original, sel.rows); markChanged(sel, false); ted.take = null; refreshTypes(); renderTypes(); typeNote("Put back as it was."); });
    box.replaceChildren(...parts, acts, tabs,
      el("div", { class: "akcellrow" }, el("span", { class: "dim small", text: "Prompt" }), prompt, draw),
      el("div", { class: "turnpick" }, ...lookRows), ...(deco.length ? [el("div", { class: "akdecos" }, ...deco)] : []),
      el("div", { class: "akcellrow" }, el("span", { class: "dim small", text: "Colour" }), words, colour),
      el("div", { class: "akcellrow" }, el("span", { class: "dim small", text: "Shift" }), hue, shift),
      el("div", { class: "akcellops" }, up, another, reset));
  }

  function renderTypes() {
    renderTypeGrid(); renderTypeDetail();
    $t("aktecount").textContent = ted.changed.size ? `${ted.changed.size} ${ted.changed.size === 1 ? "type" : "types"} changed` : "";
    for (const b of $t("akteacts").querySelectorAll("button")) b.disabled = !ted.changed.size;
  }

  /**
   * Opens the type editor on a sheet of types (TYPES). opts: { kind, title, sheetUrl, name, restyleUrl, fields (sent with
   * every restyle: { kind } or { arena, name }), refs?: [{ name, url }] (Use a reference; the first is the default),
   * row? (the sheet row to start on; else the one picked in an opened card), boomUrl(name), speedFor?, actions: [{ label,
   * primary?, run(bytes, name) -> Promise<string> }], done?(note) }.
   */
  async function editTypes(opts) {
    typeDialog();
    const t = TYPES[opts.kind];
    $t("aktetitle").textContent = opts.title;
    $t("aktename").value = opts.name;
    typeNote("Loading…");
    $t("akteacts").replaceChildren(...opts.actions.map((a) => {
      const b = el("button", { type: "button", class: a.primary ? "hot" : "", text: a.label });
      b.addEventListener("click", async () => {
        if (!ted) return;
        for (const x of $t("akteacts").querySelectorAll("button")) x.disabled = true;
        typeNote("Saving…");
        try {
          const blob = await new Promise((done) => ted.sheet.toBlob(done, "image/png"));
          const note = await a.run(new Uint8Array(await blob.arrayBuffer()), $t("aktename").value.trim() || opts.name);
          ted.saved = true; tdlg.close(); opts.done?.(note);
        } catch (e) { typeNote(e.message || "Couldn't save it.", false); for (const x of $t("akteacts").querySelectorAll("button")) x.disabled = false; }
      });
      return b;
    }));
    $t("aktegrid").replaceChildren(); $t("akteright").replaceChildren();
    const start = opts.row ?? picked(opts.kind);
    tdlg.showModal();
    try {
      const r = await fetch(opts.sheetUrl, { credentials: "same-origin" });
      if (!r.ok) throw new Error("Couldn't load the picture.");
      const bmp = await createImageBitmap(await r.blob());
      const sheet = canvasOf(bmp.width, bmp.height); sheet.getContext("2d").drawImage(bmp, 0, 0);
      const original = canvasOf(bmp.width, bmp.height); original.getContext("2d").drawImage(bmp, 0, 0);
      let group = 0, at = 0;
      t.rows.forEach(([, rows], g) => { const i = rows.indexOf(start); if (i >= 0) { group = g; at = i; } });
      const refs = opts.refs?.length ? opts.refs : [{ name: "This picture", url: opts.sheetUrl }];
      ted = { kind: opts.kind, t, title: opts.title, sheet, original, keyed: keyBlack(sheet), group, at, scope: "type", look: "clean", useRef: false, ref: refs[0].url, refs,
        changed: new Set(), restyleUrl: opts.restyleUrl, fields: opts.fields ?? { kind: opts.kind }, boomUrl: opts.boomUrl, speedFor: opts.speedFor, take: null, draft: "" };
      decoDefaults();
      typeNote("");
      renderTypes();
    } catch (e) { typeNote(e.message, false); }
  }

  // ---- the drawing popup: a spinner, what's being made, the time so far, and Cancel ----
  /**
   * Shows the popup over everything (inside an open dialog it opens on top of it) and returns
   * { signal, done() }: pass `signal` to fetch; Cancel aborts it (the fetch rejects with AbortError)
   * and closes the popup. Cancel stops waiting; a drawing already paid for isn't refunded.
   */
  // ---- ship generators: Random and Prompt (PixelLab), and 3D (Tripo, a test) for the accounts the zone
  // allows when the ship service can make them (the shipyard list's `tripo`) ----
  function shipGenerators(yard) {
    return [
      { value: "random", text: "Random", title: "Made for you" },
      { value: "prompt", text: "Prompt", title: "Describe it and it's painted for you" },
      ...(yard?.tripo === true
        ? [{ value: "tripo", text: "3D (Tripo, test)", title: "Describe it: it's modelled in 3D, then drawn (2–4 min; each new one is paid)" }]
        : []),
    ];
  }
  /**
   * What a Tripo answer (`ok`: the HTTP status was 2xx) asks for next: { sheet, batch } when it's made;
   * { wait: token } while it's still being made (ask again with the token, free); else { error, retry },
   * `retry` the token when asking again is free and may work (the model is kept), or null.
   */
  function tripoNext(ok, body) {
    if (ok && body?.ok !== false && typeof body?.sheet === "string") return { sheet: body.sheet, batch: body.batch ?? null };
    if (ok && body?.ok !== false && body?.pending === true && typeof body.batch === "string") return { wait: body.batch };
    return { error: body?.message || "The 3D ship didn't come out.", retry: !ok && typeof body?.batch === "string" ? body.batch : null };
  }

  function busy(title, hint = "") {
    const ctl = new AbortController(), started = Date.now();
    const time = el("span", { class: "akbusytime" });
    const cancel = el("button", { type: "button", class: "ghost", text: "Cancel" });
    const d = el("dialog", { class: "akbusy", "aria-label": title },
      el("span", { class: "akspin", "aria-hidden": "true" }), el("b", { text: title }), time, cancel);
    document.body.append(d);
    const tick = () => { const s = Math.round((Date.now() - started) / 1000); time.textContent = hint ? `${s} s · ${hint}` : `${s} s`; };
    tick();
    const timer = setInterval(tick, 1000);
    const done = () => { clearInterval(timer); if (d.open) d.close(); d.remove(); };
    cancel.addEventListener("click", () => { ctl.abort(); done(); });
    d.addEventListener("cancel", (e) => { e.preventDefault(); ctl.abort(); done(); }); // Esc cancels too
    d.showModal();
    cancel.focus();
    return { signal: ctl.signal, done };
  }
  const aborted = (e) => e?.name === "AbortError";

  // ---- unsaved drafts: closing a window that holds one asks first ----
  // guardDraft(dlg, { dirty, save, saveLabel? }): while dirty() says the window holds a picture that isn't
  // kept, every way of closing it (Esc, its ✕ or Cancel, a click outside: anything that calls dlg.close())
  // asks Save to Armory, Discard or Keep editing; leaving the page warns too. save() keeps it and closes the
  // window itself when that worked (dirty() is false by then, so that close goes through). Code that
  // means to drop the draft (a Discard button, keeping it) clears its state first, so it isn't asked.
  const guarded = new Set();
  // The question is a popup of its own, in front of the window being closed. Its Esc is stopped at the key,
  // so a browser never treats it as a close request for the whole stack (which would lose the picture).
  function draftStyles() {
    if (document.getElementById("akdraftcss")) return;
    const st = document.createElement("style");
    st.id = "akdraftcss";
    st.textContent = `
dialog.akdraftask { width:min(420px, calc(100vw - 32px)); box-sizing:border-box; padding:18px 20px; background:var(--panel, var(--bg, #0b1119)); color:var(--text, #eef3fa); border:1px solid var(--hot, #f5a524); border-radius:10px; box-shadow:0 16px 60px #000d; }
dialog.akdraftask::backdrop { background:#000a; }
.akdraftbox { display:grid; gap:10px; }
.akdraftbox h3 { margin:0; }
.akdraftbox p { margin:0; color:var(--dim, #9fb0c3); line-height:1.45; }
.akdraftacts { display:flex; flex-wrap:wrap; gap:8px; justify-content:flex-end; margin-top:6px; }`;
    document.head.append(st);
  }
  /** Asks in a popup in front of `dlg`: resolves "save", "discard" or "stay" (Esc, a click outside, or Keep editing). */
  function askDraft(dlg, saveLabel) {
    draftStyles();
    let pane = document.getElementById("akdraftask");
    if (!pane) {
      pane = el("dialog", { id: "akdraftask", class: "akdraftask", role: "alertdialog", "aria-labelledby": "akdrafttitle" },
        el("div", { class: "akdraftbox" },
          el("h3", { id: "akdrafttitle", text: "Keep this picture?" }),
          el("p", { text: "It isn't in your Armory yet. If you close now, it's gone." }),
          el("div", { class: "akdraftacts" },
            el("button", { type: "button", class: "small hot", value: "save" }),
            el("button", { type: "button", class: "small", value: "discard", text: "Discard" }),
            el("button", { type: "button", class: "small ghost", value: "stay", text: "Keep editing" }))));
      document.body.append(pane);
      pane.addEventListener("keydown", (e) => { if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); pane._answer?.("stay"); } });
      pane.addEventListener("cancel", (e) => { e.preventDefault(); pane._answer?.("stay"); });
      pane.addEventListener("click", (e) => {
        if (e.target === pane) { pane._answer?.("stay"); return; } // the backdrop
        const v = e.target.closest("button")?.value; if (v) pane._answer?.(v);
      });
    }
    pane.querySelector('[value="save"]').textContent = saveLabel || "Save to Armory";
    const back = document.activeElement && dlg.contains(document.activeElement) ? document.activeElement : null;
    return new Promise((done) => {
      pane._answer = (v) => {
        pane._answer = null;
        if (pane.open) HTMLDialogElement.prototype.close.call(pane);
        // focus back inside the window, so the next Esc is still its own
        (back?.isConnected && !back.closest("[hidden]") ? back : dlg.querySelector("input, button:not([disabled]), [tabindex]") ?? dlg).focus?.();
        done(v);
      };
      if (!pane.open) pane.showModal();
      pane.querySelector('[value="save"]').focus();
    });
  }
  function guardDraft(dlg, opts) {
    const had = !!dlg._draftGuard;
    dlg._draftGuard = opts;
    if (had) return;
    const close = HTMLDialogElement.prototype.close.bind(dlg);
    let asking = false;
    dlg.close = (v) => {
      const g = dlg._draftGuard;
      if (!dlg.open || asking || !g.dirty()) { close(v); return; }
      asking = true;
      void askDraft(dlg, g.saveLabel).then(async (choice) => {
        asking = false;
        if (choice === "discard") { g.discard?.(); close(v); }
        else if (choice === "save") await g.save();
      });
    };
    const pane = () => { const p = document.getElementById("akdraftask"); return p?.open ? p : null; };
    // Esc: stopped at the key (a browser may not let a page cancel the dialog's own cancel), and at cancel
    // too; while the question shows, Esc means Keep editing.
    const esc = (e) => {
      const open = pane();
      if (open) { e.preventDefault(); open._answer?.("stay"); return true; }
      if (dlg._draftGuard.dirty()) { e.preventDefault(); dlg.close(); return true; }
      return false;
    };
    dlg.addEventListener("keydown", (e) => { if (e.key === "Escape" && !e.defaultPrevented && !e.target.closest?.(".dd-menu")) esc(e); });
    // Focus can end up outside the window (on the page behind it): Esc there is still this window's.
    document.addEventListener("keydown", (e) => {
      if (e.key !== "Escape" || e.defaultPrevented || !dlg.open || e.target.closest?.("dialog, .dd-menu")) return;
      esc(e);
    }, true);
    dlg.addEventListener("cancel", (e) => { esc(e); });
    guarded.add(dlg);
  }
  window.addEventListener("beforeunload", (e) => {
    for (const d of guarded) if (d.open && d._draftGuard.dirty()) { e.preventDefault(); e.returnValue = ""; return; }
  });

  /**
   * Publish from a new-picture window: `from` "armory" | "shipyard" and the `id` just kept there, shared on the
   * Foundry as a copy (its prompt goes with it). Returns { message, id } (the Foundry entry); throws with the
   * server's message.
   */
  async function publishKept(from, id, kind, name) {
    const r = await fetch("/account/api/gallery/add", { method: "POST", credentials: "same-origin",
      headers: { "Content-Type": "application/json", "X-Requested-With": "dare-arena" }, body: JSON.stringify({ from, id, kind, name }) });
    const body = await r.json().catch(() => ({}));
    if (r.status === 401) throw new Error("Sign in to publish to the Foundry.");
    if (!r.ok || body.ok === false) throw new Error(body.message || "It couldn't be published. Try again.");
    return { message: body.message || `${name || "It"} is on the Foundry.`, id: body.id };
  }

  // ---- Use a reference and a palette: what a new picture from a prompt is guided by ----
  // The ship service (ships/palettes.py) checks the same rules: sprites (ships, weapons, items, map
  // objects) guide one another; effects take effects and sprites; the goal and wall tiles take tiles and
  // sprites. Fonts, digits, HUD sheets, palettes and tilesets take no reference. One frame of the chosen
  // picture is sent ("guide", "guideKind"), never a whole sheet. The palette ("palette") keeps the drawing
  // to the game's colours, the reference's, or a named scheme; "As drawn" sends none.
  const GUIDE_SPRITES = ["ship", "bullets", "bombs", "mines", "shrapnel", "prizes", "powerb", "flag", "shield", "super", "warppnt", "over1", "over2", "over3", "over4", "over5"];
  const GUIDE_EFFECTS = ["explode0", "explode1", "explode2", "empburst", "warp", "repel", "rocket", "exhaust"];
  const GUIDE_TILES = ["goal", "wall"];
  /** The kinds whose pictures may guide a new `kind` (its own first); [] when it takes no reference. */
  function guidedBy(kind) {
    kind = isShipKind(kind) ? "ship" : kind;
    const pool = GUIDE_SPRITES.includes(kind) ? GUIDE_SPRITES : GUIDE_EFFECTS.includes(kind) ? [...GUIDE_EFFECTS, ...GUIDE_SPRITES]
      : GUIDE_TILES.includes(kind) ? [...GUIDE_TILES, ...GUIDE_SPRITES] : [];
    return pool.length ? [kind, ...pool.filter((k) => k !== kind)] : [];
  }
  // The named schemes' key colours (each is shaded dark to light on the server): shown as swatches.
  const PALETTES = [
    ["none", "As drawn", "No palette: the colours it comes back with"],
    ["default", "Default: the game's palette", "Kept to the colours the game's own art uses (544: its reds, blues, greens and greys)",
      ["#f70303", "#cf5b0e", "#e7b521", "#ffff39", "#9cf77b", "#01ca01", "#104239", "#5252ff", "#5200a5", "#520052", "#632942", "#e7e7ff", "#919191", "#4a4a4a"]],
    ["reference", "The reference's colours", "Kept to the colours of the picture you chose (otherwise a reference gives only its shape)"],
    ["ember", "Ember", "", ["#c82818", "#f07818", "#fad250", "#5a4640"]],
    ["ice", "Ice", "", ["#286ec8", "#78c8f0", "#dcf0ff", "#6e7896"]],
    ["toxic", "Toxic", "", ["#3cb428", "#b4f03c", "#783ca0", "#465046"]],
    ["royal", "Royal", "", ["#6e32aa", "#e6b43c", "#3c50b4", "#c8c8dc"]],
    ["desert", "Desert", "", ["#be965a", "#8c5a32", "#e6d2a0", "#646e50"]],
    ["steel", "Steel", "", ["#788291", "#b4bec8", "#3c4655", "#dc3c32"]],
    ["neon", "Neon", "", ["#ff28c8", "#28e6ff", "#fafa5a", "#3c285a"]],
  ];
  const BURSTY = new Set(GUIDE_EFFECTS);
  const DEFAULT_SHIPS = "/account/default-ships.png"; // the eight stock ships nose up, 36x36 each (ships.bm2's frame 0)
  const guideMemory = { tab: "defaults", palette: "none" }; // kept between windows on one page
  let guideLists = null; // { at, promise } of the pilot's Armory and ships, fetched once a minute at most

  function guideStyles() {
    if (document.getElementById("akguidecss")) return;
    const st = document.createElement("style");
    st.id = "akguidecss";
    st.textContent = `
.akguide { display:grid; gap:6px; margin:8px 0 2px; font-size:.9rem; }
.akguide .akguiderow { display:flex; flex-wrap:wrap; align-items:center; gap:6px 10px; }
.akguide label.akguideon { display:inline-flex; align-items:center; gap:6px; cursor:pointer; white-space:nowrap; font-size:.9rem; color:inherit; }
.akguide label.akguideon input { flex:0 0 auto; width:auto; min-width:0; margin:0; accent-color:var(--accent, #f0b43c); }
.akguide .akguidetabs { display:flex; gap:4px; }
.akguide .akguidetabs .turnbtn[aria-pressed="true"] { background:var(--accent, #f0b43c); border-color:var(--accent, #f0b43c); color:#10151d; font-weight:600; }
.akguide .akguidegrid { display:flex; flex-wrap:wrap; gap:4px; max-height:132px; overflow:auto; padding:2px; }
.akguide button.akguidepick { width:48px; height:48px; min-height:0; padding:2px; display:grid; place-items:center; background:#000; border:1px solid var(--line, #33465a); border-radius:4px; cursor:pointer; box-shadow:none; }
.akguide button.akguidepick:hover, .akguide button.akguidepick:focus-visible { border-color:var(--line2, #4a6179); }
.akguide button.akguidepick[aria-pressed="true"] { border-color:var(--accent, #f0b43c); box-shadow:0 0 0 1px var(--accent, #f0b43c); }
.akguide button.akguidepick canvas { width:40px; height:40px; image-rendering:pixelated; }
.akguide .akguidenote { margin:0; color:var(--dim, #9fb0c3); font-size:.8rem; }
.akguide .akswatch { display:inline-flex; gap:2px; vertical-align:middle; }
.akguide .akswatch i { width:12px; height:12px; border-radius:2px; border:1px solid #0006; }
.akguide .akguidechosen { display:inline-flex; align-items:center; gap:6px; color:var(--dim, #9fb0c3); }
.akguide .akguidechosen canvas { width:24px; height:24px; image-rendering:pixelated; background:#000; border-radius:3px; }`;
    document.head.append(st);
  }

  /** The pilot's Armory and ships ({ armory, yard }, either null when signed out), fetched at most once a minute. */
  function guideSources() {
    if (!guideLists || Date.now() - guideLists.at > 60000) {
      const get = (u) => fetch(u, { credentials: "same-origin", cache: "no-store" }).then((r) => (r.ok ? r.json() : null)).catch(() => null);
      guideLists = { at: Date.now(), promise: Promise.all([get("/account/api/armory"), get("/account/api/shipyard")]).then(([armory, yard]) => ({ armory, yard })) };
    }
    return guideLists.promise;
  }

  /** The frame of `img` (black see-through) a reference is: a ship's front, an effect at its fullest, else the first drawn frame. */
  function guideFrame(img, kind, crop) {
    const [x0, y0, w0, h0] = crop ?? (isShipKind(kind) ? [0, 0, 36, 36] : [0, 0, ...(CELLS[kind] ?? [img.width, img.height])]);
    const cut = (x, y, w, h) => { const c = el("canvas", { width: String(w), height: String(h) }); c.getContext("2d").drawImage(img, x, y, w, h, 0, 0, w, h); return c; };
    if (crop || isShipKind(kind) || !CELLS[kind]) return cut(x0, y0, Math.min(w0, img.width), Math.min(h0, img.height));
    let best = null, most = 0;
    const g = img.getContext ? img.getContext("2d", { willReadFrequently: true }) : null;
    for (let y = 0; y + h0 <= img.height; y += h0) {
      for (let x = 0; x + w0 <= img.width; x += w0) {
        let n = 0;
        if (g) { const p = g.getImageData(x, y, w0, h0).data; for (let i = 3; i < p.length; i += 4) if (p[i]) n++; }
        else n = 1;
        if (n > most) { best = [x, y]; most = n; }
        if (n && !BURSTY.has(kind) && n >= (w0 * h0) / 12) return cut(x, y, w0, h0); // the first frame that shows the thing
      }
    }
    return best ? cut(best[0], best[1], w0, h0) : cut(0, 0, w0, h0);
  }

  /** The ~8 colours a frame shows most, as CSS colours (the reference palette's swatch). */
  function frameColours(c) {
    const p = c.getContext("2d").getImageData(0, 0, c.width, c.height).data, n = new Map();
    for (let i = 0; i < p.length; i += 4) if (p[i + 3]) { const k = ((p[i] >> 4) << 8) | ((p[i + 1] >> 4) << 4) | (p[i + 2] >> 4); n.set(k, (n.get(k) ?? 0) + 1); }
    return [...n.entries()].sort((a, b) => b[1] - a[1]).slice(0, 8)
      .map(([k]) => `rgb(${((k >> 8) & 15) * 17}, ${((k >> 4) & 15) * 17}, ${(k & 15) * 17})`);
  }

  /**
   * Fills `box` with the picture to restyle (a picker shown while Make is on Restyle: Defaults, the game's own
   * pictures, and Armory, the pilot's, of `kind` and the kinds that may be restyled into it, one kind at a
   * time; the first one is picked to start with) and Palette. Returns async () => the request fields
   * ({ guide?, guideKind?, palette? }), with .canRestyle and .setRestyle(on) for lookChoice; it throws with a
   * message for the pilot when the choice can't be sent.
   */
  function guideChoice(box, kind) {
    guideStyles();
    kind = isShipKind(kind) ? "ship" : kind;
    const kinds = guidedBy(kind);
    box.replaceChildren();
    box.classList.add("akguide");
    box.hidden = false;
    const state = { on: false, tab: guideMemory.tab, show: kind, picked: null, palette: guideMemory.palette };
    // ---- the palette ----
    const pal = el("select", { "data-dd": "", "aria-label": "Palette" }, ...PALETTES.map(([v, t, title]) => {
      const o = el("option", { value: v, text: t }); if (title) o.title = title; return o;
    }));
    const swatch = el("span", { class: "akswatch", "aria-hidden": "true" });
    const paintSwatch = () => {
      const p = PALETTES.find((x) => x[0] === state.palette);
      const cols = p?.[3] ?? (state.palette === "reference" && state.picked ? frameColours(state.picked.frame) : []);
      swatch.replaceChildren(...cols.map((c) => { const i = el("i"); i.style.background = c; return i; }));
    };
    const syncPalette = () => {
      const ref = pal.querySelector('option[value="reference"]');
      ref.disabled = !state.on;
      if (!state.on && state.palette === "reference") state.palette = "default";
      pal.value = state.palette; paintSwatch();
      window.Dropdown?.enhance?.(pal);
    };
    pal.addEventListener("change", () => { state.palette = guideMemory.palette = pal.value; paintSwatch(); });
    const palRow = el("div", { class: "akguiderow" }, el("span", { class: "turnlabel", text: "Palette" }), pal, swatch);
    // ---- the picture to restyle ----
    const chosen = el("span", { class: "akguidechosen" });
    const refRow = el("div", { class: "akguiderow", hidden: "" }, el("span", { class: "turnlabel", text: "Restyle" }), chosen);
    const picker = el("div", { class: "akguidepicker", hidden: "" });
    if (kinds.length) box.append(refRow, picker);
    box.append(palRow);
    const label = (k, lists) => (k === "ship" ? "Ships" : lists?.armory?.kinds?.find((x) => x.name === k)?.label ?? k);
    const showChosen = () => {
      chosen.replaceChildren();
      if (!state.on || !state.picked) return;
      const c = el("canvas", { width: String(state.picked.frame.width), height: String(state.picked.frame.height) });
      c.getContext("2d").drawImage(state.picked.frame, 0, 0);
      chosen.append(c, state.picked.name);
    };
    async function renderPicker() {
      picker.hidden = refRow.hidden = !state.on;
      showChosen(); syncPalette();
      if (!state.on) return;
      const lists = await guideSources();
      if (!state.on) return;
      const known = new Set(["ship", ...(lists.armory?.kinds ?? []).map((k) => k.name)]);
      const shown = kinds.filter((k) => known.has(k) || !lists.armory);
      if (!shown.includes(state.show)) state.show = shown[0] ?? kind;
      const tabs = el("div", { class: "akguidetabs", role: "tablist" });
      for (const [v, t] of [["defaults", "Defaults"], ["armory", "Armory"]]) {
        const b = el("button", { type: "button", class: "turnbtn", role: "tab", "aria-selected": String(state.tab === v), "aria-pressed": String(state.tab === v), text: t });
        b.addEventListener("click", () => { state.tab = guideMemory.tab = v; void renderPicker(); });
        tabs.append(b);
      }
      const which = el("select", { "data-dd": "", "aria-label": "Kind of picture" }, ...shown.map((k) =>
        el("option", { value: k, text: k === kind ? `${label(k, lists)} (this kind)` : label(k, lists) })));
      which.value = state.show;
      which.addEventListener("change", () => { state.show = which.value; void renderPicker(); });
      const grid = el("div", { class: "akguidegrid", role: "group", "aria-label": "Reference pictures" });
      const entries = [];
      if (state.tab === "defaults") {
        if (state.show === "ship") SHIPS.forEach((n, i) => entries.push({ name: `Default ${n}`, url: DEFAULT_SHIPS, crop: [i * 36, 0, 36, 36], kind: "ship" }));
        else entries.push({ name: `Default ${label(state.show, lists).toLowerCase()}`, url: `/account/api/graphics/image?slot=${encodeURIComponent(state.show)}&stock=1`, kind: state.show });
      } else if (state.show === "ship") {
        for (const s of lists.yard?.ships ?? []) entries.push({ name: s.name, url: `/account/api/shipyard/sheet?id=${s.id}`, kind: "ship" });
      } else {
        for (const it of lists.armory?.items ?? []) if (it.kind === state.show && !(it.cells && it.cells.length)) entries.push({ name: it.name, url: `/account/api/armory/sheet?id=${it.id}`, kind: it.kind });
      }
      const others = shown.filter((k) => k !== kind).map((k) => label(k, lists).toLowerCase());
      const note = el("p", { class: "akguidenote", text: others.length ? `You can also restyle one of these: ${others.join(", ")}.` : "" });
      if (!entries.length) grid.append(el("p", { class: "akguidenote", text: state.tab === "armory" ? (lists.armory || lists.yard ? "None of yours of this kind yet." : "Sign in to use your own pictures.") : "No default for this kind." }));
      entries.forEach((e, n) => {
        const key = `${e.url}#${e.crop ?? ""}`;
        const b = el("button", { type: "button", class: "akguidepick", title: e.name, "aria-label": e.name, "aria-pressed": String(state.picked?.key === key) });
        const thumb = el("canvas", { width: "40", height: "40" });
        b.append(thumb);
        grid.append(b);
        load(e.url).then((img) => {
          const frame = guideFrame(img, e.kind, e.crop);
          const k = Math.min(40 / frame.width, 40 / frame.height), g = thumb.getContext("2d");
          g.imageSmoothingEnabled = false;
          g.drawImage(frame, (40 - frame.width * k) / 2, (40 - frame.height * k) / 2, frame.width * k, frame.height * k);
          const pick = () => {
            state.picked = { key, frame, kind: e.kind, name: e.name };
            for (const o of grid.querySelectorAll(".akguidepick")) o.setAttribute("aria-pressed", String(o === b));
            showChosen(); paintSwatch();
          };
          b.addEventListener("click", pick);
          if (!state.picked && n === 0) pick(); // something to restyle from the start: the first one
        }).catch(() => { b.disabled = true; b.title = `${e.name}: couldn't load it`; });
      });
      picker.replaceChildren(el("div", { class: "akguiderow" }, tabs, which), grid, note);
      window.Dropdown?.enhance?.(which);
    }
    void renderPicker();
    const fields = async () => {
      const out = {};
      if (state.palette !== "none") out.palette = state.palette;
      if (state.on) {
        if (!state.picked) throw new Error("Pick the picture to restyle.");
        const blob = await new Promise((done) => state.picked.frame.toBlob(done, "image/png"));
        out.guide = toB64(new Uint8Array(await blob.arrayBuffer()));
        out.guideKind = state.picked.kind;
      }
      return out;
    };
    fields.canRestyle = kinds.length > 0;
    fields.setRestyle = (on) => { state.on = !!on && kinds.length > 0; void renderPicker(); };
    return fields;
  }

  // ---- how a new picture turns: a choice shown before it's kept ----
  // Tumbling items and asteroids turn in 3D (a solid made from the first frame; asteroids a ball)
  // one of four ways, or flat (an item's coin, an asteroid's spin in the picture). A ship's headings
  // can shine: the light stays put while the hull turns. The picked buttons start at how the
  // generator made it (TURN_MADE). Uploads and recolours keep their own frames: callers pass no kind.
  const TURN_MADE = { mines: "right", prizes: "right", flag: "right", shield: "right", over1: "right", over2: "toward", over3: "right" };
  const DIRECTIONS = [["right", "→ Right"], ["left", "← Left"], ["toward", "↓ Toward you"], ["away", "↑ Away"]];
  const isShipKind = (kind) => kind === "ship" || /^ship[1-8]$/.test(kind);
  const toB64 = (bytes) => {
    let s = "";
    for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
    return btoa(s);
  };
  /**
   * Fills `box` with toggle buttons for how `kind` turns (hidden when it has no choice) and calls
   * `onPick(how)` when one is picked. Returns async (how) => the picture's bytes turned `how` (the
   * made choice = `original`), asked of `url` (POST { kind, name, sheet, turn }) once per choice; it
   * throws with the server's message. Its `.busy(on)` disables the buttons; `.made` is the made choice.
   */
  function turnChoice(box, kind, original, url, headers, onPick = () => {}) {
    const ship = isShipKind(kind), made = ship ? "plain" : TURN_MADE[kind];
    box.replaceChildren();
    box.hidden = !made;
    const cache = new Map([[made, original]]);
    let strength = 60; // a ship's shine, 0..100
    const turned = async (how) => {
      const key = how === "relit" ? `relit:${strength}` : how;
      if (!cache.has(key)) {
        const r = await fetch(url, { method: "POST", credentials: "same-origin", headers: { ...headers, "Content-Type": "application/json" },
          body: JSON.stringify({ kind, name: kind, sheet: toB64(original), turn: how, ...(how === "relit" ? { strength } : {}) }) });
        const body = await r.json().catch(() => ({}));
        if (!r.ok || body.ok === false || !body.sheet) throw new Error(body.message || "Couldn't turn it that way.");
        cache.set(key, Uint8Array.from(atob(body.sheet), (c) => c.charCodeAt(0)));
      }
      return cache.get(key);
    };
    turned.made = made;
    const buttons = [];
    turned.busy = (on) => { for (const b of buttons) b.disabled = on; };
    if (!made) return turned;
    /** One row of toggles: a label and buttons, exactly one pressed. */
    const group = (label, options, picked, pick) => {
      const row = el("div", { class: "turnrow", role: "group", "aria-label": label }, el("span", { class: "turnlabel", text: label }));
      for (const [value, text, title] of options) {
        const b = el("button", { type: "button", class: "turnbtn", "aria-pressed": String(value === picked), text });
        if (title) b.title = title;
        b.addEventListener("click", () => {
          if (b.getAttribute("aria-pressed") === "true") return;
          for (const o of row.querySelectorAll(".turnbtn")) o.setAttribute("aria-pressed", String(o === b));
          pick(value);
        });
        buttons.push(b); row.append(b);
      }
      return row;
    };
    if (ship) {
      const slider = el("input", { type: "range", min: "0", max: "100", step: "5", value: String(strength), class: "turnslider", "aria-label": "Shine strength" });
      const shown = el("span", { class: "turnvalue", text: `${strength}%` });
      const strong = el("div", { class: "turnrow" }, el("span", { class: "turnlabel", text: "Strength" }), slider, shown);
      strong.hidden = true;
      slider.addEventListener("input", () => { shown.textContent = `${slider.value}%`; });
      slider.addEventListener("change", () => { strength = +slider.value; onPick("relit"); });
      buttons.push(slider);
      box.append(group("Shine", [["plain", "Off", "The ship as drawn"], ["relit", "On", "A small glint in the hull's own colours that slides across it as the ship turns"]],
        made, (value) => { strong.hidden = value !== "relit"; onPick(value); }), strong);
      return turned;
    }
    const rock = kind in { over1: 1, over2: 1, over3: 1 };
    let look = made === "flat" ? "flat" : "3d", dir = made === "flat" ? "right" : made;
    const dirs = group("Direction", DIRECTIONS, dir, (value) => { dir = value; onPick(dir); });
    box.append(group("Turning", [["3d", "3D", rock ? "A solid rock rolling" : "A solid turning, thick and lit"],
      ["flat", "Flat", rock ? "Spinning flat in the picture" : "Squashed like a coin, as before"]], look, (value) => {
      look = value; dirs.hidden = look === "flat"; onPick(look === "flat" ? "flat" : dir);
    }), dirs);
    dirs.hidden = look === "flat";
    return turned;
  }

  // ---- a new ship's front: which of its 40 frames points up ----
  // Frame 0, top left, is the ship nose-up; each next frame (in row order) is turned 9° further clockwise.
  // When a drawn or uploaded ship faces some other way, the pilot clicks the frame that points up and it
  // becomes frame 0, the clockwise order kept (as the ship service's /front does).
  /** The 10-by-4 ship sheet `sheet` (a canvas or image) with frame `front` as frame 0, still clockwise. */
  function rebaseShip(sheet, front) {
    const side = sheet.width / 10, c = el("canvas", { width: String(sheet.width), height: String(sheet.height) }), g = c.getContext("2d");
    for (let i = 0; i < 40; i++) {
      const f = (i + front) % 40;
      g.drawImage(sheet, (f % 10) * side, Math.floor(f / 10) * side, side, side, (i % 10) * side, Math.floor(i / 10) * side, side, side);
    }
    return c;
  }
  /**
   * Fills `box` with the ship sheet in `bytes`, its front (frame 0) outlined, to click the frame that points up,
   * and ⟲ 9° / 9° ⟳ to nudge it. onChange(pngBytes) gets the sheet with that frame as frame 0 (the colours as
   * they were: black stays black), and the box then shows it. Not a 10-by-4 sheet: the box stays hidden.
   */
  async function frontChoice(box, bytes, onChange) {
    box.replaceChildren();
    box.hidden = true;
    let raw;
    try {
      const bmp = await createImageBitmap(new Blob([bytes]));
      raw = el("canvas", { width: String(bmp.width), height: String(bmp.height) }); raw.getContext("2d").drawImage(bmp, 0, 0);
    } catch { return; }
    if (!(raw.width >= 80 && raw.width % 10 === 0 && raw.height === (raw.width / 10) * 4)) return;
    const c = el("canvas", { class: "akfront", width: String(raw.width), height: String(raw.height), title: "Click the frame that points up",
      role: "img", "aria-label": "The ship's 40 frames; the outlined one is its front" });
    const draw = () => {
      const g = c.getContext("2d"), side = raw.width / 10;
      g.imageSmoothingEnabled = false; g.clearRect(0, 0, c.width, c.height); g.drawImage(keyBlack(raw), 0, 0);
      g.strokeStyle = "#5cc4da"; g.lineWidth = 2; g.strokeRect(1, 1, side - 2, side - 2);
    };
    let busy = false;
    const pick = async (front) => {
      if (busy || !(front % 40)) return;
      busy = true;
      try {
        raw = rebaseShip(raw, (front + 40) % 40);
        draw();
        const blob = await new Promise((done) => raw.toBlob(done, "image/png"));
        await onChange(new Uint8Array(await blob.arrayBuffer()));
      } finally { busy = false; }
    };
    c.addEventListener("click", (e) => {
      const r = c.getBoundingClientRect();
      const col = Math.floor(((e.clientX - r.left) / r.width) * 10), row = Math.floor(((e.clientY - r.top) / r.height) * 4);
      if (col >= 0 && col < 10 && row >= 0 && row < 4) void pick(row * 10 + col);
    });
    const nudge = (text, label, by) => { const b = el("button", { type: "button", class: "small ghost", text, "aria-label": label }); b.addEventListener("click", () => void pick(by)); return b; };
    draw();
    // Closed until Realign front opens it (the sheet, frame picking and the 9° turns); it stays open
    // while the pilot works on the same window (box.dataset.open), and Done closes it.
    const panel = el("div", { class: "akfrontpanel" },
      el("p", { class: "dim small", text: "The outlined frame is the front and should point up. If another frame does, click it." }), c,
      el("div", { class: "akfrontrow" }, el("span", { class: "dim small", text: "Front" }),
        nudge("⟲ 9°", "Turn the front 9 degrees counter-clockwise", 39), nudge("9° ⟳", "Turn the front 9 degrees clockwise", 1)));
    const toggle = el("button", { type: "button", class: "small ghost akflip", text: "Realign front", title: "Show the ship's 40 frames and pick the one that points up" });
    const done = el("button", { type: "button", class: "small ghost", text: "Done" });
    panel.querySelector(".akfrontrow").append(done);
    const show = (open) => {
      box.dataset.open = open ? "1" : "";
      panel.hidden = !open; toggle.hidden = open; toggle.setAttribute("aria-expanded", String(open));
    };
    toggle.addEventListener("click", () => show(true));
    done.addEventListener("click", () => { show(false); toggle.focus(); });
    show(box.dataset.open === "1");
    box.append(toggle, panel);
    box.hidden = false;
  }

  return { shipGenerators, tripoNext, busy, aborted, guardDraft, guideChoice, guidedBy, publishKept, frontChoice, rebaseShip, TYPES, CELLS, CELLMAPS, hasTypes, hasCells, editCells, editTypes, picked, lookChoice, takesLook, types, sprite, zoom, card, detail, detailKey, closeDetail, preview, promptBox, downloadButton, watch, flies: (kind) => FLIES.has(kind), keyBlack, load, turnChoice };
})();
