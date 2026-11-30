// Single icons: an Armory item that holds just some cells of a sheet of many small pictures (the
// HUD item icons), not the whole sheet. Its picture is still the whole sheet's size, with only its
// cells kept (the rest see-through), and the listing gives it `cells` ([13] for the level-2 guns;
// [] for a whole sheet). Worn, it goes over whatever sheet of that kind is in use (the pilot's worn
// whole sheet, else the default), so wearing it changes only its icons: /account/api/armory lists
// the worn ones as `patches`, bottom first. Shared by the Armory page, the arena editor's Armory
// tab (which lays one over the arena's own sheet) and the in-game overlay, so all three compose a
// sheet the same way. Node loads the plain half for tests (tests/js/armory-icons.test.js).
"use strict";
(function (root, make) {
  const api = make();
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.ArmoryIcons = api;
})(typeof self !== "undefined" ? self : this, () => {
  // Sheets an item can hold single cells of (the store's AccountStore.ArmoryPatches.cs agrees).
  const GRIDS = { icons: { w: 26, h: 24, cols: 9, count: 54, width: 234, height: 144 } };
  const gridOf = (kind) => GRIDS[kind] ?? null;
  const holdsCells = (kind) => !!GRIDS[kind];
  /** Whether a listed item is single icons rather than a whole sheet. */
  const isPatch = (it) => !!(it && it.cells && it.cells.length);

  /** Copies cells `cells` of `from` into `into` exactly, see-through and all (both RGBA, `width` pixels wide). */
  function copyCells(into, from, width, grid, cells) {
    for (const i of cells) {
      const x0 = (i % grid.cols) * grid.w, y0 = Math.floor(i / grid.cols) * grid.h;
      for (let y = y0; y < y0 + grid.h; y++) {
        const a = (y * width + x0) * 4;
        into.set(from.subarray(a, a + grid.w * 4), a);
      }
    }
    return into;
  }
  /** A sheet with only `cells` kept, everything else see-through: what a single-icon item stores. */
  const keepCells = (rgba, width, grid, cells) => copyCells(new Uint8ClampedArray(rgba.length), rgba, width, grid, cells);

  /** The single-icon items of `kind` worn now, bottom first (later ones go on top). */
  function wornPatches(armory, kind) {
    const items = armory?.items ?? [];
    return (armory?.patches ?? []).map((id) => items.find((i) => i.id === id)).filter((i) => i && i.kind === kind && isPatch(i));
  }
  /** Whether single-icon item `it` is worn now. */
  const wearing = (armory, it) => (armory?.patches ?? []).includes(it.id);

  /**
   * `base` with each patch's cells laid over it in turn: { rgba, cells } each. A later patch wins a
   * cell, as the store keeps only one worn patch per cell anyway.
   */
  function layOver(base, width, grid, patches) {
    const out = new Uint8ClampedArray(base);
    for (const p of patches) copyCells(out, p.rgba, width, grid, p.cells);
    return out;
  }

  /** "Guns level 2", or "3 icons", from the cells' names (CELLMAPS in armory-kit.js) when known. */
  function describe(cells, names) {
    if (cells.length === 1) return names?.[cells[0]] ?? "1 icon";
    return `${cells.length} icons`;
  }

  /** A name for a new single-icon item when the pilot left the suggested whole-sheet one. */
  function suggestName(cells, names) {
    return cells.length === 1 && names?.[cells[0]] ? `My ${names[cells[0]].toLowerCase()}`.slice(0, 40) : `My ${cells.length} icons`;
  }

  // ---- the browser half: pictures in and out of canvases ----
  const decode = async (blob) => createImageBitmap(blob, { premultiplyAlpha: "none", colorSpaceConversion: "none" });
  async function rgbaOf(source) {
    const blob = source instanceof Blob ? source : source instanceof Uint8Array || source instanceof ArrayBuffer ? new Blob([source])
      : await fetch(source, { credentials: "same-origin" }).then((r) => { if (!r.ok) throw new Error("Couldn't load a picture."); return r.blob(); });
    const bmp = await decode(blob);
    const c = document.createElement("canvas"); c.width = bmp.width; c.height = bmp.height;
    const g = c.getContext("2d", { willReadFrequently: true }); g.drawImage(bmp, 0, 0); bmp.close?.();
    return { width: c.width, height: c.height, rgba: g.getImageData(0, 0, c.width, c.height).data };
  }
  async function pngOf(rgba, width, height) {
    const c = document.createElement("canvas"); c.width = width; c.height = height;
    c.getContext("2d").putImageData(new ImageData(new Uint8ClampedArray(rgba), width, height), 0, 0);
    const blob = await new Promise((done) => c.toBlob(done, "image/png"));
    return new Uint8Array(await blob.arrayBuffer());
  }

  /**
   * The sheet of `kind` to show: `base` (bytes, a Blob or a URL) with the single-icon items
   * `patches` ([{ url | bytes, cells }]) laid over it, as PNG bytes.
   */
  async function compose(kind, base, patches) {
    const grid = gridOf(kind), b = await rgbaOf(base);
    if (!grid || b.width !== grid.width || b.height !== grid.height) throw new Error("That sheet isn't the size its icons are cut from.");
    const layers = [];
    for (const p of patches) layers.push({ rgba: (await rgbaOf(p.bytes ?? p.url)).rgba, cells: p.cells });
    return pngOf(layOver(b.rgba, b.width, grid, layers), b.width, b.height);
  }

  /** A single-icon item's picture: just its icons, side by side at `scale`, black see-through. */
  function cellsArt(url, kind, cells, scale = 3) {
    const grid = gridOf(kind), shown = cells.slice(0, 6), gap = 4;
    const c = document.createElement("canvas");
    c.width = shown.length * grid.w * scale + (shown.length - 1) * gap; c.height = grid.h * scale;
    c.className = "akicons";
    c.setAttribute("role", "img");
    c.setAttribute("aria-label", cells.length === 1 ? "One icon" : `${cells.length} icons`);
    void rgbaOf(url).then(({ rgba, width }) => {
      const cell = document.createElement("canvas"); cell.width = grid.w; cell.height = grid.h;
      const cg = cell.getContext("2d"), g = c.getContext("2d"); g.imageSmoothingEnabled = false;
      shown.forEach((i, n) => {
        const d = new ImageData(grid.w, grid.h), x0 = (i % grid.cols) * grid.w, y0 = Math.floor(i / grid.cols) * grid.h;
        for (let y = 0; y < grid.h; y++) d.data.set(rgba.subarray(((y0 + y) * width + x0) * 4, ((y0 + y) * width + x0 + grid.w) * 4), y * grid.w * 4);
        for (let k = 0; k < d.data.length; k += 4) if (!d.data[k] && !d.data[k + 1] && !d.data[k + 2]) d.data[k + 3] = 0;
        cg.clearRect(0, 0, grid.w, grid.h); cg.putImageData(d, 0, 0);
        g.drawImage(cell, n * (grid.w * scale + gap), 0, grid.w * scale, grid.h * scale);
      });
    }).catch(() => {});
    return c;
  }

  return { GRIDS, gridOf, holdsCells, isPatch, copyCells, keepCells, wornPatches, wearing, layOver, describe, suggestName, rgbaOf, pngOf, compose, cellsArt };
});
