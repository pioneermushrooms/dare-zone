"""New pictures for the game's other graphics: bullets, bombs, mines, items, explosions...

Every generator starts from the arena's current sheet (the template) and returns a PNG of
exactly the same size and frame layout, so the game reads it where the stock file was:

  recolor  every colour turned to a new hue (shapes, rows and animation kept)
  new      fresh procedural art that follows what each row and frame means to the game
  prompt   one sprite drawn by PixelLab from a description, then turned into every row the
           same way "new" does (EMP crackle, bounce halo, thor orb, coin-like tumble...)

What each row means comes from the game client (oss-client view.rs) and the stock sheets:
see SHEETS and BURSTS below. Each row keeps the template row's colour, so weapon levels and
types still read apart however the shapes change.

Black is see-through in the game, so empty pixels are transparent black and drawn pixels
never use pure black.
"""

import base64
import colorsys
import io
import math
import random
import time
from dataclasses import dataclass

import requests
from PIL import Image, ImageDraw, ImageFilter, ImageOps

import shipgen

MAX_SIDE = 4096


# ---- what each sheet means -------------------------------------------------------------------

@dataclass(frozen=True)
class Row:
    """One row of a sprite sheet: every frame of one thing at one level.

    role   regular | emp | bounce | thor | burst (bullets' burst item, unarmed) | armed (burst
           going off) | ball | phased | trail | item | enemy | own
    level  weapon level 1..4, 0 when the row isn't a level
    anim   spin (turns in the picture's plane) | tilt (tumbles like a coin on an axis nearly
           upright, so it narrows and darkens mid-turn) | pulse (breathes) | flicker (EMP
           crackle, new sparks every frame) | fade (powerball trail: dissolves over time)
    """
    role: str
    level: int = 0
    anim: str = "spin"


def _levels(role: str, anim: str, n: int) -> tuple[Row, ...]:
    return tuple(Row(role, k + 1, anim) for k in range(n))


@dataclass(frozen=True)
class Sheet:
    cell: tuple[int, int]
    frames: int  # frames per row
    rows: tuple[Row, ...]
    body: str  # the procedural shape family ("" when New look has none: prompt and recolour only)
    continuous: bool = False  # one animation through every frame, left to right, top to bottom
    keep_colour: bool = False  # one thing in every row: a drawing keeps its own colours
    full: bool = False  # the picture fills its cell edge to edge (bricks)


# Row order as the client reads it (view.rs): bullets lvl*4 (+20 bouncing, 16 burst, last row
# armed burst); bombs lvl*10 (+40 EMP, +80 bouncing, 120 thor); mines lvl*10 (+40 EMP);
# shrapnel lvl*10 (+30 bouncing); powerball normal, phased, trail; flag enemy then yours.
SHEETS: dict[str, Sheet] = {
    "bullets": Sheet((5, 5), 4, _levels("regular", "pulse", 4) + (Row("burst", 0, "pulse"),)
                     + _levels("bounce", "pulse", 4) + (Row("armed", 0, "pulse"),), "bullet"),
    "bombs": Sheet((16, 16), 10, _levels("regular", "spin", 4) + _levels("emp", "flicker", 4)
                   + _levels("bounce", "spin", 4) + (Row("thor", 0, "spin"),), "bomb"),
    "mines": Sheet((16, 16), 10, _levels("regular", "tilt", 4) + _levels("emp", "flicker", 4), "mine"),
    "shrapnel": Sheet((8, 8), 10, _levels("regular", "spin", 3) + _levels("bounce", "spin", 3), "shrapnel"),
    "prizes": Sheet((16, 16), 10, (Row("item", 0, "tilt"),), "prize"),
    "powerb": Sheet((16, 16), 10, (Row("ball"), Row("phased"), Row("trail", 0, "fade")), "ball"),
    "flag": Sheet((16, 16), 10, (Row("enemy", 0, "tilt"), Row("own", 0, "tilt")), "flag"),
    "shield": Sheet((16, 16), 10, (Row("item", 0, "tilt"),), "shield"),
    "super": Sheet((16, 16), 10, (Row("item"),), "super"),
    "warppnt": Sheet((16, 16), 10, (Row("item"),), "warppnt"),
    # Map objects (view.rs draws over1..over5 as asteroids, a space station and a wormhole, each
    # one animation through all of its frames), the goal (yours and the enemy's halves) and
    # bricks (the enemy's half, then your team's).
    "over1": Sheet((16, 16), 15, (Row("item"),) * 2, "", continuous=True, keep_colour=True),
    "over2": Sheet((32, 32), 10, (Row("item"),) * 3, "", continuous=True, keep_colour=True),
    "over3": Sheet((16, 16), 15, (Row("item"),) * 2, "", continuous=True, keep_colour=True),
    "over4": Sheet((96, 96), 5, (Row("item"),) * 2, "", continuous=True, keep_colour=True),
    "over5": Sheet((80, 80), 4, (Row("item"),) * 6, "", continuous=True, keep_colour=True),
    "goal": Sheet((16, 16), 9, (Row("enemy", 0, "glow"), Row("own", 0, "glow")), ""),
    "wall": Sheet((16, 16), 10, (Row("enemy", 0, "glow"), Row("own", 0, "glow")), "", full=True),
}


@dataclass(frozen=True)
class Burst:
    """A timed animation played once: frames left to right, top to bottom.

    style   spark (bullet hit) | explosion | emp (electric ring) | warp (swirl) | grow (repel:
            a ring that only grows) | rocket (flash, glowing ball, smoke ring; grows) | puff
    per_row each row is its own animation (exhaust: row 1 thrusters, row 2 afterburners)
    """
    side: int
    style: str
    per_row: bool = False


BURST_SHEETS: dict[str, Burst] = {
    "explode0": Burst(16, "spark"),
    "explode1": Burst(48, "explosion"),
    "explode2": Burst(80, "explosion"),
    "empburst": Burst(80, "emp"),
    "warp": Burst(48, "warp"),
    "repel": Burst(96, "grow"),
    "rocket": Burst(24, "rocket"),
    "exhaust": Burst(16, "puff", per_row=True),
}

# kind -> (cell width, cell height, frames per row); kind -> square cell side
SPRITES = {k: (s.cell[0], s.cell[1], s.frames) for k, s in SHEETS.items()}
BURSTS = {k: b.side for k, b in BURST_SHEETS.items()}

TILT_DEGREES = 16  # the tumbling axis leans this far from upright


LOOKS = ("clean", "game", "reference")


@dataclass(frozen=True)
class Look:
    """How a drawing becomes the sheet (Armory: "How the prompt is used"), and which rows it goes on.

    mode     clean      the drawing is the design: drawn as described (no bomb brief), kept whole
                        in every row; row decorations only when asked for, and light
             game       the game's look: drawn as the sheet's thing, every row restyled as the
                        stock rows are (EMP crackle, bounce halo, thor orb, row colours)
             reference  as clean, the picture drawn over one of the pilot's own pictures
    halo     the bouncing rows' ring (game: the stock dark halo; clean: a thin light ring)
    crackle  the EMP rows' electric arcs (game: the stock crackle; clean: a few faint arcs)
    tints    levels told apart by colour (game: every row its stock colour; clean: the first level
             of each kind as drawn, the next levels turned round the colour wheel as the stock ones are)
    rows     the sheet rows drawn (None: every row); the others are kept from the template
    """
    mode: str = "game"
    halo: bool = True
    crackle: bool = True
    tints: bool = True
    rows: frozenset[int] | None = None

    @property
    def clean(self) -> bool:
        return self.mode != "game"

    @staticmethod
    def of(mode: str | None = None, *, halo=None, crackle=None, tints=None, rows=None) -> "Look":
        """A look from a request's fields: anything not given takes the mode's default (Start clean:
        no halo, no crackle, level colours on)."""
        mode = mode if mode in LOOKS else "game"
        clean = mode != "game"
        pick = lambda v, d: v if isinstance(v, bool) else d  # noqa: E731
        if rows is not None:
            rows = frozenset(int(r) for r in rows)
        return Look(mode, pick(halo, not clean), pick(crackle, not clean), pick(tints, True), rows)


GAME_LOOK = Look()


def row_spec(kind: str, row: int) -> Row:
    rows = SHEETS[kind].rows
    return rows[row] if row < len(rows) else Row("regular", 0, rows[-1].anim)


class GraphicError(ValueError):
    """A message for the arena owner."""


def load_template(data: bytes) -> Image.Image:
    try:
        with Image.open(io.BytesIO(data)) as im:
            im.load()
            img = im.convert("RGBA")
    except Exception as exc:
        raise GraphicError("The current picture can't be read.") from exc
    if not (0 < img.width <= MAX_SIDE and 0 < img.height <= MAX_SIDE):
        raise GraphicError("The current picture is too large.")
    px = img.load()
    for y in range(img.height):
        for x in range(img.width):
            r, g, b, a = px[x, y]
            if a == 0 or (r, g, b) == (0, 0, 0):
                px[x, y] = (0, 0, 0, 0)
    return img


def encode(img: Image.Image) -> bytes:
    px = img.load()
    for y in range(img.height):
        for x in range(img.width):
            r, g, b, a = px[x, y]
            if a < 40:
                px[x, y] = (0, 0, 0, 0)
            else:
                # premultiply against the black the game sees through, never pure black (a drawn
                # pixel's own zero channels are kept, so a sheet sent back again comes back the same)
                k = a / 255
                rgb = (round(r * k), round(g * k), round(b * k))
                px[x, y] = (*(rgb if any(rgb) else (1, 1, 1)), 255)
    out = io.BytesIO()
    img.save(out, "PNG", optimize=True)
    return out.getvalue()


def _hue_of(img: Image.Image, box) -> float | None:
    """The saturation-weighted mean hue of a region, or None when it is grey or empty."""
    sx = sy = wsum = 0.0
    for r, g, b, a in img.crop(box).getdata():
        if not a:
            continue
        h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
        w = s * v
        sx += math.cos(h * 2 * math.pi) * w
        sy += math.sin(h * 2 * math.pi) * w
        wsum += w
    if wsum < 0.5:
        return None
    return (math.atan2(sy, sx) / (2 * math.pi)) % 1.0


def _rgb(h: float, s: float, v: float, a: int = 255) -> tuple[int, int, int, int]:
    r, g, b = colorsys.hsv_to_rgb(h % 1.0, max(0, min(1, s)), max(0, min(1, v)))
    return (round(r * 255), round(g * 255), round(b * 255), a)


def recolor(template: Image.Image, rng: random.Random) -> Image.Image:
    """Every colour turned by the same amount, so rows stay as far apart as they were."""
    shift = rng.uniform(0.15, 0.85)
    sat = rng.uniform(0.85, 1.3)
    out = template.copy()
    px = out.load()
    for y in range(out.height):
        for x in range(out.width):
            r, g, b, a = px[x, y]
            if not a:
                continue
            h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
            px[x, y] = _rgb(h + shift, s * sat, v, a)
    return out


# ---- image helpers ---------------------------------------------------------------------------

