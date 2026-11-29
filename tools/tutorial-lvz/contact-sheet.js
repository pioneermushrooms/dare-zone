#!/usr/bin/env node
// A dev tool, not part of the zone: contact sheets of the tutorial's waypoint arrows and HUD pointers, for
// judging the art before it ships.
//   node tools/tutorial-lvz/contact-sheet.js <out-dir>
// writes
//   sheet-real.png  1024x768 as in the game: space with stars, a strip of real wall tiles (standard-tiles.bmp),
//                   the ship at the centre, the 16 arrows on their ring (first frame of each pulse), the 5 pointers where build.js puts
//                   them (faint placeholders for the HUD parts) and the mentor box, all at real size, all taken
//                   from the built .lvz's own objects and images
//   sheet-zoom.png  the 16 arrows (both pulse frames) and 5 pointers at 4x (nearest neighbour) on space and on tiles, labelled
// Node built-ins only.
"use strict";

const fs = require("node:fs");
const path = require("node:path");
const zlib = require("node:zlib");
const Lvz = require("../../src/Dare.Arenas/Web/wwwroot/lvz.js");
const Font = require("./font.js");
const Build = require("./build.js");

const ROOT = path.join(__dirname, "../..");
const SCRIPT = path.join(ROOT, "src/Dare.Arenas/tutorial/script.json");
const TILES = path.join(ROOT, "src/Dare.Arenas/Web/wwwroot/standard-tiles.bmp");
const SPACE = [4, 4, 12];

// ---- a picture and its PNG --------------------------------------------------------------------------
function canvas(w, h, fill = SPACE) {
  const rgb = new Uint8Array(w * h * 3);
  for (let i = 0; i < w * h; i++) rgb.set(fill, i * 3);
  const c = {
    w, h, rgb,
    set(x, y, col, a = 1) {
      x = Math.floor(x); y = Math.floor(y);
      if (x < 0 || y < 0 || x >= w || y >= h) return;
      const i = (y * w + x) * 3;
      for (let k = 0; k < 3; k++) rgb[i + k] = Math.round(rgb[i + k] * (1 - a) + col[k] * a);
    },
    rect(x, y, rw, rh, col, a = 1) { for (let yy = y; yy < y + rh; yy++) for (let xx = x; xx < x + rw; xx++) c.set(xx, yy, col, a); },
    frame(x, y, rw, rh, col, a = 1) { c.rect(x, y, rw, 1, col, a); c.rect(x, y + rh - 1, rw, 1, col, a); c.rect(x, y, 1, rh, col, a); c.rect(x + rw - 1, y, 1, rh, col, a); },
    text(s, x, y, col, scale = 1) { Font.draw(s, x, y, (px, py) => c.set(px, py, col), scale); },
    /** An RGBA image (decodeBmp's), see-through where alpha is 0, scaled by `k` (nearest neighbour). */
    blit(im, x, y, k = 1) {
      for (let iy = 0; iy < im.height; iy++) for (let ix = 0; ix < im.width; ix++) {
        const j = (iy * im.width + ix) * 4;
        if (im.rgba[j + 3]) c.rect(x + ix * k, y + iy * k, k, k, [im.rgba[j], im.rgba[j + 1], im.rgba[j + 2]]);
      }
    },
  };
  return c;
}

const CRC = (() => { const t = []; for (let n = 0; n < 256; n++) { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; t.push(c >>> 0); } return t; })();
const crc32 = (b) => { let c = 0xffffffff; for (const v of b) c = CRC[(c ^ v) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
function png(c) {
  const chunk = (type, data) => {
    const len = Buffer.alloc(4), crc = Buffer.alloc(4), td = Buffer.concat([Buffer.from(type, "latin1"), data]);
    len.writeUInt32BE(data.length); crc.writeUInt32BE(crc32(td));
    return Buffer.concat([len, td, crc]);
  };
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(c.w, 0); ihdr.writeUInt32BE(c.h, 4); ihdr[8] = 8; ihdr[9] = 2; // 8-bit RGB
  const raw = Buffer.alloc((c.w * 3 + 1) * c.h);
  for (let y = 0; y < c.h; y++) raw.set(c.rgb.subarray(y * c.w * 3, (y + 1) * c.w * 3), y * (c.w * 3 + 1) + 1);
  return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk("IHDR", ihdr), chunk("IDAT", zlib.deflateSync(raw)), chunk("IEND", Buffer.alloc(0))]);
}

