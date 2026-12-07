#!/usr/bin/env python3
"""Time Trial gates for the Witch Doom race map, traced from race.lvl.

Each course (West, East, South) leaves the junction room beside the hub
through its START bar and comes back through its FINISH bar. This finds the
route between them through the map (the junction room shut off, so it goes
the long way round), keeping to the middle of the corridors, and puts a
checkpoint gate every SPACING tiles along it. It prints the `race` entry for
oss-client's examples/time-trial/scripts/courses.lua and, with --draw, a PNG
of the routes and gates over the render.

    python3 courses.py [--lvl ../arenas/race/race.lvl] [--draw routes.png]

Needs Pillow. Coordinates out are world pixels (16 to a tile).
"""

import argparse
import heapq
import math
import os
import struct
import sys

from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
SIZE = 1024
SPACING = 150           # tiles of route between checkpoint gates
MIN_R, MAX_R = 48, 160  # checkpoint radius bounds, pixels

# The bars, as found in the render (green, inclusive tile boxes), and the side
# the course is on: (dx, dy) pointing away from the junction room.
COURSES = [
    ("West", (227, 519, 261, 524), (0, 1), (229, 431, 246, 433), (0, -1)),
    ("East", (763, 400, 797, 404), (0, -1), (778, 491, 795, 493), (0, 1)),
    ("South", (592, 562, 597, 599), (1, 0), (418, 572, 420, 580), (-1, 0)),
]


def read_lvl(path):
    data = open(path, "rb").read()
    off = struct.unpack_from("<I", data, 2)[0] if data[:2] == b"BM" else 0
    solid = bytearray(SIZE * SIZE)
    for i in range(off, len(data), 4):
        v = struct.unpack_from("<I", data, i)[0]
        x, y, t = v & 0xFFF, (v >> 12) & 0xFFF, v >> 24
        # Walls block. Doors are open (Door:DoorMode = 0); safe zone and
        # fly-under tiles don't block.
        if 1 <= t <= 161:
            solid[y * SIZE + x] = 1
    return solid


def clearance(solid):
    """Chebyshev distance in tiles to the nearest wall (the map edge counts)."""
    INF = 1 << 20
    d = [INF] * (SIZE * SIZE)
    q = []
    for i in range(SIZE * SIZE):
        x, y = i % SIZE, i // SIZE
        if solid[i]:
            d[i] = 0
            q.append(i)
        elif x in (0, SIZE - 1) or y in (0, SIZE - 1):
            d[i] = 1
            q.append(i)
    head = 0
    while head < len(q):
        i = q[head]
        head += 1
        x, y = i % SIZE, i // SIZE
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                nx, ny = x + dx, y + dy
                if 0 <= nx < SIZE and 0 <= ny < SIZE:
                    j = ny * SIZE + nx
                    if d[j] > d[i] + 1:
                        d[j] = d[i] + 1
                        q.append(j)
    return d


def bar_line(solid, box):
    """The bar's tiles, extended along its length to the walls either side."""
    x0, y0, x1, y1 = box
    out = set()
    if x1 - x0 >= y1 - y0:  # horizontal bar
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                out.add((x, y))
            for step, x in ((-1, x0 - 1), (1, x1 + 1)):
                while 0 <= x < SIZE and not solid[y * SIZE + x]:
                    out.add((x, y))
                    x += step
    else:
        for x in range(x0, x1 + 1):
            for y in range(y0, y1 + 1):
                out.add((x, y))
            for step, y in ((-1, y0 - 1), (1, y1 + 1)):
                while 0 <= y < SIZE and not solid[y * SIZE + x]:
                    out.add((x, y))
                    y += step
    return out


def outside(box, side, k):
    x0, y0, x1, y1 = box
    cx, cy = (x0 + x1) // 2, (y0 + y1) // 2
    dx, dy = side
    if dx:
        return (x1 + k if dx > 0 else x0 - k), cy
    return cx, (y1 + k if dy > 0 else y0 - k)


