#!/usr/bin/env node
// Builds the training arena's generated files from the tutorial script:
//   deploy/arenas/#training/tutorial.lvz  the mentor box, portrait, popups, beacon, guidance and one
//                                         image per script line (Continuum keys filled in)
//   deploy/arenas/#training/training.lvl  the map (tools/tutorial-lvz/map.js)
//   deploy/arenas/#training/settings.json the arena's settings for the browser's offline training:
//                                         {"Section:Key": number} from arena.conf and the svs files it
//                                         #includes, laid by the client over the stock zone's settings
// Run after editing src/Dare.Arenas/tutorial/script.json or site/tutorial-vex.svg:
//   node tools/tutorial-lvz/build.js
//
// The look is the browser's mentor box (site/tutorial.css, Chris's approved retro CRT mockup): an amber
// panel on #120a00 with faint scanlines, a 3px amber border and a hard 4px shadow, Vex's portrait
// (site/tutorial-vex.svg, rasterised by portrait.js), the name and call sign, the step "n/20" and the line
// in pale amber with the keys on amber keycaps. The 8x12 bitmap font (font.js) stands in for VT323 and
// Press Start 2P (the name is drawn at twice the size).
//
// Object ids (the zone toggles them per player; all are ServerControlled, so they start off). There are no HUD
// covers (4000-4005 are gone: they hid the stars and made the start choppy); the HUD pointers do the teaching.
//   4100 mentor box, 4101/4102 portrait (eye glow bright/dim), 4110 skip popup, 4111 "Try the
//   tutorial" popup, 4200 the beacon (a map object), 5000 + TutorialLine.Index each line.
//   Draft 3's guidance (src/Dare.Arenas.Core/TutorialHint.cs TutorialLvz has the same arithmetic):
//   4210 + i  the map marker of the script's i-th spot (script.json "spots", in file order)
//   4300 + d  the waypoint arrow for direction d (0 N, then every 22.5 degrees clockwise to 15 NNW), round the
//             screen centre, a 2-frame pulse
//   4320 + HudPart  an arrow pointing at that part: radar, energy, statbox, items, chat
//   4400 + n  the countdown digit n, 0-10
//   6000 + k  the objective strip of the k-th step that has an objective (step order)
// Screen positions use the CLV2 reference points, which Continuum and the Dare client share; where the Dare client
// draws each HUD part (crates/oss-client/src/game/hud.rs, whose anchors were measured against Continuum) is in
// tests/js/tutorial-lvz.test.js, which keeps everything here off those parts. The mentor box is pinned to the chat's
// top-left (7) with a negative y, so it sits bottom-left above the chat (and room for four more chat lines), right
// of the items column; the objective strip sits on top of it, as one unit.
"use strict";

const fs = require("node:fs");
const path = require("node:path");
const Lvz = require("../../src/Dare.Arenas/Web/wwwroot/lvz.js");
const Font = require("./font.js");
const Portrait = require("./portrait.js");
const Arrows = require("./arrows.js");
const TrainingMap = require("./map.js");

const ROOT = path.join(__dirname, "../..");
const SCRIPT = path.join(ROOT, "src/Dare.Arenas/tutorial/script.json");
const ARENA = path.join(ROOT, "deploy/arenas/#training");

const SC = Lvz.MODES.indexOf("ServerControlled"), TOPMOST = Lvz.LAYERS.indexOf("TopMost"), AFTER_TILES = Lvz.LAYERS.indexOf("AfterTiles");
const FILE_TIME = 1795737600; // fixed, so a rebuild of the same script gives the same .lvz
const TEXT_CHARS = 48, TEXT_W = TEXT_CHARS * Font.W, TEXT_H = 2 * Font.H;
/** The call sign beside the name, and the box's buttons: UI, like the browser's (site/tutorial.js), not
 *  dialogue. Continuum can't click, so its buttons are the commands they send. */
const CALL_SIGN = "WING LEADER";
const BUTTONS = [["?SKIP", true], ["?LEAVE", false]], BUTTON_H = 20;

