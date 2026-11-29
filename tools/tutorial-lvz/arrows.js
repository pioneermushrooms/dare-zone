// The tutorial's directional art: the waypoint arrowhead (4300 + d) and the HUD pointer (4320 + HudPart),
// in the mentor box's retro amber. Each is a filled polygon in its own frame (u along the way it points,
// v across, pixels), turned mathematically to its direction and sampled once per pixel centre, so every
// direction is crisp at its real size; nothing is a rotated bitmap.
//
// The colours, from the inside out: an amber #ffb000 body, bevelled by screen-space light from the top
// left (edges facing it #ffe28a, edges facing away #c98a00, those facing straight away #a86400; inside the bevel,
// the half of the shape facing the light #ffb000 and the other #c98a00, split along its spine), a red #ff3b1f
// pip at the heart of the arrowhead, and a 2 px dark outline that is never pure black (Continuum
// shows 0,0,0 in an LVZ image as see-through). The Dare client draws its waypoint arrow with the same
// shape, sizes and rules (crates/oss-client/src/game/hud.rs, `arrowhead`); keep the two in step.
"use strict";

const { inside } = require("./portrait.js");

const COL = {
  body: [0xff, 0xb0, 0x00], light: [0xff, 0xe2, 0x8a], shade: [0xc9, 0x8a, 0x00], deep: [0xa8, 0x64, 0x00],
  line: [24, 12, 0], red: [0xff, 0x3b, 0x1f],
};
const OUTLINE = 2; // the dark outline, outside the shape
const BEVEL = 2; // the lit and shaded bands, inside it
const LIGHT = [-0.6, -0.8]; // towards the light, on screen (y down): top left, a little more top so no direction ties

/** The waypoint arrowhead: a notched dart 24 long and 22 across, its tip at +u. */
const ARROWHEAD = [[14, 0], [-10, 11], [-6, 0], [-10, -11]];
const PIP = { u: 1, r: 2.2 }; // the red pip, a dot on the spine just ahead of the notch
/** The HUD pointer: the same notched head, shorter, on a solid stem; 26 long, 22 across. */
const POINTER_SHAPE = [[13, 0], [0, 11], [2, 4], [-13, 4], [-13, -4], [2, -4], [0, -11]];

function edges(points) {
  // outward normals, whichever way round the points go
  let area = 0;
  points.forEach(([x0, y0], i) => { const [x1, y1] = points[(i + 1) % points.length]; area += x0 * y1 - x1 * y0; });
  const s = area > 0 ? 1 : -1;
  return points.map(([ax, ay], i) => {
    const [bx, by] = points[(i + 1) % points.length], len = Math.hypot(bx - ax, by - ay);
    return { ax, ay, bx, by, nx: (s * (by - ay)) / len, ny: (-s * (bx - ax)) / len };
  });
}
function segDist(e, u, v) {
  const du = e.bx - e.ax, dv = e.by - e.ay, t = Math.max(0, Math.min(1, ((u - e.ax) * du + (v - e.ay) * dv) / (du * du + dv * dv)));
  return Math.hypot(u - e.ax - t * du, v - e.ay - t * dv);
}

/** The colour of the shape `points`, pointing `angle` (radians, 0 east, y down), at (px, py) from its middle;
 *  null where nothing is drawn. `pip` puts the red pip in. */
function colourAt(points, angle, px, py, pip = false, es = edges(points)) {
  const ux = Math.cos(angle), uy = Math.sin(angle);
  const u = px * ux + py * uy, v = py * ux - px * uy; // v is the screen's (u turned a quarter clockwise)
  let best = Infinity, near = null;
  for (const e of es) { const d = segDist(e, u, v); if (d < best) { best = d; near = e; } }
  if (!inside(points, u, v)) return best <= OUTLINE ? COL.line : null;
  if (pip && Math.hypot(u - PIP.u, v) <= PIP.r) return COL.red;
  if (best >= BEVEL) {
    // two facets either side of the spine: the half facing the light is the body, the other in shade
    const side = Math.sign(v) || 1, lit = side * (-uy * LIGHT[0] + ux * LIGHT[1]);
    return lit >= 0 ? COL.body : COL.shade;
  }
  // the edge's outward normal, back on screen, against the light
  const sx = near.nx * ux - near.ny * uy, sy = near.nx * uy + near.ny * ux, lit = sx * LIGHT[0] + sy * LIGHT[1];
  if (lit > 0.3) return COL.light;
  if (lit < -0.85) return COL.deep;
  if (lit < -0.3) return COL.shade;
  return COL.body;
}

/** A size x size picture { width, height, rgb } of the shape pointing `angle`, its middle at the image's middle;
 *  unset pixels are 0,0,0 (see-through); `shift` moves the shape that many px along its way (the arrow's pulse).
 *  Throws if the ink would touch the image's edge. */
function picture(points, angle, size, pip = false, shift = 0) {
  const rgb = new Uint8Array(size * size * 3), es = edges(points), sx = shift * Math.cos(angle), sy = shift * Math.sin(angle);
  for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
    const c = colourAt(points, angle, x + 0.5 - size / 2 - sx, y + 0.5 - size / 2 - sy, pip, es);
    if (!c) continue;
    if (x === 0 || y === 0 || x === size - 1 || y === size - 1) throw new Error(`shape too big for a ${size} px image`);
    rgb.set(c, (y * size + x) * 3);
  }
  return { width: size, height: size, rgb };
}

const angleOf = ([dx, dy]) => Math.atan2(dy, dx);
const arrowhead = (dir, size, shift = 0) => picture(ARROWHEAD, angleOf(dir), size, true, shift);
const pointer = (dir, size) => picture(POINTER_SHAPE, angleOf(dir), size, false);

module.exports = { COL, OUTLINE, BEVEL, ARROWHEAD, POINTER_SHAPE, PIP, colourAt, picture, arrowhead, pointer };
