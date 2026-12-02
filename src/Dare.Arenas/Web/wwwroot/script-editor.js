// A small Lua editor for the Arena Editor's Script tab: a textarea with transparent text over a highlighted <pre>
// overlay, a line-number gutter and a red marked line. Pure part (tokens, lineOf, offsetOfLine, byteSize) runs in node
// tests; ScriptEditor.create(host, opts) builds the DOM. Text goes in with textContent only (never innerHTML).
"use strict";
(function (root, factory) {
  const api = factory();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.ScriptEditor = api.ScriptEditor, root.ScriptEditorCore = api;
})(typeof self !== "undefined" ? self : this, () => {
  const KEYWORDS = new Set("and break do else elseif end false for function goto if in local nil not or repeat return then true until while".split(" "));

  // Long-bracket opener at i ("[[" or "[=*["): returns the level, or -1.
  function longOpen(s, i) {
    if (s[i] !== "[") return -1;
    let j = i + 1;
    while (s[j] === "=") j++;
    return s[j] === "[" ? j - i - 1 : -1;
  }
  function longEnd(s, from, level) {
    const close = "]" + "=".repeat(level) + "]";
    const k = s.indexOf(close, from);
    return k < 0 ? s.length : k + close.length;
  }
  const isDigit = c => c >= "0" && c <= "9";
  const isHex = c => /[0-9a-fA-F]/.test(c);
  const isIdStart = c => /[A-Za-z_]/.test(c);
  const isId = c => /[A-Za-z0-9_]/.test(c);

  // Splits the whole source into [{t, v}]: k keyword, s string, c comment, n number, api name, x anything else.
  function tokens(source, apiNames) {
    const api = apiNames instanceof Set ? apiNames : new Set(apiNames || []);
    const out = [];
    const push = (t, v) => {
      const last = out[out.length - 1];
      if (last && t === "x" && last.t === "x") last.v += v; else out.push({ t, v });
    };
    const n = source.length;
    let i = 0;
    while (i < n) {
      const c = source[i];
      if (c === "-" && source[i + 1] === "-") {
        const lv = longOpen(source, i + 2);
        let e;
        if (lv >= 0) e = longEnd(source, i + 2 + lv + 2, lv);
        else { e = source.indexOf("\n", i); if (e < 0) e = n; if (e > i && source[e - 1] === "\r") e--; }
        push("c", source.slice(i, e)); i = e;
      } else if (c === "[" && longOpen(source, i) >= 0) {
        const lv = longOpen(source, i);
        const e = longEnd(source, i + lv + 2, lv);
        push("s", source.slice(i, e)); i = e;
      } else if (c === '"' || c === "'") {
        let j = i + 1;
        while (j < n && source[j] !== c && source[j] !== "\n" && source[j] !== "\r") j += source[j] === "\\" && j + 1 < n && source[j + 1] !== "\n" && source[j + 1] !== "\r" ? 2 : 1;
        if (source[j] === c) j++;
        push("s", source.slice(i, j)); i = j;
      } else if (isDigit(c) || (c === "." && isDigit(source[i + 1] || "") && source[i - 1] !== ".")) {
        let j = i;
        if (c === "0" && /[xX]/.test(source[i + 1] || "")) {
          j += 2;
          while (j < n && (isHex(source[j]) || (source[j] === "." && source[j + 1] !== "."))) j++;
          if (/[pP]/.test(source[j] || "")) { j++; if (/[+-]/.test(source[j] || "")) j++; while (isDigit(source[j] || "")) j++; }
        } else {
          while (j < n && (isDigit(source[j]) || (source[j] === "." && source[j + 1] !== "."))) j++;
          if (/[eE]/.test(source[j] || "")) { j++; if (/[+-]/.test(source[j] || "")) j++; while (isDigit(source[j] || "")) j++; }
        }
        push("n", source.slice(i, j)); i = j;
      } else if (isIdStart(c)) {
        let j = i + 1;
        while (j < n && isId(source[j])) j++;
        const w = source.slice(i, j);
        push(KEYWORDS.has(w) ? "k" : api.has(w) ? "api" : "x", w); i = j;
      } else {
        // run of plain characters up to the next interesting one
        let j = i + 1;
        while (j < n && !/[-\["'A-Za-z0-9_.]/.test(source[j])) j++;
        push("x", source.slice(i, j)); i = j;
      }
    }
    return out;
  }

  // 1-based line of a character offset (LF and CRLF both count one line break per \n).
  function lineOf(source, offset) {
    let line = 1;
    const end = Math.min(offset, source.length);
    for (let i = source.indexOf("\n"); i >= 0 && i < end; i = source.indexOf("\n", i + 1)) line++;
    return line;
  }
  // Offset of the first character of a 1-based line; past the last line gives source.length.
  function offsetOfLine(source, line) {
    let off = 0;
    for (let l = 1; l < line; l++) {
      const i = source.indexOf("\n", off);
      if (i < 0) return source.length;
      off = i + 1;
    }
    return off;
  }
  function byteSize(source) {
    let b = 0;
    for (let i = 0; i < source.length; i++) {
      const c = source.charCodeAt(i);
      if (c < 0x80) b += 1;
      else if (c < 0x800) b += 2;
      else if (c >= 0xd800 && c < 0xdc00 && i + 1 < source.length) { b += 4; i++; }
      else b += 3;
    }
    return b;
  }

  // Tab / Shift+Tab over the lines a selection [a, b] touches in v: {from, to, text, selStart, selEnd}. The block [from, to) is
  // replaced by text; the selection moves with the text (a caret inside removed leading spaces lands at the line start).
  function indentEdit(v, a, b, shift) {
    const from = a === 0 ? 0 : v.lastIndexOf("\n", a - 1) + 1;
    let to = b > a && v[b - 1] === "\n" ? b - 1 : b;
    const nl = v.indexOf("\n", to);
    to = nl < 0 ? v.length : nl;
    const block = v.slice(from, to).split("\n");
    const starts = [], changes = [];  // each line's start in v, and how many characters it gains (or loses)
    let pos = from;
    const next = block.map(l => {
      starts.push(pos); pos += l.length + 1;
      if (!shift) { changes.push(2); return "  " + l; }
      const r = l.startsWith("  ") ? 2 : l.startsWith(" ") ? 1 : 0;
      changes.push(-r); return l.slice(r);
    });
    const total = changes.reduce((x, y) => x + y, 0);
    const map = off => {
      if (off > to) return off + total;
      let k = 0;
      while (k + 1 < starts.length && starts[k + 1] <= off) k++;
      let moved = 0;
      for (let i = 0; i < k; i++) moved += changes[i];
      const col = off - starts[k];
      return off + moved + (shift ? -Math.min(-changes[k], col) : changes[k]);
    };
    return { from, to, text: next.join("\n"), selStart: map(a), selEnd: map(b) };
  }

  // ScriptEditor.create(host, { api, readOnly, onChange(text), onSave() }) -> { value, markLine, goToLine, focus, setReadOnly }
  function create(host, opts) {
    opts = opts || {};
    const doc = host.ownerDocument;
    const el = (tag, cls) => { const e = doc.createElement(tag); if (cls) e.className = cls; return e; };
    const box = el("div", "scripted");
    const gutterBox = el("div", "scripted-gutter");
    gutterBox.setAttribute("aria-hidden", "true");
    const gutter = el("pre", "scripted-nums");  // moved with the textarea's scrollTop; the box just clips it
    gutterBox.append(gutter);
    const pane = el("div", "scripted-pane");
    const overlay = el("pre", "scripted-overlay");
    overlay.setAttribute("aria-hidden", "true");
    const ta = el("textarea", "scripted-input");
    ta.spellcheck = false;
    ta.setAttribute("autocapitalize", "off");
    ta.setAttribute("autocomplete", "off");
    ta.setAttribute("autocorrect", "off");
    ta.setAttribute("wrap", "off");
    ta.setAttribute("aria-label", "Lua script");
    ta.readOnly = !!opts.readOnly;
    pane.append(overlay, ta);
    box.append(gutterBox, pane);
    host.append(box);

    let api = new Set(opts.api || []);
    let marked = null, pending = 0, drawnLines = -1, drawnMark = -1;

    function render() {
      pending = 0;
      const src = ta.value;
      const frag = doc.createDocumentFragment();
      const lines = lineOf(src, src.length);
      const markAt = marked ? Math.min(marked, lines) : 0;
      // Overlay: one block per line so a marked line can carry a background; tokens split on newlines.
      let row = el("span", "ln" + (markAt === 1 ? " mark" : ""));
      let lineNo = 1;
      const addText = (t, v) => {
        const parts = v.split("\n");
        parts.forEach((part, k) => {
          if (k > 0) { row.append("\n"); frag.append(row); lineNo++; row = el("span", "ln" + (markAt === lineNo ? " mark" : "")); }
          if (!part) return;
          if (t === "x") row.append(part);
          else { const s = el("span", t); s.textContent = part; row.append(s); }
        });
      };
      for (const tk of tokens(src, api)) addText(tk.t, tk.v);
      row.append("\n");  // trailing newline keeps the overlay as tall as the textarea's last line
      frag.append(row);
      overlay.replaceChildren(frag);
      if (lines !== drawnLines || markAt !== drawnMark) {
        gutter.replaceChildren();
        for (let l = 1; l <= lines; l++) {
          const s = el("span", l === markAt ? "gn mark" : "gn");
          s.textContent = l + "\n";
          gutter.append(s);
        }
        drawnLines = lines; drawnMark = markAt;
      }
      sync();
    }
    function sync() {
      overlay.style.transform = "translate(" + (-ta.scrollLeft) + "px," + (-ta.scrollTop) + "px)";
      gutter.style.transform = "translateY(" + (-ta.scrollTop) + "px)";
    }
    function schedule() {
      if (pending) return;
      const raf = doc.defaultView && doc.defaultView.requestAnimationFrame;
      pending = raf ? raf.call(doc.defaultView, render) : setTimeout(render, 16);
    }
    function changed() { schedule(); if (opts.onChange) opts.onChange(ta.value); }

    function edit(start, end, text, selStart, selEnd) {
      ta.focus();
      ta.setSelectionRange(start, end);
      let ok = false;
      try { ok = doc.execCommand("insertText", false, text); } catch (e) { ok = false; }
      if (!ok) { ta.setRangeText(text, start, end, "end"); changed(); }
      ta.setSelectionRange(selStart, selEnd);
    }
    ta.addEventListener("input", changed);
    ta.addEventListener("scroll", sync);
    let escaped = false; // Esc then Tab moves focus on (the keyboard trap's way out)
    ta.addEventListener("keydown", e => {
      const wasEscaped = escaped;
      escaped = e.key === "Escape";
      if ((e.ctrlKey || e.metaKey) && !e.altKey && (e.key === "s" || e.key === "S")) {
        e.preventDefault();
        if (opts.onSave && !ta.readOnly) opts.onSave();
        return;
      }
      if (e.key !== "Tab" || e.ctrlKey || e.metaKey || e.altKey || ta.readOnly || wasEscaped) return;
      e.preventDefault();
      const v = ta.value, a = ta.selectionStart, b = ta.selectionEnd;
      if (!e.shiftKey && a === b) { edit(a, b, "  ", a + 2, a + 2); return; }
      const r = indentEdit(v, a, b, e.shiftKey);
      edit(r.from, r.to, r.text, r.selStart, r.selEnd);
    });

    ta.value = "";
    render();
    return {
      get value() { return ta.value; },
      set value(v) { ta.value = String(v == null ? "" : v); ta.scrollTop = ta.scrollLeft = 0; render(); },
      markLine(n) { marked = n && n > 0 ? n : null; render(); },
      goToLine(n) {
        const off = offsetOfLine(ta.value, n);
        ta.focus();
        ta.setSelectionRange(off, off);
        const lh = parseFloat(getComputedStyle(ta).lineHeight) || 20;
        ta.scrollTop = Math.max(0, (n - 1) * lh - ta.clientHeight / 3);
        sync();
      },
      focus() { ta.focus(); },
      setApi(names) { api = new Set(names || []); render(); },
      setReadOnly(b) { ta.readOnly = !!b; box.classList.toggle("ro", !!b); },
    };
  }

  return { tokens, lineOf, offsetOfLine, byteSize, indentEdit, ScriptEditor: { create } };
});