// The panel, in the mockup's numbers: border 3, padding 12, a 14 gap after the portrait, a 4px hard shadow.
const EDGE = 3, PAD = 12, GAP = 14, SHADOW = 4;
const FACE = Portrait.SIZE, WELL = 2, FACE_BOX = WELL + FACE + WELL; // the portrait in a 2px #5a3a00 well
const TEXT_X = EDGE + PAD + FACE_BOX + GAP; // the text column, from the box's left
const BOX_W = TEXT_X + TEXT_W + PAD + EDGE, BOX_H = EDGE + PAD + FACE_BOX + PAD + EDGE;
const INK_LEFT = 1, INK_TOP = 2, INK_BOTTOM = 9; // a glyph's ink rows in its 8x12 cell, descenders aside (font.js)
const NAME_SCALE = 2, NAME_Y = EDGE + PAD - INK_TOP * NAME_SCALE; // the name's ink starts at the padding
const HEAD_Y = NAME_Y + INK_BOTTOM * NAME_SCALE - INK_BOTTOM; // call sign and step: their ink ends where the name's does
const LINE_TEXT_Y = 14; // in a box line's image, below the step number
const LINE_H = LINE_TEXT_Y + TEXT_H; // a box line: the step number, then two rows
const POP_W = EDGE + PAD + TEXT_W + PAD + EDGE, POP_H = EDGE + PAD + TEXT_H + PAD + EDGE;
// Continuum draws pure black as see-through, so every image's dark is a colour that isn't black in 16-bit colour
const COL = {
  panel: [0x12, 0x0a, 0x00], scan: [32, 20, 0], // #120a00, and rgba(255,176,0,.06) over it
  edge: [0xff, 0xb0, 0x00], shadow: [0x5a, 0x3a, 0x00], well: [0x1a, 0x0f, 0x00],
  name: [0xff, 0xb0, 0x00], dim: [0xc9, 0x8a, 0x00], text: [0xff, 0xd3, 0x6b],
  keycap: [0xff, 0xb0, 0x00], keycapText: [0x1a, 0x0f, 0x00], beacon: [80, 232, 255],
  red: [0xff, 0x3b, 0x1f], // the mockup's accent
};
const REF = { topLeft: 0, centre: 1, bottomRight: 2, statBox: 3, specialsTop: 4, belowEnergy: 6, chat: 7, radar: 8, weaponsTop: 10 };
const ID = { box: 4100, portrait: [4101, 4102], skip: 4110, tryIt: 4111, beacon: 4200, line: 5000,
  marker: 4210, arrow: 4300, pointer: 4320, digit: 4400, objective: 6000 };
const MARKERS = 10, MAX_COUNTDOWN = 10; // TutorialLvz.Markers, TutorialLvz.MaxCountdown
const POPUP_OF = { skip_popup: ID.skip, try_tutorial: ID.tryIt }; // prompts shown in a popup; the rest in the mentor box

// Where things go. x/y are offsets from the reference point; w/h the image size.
// Three more chat lines' room above reference 7, which the box stays clear of. Not more: at 768 high the objective
// strip on top of the box must stay below the waypoint arrow under the ship.
const UPPER_CHAT_Y = -36;
const BOX = { x: 44, y: UPPER_CHAT_Y - 2 - (BOX_H + SHADOW) }; // above the chat lines, right of the items column
const PORTRAIT_AT = { x: BOX.x + EDGE + PAD + WELL, y: BOX.y + EDGE + PAD + WELL };
const LINE_AT = { x: BOX.x + TEXT_X, y: BOX.y + HEAD_Y };
const POPUP = { x: -POP_W / 2, y: -170 }; // centred above the ship
const POPUP_LINE_AT = { x: POPUP.x + EDGE + PAD, y: POPUP.y + EDGE + PAD };

