"""The energy readout's digits (engyfont: ten 16x24 cells, 0 to 9) in a new number style.

The counter needs digits that read as numbers and stay steady as they change, so every digit
of a set sits in the same box: same height, baseline and width, and much the same weight.

  new     a number format drawn by code (LCD segments, round, square, pixel, dot matrix),
          shaded like the stock digits in a colour of its own. Free and instant.
  prompt  the format the description suggests, laid out as a guide picture of 0 to 9 in a
          row; PixelLab redraws it in the description's style (one paid call). Each digit is
          then cut out, fitted to the box and checked against the guide: one that no longer
          reads as its own number is not used. A 6 turned over stands in for a missing 9 (and
          the other way round); any other missing digit is the guide's own shape painted in
          the drawing's colours, so the counter always works. When fewer than seven read, all
          ten are painted, so the set stays even.
"""

import base64
import io
import math
import random

import numpy as np
import requests
from PIL import Image, ImageDraw, ImageFilter

import shipgen

CW, CH = 16, 24  # a cell
BOX = (1, 1, 14, 21)  # where a digit sits in its cell (its shadow goes right and down)
Z = 8  # code draws digits this many times larger, then brings them down

FORMATS = ("segment", "round", "square", "pixel", "dots")
# Words in a description that call for a format; anything else is drawn from the round one.
FORMAT_WORDS = {
    "segment": ("lcd", "digital", "segment", "calculator", "clock", "alarm", "seven"),
    "dots": ("dot", "matrix", "led", "scoreboard", "stadium", "marquee"),
    "pixel": ("pixel", "8-bit", "8 bit", "16-bit", "retro", "arcade", "blocky", "bitmap"),
    "square": ("square", "tech", "sci-fi", "scifi", "futuristic", "military", "stencil", "robot", "angular"),
}
LEAN_WORDS = ("italic", "slanted", "leaning", "racing", "speed", "fast")

FONT5x7 = {
    0: "01110 10001 10011 10101 11001 10001 01110", 1: "00100 01100 00100 00100 00100 00100 01110",
    2: "01110 10001 00001 00010 00100 01000 11111", 3: "11111 00010 00100 00010 00001 10001 01110",
    4: "00010 00110 01010 10010 11111 00010 00010", 5: "11111 10000 11110 00001 00001 10001 01110",
    6: "00110 01000 10000 11110 10001 10001 01110", 7: "11111 00001 00010 00100 01000 01000 01000",
    8: "01110 10001 10001 01110 10001 10001 01110", 9: "01110 10001 10001 01111 00001 00010 01100",
}
# seven segments: a top, b top right, c bottom right, d bottom, e bottom left, f top left, g middle
SEGS = {0: "abcdef", 1: "bc", 2: "abged", 3: "abgcd", 4: "fgbc", 5: "afgcd", 6: "afgedc", 7: "abc",
        8: "abcdefg", 9: "abcdfg"}


class DigitError(ValueError):
    """A message for the pilot."""


def _arc(cx, cy, rx, ry, a0, a1, n=24):
    return [(cx + rx * math.cos(math.radians(a0 + (a1 - a0) * i / n)),
             cy + ry * math.sin(math.radians(a0 + (a1 - a0) * i / n))) for i in range(n + 1)]


def _round(d):
    """Strokes of a rounded digit in a 0..1 box (y down)."""
    return {
        0: [_arc(.5, .5, .5, .5, 0, 360, 48)],
        1: [[(.2, .22), (.55, 0), (.55, 1)]],
        2: [_arc(.5, .27, .47, .27, 185, 360) + _arc(.5, .27, .47, .27, 0, 40, 6) + [(0, 1), (1, 1)]],
        3: [_arc(.48, .26, .45, .26, 200, 450), _arc(.48, .74, .5, .26, 270, 520)],
        4: [[(.72, 1), (.72, 0), (0, .7), (1, .7)]],
        5: [[(.92, 0), (.12, 0), (.06, .47)] + _arc(.48, .7, .48, .3, 230, 490)],
        6: [_arc(1.05, .55, 1.0, .55, 255, 180, 12) + _arc(.5, .7, .48, .3, 180, 540, 40)],
        7: [[(0, 0), (1, 0), (.35, 1)]],
        8: [_arc(.5, .24, .4, .24, 0, 360, 40), _arc(.5, .73, .5, .27, 0, 360, 40)],
        9: [_arc(.5, .3, .48, .3, 0, 360, 40), _arc(-.05, .45, 1.0, .55, 0, 78, 14)],
    }[d]


