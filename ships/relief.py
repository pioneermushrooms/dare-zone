"""A flat pixel drawing turned in 3D, or relit as a solid, keeping it the same drawing.

The drawing becomes a solid (a ball for round things, a slab rounded at its edges otherwise) with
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


def globe(img: Image.Image, frames: int, gain: float = 0.35, metal: float = 0.2) -> list[Image.Image]:
    """`frames` pictures of `img` turning side to side as a full, round thing (a mine, a bag): each
    row of the drawing is a ring about the upright axis, so the outline stays whole while the
    picture slides round it, the back showing the drawing mirrored. A fixed light shades it round.
    Every pixel is a source pixel in its own colour or a step of it; frame 0 is the source."""
    src = np.asarray(img.convert("RGBA"))
    h, w = src.shape[:2]
    mask = _mask(src)
    ramp = ramps(src)
    out = []
    # each row's ring: its centre and radius across the drawn pixels
    rings = []
    for y in range(h):
        xs = np.nonzero(mask[y])[0]
        rings.append(None if not len(xs) else (xs, (xs[0] + xs[-1]) / 2, (xs[-1] - xs[0]) / 2 + 0.5))

    def normal(y, u):  # the outward surface direction at row y, across-fraction u (-1..1)
        ys = np.nonzero(mask.any(axis=1))[0]
        cy, ry = (ys[0] + ys[-1]) / 2, (ys[-1] - ys[0]) / 2 + 0.5
        v = np.clip((y - cy) / ry, -0.95, 0.95)
        n = np.stack([u * np.sqrt(1 - v * v), np.full_like(u, v), np.sqrt(np.clip(1 - u * u, 0, 1)) * np.sqrt(1 - v * v)], -1)
        return n / np.linalg.norm(n, axis=-1, keepdims=True)

    for f in range(frames):
        turn = 2 * math.pi * f / frames
        res = np.zeros_like(src)
        for y, ring in enumerate(rings):
            if ring is None:
                continue
            xs, cx, r = ring
            u = np.clip((xs - cx) / r, -1, 1)
            lon = np.arcsin(u) + turn                       # where on the ring this screen pixel looks
            sx = np.clip(np.round(cx + r * np.sin(lon)), xs[0], xs[-1]).astype(int)
            sx = np.array([xs[np.abs(xs - v).argmin()] for v in sx])   # land on a drawn pixel of the row
            # light: the screen spot's own facing, against how the source pixel was lit where it was drawn
            level = 1 + gain * (_shade(normal(y, u), metal) - _shade(normal(y, np.clip((sx - cx) / r, -1, 1)), metal))
            level = np.minimum(level, 1.12) - 0.1 * (np.cos(lon) < 0)  # one lit step at most; the back a touch darker
            idx = y * w + sx
            res[y, xs, :3] = ramp[idx, _step(level)]
            res[y, xs, 3] = 255
        out.append(Image.fromarray(res, "RGBA"))
    return out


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
