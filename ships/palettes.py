"""Palettes a prompted picture is kept to, and which pictures may guide which (New ... from a prompt).

A palette is a list of RGB colours; snap() moves every drawn pixel of a picture to one of them:

  default    the game's own colours: the stock ships' (style-refs.png) and the sheet being replaced
  reference  the colours of the reference picture the pilot chose
  <name>     one of NAMED, a few shaded ramps each

Named schemes recolour the drawing, so a pixel goes to the palette colour of about the same
lightness first (shading survives a blue ship turned ember); the game's and the reference's
colours are broad, so there a pixel goes to the nearest colour.

Pure black is see-through in the game, so no palette colour is pure black.
"""

from pathlib import Path

import numpy as np
from PIL import Image

STYLE_REFS = Path(__file__).with_name("foundation_ships") / "style-refs.png"

# A few hand-picked keys per scheme; each becomes a ramp from dark to light (ramp()).
NAMED_KEYS: dict[str, list[tuple[int, int, int]]] = {
    "ember": [(200, 40, 24), (240, 120, 24), (250, 210, 80), (90, 70, 64)],
    "ice": [(40, 110, 200), (120, 200, 240), (220, 240, 255), (110, 120, 150)],
    "toxic": [(60, 180, 40), (180, 240, 60), (120, 60, 160), (70, 80, 70)],
    "royal": [(110, 50, 170), (230, 180, 60), (60, 80, 180), (200, 200, 220)],
    "desert": [(190, 150, 90), (140, 90, 50), (230, 210, 160), (100, 110, 80)],
    "steel": [(120, 130, 145), (180, 190, 200), (60, 70, 85), (220, 60, 50)],
    "neon": [(255, 40, 200), (40, 230, 255), (250, 250, 90), (60, 40, 90)],
}
NAMES = ("default", "reference", *NAMED_KEYS)
MIN_LEVEL = 8  # darkest channel value a palette colour keeps (pure black would be see-through)


def ramp(key: tuple[int, int, int], steps: int = 6) -> list[tuple[int, int, int]]:
    """`key` shaded from near-black to near-white in `steps` colours (the key itself in the middle)."""
    out = []
    for i in range(steps):
        t = i / (steps - 1)  # 0 dark .. 1 light; the key sits at about 0.55
        if t < 0.55:
            k = 0.25 + 0.75 * t / 0.55
            c = tuple(v * k for v in key)
        else:
            k = (t - 0.55) / 0.45 * 0.7
            c = tuple(v + (255 - v) * k for v in key)
        out.append(tuple(max(MIN_LEVEL, min(255, round(v))) for v in c))
    return out


NAMED: dict[str, list[tuple[int, int, int]]] = {
    name: [c for key in keys for c in ramp(key)] for name, keys in NAMED_KEYS.items()
}


def colours_of(img: Image.Image, count: int = 24) -> list[tuple[int, int, int]]:
    """The `count` (at most) colours that best stand for the drawn pixels of `img`."""
    rgba = np.asarray(img.convert("RGBA"))
    drawn = rgba[..., 3] >= 128
    pixels = rgba[drawn][:, :3]
    pixels = pixels[pixels.max(axis=1) > 0]  # pure black is the background
    if not len(pixels):
        return []
    strip = Image.fromarray(pixels.reshape(1, -1, 3).astype(np.uint8), "RGB")
    used = {tuple(int(v) for v in p) for p in np.unique(pixels, axis=0)}
    if len(used) <= count:
        colours = sorted(used)
    else:
        # The picture's own colours that stand for each of `count` groups (not the groups' averages).
        q = strip.quantize(colors=count, method=Image.Quantize.MEDIANCUT)
        flat = q.getpalette()[: 3 * count]
        own = np.array(sorted(used), dtype=np.float32)
        colours = set()
        for i in range(0, len(flat), 3):
            d = ((own - np.array(flat[i:i + 3], dtype=np.float32)) ** 2).sum(axis=1)
            colours.add(tuple(int(v) for v in own[d.argmin()]))
        colours = sorted(colours)
    return [tuple(max(MIN_LEVEL, v) for v in c) if max(c) < MIN_LEVEL else c for c in colours]


