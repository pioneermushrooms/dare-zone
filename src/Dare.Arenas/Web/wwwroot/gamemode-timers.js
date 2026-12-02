// The Timers panel of the Game mode tab: an arena's live HUD timers (arenas/<arena>/timers.json, read by the zone's
// HudTimers.Parse). Game events start, stop or restart a timer; when it runs out its end actions run. Pure part
// (fromJson, toJson, fromApi, validate, EVENTS, describe) runs in node tests; mount(host, { arena, api }) draws the
// panel and saves through GET/POST <api>/gamemode/timers. Text goes in with textContent only.
// Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md (and 2026-11-28-live-hud-timers-design.md).
"use strict";
(function (root, factory) {
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GameModeTimers = api;
})(typeof self !== "undefined" ? self : this, () => {
  const MAX_TIMERS = 16, MAX_SECONDS = 86400;
  // Every game event the zone raises (dotted, as HudEvent sends them), with plain words for the menus.
  const EVENTS = [
    ["round.started", "round start"], ["round.ended", "round end"], ["round.won", "a team wins the round"],
    ["score.reached", "a team reaches the target score"],
    ["flag.taken", "a flag is picked up"], ["flag.dropped", "a flag is dropped"], ["flag.captured", "a flag is captured"],
    ["flag.returned", "a flag goes home"], ["flag.hold.started", "a team holds every flag"],
    ["flag.hold.cancelled", "a flag hold is broken"], ["flag.hold.won", "a flag hold wins"],
    ["base.started", "a team starts holding a base"], ["base.contested", "a base hold is broken"], ["base.held", "a team holds a base"],
    ["pilot.out", "a pilot runs out of lives"], ["team.out", "a team runs out of lives"],
    ["king.started", "King of the Hill starts"], ["king.ended", "King of the Hill ends"], ["goal.scored", "a goal is scored"],
  ].map(([id, name]) => ({ id, name }));
  const ACTIONS = [["message", "Arena message"], ["banner", "Banner"], ["start", "Start timer"], ["endround", "End the round"]];
  const ANCHORS = ["Top-left of the screen", "Screen centre", "Bottom-right of the screen", "Stats box, lower right", "Top-right of specials",
    "Bottom-right of specials", "Below energy bar", "Top-left of chat", "Top-left of radar", "Top-left of radar text", "Top-left of weapons", "Bottom-left of weapons"];
  const TEAMS = ["Red", "Blue", "Green", "Yellow"];
  // A timer's look (our client draws it; style = look x 2 + large, as hud-layer.js and the zone's DareHud.Style).
  const LOOKS = [[0, "Plain"], [1, "Digital"], [2, "Big centre countdown"], [3, "Bar"], [4, "Ring"]];

  const int = (v, d, lo, hi) => { const n = Math.round(+v); return Number.isFinite(n) ? Math.max(lo, Math.min(hi, n)) : d; };
  const strs = (v) => (Array.isArray(v) ? v.filter((x) => typeof x === "string").map((x) => x.trim()).filter(Boolean).slice(0, 8) : []);
  const hex2 = (n) => n.toString(16).padStart(2, "0");

  /** One timer with every field filled in, as the panel edits it. */
  function normal(t) {
    const o = t && typeof t === "object" ? t : {};
    let colour = typeof o.colour === "string" ? o.colour : typeof o.color === "string" ? o.color : null;
    if (colour == null && Number.isFinite(+o.rgba) && o.rgba != null) colour = "#" + [24, 16, 8].map((s) => hex2((o.rgba >>> s) & 255)).join("");
    if (!/^#[0-9a-f]{6}$/i.test(colour || "")) colour = "#ffffff";
    const id = typeof o.id === "string" ? o.id.trim() : "";
    return {
      id, label: typeof o.label === "string" ? o.label : id,
      seconds: int(o.seconds, 60, 0, MAX_SECONDS), anchor: int(o.anchor, 6, 0, 11), dx: int(o.dx, 0, -2048, 2047), dy: int(o.dy, 0, -2048, 2047),
      style: int(o.style, 1, 0, 9), colour: colour.toLowerCase(), team: Number.isFinite(+o.team) && o.team !== null && o.team !== "" ? int(o.team, 0, 0, 9999) : null,
      start: strs(o.start), stop: strs(o.stop), restart: strs(o.restart), end: strs(o.end),
    };
  }

  function fromJson(text) {
    try { const v = JSON.parse(text); return Array.isArray(v) ? v.map(normal) : []; } catch { return []; }
  }
  const fromApi = (list) => (Array.isArray(list) ? list.map(normal) : []);

  /** The JSON the zone reads (team left out for everyone). */
  function toJson(list) {
    return JSON.stringify(list.map((t) => {
      const o = { id: t.id, label: t.label, seconds: t.seconds, anchor: t.anchor, dx: t.dx, dy: t.dy, style: t.style, colour: t.colour };
      if (t.team != null) o.team = t.team;
      for (const k of ["start", "stop", "restart", "end"]) o[k] = t[k];
      return o;
    }));
  }

  /** What's wrong with the list, in a sentence, or null (the zone's HudTimers.Parse rules, plus start: targets). */
  function validate(list) {
    if (list.length > MAX_TIMERS) return `An arena can have at most ${MAX_TIMERS} timers.`;
    const seen = new Set();
    for (const t of list) {
      if (!t.id) return "Every timer needs a name.";
      if (seen.has(t.id.toLowerCase())) return `Two timers are called ${t.id}.`;
      seen.add(t.id.toLowerCase());
      if (!(t.seconds >= 1 && t.seconds <= MAX_SECONDS)) return `${t.id}: the time must be between 1 second and 24 hours.`;
    }
    for (const t of list)
      for (const a of t.end) {
        const x = action(a);
        if (x.kind === "start" && !seen.has(x.arg.toLowerCase())) return `${t.id}: there's no timer called ${x.arg} to start.`;
      }
    return null;
  }

  /** The events a timer can listen to: the zone's, plus each timer's end. */
  const eventsFor = (list) => [...EVENTS, ...list.filter((t) => t.id).map((t) => ({ id: `timer.ended:${t.id}`, name: `${t.label || t.id} ends` }))];

  function action(text) {
    const i = text.indexOf(":");
    const kind = (i < 0 ? text : text.slice(0, i)).trim().toLowerCase();
    return { kind, arg: i < 0 ? "" : text.slice(i + 1).trim() };
  }
  const actionText = (a) => (a.kind === "endround" ? "endround" : `${a.kind}:${a.arg}`);

  const clock = (s) => `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
  const eventName = (id, list) => (eventsFor(list || []).find((e) => e.id === id) || { name: id }).name;
  function actionWords(a) {
    const x = action(a);
    return x.kind === "message" ? `message “${x.arg}”` : x.kind === "banner" ? `banner “${x.arg}”`
      : x.kind === "start" ? `start ${x.arg}` : x.kind === "endround" ? "end the round" : a;
  }

  /** One line about a timer. */
  function describe(t, list) {
    const parts = [`${t.label || t.id}: ${clock(t.seconds)}`];
    if (t.start.length) parts.push(`starts on ${t.start.map((e) => eventName(e, list)).join(" or ")}`);
    if (t.restart.length) parts.push(`restarts on ${t.restart.map((e) => eventName(e, list)).join(" or ")}`);
    if (t.stop.length) parts.push(`stops on ${t.stop.map((e) => eventName(e, list)).join(" or ")}`);
    let s = parts.join(", ");
    if (t.end.length) s += `; then ${t.end.map(actionWords).join(", ")}`;
    return s + ".";
  }

  // ---- the panel ------------------------------------------------------------------------------
  function el(tag, attrs, ...kids) {
    const n = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (v == null) continue;
      if (k === "text") n.textContent = v; else if (k === "class") n.className = v; else n.setAttribute(k, v);
    }
    for (const c of kids) if (c != null) n.append(c);
    return n;
  }

  function mount(host, opts) {
    const st = { list: [], dirty: false, msg: "", bad: false, loading: true };
    const url = `${opts.api}/gamemode/timers`;
    const wrap = el("div", { class: "gmtimers" });
    host.append(wrap);

    async function load() {
      try {
        const r = await fetch(`${url}?arena=${encodeURIComponent(opts.arena)}`, { credentials: "same-origin" });
        const j = await r.json();
        if (!r.ok || !j.ok) throw new Error(j.message || "Couldn't load the timers.");
        st.list = fromApi(j.timers);
      } catch (e) { st.msg = e.message; st.bad = true; }
      st.loading = false;
      draw();
    }

    async function save() {
      const why = validate(st.list);
      if (why) { st.msg = why; st.bad = true; draw(); return; }
      try {
        const r = await fetch(url, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ arena: opts.arena, timers: JSON.parse(toJson(st.list)) }) });
        const j = await r.json();
        st.msg = j.message || (r.ok ? "Saved." : "Couldn't save the timers."); st.bad = !r.ok || !j.ok;
        if (!st.bad) st.dirty = false;
      } catch { st.msg = "Couldn't save the timers."; st.bad = true; }
      draw();
    }

    const touch = () => { st.dirty = true; st.msg = ""; draw(); };
    const button = (text, fn, cls = "small ghost") => { const b = el("button", { type: "button", class: cls, text }); b.addEventListener("click", fn); return b; };
    function input(value, onSet, attrs) {
      const n = el("input", { ...attrs, value: String(value) });
      n.addEventListener("change", () => onSet(n.value));
      return n;
    }
    function select(options, value, onSet, label) {
      const s = el("select", { "aria-label": label });
      for (const [v, text] of options) { const o = el("option", { value: String(v), text }); if (String(v) === String(value)) o.selected = true; s.append(o); }
      s.addEventListener("change", () => onSet(s.value));
      return s;
    }
    const line = (label, ...controls) => el("div", { class: "gmrow2" }, el("div", { class: "gmlab" }, el("b", { text: label })), el("div", { class: "gmval" }, ...controls));

    function events(t, key, label) {
      const box = el("span", { class: "gmchips" });
      for (const e of t[key]) box.append(el("span", { class: "gmchip" }, eventName(e, st.list) + " ", button("×", () => { t[key] = t[key].filter((x) => x !== e); touch(); }, "linkish small")));
      const opts = [["", "+ add"], ...eventsFor(st.list).filter((e) => !t[key].includes(e.id) && e.id !== `timer.ended:${t.id}`).map((e) => [e.id, e.name])];
      box.append(select(opts, "", (v) => { if (v) { t[key] = [...t[key], v]; touch(); } }, label));
      return box;
    }

    function ends(t) {
      const box = el("div", { class: "gmends" });
      t.end.forEach((a, i) => {
        const x = action(a);
        const kind = select(ACTIONS, x.kind, (v) => { t.end[i] = actionText({ kind: v, arg: x.arg }); touch(); }, "What happens");
        const arg = x.kind === "endround" ? null : x.kind === "start"
          ? select([["", "choose"], ...st.list.filter((o) => o !== t && o.id).map((o) => [o.id, o.label || o.id])], x.arg, (v) => { t.end[i] = actionText({ kind: "start", arg: v }); touch(); }, "Timer to start")
          : input(x.arg, (v) => { t.end[i] = actionText({ kind: x.kind, arg: v.slice(0, 200) }); touch(); }, { type: "text", maxlength: "200", class: "textval", "aria-label": "Text" });
        box.append(el("div", { class: "gmend" }, kind, arg, button("Remove", () => { t.end.splice(i, 1); touch(); })));
      });
      if (t.end.length < 8) box.append(button("+ Add what happens", () => { t.end.push("message:"); touch(); }));
      return box;
    }

    function card(t) {
      const c = el("div", { class: "gmtimer" });
      c.append(el("p", { class: "small", text: describe(t, st.list) }),
        line("Name", input(t.id, (v) => { const old = t.id; t.id = v.trim().slice(0, 32); if (t.label === old || !t.label) t.label = t.id; touch(); }, { type: "text", maxlength: "32", class: "textval", "aria-label": "Timer name" })),
        line("Label on screen", input(t.label, (v) => { t.label = v.slice(0, 32); touch(); }, { type: "text", maxlength: "32", class: "textval", "aria-label": "Label" })),
        line("Time", input(t.seconds, (v) => { t.seconds = int(v, 60, 1, MAX_SECONDS); touch(); }, { type: "number", min: "1", max: String(MAX_SECONDS), class: "numval", "aria-label": "Seconds" }), el("span", { class: "dim small", text: " seconds" })),
        line("Starts on", events(t, "start", "Starts on")),
        line("Restarts on", events(t, "restart", "Restarts on")),
        line("Stops on", events(t, "stop", "Stops on")),
        line("When it ends", ends(t)),
        line("Shown to", select([["", "Everyone"], ...TEAMS.map((n, i) => [i, n + " team"])], t.team ?? "", (v) => { t.team = v === "" ? null : +v; touch(); }, "Shown to")),
        line("Position", select(ANCHORS.map((n, i) => [i, n]), t.anchor, (v) => { t.anchor = +v; touch(); }, "Position"),
          select(LOOKS, Math.floor(t.style / 2), (v) => { t.style = +v * 2 + (t.style % 2); touch(); }, "Look"),
          select([[1, "Large"], [0, "Small"]], t.style % 2, (v) => { t.style = Math.floor(t.style / 2) * 2 + +v; touch(); }, "Size"),
          input(t.colour, (v) => { t.colour = v; touch(); }, { type: "color", "aria-label": "Colour" }),
          el("a", { href: `/arena/map?arena=${encodeURIComponent(opts.arena)}#hud`, class: "small", text: " Place it on the screen" })),
        el("div", { class: "gmnav" }, button("Delete timer", () => { st.list = st.list.filter((x) => x !== t); touch(); })));
      return c;
    }

    function draw() {
      wrap.replaceChildren();
      wrap.append(el("p", { class: "gmq", text: `Timers in ${opts.arena}` }),
        el("p", { class: "dim small", text: "Timers show on our clients' screens (the browser game and the desktop client). Game events start and stop them; when one runs out it can send a message, show a banner, start another timer or end the round. They belong to this arena and run as soon as you save." }));
      if (st.loading) { wrap.append(el("p", { class: "dim small", text: "Loading…" })); return; }
      for (const t of st.list) wrap.append(card(t));
      const add = button("+ Add a timer", () => {
        let n = st.list.length + 1;
        while (st.list.some((x) => x.id.toLowerCase() === `timer${n}`)) n++;
        st.list.push(normal({ id: `timer${n}`, label: `Timer ${n}`, seconds: 60, start: ["round.started"] })); touch();
      });
      add.disabled = st.list.length >= MAX_TIMERS;
      const saveBtn = button(st.dirty ? "Save timers" : "Saved", save, "hot");
      saveBtn.disabled = !st.dirty;
      wrap.append(el("div", { class: "gmnav" }, add, saveBtn), st.msg ? el("p", { class: st.bad ? "gmwarn small" : "gmok small", text: st.msg }) : null);
    }

    draw();
    load();
  }

  return { EVENTS, ACTIONS, ANCHORS, LOOKS, fromJson, fromApi, toJson, validate, eventsFor, action, actionText, describe, mount };
});
