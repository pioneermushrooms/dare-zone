// Armory sets: a pilot's own pictures loosely linked under a name ("Money": coins as bullets, money
// bags as bombs), worn or used on an arena together. Shared by the Armory page (/account/armory),
// the arena editor's Armory tab and the in-game overlay (Esc, then G), so all three plan a set and
// warn about what it replaces the same way.
//
// The listing APIs give each Armory item and shipyard ship `set` (0 = none) and `setPos` (its place
// in the set: the order it was put in); /account/api/armory gives `sets` [{ id, name }].
// A weapon, item or effect goes on its kind (every ship, or arena-wide); a ship goes on one of the
// eight ship slots the pilot picks, at first in the order the ships were put in the set.
// The DOM half (confirm) builds its window with textContent only. Node loads the plain half for tests.
"use strict";
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.ArmorySets = api;
})(typeof self !== "undefined" ? self : this, () => {
  const SHIPS = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];

  /** The name of set `id` among `sets`, or "". */
  const nameOf = (sets, id) => (id && (sets ?? []).find((s) => s.id === id)?.name) || "";

  /** "Part of set: Money", or "" for a picture in no set. */
  const partOf = (sets, id) => { const n = nameOf(sets, id); return n ? `Part of set: ${n}` : ""; };

  /** The pictures in set `setId`, in the order they were put in: { what: "item"|"ship", id, name, kind?, cells? }.
   * `cells` is on single-icon items only (armory-icons.js): the icons it holds, worn over the sheet. */
  function members(setId, items, ships) {
    const out = [
      ...(items ?? []).filter((i) => i.set === setId).map((i) => ({ what: "item", id: i.id, name: i.name, kind: i.kind, pos: i.setPos ?? 0, ...(i.cells?.length ? { cells: i.cells } : {}) })),
      ...(ships ?? []).filter((s) => s.set === setId).map((s) => ({ what: "ship", id: s.id, name: s.name, pos: s.setPos ?? 0 })),
    ];
    return out.sort((a, b) => a.pos - b.pos || a.id - b.id);
  }

  /** How many pictures each set holds, by set id. */
  function counts(items, ships) {
    const n = new Map();
    for (const p of [...(items ?? []), ...(ships ?? [])]) if (p.set) n.set(p.set, (n.get(p.set) ?? 0) + 1);
    return n;
  }

  /** Each ship of the set on ship slot 1, 2, 3... in the order they were put in (ship id -> 1..8). */
  function defaultShipSlots(list) {
    const slots = new Map();
    let n = 0;
    for (const m of list) if (m.what === "ship" && n < SHIPS.length) slots.set(m.id, ++n);
    return slots;
  }

  /**
   * What applying the set does, before anything is changed.
   * `list`: members(); `shipSlots`: ship id -> 1..8 (0 or missing: leave that ship out);
   * `env`: { label(kind) -> text, usable(kind) -> true | why not, wornItem(kind) -> { id?, name } | null,
   *          wornShip(slot) -> { id?, name } | null, wornPatches?(kind) -> [{ id, name, cells }] }.
   * Returns { steps: [{ member, kind?, slot?, where, replaces, same, over? }], skipped: [{ member, why }], error }.
   * A step `replaces` names what is there now (and is lost from that slot); `same` steps change nothing.
   * Single icons (a member with `cells`) don't take their kind's one place: they go `over` the sheet,
   * after the whole sheets, and replace only worn single icons holding one of the same icons.
   */
  function plan(list, shipSlots, env) {
    const steps = [], skipped = [], kinds = new Map(), slots = new Map(), icons = [];
    let error = "";
    const shares = (a, b) => a.some((c) => b.includes(c));
    for (const m of list) {
      if (m.what === "ship") {
        const slot = Number(shipSlots?.get(m.id)) || 0;
        if (!slot) { skipped.push({ member: m, why: "no ship chosen" }); continue; }
        if (slots.has(slot)) { error = `${slots.get(slot).name} and ${m.name} are both on the ${SHIPS[slot - 1]}. Pick another ship for one of them.`; continue; }
        slots.set(slot, m);
        const now = env.wornShip(slot);
        const same = !!now && now.id === m.id;
        steps.push({ member: m, slot, where: SHIPS[slot - 1], replaces: now && !same ? now.name : "", same });
        continue;
      }
      const ok = env.usable ? env.usable(m.kind) : true;
      if (ok !== true) { skipped.push({ member: m, why: typeof ok === "string" ? ok : "can't go here" }); continue; }
      if (m.cells?.length) {
        const clash = icons.find((o) => o.kind === m.kind && shares(o.cells, m.cells));
        if (clash) { skipped.push({ member: m, why: `${clash.name} is the set's ${clash.cells.length === 1 ? "icon" : "icons"} there` }); continue; }
        icons.push(m);
        const worn = env.wornPatches?.(m.kind) ?? [];
        const same = worn.some((w) => w.id === m.id);
        const replaces = worn.filter((w) => w.id !== m.id && shares(w.cells, m.cells)).map((w) => w.name).join(", ");
        steps.push({ member: m, kind: m.kind, where: `Over ${env.label(m.kind).toLowerCase()}`, replaces: same ? "" : replaces, same, over: true });
        continue;
      }
      if (kinds.has(m.kind)) { skipped.push({ member: m, why: `${kinds.get(m.kind).name} is the set's ${env.label(m.kind).toLowerCase()}` }); continue; }
      kinds.set(m.kind, m);
      const now = env.wornItem(m.kind);
      const same = !!now && now.id === m.id;
      steps.push({ member: m, kind: m.kind, where: env.label(m.kind), replaces: now && !same ? now.name : "", same });
    }
    // single icons go on last, over whatever whole sheet the set puts on (a stable sort keeps the rest in order)
    steps.sort((a, b) => (a.over ? 1 : 0) - (b.over ? 1 : 0));
    return { steps, skipped, error };
  }

  // ---- the window: pick ships, see what is replaced, then confirm -------------------------------------
  const el = (tag, props, ...kids) => {
    const e = document.createElement(tag);
    if (props) for (const [k, v] of Object.entries(props)) { if (k === "text") e.textContent = v; else if (k === "class") e.className = v; else e.setAttribute(k, v); }
    for (const k of kids) if (k != null) e.append(k);
    return e;
  };

  /**
   * Asks before applying a set. `opts`: { title, list (members), env (as plan), ok ("Wear set"),
   * whose ("you wear now": whose pictures are replaced), replacedNote (what happens to a replaced picture), empty (text when nothing applies) }.
   * Resolves to the plan to carry out (only its steps that change something), or null when cancelled.
   */
  function confirm(opts) {
    return new Promise((resolve) => {
      const shipSlots = defaultShipSlots(opts.list);
      const ships = opts.list.filter((m) => m.what === "ship");
      const dlg = el("dialog", { class: "aksetdlg", "aria-labelledby": "aksettitle" });
      const body = el("div", { class: "aksetbody" });
      const okBtn = el("button", { type: "button", class: "hot", text: opts.ok || "Apply" });
      const cancel = el("button", { type: "button", class: "ghost", text: "Cancel" });
      dlg.append(el("h3", { id: "aksettitle", text: opts.title }));
      if (ships.length) {
        const rows = el("div", { class: "aksetships" }, el("p", { class: "dim small", text: "A ship goes on one ship. Which ship should each one be?" }));
        for (const m of ships) {
          const sel = el("select", { "aria-label": `Ship for ${m.name}`, "data-dd": "" },
            el("option", { value: "0", text: "Leave it out" }), ...SHIPS.map((n, i) => el("option", { value: String(i + 1), text: n })));
          sel.value = String(shipSlots.get(m.id) ?? 0);
          sel.addEventListener("change", () => { shipSlots.set(m.id, Number(sel.value)); draw(); });
          rows.append(el("label", { class: "aksetship" }, el("span", { text: m.name }), sel));
        }
        dlg.append(rows);
      }
      dlg.append(body, el("div", { class: "aksetfoot" }, cancel, okBtn));
      let current = null;
      function draw() {
        current = plan(opts.list, shipSlots, opts.env);
        const changes = current.steps.filter((s) => !s.same);
        const replaced = changes.filter((s) => s.replaces);
        const out = [];
        if (current.error) out.push(el("p", { class: "msg bad", text: current.error }));
        if (replaced.length) {
          out.push(el("p", { class: "aksetwarn", text: `This replaces ${replaced.length === 1 ? "1 picture" : `${replaced.length} pictures`} ${opts.whose || "you wear now"}. ${opts.replacedNote || ""}`.trim() }));
        }
        const ul = el("ul", { class: "aksetlist" });
        for (const s of current.steps)
          ul.append(el("li", { class: s.replaces ? "replaces" : s.same ? "same" : "" },
            el("b", { text: s.where }), el("span", { text: ` ${s.member.name}` }),
            s.replaces ? el("em", { text: ` replaces ${s.replaces}` }) : s.same ? el("i", { text: " already on" }) : null));
        for (const k of current.skipped)
          ul.append(el("li", { class: "skipped" }, el("span", { text: `${k.member.name}: left out (${k.why})` })));
        out.push(ul);
        if (!changes.length && !current.error) out.push(el("p", { class: "dim small", text: opts.empty || "Nothing to change: everything in the set is already on." }));
        body.replaceChildren(...out);
        okBtn.disabled = !!current.error || !changes.length;
      }
      draw();
      const finish = (v) => { resolve(v); dlg.close(); };
      okBtn.addEventListener("click", () => finish({ ...current, steps: current.steps.filter((s) => !s.same) }));
      cancel.addEventListener("click", () => finish(null));
      dlg.addEventListener("cancel", () => resolve(null));
      dlg.addEventListener("close", () => { resolve(null); dlg.remove(); });
      (document.querySelector("dialog[open]") ?? document.body).append(dlg);
      for (const s of dlg.querySelectorAll("select")) self.Dropdown?.enhance(s);
      dlg.showModal();
      okBtn.focus();
    });
  }

  /** Asks for a set's name: resolves to the trimmed text, or null when cancelled. */
  function askName(title, value = "", ok = "Save") {
    return new Promise((resolve) => {
      const input = el("input", { maxlength: "40", autocomplete: "off", placeholder: "e.g. Money" });
      input.value = value;
      const okBtn = el("button", { type: "submit", class: "hot", text: ok });
      const cancel = el("button", { type: "button", class: "ghost", text: "Cancel" });
      const form = el("form", { method: "dialog" }, el("label", { class: "aksetname" }, el("span", { text: "Name" }), input), el("div", { class: "aksetfoot" }, cancel, okBtn));
      const dlg = el("dialog", { class: "aksetdlg", "aria-labelledby": "aksetnametitle" }, el("h3", { id: "aksetnametitle", text: title }), form);
      let answer = null;
      form.addEventListener("submit", (e) => { e.preventDefault(); const v = input.value.trim(); if (!v) { input.focus(); return; } answer = v; dlg.close(); });
      cancel.addEventListener("click", () => dlg.close());
      dlg.addEventListener("close", () => { resolve(answer); dlg.remove(); });
      (document.querySelector("dialog[open]") ?? document.body).append(dlg);
      dlg.showModal();
      input.select();
    });
  }

  return { SHIPS, nameOf, partOf, members, counts, defaultShipSlots, plan, confirm, askName };
});