// ---- the scene ----------------------------------------------------------------------------------------
function stars(c, seed = 7) {
  let s = seed;
  const rnd = () => ((s = (s * 1103515245 + 12345) >>> 0) / 2 ** 32);
  for (let i = 0; i < (c.w * c.h) / 2500; i++) {
    const x = rnd() * c.w, y = rnd() * c.h, b = 60 + rnd() * 160;
    c.set(x, y, [b, b, b * 1.1]);
  }
}
const tileset = Lvz.decodeBmp(new Uint8Array(fs.readFileSync(TILES)));
/** Tile n (1-190) of the standard tileset at (x, y). */
function tile(c, n, x, y, k = 1, clip = [0, 0, c.w, c.h]) {
  const tx = ((n - 1) % 19) * 16, ty = Math.floor((n - 1) / 19) * 16;
  for (let iy = 0; iy < 16; iy++) for (let ix = 0; ix < 16; ix++) {
    const j = ((ty + iy) * tileset.width + tx + ix) * 4;
    const px = x + ix * k, py = y + iy * k;
    if (px < clip[0] || py < clip[1] || px >= clip[2] || py >= clip[3]) continue;
    c.rect(px, py, k, k, tileset.rgba[j + 3] ? [tileset.rgba[j], tileset.rgba[j + 1], tileset.rgba[j + 2]] : [0, 0, 0]);
  }
}
/** A band of wall tiles: the tileset's first rows, in turn. */
function tileBand(c, x0, y0, w, h, k = 1) {
  const s = 16 * k;
  for (let y = 0; y * s < h; y++) for (let x = 0; x * s < w; x++) tile(c, 1 + ((x * 7 + y * 3) % 38), x0 + x * s, y0 + y * s, k, [x0, y0, x0 + w, y0 + h]);
}
/** A small Warbird-ish ship pointing up, its middle at (x, y). */
function ship(c, x, y) {
  const body = [[0, -14], [9, 10], [0, 5], [-9, 10]];
  const { inside } = require("./portrait.js");
  for (let yy = -16; yy <= 12; yy++) for (let xx = -11; xx <= 11; xx++) {
    if (inside(body, xx + 0.5, yy + 0.5)) c.set(x + xx, y + yy, Math.abs(xx) < 2 && yy < 0 ? [170, 200, 255] : [110, 130, 160]);
  }
  c.rect(x - 1, y + 6, 2, 4, [255, 140, 60]);
}

// The Dare client's 1024x768 layout (tests/js/tutorial-lvz.test.js `hud`, from hud.rs), only what the sheet needs.
function hud1024() {
  const w = 1024, h = 768, dim = (Math.floor(Math.floor(w / 6) / 4) * 8) / 2, rx = w - dim - 6, ry = h - dim - 6;
  const top = Math.floor(h * 0.57 + 1 - 100) - 20, cx = w / 2, chatTop = h - 16 - (Math.floor(h / 100) + 1) * 12;
  const corner = [114, 19 + 12 * 8], textLeft = rx + dim - 8 * "12:59pm  T20".length;
  const chatRight = 4 + 8 * Math.max(16, Math.floor((w - dim - 12) / 8));
  const refs = [[0, 0], [cx, h / 2], [w, h], corner, [26, top], [26, top + 175], [cx, 28], [0, chatTop], [rx, ry], [textLeft, ry - 16], [w - 26, top], [w - 26, top + 150]];
  const parts = {
    radar: [Math.min(rx - 1, textLeft), ry - 16, rx + dim + 1, ry + dim + 1], energy: [cx - 240, 0, cx + 240, 28],
    energynumber: [w - 64, 0, w, 24], statbox: [3, 3, corner[0], corner[1]], items: [0, top, 34, top + 174],
    weapons: [w - 26, top, w, top + 149], chat: [0, chatTop, chatRight, h],
  };
  return { w, h, refs, parts };
}