// Draft 3's guidance. The objective strip sits on top of the mentor box as one unit: the box's left edge and width
// (without the shadow), its bottom row touching the box's top border, so the eye goes to Vex. Quieter than the box:
// one row (a red bullet, "OBJECTIVE" and the text), dim amber, a 1px border, no shadow.
const OBJECTIVE_LABEL = "OBJECTIVE", OBJ_CHARS = 40, OBJ_EDGE = 1, OBJ_PAD = 2, BULLET = 6;
const OBJ_TEXT_X = OBJ_EDGE + OBJ_PAD + BULLET + 6 + (OBJECTIVE_LABEL.length + 1) * Font.W; // the text, after the label
const OBJ_W = BOX_W, OBJ_H = OBJ_EDGE + OBJ_PAD + Font.H + OBJ_PAD + OBJ_EDGE;
const OBJ_AT = { x: BOX.x, y: BOX.y - OBJ_H }; // from reference 7, like the box
// The countdown digit: large, centred, DIGIT_Y below the energy bar (reference 6, the middle of its bottom edge).
const DIGIT_SCALE = 6, DIGIT_SHADOW = 4, DIGIT_Y = 12;
// The waypoint arrows: arrowheads (arrows.js, 24 long and 22 across, about the ship's own size, plus their 2 px
// outline), 16 directions (0 N, then every 22.5 degrees clockwise), on a ring ARROW_RADIUS from the screen centre: far
// enough out to read as a pointer, not part of the ship, and so fine a step that the arrow follows the way round.
// Each is a 2-frame pulse (ARROW_PULSE apart along its way, ARROW_PULSE_TIME a cycle) that draws the eye: frame 0
// in, frame 1 out. ARROW is the image (one frame): it holds the arrowhead at any angle plus the pulse.
// At 1024x768 the ring is squeezed from above by the skip popup (its bottom 112 px over the centre: hence 90, not more)
// and from below by the objective strip on the mentor box (its top 82 px under the centre, and the box reaches 60 px
// right of the centre). So the arrows pointing down sit closer in: S and the two either side ARROW_RADIUS_LOW (their
// inner edge still 40 px from the centre, clear of the ship), SE and SW ARROW_RADIUS_DIAG; tests/js/tutorial-lvz.test.js
// checks every direction against the box, the popups and the ship at 1024x768, 1920x1080 and Continuum's 1888x1016.
const ARROW = 40, ARROW_RADIUS = 90, ARROW_RADIUS_DIAG = 86, ARROW_RADIUS_LOW = 62, ARROW_PULSE = 4, ARROW_PULSE_TIME = 50;
const ARROW_DIRS = 16;
/** Unit vector of arrow direction d (0 N, clockwise, y down). */
const arrowDir = (d) => { const a = (d * 2 * Math.PI) / ARROW_DIRS; return [Math.sin(a), -Math.cos(a)]; };
/** The ring radius for arrow direction d: the ones pointing down closer in, clear of the mentor box at 1024x768. */
const arrowRadius = (d) => {
  const off = Math.abs(d - ARROW_DIRS / 2); // 0 S, 1 SSE/SSW, 2 SE/SW
  return off <= 1 ? ARROW_RADIUS_LOW : off === 2 ? ARROW_RADIUS_DIAG : ARROW_RADIUS;
};
// The HUD pointers' directions: 0 N, 1 NE ... 7 NW.
const DIRS = [[0, -1], [1, -1], [1, 0], [1, 1], [0, 1], [-1, 1], [-1, 0], [-1, -1]]; // N NE E SE S SW W NW, y down
// The HUD pointers: the arrowhead on a short stem (arrows.js, 26 long) in POINTER px images, next to each part and
// pointing at it, from the part's own reference point (tests/js/tutorial-lvz.test.js has where each part is):
const POINTER = 32;
const POINTERS = [
  // above the radar's clock line, near its left edge (the radar is 168 across at 1024 wide), pointing down
  { id: ID.pointer + 0, part: "radar", dir: 4, xRef: REF.radar, x: 24, yRef: REF.radar, y: -16 - 6 - POINTER },
  // right of the energy bar's right end (it is 480 across, centred), pointing left
  { id: ID.pointer + 1, part: "energy", dir: 6, xRef: REF.belowEnergy, x: 240 + 6, yRef: REF.topLeft, y: 0 },
  // off the player list's bottom-right corner (reference 3), pointing back at it
  { id: ID.pointer + 2, part: "statbox", dir: 7, xRef: REF.statBox, x: 4, yRef: REF.statBox, y: 4 },
  // right of the specials column (count tab to 37), level with its middle, pointing left
  { id: ID.pointer + 3, part: "items", dir: 6, xRef: REF.specialsTop, x: 16, yRef: REF.specialsTop, y: (6 * 25 + 24) / 2 - POINTER / 2 },
  // above the room over the chat lines, left of the mentor box, pointing down
  { id: ID.pointer + 4, part: "chat", dir: 4, xRef: REF.chat, x: 6, yRef: REF.chat, y: UPPER_CHAT_Y - 4 - POINTER },
];
const MARKER = 40; // the map marker's reticle, centred on the spot's tile

