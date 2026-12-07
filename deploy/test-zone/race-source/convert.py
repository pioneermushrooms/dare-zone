#!/usr/bin/env python3
"""Rebuild the Witch Doom race map (by ZiGNoTZaG) as a SubSpace .lvl.

The map survives only as a render at one pixel per tile (WitchDoomRace.png,
from zignotzag.net). This turns it back into tiles, with the Witch Doom
tileset (arctos_Zg.bmp) embedded at the front of the .lvl as classic maps do,
then renders the .lvl back to one pixel per tile and counts the pixels that
differ from the source.

    python3 convert.py                       # writes ../arenas/race/race.lvl
    python3 convert.py --check-only ../arenas/race/race.lvl

Needs Pillow (pip install pillow). See ../arenas/race/README.md.

Colours in the render (five, exact):
    black   (0,0,0)        empty space
    grey    (192,192,192)  wall               -> WALL_TILE / DOT_TILE
    cyan    (0,255,255)    decoration         -> fly-under tile (non-solid)
    green   (0,255,0)      start/finish bars  -> safe zone, tile 171 (non-solid)
    blue    (0,0,255)      doors              -> door tiles 162 / 166
The render-back uses the same colours by tile class, so a perfect conversion
has no mismatches.
"""

import argparse
import os
import struct
import sys

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
SIZE = 1024

BLACK, GREY, CYAN, GREEN, BLUE = (0, 0, 0), (192, 192, 192), (0, 255, 255), (0, 255, 0), (0, 0, 255)

# Tiles, from the standard tileset layout (19 x 10 tiles of 16 px).
WALL_TILE = 23      # grey plate with a bolt: walls and lines
DOT_TILE = 2        # small framed red gem: lone wall pixels (the starfields)
FLYUNDER_TILE = 183  # dotted blue plate: cyan decorations, drawn under ships
DOOR_V, DOOR_H = 162, 166
SAFE_TILE = 171


def tile_colour(t):
    if t == 0:
        return BLACK
    if 1 <= t <= 161:
        return GREY
    if 162 <= t <= 169:
        return BLUE
    if t == 171:
        return GREEN
    if 172 <= t <= 190:
        return CYAN
    raise ValueError(f"tile {t} has no colour in the render")


def find_origin(img):
    """The map origin in the render. Content must fit a 1024x1024 window; the
    render's spare rows and columns are black. Where several origins fit, the
    hub decides: its west and east doors (blue, x=345 and x=679 at origin 0)
    sit symmetric about tile 512, which only origin x=0 gives."""
    w, h = img.size
    px = img.load()
    xs = [x for x in range(w) if any(px[x, y] != BLACK for y in range(h))]
    ys = [y for y in range(h) if any(px[x, y] != BLACK for x in range(w))]
    ox_range = range(max(0, xs[-1] - (SIZE - 1)), min(xs[0], w - SIZE) + 1)
    oy_range = range(max(0, ys[-1] - (SIZE - 1)), min(ys[0], h - SIZE) + 1)
    if not ox_range or not oy_range:
        sys.exit("render content does not fit a 1024x1024 map")
    # Hub symmetry: the vertical door lines nearest the middle row band.
    doors = sorted({x for x in range(w) for y in range(440, 470) if px[x, y] == BLUE})
    best = None
    for ox in ox_range:
        score = abs((doors[0] - ox) + (doors[-1] - ox) - SIZE) if len(doors) >= 2 else 0
        if best is None or score < best[0]:
            best = (score, ox)
    return best[1], oy_range[0], (xs[0], xs[-1], ys[0], ys[-1]), ox_range, oy_range


def convert(img, ox, oy):
    px = img.load()

    def colour(x, y):
        if 0 <= x < SIZE and 0 <= y < SIZE:
            return px[ox + x, oy + y]
        return BLACK

    tiles = {}
    unknown = 0
    for y in range(SIZE):
        for x in range(SIZE):
            c = colour(x, y)
            if c == BLACK:
                continue
            if c == GREY:
                lone = all(colour(x + dx, y + dy) != GREY
                           for dx in (-1, 0, 1) for dy in (-1, 0, 1) if dx or dy)
                t = DOT_TILE if lone else WALL_TILE
            elif c == CYAN:
                t = FLYUNDER_TILE
            elif c == GREEN:
                t = SAFE_TILE
            elif c == BLUE:
                t = DOOR_V if BLUE in (colour(x, y - 1), colour(x, y + 1)) else DOOR_H
            else:
                unknown += 1
                continue
            tiles[(x, y)] = t
    if unknown:
        sys.exit(f"{unknown} pixels of an unexpected colour")
    return tiles