def _square(d):
    """Strokes of a square digit in a 0..1 box (y down)."""
    return {
        0: [[(0, 0), (1, 0), (1, 1), (0, 1), (0, 0)]], 1: [[(.25, .15), (.6, 0), (.6, 1)]],
        2: [[(0, 0), (1, 0), (1, .5), (0, .5), (0, 1), (1, 1)]], 3: [[(0, 0), (1, 0), (1, 1), (0, 1)], [(.25, .5), (1, .5)]],
        4: [[(0, 0), (0, .55), (1, .55)], [(.78, .25), (.78, 1)]], 5: [[(1, 0), (0, 0), (0, .5), (1, .5), (1, 1), (0, 1)]],
        6: [[(1, 0), (0, 0), (0, 1), (1, 1), (1, .5), (0, .5)]], 7: [[(0, 0), (1, 0), (1, 1)]],
        8: [[(0, 0), (1, 0), (1, 1), (0, 1), (0, 0)], [(0, .5), (1, .5)]], 9: [[(1, .5), (0, .5), (0, 0), (1, 0), (1, 1), (0, 1)]],
    }[d]


def shape(fmt: str, d: int, lean: float = 0.0) -> tuple[Image.Image, Image.Image]:
    """Digit d in format fmt as two 16x24 masks: (lit, ghost), ghost being the unlit segments
    or dots a display shows dimly (empty for the stroked formats)."""
    x0, y0, x1, y1 = (v * Z for v in BOX)
    lit = Image.new("L", (CW * Z, CH * Z), 0)
    ghost = Image.new("L", lit.size, 0)
    dl, dg = ImageDraw.Draw(lit), ImageDraw.Draw(ghost)
    gw, gh = x1 - x0, y1 - y0
    pen = {"segment": 0.2, "round": 0.24, "square": 0.24}.get(fmt, 0.2) * gw
    if fmt in ("pixel", "dots"):
        step = 3 * Z  # on the game's own pixel grid: 3 pixels a dot
        for r, row in enumerate(FONT5x7[d].split()):
            for c, bit in enumerate(row):
                bx, by = c * step, r * step
                draw = dl if bit == "1" else dg
                if fmt == "pixel":
                    draw.rectangle((bx, by, bx + step - (Z if c == 4 else 0), by + step), fill=255)
                else:
                    draw.rectangle((bx, by, bx + 2 * Z, by + 2 * Z), fill=255)
    elif fmt == "segment":
        t = pen * 1.05
        g = t * 0.3
        my = y0 + gh / 2

        def bar(ax, ay, bx, by):
            if ax == bx:  # upright
                return [(ax, ay + g), (ax + t / 2, ay + g + t / 2), (ax + t / 2, by - g - t / 2), (ax, by - g),
                        (ax - t / 2, by - g - t / 2), (ax - t / 2, ay + g + t / 2)]
            return [(ax + g, ay), (ax + g + t / 2, ay - t / 2), (bx - g - t / 2, ay - t / 2), (bx - g, ay),
                    (bx - g - t / 2, ay + t / 2), (ax + g + t / 2, ay + t / 2)]
        L, R, T, B = x0 + t / 2, x1 - t / 2, y0 + t / 2, y1 - t / 2
        bars = {"a": bar(L, T, R, T), "b": bar(R, T, R, my), "c": bar(R, my, R, B), "d": bar(L, B, R, B),
                "e": bar(L, my, L, B), "f": bar(L, T, L, my), "g": bar(L, my, R, my)}
        for s, pts in bars.items():
            (dl if s in SEGS[d] else dg).polygon(pts, fill=255)
    elif fmt in ("round", "square"):
        inset, sx, sy = pen / 2, gw - pen, gh - pen
        for line in (_round(d) if fmt == "round" else _square(d)):
            pts = [(x0 + inset + px * sx, y0 + inset + py * sy) for px, py in line]
            dl.line(pts, fill=255, width=max(1, round(pen)), joint="curve")
            for p in (pts[0], pts[-1]):  # round or square ends
                box = (p[0] - pen / 2, p[1] - pen / 2, p[0] + pen / 2, p[1] + pen / 2)
                (dl.ellipse if fmt == "round" else dl.rectangle)(box, fill=255)
    else:
        raise DigitError("Unknown number format.")
    if lean:  # sheared about the middle, so the box stays put
        aff = (1, lean, -lean * (y0 + gh / 2), 0, 1, 0)
        lit = lit.transform(lit.size, Image.AFFINE, aff, Image.BILINEAR)
        ghost = ghost.transform(ghost.size, Image.AFFINE, aff, Image.BILINEAR)
    down = lambda m: m.resize((CW, CH), Image.BOX).point(lambda v: 255 if v >= 110 else 0)
    lit, ghost = down(lit), down(ghost)
    return lit, Image.composite(Image.new("L", lit.size, 0), ghost, lit)