// ---- text ------------------------------------------------------------------------------------------
/** Like TutorialScript.ForContinuum: {action} -> the Continuum key; unknown placeholders stay. */
const forContinuum = (text, keys) => text.replace(/\{(\w+)\}/g, (m, k) => (Object.hasOwn(keys, k) ? keys[k] : m));
// A filled-in key's characters go through the wrap shifted into the private-use area, so the rows still
// know which characters sit on a keycap.
const KEY = 0xe000;
const markKey = (s) => [...s].map((c) => String.fromCharCode(KEY + c.charCodeAt(0))).join("");
const isKey = (c) => c.charCodeAt(0) >= KEY;
const plain = (c) => (isKey(c) ? String.fromCharCode(c.charCodeAt(0) - KEY) : c);
/** A line as the rows of its bubble, its keys' characters marked (see markKey). */
const keyedRows = (text, keys, chars = TEXT_CHARS) => Font.wrap(text.replace(/\{(\w+)\}/g, (m, k) => (Object.hasOwn(keys, k) ? markKey(keys[k]) : m)), chars);
/** A line as the rows of its bubble. */
const layoutLine = (text, keys, chars = TEXT_CHARS) => keyedRows(text, keys, chars).map((r) => [...r].map(plain).join(""));
/** Where a line's keycaps go: [{ row, from, to }], in characters. */
function keySpans(text, keys, chars = TEXT_CHARS) {
  const out = [];
  keyedRows(text, keys, chars).forEach((r, row) => {
    const cs = [...r];
    for (let i = 0; i < cs.length; i++) {
      if (!isKey(cs[i]) || (i > 0 && isKey(cs[i - 1]))) continue;
      let j = i;
      while (j < cs.length && isKey(cs[j])) j++;
      out.push({ row, from: i, to: j });
    }
  });
  return out;
}

/** The script's lines in TutorialScript.AllLines() order: step lines (with the step and step count the
 *  zone says them with), then prompts; index from 0. */
function allLines(script) {
  const of = script.steps.length;
  const out = script.steps.flatMap((s, i) => s.lines.map((text) => ({ text, step: i + 1, of })));
  for (const p of script.prompts || []) out.push({ text: p.text, id: p.id });
  return out.map((l, index) => ({ ...l, index }));
}

// ---- pictures ---------------------------------------------------------------------------------------
function raster(width, height, fill = null) {
  const rgb = new Uint8Array(width * height * 3); // 0,0,0 = see-through in Continuum
  const r = {
    width, height, rgb,
    set(x, y, c) { if (x >= 0 && y >= 0 && x < width && y < height) rgb.set(c, (y * width + x) * 3); },
    rect(x0, y0, w, h, c) { for (let y = y0; y < y0 + h; y++) for (let x = x0; x < x0 + w; x++) r.set(x, y, c); },
    text(s, x, y, c, scale = 1) { Font.draw(s, x, y, (px, py) => r.set(px, py, c), scale); },
  };
  if (fill) r.rect(0, 0, width, height, fill);
  return r;
}

/** An 8-bit BMP (bottom-up, uncompressed) of a raster with at most 256 colours. */
function bmp(r) {
  const palette = [], index = new Map(), px = new Uint8Array(r.width * r.height);
  for (let i = 0; i < px.length; i++) {
    const key = (r.rgb[i * 3] << 16) | (r.rgb[i * 3 + 1] << 8) | r.rgb[i * 3 + 2];
    let k = index.get(key);
    if (k === undefined) {
      if (palette.length === 256) throw new Error("more than 256 colours in one image");
      k = palette.length; index.set(key, k); palette.push(key);
    }
    px[i] = k;
  }
  const stride = (r.width + 3) & ~3, off = 54 + 256 * 4, size = off + stride * r.height;
  const b = Buffer.alloc(size);
  b.write("BM", 0, "latin1"); b.writeUInt32LE(size, 2); b.writeUInt32LE(off, 10);
  b.writeUInt32LE(40, 14); b.writeInt32LE(r.width, 18); b.writeInt32LE(r.height, 22);
  b.writeUInt16LE(1, 26); b.writeUInt16LE(8, 28); b.writeUInt32LE(0, 30); b.writeUInt32LE(stride * r.height, 34);
  b.writeInt32LE(2835, 38); b.writeInt32LE(2835, 42); b.writeUInt32LE(256, 46); b.writeUInt32LE(0, 50);
  palette.forEach((c, i) => { b[54 + i * 4] = c & 255; b[55 + i * 4] = (c >> 8) & 255; b[56 + i * 4] = c >> 16; });
  for (let y = 0; y < r.height; y++) b.set(px.subarray(y * r.width, (y + 1) * r.width), off + (r.height - 1 - y) * stride);
  return new Uint8Array(b);
}

