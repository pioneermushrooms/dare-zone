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
      at: where, style: int(o.style, 0, 0, 9), colour: colourOk(c) ? c.toLowerCase() : WHITE };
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
    if (st.map.length) out.map = st.map.map((m) => ({ id: m.id, show: m.show, at: { ...m.at }, style: m.style, colour: m.colour }));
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
  function mount(host, opts) { return mountPanel(host, opts); }
  let mountPanel = () => null;
  if (typeof document !== "undefined") mountPanel = (host, opts) => panel(host, opts);

  function panel() { return null; }

  return { LOOKS, TEXT_LOOKS, BANNER_LOOKS, BUILT_INS, MAX_MAP, style, lookOf, largeOf, itemFor, boxOf, placeAt, positionOf, fromApi, toJson, mergeTimers, mount };
});