def route(solid, clear, blocked, a, b):
    """Cheapest path a -> b, costs rising near walls so it keeps to the middle."""
    start, goal = a[1] * SIZE + a[0], b[1] * SIZE + b[0]
    for p, i in ((a, start), (b, goal)):
        if solid[i] or i in blocked:
            sys.exit(f"route end {p} is blocked")
    dist = {start: 0.0}
    prev = {}
    pq = [(0.0, start)]
    while pq:
        dcur, i = heapq.heappop(pq)
        if i == goal:
            break
        if dcur > dist.get(i, math.inf):
            continue
        x, y = i % SIZE, i // SIZE
        for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)):
            nx, ny = x + dx, y + dy
            if not (0 <= nx < SIZE and 0 <= ny < SIZE):
                continue
            j = ny * SIZE + nx
            if solid[j] or j in blocked:
                continue
            if dx and dy and (solid[y * SIZE + nx] or solid[ny * SIZE + x]):
                continue  # no squeezing between diagonal walls
            step = 1.0 + 6.0 / max(clear[j], 1)
            nd = dcur + step * (1.4142 if dx and dy else 1.0)
            if nd < dist.get(j, math.inf):
                dist[j] = nd
                prev[j] = i
                heapq.heappush(pq, (nd, j))
    if goal not in prev:
        sys.exit(f"no route from {a} to {b}")
    path = [goal]
    while path[-1] != start:
        path.append(prev[path[-1]])
    path.reverse()
    return [(i % SIZE, i // SIZE) for i in path]


def gate_at(clear, x, y):
    r = max(MIN_R, min(MAX_R, clear[y * SIZE + x] * 16 - 8))
    return (x * 16 + 8, y * 16 + 8, r)


def bar_gate(solid, box, side):
    """A gate just outside a bar, as wide as the bar, its centre pushed out by
    half its radius so it reaches less far back into the junction room."""
    x0, y0, x1, y1 = box
    half = (max(x1 - x0, y1 - y0) + 1) / 2
    r = int(min(half * 16, 300))
    cx, cy = (x0 + x1 + 1) * 8, (y0 + y1 + 1) * 8
    dx, dy = side
    if dx:
        cx = ((x1 + 1) * 16 if dx > 0 else x0 * 16) + dx * (r // 2)
    else:
        cy = ((y1 + 1) * 16 if dy > 0 else y0 * 16) + dy * (r // 2)
    if solid[(cy // 16) * SIZE + cx // 16]:
        sys.exit(f"bar gate at {cx},{cy} is in a wall")
    return (cx, cy, r)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--lvl", default=os.path.join(HERE, "..", "arenas", "race", "race.lvl"))
    ap.add_argument("--render", default=os.path.join(HERE, "WitchDoomRace.png"))
    ap.add_argument("--draw", help="save a PNG of the routes and gates over the render")
    args = ap.parse_args()

    solid = read_lvl(args.lvl)
    clear = clearance(solid)
    out, drawn = [], []
    for name, sbox, sside, fbox, fside in COURSES:
        blocked = {y * SIZE + x for x, y in bar_line(solid, sbox) | bar_line(solid, fbox)}
        path = route(solid, clear, blocked, outside(sbox, sside, 2), outside(fbox, fside, 2))
        gates = [bar_gate(solid, sbox, sside)]
        n = len(path)
        count = max(2, round(n / SPACING))
        for k in range(1, count):
            x, y = path[k * n // count]
            gates.append(gate_at(clear, x, y))
        finish = bar_gate(solid, fbox, fside)
        out.append((name, gates, finish))
        drawn.append((path, gates, finish))
        print(f"-- {name}: route {n} tiles, {len(gates) - 1} checkpoints", file=sys.stderr)

    print("  race = {")
    for name, gates, finish in out:
        print("    {")
        print(f"      name = 'Witch Doom {name}',")
        print("      gates = {")
        for g in gates:
            print(f"        {{ {g[0]}, {g[1]}, {g[2]} }},")
        print("      },")
        print(f"      finish = {{ {finish[0]}, {finish[1]}, {finish[2]} }},")
        print("    },")
    print("  },")

    if args.draw:
        img = Image.open(args.render).convert("RGB")
        d = ImageDraw.Draw(img)
        for (path, gates, finish), col in zip(drawn, [(255, 80, 80), (255, 200, 0), (255, 0, 255)]):
            d.line(path, fill=col, width=1)
            for i, (x, y, r) in enumerate(gates + [finish]):
                cx, cy, rr = x / 16, y / 16, r / 16
                ring = (0, 255, 0) if i == 0 else (255, 255, 255)
                d.ellipse((cx - rr, cy - rr, cx + rr, cy + rr), outline=ring)
        img.save(args.draw)


if __name__ == "__main__":
    main()
