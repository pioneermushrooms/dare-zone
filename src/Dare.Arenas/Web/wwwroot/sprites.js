// One look for every saved or shared picture across the site (/arena/sprites.js): a still first frame
// that plays as the game plays it while the pointer is over it (or it has keyboard focus). Pure black,
// see-through in SubSpace art, is keyed out so the picture sits on whatever is behind it.
// Used by The Foundry, pilot profiles, the Graphics overlay and the Arena Editor. A plain script: it sets
// window.DareSprites.
(() => {
  // How each sheet is cut: columns, rows, and what plays: "all" frames, "row" (row 0: level 1, the
  // enemy's...) or "sheet" (the whole picture, still). Ships: 40 headings, 10×4, frame 0 nose-up.
  const SPRITES = {
    bullets: [4, 10, "row"], bombs: [10, 13, "row"], mines: [10, 8, "row"], shrapnel: [10, 6, "row"],
    repel: [5, 2, "all"], rocket: [13, 2, "all"],
    prizes: [10, 1, "all"], powerb: [10, 3, "row"], flag: [10, 2, "row"], goal: [9, 2, "row"],
    explode0: [7, 1, "all"], explode1: [6, 6, "all"], explode2: [4, 11, "all"], empburst: [5, 2, "all"],
    warp: [6, 3, "all"], warppnt: [10, 1, "all"], exhaust: [19, 2, "row"], shield: [10, 1, "all"], super: [10, 1, "all"],
    over1: [15, 2, "all"], over2: [10, 3, "all"], over3: [15, 2, "all"], over4: [5, 2, "all"], over5: [4, 6, "all"],
    wall: [10, 2, "sheet"], gradient: [1, 1, "sheet"], ship: [10, 4, "all"],
  };
  const layoutOf = (kind) => SPRITES[/^ship[1-8]$/.test(kind) ? "ship" : kind] ?? [1, 1, "sheet"];
  const icons = new WeakMap();
  const still = matchMedia("(prefers-reduced-motion: reduce)");

  /** Pure black keyed out, on a canvas of the picture's size. */
  function keyBlack(img) {
    const c = document.createElement("canvas");
    c.width = img.width; c.height = img.height;
    const g = c.getContext("2d", { willReadFrequently: true });
    g.drawImage(img, 0, 0);
    try {
      const data = g.getImageData(0, 0, c.width, c.height), px = data.data;
      for (let i = 0; i < px.length; i += 4) if (!px[i] && !px[i + 1] && !px[i + 2]) px[i + 3] = 0;
      g.putImageData(data, 0, 0);
    } catch { /* unreadable: as it is */ }
    return c;
  }

  /** An empty icon canvas, `size` CSS pixels square, sharp on high-density screens. */
  function iconCanvas(size, label, canvas = null) {
    const k = Math.min(3, Math.max(1, Math.round(globalThis.devicePixelRatio || 1)));
    const c = canvas ?? document.createElement("canvas");
    if (!canvas) { c.className = "icon"; c.setAttribute("role", "img"); }
    c.width = c.height = size * k;
    c.style.width = c.style.height = size + "px";
    c.setAttribute("aria-label", label);
    return c;
  }

  function draw(canvas, f) {
    const p = icons.get(canvas);
    if (!p) return;
    const fw = p.sw / p.cols, fh = p.sh / p.rows;
    f %= p.n;
    const W = canvas.width, H = canvas.height;
    let s = Math.min(W / fw, H / fh) * (fw <= 8 ? 0.55 : 1);
    if (s >= 1) s = Math.floor(s);
    const w = Math.round(fw * s), h = Math.round(fh * s);
    const g = canvas.getContext("2d");
    g.imageSmoothingEnabled = false;
    g.clearRect(0, 0, W, H);
    g.drawImage(p.img, p.sx + (f % p.cols) * fw, p.sy + Math.floor(f / p.cols) * fh, fw, fh, Math.floor((W - w) / 2), Math.floor((H - h) / 2), w, h);
  }

  // The element the pointer goes over: the card, tile or button around the picture.
  const hoverTarget = (canvas) => canvas.closest(".card, .tile, li, a, button, .gfxcard") ?? canvas;

  function play(canvas) {
    const p = icons.get(canvas);
    if (!p || p.n < 2 || p.timer || still.matches) return;
    p.timer = setInterval(() => { if (!canvas.isConnected) return stop(canvas); draw(canvas, ++p.f); }, 70);
  }
  function stop(canvas) {
    const p = icons.get(canvas);
    if (!p) return;
    clearInterval(p.timer);
    p.timer = 0; p.f = 0;
    draw(canvas, 0);
  }

  /**
   * Shows graphic `kind` from `img` (an image, bitmap or canvas, black already keyed out) on `canvas`:
   * its first frame, playing while the pointer is over it. `src` cuts one part of a bigger sheet ({sx, sy, sw, sh}).
   */
  function showIcon(canvas, img, kind, src = null) {
    const [cols, rows, mode] = layoutOf(kind);
    const one = mode === "sheet";
    const r = src ?? { sx: 0, sy: 0, sw: img.width, sh: img.height };
    const was = icons.get(canvas);
    if (was) clearInterval(was.timer);
    icons.set(canvas, { img, ...r, cols: one ? 1 : cols, rows: one ? 1 : rows, n: one ? 1 : mode === "row" ? cols : cols * rows, f: 0, timer: 0 });
    draw(canvas, 0);
    if (!canvas.dataset.sprite) {
      canvas.dataset.sprite = "1";
      const t = hoverTarget(canvas);
      t.addEventListener("pointerenter", () => play(canvas));
      t.addEventListener("pointerleave", () => stop(canvas));
      t.addEventListener("focusin", () => play(canvas));
      t.addEventListener("focusout", () => stop(canvas));
    }
    return canvas;
  }

  /** Loads `src` (a URL or Blob) onto `canvas` as graphic `kind`, black keyed out; resolves when drawn. */
  function iconFrom(canvas, src, kind, cut = null) {
    return new Promise((resolve) => {
      const img = new Image();
      img.addEventListener("load", () => { showIcon(canvas, keyBlack(img), kind, typeof cut === "function" ? cut(img) : cut); resolve(canvas); });
      img.addEventListener("error", () => resolve(canvas));
      img.src = typeof src === "string" ? src : URL.createObjectURL(src);
    });
  }

  /** Stops and forgets `canvas`'s picture, so something else can be drawn on it. */
  function forget(canvas) {
    const p = icons.get(canvas);
    if (p) clearInterval(p.timer);
    icons.delete(canvas);
  }

  window.DareSprites = { SPRITES, layoutOf, keyBlack, iconCanvas, showIcon, iconFrom, play, stop, forget };
})();
