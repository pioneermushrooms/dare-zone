"""Palettes a prompted picture is kept to, and which pictures may guide which (New ... from a prompt).

A palette is a list of RGB colours; snap() moves every drawn pixel of a picture to one of them:

  default    the game's own palette: every colour the game's stock art uses (GAME, 544 of them: its reds,
             blues, greens...), with the sheet being replaced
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

# Every colour the game's stock graphics use (src/Dare.Arenas/Web/gfx/*.bm2, black left out), as RRGGBB:
#   used = set(); for f in gfx/*.bm2: used |= colours of Image.open(f).convert("RGB")
# It is thin on cyan and bright green, as the game's art is.
GAME_HEX = (
    "001200002b00004f00006700008f00009e0001b10101ca0102110204040b071d01082900084a310a170a0a190a0a1a0a"
    "0a2a0a0a3f0a0a4f0a0a620a0b0b0b0b0b0c0b790b0f050010101c104239121312122212124f1215721515a615162216"
    "162e16163f16166716170606170e2717172a175a171839101852181929191b1a1c1b4e1b1c130f1c1c141c1c351e1400"
    "1f00001f0e0e1f162f21003921005221101021183121216321217321312121522122223e23222223231b23232e253f25"
    "261d36262a24264f26266a26267526271616272749275e27278327278d27281a0129009429294a295a21296b2929a229"
    "2a2a2a2a2a2c2b1a002b2b232b2b3e2c22132c2c532d362d2e1d1d2f00002f0e0e2f1b1b30010131006331007b312918"
    "31297b31312931313f31315631316331395231398c322001322510322a2732323232743233220033323133332b33334a"
    "353e35354a35373765385f383900843931203939393939633939733939b5393a3b394239397339398429398839399439"
    "3a3a3a3b16163b3b333b3b513d2a0e3da73d3e04013e713e3f2d0e402e2e4040754127004139284141414210c642293a"
    "42414142423a42424242425642425a42426742426b42427b4242bd4242de429439440a0a44282244362347392e483204"
    "48402f48485c4848844a004a4a00634a00944a08844a21734a29944a29a54a31424a395a4a42314a4a424a4a6b4a4a7b"
    "4a52b54aad424b36174b44414b4b4a4b4b4b4b4b774c33334c4c444d2d044e16014e4e664e824e4f02024f1a17506150"
    "5138495139055151925200525200a552181852297b5249415252105252525252765252845252d65252ff526b29529442"
    "533a3a53515153a753545487562c3556412557282557579d585050593f3e5950485951405959715a42085a5a185a5a5a"
    "5a5a945a5c5a5ace4a5b5b5b5d333c5d44445e40005f410a5f41165f5f7b5f855f604e326159596161ad625951625a49"
    "630000630073631312631f016321006321b563294263394263429c634a4a634a7b635a52635a8c635a94635d5b63639c"
    "6363a56363ce6363ff64211a644b4b646463653300655c3b6565a1660a08664d22666687684b166a62626b4b036b6352"
    "6b63636b6b7b6b6ba56b6bb86b73ce6bce636bde5a6d534e6d554c6d6a6a6d946d6e6544725110727290731800733910"
    "733e177342ad736b5a7373737373ad7373b573843973943173ff63747271755c64756c4b7575bf765e55770202771d03"
    "771e1977561e7853007a5f307a66557a7a997b00737b18217b42427b42ad7b4a737b560e7b635a7b73737b737b7b7b7b"
    "7b7bc67b84217b8c737ba5427bb5427bb56b7c636b7c7b7a7c7ccf7d25257d3e3e7e3b01825f20828282835d0e842929"
    "8442d6844ac6845208845a298463ad846b73847b5a8484848484ce8616158659018703028803038989e18c73738c84ad"
    "8c8c8c8d1f008d60008f650f8f661f8f7d7d901513904007916e3291919194630894635a946b7394737b948c84949494"
    "9494d694b542960c06970000986b049c394a9c52de9c63a59c6bc69c84189c8c6b9c94949c9c8c9c9c9c9c9ce79cf77b"
    "9e52049f711aa02f03a05d0ca12b2aa37104a52129a52900a54231a56b08a58442a59c7ba5a584a5a5a5a5a5e7a5a5ff"
    "a5b531a5f7a5a6813aa68c52a70000a70e08a74208a87918aa7705ab4a3ead5f09ad63c6ad6bf7ad7310ad8c63ad9c21"
    "adad94adada5adadadadb5adadc639b57a07b57b10b58484b584efb59442b59ce7b5a573b5ad94b5adadb5b5ffb5ce7b"
    "b5ceb5b71313b78216b80000b84108b92a03bc5d0ebc7014bc8725bd4208bd6b73bd6f13bdb5b5bdbdd6bdf763bf8509"
    "c1903ac28816c6c6c6c6c6f7c6e7bdc99626cb8f11cd130ace0808ce2921ce2939ce5a4ace6339ce8c4ace9408ce94ff"
    "cece31cececececef7cf5b0ed30000d53224d63942d69818d6b573d6e739d88818d89d25d93609d9af44db7516db8438"
    "de3108de8439dead42e1ac2de5a120e60000e78484e7b521e7c629e7e7ffe7f7dee9110cee6818eebf41ef6373ef6b18"
    "efab24efad21efb5b5efbd42efc6c6efce84efe7ceefeffff1b32af68f1ef70303f76352f7737bf78c18f7b529f7dead"
    "f9380af9bb2cfdc632fdd15bfedd84fee8adff3908ff394aff7394ff7b7bff8452ff8c9cffa542ffb584ffb5b5ffbd29"
    "ffc631ffce63ffceceffd65affd6a5ffde84ffdedeffe721ffe79cffe7bdffefadfff4d6fff7d6fff7deffff39ffffff"
)
GAME: list[tuple[int, int, int]] = [tuple(int(h[i + k:i + k + 2], 16) for k in (0, 2, 4))
                                    for h in ["".join(GAME_HEX)] for i in range(0, len(h), 6)]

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


def game_colours(template: Image.Image | None = None) -> list[tuple[int, int, int]]:
    """The game's own palette (GAME), with the colours of the sheet being replaced when given (a pilot's own)."""
    if template is None:
        return list(GAME)
    return sorted(set(GAME) | set(colours_of(template, 64)))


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


def shape_only(img: Image.Image) -> Image.Image:
    """A reference without its colours (its lightness kept): what a drawing starts from when the description,
    not the reference, says the colours. With the reference's colours as the palette, it's sent as it is."""
    rgba = img.convert("RGBA")
    grey = rgba.convert("L").convert("RGBA")
    grey.putalpha(rgba.getchannel("A"))
    return grey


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
    weights = np.array([0.3, 0.59, 0.11], dtype=np.float32) * 3
    pick = np.empty_like(px)
    for i in range(0, len(px), 2048):  # in chunks: the game's palette is 544 colours
        chunk = px[i:i + 2048]
        diff = chunk[:, None, :] - pal[None, :, :]
        dist = (diff * diff * weights).sum(axis=-1)
        if by_light:
            # Lightness first: a recolour keeps the drawing's shading; colour only breaks ties.
            dl = _luma(chunk)[:, None] - _luma(pal)[None, :]
            dist = dist * 0.15 + dl * dl * 4
        pick[i:i + 2048] = pal[dist.argmin(axis=1)]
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
