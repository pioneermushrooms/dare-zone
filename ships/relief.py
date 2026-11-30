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


def _shade(n: np.ndarray, metal: float) -> np.ndarray:
    """How brightly a surface facing `n` (..., 3) is lit: diffuse, a highlight and a sky band."""
    L, Hv, V = _lights()
    diffuse = np.clip(n @ L, 0, 1)
    spec = np.clip(n @ Hv, 0, 1) ** 24
    refl = 2 * (n @ V)[..., None] * n - V
    sky = np.clip(1 - np.abs(refl[..., 1] + 0.35 + 0.25 * refl[..., 0]) * 2.2, 0, 1) ** 2
    return 0.75 * diffuse + 0.6 * spec + metal * sky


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

    def __init__(self, img: Image.Image, scale: int = 4, depth: float = 0.3, sphere: bool = False):
        src = np.asarray(img.convert("RGBA"))
        h, w = src.shape[:2]
        self.h, self.w, self.s = h, w, scale
        mask = _mask(src)
        s = scale
        if sphere:
            ys, xs = np.nonzero(mask)
            cy, cx = (ys.mean(), xs.mean()) if len(ys) else ((h - 1) / 2, (w - 1) / 2)
            rad = math.sqrt(mask.sum() / math.pi) + 0.5
            yy, xx = np.mgrid[0:h, 0:w]
            height = depth * np.sqrt(np.clip(rad * rad - (yy - cy) ** 2 - (xx - cx) ** 2, 0, None))
        else:
            d = _layers(mask)
            height = depth * max(h, w) / 2 * np.sqrt(d / max(1.0, d.max()))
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
        pts, nrm, ids = [np.stack([px, py, hz], 1), np.stack([px, py, -hz], 1)], [nf, nb], [sid, sid]
        rest, bias = [nf, nf], [np.zeros(len(sid)), np.zeros(len(sid))]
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
        self.pts = np.concatenate(pts).astype(np.float32)
        self.nrm = np.concatenate(nrm).astype(np.float32)
        self.ids = np.concatenate(ids)
        self.rest = np.concatenate(rest).astype(np.float32)
        self.bias = np.concatenate(bias).astype(np.float32)
        self.ramps = ramps(src)

    def render(self, rot: np.ndarray, metal: float = 0.35, gain: float = 0.6) -> Image.Image:
        """The solid turned by `rot` (3x3), lit, as an RGBA picture the drawing's size."""
        s, w, h = self.s, self.w, self.h
        W, H = w * s, h * s
        p, n = self.pts @ rot.T, self.nrm @ rot.T
        level = 1 + gain * (_shade(n, metal) - _shade(self.rest, metal)) + self.bias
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
        for _ in range(0 if np.allclose(rot, np.eye(3), atol=1e-6) else 2):  # unturned stays the source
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
        return Image.fromarray(out, "RGBA")


def rot_axis(axis, angle) -> np.ndarray:
    ax = np.array(axis, np.float64); ax /= np.linalg.norm(ax)
    x, y, z = ax
    c, s, t = math.cos(angle), math.sin(angle), 1 - math.cos(angle)
    return np.array([[t * x * x + c, t * x * y - s * z, t * x * z + s * y],
                     [t * x * y + s * z, t * y * y + c, t * y * z - s * x],
                     [t * x * z - s * y, t * y * z + s * x, t * z * z + c]], np.float32)


def turn(img: Image.Image, frames: int, axis: tuple[float, float, float], depth: float = 0.3,
         metal: float = 0.5, gain: float = 0.6, sphere: bool = False) -> list[Image.Image]:
    """`frames` pictures of `img` making one full turn about `axis` (x right, y down, z out), as a
    solid `depth` of its size thick in the middle and rounded toward its outline (or a ball)."""
    rel = Relief(img, depth=depth, sphere=sphere)
    return [rel.render(rot_axis(axis, 2 * math.pi * f / frames), metal=metal, gain=gain) for f in range(frames)]


def relight(frames: list[Image.Image], gain: float = 0.5, metal: float = 0.3, depth: float = 0.25) -> list[Image.Image]:
    """A ship's headings (frame i turned i/len clockwise) relit as a solid under a light that stays
    put, so the highlight slides across the hull as it turns. Every pixel stays where it is, in its
    own colour or a step of it; heading 0 is unchanged."""
    arrs = [np.asarray(f.convert("RGBA")) for f in frames]
    vis = [a[_mask(a)][:, :3] for a in arrs]
    palette = np.unique(np.concatenate(vis), axis=0) if any(len(v) for v in vis) else None
    out = []
    for i, a in enumerate(arrs):
        mask = _mask(a)
        if not mask.any():
            out.append(Image.fromarray(a.copy(), "RGBA"))
            continue
        d = _layers(mask)
        height = _blur(depth * max(a.shape[:2]) / 2 * np.sqrt(d / d.max()) * mask, 3) * mask
        gy, gx = np.gradient(height)
        n = np.dstack([-gx, -gy, np.ones_like(gx)])
        n /= np.linalg.norm(n, axis=2, keepdims=True)
        # the same surface at heading 0: turned back by this frame's heading
        t = -2 * math.pi * i / len(arrs)
        c, s = math.cos(t), math.sin(t)
        n0 = np.dstack([n[..., 0] * c - n[..., 1] * s, n[..., 0] * s + n[..., 1] * c, n[..., 2]])
        level = 1 + gain * (_shade(n, metal) - _shade(n0, metal))
        res = a.copy()
        r = ramps(a, palette)
        steps = _step(level).reshape(-1)
        flat = mask.reshape(-1)
        res.reshape(-1, 4)[flat, :3] = r[flat, steps[flat]]
        out.append(Image.fromarray(res, "RGBA"))
    return out