def _shade(lit: Image.Image, ghost: Image.Image, base, light, dim, shadow) -> Image.Image:
    """Shaded as the stock digits are: lit edges top left, the base colour, unlit segments
    dim, a drop shadow right and down. RGBA, see-through around it."""
    out = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    L, G, px = lit.load(), ghost.load(), out.load()
    on = lambda x, y: 0 <= x < CW and 0 <= y < CH and L[x, y]
    for y in range(CH):
        for x in range(CW):
            if L[x, y]:
                px[x, y] = (*(light if not on(x - 1, y) or not on(x, y - 1) else base), 255)
            elif G[x, y]:
                px[x, y] = (*dim, 255)
            elif on(x - 1, y - 1) or on(x - 1, y) or on(x, y - 1):
                px[x, y] = (*shadow, 255)
    return out


def _palette(hue: float):
    import colorsys
    c = lambda s, v: tuple(round(k * 255) for k in colorsys.hsv_to_rgb(hue % 1.0, s, v))
    return dict(base=c(0.52, 0.81), light=c(0.29, 1.0), dim=c(1.0, 0.3), shadow=(82, 82, 82))


def format_for(description: str) -> tuple[str, float]:
    """(format, lean) a description calls for."""
    text = description.lower().split(". another take")[0]  # a Try again's words don't change the format
    fmt = next((f for f, words in FORMAT_WORDS.items() if any(w in text for w in words)), "round")
    lean = 0.18 if fmt == "segment" else 0.0
    if any(w in text for w in LEAN_WORDS):
        lean = 0.2
    return fmt, lean


def check_template(template: Image.Image) -> None:
    if template.size != (CW * 10, CH):
        raise DigitError("The energy digits are ten 16×24 cells, 160×24 in all.")


def new_digits(template: Image.Image, rng: random.Random, fmt: str | None = None) -> Image.Image:
    """A sheet of digits in a format drawn by code, in a colour of its own."""
    check_template(template)
    fmt = fmt or rng.choice(FORMATS)
    lean = rng.choice((0.0, 0.18)) if fmt in ("segment", "round", "square") else 0.0
    colours = _palette(rng.random())
    out = Image.new("RGBA", template.size, (0, 0, 0, 0))
    for d in range(10):
        lit, ghost = shape(fmt, d, lean)
        if fmt not in ("segment", "dots"):
            ghost = Image.new("L", ghost.size, 0)
        out.alpha_composite(_shade(lit, ghost, **colours), (d * CW, 0))
    return out


# ---- restyled from a description -------------------------------------------------------------

G = 2  # the guide is drawn at twice the game's size
GAP_X, GAP_Y = 6, 8
GUIDE_SIZE = (10 * (CW * G + GAP_X) + GAP_X - 2, CH * G + 2 * GAP_Y)  # 384 x 64 (PixelLab wants /4)
GUIDE_STRENGTH = 30  # how closely PixelLab keeps to the guide: much above this it hands the guide back
DIGIT_PROMPT = (
    "the ten digits 0 1 2 3 4 5 6 7 8 9 of a video game score counter, each digit in its own "
    "place exactly as in the reference, {description}, crisp pixel art font, bold and readable"
)


def _place(d: int) -> tuple[int, int]:
    return GAP_X + d * (CW * G + GAP_X), GAP_Y


def guide(fmt: str, lean: float = 0.0) -> Image.Image:
    """The ten digits in a row, plain light grey, where PixelLab is asked to redraw them."""
    out = Image.new("RGBA", GUIDE_SIZE, (0, 0, 0, 0))
    for d in range(10):
        lit, _ = shape(fmt, d, lean)
        cell = _shade(lit, Image.new("L", lit.size, 0), base=(200, 200, 200), light=(255, 255, 255),
                      dim=(0, 0, 0), shadow=(90, 90, 90))
        cell.putalpha(lit)
        out.alpha_composite(cell.resize((CW * G, CH * G), Image.NEAREST), _place(d))
    return out