/** The panel: amber border, #120a00 with a faint amber scanline every third row, and the hard shadow
 *  down-right (the image is SHADOW bigger each way; its two empty corners stay see-through). */
function panel(w, h) {
  const r = raster(w + SHADOW, h + SHADOW);
  r.rect(SHADOW, SHADOW, w, h, COL.shadow);
  r.rect(0, 0, w, h, COL.edge);
  for (let y = EDGE; y < h - EDGE; y++) r.rect(EDGE, y, w - 2 * EDGE, 1, (y - EDGE) % 3 === 0 ? COL.scan : COL.panel);
  return r;
}

/** A line's rows from `y`, its keys on amber keycaps. A keycap reaches a pixel past the key's cells on each
 *  side, which is blank there: glyph ink is columns 1-5 of the 8-wide cell. */
function drawRows(r, text, keys, y, { x = 0, chars = TEXT_CHARS, maxRows = 2, ink = COL.text, cap = COL.keycap, capInk = COL.keycapText } = {}) {
  const rows = keyedRows(text, keys, chars);
  if (rows.length > maxRows) throw new Error(`text too long (${maxRows} rows of ${chars}): ${text}`);
  for (const { row, from, to } of keySpans(text, keys, chars)) r.rect(x + from * Font.W - 1, y + row * Font.H + 1, (to - from) * Font.W + 2, Font.H - 2, cap);
  rows.forEach((row, i) => [...row].forEach((c, k) => r.text(plain(c), x + k * Font.W, y + i * Font.H, isKey(c) ? capInk : ink)));
}

/** A mentor-box line: "n/of" right-aligned on the name's row (none for a prompt), then the line. */
function boxLineImage(l, keys) {
  const r = raster(TEXT_W, LINE_H);
  if (l.step) { const s = `${l.step}/${l.of}`; r.text(s, TEXT_W - s.length * Font.W, 0, COL.dim); }
  drawRows(r, l.text, keys, LINE_TEXT_Y);
  return r;
}

/** A popup's line: just the rows. */
function popupLineImage(l, keys) {
  const r = raster(TEXT_W, TEXT_H);
  drawRows(r, l.text, keys, 0);
  return r;
}

/** The mentor box: the panel, the portrait's well, the name, the call sign and the buttons. */
function mentorBox(name) {
  const r = panel(BOX_W, BOX_H);
  const at = EDGE + PAD;
  r.rect(at, at, FACE_BOX, FACE_BOX, COL.shadow);
  r.rect(at + WELL, at + WELL, FACE, FACE, COL.well);
  const shown = name.toUpperCase();
  r.text(shown, TEXT_X, NAME_Y, COL.name, NAME_SCALE);
  r.text(CALL_SIGN, TEXT_X + shown.length * Font.W * NAME_SCALE + 10, HEAD_Y, COL.dim);
  // the browser's Skip (filled) and Leave (outlined) buttons, as the commands that do the same here
  let x = TEXT_X;
  const y = at + FACE_BOX - BUTTON_H;
  for (const [label, filled] of BUTTONS) {
    const w = label.length * Font.W + 16;
    r.rect(x, y, w, BUTTON_H, COL.edge);
    if (!filled) for (let row = y + 2; row < y + BUTTON_H - 2; row++) r.rect(x + 2, row, w - 4, 1, (row - EDGE) % 3 === 0 ? COL.scan : COL.panel);
    r.text(label, x + 8, y + (BUTTON_H - Font.H) / 2, filled ? COL.keycapText : COL.name);
    x += w + 8;
  }
  return r;
}

