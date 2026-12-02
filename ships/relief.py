"""A flat pixel drawing turned in 3D, or relit as a solid, keeping it the same drawing.

The drawing becomes a solid (thick in the middle, rounded toward its outline; a ball if asked) with
the same picture on the back. A frame turns it, keeps the front-most point per game pixel and
lights it from a fixed light. Two rules keep the picture crisp:

- every game pixel shows one source pixel: the one most of that pixel's samples land on;
- it is drawn in that source pixel's own colour or a few lit or dark steps of it (snapped to
  another of the drawing's colours when one is close), never a blend.

Lighting is applied as the change from how the drawing is lit at rest, so the unturned frame is
the source exactly.
"""
from __future__ import annotations

import math

import numpy as np
from PIL import Image

DARK = (0.40, 0.56, 0.72, 0.86)   # darker steps: the colour times these
LIGHT = (0.22, 0.45)              # lighter steps: this far toward white
LEVELS = np.array(DARK + (1.0,) + tuple(1.0 + 1.1 * k for k in LIGHT), np.float32)
SNAP = 14                         # a step this close (RGB distance) to a drawing colour becomes it
LIGHT_DIR = (-0.45, -0.6, 0.66)   # up and to the left, toward the viewer


def _layers(mask: np.ndarray) -> np.ndarray:
    """How many pixels in from the outline each inside pixel is (1 at the outline)."""
    d = np.zeros(mask.shape, np.float32)
    cur = mask.copy()
    k = 0
    while cur.any():
        k += 1
        d[cur] = k
        p = np.pad(cur, 1)
        cur = cur & p[:-2, 1:-1] & p[2:, 1:-1] & p[1:-1, :-2] & p[1:-1, 2:]
    return d


def _blur(a: np.ndarray, n: int) -> np.ndarray:
    for _ in range(n):
        p = np.pad(a, 1, mode="edge")
        a = (p[:-2, 1:-1] + p[2:, 1:-1] + p[1:-1, :-2] + p[1:-1, 2:] + 2 * p[1:-1, 1:-1]) / 6
    return a


def _up(a: np.ndarray, s: int) -> np.ndarray:
    h, w = a.shape
    return np.asarray(Image.fromarray(a.astype(np.float32), "F").resize((w * s, h * s), Image.BILINEAR))


def _mask(src: np.ndarray) -> np.ndarray:
    return (src[..., 3] > 127) & (src[..., :3].max(axis=2) > 5)


def _lights():
    L = np.array(LIGHT_DIR, np.float32); L /= np.linalg.norm(L)
    V = np.array([0, 0, 1], np.float32)
    return L, (L + V) / np.linalg.norm(L + V), V


def _shade(n: np.ndarray, metal: float, shine: float = 0.6) -> np.ndarray:
    """How brightly a surface facing `n` (..., 3) is lit: diffuse, a highlight and a sky band."""
    L, Hv, V = _lights()
    diffuse = np.clip(n @ L, 0, 1)
    spec = np.clip(n @ Hv, 0, 1) ** 24
    refl = 2 * (n @ V)[..., None] * n - V
    sky = np.clip(1 - np.abs(refl[..., 1] + 0.35 + 0.25 * refl[..., 0]) * 2.2, 0, 1) ** 2
    return 0.75 * diffuse + shine * spec + metal * sky


def ramps(src: np.ndarray, palette: np.ndarray | None = None) -> np.ndarray:
    """Each pixel's colour at each of LEVELS (h*w x steps x 3), snapped to `palette` (the
    drawing's own colours) where a step comes close to one."""
    c = src[..., :3].reshape(-1, 3).astype(np.float32)
    ramp = np.stack([c * k for k in DARK] + [c] + [c + (255 - c) * k for k in LIGHT], 1)
    if palette is None:
        palette = np.unique(src[_mask(src)][:, :3], axis=0)
    pal = palette.astype(np.float32)
    if len(pal):
        d = np.linalg.norm(ramp[:, :, None, :] - pal[None, None], axis=3)
        ramp = np.where((d.min(axis=2) < SNAP)[..., None], pal[d.argmin(axis=2)], ramp)
    return np.clip(np.round(ramp), 0, 255).astype(np.uint8)


def _step(level: np.ndarray) -> np.ndarray:
    return np.abs(level[..., None] - LEVELS).argmin(axis=-1)