def _blank(S: int) -> Image.Image:
    return Image.new("RGBA", (S, S), (0, 0, 0, 0))


def _scaled(img: Image.Image, k: float) -> Image.Image:
    """`img` shrunk (or grown) by k about its centre, on a canvas of the same size."""
    S = img.width
    n = max(1, round(S * k))
    out = _blank(S)
    small = img.resize((n, n), Image.LANCZOS)
    if n > S:
        small = small.crop(((n - S) // 2, (n - S) // 2, (n - S) // 2 + S, (n - S) // 2 + S))
        n = S
    out.alpha_composite(small, ((S - n) // 2, (S - n) // 2))
    return out


def _shade(img: Image.Image, k: float, alpha: float = 1.0) -> Image.Image:
    r, g, b, a = img.split()
    r, g, b = (ch.point(lambda v: min(255, round(v * k))) for ch in (r, g, b))
    if alpha != 1.0:
        a = a.point(lambda v: round(v * alpha))
    return Image.merge("RGBA", (r, g, b, a))


def _tint(img: Image.Image, hue: float, base_hue: float | None) -> Image.Image:
    """`img` turned to `hue`: shifted when it has a colour, coloured in when it is grey."""
    out = img.copy()
    px = out.load()
    for y in range(out.height):
        for x in range(out.width):
            r, g, b, a = px[x, y]
            if not a:
                continue
            h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
            if base_hue is None:
                px[x, y] = _rgb(hue, max(s, 0.55), v, a)
            else:
                px[x, y] = _rgb(h + hue - base_hue, s, v, a)
    return out


def _dissolve(img: Image.Image, amount: float, seed: int) -> Image.Image:
    """Drops `amount` (0..1) of the drawing in small blocks at random, as embers burning out."""
    r = random.Random(seed)
    block = max(2, img.width // 24)
    n = -(-img.width // block)
    mask = Image.new("L", (n, n), 0)
    mask.putdata([0 if r.random() < amount else 255 for _ in range(n * n)])
    mask = mask.resize((n * block, n * block), Image.NEAREST).crop((0, 0, img.width, img.height))
    out = img.copy()
    out.putalpha(Image.composite(img.getchannel("A"), Image.new("L", img.size, 0), mask))
    return out


LUMA = (0.3, 0.59, 0.11)


def _cooling_ramp(img: Image.Image):
    """The picture's own colours by brightness (a 256 x 3 array of colour per unit of luminance),
    and its main hue (None when grey):
    what a pixel looks like as it cools to a darker brightness. Fire runs white, yellow, orange,
    red, dark red, as the stock explosions do; blue plasma runs white, cyan, blue."""
    import numpy as np

    hue = _hue_of(img, (0, 0, img.width, img.height))
    # the body only: a drawing's dark outline isn't what its embers look like
    body = img.getchannel("A").point(lambda a: 255 if a else 0).filter(ImageFilter.MinFilter(max(3, img.width // 40) | 1))
    a = np.asarray(img.convert("RGBA"), dtype=np.float32)
    on = np.asarray(body) > 0
    if on.sum() < 16:
        on = a[..., 3] > 0
    rgb = a[..., :3][on]
    v = rgb @ LUMA if len(rgb) else np.zeros(0)
    keep = v > 8
    rgb, v = rgb[keep], v[keep]
    if not len(rgb):
        return np.ones((256, 3), np.float32), hue
    chroma = rgb / v[:, None]  # the colour, its brightness taken out (white and yellow stay apart)
    bins = np.clip((v / 8).astype(int), 0, 31)
    sums = np.zeros((32, 3), np.float32)
    counts = np.zeros(32, np.float32)
    np.add.at(sums, bins, chroma)
    np.add.at(counts, bins, 1)
    have = counts > 0
    idx = np.arange(32)
    table = np.stack([np.interp(idx, idx[have], sums[have, c] / counts[have]) for c in range(3)], 1)
    # smooth it so neighbouring brightnesses don't band
    k = np.array([1, 2, 3, 2, 1], np.float32) / 9
    table = np.stack([np.convolve(np.pad(table[:, c], 2, mode="edge"), k, "valid") for c in range(3)], 1)
    ramp = np.stack([np.interp(np.arange(256) / 8, idx, table[:, c]) for c in range(3)], 1)
    return ramp, hue


def _noise(size: int, cells: int, seed: int):
    """A smooth random field over a size x size picture, 0..1, about `cells` blobs across."""
    import numpy as np

    n = max(3, cells)
    r = random.Random(seed)
    field = Image.new("L", (n, n))
    field.putdata([r.randrange(256) for _ in range(n * n)])
    field = np.asarray(field.resize((size, size), Image.BICUBIC).filter(ImageFilter.GaussianBlur(size / (4 * n))),
                       dtype=np.float32)
    return (field - field.min()) / max(1e-6, float(field.max() - field.min()))


# 2x2 ordered dither, as the stock sheets thin out: a checkerboard first, then single pixels
DITHER = ((0.2, 0.6), (0.8, 0.4))


def _burn_out(img: Image.Image, heat: float, thin: float, seed: int, ramp=None, *,
              deepen: float = 1.0, grain: int = 10, pixel: int = 4, radial: bool = False) -> Image.Image:
    """`img` cooled and burnt out the way the stock explosions fade (black is see-through in the
    game, so fading is darkening, not transparency):

    heat  1 as drawn .. toward 0: pixels darken and take the colour the picture has at that
          darker brightness (its cooling ramp), so a fireball goes yellow, orange, red, dark
          red, as the stock ones do. Each pixel keeps its own shade against its neighbours, and
          the puffs cool at different rates (some still orange beside dark red ones), so the
          cloud keeps its detail. `deepen` 1: embers deepen in colour as they cool (fire);
          below 0 they grey out instead (smoke, as the stock rocket's does).
    thin  0 whole .. 1 gone: the cloud breaks up from its dimmest parts in patches about
          1/`grain` of the picture across, their edges dithered on the game's pixel grid
          (`pixel` drawn pixels to one game pixel) as the stock sheets are; `radial`: in short
          streaks pointing out from the middle instead (the EMP's sparks). The patches come
          from `seed` alone, so they grow steadily frame to frame rather than jumping about."""
    import numpy as np

    if heat >= 1 and thin <= 0:
        return img
    S = img.width
    a = np.asarray(img.convert("RGBA"), dtype=np.float32)
    rgb, alpha = a[..., :3], a[..., 3]
    v = rgb @ LUMA
    if ramp is None:
        ramp = _cooling_ramp(img)
    ramp, main_hue = ramp
    rel = v / max(1.0, float(v.max()))
    heat = min(1.0, max(0.0, heat))
    if heat < 1:
        # the puffs cool at their own rates, and the dim parts faster than the bright ones,
        # so the cloud gains contrast as it goes
        # which parts stay hot longest: the drawing's own bright masses, stirred with noise, in
        # steps, so they read as puffs with edges rather than an airbrush
        mass = Image.fromarray((rel * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(S / 28))
        mass = np.asarray(mass, dtype=np.float32) / 255
        mass = (mass - mass.min()) / max(1e-6, float(mass.max() - mass.min()))
        puff = np.floor((0.55 * mass + 0.45 * _noise(S, 7, seed + 1)) * 4.999) / 4
        local = np.clip(heat ** (0.8 + 0.9 * (1 - puff) + 0.6 * (1 - rel)), 0, 1)
    else:
        local = np.ones_like(v)
    nv = np.clip(v * local, 0, 255)
    # each pixel's own colour moved as far along the ramp as its brightness drops
    own = rgb / np.maximum(v, 1)[..., None]
    shift = ramp[nv.astype(int)] / np.maximum(ramp[np.clip(v, 0, 255).astype(int)], 1e-3)
    chroma = own * shift
    cool = (1 - local)[..., None]
    top = chroma.max(2, keepdims=True)
    if deepen > 0 and main_hue is not None:
        # embers glow in a deep, full version of the effect's own colour: fire reddens, green
        # plasma goes deep green, blue goes deep blue
        warm = main_hue < 0.2 or main_hue > 0.95
        ember = np.array(_rgb(max(0.0, main_hue - 0.07) if main_hue < 0.2 else main_hue, 1.0, 1.0)[:3], np.float32)
        ember = ember / max(1.0, float(ember @ LUMA))
        w = np.clip(1.15 * deepen * cool ** (1.0 if warm else 1.3), 0, 1) * (1 - 0.4 * rel[..., None])
        chroma = chroma * (1 - w) + ember * w
    elif deepen < 0:
        chroma = top - (top - chroma) * np.maximum(0.0, 1 + deepen * cool)
    out = np.minimum(chroma * nv[..., None], 255)
    if thin > 0:
        if radial:  # short streaks pointing out from the middle, as the stock EMP's sparks are
            yy, xx = np.mgrid[0:S, 0:S].astype(np.float64) / S - 0.5
            field = _value_noise((np.arctan2(yy, xx) + math.pi) * 24, np.hypot(xx, yy) * grain, 0.5, seed)
        else:
            field = _noise(S, S * grain // 100, seed)
        score = 0.65 * field + 0.35 * rel
        keep = np.clip((score - thin) / 0.12, 0, 1)
        # on the game's pixel grid: each game pixel kept, dropped or dithered as a whole
        n = S // pixel
        grid = keep[:n * pixel, :n * pixel].reshape(n, pixel, n, pixel).mean((1, 3))
        yy, xx = np.mgrid[0:n, 0:n]
        grid = (grid > np.array(DITHER)[yy % 2, xx % 2]).astype(np.float32)
        full = np.zeros_like(keep)
        full[:n * pixel, :n * pixel] = np.repeat(np.repeat(grid, pixel, 0), pixel, 1)
        alpha = alpha * full
    res = np.dstack([out, alpha]).clip(0, 255).astype(np.uint8)
    return Image.fromarray(res, "RGBA")


def _bolt(d: ImageDraw.ImageDraw, c: float, r0: float, r1: float, a: float, rng: random.Random, fill, width: int):
    """A jagged lightning stroke from radius r0 to r1 along angle a."""
    pts = []
    for i in range(6):
        r = r0 + (r1 - r0) * i / 5
        aa = a + (rng.uniform(-0.45, 0.45) if 0 < i < 5 else 0)
        pts.append((c + math.cos(aa) * r, c + math.sin(aa) * r))
    d.line(pts, fill=fill, width=width, joint="curve")


# ---- procedural bodies: the plain look of each sheet's thing, unanimated ---------------------

def _body(family: str, style: str, S: int, hue: float) -> Image.Image:
    img = _blank(S)
    d = ImageDraw.Draw(img)
    c = S / 2

    def disc(r, fill):
        d.ellipse((c - r, c - r, c + r, c + r), fill=fill)

    def glow_orb(R):
        for i in range(8, 0, -1):
            disc(R * i / 8, _rgb(hue, 0.25 + 0.09 * i, 0.55 + 0.05 * (8 - i)))

    if family == "bullet":
        glow_orb(S * 0.3)
        w = max(2, S // 8)
        w = max(2, S // 5)
        d.line((c, S * 0.08, c, S * 0.92), fill=_rgb(hue, 0.5, 1.0), width=w)
        d.line((S * 0.08, c, S * 0.92, c), fill=_rgb(hue, 0.5, 1.0), width=w)
        disc(S * 0.12, _rgb(hue, 0.1, 1.0))
    elif family in ("bomb", "shrapnel", "mine"):
        if style == "orb":
            glow_orb(S * 0.38)
            for k in range(3):  # sparks around it, so a spin shows
                a = k * 2 * math.pi / 3
                x, y = c + math.cos(a) * S * 0.38, c + math.sin(a) * S * 0.38
                d.ellipse((x - S * 0.06, y - S * 0.06, x + S * 0.06, y + S * 0.06), fill=_rgb(hue + 0.05, 0.4, 1.0))
        elif style == "crystal":
            R = S * 0.44
            pts = [(c + math.cos(k * math.pi / 2) * R * (1 if k % 2 == 0 else 0.5),
                    c + math.sin(k * math.pi / 2) * R * (1 if k % 2 == 0 else 0.5)) for k in range(4)]
            d.polygon(pts, fill=_rgb(hue, 0.8, 0.75), outline=_rgb(hue, 0.35, 1.0))
            disc(S * 0.1, _rgb(hue, 0.2, 1.0))
        elif style == "star":
            n = 3 if family == "shrapnel" else 5
            pts = []
            for k in range(n * 2):
                a = k * math.pi / n - math.pi / 2
                rr = S * 0.46 if k % 2 == 0 else S * 0.17
                pts.append((c + math.cos(a) * rr, c + math.sin(a) * rr))
            d.polygon(pts, fill=_rgb(hue, 0.75, 0.9), outline=_rgb(hue, 0.3, 1.0))
            disc(S * 0.1, _rgb(hue, 0.15, 1.0))
        else:  # ring: a rim with a hub, the mine's stock look
            R, w = S * 0.38, max(2, int(S * 0.11))
            d.rounded_rectangle((c - R, c - R, c + R, c + R), radius=R * 0.45, outline=_rgb(hue, 0.75, 1.0), width=w)
            disc(S * 0.12, _rgb(hue + 0.06, 0.45, 0.85))
            d.line((c, c, c + R * 0.8, c), fill=_rgb(hue, 0.3, 1.0), width=max(1, w // 2))
    elif family == "prize":  # a box with a lit face and a mark
        h = S * 0.38
        d.rectangle((c - h, c - h, c + h, c + h), fill=_rgb(hue, 0.75, 0.55), outline=_rgb(hue, 0.4, 1.0), width=max(2, S // 16))
        d.rectangle((c - h * 0.45, c - h * 0.45, c + h * 0.45, c + h * 0.45), fill=_rgb(hue, 0.3, 1.0))
        d.line((c - h * 0.6, c - h * 0.6, c - h * 0.1, c - h * 0.6), fill=_rgb(hue, 0.1, 1.0), width=max(2, S // 20))
    elif family == "ball":
        glow_orb(S * 0.42)
        disc(S * 0.13, _rgb(hue, 0.1, 1.0))
        x = c + S * 0.18
        d.ellipse((x - S * 0.07, c - S * 0.2, x + S * 0.07, c - S * 0.06), fill=_rgb(hue, 0.15, 1.0))
    elif family == "flag":  # a pennant on a pole
        pole = max(2, S // 14)
        d.rectangle((c - S * 0.28, S * 0.1, c - S * 0.28 + pole, S * 0.9), fill=_rgb(hue, 0.15, 0.8))
        d.polygon([(c - S * 0.26, S * 0.12), (c + S * 0.38, S * 0.3), (c - S * 0.26, S * 0.52)],
                  fill=_rgb(hue, 0.8, 0.95), outline=_rgb(hue, 0.35, 1.0))
    elif family == "shield":  # a globe with meridians
        R = S * 0.42
        disc(R, _rgb(hue, 0.7, 0.45))
        w = max(1, S // 24)
        for k in (0.35, 0.75):
            d.ellipse((c - R * k, c - R, c + R * k, c + R), outline=_rgb(hue, 0.5, 1.0), width=w)
        d.line((c - R, c, c + R, c), fill=_rgb(hue, 0.5, 1.0), width=w)
        d.ellipse((c - R, c - R, c + R, c + R), outline=_rgb(hue, 0.35, 1.0), width=w * 2)
    elif family == "super":  # an open ring with a hot spot: spinning shows clearly
        R, w = S * 0.4, max(2, int(S * 0.12))
        d.arc((c - R, c - R, c + R, c + R), 20, 300, fill=_rgb(hue, 0.85, 1.0), width=w)
        d.arc((c - R * 0.6, c - R * 0.6, c + R * 0.6, c + R * 0.6), 200, 120, fill=_rgb(hue + 0.15, 0.7, 1.0), width=w // 2 + 1)
        disc(S * 0.08, _rgb(hue, 0.1, 1.0))
    elif family == "warppnt":
        R, w = S * 0.42, max(2, S // 16)
        d.ellipse((c - R, c - R, c + R, c + R), outline=_rgb(hue, 0.35, 0.85), width=w)
        for k in range(4):
            a = k * math.pi / 2
            d.line((c + math.cos(a) * R * 0.55, c + math.sin(a) * R * 0.55, c + math.cos(a) * R, c + math.sin(a) * R),
                   fill=_rgb(hue, 0.25, 1.0), width=w)
        disc(S * 0.15, _rgb(hue, 0.85, 0.9))
    return img


STYLES = {"bomb": ["orb", "crystal", "star"], "mine": ["ring", "crystal", "orb"], "shrapnel": ["star", "crystal"]}


# ---- what a row's role does to the body ------------------------------------------------------

def _faint_arcs(S: int, hue: float, level: int, frame: int, seed: int) -> Image.Image:
    """Start clean's EMP crackle: a few thin, half see-through arcs at the drawing's edge, new every
    frame, so a designed EMP look still shows through them."""
    out = _blank(S)
    d = ImageDraw.Draw(out)
    c = S / 2
    rng = random.Random(seed * 131 + level * 17 + frame)
    w = max(1, S // 22)
    for _ in range(2 + level // 2):
        _bolt(d, c, S * rng.uniform(0.3, 0.36), S * rng.uniform(0.44, 0.49), rng.uniform(0, 2 * math.pi), rng,
              _rgb(hue, 0.2, 1.0, 210), w)
    return out


def _clean_role(body: Image.Image, row: Row, hue: float, frame: int, frames: int, seed: int, look: Look) -> Image.Image:
    """Start clean: the drawing as this row's thing, kept whole. Its size grows a touch with the
    level; the bounce ring and the EMP crackle only when the look asks for them, and light."""
    S = body.width
    c = S / 2
    level = max(1, row.level)
    size = 0.84 + 0.055 * (level - 1)
    if row.role == "emp":
        out = _scaled(body, size)
        if look.crackle:
            out.alpha_composite(_faint_arcs(S, hue, level, frame, seed))
        return out
    if row.role == "bounce":
        out = _blank(S)
        if look.halo:  # a thin light ring, nothing filled in: the drawing stays as it is
            R = S * 0.47
            ImageDraw.Draw(out).ellipse((c - R, c - R, c + R, c + R), outline=_rgb(hue, 0.3, 1.0, 200), width=max(1, S // 16))
            out.alpha_composite(_scaled(body, size * 0.88))
        else:
            out.alpha_composite(_scaled(body, size))
        return out
    if row.role == "thor":  # the drawing itself, not the stock orb
        return body
    if row.role in ("burst", "armed", "phased"):
        return _role(body, row, hue, None, frame, frames, seed)
    return _scaled(body, size) if row.level else body


def _role(body: Image.Image, row: Row, hue: float, accent: float | None, frame: int, frames: int, seed: int,
          look: Look = GAME_LOOK, drawing: bool = False) -> Image.Image:
    """The body as this row's thing: level size, EMP crackle, bounce halo, thor orb, burst...

    `drawing`: the body is a prompt's or an upload's drawing, so Thor keeps it (with the circling
    spark) rather than becoming the stock orb."""
    if look.clean:
        return _clean_role(body, row, hue, frame, frames, seed, look)
    if row.role == "thor" and drawing:  # the drawing, a spark circling it as the stock thor's does
        S = body.width
        out = _scaled(body, 0.9)
        a = 2 * math.pi * frame / max(1, frames)
        x, y = S / 2 + math.cos(a) * S * 0.38, S / 2 + math.sin(a) * S * 0.38
        r = S * 0.07
        ImageDraw.Draw(out).ellipse((x - r, y - r, x + r, y + r), fill=_rgb(hue + 0.08, 0.3, 1.0))
        return out
    S = body.width
    c = S / 2
    level = max(1, row.level)
    size = 0.84 + 0.055 * (level - 1)  # higher levels a touch bigger; colour carries the rest
    if row.role in ("regular", "item", "ball", "enemy", "own"):
        return _scaled(body, size) if row.level else body
    if row.role == "emp" and not look.crackle:
        return _shade(_scaled(body, size * 0.8), 0.9)
    if row.role == "bounce" and not look.halo:
        return _scaled(body, size)
    if row.role == "emp":  # a smaller, dimmer core inside crackling arcs that change every frame
        out = _shade(_scaled(body, size * 0.62), 0.8)
        d = ImageDraw.Draw(out)
        rng = random.Random(seed * 131 + level * 17 + frame)
        w = max(1, S // 22)
        for _ in range(5 + level):
            _bolt(d, c, S * 0.12, S * rng.uniform(0.36, 0.48), rng.uniform(0, 2 * math.pi), rng, _rgb(hue, 0.3, 1.0), w)
        for _ in range(6):
            a, r = rng.uniform(0, 2 * math.pi), S * rng.uniform(0.3, 0.47)
            x, y = c + math.cos(a) * r, c + math.sin(a) * r
            d.ellipse((x - w, y - w, x + w, y + w), fill=_rgb(hue, 0.55, 1.0))
        return out
    if row.role == "bounce":  # a dark halo with a bright rim around the shot, in the row's
        out = _blank(S)       # second colour when it has one (stock shrapnel: green)
        d = ImageDraw.Draw(out)
        R = S * 0.47
        rim = hue if accent is None else accent
        d.ellipse((c - R, c - R, c + R, c + R), fill=_rgb(rim, 0.6, 0.28), outline=_rgb(rim, 0.3, 1.0), width=max(1, S // 20))
        out.alpha_composite(_scaled(body, size * 0.8))
        return out
    if row.role == "thor":  # its own item: a heavy orb with a spark circling it
        out = _blank(S)
        d = ImageDraw.Draw(out)
        R = S * 0.36
        for i in range(8, 0, -1):
            r = R * i / 8
            d.ellipse((c - r, c - r, c + r, c + r), fill=_rgb(hue, 0.2 + 0.08 * i, 0.5 + 0.06 * (8 - i)))
        a = 2 * math.pi * frame / max(1, frames)
        x, y = c + math.cos(a) * S * 0.36, c + math.sin(a) * S * 0.36
        r = S * 0.08
        d.ellipse((x - r, y - r, x + r, y + r), fill=_rgb(hue + 0.08, 0.3, 1.0))
        return out
    if row.role == "burst":  # the burst item before it goes off: small and dim
        return _shade(_scaled(body, 0.62), 0.65)
    if row.role == "armed":  # going off: a colour cycle, as the stock sheet does
        return _tint(_scaled(body, 1.0), hue + frame / max(1, frames), hue)
    if row.role == "phased":  # a ghost of the ball: dim, with every other line faded
        out = _shade(body, 0.6, 0.85)
        a = out.getchannel("A")
        ap = a.load()
        band = max(1, S // 16)
        for y in range(S):
            if (y // band) % 2:
                for x in range(S):
                    ap[x, y] = ap[x, y] // 3
        out.putalpha(a)
        return out
    return body  # trail: handled by its "fade" animation


# ---- animation within a row -------------------------------------------------------------------

def _tilt(img: Image.Image, t: float) -> Image.Image:
    """A coin-like tumble: about an axis leaning TILT_DEGREES from upright, seen slightly from
    above, so the picture narrows to an edge and darkens mid-turn, then shows its mirrored back."""
    S = img.width
    k = math.cos(t * 2 * math.pi)
    face = ImageOps.mirror(img) if k < 0 else img
    face = face.rotate(TILT_DEGREES, resample=Image.BICUBIC)
    w = max(2, round(S * max(0.12, abs(k))))
    h = round(S * 0.92)
    face = _shade(face.resize((w, h), Image.LANCZOS), (0.55 + 0.45 * abs(k)) * (1.0 if k >= 0 else 0.8))
    out = _blank(S)
    out.alpha_composite(face, ((S - w) // 2, (S - h) // 2))
    return out.rotate(-TILT_DEGREES, resample=Image.BICUBIC)


def _animate(img: Image.Image, anim: str, t: float, frame: int, seed: int) -> Image.Image:
    if anim == "spin":
        return img.rotate(-t * 360, resample=Image.BICUBIC)
    if anim == "tilt":
        return _tilt(img, t)
    if anim == "pulse":
        k = 0.88 + 0.12 * math.sin(t * 2 * math.pi)
        return _shade(_scaled(img, k), 0.85 + 0.15 * math.sin(t * 2 * math.pi))
    if anim == "glow":  # brightens and dims in place (tiles that must keep their edges)
        return _shade(img, 0.8 + 0.2 * math.sin(t * 2 * math.pi))
    if anim == "flicker":
        return img.rotate(-(frame % 2) * 12, resample=Image.BICUBIC)
    if anim == "fade":  # trail: shrinks, dims and breaks up over its frames
        img = _shade(_scaled(img, 1.0 - 0.6 * t), 1.0 - 0.45 * t, 1.0 - 0.5 * t)
        return _dissolve(img, min(0.92, 0.15 + 0.85 * t), seed + frame)
    return img


def _fit(sprite: Image.Image, w: int, h: int) -> Image.Image:
    if sprite.size == (w, h):
        return sprite
    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    s = sprite.resize((min(w, h), min(w, h)), Image.LANCZOS)
    out.alpha_composite(s, ((w - s.width) // 2, (h - s.height) // 2))
    return out


HUE_BINS = 24


def _hue_bins(img: Image.Image, box) -> list[float]:
    """How much of each hue a region shows, bright saturated pixels counting most."""
    bins = [0.0] * HUE_BINS
    for r, g, b, a in img.crop(box).getdata():
        if not a:
            continue
        h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
        bins[int(h * HUE_BINS) % HUE_BINS] += s * v ** 3
    return bins


def _peak_hue(bins: list[float], skip: float | None = None) -> tuple[float | None, float]:
    """The strongest hue (smoothed over its neighbours) and its weight, away from `skip`."""
    best, weight = None, 0.0
    for i, w in enumerate(bins):
        if skip is not None and _hue_gap((i + 0.5) / HUE_BINS, skip) < 0.12:
            continue
        if w > weight:
            best, weight = i, w
    if best is None or weight <= 0:
        return None, 0.0
    sx = sy = 0.0
    for j in (best - 1, best, best + 1):
        w, h = bins[j % HUE_BINS], (j % HUE_BINS + 0.5) / HUE_BINS
        sx += math.cos(h * 2 * math.pi) * w
        sy += math.sin(h * 2 * math.pi) * w
    return (math.atan2(sy, sx) / (2 * math.pi)) % 1.0, weight


def _hue_gap(a: float, b: float) -> float:
    d = abs(a - b) % 1.0
    return min(d, 1 - d)


def _row_colours(template: Image.Image, cw: int, ch: int, rng: random.Random) -> list[tuple[float, float | None] | None]:
    """Each row's (colour, second colour or None), None for an empty row; grey rows get a random
    colour. Hues every row shares (a mine's brown hub) are set aside first, so the colour that
    tells one level or type from another is the one kept."""
    rows = []
    for row in range(template.height // ch):
        box = (0, row * ch, template.width, row * ch + ch)
        rows.append(None if template.crop(box).getchannel("A").getbbox() is None else _hue_bins(template, box))
    live = [b for b in rows if b is not None]
    shared = [min(b[i] for b in live) for i in range(HUE_BINS)] if len(live) > 2 else [0.0] * HUE_BINS
    out = []
    for bins in rows:
        if bins is None:
            out.append(None)
            continue
        own = [max(0.0, w - s) for w, s in zip(bins, shared)]
        hue, weight = _peak_hue(own)
        if hue is None or weight < 0.2 * max(bins):
            hue, weight = _peak_hue(bins)
        if hue is None or weight < 0.05:
            out.append((rng.random(), None))
            continue
        accent, aw = _peak_hue(own, skip=hue)
        out.append((hue, accent if accent is not None and aw >= 0.25 * weight else None))
    return out


LEVEL_TURN = 0.4  # how far a drawing's levels turn round the colour wheel, against the stock rows' own turn
LEVEL_LIGHT = 0.08  # and how much brighter each level up is


def _clean_colour(drawn: Image.Image, base_hue: float | None, hue: float, origin: float | None, step: int = 0,
                  k: float = 0.4) -> Image.Image:
    """A drawing's level colours: its own palette kept and varied, never replaced. The first row drawn
    stays as drawn; the others turn round the colour wheel a part (LEVEL_TURN) of the way this row's
    stock colour is from the first's, so a green drawing's levels stay greens and teals rather than
    going red, gold and blue, and each level up (`step`) is a touch brighter. A grey drawing (a white
    cat) can't turn, so it takes a light wash (`k`) of the row's colour instead."""
    if origin is None or (_hue_gap(hue, origin) < 0.02 and not step):
        return drawn
    turn = (((hue - origin) + 0.5) % 1.0 - 0.5) * LEVEL_TURN
    out = drawn if base_hue is None else _tint(drawn, base_hue + turn, base_hue)
    if base_hue is None or _colourful(drawn) < 0.2:  # mostly grey (a white cat with green eyes)
        out = Image.blend(out, _tint(drawn, hue, None), k)
    if step:
        out = _shade(out, 1 + LEVEL_LIGHT * step)
    return out


def _colourful(img: Image.Image) -> float:
    """The mean saturation of a drawing's pixels: about 0 for a white cat, near 1 for a red gem."""
    total = n = 0.0
    for r, g, b, a in img.getdata():
        if a:
            total += colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)[1]
            n += 1
    return total / n if n else 0.0


def new_sprites(kind: str, template: Image.Image, rng: random.Random, sprite: Image.Image | None = None,
                look: Look = GAME_LOOK) -> Image.Image:
    """Every row drawn as what it means (SHEETS), from shapes of our own or from `sprite`.

    With `look.rows`, only those rows are drawn and every other pixel is the template's."""
    sheet = SHEETS[kind]
    cw, ch = sheet.cell
    side = max(cw, ch)
    S = side * 4
    out = Image.new("RGBA", template.size, (0, 0, 0, 0))
    if look.rows is not None:
        out = template.copy()
        for r in look.rows:
            if r * ch + ch <= template.height:
                out.paste((0, 0, 0, 0), (0, r * ch, template.width, r * ch + ch))
    if sprite is None and not sheet.body:
        raise GraphicError("That graphic can be recoloured or drawn from a description.")
    style = rng.choice(STYLES.get(sheet.body, [""]))
    seed = rng.randrange(1_000_000)
    base_hue = _hue_of(sprite, (0, 0, sprite.width, sprite.height)) if sprite is not None else None
    drawn = None
    if sprite is not None:
        drawn = sprite.resize((S, S), Image.LANCZOS)
        if not sheet.full:
            drawn = _scaled(drawn, 0.92)
    cols = min(sheet.frames, template.width // cw)
    colour_rows = _row_colours(template, cw, ch, rng)
    if kind in ROCKS and drawn is not None:  # an asteroid: the drawing turned as a rock through every frame
        cells = [(c, r) for r, colours in enumerate(colour_rows) if colours is not None for c in range(cols)]
        still = _fit(drawn.filter(ImageFilter.GaussianBlur(S / 96)).resize((side, side), Image.LANCZOS), cw, ch)
        for (c, r), frame in zip(cells, _turned(kind, _hard(still), len(cells), default_turn(kind))):
            out.alpha_composite(frame, (c * cw, r * ch))
        return out
    drawing = [r for r, colours in enumerate(colour_rows)
               if colours is not None and (look.rows is None or r in look.rows)]
    # Start clean: the first row drawn keeps the drawing's own colours; the rest move from it
    origin = colour_rows[drawing[0]][0] if drawing else None
    for r in drawing:
        hue, accent = colour_rows[r]
        row = row_spec(kind, r)
        if drawn is None:
            body = _body(sheet.body, style, S, hue)
        elif sheet.keep_colour:
            body = drawn
        elif not look.clean and row.role in ("enemy", "own"):
            body = _tint(drawn, hue, base_hue)  # the game's look: teams keep their colours, theirs and yours
        else:
            # A drawing keeps its own palette: the first row drawn as it came, the next levels turned
            # round the colour wheel as far as the stock rows are from it (never recoloured to the
            # stock row's colour: a green and black Thor stays green and black)
            step = max(0, row.level - row_spec(kind, drawing[0]).level) if row.level else 0
            body = _clean_colour(drawn, base_hue, hue, origin, step) if look.tints else drawn
        # the row's decorations (EMP arcs, bounce ring, thor spark) in the drawing's colour, not the stock row's
        if drawn is not None and not sheet.keep_colour:
            hue = _hue_of(body, (0, 0, S, S)) if _hue_of(body, (0, 0, S, S)) is not None else hue
            accent = None
        if sheet.body == "bullet" and not look.clean:
            body = _shade(body, 1.2)
        if row.anim == "tilt":  # tumbles as a solid on a tilted axis, as the stock items do, not squashed flat
            import relief  # numpy: only loaded for the rows that need it

            still = _role(body, row, hue, accent, 0, cols, seed, look, drawn is not None)
            still = _fit(still.filter(ImageFilter.GaussianBlur(S / 96)).resize((side, side), Image.LANCZOS), cw, ch)
            for col, frame in enumerate(_turned(kind, _hard(still), cols, default_turn(kind))):
                out.alpha_composite(frame, (col * cw, r * ch))
            continue
        for col in range(cols):
            t = (r * cols + col) / (len(colour_rows) * cols) if sheet.continuous else col / cols
            frame = _animate(_role(body, row, hue, accent, col, cols, seed, look, drawn is not None), row.anim, t, col, seed)
            frame = frame.filter(ImageFilter.GaussianBlur(S / 96)).resize((side, side), Image.LANCZOS)
            out.alpha_composite(_fit(frame, cw, ch), (col * cw, r * ch))
    return out


# ---- timed animations played once -------------------------------------------------------------

def _value_noise(x, y, z, seed: int):
    """Smooth 3D value noise at the points (x, y, z) (numpy arrays), about 0..1: the third axis
    is time, so a pattern sampled at a later z has churned rather than slid."""
    import numpy as np

    def corner(ix, iy, iz):
        h = np.sin(ix * 127.1 + iy * 311.7 + iz * 74.7 + seed * 13.17) * 43758.5453
        return h - np.floor(h)

    x0, y0, z0 = np.floor(x), np.floor(y), np.floor(z)
    fx, fy, fz = x - x0, y - y0, z - z0
    ux, uy, uz = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy), fz * fz * (3 - 2 * fz)
    out = 0
    for dx in (0, 1):
        for dy in (0, 1):
            for dz in (0, 1):
                w = (ux if dx else 1 - ux) * (uy if dy else 1 - uy) * (uz if dz else 1 - uz)
                out = out + w * corner(x0 + dx, y0 + dy, z0 + dz)
    return out


def _fireball(S: int, hue: float, seed: int, debris, t: float) -> Image.Image:
    """The fireball at time t (0..1), at S x S, drawn the way the stock explosions look but
    alive: a cluster of puffs, each a dome lit from the top left, white-hot where thickest,
    through yellow and the row's colour to dark red at the thin edges. Puffs burst out of the
    middle one after another, drift outward and swell, and their surfaces churn as they go,
    so the shape keeps changing as it burns rather than just growing."""
    import numpy as np

    yy, xx = ((np.mgrid[0:S, 0:S].astype(np.float64) + 0.5) / S - 0.5) / 1.3
    r = random.Random(seed + 7)
    # (angle, how far out at the end, radius, when it bursts out)
    puffs = [(0.0, 0.0, 0.15, 0.0)]
    puffs += [(a, 0.2 * sp, 0.08 + sz, r.uniform(0.0, 0.2)) for a, sp, sz in debris]
    puffs += [(r.uniform(0, 2 * math.pi), r.uniform(0.14, 0.29), r.uniform(0.045, 0.09), r.uniform(0.04, 0.45))
              for _ in range(30)]
    ox = sum(math.cos(a) * d for a, d, _, _ in puffs) / len(puffs)
    oy = sum(math.sin(a) * d for a, d, _, _ in puffs) / len(puffs)
    height = np.zeros((S, S))
    for k, (a, dist, rb, born) in enumerate(puffs):
        age = t - born
        if age <= 0:
            continue
        out = 1 - (1 - min(1.0, age / 0.4)) ** 2  # rushes out, then drifts
        reach = dist * (0.25 + 0.75 * out) * (1 + 0.25 * age)
        a += 0.25 * age * (1 if k % 2 else -1)  # puffs roll round a little as they go
        size = rb * min(1.0, 0.25 + age / 0.18) * (1 + 0.15 * age)  # pops into being, then swells
        cx, cy = math.cos(a) * reach - ox, math.sin(a) * reach - oy
        dd = ((xx - cx) ** 2 + (yy - cy) ** 2) / (size * size)
        height = np.maximum(height, size * np.sqrt(np.clip(1 - dd, 0, None)))
    # the surface churns: noise through time, its scale following the growing ball
    g = 0.6 + 0.4 * min(1.0, t / 0.4)
    churn = sum(w * _value_noise(xx / g * f, yy / g * f, t * 3.0 + 7 * f, seed + f)
                for w, f in ((0.6, 5), (0.3, 11), (0.1, 23)))
    height = height * (0.8 + 0.4 * churn)
    inside = height > 0.004
    # each dome lit from the top left; the seams between them fall into shade
    gy, gx = np.gradient(height * S)
    norm = np.sqrt(gx * gx + gy * gy + 1)
    lambert = np.clip((gx + gy + 1.2) / (norm * math.sqrt(3.44)), 0, 1)  # light from (-1, -1, 1.2)
    core = np.clip(1 - np.hypot(xx, yy) / (0.42 * g), 0, 1)
    flicker = _value_noise(xx * 19, yy * 19, t * 5.0, seed + 99)
    temp = np.clip(0.75 * core + 0.55 * lambert + 0.02 + 0.25 * (flicker - 0.5), 0, 1)
    stops = [(0.0, (hue - 0.05, 0.9, 0.25)), (0.25, (hue - 0.035, 1.0, 0.55)), (0.45, (hue, 0.95, 0.88)),
             (0.65, (hue + 0.04, 0.8, 1.0)), (0.85, (hue + 0.07, 0.45, 1.0)), (1.0, (hue + 0.1, 0.08, 1.0))]
    xs = [k for k, _ in stops]
    cols = np.array([_rgb(*c)[:3] for _, c in stops], np.float32)
    rgb = np.stack([np.interp(temp, xs, cols[:, c]) for c in range(3)], -1)
    out = np.dstack([rgb, np.where(inside, 255, 0)]).astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def _explosion(S: int, hue: float, seed: int, debris, t: float, ramp) -> Image.Image:
    """New look's explosion at time t: the living fireball, white-hot as it bursts out, then
    cooling and burning out as the stock ones do."""
    ball = _fireball(S, hue, seed, debris, t)
    if t < 0.35:
        return _whiten(ball, 0.7 * (1 - t / 0.35))
    heat, thin = _fireball_fade(t)
    return _burn_out(ball, heat, thin, seed, ramp)


def _burst_frame(style: str, S: int, hue: float, t: float, debris, seed: int) -> Image.Image:
    """Frame at time t in [0, 1] of a one-shot animation, at 4x."""
    img = _blank(S)
    d = ImageDraw.Draw(img)
    c = S / 2
    fade = 1 - t

    def disc(r, fill):
        if r > 0.5:
            d.ellipse((c - r, c - r, c + r, c + r), fill=fill)

    def ring(r, fill, w):
        if r > 0.5 and w > 0:
            d.ellipse((c - r, c - r, c + r, c + r), outline=fill, width=max(1, int(w)))

    if style in ("explosion", "spark"):
        # a fireball of overlapping puffs: white-hot and swelling, then the row's colour, then
        # dark embers breaking up; sparks fly out the whole time
        grow = min(1.0, t / 0.35)
        heat = max(0.0, 1 - t * 1.6)
        size = 0.42 if style == "explosion" else 0.3
        for a, speed, s in debris:
            r = S * size * 0.55 * speed * grow
            x, y = c + math.cos(a) * r, c + math.sin(a) * r
            rr = S * (s * 2.6 + 0.12) * (0.4 + 0.6 * grow) * (1 if style == "explosion" else 0.6)
            d.ellipse((x - rr, y - rr, x + rr, y + rr), fill=_rgb(hue - 0.04 * t, 0.95, 0.3 + 0.6 * (1 - t)))
        for a, speed, s in debris:  # each puff's hotter middle
            r = S * size * 0.45 * speed * grow
            x, y = c + math.cos(a) * r, c + math.sin(a) * r
            rr = S * (s * 2.6 + 0.12) * (0.4 + 0.6 * grow) * (1 if style == "explosion" else 0.6) * 0.55
            d.ellipse((x - rr, y - rr, x + rr, y + rr), fill=_rgb(hue + 0.06, 0.25 + 0.65 * t, 1.0 - 0.55 * t))
        disc(S * size * 0.55 * heat * (0.4 + 0.6 * grow), _rgb(hue + 0.08, 0.1, 1.0))
        for a, speed, s in debris[::2]:
            r = S * 0.47 * speed * t + S * size * 0.4
            x, y = c + math.cos(a + 0.3) * r, c + math.sin(a + 0.3) * r
            k = S * 0.03 * (1 - t) + 1
            d.ellipse((x - k, y - k, x + k, y + k), fill=_rgb(hue + 0.05, 0.4, 1.0))
        heat, thin = _fireball_fade(t)
        img = _burn_out(img, 0.3 + 0.7 * heat, thin, seed)
    elif style == "emp":  # a burst of electric sparks: short streaks rushing outward in a ring
        R = S * (0.08 + 0.4 * (1 - (1 - t) ** 1.6))
        rng = random.Random(seed)
        for k in range(260):
            a = rng.uniform(0, 2 * math.pi)
            u = rng.uniform(0.25, 1.0) ** 0.6  # more of them toward the rim
            length = R * rng.uniform(0.08, 0.28)
            r1 = R * u
            r0 = max(0.0, r1 - length)
            a += 0.04 * math.sin(k + t * 9)  # a crackle: each spark twitches as it goes
            bright = rng.uniform(0.55, 1.0) * (1 - 0.35 * t)
            w = max(1, round(S * rng.choice((0.008, 0.011, 0.016))))
            d.line((c + math.cos(a) * r0, c + math.sin(a) * r0, c + math.cos(a) * r1, c + math.sin(a) * r1),
                   fill=_rgb(hue, 0.25 + 0.4 * (1 - bright), bright), width=w)
        disc(S * 0.07 * (1 - t) ** 3, _rgb(hue, 0.1, 1.0))  # the flash where it went off
        if t > 0.45:
            u = (t - 0.45) / 0.55
            img = _burn_out(img, 1 - 0.55 * u, 0.8 * u ** 1.2, seed, grain=8, radial=True)
    elif style == "warp":  # arms swirl in, flash, and swirl out
        R = S * 0.46 * math.sin(math.pi * t)
        for k in range(3):
            pts = []
            for i in range(12):
                u = i / 11
                a = k * 2 * math.pi / 3 + u * 2.4 + t * 4 * math.pi
                pts.append((c + math.cos(a) * R * u, c + math.sin(a) * R * u))
            d.line(pts, fill=_rgb(hue, 0.6, 1.0), width=max(1, int(S * 0.04)))
        disc(S * 0.12 * math.sin(math.pi * t), _rgb(hue, 0.1, 1.0))
    elif style == "grow":  # repel: a ring that keeps growing, glow first, then thinning out
        R = S * (0.1 + 0.37 * t)
        for i in range(6, 0, -1):
            disc(R * i / 6, _rgb(hue, 0.6, (0.15 + 0.1 * i) * (1 - 0.8 * t)))
        ring(R, _rgb(hue, 0.5, 1.0 - 0.3 * t), S * (0.06 - 0.035 * t) + 1)
    elif style in ("rocket", "puff"):  # a flash, a glowing ball that swells, then a smoke ring
        if t < 0.08:
            r = S * (0.1 + 0.6 * t)
            w = max(1, int(S * 0.03))
            d.line((c - r * 1.6, c, c + r * 1.6, c), fill=_rgb(hue, 0.15, 1.0), width=w)
            d.line((c, c - r * 1.6, c, c + r * 1.6), fill=_rgb(hue, 0.15, 1.0), width=w)
            disc(r * 0.5, _rgb(hue, 0.1, 1.0))
        elif t < 0.45:
            u = (t - 0.08) / 0.37
            R = S * (0.14 + 0.2 * u)
            for i in range(6, 0, -1):
                disc(R * i / 6, _rgb(hue, 0.2 + 0.1 * i, 1.0 - 0.06 * i))
        else:
            u = (t - 0.45) / 0.55
            R = S * (0.34 + 0.12 * u)  # starts where the ball ended, so it only grows
            ring(R, _rgb(hue, 0.35 * (1 - u), 0.7 - 0.3 * u), R * 0.45)
            img = _burn_out(img, 1 - 0.6 * u, 0.75 * u ** 1.3, seed, deepen=-0.9)
    return img


def _fireball_fade(t: float) -> tuple[float, float]:
    """(heat, thin) for an explosion at time t, as the stock ones go: bright until about three
    quarters through, then cooling fast and slower toward a dim red (an eighth of its brightness),
    breaking up only over the last frames."""
    w = max(0.0, (t - 0.72) / 0.28)
    return 0.13 + 0.87 * (1 - w) ** 2, 0.6 * max(0.0, (w - 0.15) / 0.85) ** 0.8


def _few_colours(frame: Image.Image, colours: int = 20) -> Image.Image:
    """A frame in a small palette of its own, as the stock frames are drawn: shades in clear
    steps, so detail reads crisply at the game's size instead of as a smear."""
    alpha = frame.getchannel("A")
    if alpha.getbbox() is None:
        return frame
    flat = Image.new("RGB", frame.size, (0, 0, 0))
    flat.paste(frame.convert("RGB"), mask=alpha.point(lambda a: 255 if a >= 40 else 0))
    out = flat.quantize(colors=colours, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).convert("RGBA")
    out.putalpha(alpha)
    return out


def _whiten(img: Image.Image, k: float) -> Image.Image:
    """`img` blended toward white by k (0..1), outline kept: the white-hot start of a blast."""
    if k <= 0:
        return img
    white = Image.new("RGBA", img.size, (255, 255, 255, 0))
    white.putalpha(img.getchannel("A"))
    return Image.blend(img, white, min(1.0, k))


def _burst_from_drawing(style: str, img: Image.Image, t: float, seed: int) -> Image.Image:
    """Frame at time t in [0, 1] of a one-shot animation made from one drawing of the effect at
    its fullest (`img`, at 4x): each style moves it the way the stock animation moves."""
    # Fading is cooling and darkening toward the black the game sees through, then breaking up
    # in soft patches (_burn_out), as the stock sheets do; never holes punched at random.
    ramp = _cooling_ramp(img)
    if style in ("explosion", "spark"):  # flash and bloom out, spread, then cool and burn out
        if t < 0.35:
            u = t / 0.35
            return _whiten(_scaled(img, 0.2 + 0.8 * (1 - (1 - u) ** 2)), 0.7 * (1 - u))
        v = (t - 0.35) / 0.65
        heat, thin = _fireball_fade(t)
        return _burn_out(_scaled(img, 1 + 0.2 * v), heat, thin, seed, ramp)
    if style == "emp":  # rushes outward, crackling (a small twitch every frame), then gone
        out = _scaled(img, 0.15 + 0.95 * t).rotate((-1) ** int(t * 40) * 10, resample=Image.BICUBIC)
        out = _whiten(out, 0.5 * (1 - t) ** 2)
        if t <= 0.4:
            return out
        u = (t - 0.4) / 0.6
        return _burn_out(out, 1 - 0.35 * u, 0.75 * max(0.0, (u - 0.2) / 0.8) ** 0.9, seed, ramp, grain=8, radial=True)
    if style == "warp":  # swirls in from a point, flashes, and swirls out
        k = math.sin(math.pi * t)
        return _whiten(_scaled(img, 0.1 + 0.9 * k).rotate(-t * 540, resample=Image.BICUBIC), 0.5 * (1 - k))
    if style == "grow":  # repel: only grows, thinning out
        return _burn_out(_scaled(img, 0.15 + 0.85 * t), 1 - 0.72 * t, 0.35 * max(0.0, (t - 0.7) / 0.3), seed, ramp,
                         deepen=0)
    if style in ("rocket", "puff"):  # a flash, a swell, then smoke breaking up
        if t < 0.1:
            return _whiten(_scaled(img, 0.3 + 2 * t), 0.8)
        if t < 0.5:
            u = (t - 0.1) / 0.4
            return _whiten(_scaled(img, 0.5 + 0.5 * u), 0.3 * (1 - u))
        v = (t - 0.5) / 0.5  # smoke: dims steadily, thinning as it goes
        return _burn_out(_scaled(img, 1 + 0.15 * v), 0.75 - 0.6 * v, 0.75 * v ** 1.3, seed, ramp, deepen=-0.9)
    return img


def new_burst(kind: str, template: Image.Image, rng: random.Random, sprite: Image.Image | None = None) -> Image.Image:
    """The effect's frames, procedural or (with `sprite`) made from a drawing of it at its fullest."""
    spec = BURST_SHEETS[kind]
    side = spec.side
    cols, rows = template.width // side, template.height // side
    seed = rng.randrange(1_000_000)
    debris = [(rng.uniform(0, 2 * math.pi), rng.uniform(0.5, 1.0), rng.uniform(0.04, 0.09)) for _ in range(14)]
    out = Image.new("RGBA", template.size, (0, 0, 0, 0))

    def used(f):
        x, y = f % cols * side, f // cols * side
        return template.crop((x, y, x + side, y + side)).getchannel("A").getbbox() is not None

    if spec.per_row:  # each row its own animation, in that row's colour
        runs = []
        for r in range(rows):
            frames = [r * cols + i for i in range(cols)]
            hue = _peak_hue(_hue_bins(template, (0, r * side, template.width, r * side + side)))[0]
            runs.append((frames, hue))
    else:
        runs = [(list(range(cols * rows)), _peak_hue(_hue_bins(template, (0, 0, template.width, template.height)))[0])]
    shift = rng.uniform(-0.08, 0.08) if spec.style != "explosion" else rng.uniform(-0.03, 0.03)  # fire stays fire
    S = side * 4
    drawn = _scaled(sprite.resize((S, S), Image.LANCZOS), 0.92) if sprite is not None else None
    base_hue = _hue_of(sprite, (0, 0, sprite.width, sprite.height)) if sprite is not None else None
    first_hue = runs[0][1]
    for frames, hue in runs:
        look = drawn
        if drawn is not None and base_hue is not None and hue is not None and first_hue is not None and hue != first_hue:
            # A drawing keeps its own colours; a later row (afterburners) moves as far round the
            # colour wheel from the first as the stock rows do, so the two still read apart.
            look = _tint(drawn, base_hue + hue - first_hue, base_hue)
        hue = rng.random() if hue is None else hue + shift
        live = [f for f in frames if used(f)]  # keep unused frames empty; play over the used ones
        fireball = look is None and spec.style == "explosion"
        ramp = _cooling_ramp(_fireball(S, hue, seed, debris, 0.6)) if fireball else None
        for i, f in enumerate(live):
            t = i / max(1, len(live) - 1)
            if look is not None:
                frame = _burst_from_drawing(spec.style, look, t, seed)
            elif fireball:  # New look's own fireball, alive frame to frame
                frame = _explosion(S, hue, seed, debris, t, ramp)
            else:
                frame = _burst_frame(spec.style, S, hue, t, debris, seed)
            if look is None and not fireball and spec.style != "emp":  # smooth procedural shapes (not sparks)
                frame = frame.filter(ImageFilter.GaussianBlur(S / 80))
            frame = _few_colours(frame.resize((side, side), Image.LANCZOS))
            out.alpha_composite(frame, (f % cols * side, f // cols * side))
    return out


# ---- from a prompt -------------------------------------------------------------------------

SPRITE_PROMPT = (
    "Draw exactly one small game sprite, seen from above, centred on a transparent background: "
    "{description}. Bold readable silhouette, so it still reads at {px} pixels. "
    "No text, no frame, no grid, no scenery, no shadow."
)
# Effects are drawn once, at their fullest; the sheet's frames are made from that one picture.
EFFECT_PROMPT = (
    "Draw exactly one game visual effect, seen from directly above, centred on a transparent "
    "background, at the moment it is at its fullest: {description}. Bright, bold and readable "
    "at {px} pixels, filling most of the picture. No text, no frame, no grid, no scenery."
)
# What a picture of each sheet is: its shape and size only, so a description like "green and black
# pulsing" or "a white cat" comes back as a projectile or item of the right kind and weight, with the
# pilot's own colours and style (no "glowing core": that drew every bomb as the same glowing orb).
BRIEFS = {
    "bullets": "a tiny round or teardrop projectile",
    "bombs": "a compact round projectile",
    "mines": "a compact round object that floats in place",
    "shrapnel": "a tiny sharp jagged fragment",
    "prizes": "a compact box or token",
    "powerb": "a round ball",
    "flag": "a flag on a short pole",
    "shield": "a round bubble",
    "super": "a ring",
    "warppnt": "a small round marker",
    "over1": "a small floating asteroid or space rock",
    "over2": "a large floating asteroid or space rock",
    "over3": "a small floating asteroid or space rock",
    "over4": "a large round space station seen from directly above",
    "over5": "a round swirling wormhole",
    "goal": "a small square marker tile",
    "wall": "one square wall brick tile filling the whole square, edge to edge",
    "explode0": "a tiny burst where a bullet hits something",
    "explode1": "a round explosion bursting outward in every direction",
    "explode2": "a big round explosion of a destroyed spaceship bursting outward in every direction",
    "empburst": "an electric shockwave bursting outward in a ring",
    "warp": "a round swirling warp flash",
    "repel": "a round shockwave ring pushing outward",
    "rocket": "a round flash of a rocket booster firing",
    "exhaust": "a small round puff of engine exhaust",
}
# Try again: take 1, 2... asks for another take, so the next picture differs from those shown.
TAKES = [
    "a clearly different shape and silhouette", "a different colour scheme",
    "rounder and softer", "sharper and more angular", "busier, with many small parts",
    "bolder and simpler, with a few big parts", "more glow and light", "darker and grittier",
]


DIGITS = "engyfont"  # the energy readout's digits: a number style of their own (digits.py)


def promptable(kind: str) -> bool:
    return kind in SHEETS or kind in BURST_SHEETS or kind == DIGITS


def _digits():
    import digits  # numpy: only loaded for the digits

    return digits


def sprite_description(kind: str, description: str) -> str:
    """The pilot's description with what the sprite is for (a bomb, a mine...), when known."""
    brief = BRIEFS.get(kind)
    return f"{description}. Its shape: {brief}; its colours, materials and style as described" if brief else description


def again(description: str, take: int, rng: random.Random | None = None) -> str:
    """Take `take` (1, 2...) of a description: the same subject, a different look."""
    rng = rng or random.Random()
    return f"{description}. Another take on it, keeping what it asks for but {rng.choice(TAKES)}"


def _side_px(kind: str) -> int:
    return max(SHEETS[kind].cell) if kind in SHEETS else BURST_SHEETS[kind].side


# Start clean: the pilot's subject as they described it, not as a bomb or a mine. Only what the game
# needs of any sprite is asked for (one thing, from above, readable small).
CLEAN_PROMPT = (
    "Draw exactly one small game sprite centred on a transparent background: {description}. "
    "Draw that subject itself, with its own true shape and silhouette, seen from above or the side "
    "as suits it best. Bold readable shapes and strong colour, so it still reads at {px} pixels. "
    "No text, no frame, no grid, no scenery, no shadow."
)
REFERENCE_STRENGTH = 300  # how closely a Use a reference drawing keeps to the picture it starts from (1-999)

# ---- Restyle: one of the game's or the pilot's pictures redrawn in a theme (PixelLab's edit-image) ----
# Tried 2026-12-02: create-image-pixflux with that picture as its init image hands the picture back at any
# strength (150-500); edit-image redraws it, keeping the silhouette. It has no strength, only how closely to
# follow the words. Tried on live: the picture filling the canvas with a plain "themed reskin of this exact
# spaceship" brief keeps the shape (Permafrost Warbird and Spider); the picture small with room around it and
# "add parts that stick out" loses the shape entirely (an ice blob, a fish, a beetle).
EDIT_URL = "https://api.pixellab.ai/v2/edit-image"
JOB_URL = "https://api.pixellab.ai/v2/background-jobs/{job_id}"
RESTYLE_PROMPT = (
    "A {description} themed reskin of this exact top-down {thing} sprite. Keep its silhouette{parts} where "
    "they are{facing}. Change its colours, materials and patterns to the theme, and add a few small themed "
    "details. Pixel art, crisp dark outline."
)
EDIT_MAX = 500  # edit-image refuses a longer description (HTTP 422)
RESTYLE_MAX = 150  # a Restyle description, so the brief and Another take's words still fit in EDIT_MAX
RESTYLE_FILL = 0.85  # how much of the canvas the picture takes (smaller lets PixelLab lose its shape)
RESTYLE_GUIDANCE = 8  # how closely to follow the words (1-10; edit-image's own default)
# What a picture of each kind is called in the restyle brief.
THINGS = {"ship": "spaceship", "bullets": "energy bullet", "bombs": "bomb", "mines": "space mine",
          "shrapnel": "shrapnel shard", "prizes": "power-up item", "powerb": "ball", "flag": "flag",
          "shield": "shield bubble", "super": "power-up ring", "warppnt": "warp point", "over1": "asteroid",
          "over2": "asteroid", "over3": "asteroid", "over4": "space station", "over5": "wormhole",
          "goal": "goal tile", "wall": "wall brick", "explode0": "spark", "explode1": "explosion",
          "explode2": "explosion", "empburst": "electric burst", "warp": "warp flash", "repel": "shockwave ring",
          "rocket": "rocket flash", "exhaust": "exhaust puff"}


def _poll(job: str, headers: dict, timeout: float = 120) -> Image.Image:
    deadline = time.monotonic() + timeout
    while True:
        time.sleep(2)
        r = requests.get(JOB_URL.format(job_id=job), headers=headers, timeout=(10, 30))
        if not r.ok:
            raise RuntimeError(f"PixelLab returned HTTP {r.status_code}.")
        data = r.json()
        if data.get("status") == "completed":
            last = data.get("last_response") or {}
            item = (last.get("images") or [last.get("image")])[0] or {}
            raw = base64.b64decode(item.get("base64", ""))
            with Image.open(io.BytesIO(raw), formats=("PNG",)) as img:
                return img.convert("RGBA")
        if data.get("status") not in (None, "processing", "pending", "queued"):
            raise RuntimeError("PixelLab couldn't draw that. Try again.")
        if time.monotonic() > deadline:
            raise RuntimeError("PixelLab took too long. Try again.")


def restyle_brief(description: str, kind: str = "ship") -> str:
    """The edit-image description for `description`, trimmed (at a word) so it fits EDIT_MAX."""
    ship = kind == "ship"
    fill = dict(thing=THINGS.get(kind, "game sprite"), parts=", wings, cockpit and engines" if ship else " and layout",
                facing=", nose pointing up" if ship else "")
    room = EDIT_MAX - len(RESTYLE_PROMPT.format(description="", **fill))
    text = " ".join(description.split())
    if len(text) > room:
        text = text[:room].rsplit(" ", 1)[0].rstrip(",.;:")
    return RESTYLE_PROMPT.format(description=text, **fill)


def restyle_picture(picture: Image.Image, description: str, kind: str = "ship", seed: int | None = None) -> Image.Image:
    """`picture` (one frame, any size) redrawn as `description` by PixelLab's edit-image (one paid call), cropped
    to what it drew and made square, as pixel_lab_sprite's pictures are."""
    pic = picture.convert("RGBA")
    box = pic.getchannel("A").getbbox()
    if box is None:
        raise GraphicError("That picture is empty.")
    pic = pic.crop(box)
    size = 128
    k = max(1, int(size * RESTYLE_FILL) // max(pic.size))
    up = pic.resize((pic.width * k, pic.height * k), Image.NEAREST) if k > 1 else pic
    if max(up.size) > size * RESTYLE_FILL:
        s = size * RESTYLE_FILL / max(up.size)
        up = up.resize((max(1, round(up.width * s)), max(1, round(up.height * s))), Image.LANCZOS)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    canvas.alpha_composite(up, ((size - up.width) // 2, (size - up.height) // 2))
    buf = io.BytesIO()
    canvas.save(buf, "PNG")
    thing = THINGS.get(kind, "game sprite")
    body = {
        "image": {"type": "base64", "base64": base64.b64encode(buf.getvalue()).decode()},
        "image_size": {"width": size, "height": size}, "width": size, "height": size,
        "description": restyle_brief(description, kind),
        "no_background": True, "text_guidance_scale": RESTYLE_GUIDANCE,
    }
    if seed is not None:
        body["seed"] = seed
    headers = {"Authorization": f"Bearer {shipgen._api_key()}"}
    response = requests.post(EDIT_URL, headers=headers, json=body, timeout=(10, 60))
    if response.status_code == 402:
        raise RuntimeError("PixelLab is out of credits.")
    if response.status_code == 429:
        raise RuntimeError("PixelLab is rate limited. Try again shortly.")
    if not response.ok:
        raise RuntimeError(f"PixelLab returned HTTP {response.status_code}.")
    img = _poll(response.json()["background_job_id"], headers)
    drawn = img.getchannel("A").getbbox()
    if drawn is None:
        raise RuntimeError("The drawing came back empty. Try another description.")
    img = img.crop(drawn)
    side = max(img.size)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.alpha_composite(img, ((side - img.width) // 2, (side - img.height) // 2))
    return square


def reference_cell(kind: str, sheet: Image.Image, rows=None) -> Image.Image:
    """The first frame of the first chosen row of `sheet` (or of its first drawn row): the picture a
    Use a reference drawing starts from."""
    cw, ch = SHEETS[kind].cell
    order = sorted(rows) if rows else range(sheet.height // ch)
    for r in order:
        cell = sheet.crop((0, r * ch, cw, r * ch + ch))
        if cell.getchannel("A").getbbox() is not None:
            return cell
    raise GraphicError("That picture has nothing to start from.")


def _init_image(cell: Image.Image, size: int) -> dict:
    """`cell` blown up (hard pixels) on a size x size canvas, as PixelLab takes an init image."""
    s = max(1, size * 3 // (4 * max(cell.size)))
    big = cell.resize((cell.width * s, cell.height * s), Image.NEAREST)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    canvas.alpha_composite(big, ((size - big.width) // 2, (size - big.height) // 2))
    buf = io.BytesIO()
    canvas.save(buf, "PNG")
    return {"type": "base64", "base64": base64.b64encode(buf.getvalue()).decode()}


def draw_picture(kind: str, description: str, seed: int | None = None, look: Look = GAME_LOOK,
                 reference: Image.Image | None = None, guide: Image.Image | None = None) -> Image.Image:
    """One PixelLab picture of `kind` for the pilot's description (one paid call).

    The game's look asks for the sheet's thing (BRIEFS: a round bomb...); Start clean for the subject
    itself; Use a reference starts from `reference` (one cell of a picture of the pilot's). `guide`
    (the new-picture window's Use a reference: any picture palettes.guided_by allows, a ship for a
    bomb...) is redrawn in the description instead (Restyle: restyle_picture)."""
    if not promptable(kind):
        raise GraphicError("That graphic can't be drawn from a description.")
    if kind == DIGITS:
        return _digits().draw(description, seed=seed)
    px = _side_px(kind)
    size = 64 if px <= 48 else 128
    effect = kind in BURST_SHEETS
    clean = look.clean and not effect
    if guide is not None and kind in THINGS:
        return restyle_picture(guide, description, kind, seed=seed)
    init = _init_image(reference, size) if clean and look.mode == "reference" and reference is not None else None
    strength = REFERENCE_STRENGTH
    return pixel_lab_sprite(
        description if clean else sprite_description(kind, description), px=px,
        prompt=EFFECT_PROMPT if effect else CLEAN_PROMPT if clean else SPRITE_PROMPT,
        size=size, fill=kind in SHEETS and SHEETS[kind].full, seed=seed, init_image=init, init_strength=strength,
    )


def from_picture(kind: str, template_bytes: bytes, picture: Image.Image, seed: int | None = None,
                 look: Look = GAME_LOOK) -> bytes:
    """The sheet for `kind` made from one drawing, the template's size and frame layout."""
    rng = random.Random(seed)
    template = load_template(template_bytes)
    if kind == DIGITS:
        d = _digits()
        try:
            return encode(d.from_drawing(picture, template)[0])
        except d.DigitError as exc:
            raise GraphicError(str(exc)) from exc
    if kind in SHEETS:
        return encode(new_sprites(kind, template, rng, sprite=picture, look=look))
    if kind in BURST_SHEETS:
        return encode(new_burst(kind, template, rng, sprite=picture))
    raise GraphicError("That graphic can't be drawn from a description.")


def snap_sheet(kind: str, sheet_bytes: bytes, colours, by_light: bool = False, rows=None) -> bytes:
    """A sheet just made, kept to `colours` (palettes.snap); with `rows`, only those rows (the others
    are the template's, left as they are)."""
    import palettes

    img = load_template(sheet_bytes)
    out = palettes.snap(img, colours, by_light)
    if rows is not None and kind in SHEETS:
        ch = SHEETS[kind].cell[1]
        for r in range(img.height // ch):
            if r not in rows:
                out.paste(img.crop((0, r * ch, img.width, r * ch + ch)), (0, r * ch))
    return encode(out)


# One part of a HUD icon, drawn to size (the cell editor's Prompt): the picture inside the
# icon, the panel behind it, or the frame around it.
PICTURE_PROMPTS = {
    "contents": (
        "Draw exactly one small game HUD icon picture, centred on a transparent background: "
        "{description}. Bold readable shapes and strong colour, so it still reads at {px} pixels. "
        "No text, no frame, no border, no background."
    ),
    "background": (
        "Draw a flat square game HUD panel background that fills the whole picture edge to edge: "
        "{description}. Subtle and even, so a small icon reads on top of it. No text, no frame, no objects."
    ),
    "frame": (
        "Draw a square game HUD icon frame: a border ring around an empty transparent middle, "
        "{description}. The ring hugs the picture's edges. No text, nothing in the middle."
    ),
}


def draw_part(layer: str, description: str, width: int, height: int, seed: int | None = None) -> bytes:
    """One PixelLab picture for an icon part, `width`x`height` PNG (one paid call).

    Contents keep their shape (fitted, transparent around them); a background or frame fills the size.
    """
    if layer not in PICTURE_PROMPTS:
        raise GraphicError("Choose the picture, the background or the frame.")
    if not (1 <= width <= 128 and 1 <= height <= 128):
        raise GraphicError("A part is at most 128 pixels a side.")
    side = max(width, height)
    img = pixel_lab_sprite(description, px=side, prompt=PICTURE_PROMPTS[layer], size=64 if side <= 48 else 128,
                           fill=layer != "contents", seed=seed)
    if layer == "contents":
        s = min(width / img.width, height / img.height)
        part = img.resize((max(1, round(img.width * s)), max(1, round(img.height * s))), Image.LANCZOS)
        out = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        out.alpha_composite(part, ((width - part.width) // 2, (height - part.height) // 2))
    else:
        out = img.resize((width, height), Image.LANCZOS)
    # Hard edges, as the game's own art: a pixel is there or it isn't.
    alpha = out.getchannel("A").point(lambda a: 255 if a >= 128 else 0)
    out.putalpha(alpha)
    buf = io.BytesIO()
    out.save(buf, "PNG")
    return buf.getvalue()


def pixel_lab_sprite(
    description: str, px: int = 16, *, prompt: str = SPRITE_PROMPT, size: int = 64,
    fill: bool = False, seed: int | None = None, init_image: dict | None = None, init_strength: int = REFERENCE_STRENGTH,
) -> Image.Image:
    """One picture from PixelLab, cropped to what it drew and made square (stretched when `fill`).
    `init_image` (PixelLab's own field on the same call) is a picture it starts from."""
    body = {"description": prompt.format(description=description, px=px),
            "image_size": {"width": size, "height": size}, "no_background": True}
    if seed is not None:
        body["seed"] = seed
    if init_image is not None:
        body["init_image"] = init_image
        body["init_image_strength"] = init_strength
    response = requests.post(
        shipgen.API_URL,
        headers={"Authorization": f"Bearer {shipgen._api_key()}"},
        json=body,
        timeout=(10, 90),
    )
    if response.status_code == 402:
        raise RuntimeError("PixelLab is out of credits.")
    if response.status_code == 429:
        raise RuntimeError("PixelLab is rate limited. Try again shortly.")
    if not response.ok:
        raise RuntimeError(f"PixelLab returned HTTP {response.status_code}.")
    raw = base64.b64decode(response.json()["image"]["base64"])
    with Image.open(io.BytesIO(raw), formats=("PNG",)) as source:
        img = source.convert("RGBA")
    box = img.getchannel("A").getbbox()
    if box is None:
        raise RuntimeError("The drawing came back empty. Try another description.")
    img = img.crop(box)
    side = max(img.size)
    if fill:
        return img.resize((side, side), Image.LANCZOS)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.alpha_composite(img, ((side - img.width) // 2, (side - img.height) // 2))
    return square


def read_picture(data: bytes) -> Image.Image:
    """An uploaded picture (a type's or a row's new look), black see-through, cropped to what it shows."""
    img = load_template(data)
    box = img.getchannel("A").getbbox()
    if box is None:
        raise GraphicError("That picture is empty.")
    img = img.crop(box)
    side = max(img.size)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.alpha_composite(img, ((side - img.width) // 2, (side - img.height) // 2))
    return square


def generate(kind: str, mode: str, template_bytes: bytes, prompt: str | None = None, seed: int | None = None) -> bytes:
    """A new sheet for `kind`, the same size as the template. Raises GraphicError or RuntimeError."""
    rng = random.Random(seed)
    template = load_template(template_bytes)
    if mode == "recolor":
        return encode(recolor(template, rng))
    if mode == "new":
        if kind == DIGITS:  # a number format drawn by code
            d = _digits()
            try:
                return encode(d.new_digits(template, rng))
            except d.DigitError as exc:
                raise GraphicError(str(exc)) from exc
        if kind in SHEETS:
            return encode(new_sprites(kind, template, rng))
        if kind in BURST_SHEETS:
            return encode(new_burst(kind, template, rng))
        raise GraphicError("That graphic can only be recoloured.")
    if mode == "prompt":
        if not promptable(kind):
            raise GraphicError("That graphic can't be drawn from a description.")
        return from_picture(kind, template_bytes, draw_picture(kind, prompt or ""), seed=seed)
    raise GraphicError("Choose Recolour, New look or From a description.")


# ---- how a tumbling item turns, and ships relit (a choice on a picture just made) ------------

# Which way a turned thing goes: its front moving right, left, down toward you or up away, about an
# axis leaning TILT_DEGREES from square (x right, y down), as the stock items and asteroids lean.
_LEAN = math.radians(TILT_DEGREES)
DIRECTIONS = {
    "right": (math.sin(_LEAN), math.cos(_LEAN), 0.0),
    "left": (-math.sin(_LEAN), -math.cos(_LEAN), 0.0),
    "toward": (-math.cos(_LEAN), math.sin(_LEAN), 0.0),
    "away": (math.cos(_LEAN), -math.sin(_LEAN), 0.0),
}
TUMBLE_AXIS = DIRECTIONS["right"]
# Asteroids, and the way the stock ones turn: the large rolls toward you, the small turn right.
ROCKS = {"over1": "right", "over2": "toward", "over3": "right"}
SHIP_SHEET = (shipgen.CELL * shipgen.SHEET_COLUMNS, shipgen.CELL * (shipgen.HEADINGS // shipgen.SHEET_COLUMNS))


def _is_ship(kind: str) -> bool:
    return kind == "ship" or (kind.startswith("ship") and kind[4:].isdigit())


def _tumbles(kind: str) -> bool:
    sheet = SHEETS.get(kind)
    return bool(sheet) and any(r.anim == "tilt" for r in sheet.rows)


def default_turn(kind: str) -> str | None:
    """How the generator makes `kind` turn: ships "plain", asteroids as the stock ones, items "right"."""
    if _is_ship(kind):
        return "plain"
    return ROCKS.get(kind) or ("right" if _tumbles(kind) else None)


def turnable(kind: str) -> list[str]:
    """The turns `kind` offers: ships "plain" or "relit"; tumbling items and asteroids a 3D
    direction (DIRECTIONS) or "flat" (an item's coin, an asteroid's spin in the picture)."""
    if _is_ship(kind):
        return ["plain", "relit"]
    return [*DIRECTIONS, "flat"] if default_turn(kind) else []


def _turned(kind: str, first: Image.Image, n: int, how: str) -> list[Image.Image]:
    """`n` frames of `first` turning `how`: a ball for an asteroid, a solid for an item."""
    import relief  # numpy: only loaded when something turns

    cw, ch = first.size
    if how in DIRECTIONS:
        if kind in ROCKS:  # a lumpy round rock: a ball, matte
            return relief.turn(first, n, DIRECTIONS[how], depth=0.75, metal=0.0, gain=0.4, sphere=True, shine=0.0, brightest=1.15)
        return relief.turn(first, n, DIRECTIONS[how])
    if kind in ROCKS:  # flat: spinning in the picture, as New look made them
        return [first.rotate(-360 * i / n, resample=Image.NEAREST) for i in range(n)]
    side = max(cw, ch)  # an item's coin, as "new" used to make it: turned at 4x, then brought down
    big = first.resize((side * 4, side * 4), Image.NEAREST)
    return [_tilt(big, i / n).filter(ImageFilter.GaussianBlur(side / 24)).resize((cw, ch), Image.LANCZOS) for i in range(n)]


def _hard(img: Image.Image) -> Image.Image:
    """A pixel is there or it isn't, as the game draws it."""
    out = img.copy()
    out.putalpha(out.getchannel("A").point(lambda a: 255 if a >= 128 else 0))
    return out


def turn_sheet(kind: str, data: bytes, how: str, strength: float | None = None) -> bytes:
    """The sheet remade turning `how` from its first frame (tumbling rows, or every frame of an
    asteroid), or a ship's headings "relit" (every pixel kept, only its light changed); "plain" is
    the ship as it is; `strength` (0..1) is how strong a ship's shine is. Raises GraphicError."""
    import relief  # numpy: only loaded when a turn is asked for

    if how not in turnable(kind):
        raise GraphicError("That graphic can't turn that way.")
    img = load_template(data)
    if _is_ship(kind):
        if img.size != SHIP_SHEET:
            raise GraphicError("A ship sheet is 360×144: 40 headings of 36×36.")
        if how == "plain":
            return encode(img)
        c, cols = shipgen.CELL, shipgen.SHEET_COLUMNS
        boxes = [(i % cols * c, i // cols * c, i % cols * c + c, i // cols * c + c) for i in range(shipgen.HEADINGS)]
        out = img.copy()
        shine = relief.SHINE if strength is None else strength
        for box, frame in zip(boxes, relief.relight([img.crop(b) for b in boxes], shine)):
            out.paste(frame, box[:2])
        return encode(out)
    sheet = SHEETS[kind]
    cw, ch = sheet.cell
    if img.width % cw or img.height % ch:
        raise GraphicError(f"That picture doesn't match the game's {cw}×{ch} frames.")
    cols, rows = img.width // cw, img.height // ch
    if kind in ROCKS:  # one turn through every drawn frame, left to right, top to bottom
        runs = [[(c, r) for r in range(rows) for c in range(cols)
                 if img.crop((c * cw, r * ch, c * cw + cw, r * ch + ch)).getchannel("A").getbbox()]]
    else:
        runs = [[(c, r) for c in range(cols)] for r in range(rows) if row_spec(kind, r).anim == "tilt"]
    out = img.copy()
    blank = Image.new("RGBA", (cw, ch), (0, 0, 0, 0))
    for cells in runs:
        if not cells:
            continue
        c0, r0 = cells[0]
        first = img.crop((c0 * cw, r0 * ch, c0 * cw + cw, r0 * ch + ch))
        if first.getchannel("A").getbbox() is None:
            continue
        for (c, r), frame in zip(cells, _turned(kind, first, len(cells), how)):
            out.paste(blank, (c * cw, r * ch))
            out.alpha_composite(frame, (c * cw, r * ch))
    return encode(out)