function beaconSheet() { // two frames: a ring, then a wider fainter ring
  const S = 48, r = raster(S * 2, S);
  for (let f = 0; f < 2; f++) for (let y = 0; y < S; y++) for (let x = 0; x < S; x++) {
    const d = Math.hypot(x + 0.5 - S / 2, y + 0.5 - S / 2), rad = f ? 21 : 17;
    if (Math.abs(d - rad) < 1.6) r.set(f * S + x, y, f ? [40, 150, 190] : COL.beacon);
    else if (d < 3) r.set(f * S + x, y, COL.beacon);
  }
  return r;
}

// ---- Draft 3's guidance ------------------------------------------------------------------------------
/** The objectives, as TutorialLvz numbers them: 6000 + the step's place among the steps that have one. */
const objectives = (script) => script.steps.filter((s) => s.objective != null).map((s, k) => ({ id: ID.objective + k, step: s.id, text: s.objective }));
/** The map markers: 4210 + the spot's place in script.json's spots (TutorialLvz.MarkerOf), the first ten. */
function markers(script) {
  return Object.entries(script.spots || {}).slice(0, MARKERS).map(([spot, at], i) => {
    const [x, y] = at.split(" ").map(Number);
    return { id: ID.marker + i, spot, x, y };
  });
}
/** An objective's text as Continuum shows it: one row, keys filled in. */
const objectiveText = (text, keys) => layoutLine(text, keys, OBJ_CHARS).join(" ");

/** The objective strip: the panel's dark with a 1px dim border, a red bullet, "OBJECTIVE" and the text in dim amber,
 *  its keys on dim keycaps. As wide as the mentor box. */
function objectiveImage(text, keys) {
  const r = raster(OBJ_W, OBJ_H, COL.dim), y = OBJ_EDGE + OBJ_PAD - 1; // the cell's ink (rows 2-11 of 12) centred
  for (let row = OBJ_EDGE; row < OBJ_H - OBJ_EDGE; row++) r.rect(OBJ_EDGE, row, OBJ_W - 2 * OBJ_EDGE, 1, (row - OBJ_EDGE) % 3 === 0 ? COL.scan : COL.panel);
  const x = OBJ_EDGE + OBJ_PAD;
  r.rect(x, y + INK_TOP + 1, BULLET, BULLET, COL.red);
  r.text(OBJECTIVE_LABEL, x + BULLET + 6, y, COL.dim);
  if (OBJ_TEXT_X + objectiveText(text, keys).length * Font.W > OBJ_W - OBJ_EDGE - OBJ_PAD) throw new Error(`objective too long: ${text}`);
  drawRows(r, text, keys, y, { x: OBJ_TEXT_X, chars: OBJ_CHARS, maxRows: 1, ink: COL.dim, cap: COL.dim, capInk: COL.keycapText });
  return r;
}

/** A waypoint arrow (16 directions: a 2-frame pulse sheet, in then out) and a HUD pointer (8): the amber arrowheads
 *  of arrows.js, turned to direction `dir`. */
function chevron(dir) {
  const r = raster(ARROW * 2, ARROW);
  [-ARROW_PULSE / 2, ARROW_PULSE / 2].forEach((shift, f) => {
    const p = Arrows.arrowhead(arrowDir(dir), ARROW, shift);
    for (let y = 0; y < ARROW; y++) for (let x = 0; x < ARROW; x++) {
      const i = (y * ARROW + x) * 3;
      if (p.rgb[i] || p.rgb[i + 1] || p.rgb[i + 2]) r.set(f * ARROW + x, y, [p.rgb[i], p.rgb[i + 1], p.rgb[i + 2]]);
    }
  });
  return r;
}
const pointerArrow = (dir) => toRaster(Arrows.pointer(DIRS[dir], POINTER));
function toRaster(p) { const r = raster(p.width, p.height); r.rgb.set(p.rgb); return r; }

/** The map marker: an amber ring with red ticks at the four points and an amber dot in the middle. */
function markerImage() {
  const r = raster(MARKER, MARKER), c = MARKER / 2;
  for (let y = 0; y < MARKER; y++) for (let x = 0; x < MARKER; x++) {
    const dx = x + 0.5 - c, dy = y + 0.5 - c, d = Math.hypot(dx, dy);
    if (Math.abs(d - 14) < 1.5 || d < 2.5) r.set(x, y, COL.edge);
    else if ((Math.abs(dx) < 1.5 || Math.abs(dy) < 1.5) && d >= 9 && d < c) r.set(x, y, COL.red);
  }
  return r;
}

