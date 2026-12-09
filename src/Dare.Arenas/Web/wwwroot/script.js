// The Arena Editor's Script tab: the arena's scripts (game.lua and scripts/<name>.lua, up to 8), each with one On/Off switch that
// means "this script runs in this arena"; edit and save one, read its log, copy an example, download or delete its saved data.
// The arena's public/private setting is not here (it is on Overview): the switch on this tab is only ever a script's.
// Pure parts (statusOf, errorLine, logLines, sizeText, draftKey, scriptRows, newScriptProblem, ...) run in node tests. The DOM part
// uses app.js (API, getJson, postJson) and script-editor.js (ScriptEditor, ScriptEditorCore). All text goes in with
// textContent: the script, the log, the reference and every message can contain anything, and none of it is ever HTML.
"use strict";
(function (root, factory) {
  const api = factory(root);
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.ScriptTab = api.ScriptTab, root.ScriptTabCore = api;
})(typeof self !== "undefined" ? self : this, (root) => {
  const MAX_BYTES = 65536;
  const LOG_EVERY_MS = 5000;

  // ---- pure ---------------------------------------------------------------------------------------------------------
  /** The status line of a GET reply: {kind: "running"|"idle"|"off"|"staff"|"none", text}. A staff lock wins over everything. */
  function statusOf(reply) {
    if (!reply) return { kind: "none", text: "" };
    if (reply.staffLock) return { kind: "staff", text: cap(reply.offReason) || `Switched off by staff (${reply.staffLock.by})` };
    if (reply.on) return { kind: "running", text: "Running" };
    if (reply.enabled === false) return { kind: "off", text: reply.offReason ? cap(reply.offReason) : "Switched off" };
    if (!reply.source) return { kind: "none", text: "No script yet" };
    return { kind: "idle", text: "Runs when someone is in the arena" }; // switched on, but the arena isn't running
  }
  /** The switch follows "switched on" (enabled), not "running": what the button says, what it sends, and whether Reload shows. */
  function toggleView(reply) {
    const enabled = !!(reply && reply.enabled);
    return { label: enabled ? "Switch off" : "Switch on", send: !enabled, reload: !!(reply && reply.on) };
  }
  /** The name the zone really used (S1 maps "foo" to its live draft "#foo"): what the tab shows, confirms and wipes. */
  const resolvedName = (arena, reply) => (reply && typeof reply.arena === "string" && reply.arena) || arena;
  /** The line shown when the picked arena is served by its draft, else "". */
  function draftNote(arena, reply) {
    const r = resolvedName(arena, reply);
    return r !== arena ? `This arena is built from its draft ${r}: this is ${r}'s script; ?publish puts it live.` : "";
  }
  /**
   * What a public arena's tab says above its scripts. who: {zoneArena: staff-run, no player owner; canPrivacy: the signed-in pilot
   * owns it; owner: the owner's name}. Never says scripts run only in drafts or private arenas: in a public arena a script runs
   * once its owner switches it on.
   */
  function publicNote(arena, who) {
    const w = who || {};
    if (w.zoneArena) return `Scripts don't run in zone arenas. You can read ${arena}'s scripts, the examples and the reference here.`;
    const lead = "Each script runs here while its switch is On. Switching one On publishes the copy shown, so that copy is what runs. Scripts can't be edited in a live public arena: ";
    if (w.canPrivacy) return lead + "edit them in the arena's draft and ?publish, or make the arena private on Overview while you work on them.";
    return lead + `edit them in the arena's draft, or ask the owner${w.owner ? ` (${w.owner})` : ""}.`;
  }
  /**
   * Whether the signed-in pilot may switch an arena public/private (and discard it): its real owner, from the /me reply. Staff
   * running an arena they don't own get the "owner" role for editing, but the store refuses them these; a draft has no privacy.
   * (Overview's switch uses this too.)
   */
  function canChangePrivacy(me) {
    if (!me || me.role !== "owner" || !me.owner || String(me.arena || "").startsWith("#")) return false;
    const mine = (me.arenas || []).find(a => a.name === me.arena);
    return !!mine && !mine.staff;
  }
  /** Which note the tab shows: "public" (a live public arena: switch only, no editing) or "" (a draft or private arena: nothing to say). */
  const noteKind = (info, reply) => publicView(info, reply) ? "public" : "";
  /**
   * The script list's rows from a GET reply, in running order: {name, file, on: the switch, running, why, removed, locked, pin}.
   * pin (a public arena): "unpublished" or "changed" when switching on would publish the arena's copy, else null.
   */
  function scriptRows(reply) {
    return ((reply && reply.scripts) || []).map(r => ({
      name: String(r.name), file: String(r.file || ""), on: !!r.switchOn, running: !!r.on, why: r.why ? String(r.why) : "",
      removed: r.hasFile === false, locked: !!r.staffLock,
      pin: r.pin === "unpublished" || r.pin === "changed" ? r.pin : null,
    }));
  }
  /**
   * Why this role can't switch the row on, or null. In a public arena switching on publishes the arena's copy, which only its owner
   * may do: a co-mod's switch on a copy that isn't published is disabled, with this as its reason. Switching off is never blocked here.
   */
  function switchBlock(row, role, publicArena) {
    if (!publicArena || role === "owner" || !row || !row.pin || row.on) return null;
    return row.pin === "changed"
      ? "This copy changed since it was published: only the arena's owner can switch it on (that publishes it)."
      : "This script isn't published: only the arena's owner can switch it on (that publishes it).";
  }
  /** The owner's confirm before an On that publishes a changed copy over the published one, or null: no confirm. */
  const publishConfirm = (row, role, publicArena, on) =>
    on && publicArena && role === "owner" && row && row.pin === "changed" ? "Publish the arena's current file?" : null;
  /** The line under a script's name: "Running", or why not. */
  const rowStatus = row => row.running ? "Running" : row.why || (row.on ? "On" : "Off");
  /** A new script's name: refused with why, or null. Names are 1-24 lowercase letters, digits and '-'; "game" is game.lua. */
  function newScriptProblem(name, existing, max) {
    const n = String(name || "").trim();
    if (!/^[a-z0-9-]{1,24}$/.test(n)) return "A script name is 1 to 24 lowercase letters, digits and '-'.";
    if ((existing || []).includes(n)) return `There is already a script ${n}.`;
    if ((existing || []).length >= (max || 8)) return `An arena has at most ${max || 8} scripts.`;
    return null;
  }
  /** The file a script is saved in: game.lua, or scripts/<name>.lua. */
  const fileOf = script => !script || script === "game" ? "game.lua" : `scripts/${script}.lua`;
  /** An example's button: "Use this" puts it in the editor to save; where nothing can be saved, "Read" just shows it. */
  const exampleButton = readOnly => readOnly ? "Read" : "Use this";
  /** The server's text with CRLF turned into LF, so the editor and "saved" agree and a CRLF file isn't "changed". */
  const normalizeSource = s => String(s == null ? "" : s).replace(/\r\n/g, "\n");
  function cap(s) { return s ? s[0].toUpperCase() + s.slice(1) : s; }

  const LINE_REF = /(?:game|scripts\/[a-z0-9-]{1,24})\.lua line (\d+)/;
  /** "game.lua line 12: x" (or "scripts/ladder.lua line 12") -> 12; anything without that phrase -> null. */
  function errorLine(message) {
    const m = LINE_REF.exec(String(message == null ? "" : message));
    return m ? +m[1] : null;
  }
  /** The log as rows: {text, error, line}: a line naming "game.lua line N" (or saying it failed) is an error. */
  function logLines(lines) {
    return (lines || []).map(l => {
      const text = String(l == null ? "" : l);
      const line = errorLine(text);
      return { text, error: line !== null || /\b(error|failed|couldn't|switched off)\b/i.test(text), line };
    });
  }
  /** Where "game.lua line N" sits inside a log text, so the page can make just that part a link: [start, end) or null. */
  function lineRef(text) {
    const m = LINE_REF.exec(text);
    return m ? [m.index, m.index + m[0].length] : null;
  }
  /** "3.1 KB of 64 KB". */
  function sizeText(bytes) { return `${(bytes / 1024).toFixed(1)} KB of ${MAX_BYTES / 1024} KB`; }
  const draftKey = (arena, script) => "script-draft:" + arena + (script && script !== "game" ? "/" + script : "");
  /** What deleting a script's saved data needs typed ("<arena>/<script>", when the zone asks for it), or null: one confirm. */
  const deleteConfirmOf = reply => (reply && typeof reply.deleteConfirm === "string" && reply.deleteConfirm) || null;
  /** Scripts are edited in drafts and private arenas; a live public arena's are switched here, not edited. Until the zone answers, a public arena without a draft is taken as public. */
  const isPublic = info => !!info && !info.private && !info.hasDraft && !String(info.arena || "").startsWith("#");
  /** Whether the tab shows the public (read-only) view: the zone's answer when there is one, else the guess from the arena. */
  const publicView = (info, reply) => reply ? !!reply.publicArena : isPublic(info);
  /** A reply is wanted only while the view it was asked for is still the one shown (same arena, same visit). */
  const fresh = (state, gen, arena) => state.shown && state.gen === gen && state.arena === arena;
  /** The log refreshes only while the Script view is shown and the page is visible. */
  const shouldPoll = (shown, visibility) => !!shown && visibility === "visible";
  /** What the editor starts with: what the browser kept for this arena if it differs from the server's script. */
  function startText(server, stored) {
    if (typeof stored === "string" && stored !== server) return { text: stored, restored: true };
    return { text: server, restored: false };
  }
  /** Reference rows {name, doc} that contain the filter (any case) in the name or the doc. */
  function filterRef(items, q) {
    const f = String(q || "").trim().toLowerCase();
    if (!f) return items;
    return items.filter(i => i.name.toLowerCase().includes(f) || i.doc.toLowerCase().includes(f));
  }
  /** A key for a log's lines: the page rebuilds the log only when it changes (so a selection in it survives a refresh). */
  const logKey = lines => (lines || []).length + ":" + (lines || []).map(l => String(l == null ? "" : l)).join("\n");
  /** "0.4 ms in the last second · 1.2 MB of 16 MB" (or "" when the script isn't running). */
  function statsText(stats) {
    if (!stats) return "";
    return `${(+stats.msLastSecond || 0).toFixed(1)} ms in the last second · ${((+stats.memory || 0) / 1048576).toFixed(1)} MB of 16 MB`;
  }

  // ---- data: the examples, the events and the limits (the same as the design) ----------------------------------------------
  const EXAMPLES = [
    { file: "streak-bonus", title: "Streak bonus", blurb: "Kills in a row earn a bonus, and everyone is told." },
    { file: "kill-credits", title: "Credits and kill rewards", blurb: "Bounty pays more; your total on screen." },
    { file: "season-ladder", title: "Weekly season ladder", blurb: "Wins this season, top 10 on the HUD, reset weekly." },
    { file: "last-team-standing", title: "Last team standing bonus", blurb: "Team out = message; the last team standing wins a bonus." },
    { file: "capture-bonus", title: "Capture bonus that grows", blurb: "Each capture pays more until someone scores." },
    { file: "escort", title: "Escort (a whole game mode)", blurb: "Push the beacon along the map's route; checkpoints move the spawns." },
  ];
  const EVENTS = [
    ["round.started", "round (seconds)"], ["round.ended", "no fields"], ["round.won", "team, score"], ["score.reached", "team, score"],
    ["flag.taken", "pilot, team, flag"], ["flag.dropped", "pilot, flag"], ["flag.captured", "pilot, team, flags, label"],
    ["flag.returned", "flag, pilot (nil when it timed out)"], ["flag.hold.started", "team"], ["flag.hold.cancelled", "team"],
    ["flag.hold.won", "team"], ["base.started", "team, label"], ["base.contested", "team, label"], ["base.held", "team, label"],
    ["pilot.out", "pilot, team"], ["team.out", "team"], ["king.started", "pilots (crowned)"], ["king.ended", "no fields"],
    ["goal.scored", "pilot, team, ball"], ["timer.ended:<name>", "timer"], ["pilot.killed", "killer, killed, bounty, flags"],
    ["pilot.entered", "pilot"], ["pilot.left", "pilot"], ["pilot.ship", "pilot, ship, old_ship, team, old_team"],
    ["label.entered", "pilot, label"], ["label.left", "pilot, label"],
  ].map(([name, fields]) => ({ name, doc: "Event: " + fields + "." }));
  const LIMITS = [
    "100,000 steps in one call, and 8 MB allocated in one call.",
    "20 ms of script time in any second (three overruns in a minute switch the script off).",
    "16 MB kept between calls; over that, the script is switched off.",
    "Strings up to 1 MB. The script file up to 64 KB.",
    "every(): at least 1 second apart, at most 8 timers.",
    "10 messages a second (200 characters each); banners and HUD text 48 characters.",
    "20 HUD updates a second (text and timers).",
    "pay(): 10 calls a second and 100,000 points a minute.",
    "Saved data: 64 KB per arena, 4 KB per pilot, saved at most every 5 s.",
    "Reload or switch on: once every 2 seconds. Saving: once every 2 seconds.",
  ];

  // ---- the tab -------------------------------------------------------------------------------------------------------------
  const st = {
    shown: false, built: false, gen: 0, arena: null, script: "game", info: null, reply: null, editor: null, saved: "", loaded: false,
    readOnly: true, busy: false, loading: false, seq: 0, logKey: null, timer: 0, draftTimer: 0, refs: null, funcs: null, ui: {},
  };
  const doc = () => root.document;
  function h(tag, cls, text) {
    const e = doc().createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  const enc = encodeURIComponent;
  const dirty = () => !!st.editor && st.editor.value !== st.saved;

  function storage(fn) { try { return fn(root.localStorage); } catch { return null; } }
  const readDraft = (arena, script) => storage(s => s.getItem(draftKey(arena, script)));
  function writeDraft(arena, script, text, saved) {
    storage(s => { if (text === saved) s.removeItem(draftKey(arena, script)); else s.setItem(draftKey(arena, script), text); });
  }
  function flushDraft() {
    if (st.draftTimer) { root.clearTimeout(st.draftTimer); st.draftTimer = 0; }
    if (st.built && st.arena && st.editor && st.loaded && !st.readOnly) writeDraft(st.arena, st.script, st.editor.value, st.saved);
  }

  function build() {
    const host = doc().getElementById("script");
    const u = st.ui;
    u.host = host;
    u.note = h("div", "scripttab-note");
    u.note.hidden = true;
    u.noteText = h("p", "");
    u.showSource = h("button", "ghost small", "Show the script again");
    u.showSource.type = "button";
    u.showSource.hidden = true;
    u.note.append(u.noteText);
    u.main = h("div", "scripttab-main");

    // the arena's scripts: one row each, with the one switch that means "this script runs in this arena"
    u.list = h("ul", "scripttab-list");
    u.list.setAttribute("aria-label", "This arena's scripts");
    u.add = h("div", "scripttab-add");
    u.addInput = h("input", "");
    u.addInput.placeholder = "new script name, e.g. ladder";
    u.addInput.setAttribute("aria-label", "New script name");
    u.addInput.autocomplete = "off";
    u.addBtn = h("button", "ghost", "New script");
    u.addBtn.type = "button";
    u.add.append(u.addInput, u.addBtn);

    // status of the script being edited
    const status = h("div", "scripttab-status");
    u.title = h("b", "", "game.lua");
    u.pill = h("span", "scripttab-pill", "");
    u.stext = h("span", "grow dim", "");
    u.reload = h("button", "ghost", "Reload");
    u.reload.type = "button";
    status.append(u.title, u.pill, u.stext, u.reload);
    u.draft = h("p", "dim scripttab-draft");
    u.draft.hidden = true;

    // editor + bar + messages + log + wipe
    const left = h("div", "scripttab-left");
    u.editor = h("div", "scripttab-editor");
    u.bar = h("div", "scripttab-bar");
    u.size = h("span", "grow dim", "");
    u.save = h("button", "", "Save");
    u.save.type = "button";
    u.bar.append(u.size, u.save);
    u.err = h("div", "scripttab-err");
    u.err.hidden = true;
    u.msg = h("p", "msg");
    u.msg.setAttribute("role", "status");
    u.log = h("div", "scripttab-log");
    u.log.setAttribute("aria-label", "Script log");
    const logBar = h("div", "scripttab-bar");
    logBar.append(h("span", "grow dim", "Log: last 200 lines, refreshes every 5 s"));
    u.copy = h("button", "ghost", "Copy log");
    u.copy.type = "button";
    logBar.append(u.copy);

    u.wipe = h("div", "scripttab-wipe");
    u.wipe.append(h("b", "", "Saved data"));
    u.wipeText = h("span", "dim", "");
    u.download = h("a", "ghost small", "Download saved data");
    u.wipeInput = h("input", "");
    u.wipeInput.setAttribute("aria-label", "Type arena/script to confirm");
    u.wipeInput.autocomplete = "off";
    u.wipeBtn = h("button", "danger", "Delete saved data");
    u.wipeBtn.type = "button";
    u.wipe.append(u.wipeText, u.download, u.wipeInput, u.wipeBtn);
    u.logBar = logBar;
    left.append(u.editor, u.bar, u.err, u.msg, u.showSource, u.log, logBar, u.wipe);

    // drawers
    const aside = h("aside", "scripttab-aside");
    const ex = h("details", "scripttab-drawer");
    ex.open = true;
    ex.append(h("summary", "", "Examples"));
    const exBody = h("div", "scripttab-body");
    const exList = h("ul");
    u.useBtns = [];
    for (const e of EXAMPLES) {
      const li = h("li");
      const b = h("b", "", e.title);
      const use = h("button", "ghost small", "Use this");
      use.type = "button";
      use.addEventListener("click", () => useExample(e));
      u.useBtns.push(use);
      li.append(b, use, h("span", "", e.blurb));
      exList.append(li);
    }
    u.exHint = h("p", "dim", "");
    exBody.append(exList, u.exHint);
    ex.append(exBody);

    const ref = h("details", "scripttab-drawer");
    ref.open = true;
    ref.append(h("summary", "", "Reference"));
    const refBody = h("div", "scripttab-body");
    u.filter = h("input", "");
    u.filter.placeholder = "Filter: e.g. timer, pilot.killed";
    u.filter.setAttribute("aria-label", "Filter the reference");
    u.refList = h("ul", "scripttab-ref");
    const limits = h("ul", "scripttab-limits");
    for (const l of LIMITS) limits.append(h("li", "", l));
    refBody.append(u.filter, u.refList, h("p", "dim", "Limits:"), limits);
    ref.append(refBody);
    aside.append(ex, ref);

    const cols = h("div", "scripttab-cols");
    cols.append(left, aside);
    u.main.append(u.list, u.add, status, u.draft, cols);
    host.replaceChildren(u.note, u.main);

    u.editorApi = null;
    st.editor = root.ScriptEditor.create(u.editor, { api: [], readOnly: true, onChange: onEdit, onSave: save });
    u.filter.addEventListener("input", renderRef);
    u.save.addEventListener("click", save);
    u.reload.addEventListener("click", () => setState(st.script, true, true));
    u.addBtn.addEventListener("click", addScript);
    u.addInput.addEventListener("keydown", e => { if (e.key === "Enter") addScript(); });
    u.copy.addEventListener("click", copyLog);
    u.wipeInput.addEventListener("input", updateWipe);
    u.showSource.addEventListener("click", showSource);
    u.wipeBtn.addEventListener("click", wipe);
    root.addEventListener("pagehide", flushDraft);
    root.addEventListener("beforeunload", e => { flushDraft(); if (st.shown && dirty()) { e.preventDefault(); e.returnValue = ""; } });
    doc().addEventListener("visibilitychange", () => { if (shouldPoll(st.shown, doc().visibilityState)) refresh(); });
    st.built = true;
  }

  function setMsg(text, ok) { st.ui.msg.textContent = text || ""; st.ui.msg.className = "msg " + (ok ? "ok" : "bad"); }
  function setErr(text) { st.ui.err.textContent = text || ""; st.ui.err.hidden = !text; }

  function onEdit() {
    updateBar();
    if (st.draftTimer) root.clearTimeout(st.draftTimer);
    st.draftTimer = root.setTimeout(flushDraft, 400);
  }
  function updateBar() {
    const u = st.ui, bytes = root.ScriptEditorCore.byteSize(st.editor.value);
    u.size.textContent = sizeText(bytes) + (dirty() ? " · unsaved changes" : "");
    u.size.classList.toggle("bad", bytes > MAX_BYTES);
    u.save.disabled = st.busy || bytes > MAX_BYTES;
  }

  function renderStatus() {
    const u = st.ui, r = st.reply, s = statusOf(r);
    const pub = !!(r && r.publicArena);
    u.title.textContent = (r && r.file) || fileOf(st.script);
    u.pill.textContent = { running: "Running", idle: "On", none: "No script", staff: "Off (staff)" }[s.kind] || "Off";
    u.pill.className = "scripttab-pill " + (s.kind === "running" || s.kind === "idle" ? "ok" : "bad");
    if (r && !r.on && r.why) u.pill.textContent = r.enabled && !r.staffLock ? "Not running" : u.pill.textContent;
    u.stext.textContent = s.kind === "running" ? statsText(r.stats) : (r && r.why) || s.text;
    const comod = (r && r.role !== "owner") || pub;
    u.reload.hidden = !r || !r.on || pub;
    u.reload.disabled = s.kind === "staff";
    u.save.hidden = !r || !!comod;
    u.wipe.hidden = !r || (r.role !== "owner");
    u.add.hidden = !r || !!comod;
    u.bar.hidden = pub;
    u.log.hidden = u.logBar.hidden = pub;
    u.draft.textContent = draftNote(st.arena || "", r);
    u.draft.hidden = !u.draft.textContent;
    renderList();
  }

  /** The list of scripts: each row selects that script for the editor, and its switch is the only On/Off on the tab. */
  function renderList() {
    const u = st.ui, r = st.reply, rows = scriptRows(r);
    const canSwitch = !!r && (r.role === "owner" || r.role === "comod");
    const publicArena = !!(r && r.publicArena);
    u.list.hidden = !rows.length;
    u.list.replaceChildren(...rows.map(row => {
      const li = h("li", row.name === st.script ? "on" : "");
      const pick = h("button", "scripttab-name", row.name);
      pick.type = "button";
      pick.title = row.file;
      pick.addEventListener("click", () => selectScript(row.name));
      const sw = h("label", "switch onoff");
      const input = h("input", "");
      input.type = "checkbox";
      input.setAttribute("role", "switch");
      input.checked = row.on;
      const blocked = canSwitch ? switchBlock(row, r.role, publicArena) : null;
      input.disabled = !canSwitch || row.removed || row.locked || !!blocked;
      input.setAttribute("aria-label", `${row.name} runs in this arena`);
      if (blocked) sw.title = blocked;
      const track = h("span", "track");
      track.setAttribute("aria-hidden", "true");
      sw.append(input, track, h("span", "", row.on ? "On" : "Off"));
      input.addEventListener("change", () => {
        const ask = publishConfirm(row, r.role, publicArena, input.checked);
        if (ask && !root.confirm(ask)) { input.checked = !input.checked; return; }
        setState(row.name, input.checked, false);
      });
      li.append(pick, h("span", "grow dim", rowStatus(row)), row.removed ? h("span", "dim", "") : sw);
      return li;
    }));
  }

  function renderLog() {
    const u = st.ui, lines = st.reply ? st.reply.log : [], key = logKey(lines);
    if (key === st.logKey) return;
    st.logKey = key;
    const rows = logLines(lines);
    const atEnd = u.log.scrollHeight - u.log.scrollTop - u.log.clientHeight < 24;
    const out = rows.map(r => {
      const d = h("div", r.error ? "e" : "");
      const ref = r.line !== null ? lineRef(r.text) : null;
      if (ref) {
        d.append(r.text.slice(0, ref[0]));
        const a = h("button", "scripttab-link", r.text.slice(ref[0], ref[1]));
        a.type = "button";
        const line = r.line;
        a.addEventListener("click", () => { st.editor.goToLine(line); });
        d.append(a, r.text.slice(ref[1]));
      } else d.textContent = r.text;
      return d;
    });
    if (!out.length) out.push(h("div", "dim", "Nothing logged yet."));
    u.log.replaceChildren(...out);
    if (atEnd) u.log.scrollTop = u.log.scrollHeight;
  }

  function renderRef() {
    const u = st.ui;
    const items = [...(st.funcs || []), ...EVENTS];
    const rows = filterRef(items, u.filter.value);
    const lis = rows.map(i => {
      const li = h("li");
      li.append(h("code", "f", i.name), h("span", "", i.doc));
      return li;
    });
    if (!lis.length) lis.push(h("li", "dim", st.funcs ? "Nothing matches." : "Loading..."));
    u.refList.replaceChildren(...lis);
  }
  async function loadRef() {
    if (st.funcs) return;
    try {
      const { body } = await getJson(API + "/arena/script/reference");
      if (body && body.ok && Array.isArray(body.functions)) {
        st.funcs = body.functions.map(f => ({ name: String(f.name), doc: String(f.doc) }));
        st.editor.setApi && st.editor.setApi(st.funcs.map(f => f.name));
      }
    } catch { /* offline: the events and limits still show */ }
    if (!st.funcs) st.funcs = [];
    renderRef();
  }

  function updateWipe() {
    const u = st.ui, r = st.reply;
    const needs = deleteConfirmOf(r);
    const data = r && r.data ? r.data : { bytes: 0, pilots: 0 };
    u.wipeInput.hidden = !needs;
    u.wipeText.textContent = `What ${st.script} keeps (credits, ladders...): ${(data.bytes / 1024).toFixed(1)} KB, ${data.pilots} pilot${data.pilots === 1 ? "" : "s"}. `
      + "Switching the script off keeps it." + (needs ? ` To delete it, type ${needs}.` : "");
    u.wipeInput.placeholder = needs ? `type ${needs} to confirm` : "";
    u.wipeBtn.disabled = !data.bytes || (!!needs && u.wipeInput.value.trim() !== needs);
    const arena = (r && r.arena) || st.arena || "";
    u.download.href = API + "/arena/script/export?arena=" + enc(arena) + "&script=" + enc(st.script);
    u.download.hidden = !data.bytes;
  }

  // ---- talking to the zone: every request remembers the arena and visit it was for, and a late reply is dropped ------
  async function load(initial) {
    const gen = st.gen, arena = st.arena, seq = ++st.seq; // the newest request wins: an older one still in flight is dropped
    st.loading = true;
    let res;
    const script = st.script;
    try { res = await getJson(API + "/arena/script?arena=" + enc(arena) + "&script=" + enc(script)); }
    catch {
      if (!fresh(st, gen, arena) || seq !== st.seq) return;
      st.loading = false;
      if (initial) setMsg("Couldn't reach the site. Try again.", false);
      return;
    }
    if (!fresh(st, gen, arena) || seq !== st.seq || st.script !== script) return;
    st.loading = false;
    const { status, body } = res;
    if (!body || !body.ok) {
      if (initial || !st.loaded) { st.ui.main.hidden = false; setMsg((body && body.message) || `Couldn't load the script (HTTP ${status}).`, false); st.reply = null; renderStatus(); }
      return;
    }
    st.reply = body;
    st.readOnly = body.role !== "owner" || !!body.publicArena;
    st.editor.setReadOnly(st.readOnly);
    applyVisibility();
    if (!st.loaded) {
      const stored = st.readOnly ? null : readDraft(arena, script);
      const source = normalizeSource(body.source);
      const start = startText(source, stored);
      st.saved = source;
      st.editor.value = start.text;
      st.loaded = true;
      if (!start.restored) storage(s => s.removeItem(draftKey(arena, script)));
      else setMsg("Restored your unsaved changes from this browser.", true);
      updateBar();
      updateWipe();
    }
    renderStatus();
    updateWipe(); // the name it confirms is the one the zone resolved
    renderLog();
  }
  function refresh() { if (st.shown && st.arena && !st.loading) load(false); }

  async function save() {
    if (st.readOnly || st.busy || !st.loaded) return;
    const text = st.editor.value;
    if (root.ScriptEditorCore.byteSize(text) > MAX_BYTES) { setErr("Not saved: the script is over 64 KB."); return; }
    const gen = st.gen, arena = st.arena, script = st.script;
    st.busy = true; updateBar(); setMsg("Saving...", true); setErr("");
    let res;
    try { res = await postJson("/arena/script", { arena, script, source: text }); }
    catch { res = { status: 0, body: { ok: false, message: "Couldn't reach the site. Nothing was saved." } }; }
    const { status, body } = res;
    if (body && body.ok) storage(s => { if (s.getItem(draftKey(arena, script)) === text) s.removeItem(draftKey(arena, script)); }); // saved: the browser's copy goes
    if (st.arena === arena) { st.busy = false; if (body && body.ok) st.saved = text; updateBar(); } // true even if the view was left meanwhile
    if (!fresh(st, gen, arena)) return;
    if (body && body.ok) {
      st.editor.markLine(null);
      setMsg(body.on ? "Saved." : body.message || "Saved.", true);
      if (dirty()) writeDraft(arena, script, st.editor.value, st.saved); // typed more while it saved
      load(false).then(() => { // "on" only says it isn't switched off: whether it runs depends on the arena running
        if (body.on && fresh(st, gen, arena) && st.ui.msg.textContent === "Saved.")
          setMsg(st.reply && st.reply.on ? "Saved. Running." : "Saved. It runs while the arena is running.", true);
      });
    } else if (body && body.line > 0) {
      st.editor.markLine(body.line);
      st.editor.goToLine(body.line);
      setMsg("", true);
      setErr("Not saved: " + body.message);
    } else {
      st.editor.markLine(null);
      setMsg("", true);
      setErr((status === 429 ? "" : "Not saved: ") + ((body && body.message) || `HTTP ${status}`));
    }
    updateBar();
  }

  /** A script's switch (or Reload): on/off for that script only. In a public arena, On publishes the copy shown. */
  async function setState(script, on, reload) {
    const gen = st.gen, arena = st.arena;
    st.ui.reload.disabled = true;
    let res;
    try { res = await postJson("/arena/script/state", { arena, script, on }); }
    catch { res = { status: 0, body: { ok: false, message: "Couldn't reach the site." } }; }
    if (!fresh(st, gen, arena)) return;
    const { body } = res;
    setMsg(body && body.ok ? (reload ? "Reloaded." : body.message) : (body && body.message) || "Couldn't change that.", !!(body && body.ok));
    await load(false);
    if (fresh(st, gen, arena)) renderStatus();
  }

  /** Picks another script for the editor (asks first when the one shown has unsaved changes). */
  function selectScript(name) {
    if (name === st.script) return;
    if (!canLeave()) return;
    flushDraft();
    st.script = name;
    st.gen++;
    st.reply = null; st.loaded = false; st.saved = ""; st.logKey = null;
    st.editor.value = ""; st.editor.markLine(null);
    st.ui.wipeInput.value = "";
    setMsg("", true); setErr("");
    load(true);
  }

  /** A new script: an empty editor under that name; it exists once it is saved. */
  function addScript() {
    const u = st.ui, name = u.addInput.value.trim();
    const problem = newScriptProblem(name, scriptRows(st.reply).map(r => r.name), st.reply && st.reply.maxScripts);
    if (problem) { setMsg(problem, false); return; }
    if (!canLeave()) return;
    flushDraft();
    st.script = name;
    st.gen++;
    st.reply = null; st.loaded = false; st.saved = ""; st.logKey = null;
    st.editor.value = ""; st.editor.markLine(null);
    u.addInput.value = "";
    setMsg(`New script ${name}: write it (or use an example), then Save. It is saved as ${fileOf(name)}.`, true);
    load(true);
  }

  async function wipe() {
    const gen = st.gen, arena = st.arena, script = st.script;
    const needs = deleteConfirmOf(st.reply);
    const payload = { arena, script };
    if (needs) payload.confirm = st.ui.wipeInput.value.trim();
    else if (!root.confirm(`Delete the saved data of ${script}? Staff can restore it within 7 days.`)) return;
    st.ui.wipeBtn.disabled = true;
    let res;
    try { res = await postJson("/arena/script/wipe", payload); }
    catch { res = { status: 0, body: { ok: false, message: "Couldn't reach the site." } }; }
    if (st.arena === arena) updateWipe(); // the button was disabled above: whatever happens to the reply, put it right
    if (!fresh(st, gen, arena)) return;
    const { body } = res;
    setMsg((body && body.message) || "Couldn't delete it.", !!(body && body.ok));
    if (body && body.ok) st.ui.wipeInput.value = "";
    updateWipe();
    load(false);
  }

  async function useExample(e) {
    if (!st.loaded) return;
    const gen = st.gen, arena = st.arena;
    let text;
    try {
      const r = await root.fetch(`/arena/script-examples/${e.file}.lua`, { credentials: "same-origin" });
      if (!r.ok) throw new Error("HTTP " + r.status);
      text = await r.text();
    } catch { if (fresh(st, gen, arena)) setMsg("Couldn't load that example.", false); return; }
    if (!fresh(st, gen, arena)) return;
    if (st.readOnly) { // nothing can be saved here: show it, and offer the arena's own script back
      st.editor.value = text.replace(/\r\n/g, "\n");
      st.editor.markLine(null);
      setErr(""); setMsg(`Showing the example "${e.title}" (read-only here).`, true);
      st.ui.showSource.hidden = false;
      return;
    }
    if (dirty() && !root.confirm("Replace what's in the editor with this example? Your unsaved changes will be lost.")) return;
    st.editor.value = text.replace(/\r\n/g, "\n");
    st.editor.markLine(null);
    st.ui.showSource.hidden = true;
    setErr(""); setMsg(`"${e.title}" is in the editor. Save to run it.`, true);
    onEdit();
  }

  function showSource() {
    st.editor.value = st.saved;
    st.editor.markLine(null);
    st.ui.showSource.hidden = true;
    setMsg("", true);
  }

  async function copyLog() {
    const text = logLines(st.reply ? st.reply.log : []).map(r => r.text).join("\n");
    try { await root.navigator.clipboard.writeText(text); setMsg("Log copied.", true); }
    catch { setMsg("Couldn't copy: select the log text and copy it.", false); }
  }

  // ---- the page's calls ---------------------------------------------------------------------------------------------------
  /** info: {arena, private, role}. Called every time the view is routed to; the same arena again just refreshes. */
  function show(info) {
    if (!st.built) build();
    const same = st.arena === info.arena && st.shown;
    st.info = info;
    if (same) { applyVisibility(); refresh(); startTimer(); return; }
    if (st.arena !== info.arena) {
      flushDraft();
      st.gen++;
      st.arena = info.arena;
      st.script = "game";
      st.reply = null; st.loaded = false; st.saved = ""; st.busy = false; st.loading = false;
      st.readOnly = true; st.logKey = null; // nobody edits until this arena's GET says what the role is
      st.editor.setReadOnly(true);
      st.editor.value = ""; st.editor.markLine(null);
      st.ui.wipeInput.value = "";
      st.ui.showSource.hidden = true;
      updateWipe();
      setMsg("", true); setErr("");
      renderStatus(); renderLog();
    } else st.gen++; // the same arena again after leaving the view: whatever was in flight is dropped
    st.shown = true;
    applyVisibility();
    loadRef(); renderRef();
    load(!st.loaded); startTimer();
  }
  function applyVisibility() {
    const u = st.ui, info = st.info || {}, kind = noteKind(info, st.reply);
    u.note.hidden = !kind;
    if (kind) u.noteText.textContent = publicNote(info.arena, info);
    u.exHint.textContent = st.readOnly
      ? "\"Read\" shows an example in the editor. Nothing is saved here."
      : "\"Use this\" puts it in the editor (asks first if you have changes). Save to run it.";
    for (const b of u.useBtns) b.textContent = exampleButton(st.readOnly);
  }
  function startTimer() {
    stopTimer();
    st.timer = root.setInterval(() => { if (shouldPoll(st.shown, doc().visibilityState)) refresh(); }, LOG_EVERY_MS);
  }
  function stopTimer() { if (st.timer) { root.clearInterval(st.timer); st.timer = 0; } }
  function hide() {
    if (!st.built) return;
    flushDraft();
    stopTimer();
    st.shown = false;
    st.gen++; // replies still on their way are for a view that's gone
    st.loading = false;
  }
  /** Leaving the view (another tab or another arena) with changes that aren't saved: ask first. They also stay in this browser. */
  function canLeave() {
    if (!st.shown || !dirty() || st.readOnly) return true;
    flushDraft();
    return root.confirm(`You have changes to ${fileOf(st.script)} that aren't saved. Leave anyway? They stay in this browser until you save or discard them.`);
  }
  const isShown = () => st.shown;

  return {
    statusOf, switchBlock, publishConfirm, errorLine, logLines, lineRef, sizeText, draftKey, deleteConfirmOf, isPublic, fresh, shouldPoll, startText, filterRef, statsText, logKey,
    toggleView, resolvedName, draftNote, publicNote, canChangePrivacy, noteKind, exampleButton, publicView, normalizeSource,
    scriptRows, rowStatus, newScriptProblem, fileOf, EXAMPLES, EVENTS, LIMITS, ScriptTab: { show, hide, canLeave, isShown },
  };
});