def draw(description: str, seed: int | None = None) -> Image.Image:
    """PixelLab's redrawing of the guide for `description` (one paid call). The format it was
    drawn from rides along in the picture's info, for from_drawing."""
    fmt, lean = format_for(description)
    buf = io.BytesIO()
    guide(fmt, lean).save(buf, "PNG")
    body = {
        "description": DIGIT_PROMPT.format(description=description),
        "negative_description": "letters, colons, clock, time, punctuation, extra symbols, blurry, merged digits, background",
        "image_size": {"width": GUIDE_SIZE[0], "height": GUIDE_SIZE[1]},
        "no_background": True,
        "init_image": {"type": "base64", "base64": base64.b64encode(buf.getvalue()).decode()},
        "init_image_strength": GUIDE_STRENGTH,
    }
    if seed is not None:
        body["seed"] = seed
    response = requests.post(shipgen.API_URL, headers={"Authorization": f"Bearer {shipgen._api_key()}"},
                             json=body, timeout=(10, 120))
    if response.status_code == 402:
        raise RuntimeError("PixelLab is out of credits.")
    if response.status_code == 429:
        raise RuntimeError("PixelLab is rate limited. Try again shortly.")
    if not response.ok:
        raise RuntimeError(f"PixelLab returned HTTP {response.status_code}.")
    raw = base64.b64decode(response.json()["image"]["base64"])
    with Image.open(io.BytesIO(raw), formats=("PNG",)) as source:
        img = source.convert("RGBA")
    if img.size != GUIDE_SIZE:
        img = img.resize(GUIDE_SIZE, Image.NEAREST)
    img.info["digit_format"] = f"{fmt}:{lean}"
    return img