/** A countdown number: the font at DIGIT_SCALE in amber over a hard #5a3a00 shadow, cropped to the glyphs' ink
 *  (columns 1-5, rows 2-9 of each 8x12 cell). */
function digitImage(n) {
  const s = String(n), S = DIGIT_SCALE, w = (s.length * Font.W - 3) * S, h = (INK_BOTTOM - INK_TOP + 1) * S;
  const r = raster(w + DIGIT_SHADOW, h + DIGIT_SHADOW);
  r.text(s, -INK_LEFT * S + DIGIT_SHADOW, -INK_TOP * S + DIGIT_SHADOW, COL.shadow, S);
  r.text(s, -INK_LEFT * S, -INK_TOP * S, COL.edge, S);
  return r;
}

// ---- the .lvz --------------------------------------------------------------------------------------------
async function buildLvz(script) {
  const lvz = Lvz.blank();
  const keys = script.continuumKeys || {};
  const addImage = (name, r, cols = 1, time = 100) => {
    const f = Lvz.putFile(lvz, name, bmp(r));
    f.time = FILE_TIME;
    lvz.images.push({ file: name, cols, rows: 1, time });
    return lvz.images.length - 1;
  };
  const screen = (id, image, xRef, x, yRef, y) => {
    if ([x, y].some((v) => v < -2048 || v > 2047)) throw new Error(`object ${id}: a screen offset is -2048..2047`);
    lvz.objects.push(Lvz.newObject({ map: false, id, image, xRef, x, yRef, y, layer: TOPMOST, mode: SC, time: 0 }));
  };

  screen(ID.box, addImage("mentor_box.bmp", mentorBox(script.mentor)), REF.chat, BOX.x, REF.chat, BOX.y);
  Portrait.frames().forEach((p, i) => screen(ID.portrait[i], addImage(`mentor_${i ? "dim" : "bright"}.bmp`, p), REF.chat, PORTRAIT_AT.x, REF.chat, PORTRAIT_AT.y));

  const popImage = addImage("popup.bmp", panel(POP_W, POP_H));
  for (const id of [ID.skip, ID.tryIt]) screen(id, popImage, REF.centre, POPUP.x, REF.centre, POPUP.y);

  for (const l of allLines(script)) {
    const inPopup = !!POPUP_OF[l.id];
    const image = addImage(`line_${String(l.index).padStart(3, "0")}.bmp`, inPopup ? popupLineImage(l, keys) : boxLineImage(l, keys));
    const at = inPopup ? POPUP_LINE_AT : LINE_AT, ref = inPopup ? REF.centre : REF.chat;
    screen(ID.line + l.index, image, ref, at.x, ref, at.y);
  }

  const b = TrainingMap.SPOTS.beacon;
  lvz.objects.push(Lvz.newObject({ map: true, id: ID.beacon, image: addImage("beacon.bmp", beaconSheet(), 2, 80),
    x: b.x * 16 + 8 - 24, y: b.y * 16 + 8 - 24, layer: AFTER_TILES, mode: SC, time: 0 }));

  // Draft 3's guidance, last so it draws over everything
  for (const o of objectives(script))
    screen(o.id, addImage(`objective_${String(o.id - ID.objective).padStart(2, "0")}.bmp`, objectiveImage(o.text, keys)), REF.chat, OBJ_AT.x, REF.chat, OBJ_AT.y);
  for (let n = 0; n <= MAX_COUNTDOWN; n++) {
    const im = digitImage(n);
    screen(ID.digit + n, addImage(`countdown_${String(n).padStart(2, "0")}.bmp`, im), REF.belowEnergy, -Math.floor((im.width - DIGIT_SHADOW) / 2), REF.belowEnergy, DIGIT_Y);
  }
  for (let d = 0; d < ARROW_DIRS; d++) {
    const [ux, uy] = arrowDir(d), rad = arrowRadius(d);
    screen(ID.arrow + d, addImage(`arrow_${String(d).padStart(2, "0")}.bmp`, chevron(d), 2, ARROW_PULSE_TIME), REF.centre, Math.round(rad * ux) - ARROW / 2, REF.centre, Math.round(rad * uy) - ARROW / 2);
  }
  for (const p of POINTERS) screen(p.id, addImage(`pointer_${p.part}.bmp`, pointerArrow(p.dir)), p.xRef, p.x, p.yRef, p.y);
  const markerPic = addImage("marker.bmp", markerImage());
  for (const m of markers(script))
    lvz.objects.push(Lvz.newObject({ map: true, id: m.id, image: markerPic, x: m.x * 16 + 8 - MARKER / 2, y: m.y * 16 + 8 - MARKER / 2, layer: AFTER_TILES, mode: SC, time: 0 }));

  if (lvz.images.length > 256) throw new Error("more than 256 images");
  return lvz;
}