def game_colours(template: Image.Image | None = None, count: int = 48) -> list[tuple[int, int, int]]:
    """The game's own colours: the stock ships', with the sheet being replaced (its stock look) when given."""
    with Image.open(STYLE_REFS) as refs:
        parts = [refs.convert("RGBA")]
    if template is not None:
        parts.append(template.convert("RGBA"))
    width = sum(p.width for p in parts)
    both = Image.new("RGBA", (width, max(p.height for p in parts)), (0, 0, 0, 0))
    x = 0
    for p in parts:
        both.alpha_composite(p, (x, 0))
        x += p.width
    return colours_of(both, count)


def resolve(name, *, reference: Image.Image | None = None, template: Image.Image | None = None):
    """The colours for palette `name` (None or "": no palette, the drawing as it came).

    Returns (colours, by_light): by_light is whether snap() keeps lightness first (named schemes).
    Raises ValueError for an unknown palette, or "reference" without a reference picture.
    """
    if name in (None, "", "none"):
        return None, False
    if name == "default":
        return game_colours(template), False
    if name == "reference":
        if reference is None:
            raise ValueError("Choose a reference to take its colours.")
        colours = colours_of(reference, 24)
        if not colours:
            raise ValueError("That reference has no colours to take.")
        return colours, False
    if name in NAMED:
        return NAMED[name], True
    raise ValueError("Unknown palette.")


def _luma(rgb: np.ndarray) -> np.ndarray:
    return rgb[..., 0] * 0.3 + rgb[..., 1] * 0.59 + rgb[..., 2] * 0.11


def snap(img: Image.Image, colours, by_light: bool = False) -> Image.Image:
    """`img` with every drawn pixel moved to one of `colours`: hard-edged, as the game's art is (a pixel
    at least faintly drawn is solid, the rest see-through), so no blend leaves the palette."""
    if not colours:
        return img
    rgba = np.asarray(img.convert("RGBA")).astype(np.float32)
    rgb = rgba[..., :3]
    pal = np.asarray(colours, dtype=np.float32)  # (n, 3)
    drawn = (rgba[..., 3] >= 40) & (rgb.max(axis=-1) > 0)
    px = rgb[drawn]  # (m, 3)
    if not len(px):
        return Image.new("RGBA", img.size, (0, 0, 0, 0))
    diff = px[:, None, :] - pal[None, :, :]
    dist = (diff * diff * np.array([0.3, 0.59, 0.11], dtype=np.float32) * 3).sum(axis=-1)
    if by_light:
        # Lightness first: a recolour keeps the drawing's shading; colour only breaks ties.
        dl = _luma(px)[:, None] - _luma(pal)[None, :]
        dist = dist * 0.15 + dl * dl * 4
    pick = pal[dist.argmin(axis=1)]
    out = np.zeros_like(rgba)
    out[..., :3][drawn] = pick
    out[..., 3][drawn] = 255
    return Image.fromarray(out.round().clip(0, 255).astype(np.uint8), "RGBA").copy()  # writable


# ---- which pictures may guide which --------------------------------------------------------------
# Sprites (ships, weapons, items, map objects) guide one another; effects take effects and sprites;
# the goal and wall tiles take tiles and sprites. Fonts, digits, HUD sheets, palettes and tilesets
# take no reference.
SPRITES = frozenset({
    "ship", "bullets", "bombs", "mines", "shrapnel", "prizes", "powerb", "flag", "shield", "super",
    "warppnt", "over1", "over2", "over3", "over4", "over5",
})
EFFECTS = frozenset({"explode0", "explode1", "explode2", "empburst", "warp", "repel", "rocket", "exhaust"})
TILES = frozenset({"goal", "wall"})


def guided_by(kind: str) -> frozenset[str]:
    """The kinds of picture that may be the reference for a new `kind` (empty: none)."""
    if kind in SPRITES:
        return SPRITES
    if kind in EFFECTS:
        return EFFECTS | SPRITES
    if kind in TILES:
        return TILES | SPRITES
    return frozenset()
