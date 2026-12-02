// The map editor's HUD panel: a screen designer for what our clients draw from the zone (the Dare HUD): the
// round clock, flag hold, score line, lives, base holds, banners and the arena's own timers, placed on a player's
// screen and given a look; and timers and boards placed on the map. Saves the arena's hud.json
// (/api/gamemode/hud) and its timers' places and looks (/api/gamemode/timers). Live for pilots at once.
//
// Pure part (node-tested): LOOKS, style/lookOf/largeOf, BUILT_INS (the zone's defaults, ArenaOwnership.Hud.cs),
// itemFor, boxOf (our client's sizes, oss-client hud_looks.rs), placeAt/positionOf (one anchor of the 12 plus an
// offset; the item's box top-centre sits there, as the client draws it), fromApi/toJson (hud.json), mergeTimers.
// Geometry of the screen comes from lvz-screen.js (LvzScreen.anchors, hud, guides, snapBox, drawHud), read only.
// Browser: HudLayer.mount(host, { arena, api, mapView }). Text goes in with textContent only.
// Spec: docs/superpowers/specs/2026-11-30-game-mode-phase5-hud-design.md.
"use strict";
(function (root, factory) {
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.HudLayer = api;
})(typeof self !== "undefined" ? self : this, () => {
  const OFFSET_MIN = -2048, OFFSET_MAX = 2047, MAX_MAP = 16;
  const LOOKS = [[0, "Plain"], [1, "Digital"], [2, "Big centre countdown"], [3, "Bar"], [4, "Ring"]];
  const TEXT_LOOKS = [[0, "Plain"], [1, "Digital"]];
  const BANNER_LOOKS = [[0, "Plain"], [5, "Pop"], [6, "Strip"]];
  const style = (look, large) => look * 2 + (large ? 1 : 0);
  const lookOf = (s) => Math.floor(s / 2);
  const largeOf = (s) => s % 2 === 1;
  const WHITE = "#ffffff", GOLD = "#ffd84a";
  const at = (anchor, dy, st, colour) => ({ show: true, anchor, dx: 0, dy, style: st, colour });
  const BUILT_INS = [
    { key: "round", name: "Round clock", kind: "timer", label: "Round", def: at(6, 0, 0, WHITE) },
    { key: "flaghold", name: "Flag hold", kind: "timer", label: "Hold", def: at(6, 18, 1, GOLD) },
    { key: "score", name: "Score line", kind: "text", sample: "Red 2 · Blue 1", def: at(6, 40, 0, WHITE) },
    { key: "lives", name: "Your lives", kind: "text", sample: "Lives 3", def: at(6, 56, 0, WHITE) },
    { key: "bases", name: "Base being held", kind: "timer", label: "Red", def: at(6, 74, 0, GOLD) },
    { key: "banner", name: "Banners", kind: "banner", sample: "Red wins the round", def: { show: true, anchor: null, dx: 0, dy: 0, style: 1, colour: GOLD } },
  ];
  const builtIn = (key) => BUILT_INS.find((b) => b.key === key);
  const clampOff = (v) => Math.max(OFFSET_MIN, Math.min(OFFSET_MAX, Math.round(v)));
  const int = (v, d, lo, hi) => { const n = Math.round(+v); return Number.isFinite(n) ? Math.max(lo, Math.min(hi, n)) : d; };
  const colourOk = (c) => c === "team" || /^#[0-9a-f]{6}$/i.test(c || "");

  /** One thing on the designer's screen: a built-in (by key) or an owner timer ("timer:<id>"). */
  function itemFor(key, place, sample) {
    const b = builtIn(key);
    const kind = b ? b.kind : "timer";
    return { key, kind, label: b && b.label != null ? b.label : sample || "", sample: (b && b.sample) || sample || "", ...place };
  }

  /** The item's box (w, h) as our client draws it (oss-client hud_looks.rs), with a sample time "12:40". */
  function boxOf(item) {
    const look = lookOf(item.style), large = largeOf(item.style), k = large ? 1.5 : 1;
    const chars = (s) => [...(s || "")].length;
    if (item.kind === "text") { const sc = large ? 2 : 1; return { w: chars(item.sample) * 8 * sc, h: 12 * sc }; }
    if (item.kind === "banner") { const sc = large ? 3 : 2; return { w: chars(item.sample) * 8 * sc, h: 12 * sc }; }
    const labelH = item.label ? 12 : 0, labelW = chars(item.label) * 8;
    switch (look) {
      case 1: return { w: Math.max(labelW, Math.round(53 * k)), h: (item.label ? 13 : 0) + 18 * k };
      case 2: { const sc = large ? 8 : 6; return { w: 16 * sc, h: 12 * sc }; }
      case 3: return { w: Math.floor(120 * k), h: 15 + Math.floor(8 * k) };
      case 4: return { w: Math.round(56 * k), h: Math.round(56 * k) + labelH };
      default: { const sc = large ? 2 : 1; return { w: Math.max(labelW, 5 * 8 * sc), h: labelH + 12 * sc }; }
    }
  }

  /**
   * Where an item whose box top-left is at (x, y) is saved: one of the 12 anchors and an offset of its box's
   * top-centre. The anchor of the HUD line the guides lined it up with (it then follows that part of the HUD),
   * else the nearest of the 12. snap: snapBox()'s { gx, gy }.
   */
  function placeAt(item, x, y, refs, snap = {}) {
    const { w } = boxOf(item);
    const px = x + w / 2, py = y;
    const ref = (g) => (g && g.line && Number.isInteger(g.line.ref) ? g.line.ref : null);
    let anchor = ref(snap.gx) ?? ref(snap.gy);
    if (anchor == null) {
      anchor = 0;
      refs.forEach(([rx, ry], i) => { if (Math.hypot(px - rx, py - ry) < Math.hypot(px - refs[anchor][0], py - refs[anchor][1])) anchor = i; });
    }
    return { anchor, dx: clampOff(px - refs[anchor][0]), dy: clampOff(py - refs[anchor][1]) };
  }

  /** The item's box top-left at a W x H screen (a banner without a place: centred, 30 % down, as the client does). */
  function positionOf(item, refs, W, H) {
    const { w } = boxOf(item);
    if (item.anchor == null) return [Math.floor(W / 2) - w / 2, Math.floor(H * 0.3)];
    const [rx, ry] = refs[item.anchor] || refs[0];
    return [rx + item.dx - w / 2, ry + item.dy];
  }

  // ---- hud.json --------------------------------------------------------------------------------------

  function normalPlace(o, def, key) {
    const p = { ...def };
    if (!o || typeof o !== "object") return p;
    if (typeof o.show === "boolean") p.show = o.show;
    if (o.anchor != null) p.anchor = int(o.anchor, 6, 0, 11);
    if (o.dx != null) p.dx = int(o.dx, 0, OFFSET_MIN, OFFSET_MAX);
    if (o.dy != null) p.dy = int(o.dy, 0, OFFSET_MIN, OFFSET_MAX);
    if (o.style != null) p.style = int(o.style, def.style, 0, key === "banner" ? 13 : key === "score" || key === "lives" ? 3 : 9);
    const c = typeof o.colour === "string" ? o.colour : typeof o.color === "string" ? o.color : null;
    if (colourOk(c)) p.colour = c.toLowerCase();
    if (p.anchor != null && def.anchor == null && (o.dx != null || o.dy != null) && o.anchor == null) p.anchor = 1;
    return p;
  }

  function normalMap(m, i) {
    const o = m && typeof m === "object" ? m : {};
    const a = o.at && typeof o.at === "object" ? o.at : {};
    const where = typeof a.label === "string" ? { label: a.label } : { x: int(a.x, 0, 0, 16383), y: int(a.y, 0, 0, 16383) };
    const c = typeof o.colour === "string" ? o.colour : typeof o.color === "string" ? o.color : null;
    return { id: typeof o.id === "string" && o.id.trim() ? o.id.trim() : `m${i + 1}`, show: typeof o.show === "string" ? o.show : "round",
      at: where, style: int(o.style, 0, 0, 9), colour: colourOk(c) ? c.toLowerCase() : null };
  }

  /** A new map object: base holds in the holding team's colour; boards and timers in their own (no colour). */
  const newMapObject = (show, where, id) => ({ id, show, at: { ...where }, style: show === "bases" ? 8 : 0, colour: show === "bases" ? "team" : null });

  // The colour picker: "item" (the item's own colour: no colour written), "team", or "pick" (a fixed one).
  const colourOptions = (item) => (String(item.key || "").startsWith("timer:")
    ? [["item", "Its own colour"], ["pick", "Pick…"]] // timers.json has no team colour
    : [["item", "Its own colour"], ["team", "Team colour"], ["pick", "Pick…"]]);
  const colourChoice = (value, def) => (value === "team" ? "team" : value == null || value === def ? "item" : "pick");
  function colourFor(choice, current, def) {
    if (choice === "item") return def == null ? null : def;
    if (choice === "team") return "team";
    return /^#[0-9a-f]{6}$/i.test(current || "") ? current : def || WHITE;
  }

  /** The panel's state from the API's hud (hud.json): every built-in filled in, hidden timers, map objects. */
  function fromApi(hud) {
    const h = hud && typeof hud === "object" ? hud : {};
    const items = {};
    const given = h.items && typeof h.items === "object" ? h.items : {};
    for (const b of BUILT_INS) items[b.key] = normalPlace(given[b.key], b.def, b.key);
    const hidden = new Set(Object.keys(given).filter((k) => /^timer:/i.test(k) && given[k] && given[k].show === false).map((k) => k.slice(6).toLowerCase()));
    const map = (Array.isArray(h.map) ? h.map : []).slice(0, MAX_MAP).map(normalMap);
    return { items, hidden, map };
  }

  /** hud.json from the state: only what differs from the zone's defaults ("{}" when nothing does). */
  function toJson(st) {
    const items = {};
    for (const b of BUILT_INS) {
      const p = st.items[b.key], diff = {};
      for (const k of ["show", "anchor", "dx", "dy", "style", "colour"]) if (p[k] !== b.def[k]) diff[k] = p[k];
      if (b.key === "banner" && p.anchor != null) Object.assign(diff, { anchor: p.anchor, dx: p.dx, dy: p.dy });
      if (Object.keys(diff).length) items[b.key] = diff;
    }
    for (const id of st.hidden) items[`timer:${id}`] = { show: false };
    const out = {};
    if (Object.keys(items).length) out.items = items;
    if (st.map.length) out.map = st.map.map((m) => ({ id: m.id, show: m.show, at: { ...m.at }, style: m.style, ...(m.colour ? { colour: m.colour } : {}) }));
    return Object.keys(out).length ? JSON.stringify({ v: 1, ...out }) : "{}";
  }

  /**
   * The owner timers to save: `fresh` (just loaded) with only place and look copied from `edits` (by id, any
   * case); ids no longer there are skipped, never brought back.
   */
  function mergeTimers(fresh, edits) {
    const byId = new Map(Object.entries(edits || {}).map(([id, e]) => [id.toLowerCase(), e]));
    const list = (fresh || []).map((t) => {
      const e = byId.get(String(t.id).toLowerCase());
      if (!e) return t;
      byId.delete(String(t.id).toLowerCase());
      return { ...t, anchor: e.anchor, dx: e.dx, dy: e.dy, style: e.style, colour: e.colour };
    });
    return { list, skipped: [...byId.keys()] };
  }

  // ---- the panel ------------------------------------------------------------------------------------
  const MAP_KINDS = [["round", "Round clock"], ["score", "Score board"], ["bases", "Base hold (over a base)"]];
  const TEAM_HEX = ["#f87171", "#60a5fa", "#4ade80", "#facc15"];

  function el(tag, attrs, ...kids) {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v == null) continue;
      if (k === "text") n.textContent = v; else if (k === "class") n.className = v; else n.setAttribute(k, v);
    }
    for (const c of kids) if (c != null) n.append(c);
    return n;
  }

  /** Draws one item's look (a sketch of what our client draws) with its box top-left at (x, y), scale zz. */
  function drawItem(ctx, item, x, y, zz, selected, W) {
    const { w, h } = boxOf(item), look = lookOf(item.style), large = largeOf(item.style);
    const colour = item.colour === "team" ? TEAM_HEX[0] : item.colour || WHITE;
    const S = (v) => v * zz, cx = x + w / 2;
    ctx.save();
    ctx.globalAlpha = item.show === false ? 0.3 : 1;
    ctx.textBaseline = "top"; ctx.textAlign = "center"; ctx.fillStyle = colour; ctx.strokeStyle = colour;
    const text = (t, ty, sc, col) => { ctx.font = `bold ${Math.max(6, 11 * sc * zz)}px monospace`; ctx.fillStyle = col || colour; ctx.fillText(t, S(cx), S(ty)); };
    if (item.kind === "text") {
      if (look === 1) { ctx.shadowColor = colour; ctx.shadowBlur = 6 * zz; }
      text(item.sample, y, large ? 2 : 1);
    } else if (item.kind === "banner") {
      if (lookOf(item.style) === 6) { ctx.globalAlpha *= 0.35; ctx.fillRect(0, S(y - 8), S(W), S(h + 16)); ctx.globalAlpha = item.show === false ? 0.3 : 1; }
      text(item.sample, y, large ? 3 : 2, look === 6 ? WHITE : colour);
    } else {
      let top = y;
      const time = "12:40";
      if (look === 2) text("10", y, large ? 8 : 6);
      else if (look === 3) {
        text(item.label ? `${item.label} ${time}` : time, y, 1);
        const bw = w, bh = Math.floor(8 * (large ? 1.5 : 1));
        ctx.strokeRect(S(x) + 0.5, S(y + 14) + 0.5, S(bw), S(bh)); ctx.fillRect(S(x), S(y + 14), S(bw * 0.6), S(bh));
      } else if (look === 4) {
        if (item.label) { text(item.label, top, 1); top += 12; }
        const r = 24 * (large ? 1.5 : 1);
        ctx.lineWidth = Math.max(2, 3 * zz);
        ctx.globalAlpha *= 0.3; ctx.beginPath(); ctx.arc(S(cx), S(top + r + 4), S(r), 0, Math.PI * 2); ctx.stroke();
        ctx.globalAlpha = item.show === false ? 0.3 : 1; ctx.beginPath(); ctx.arc(S(cx), S(top + r + 4), S(r), -Math.PI / 2, Math.PI * 0.9); ctx.stroke();
        text(time, top + r - 2, 1, WHITE);
      } else {
        if (item.label) { text(item.label, top, 1); top += look === 1 ? 13 : 12; }
        if (look === 1) { ctx.shadowColor = colour; ctx.shadowBlur = 8 * zz; text(time, top, (large ? 1.5 : 1) * 1.6); }
        else text(time, top, large ? 2 : 1);
      }
    }
    ctx.restore();
    ctx.strokeStyle = selected ? "#ffffff" : "#ffcf7a66"; ctx.lineWidth = selected ? 2 : 1;
    ctx.strokeRect(S(x) - 0.5, S(y) - 0.5, S(w) + 1, S(h) + 1);
  }

  function panel(host, opts) {
    const mv = window.mapView, LS = window.LvzScreen;
    if (!host || !mv || !LS || !window.mapOverlays) return null;
    const api = opts.api || "/arena/api";
    const st = { hud: fromApi({}), timers: [], timerEdits: {}, labels: [], sel: null, mapSel: -1, arming: null, msg: "", bad: false, dirty: false, loaded: false };

    // ---- data ----
    const arena = () => opts.arena || mv.arena;
    async function getJson(url) { const r = await fetch(url, { credentials: "same-origin" }); const j = await r.json(); if (!r.ok || !j.ok) throw new Error(j.message || "Couldn't load."); return j; }
    const fromTimersApi = (list) => (window.GameModeTimers ? GameModeTimers.fromApi(list) : list || []);
    async function load() {
      if (!arena()) { st.msg = "Open an arena to place its HUD."; draw(); return; }
      try {
        const [h, t] = await Promise.all([getJson(`${api}/gamemode/hud?arena=${encodeURIComponent(arena())}`), getJson(`${api}/gamemode/timers?arena=${encodeURIComponent(arena())}`)]);
        st.hud = fromApi(h.hud); st.timers = fromTimersApi(t.timers); st.timerEdits = {}; st.dirty = false; st.loaded = true;
        st.msg = h.problems && h.problems.length ? `The zone leaves out: ${h.problems.join(" ")}` : ""; st.bad = !!(h.problems && h.problems.length);
      } catch (e) { st.msg = e.message; st.bad = true; }
      draw(); screen.redraw(); mv.redraw();
    }
    async function save() {
      try {
        const r = await fetch(`${api}/gamemode/hud`, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ arena: arena(), hud: JSON.parse(toJson(st.hud)) }) });
        const j = await r.json();
        if (!r.ok || !j.ok) throw new Error(j.message || "Couldn't save the HUD layout.");
        let msg = j.message || "Saved.";
        if (Object.keys(st.timerEdits).length) {
          const fresh = fromTimersApi((await getJson(`${api}/gamemode/timers?arena=${encodeURIComponent(arena())}`)).timers);
          const { list, skipped } = mergeTimers(fresh, st.timerEdits);
          const body = window.GameModeTimers ? JSON.parse(GameModeTimers.toJson(list)) : list;
          const r2 = await fetch(`${api}/gamemode/timers`, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ arena: arena(), timers: body }) });
          const j2 = await r2.json();
          if (!r2.ok || !j2.ok) throw new Error(j2.message || "The layout saved, but the timers didn't.");
          if (skipped.length) msg += ` Not saved (deleted meanwhile): ${skipped.join(", ")}.`;
          st.timers = list; st.timerEdits = {};
        }
        st.msg = msg; st.bad = false; st.dirty = false;
      } catch (e) { st.msg = e.message; st.bad = true; }
      draw();
    }
    const touch = () => { st.dirty = true; st.msg = ""; draw(); screen.redraw(); mv.redraw(); };

    // every item on the screen: the built-ins, then the arena's own timers
    function items() {
      const list = BUILT_INS.map((b) => ({ ...itemFor(b.key, st.hud.items[b.key]), name: b.name }));
      for (const t of st.timers) {
        const e = st.timerEdits[t.id.toLowerCase()] || t;
        list.push({ ...itemFor(`timer:${t.id}`, { show: !st.hud.hidden.has(t.id.toLowerCase()), anchor: e.anchor, dx: e.dx, dy: e.dy, style: e.style, colour: e.colour }, t.label || t.id),
          kind: "timer", label: t.label || t.id, name: `${t.label || t.id} (your timer)`, timerId: t.id });
      }
      return list;
    }
    const selected = () => items().find((i) => i.key === st.sel) || null;
    function setPlace(key, p) {
      if (key.startsWith("timer:")) {
        const t = st.timers.find((x) => `timer:${x.id}` === key); if (!t) return;
        const id = t.id.toLowerCase(), cur = st.timerEdits[id] || { anchor: t.anchor, dx: t.dx, dy: t.dy, style: t.style, colour: t.colour };
        const next = { ...cur, ...p };
        if ("show" in p) { if (p.show) st.hud.hidden.delete(id); else st.hud.hidden.add(id); delete next.show; }
        if (["anchor", "dx", "dy", "style", "colour"].some((k) => k in p)) st.timerEdits[id] = next;
      } else Object.assign(st.hud.items[key], p);
    }

    // ---- the screen view (over the map, like the LVZ screen) ----
    const screen = (() => {
      const box = el("div", { class: "lvzscreen hudscreen" }); box.hidden = true;
      const sizeSel = el("select", { "aria-label": "Screen size" });
      const note = el("span", { class: "hint lzs-note" });
      const cv = el("canvas", { class: "lzs-canvas", tabindex: "0", "aria-label": "A player's screen: drag the HUD items where pilots should see them" });
      box.append(el("div", { class: "lzs-bar" }, sizeSel, el("span", { class: "hint", text: "Drag to place · arrows nudge · Shift: no guides" }), note), cv);
      mv.view.parentElement.append(box);
      const own = () => [Math.max(320, Math.round(window.innerWidth)), Math.max(240, Math.round(window.innerHeight))];
      sizeSel.append(new Option(`Your window (${own().join(" × ")})`, "own"), ...[[640, 480], [1024, 768], [1920, 1080]].map(([a, b]) => new Option(`${a} × ${b}`, `${a}x${b}`)));
      sizeSel.value = "1024x768";
      const size = () => (sizeSel.value === "own" ? own() : sizeSel.value.split("x").map(Number));
      let z = 1, drag = null, live = null;
      function layout() {
        const [w, h] = size(), r = mv.view.parentElement.getBoundingClientRect();
        z = Math.min(Math.max(100, r.width - 16) / w, Math.max(80, r.height - 110) / h, 2);
        const dpr = window.devicePixelRatio || 1;
        cv.style.width = Math.round(w * z) + "px"; cv.style.height = Math.round(h * z) + "px";
        cv.width = Math.round(w * z * dpr); cv.height = Math.round(h * z * dpr);
        redraw();
      }
      function redraw() {
        if (box.hidden) return;
        const [w, h] = size(), refs = LS.anchors(w, h), g = LS.hud(w, h);
        const zz = z * (window.devicePixelRatio || 1), ctx = cv.getContext("2d");
        ctx.setTransform(1, 0, 0, 1, 0, 0);
        LS.drawHud(ctx, g, refs, zz, { refs: true });
        for (const it of items()) { const [x, y] = positionOf(it, refs, w, h); drawItem(ctx, it, x, y, zz, it.key === st.sel, w); }
        if (live) {
          ctx.save(); ctx.strokeStyle = "#ff4fd8"; ctx.lineWidth = 1;
          if (live.gx) { const v = Math.round(live.gx.line ? live.gx.line.v * zz : 0) + 0.5; ctx.beginPath(); ctx.moveTo(v, 0); ctx.lineTo(v, h * zz); ctx.stroke(); }
          if (live.gy) { const v = Math.round(live.gy.line ? live.gy.line.v * zz : 0) + 0.5; ctx.beginPath(); ctx.moveTo(0, v); ctx.lineTo(w * zz, v); ctx.stroke(); }
          ctx.restore();
        }
        const it = selected();
        note.textContent = it ? `${it.name}: ${it.anchor == null ? "where the game puts banners" : `anchored to ${ANCHOR_NAMES[it.anchor]}, ${it.dx >= 0 ? "+" : ""}${it.dx}, ${it.dy >= 0 ? "+" : ""}${it.dy}`}` : "";
      }
      const pt = (e) => { const r = cv.getBoundingClientRect(); return [(e.clientX - r.left) / z, (e.clientY - r.top) / z]; };
      cv.addEventListener("pointerdown", (e) => {
        const [w, h] = size(), refs = LS.anchors(w, h), [px, py] = pt(e);
        const hit = items().reverse().find((it) => { const [x, y] = positionOf(it, refs, w, h), b = boxOf(it); return px >= x && py >= y && px <= x + b.w && py <= y + b.h; });
        st.sel = hit ? hit.key : null; draw();
        if (hit) { const [x, y] = positionOf(hit, refs, w, h); drag = { key: hit.key, ox: px - x, oy: py - y }; cv.setPointerCapture(e.pointerId); }
        redraw(); cv.focus();
      });
      cv.addEventListener("pointermove", (e) => {
        if (!drag) return;
        const [w, h] = size(), refs = LS.anchors(w, h), [px, py] = pt(e), it = items().find((i) => i.key === drag.key); if (!it) return;
        const b = boxOf(it), gl = LS.guides(w, h);
        const others = items().filter((o) => o.key !== it.key && o.show !== false).map((o) => { const [x, y] = positionOf(o, refs, w, h), ob = boxOf(o); return { x, y, w: ob.w, h: ob.h }; });
        const s = LS.snapBox(px - drag.ox, py - drag.oy, b.w, b.h, { xs: gl.xs, ys: gl.ys, others, threshold: e.shiftKey ? 0 : 6 });
        live = s; setPlace(it.key, placeAt(it, s.x, s.y, refs, s)); st.dirty = true; redraw();
      });
      const up = () => { if (drag) { drag = null; live = null; st.msg = ""; draw(); redraw(); mv.redraw(); } };
      cv.addEventListener("pointerup", up); cv.addEventListener("pointercancel", up);
      cv.addEventListener("keydown", (e) => {
        const it = selected(); if (!it) return;
        const d = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[e.key]; if (!d) return;
        e.preventDefault();
        const k = e.shiftKey ? 10 : 1, [w, h] = size(), refs = LS.anchors(w, h);
        const base = it.anchor == null ? placeAt(it, ...positionOf(it, refs, w, h), refs, { gx: { line: { ref: 1 } } }) : it;
        setPlace(it.key, { anchor: base.anchor, dx: clampOff(base.dx + d[0] * k), dy: clampOff(base.dy + d[1] * k) }); touch();
      });
      sizeSel.addEventListener("change", layout);
      window.addEventListener("resize", () => { if (!box.hidden) layout(); });
      return { show(on) { box.hidden = !on; if (on) layout(); }, redraw, get on() { return !box.hidden; } };
    })();

    // ---- the map: timers and boards at spots ----
    const labelList = () => (opts.labels ? opts.labels() : []) || [];
    const centreOf = (m) => {
      if (!m.at.label) return [m.at.x, m.at.y];
      const l = labelList().find((x) => x.name.toLowerCase() === m.at.label.toLowerCase());
      if (!l) return null;
      return l.w ? [(l.x + l.w / 2) * 16, (l.y + l.h / 2) * 16] : [l.x * 16 + 8, l.y * 16 + 8];
    };
    const mapName = (m) => (m.show.startsWith("timer:") ? `⏱ ${m.show.slice(6)}` : m.show === "score" ? "▦ Score" : m.show === "bases" ? "⏱ Base hold" : "⏱ Round");
    window.mapOverlays.push((phase, ctx, s, ox, oy) => {
      if (phase !== "above" || !mapOn.checked) return;
      ctx.save(); ctx.font = "12px Inter, system-ui, sans-serif"; ctx.textBaseline = "middle"; ctx.textAlign = "center";
      st.hud.map.forEach((m, i) => {
        const c = centreOf(m); if (!c) return;
        const x = ox + (c[0] / 16) * s, y = oy + (c[1] / 16) * s, t = mapName(m), w = ctx.measureText(t).width + 12;
        ctx.fillStyle = "#000000b0"; ctx.fillRect(x - w / 2, y - 10, w, 20);
        ctx.strokeStyle = i === st.mapSel ? "#ffffff" : "#ffcf7a"; ctx.lineWidth = i === st.mapSel ? 2 : 1; ctx.strokeRect(x - w / 2 + 0.5, y - 9.5, w - 1, 19);
        ctx.fillStyle = "#ffcf7a"; ctx.fillText(t, x, y);
      });
      ctx.restore();
    });
    const view = mv.view;
    const worldAt = (e) => {
      const cam = mv.cam, r = view.getBoundingClientRect();
      const sx = ((e.clientX - r.left) * view.width) / r.width, sy = ((e.clientY - r.top) * view.height) / r.height;
      return [Math.round((sx - view.width / 2) / cam.z + cam.x), Math.round((sy - view.height / 2) / cam.z + cam.y)];
    };
    const labelAt = (px, py) => labelList().find((l) => l.w ? px >= l.x * 16 && py >= l.y * 16 && px < (l.x + l.w) * 16 && py < (l.y + l.h) * 16
      : Math.hypot(px - (l.x * 16 + 8), py - (l.y * 16 + 8)) <= 24);
    let mdrag = null;
    view.addEventListener("pointerdown", (e) => {
      if (!mapOn.checked || e.button !== 0 || e.ctrlKey || e.metaKey) return;
      const [px, py] = worldAt(e), zoom = mv.cam.z * 16 / 16;
      let i = st.hud.map.findIndex((m) => { const c = centreOf(m); return c && Math.hypot(c[0] - px, c[1] - py) * zoom <= 24; });
      if (i < 0 && !st.arming) return; // the editor's own tools have it
      e.stopImmediatePropagation(); e.preventDefault();
      if (i < 0) {
        if (st.hud.map.length >= MAX_MAP) { st.msg = `At most ${MAX_MAP} timers and boards on the map.`; st.bad = true; draw(); return; }
        const l = labelAt(px, py);
        if (st.arming === "bases" && !(l && l.kind === "base")) { st.msg = "A base hold goes over a base: click inside one of the map's base labels."; st.bad = true; draw(); return; }
        let n = st.hud.map.length + 1;
        while (st.hud.map.some((m) => m.id === `m${n}`)) n++;
        st.hud.map.push(newMapObject(st.arming, l ? { label: l.name } : { x: Math.max(0, Math.min(16383, px)), y: Math.max(0, Math.min(16383, py)) }, `m${n}`));
        i = st.hud.map.length - 1; st.arming = null; addSel.value = "";
        touch();
      }
      st.mapSel = i; st.sel = null; mdrag = { i, moved: false }; view.setPointerCapture(e.pointerId); draw(); mv.redraw();
    }, true);
    view.addEventListener("pointermove", (e) => {
      if (!mdrag) return;
      e.stopImmediatePropagation();
      const [px, py] = worldAt(e), m = st.hud.map[mdrag.i], l = labelAt(px, py);
      m.at = l && (m.show !== "bases" || l.kind === "base") ? { label: l.name } : m.show === "bases" ? m.at : { x: Math.max(0, Math.min(16383, px)), y: Math.max(0, Math.min(16383, py)) };
      mdrag.moved = true; mv.redraw();
    }, true);
    const mup = (e) => { if (!mdrag) return; e.stopImmediatePropagation(); if (mdrag.moved) touch(); mdrag = null; };
    view.addEventListener("pointerup", mup, true); view.addEventListener("pointercancel", mup, true);
    window.addEventListener("keydown", (e) => {
      if (!mapOn.checked || st.mapSel < 0 || e.target.closest?.("input, select, textarea, dialog")) return;
      if (e.key === "Delete") { e.preventDefault(); e.stopImmediatePropagation(); st.hud.map.splice(st.mapSel, 1); st.mapSel = -1; touch(); }
      else if (e.key === "Escape") { e.preventDefault(); e.stopImmediatePropagation(); st.mapSel = -1; st.arming = null; addSel.value = ""; draw(); mv.redraw(); }
    }, true);

    // ---- the panel's controls ----
    const screenOn = el("input", { type: "checkbox" }), mapOn = el("input", { type: "checkbox" });
    const list = el("ul", { class: "lblist hudlist" }), form = el("div", { class: "lbform hudform" });
    const addSel = el("select", { "aria-label": "Add a timer or board to the map" });
    const saveBtn = el("button", { type: "button", class: "hot small" });
    const msg = el("p", { class: "hint" });
    host.replaceChildren(el("p", { class: "kicker", text: "HUD (our clients)" }),
      el("p", { class: "hint", text: "Where the browser game and the desktop client show this arena's timers, score line, lives and banners, and timers and boards on the map. Saved changes are live for pilots at once." }),
      el("div", { class: "row lbtoggles" }, el("label", { class: "hint" }, screenOn, " Player's screen"), el("label", { class: "hint" }, mapOn, " On the map")),
      list, form, addSel, el("div", { class: "row" }, saveBtn), msg);
    // The map editor's handover (lvz-layer.js, labels-layer.js): one panel owns map clicks and the view over the map;
    // "map:pointer" { owner } says who took them, "map:tool" that a drawing tool or tile was picked.
    const takePointer = () => window.dispatchEvent(new CustomEvent("map:pointer", { detail: { owner: "hud" } }));
    const letGo = () => {
      if (screenOn.checked) { screenOn.checked = false; screen.show(false); }
      if (mapOn.checked) { mapOn.checked = false; st.arming = null; st.mapSel = -1; addSel.value = ""; mv.redraw(); }
      draw();
    };
    const openScreen = () => { if (!screenOn.checked) { screenOn.checked = true; screen.show(true); } takePointer(); };
    screenOn.addEventListener("change", () => { screen.show(screenOn.checked); if (screenOn.checked) takePointer(); draw(); });
    mapOn.addEventListener("change", () => {
      if (mapOn.checked) window.dispatchEvent(new CustomEvent("map:pointer", { detail: { owner: "hud" } }));
      else { st.arming = null; st.mapSel = -1; addSel.value = ""; }
      draw(); mv.redraw();
    });
    window.addEventListener("map:pointer", (e) => { if (e.detail && e.detail.owner !== "hud") letGo(); });
    window.addEventListener("map:tool", letGo);
    new MutationObserver(() => { if (document.body.classList.contains("lvzplacing")) letGo(); }) // LVZ placing starts without an event
      .observe(document.body, { attributes: true, attributeFilter: ["class"] });
    addSel.addEventListener("change", () => {
      if (!addSel.value) return;
      if (!mapOn.checked) { mapOn.checked = true; mapOn.dispatchEvent(new Event("change")); }
      st.arming = addSel.value; st.msg = st.arming === "bases" ? "Click inside a base on the map." : "Click the map (or a label) to put it there."; st.bad = false; draw();
    });
    saveBtn.addEventListener("click", save);

    function select(options, value, onSet, label) {
      const s = el("select", { "aria-label": label });
      for (const [v, text] of options) { const o = el("option", { value: String(v), text }); if (String(v) === String(value)) o.selected = true; s.append(o); }
      s.addEventListener("change", () => onSet(s.value));
      return s;
    }
    function colourControls(item, value, def, onSet) {
      const choice = colourChoice(value, def);
      const kind = select(colourOptions(item), choice, (v) => onSet(colourFor(v, value, def)), "Colour");
      const pick = el("input", { type: "color", value: /^#[0-9a-f]{6}$/i.test(value || "") ? value : /^#[0-9a-f]{6}$/i.test(def || "") ? def : WHITE, "aria-label": "Colour" });
      pick.addEventListener("change", () => onSet(pick.value.toLowerCase()));
      if (choice !== "pick") pick.hidden = true;
      return [kind, pick];
    }
    const defColour = (it) => { const b = builtIn(it.key); if (b) return b.def.colour; const t = st.timers.find((x) => `timer:${x.id}` === it.key); return t ? t.colour : null; };
    const row = (label, ...c) => el("div", { class: "gmrow2" }, el("div", { class: "gmlab" }, el("b", { text: label })), el("div", { class: "gmval" }, ...c));

    function draw() {
      list.replaceChildren();
      for (const it of items()) {
        const shown = el("input", { type: "checkbox", "aria-label": `Show ${it.name}` }); shown.checked = it.show !== false;
        shown.addEventListener("change", () => { setPlace(it.key, { show: shown.checked }); touch(); });
        const b = el("button", { type: "button", class: "linkish" + (it.key === st.sel ? " on" : ""), text: it.name });
        b.addEventListener("click", () => { st.sel = it.key; st.mapSel = -1; openScreen(); draw(); screen.redraw(); mv.redraw(); });
        list.append(el("li", {}, shown, " ", b));
      }
      form.replaceChildren();
      const it = selected();
      if (it) {
        const looks = it.kind === "text" ? TEXT_LOOKS : it.kind === "banner" ? BANNER_LOOKS : LOOKS;
        form.append(el("p", { class: "hint", text: it.name }),
          row("Look", select(looks, lookOf(it.style), (v) => { setPlace(it.key, { style: style(+v, largeOf(it.style)) }); touch(); }, "Look"),
            select([[0, "Small"], [1, "Large"]], largeOf(it.style) ? 1 : 0, (v) => { setPlace(it.key, { style: style(lookOf(it.style), v === "1") }); touch(); }, "Size")),
          row("Colour", ...colourControls(it, it.colour, defColour(it), (c) => { setPlace(it.key, { colour: c }); touch(); })));
        if (it.kind === "banner" && it.anchor != null) {
          const back = el("button", { type: "button", class: "small ghost", text: "Back to where the game puts it" });
          back.addEventListener("click", () => { setPlace("banner", { anchor: null, dx: 0, dy: 0 }); touch(); });
          form.append(back);
        }
      }
      const m = st.hud.map[st.mapSel];
      if (m) {
        const shows = [...MAP_KINDS, ...st.timers.map((t) => [`timer:${t.id}`, `${t.label || t.id} (your timer)`])];
        const looks = m.show === "score" ? TEXT_LOOKS : LOOKS.filter(([v]) => v !== 2);
        form.append(el("p", { class: "hint", text: `On the map: ${m.at.label ? `over ${m.at.label}` : `at ${m.at.x}, ${m.at.y}`}` }),
          row("Shows", select(shows, m.show, (v) => { m.show = v; if (v === "bases" && !m.at.label) { st.msg = "Drag it onto a base."; st.bad = true; } touch(); }, "Shows")),
          row("Look", select(looks, lookOf(m.style), (v) => { m.style = style(+v, largeOf(m.style)); touch(); }, "Look"),
            select([[0, "Small"], [1, "Large"]], largeOf(m.style) ? 1 : 0, (v) => { m.style = style(lookOf(m.style), v === "1"); touch(); }, "Size")),
          row("Colour", ...colourControls({ key: m.show }, m.colour, null, (c) => { m.colour = c; touch(); })));
        const del = el("button", { type: "button", class: "small ghost", text: "Remove from the map" });
        del.addEventListener("click", () => { st.hud.map.splice(st.mapSel, 1); st.mapSel = -1; touch(); });
        form.append(del);
      }
      addSel.replaceChildren(el("option", { value: "", text: "+ Put a timer or board on the map…" }),
        ...[...MAP_KINDS, ...st.timers.map((t) => [`timer:${t.id}`, `${t.label || t.id} (your timer)`])].map(([v, t]) => el("option", { value: v, text: t })));
      addSel.value = st.arming || "";
      addSel.disabled = !st.loaded || st.hud.map.length >= MAX_MAP;
      saveBtn.textContent = st.dirty ? "Save HUD" : "Saved"; saveBtn.disabled = !st.dirty || !st.loaded;
      msg.textContent = st.msg; msg.className = st.bad ? "hint gmwarn" : "hint";
    }

    if (location.hash === "#hud") { openScreen(); host.scrollIntoView({ block: "nearest" }); }
    draw();
    let tries = 0;
    const start = () => (arena() || tries++ > 40 ? load() : setTimeout(start, 250)); // editor.js learns the arena from /me
    start();
    return { reload: load, redraw: () => { draw(); screen.redraw(); } };
  }
  const ANCHOR_NAMES = ["the screen's top-left", "the screen centre", "the screen's bottom-right", "the player list", "the left item column's top", "the left item column's bottom",
    "below the energy bar", "the chat", "the radar", "the radar text", "the right item column's top", "the right item column's bottom"];

  function mount(host, opts) { return typeof document === "undefined" ? null : panel(host, opts || {}); }

  // In the map editor: mounts itself on #hudpanel once editor.js has set up window.mapView (this loads after it).
  if (typeof document !== "undefined" && document.getElementById) {
    const go = () => {
      const host = document.getElementById("hudpanel");
      if (!host || !window.mapView) return;
      const mv = window.mapView;
      mount(host, { labels: () => (window.GameLabels && window.Elvl && mv.prefix ? GameLabels.fromRegions(Elvl.regions(mv.prefix)) : []) });
    };
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", go); else go();
  }

  return { LOOKS, TEXT_LOOKS, BANNER_LOOKS, BUILT_INS, MAX_MAP, newMapObject, colourOptions, colourChoice, colourFor, style, lookOf, largeOf, itemFor, boxOf, placeAt, positionOf, fromApi, toJson, mergeTimers, mount };
});