def write_lvl(path, tiles, tileset_bytes):
    with open(path, "wb") as f:
        f.write(tileset_bytes)
        for (x, y), t in sorted(tiles.items(), key=lambda kv: (kv[0][1], kv[0][0])):
            f.write(struct.pack("<I", x | (y << 12) | (t << 24)))


def read_lvl(path):
    data = open(path, "rb").read()
    off = 0
    if data[:2] == b"BM":
        off = struct.unpack_from("<I", data, 2)[0]
    if (len(data) - off) % 4:
        sys.exit(f"{path}: tile data is not a whole number of records")
    tiles = {}
    for i in range(off, len(data), 4):
        v = struct.unpack_from("<I", data, i)[0]
        x, y, t = v & 0xFFF, (v >> 12) & 0xFFF, v >> 24
        if x >= SIZE or y >= SIZE:
            sys.exit(f"{path}: tile outside the map at {x},{y}")
        tiles[(x, y)] = t
    return tiles, off


def render(tiles):
    out = Image.new("RGB", (SIZE, SIZE), BLACK)
    px = out.load()
    for (x, y), t in tiles.items():
        px[x, y] = tile_colour(t)
    return out


def mismatches(img, ox, oy, back):
    """Pixels that differ between the source render and the render-back, over
    the whole source image (spare border pixels must be black)."""
    src = img.load()
    bp = back.load()
    w, h = img.size
    n = 0
    for y in range(h):
        for x in range(w):
            mx, my = x - ox, y - oy
            want = bp[mx, my] if 0 <= mx < SIZE and 0 <= my < SIZE else BLACK
            if src[x, y] != want:
                n += 1
    return n


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--render", default=os.path.join(HERE, "WitchDoomRace.png"))
    ap.add_argument("--tileset", default=os.path.join(HERE, "arctos_Zg.bmp"))
    ap.add_argument("--out", default=os.path.join(HERE, "..", "arenas", "race", "race.lvl"))
    ap.add_argument("--back", help="also save the render-back PNG here")
    ap.add_argument("--check-only", metavar="LVL", help="only render LVL back and diff it")
    args = ap.parse_args()

    img = Image.open(args.render).convert("RGB")
    ox, oy, bbox, oxr, oyr = find_origin(img)
    print(f"render {img.size[0]}x{img.size[1]}, content x {bbox[0]}..{bbox[1]} y {bbox[2]}..{bbox[3]}")
    print(f"origins that fit: x {list(oxr)}, y {list(oyr)}; chosen {ox},{oy}")

    if args.check_only:
        tiles, off = read_lvl(args.check_only)
    else:
        tileset = open(args.tileset, "rb").read()
        if tileset[:2] != b"BM" or struct.unpack_from("<I", tileset, 2)[0] != len(tileset):
            sys.exit("tileset is not a BMP whose header gives its own size")
        bpp = struct.unpack_from("<H", tileset, 28)[0]
        w, h = struct.unpack_from("<ii", tileset, 18)
        if (w, abs(h), bpp) != (304, 160, 8):
            sys.exit(f"tileset is {w}x{h} at {bpp} bpp, not 304x160 at 8")
        tiles = convert(img, ox, oy)
        write_lvl(args.out, tiles, tileset)
        tiles, off = read_lvl(args.out)  # check what was written, not what was meant
        print(f"wrote {args.out}: {off} bytes of tileset, {len(tiles)} tiles")

    counts = {}
    for t in tiles.values():
        counts[t] = counts.get(t, 0) + 1
    print("tiles by number:", dict(sorted(counts.items())))
    back = render(tiles)
    if args.back:
        back.save(args.back)
    n = mismatches(img, ox, oy, back)
    print(f"mismatched pixels against the source render: {n}")
    sys.exit(1 if n else 0)


if __name__ == "__main__":
    main()