def _fit(g: Image.Image) -> Image.Image:
    """A drawn digit in the box: the same height and baseline as the rest, centred."""
    x0, y0, x1, y1 = BOX
    h, wmax = y1 - y0, x1 - x0
    w = min(wmax, max(1, round(g.width * h / g.height)))
    small = g.resize((w, h), Image.LANCZOS)
    small.putalpha(small.getchannel("A").point(lambda v: 255 if v >= 110 else 0))
    cell = Image.new("RGBA", (CW, CH), (0, 0, 0, 0))
    cell.alpha_composite(small, (x0 + (wmax - w) // 2, y0))
    return cell


def _soft(m: Image.Image):
    a = np.asarray(m.filter(ImageFilter.GaussianBlur(1.2)), dtype=np.float32) / 255
    return a / max(1e-6, float(np.sqrt((a * a).sum())))


def likeness(cell: Image.Image, fmt: str, lean: float = 0.0) -> list[float]:
    """How much a cell looks like each of the ten guide digits (0..1; softened, so a bolder or
    thinner stroke matters less than the shape)."""
    m = _soft(cell.getchannel("A"))
    return [float((m * _soft(shape(fmt, d, lean)[0])).sum()) for d in range(10)]


def _painted(d: int, fmt: str, lean: float, drawn: list[Image.Image]) -> Image.Image:
    """The guide's shape for d, as heavy as the drawn digits, in their inside texture and
    outline colour."""
    lit, _ = shape(fmt, d, lean)
    ink = float(np.mean([(np.asarray(c)[..., 3] > 0).mean() for c in drawn])) if drawn else 0.0
    if fmt in ("round", "square") and (np.asarray(lit) > 0).mean() < 0.75 * ink:
        lit = lit.filter(ImageFilter.MaxFilter(3))  # a stroke a pixel bolder, never more
    if fmt in ("segment", "dots"):  # strokes too thin for an outline: shaded as the stock digits are
        px = np.concatenate([np.asarray(c)[np.asarray(c)[..., 3] > 0][:, :3] for c in drawn] + [np.zeros((0, 3))])
        base = np.median(px, 0) if len(px) else np.array([200.0, 200, 200])
        tone = lambda k, toward: tuple(int(max(1, min(255, round(v + (toward - v) * k)))) for v in base)
        return _shade(lit, shape(fmt, d, lean)[1], base=tone(0, 0), light=tone(0.45, 255), dim=tone(0.7, 0),
                      shadow=(82, 82, 82))
    m = np.asarray(lit) > 0
    edge = m & ~(np.asarray(lit.filter(ImageFilter.MinFilter(3))) > 0)
    tex = np.zeros((CH, CW, 3))
    have = np.zeros((CH, CW), bool)
    inner_px, edge_px = [np.zeros((0, 3))], [np.zeros((0, 3))]
    for c in drawn:
        a = np.asarray(c).astype(float)
        on = a[..., 3] > 0
        inner = np.asarray(c.getchannel("A").filter(ImageFilter.MinFilter(3))) > 0
        inner_px.append(a[inner][:, :3])
        edge_px.append(a[on & ~inner][:, :3])
        tex[inner & ~have] = a[inner & ~have][:, :3]
        have |= inner
    inner_px, edge_px = np.concatenate(inner_px), np.concatenate(edge_px)
    middle = np.median(inner_px, 0) if len(inner_px) else np.array([200.0, 200, 200])
    rim = np.median(edge_px, 0) if len(edge_px) else middle * 0.6
    tex[~have] = middle
    out = np.zeros((CH, CW, 4), np.uint8)
    out[m, :3] = np.maximum(tex[m], 1)
    out[edge, :3] = np.maximum(rim, 1)
    out[m, 3] = 255
    return Image.fromarray(out, "RGBA")


def from_drawing(picture: Image.Image, template: Image.Image) -> tuple[Image.Image, list[str]]:
    """The sheet made from PixelLab's drawing, and how each digit came: "drawn" (cut from the
    drawing), "turned" (a 6 turned over as a 9, or a 9 as a 6) or "painted" (the guide's shape
    in the drawing's colours, when the drawing's own didn't read as that digit)."""
    check_template(template)
    fmt, lean = (picture.info.get("digit_format") or "round:0").split(":")
    lean = float(lean)
    picture = picture.convert("RGBA")
    if picture.size != GUIDE_SIZE:
        picture = picture.resize(GUIDE_SIZE, Image.NEAREST)
    found: dict[int, tuple[Image.Image, float]] = {}
    seen = []  # every cut-out, read or not: their colours paint any stand-in when none reads
    for i in range(10):
        x, y = _place(i)
        slot = picture.crop((x - GAP_X // 2, y - GAP_Y // 2, x + CW * G + GAP_X // 2, y + CH * G + GAP_Y // 2))
        box = slot.getchannel("A").point(lambda a: 255 if a > 100 else 0).getbbox()
        if not box:
            continue
        # a digit stands where the guide put it, about as tall: not a colon, not two run together
        tall, wide = box[3] - box[1], box[2] - box[0]
        if tall < 0.5 * CH * G or wide > 0.95 * slot.width or abs((box[0] + box[2]) / 2 - slot.width / 2) > slot.width * 0.2:
            seen.append(_fit(slot.crop(box)))
            continue
        cell = _fit(slot.crop(box))
        seen.append(cell)
        score = likeness(cell, fmt, lean)
        best = max(range(10), key=score.__getitem__)
        second, middle = sorted(score)[-2], sorted(score)[5]
        if score[best] - middle < 0.06:
            continue  # looks as much like one digit as another: not a digit
        if score[best] < 0.88:
            continue  # not close enough to any of the ten
        if score[i] >= score[best] - 0.02:
            d = i  # a place holds its own digit unless it plainly doesn't
        elif score[best] - second >= 0.04:
            d = best  # drawn in the wrong place, but clearly this digit
        else:
            continue  # can't tell what it is: not used
        if d not in found or score[d] > found[d][1]:
            found[d] = (cell, score[d])
    drawn = [c for c, _ in found.values()] or seen
    if len(found) < 7:  # too few read: one even set in the drawing's colours beats a patchwork
        found, drawn = {}, seen
    out = Image.new("RGBA", template.size, (0, 0, 0, 0))
    how = []
    for d in range(10):
        if d in found:
            cell = found[d][0]
            how.append("drawn")
        elif {6: 9, 9: 6}.get(d) in found:
            turned = found[{6: 9, 9: 6}[d]][0].rotate(180)
            cell = _fit(turned.crop(turned.getchannel("A").getbbox()))
            how.append("turned")
        else:
            cell = _painted(d, fmt, lean, drawn)
            how.append("painted")
        out.alpha_composite(cell, (d * CW, 0))
    return out, how