class Relief:
    """A drawing as a lit solid. `depth` is its thickness as a share of its size."""

    def __init__(self, img: Image.Image, scale: int = 4, depth: float = 0.3, sphere: bool = False,
                 back: str | None = None):
        """`back` "x" or "y": the back shows the drawing flipped about that axis, so after half a turn
        about it the picture reads upright and lit as drawn (else the back is the drawing seen through)."""
        src = np.asarray(img.convert("RGBA"))
        h, w = src.shape[:2]
        self.h, self.w, self.s = h, w, scale
        mask = _mask(src)
        s = scale
        self.src, self.rim = src, None
        if sphere:  # a rock's dark outline belongs to its silhouette: turn the inside, redraw the outline
            rim = mask & (_layers(mask) <= 1)
            if (mask & ~rim).sum() >= 4:
                self.rim, self.rim_colour = rim, np.median(src[rim][:, :3], axis=0).astype(np.uint8)
                mask = mask & ~rim
        d = _layers(mask)
        u = d / max(1.0, d.max())
        if sphere:  # round in profile, but following the drawing's own outline (a lumpy rock stays lumpy)
            height = depth * max(h, w) / 2 * np.clip(1 - (1 - u) ** 2, 0, 1) ** 0.75
        else:
            height = depth * max(h, w) / 2 * np.sqrt(u)
        height = np.maximum(_blur(height * mask, 2), 0.5) * mask
        M = np.kron(mask, np.ones((s, s), bool))
        H = np.maximum(_up(height, s) * s, 0.5) * M
        gy, gx = np.gradient(_blur(H, 2))
        my, mx = np.gradient(_blur(M.astype(np.float32), 3))   # outward at the rim, for the sides
        sy, sx = np.nonzero(M)
        sid = (sy // s) * w + (sx // s)                           # the source pixel each sample shows
        px, py, hz = sx - (w * s - 1) / 2, sy - (h * s - 1) / 2, H[sy, sx]
        nf = np.stack([-gx[sy, sx], -gy[sy, sx], np.ones_like(hz)], 1)
        nb = nf * np.array([1, 1, -1], np.float32)
        nf /= np.linalg.norm(nf, axis=1, keepdims=True)
        nb /= np.linalg.norm(nb, axis=1, keepdims=True)
        bid, brest = sid, nf
        if back in ("x", "y") and len(sid):
            fy, fx = (h - 1 - sy // s, sx // s) if back == "x" else (sy // s, w - 1 - sx // s)
            ok = mask[fy, fx]
            bid = np.where(ok, fy * w + fx, sid)
            brest = nf * (np.array([1, -1, 1], np.float32) if back == "x" else np.array([-1, 1, 1], np.float32))
        pts, nrm, ids = [np.stack([px, py, hz], 1), np.stack([px, py, -hz], 1)], [nf, nb], [sid, bid]
        rest, bias = [nf, brest], [np.zeros(len(sid)), np.zeros(len(sid))]
        if not sphere and len(sid):  # a wall from back to front along the outline
            rim = (_layers(mask) <= 1)[sy // s, sx // s]
            k = np.maximum(1, np.ceil(2 * hz[rim] / 0.75).astype(int))
            rep = np.repeat(np.nonzero(rim)[0], k)
            off = np.arange(len(rep)) - np.repeat(np.cumsum(k) - k, k)
            z = -hz[rep] + (off + 0.5) * (2 * hz[rep] / np.repeat(k, k))
            sn = np.stack([-mx[sy, sx], -my[sy, sx], np.zeros_like(hz)], 1)[rep]
            ln = np.linalg.norm(sn, axis=1, keepdims=True)
            sn = np.where(ln > 1e-6, sn / np.maximum(ln, 1e-6), [0, 0, 1])
            pts.append(np.stack([px[rep], py[rep], z], 1)); nrm.append(sn); ids.append(sid[rep])
            rest.append(nf[rep]); bias.append(np.full(len(rep), -0.12))
        if len(sid):  # walls where the surface drops steeply, so a turned view never sees through it
            P = np.pad(H, 1)
            low = np.minimum.reduce([P[:-2, 1:-1], P[2:, 1:-1], P[1:-1, :-2], P[1:-1, 2:]])[sy, sx]
            steep = (hz - low > 1.0) & (sphere | ~(_layers(mask) <= 1)[sy // s, sx // s])  # a slab's rim has its wall
            k = np.ceil((hz[steep] - low[steep]) / 0.75).astype(int)
            rep = np.repeat(np.nonzero(steep)[0], k)
            off = np.arange(len(rep)) - np.repeat(np.cumsum(k) - k, k)
            z = low[rep] + (off + 0.5) * ((hz[rep] - low[rep]) / np.repeat(k, k))
            # down the wall the texture carries on outward (as a rock's side would), not one pixel smeared
            out_x, out_y = nf[rep, 0], nf[rep, 1]
            ln = np.maximum(np.hypot(out_x, out_y), 1e-6)
            step = (hz[rep] - z) / s                                   # how far down, in source pixels
            qx = np.clip(np.round(sx[rep] / s + out_x / ln * step).astype(int), 0, w - 1)
            qy = np.clip(np.round(sy[rep] / s + out_y / ln * step).astype(int), 0, h - 1)
            wid = np.where(mask[qy, qx], qy * w + qx, sid[rep])
            for sign, n in ((1, nf), (-1, nb)):
                pts.append(np.stack([px[rep], py[rep], sign * z], 1)); nrm.append(n[rep]); ids.append(wid)
                rest.append(nf[rep]); bias.append(np.zeros(len(rep)))
        self.pts = np.concatenate(pts).astype(np.float32)
        self.nrm = np.concatenate(nrm).astype(np.float32)
        self.ids = np.concatenate(ids)
        self.rest = np.concatenate(rest).astype(np.float32)
        self.bias = np.concatenate(bias).astype(np.float32)
        self.ramps = ramps(src)

    def render(self, rot: np.ndarray, metal: float = 0.35, gain: float = 0.6, shine: float = 0.6,
               brightest: float = 9.0) -> Image.Image:
        """The solid turned by `rot` (3x3), lit, as an RGBA picture the drawing's size."""
        s, w, h = self.s, self.w, self.h
        W, H = w * s, h * s
        p, n = self.pts @ rot.T, self.nrm @ rot.T
        level = np.minimum(1 + gain * (_shade(n, metal, shine) - _shade(self.rest, metal, shine)), brightest) + self.bias
        x = np.round(p[:, 0] + (W - 1) / 2).astype(int)
        y = np.round(p[:, 1] + (H - 1) / 2).astype(int)
        order = np.argsort(p[:, 2], kind="stable")  # far first: the near one is written last and wins
        idb = np.full((H, W), -1, np.int64)
        lvb = np.zeros((H, W), np.float32)
        # each point where it lands, then the holes a turn opens filled from neighbours
        for dy, dx, holes in ((0, 0, False), (0, 1, True), (1, 0, True), (1, 1, True)):
            xx, yy = x[order] + dx, y[order] + dy
            ok = (xx >= 0) & (xx < W) & (yy >= 0) & (yy < H)
            o, xx, yy = order[ok], xx[ok], yy[ok]
            if holes:
                keep = idb[yy, xx] < 0
                o, xx, yy = o[keep], xx[keep], yy[keep]
            idb[yy, xx] = self.ids[o]
            lvb[yy, xx] = level[o]
        # one source pixel per game pixel: the one most of its samples show
        blk = idb.reshape(h, s, w, s).transpose(0, 2, 1, 3).reshape(h, w, s * s)
        lvk = lvb.reshape(h, s, w, s).transpose(0, 2, 1, 3).reshape(h, w, s * s)
        counts = np.where(blk >= 0, (blk[..., :, None] == blk[..., None, :]).sum(axis=3), 0)
        win = np.take_along_axis(blk, counts.argmax(axis=2)[..., None], 2)[..., 0]
        same = blk == win[..., None]
        lv = (lvk * same).sum(axis=2) / np.maximum(1, same.sum(axis=2))
        show = ((blk >= 0).sum(axis=2) * 2 >= s * s) & (win >= 0)
        out = np.zeros((h, w, 4), np.uint8)
        out[show, :3] = self.ramps[win[show], _step(lv)[show]]
        out[show, 3] = 255
        # pinholes (a steep part of the surface turned toward the viewer gets few samples): a gap
        # with opaque pixels on most sides takes the colour of one of them
        if np.allclose(rot, np.eye(3), atol=1e-6):  # unturned is the source
            return Image.fromarray(self.src.copy(), "RGBA") if self.rim is not None else Image.fromarray(out, "RGBA")
        for _ in range(2):
            a = out[..., 3] > 0
            p = np.pad(out, ((1, 1), (1, 1), (0, 0)))
            nb = [p[1 + dy:1 + dy + h, 1 + dx:1 + dx + w] for dy in (-1, 0, 1) for dx in (-1, 0, 1) if dy or dx]
            n = sum((q[..., 3] > 0).astype(int) for q in nb)
            hole = ~a & (n >= 6)
            if not hole.any():
                break
            for q in nb:
                take = hole & (q[..., 3] > 0)
                out[take] = q[take]
                hole &= ~take
        if self.rim is not None:  # the outline around this frame's silhouette, in the drawing's rim colours
            a = out[..., 3] > 0
            p = np.pad(a, 1)
            ring = ~a & (p[:-2, 1:-1] | p[2:, 1:-1] | p[1:-1, :-2] | p[1:-1, 2:] | p[:-2, :-2] | p[:-2, 2:] | p[2:, :-2] | p[2:, 2:])
            own = ring & self.rim                                     # where the drawing had outline here, its own pixel
            out[own] = self.src[own]
            out[ring & ~own, :3] = self.rim_colour
            out[ring & ~own, 3] = 255
        return Image.fromarray(out, "RGBA")


def rot_axis(axis, angle) -> np.ndarray:
    ax = np.array(axis, np.float64); ax /= np.linalg.norm(ax)
    x, y, z = ax
    c, s, t = math.cos(angle), math.sin(angle), 1 - math.cos(angle)
    return np.array([[t * x * x + c, t * x * y - s * z, t * x * z + s * y],
                     [t * x * y + s * z, t * y * y + c, t * y * z - s * x],
                     [t * x * z - s * y, t * y * z + s * x, t * z * z + c]], np.float32)


def turn(img: Image.Image, frames: int, axis: tuple[float, float, float], depth: float = 0.3,
         metal: float = 0.5, gain: float = 0.6, sphere: bool = False, shine: float = 0.6,
         brightest: float = 9.0) -> list[Image.Image]:
    """`frames` pictures of `img` making one full turn about `axis` (x right, y down, z out), as a
    solid `depth` of its size thick in the middle and rounded toward its outline (or a ball)."""
    back = ("y" if abs(axis[1]) >= abs(axis[0]) else "x") if sphere else None  # rocks: the far side reads upright
    rel = Relief(img, depth=depth, sphere=sphere, back=back)
    return [rel.render(rot_axis(axis, 2 * math.pi * f / frames), metal=metal, gain=gain, shine=shine, brightest=brightest) for f in range(frames)]


SHINE = 0.6  # how strong a ship's shine is by default (0 none .. 1 strongest)


def relight(frames: list[Image.Image], strength: float = SHINE, depth: float = 0.3) -> list[Image.Image]:
    """A ship's headings (frame i turned i/len clockwise) with a shine: a small, bright highlight from
    a light that stays put, so it slides across the hull as the ship turns. Only the pixels the
    highlight falls on change, in their own colour: brighter and more vivid in its hue, near white
    only at the very brightest point. `strength` (0..1) sets how big and bright it is; 0 is none."""
    strength = float(np.clip(strength, 0, 1))
    L, Hv, V = _lights()
    power = 150 - 90 * strength  # a stronger shine spreads a little wider
    out = []
    for a in (np.asarray(f.convert("RGBA")) for f in frames):
        mask = _mask(a)
        res = a.copy()
        if mask.any() and strength > 0:
            d = _layers(mask)
            lum = a[..., :3].mean(axis=2) / 255.0
            # the hull: thick along its middle, plus a little from the drawing's own light and dark
            # panels so raised plates catch the light first
            height = depth * max(a.shape[:2]) / 2 * np.sqrt(d / d.max()) + 0.8 * (lum - lum[mask].mean())
            height = _blur(height * mask, 2) * mask
            gy, gx = np.gradient(height)
            n = np.dstack([-gx, -gy, np.ones_like(gx)])
            n /= np.linalg.norm(n, axis=2, keepdims=True)
            spec = np.clip(n @ Hv, 0, 1) ** power
            c = a[..., :3].astype(np.float32)
            # the pixel's own colour made brighter (a grey stays grey, a red metal shines red), but
            # never more than so much: a near-black outline mustn't flare into a vivid colour
            top = np.maximum(c.max(axis=2, keepdims=True), 1)
            lit = c * np.minimum(255 / top, 1.25 + 0.5 * strength)          # brighter, in its colour
            hot = lit + (255 - lit) * (0.15 + 0.45 * strength)              # the hot spot, toward white
            metal = mask & (top[..., 0] >= 60)                               # dark outlines and gaps don't shine
            for t, col in ((0.3, lit), (0.75, hot)):
                hit = metal & (spec >= t)
                res[hit, :3] = np.round(np.clip(col[hit], 0, 255)).astype(np.uint8)
        out.append(Image.fromarray(res, "RGBA"))
    return out
