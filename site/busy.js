// The drawing popup for the in-game overlay: a spinner, what's being made, the time so far, and
// Cancel (the same as armory-kit.js's busy on the site's other pages). busy(title, hint) shows it
// over everything and returns { signal, done() }; pass `signal` to fetch. Cancel (or Esc) aborts it
// and closes the popup; a drawing already paid for isn't refunded. Text goes in with textContent.
export function busy(title, hint = "") {
  const ctl = new AbortController(), started = Date.now();
  const make = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text) e.textContent = text; return e; };
  const d = make("dialog", "akbusy");
  d.setAttribute("aria-label", title);
  const spin = make("span", "akspin"); spin.setAttribute("aria-hidden", "true");
  const time = make("span", "akbusytime");
  const cancel = make("button", "ghost", "Cancel"); cancel.type = "button";
  d.append(spin, make("b", "", title), time, cancel);
  document.body.append(d);
  const tick = () => { const s = Math.round((Date.now() - started) / 1000); time.textContent = hint ? `${s} s · ${hint}` : `${s} s`; };
  tick();
  const timer = setInterval(tick, 1000);
  const done = () => { clearInterval(timer); if (d.open) d.close(); d.remove(); };
  cancel.addEventListener("click", () => { ctl.abort(); done(); });
  d.addEventListener("cancel", (e) => { e.preventDefault(); ctl.abort(); done(); });
  d.showModal();
  cancel.focus();
  return { signal: ctl.signal, done };
}

export const aborted = (e) => e?.name === "AbortError";