async function main() {
  const out = process.argv[2];
  if (!out) { console.error("usage: node tools/tutorial-lvz/contact-sheet.js <out-dir>"); process.exit(2); }
  fs.mkdirSync(out, { recursive: true });
  const script = JSON.parse(fs.readFileSync(SCRIPT, "utf8"));
  const lvz = await Build.buildLvz(script);
  const obj = (id) => lvz.objects.find((o) => o.id === id);
  const imageOf = async (o) => Lvz.decodeBmp(await Lvz.fileData(lvz.files.find((f) => f.name === lvz.images[o.image].file)));
  const L = hud1024();
  // the first frame of a multi-frame image (the arrows' pulse), as the game shows it at first
  const firstFrame = (im, cols) => {
    if (cols <= 1) return im;
    const w = im.width / cols, rgba = new Uint8Array(w * im.height * 4);
    for (let y = 0; y < im.height; y++) rgba.set(im.rgba.subarray(y * im.width * 4, (y * im.width + w) * 4), y * w * 4);
    return { ...im, width: w, rgba };
  };
  const place = async (c, id) => { const o = obj(id); c.blit(firstFrame(await imageOf(o), lvz.images[o.image].cols || 1), L.refs[o.xRef][0] + o.x, L.refs[o.yRef][1] + o.y); };

  // sheet-real.png
  const real = canvas(L.w, L.h);
  stars(real);
  const [cx, cy] = L.refs[1];
  tileBand(real, 0, cy + 30, L.w, 48); // under the lower arrows, and the items pointer's row
  tileBand(real, cx + 44, cy - 130, 48, 160); // a wall under the ring's east arrows
  for (const [name, [x0, y0, x1, y1]] of Object.entries(L.parts)) {
    real.rect(x0, y0, x1 - x0, y1 - y0, [90, 110, 90], 0.12);
    real.frame(x0, y0, x1 - x0, y1 - y0, [120, 150, 120], 0.6);
    real.text(name.toUpperCase(), x0 + 4, y0 + 4, [120, 150, 120]);
  }
  ship(real, cx, cy);
  await place(real, Build.ID.box);
  await place(real, Build.ID.portrait[0]);
  await place(real, Build.ID.line); // the first line, for scale
  for (let d = 0; d < Build.ARROW_DIRS; d++) await place(real, Build.ID.arrow + d);
  for (const p of Build.POINTERS) await place(real, p.id);
  real.text(`1024x768, real size`, 600, 500, [200, 200, 200]);
  real.text(`arrows: ${Build.ARROW}px frames, ${Build.ARROW_RADIUS}px ring (${Build.ARROW_RADIUS_DIAG}/${Build.ARROW_RADIUS_LOW} below)`, 600, 514, [200, 200, 200]);
  real.text(`pointers: ${Build.POINTER}px images`, 600, 528, [200, 200, 200]);
  fs.writeFileSync(path.join(out, "sheet-real.png"), png(real));

  // sheet-zoom.png
  const K = 4, NAMES = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"], GAP = 16, LABEL = 18, PER_ROW = 8;
  const ARROW_NAMES = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];
  const cellA = 2 * Build.ARROW * K, rowA = cellA / 2 + LABEL + GAP, cellP = Build.POINTER * K;
  const band = LABEL + 2 * rowA + cellP + LABEL + GAP;
  const W = GAP + PER_ROW * (cellA + GAP), H = GAP + 2 * band;
  const zoom = canvas(W, H, [20, 20, 24]);
  const arrows = await Promise.all(ARROW_NAMES.map((_, d) => imageOf(obj(Build.ID.arrow + d))));
  const pointers = await Promise.all(Build.POINTERS.map((p) => imageOf(obj(p.id))));
  for (const [b, bg] of [[0, "space"], [1, "tiles"]]) {
    const y0 = GAP + b * band;
    zoom.text(`on ${bg}, 4x`, GAP, y0, [230, 230, 230]);
    const back = (x, y, w, h) => { if (bg === "space") { zoom.rect(x, y, w, h, SPACE); } else tileBand(zoom, x, y, w, h, K); };
    for (let d = 0; d < ARROW_NAMES.length; d++) {
      const x = GAP + (d % PER_ROW) * (cellA + GAP), y = y0 + LABEL + Math.floor(d / PER_ROW) * rowA;
      back(x, y, cellA, cellA / 2);
      zoom.blit(arrows[d], x, y, K);
      zoom.text(`${4300 + d} ${ARROW_NAMES[d]} (pulse in, out)`, x, y + cellA / 2 + 4, [200, 200, 200]);
    }
    Build.POINTERS.forEach((p, i) => {
      const x = GAP + i * (cellA + GAP), y = y0 + LABEL + 2 * rowA;
      back(x, y, cellP, cellP);
      zoom.blit(pointers[i], x, y, K);
      zoom.text(`${p.id} ${p.part} ${NAMES[p.dir]}`, x, y + cellP + 4, [200, 200, 200]);
    });
  }
  fs.writeFileSync(path.join(out, "sheet-zoom.png"), png(zoom));
  console.log(`wrote ${path.join(out, "sheet-real.png")} (${L.w}x${L.h}) and ${path.join(out, "sheet-zoom.png")} (${W}x${H})`);
}

main().catch((e) => { console.error(e.stack || e.message); process.exit(1); });