// The arena's settings as {"Section:Key": number}: arena.conf with its #include lines read in place (the zone's
// conf/svs, from the vendored server's Zone folder, which the deployed zone runs), later values winning, as the
// zone reads them. This is what the browser's offline training lays over the stock settings. Comments (;) and
// values that aren't whole numbers are left out; names match in any case (the later spelling is kept). `include(name)` gives an included file's text.
function settingsJson(conf, include = () => { throw new Error("no #include reader"); }, out = {}, depth = 0) {
  if (depth > 8) throw new Error("#include nested too deep");
  let section = null;
  for (const raw of conf.split(/\r?\n/)) {
    const line = raw.replace(/;.*$/, "").trim();
    if (!line) continue;
    const inc = /^#include\s+(\S+)/.exec(line);
    if (inc) { settingsJson(include(inc[1]), include, out, depth + 1); continue; }
    if (line.startsWith("#")) continue;
    const head = /^\[([^\]]+)\]$/.exec(line);
    if (head) { section = head[1].trim(); continue; }
    const kv = /^([^=]+?)\s*=\s*(.*)$/.exec(line);
    if (!kv || section === null) continue;
    const key = `${section}:${kv[1]}`;
    if (!/^-?\d+$/.test(kv[2])) continue;
    // names match in any case, as the zone reads them: a later spelling replaces an earlier one
    for (const old of Object.keys(out)) if (old.toLowerCase() === key.toLowerCase()) delete out[old];
    out[key] = Number(kv[2]);
  }
  return out;
}

// The deployed zone's own folder of configuration (conf/svs/...), for arena.conf's #include lines.
const ZONE_CONF_ROOT = path.join(ROOT, "vendor/SubspaceServer/src/SubspaceServer/Zone");
const readZoneConf = (name) => fs.readFileSync(path.join(ZONE_CONF_ROOT, name), "utf8");

async function main() {
  const script = JSON.parse(fs.readFileSync(SCRIPT, "utf8"));
  fs.mkdirSync(ARENA, { recursive: true });
  const lvz = await buildLvz(script);
  fs.writeFileSync(path.join(ARENA, "tutorial.lvz"), await Lvz.write(lvz));
  fs.writeFileSync(path.join(ARENA, "training.lvl"), TrainingMap.lvl());
  const settings = settingsJson(fs.readFileSync(path.join(ARENA, "arena.conf"), "utf8"), readZoneConf);
  fs.writeFileSync(path.join(ARENA, "settings.json"), JSON.stringify(settings, null, 1) + "\n");
  console.log(`tutorial.lvz: ${lvz.objects.length} objects, ${lvz.images.length} images; training.lvl; settings.json: ${Object.keys(settings).length} settings`);
}

if (require.main === module) main().catch((e) => { console.error(e.message); process.exit(1); });

module.exports = { ARROW, POINTER, ARROW_RADIUS, ARROW_RADIUS_DIAG, ARROW_RADIUS_LOW, ARROW_PULSE, ARROW_PULSE_TIME, ARROW_DIRS, arrowDir, arrowRadius, DIRS, chevron, pointerArrow, mentorBox, TEXT_W, TEXT_H, TEXT_CHARS, LINE_H, CALL_SIGN, ID, COL, SHADOW, BOX_W, OBJ_W, OBJ_H, OBJECTIVE_LABEL, POINTERS, forContinuum, layoutLine,
  keySpans, allLines, objectives, markers, objectiveText, objectiveImage, buildLvz, bmp, settingsJson, readZoneConf };
