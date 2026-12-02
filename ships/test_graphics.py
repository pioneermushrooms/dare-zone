"""Run: python3 -m unittest test_graphics (needs Pillow and numpy). Uses the stock sheets the arena editor ships."""

import base64
import io
import os
import unittest
from unittest import mock

from PIL import Image, ImageDraw

import graphics
import service

GFX = os.path.join(os.path.dirname(__file__), "..", "src", "Dare.Arenas", "Web", "gfx")


def stock(name: str) -> bytes:
    with open(os.path.join(GFX, name + ".bm2"), "rb") as f:
        return f.read()


def size(png: bytes) -> tuple[int, int]:
    with Image.open(io.BytesIO(png)) as im:
        return im.size


class Generators(unittest.TestCase):
    def test_every_mode_keeps_the_sheet_size(self):
        for kind in list(graphics.SPRITES) + list(graphics.BURSTS) + ["gradient"]:
            for mode in ["recolor", "new"]:
                if mode == "new" and not (graphics.SHEETS.get(kind) and graphics.SHEETS[kind].body or kind in graphics.BURSTS):
                    continue
                with self.subTest(kind=kind, mode=mode):
                    png = graphics.generate(kind, mode, stock(kind), seed=3)
                    self.assertEqual(size(png), size(stock(kind)))

    def test_black_is_see_through_and_sprites_draw(self):
        with Image.open(io.BytesIO(graphics.generate("bombs", "new", stock("bombs"), seed=5))) as im:
            im = im.convert("RGBA")
            first = im.crop((0, 0, 16, 16))
            self.assertIsNotNone(first.getchannel("A").getbbox(), "frame 0 of level 1 draws")
            for r, g, b, a in im.getdata():
                self.assertTrue(a == 0 or (r, g, b) != (0, 0, 0))

    def test_new_keeps_each_row_its_colour(self):
        tpl = graphics.load_template(stock("bombs"))
        out = graphics.load_template(graphics.generate("bombs", "new", stock("bombs"), seed=9))
        for row in range(3):
            a = graphics._hue_of(tpl, (0, row * 16, 160, row * 16 + 16))
            b = graphics._hue_of(out, (0, row * 16, 160, row * 16 + 16))
            if a is not None and b is not None:
                self.assertLess(min(abs(a - b), 1 - abs(a - b)), 0.08)

    def test_prompt_animates_the_drawing(self):
        sprite = Image.new("RGBA", (40, 40), (0, 0, 0, 0))
        sprite.paste((220, 40, 40, 255), (10, 4, 30, 36))
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=sprite):
            png = graphics.generate("prizes", "prompt", stock("prizes"), prompt="a red gem", seed=1)
        self.assertEqual(size(png), (160, 16))

    def test_a_weapon_prompt_is_briefed_as_that_weapon(self):
        sprite = Image.new("RGBA", (40, 40), (0, 0, 0, 0))
        sprite.paste((40, 220, 40, 255), (12, 12, 28, 28))
        for kind, word in (("bombs", "projectile"), ("mines", "floats"), ("bullets", "projectile"), ("shrapnel", "fragment")):
            with mock.patch.object(graphics, "pixel_lab_sprite", return_value=sprite) as drawn:
                png = graphics.generate(kind, "prompt", stock(kind), prompt="green plasma", seed=2)
            description = drawn.call_args.args[0]
            self.assertTrue(description.startswith("green plasma"), description)
            self.assertIn(word, description)
            # the brief gives shape and size only: the pilot's words decide colour and style
            for colour_word in ("glow", "core", "bright", "colour"):
                self.assertNotIn(colour_word, graphics.BRIEFS[kind])
            self.assertIn("colours, materials and style as described", description)
            self.assertEqual(drawn.call_args.kwargs["px"], max(graphics.SPRITES[kind][:2]))
            self.assertEqual(size(png), size(stock(kind)), kind)  # the stock layout, so the game reads it
        self.assertEqual(graphics.sprite_description("gradient", "a red gem"), "a red gem")

    def test_service_refuses_clearly(self):
        with self.assertRaises(service.Refused):
            service.graphic({"kind": "bombs", "mode": "new", "template": ""})
        with self.assertRaises(service.Refused):
            service.graphic({"kind": "over2", "mode": "new", "template": base64.b64encode(stock("over2")).decode()})
        with mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": ""}), self.assertRaises(service.Refused) as r:
            service.graphic({"kind": "bombs", "mode": "prompt", "prompt": "x", "template": base64.b64encode(stock("bombs")).decode()})
        self.assertEqual(r.exception.status, 503)
        ok = service.graphic({"kind": "mines", "mode": "recolor", "template": base64.b64encode(stock("mines")).decode()})
        self.assertTrue(ok["ok"])



def sheet(kind: str, mode: str = "new", seed: int = 4, sprite: Image.Image | None = None) -> Image.Image:
    with mock.patch.object(graphics, "pixel_lab_sprite", return_value=sprite):
        return graphics.load_template(graphics.generate(kind, mode, stock(kind), prompt="x", seed=seed))


def cell(img: Image.Image, kind: str, row: int, col: int) -> Image.Image:
    cw, ch, _ = graphics.SPRITES[kind]
    return img.crop((col * cw, row * ch, col * cw + cw, row * ch + ch))


def frame(img: Image.Image, side: int, i: int) -> Image.Image:
    cols = img.width // side
    return img.crop((i % cols * side, i // cols * side, i % cols * side + side, i // cols * side + side))


def width(img: Image.Image) -> int:
    box = img.getchannel("A").getbbox()
    return 0 if box is None else box[2] - box[0]


def ink(img: Image.Image) -> int:
    return sum(1 for a in img.getchannel("A").getdata() if a)


def light(img: Image.Image) -> int:
    """All the light in a frame (black is see-through in the game: fading is darkening)."""
    return round(sum(0.3 * px[0] + 0.59 * px[1] + 0.11 * px[2] for px in img.getdata() if px[3]))


def holes(img: Image.Image) -> float:
    """See-through pixels enclosed by the cloud, as a share of it: a cloud breaking up."""
    m = img.getchannel("A").point(lambda a: 255 if a else 0)
    pad = Image.new("L", (m.width + 2, m.height + 2), 0)
    pad.paste(m, (1, 1))
    ImageDraw.floodfill(pad, (0, 0), 128)
    values = list(pad.getdata())
    return values.count(0) / max(1, len(values) - values.count(128))


def difference(a: Image.Image, b: Image.Image) -> float:
    pa, pb = list(a.getdata()), list(b.getdata())
    return sum(abs(x - y) for p, q in zip(pa, pb) for x, y in zip(p, q)) / len(pa)


def gap(a: float, b: float) -> float:
    d = abs(a - b) % 1.0
    return min(d, 1 - d)


def gem() -> Image.Image:
    """A stand-in for a PixelLab drawing: a green gem, deliberately not symmetric."""
    from PIL import ImageDraw
    img = Image.new("RGBA", (48, 48), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.polygon([(24, 2), (44, 24), (24, 46), (4, 24)], fill=(60, 200, 90, 255))
    d.ellipse((16, 16, 32, 32), fill=(230, 255, 230, 255))
    d.rectangle((22, 4, 26, 20), fill=(30, 120, 60, 255))
    return img


class SheetMeanings(unittest.TestCase):
    """Rows and frames keep the meaning the game client gives them (oss-client view.rs)."""

    def test_the_spec_matches_the_client_and_stock_sheets(self):
        def first_frame(kind, role, level=1):
            rows = graphics.SHEETS[kind].rows
            r = next(i for i, row in enumerate(rows) if row.role == role and row.level in (level, 0))
            return r * graphics.SHEETS[kind].frames
        self.assertEqual(first_frame("bullets", "bounce"), 20)  # lvl*4 + 20 bouncing
        self.assertEqual(first_frame("bullets", "burst"), 16)
        self.assertEqual(graphics.SHEETS["bullets"].rows[-1].role, "armed")  # the last row: n - 4
        self.assertEqual(first_frame("bombs", "emp"), 40)
        self.assertEqual(first_frame("bombs", "bounce"), 80)
        self.assertEqual(first_frame("bombs", "thor"), 120)
        self.assertEqual(first_frame("mines", "emp"), 40)
        self.assertEqual(first_frame("shrapnel", "bounce"), 30)
        self.assertEqual([r.role for r in graphics.SHEETS["powerb"].rows], ["ball", "phased", "trail"])
        for kind, spec in graphics.SHEETS.items():
            with self.subTest(kind=kind):
                with Image.open(io.BytesIO(stock(kind))) as im:
                    self.assertEqual(im.height // spec.cell[1], len(spec.rows), "a spec row per stock row")

    def test_each_row_keeps_one_colour_and_rows_stay_apart(self):
        for kind in ["bombs", "mines", "bullets", "shrapnel"]:
            for mode, sprite in [("new", None), ("prompt", gem())]:
                img = sheet(kind, mode, sprite=sprite)
                spec = graphics.SHEETS[kind]
                hues = {}
                for r, row in enumerate(spec.rows):
                    if row.role == "armed":
                        continue  # the burst going off cycles colours, as stock does
                    frames = [graphics._hue_of(img, cell(img, kind, r, c).getbbox() and
                                               (c * spec.cell[0], r * spec.cell[1], c * spec.cell[0] + spec.cell[0], r * spec.cell[1] + spec.cell[1]))
                              for c in range(spec.frames)]
                    frames = [h for h in frames if h is not None]
                    with self.subTest(kind=kind, mode=mode, row=r):
                        self.assertTrue(frames)
                        for h in frames:
                            self.assertLess(gap(h, frames[0]), 0.07, "one colour family across the row")
                    hues[(row.role, row.level)] = frames[0]
                levels = [hues[("regular", lv)] for lv in range(1, 4)]
                looks = [cell(img, kind, lv, 0) for lv in range(3)]
                with self.subTest(kind=kind, mode=mode, check="levels"):
                    for i in range(len(levels)):
                        for j in range(i + 1, len(levels)):
                            # in colour, or (a drawing's levels stay in its own palette) in light too
                            self.assertTrue(gap(levels[i], levels[j]) > 0.04 or
                                            (sprite is not None and gap(levels[i], levels[j]) > 0.01
                                             and abs(light(looks[i]) - light(looks[j])) > 0.04 * light(looks[i])),
                                            "weapon levels read apart")

    def test_emp_rows_crackle_and_bounce_rows_have_a_halo(self):
        for mode, sprite in [("new", None), ("prompt", gem())]:
            for kind, emp_row in [("bombs", 4), ("mines", 4)]:
                img = sheet(kind, mode, sprite=sprite)
                with self.subTest(kind=kind, mode=mode):
                    regular, emp = cell(img, kind, 0, 0), cell(img, kind, emp_row, 0)
                    self.assertGreater(difference(regular, emp), 20, "EMP looks unlike the regular shot")
                    # new sparks every frame: EMP frames differ from each other more than regular ones
                    flicker = difference(cell(img, kind, emp_row, 0), cell(img, kind, emp_row, 1))
                    self.assertGreater(flicker, 8)
            img = sheet("bombs", mode, sprite=sprite)
            with self.subTest(kind="bombs bounce", mode=mode):
                regular, bounce = cell(img, "bombs", 0, 0), cell(img, "bombs", 8, 0)
                self.assertGreater(ink(bounce), ink(regular) * 1.2, "the halo reaches past the shot")
                self.assertGreater(difference(regular, bounce), 20)
                thor = cell(img, "bombs", 12, 0)
                self.assertGreater(difference(thor, cell(img, "bombs", 3, 0)), 20, "thor is its own item")
        img = sheet("shrapnel")
        rim = graphics._hue_of(img, (0, 3 * 8, 80, 3 * 8 + 1))  # top edge of the first bounce row: its halo
        self.assertLess(gap(rim, 0.3), 0.08, "stock bouncing shrapnel's green carries to the halo")

    def test_tumbling_items_turn_as_solids_and_super_spins_flat(self):
        for kind, row in [("prizes", 0), ("mines", 0), ("flag", 0), ("shield", 0)]:
            for mode, sprite in [("new", None), ("prompt", gem())]:
                img = sheet(kind, mode, sprite=sprite)
                with self.subTest(kind=kind, mode=mode):
                    edge_on = min(width(cell(img, kind, row, c)) for c in (2, 3))
                    frames = [cell(img, kind, row, c).tobytes() for c in range(10)]
                    self.assertGreater(len(set(frames)), 5, "it turns")
                    # a solid on a tilted axis: narrower edge on, but with real thickness (a coin is 2 px)
                    self.assertLess(edge_on, width(cell(img, kind, row, 0)))
                    self.assertGreaterEqual(edge_on, 4)
        img = sheet("super")
        widths = [width(cell(img, "super", 0, c)) for c in range(10)]
        self.assertGreater(min(widths), max(widths) * 0.8, "super turns in the picture's plane")

    def test_repel_and_rocket_grow_and_the_ball_trail_fades(self):
        img = sheet("repel")
        widths = [width(frame(img, 96, i)) for i in range(10)]
        self.assertEqual(widths, sorted(widths), "repel only grows")
        self.assertGreater(widths[-1], widths[0] * 2)
        img = sheet("rocket")
        widths = [width(frame(img, 24, i)) for i in range(2, 12)]  # after the flash, before the smoke thins
        self.assertEqual(widths, sorted(widths), "the rocket swells")
        img = sheet("powerb")
        trail = [ink(cell(img, "powerb", 2, c)) for c in range(10)]
        self.assertGreater(trail[0], trail[-1] * 2, "the trail burns out")
        self.assertGreater(ink(cell(img, "powerb", 0, 0)), trail[5])

    def test_explosions_play_once_out(self):
        for kind in ["explode0", "explode1", "explode2", "empburst"]:
            side = graphics.BURSTS[kind]
            img = sheet(kind)
            n = (img.width // side) * (img.height // side)
            with self.subTest(kind=kind):
                used = [ink(frame(img, side, i)) for i in range(n)]
                used = [u for u in used if u]
                self.assertGreater(max(used), used[-1] * 2, "it fades out by its last frame")


if __name__ == "__main__":
    unittest.main()


def coins() -> Image.Image:
    """A stand-in for PixelLab's "explosion bursting into tiny coins": gold discs round a core."""
    import math
    from PIL import ImageDraw
    img = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    for k in range(9):
        a = k * 2 * math.pi / 9
        x, y = 32 + 24 * math.cos(a), 30 + 20 * math.sin(a)
        d.ellipse((x - 5, y - 5, x + 5, y + 5), fill=(245, 200, 30, 255))
    d.ellipse((22, 20, 42, 40), fill=(255, 140, 30, 255))
    return img


class Prompts(unittest.TestCase):
    """Every graphic but the colour gradient can be drawn from a description."""

    def test_every_picture_kind_takes_a_prompt_in_its_stock_layout(self):
        self.assertFalse(graphics.promptable("gradient"))
        for kind in list(graphics.SHEETS) + list(graphics.BURST_SHEETS):
            with self.subTest(kind=kind), mock.patch.object(graphics, "pixel_lab_sprite", return_value=coins()) as drawn:
                png = graphics.generate(kind, "prompt", stock(kind), prompt="tiny coins", seed=1)
                self.assertEqual(size(png), size(stock(kind)))
                text, kw = drawn.call_args.args[0], drawn.call_args.kwargs
                self.assertTrue(text.startswith("tiny coins. Its shape: " if kind in graphics.SHEETS else "tiny coins. Its shape: "), text)
                effect = kind in graphics.BURST_SHEETS
                self.assertIs(kw["prompt"], graphics.EFFECT_PROMPT if effect else graphics.SPRITE_PROMPT)
                self.assertEqual(kw["px"], graphics.BURSTS[kind] if effect else max(graphics.SPRITES[kind][:2]))

    def test_a_prompted_explosion_keeps_its_colours_and_plays_once_out(self):
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=coins()):
            out = sheet("explode1", "prompt", sprite=coins())
        tpl = graphics.load_template(stock("explode1"))
        live = [i for i in range(36) if frame(tpl, 48, i).getchannel("A").getbbox()]
        for i in range(36):  # the stock's unused frames stay empty, so the animation's length holds
            self.assertEqual(frame(out, 48, i).getchannel("A").getbbox() is not None, i in live, i)
        sizes = [width(frame(out, 48, i)) for i in live]
        peak = max(range(len(sizes)), key=lambda k: light(frame(out, 48, live[k])))
        self.assertLess(sizes[0], sizes[peak] / 2, "starts small and blooms")
        last, top = frame(out, 48, live[-1]), frame(out, 48, live[peak])
        self.assertLess(light(last), light(top) / 5, "darkens toward the see-through black at the end")
        self.assertLess(ink(last), ink(top), "and thins")
        hue = graphics._hue_of(frame(out, 48, live[peak]), (0, 0, 48, 48))
        self.assertLess(gap(hue, graphics._hue_of(coins(), (0, 0, 64, 64))), 0.05, "gold coins stay gold")

    def test_explosions_fade_smoothly_as_the_stock_ones_do(self):
        """They cool and darken while they still hold together, and only break up once dim (the
        old ones were riddled with holes while still bright), then fade steadily."""
        for kind, side in (("explode1", 48), ("explode2", 80), ("empburst", 80), ("rocket", 24)):
            for how in ("drawing", "new"):
                with self.subTest(kind=kind, how=how):
                    if how == "drawing":
                        out = sheet(kind, "prompt", seed=3, sprite=coins())
                    else:
                        out = sheet(kind, "new")
                    cols = out.width // side
                    frames = [out.crop((i % cols * side, i // cols * side, i % cols * side + side, i // cols * side + side))
                              for i in range(cols * (out.height // side))]
                    frames = [f for f in frames if f.getchannel("A").getbbox()]
                    peak = max(range(len(frames)), key=lambda k: light(frames[k]))
                    tail = frames[peak:]
                    fading = next(i for i, f in enumerate(tail) if light(f) < light(tail[0]) * 0.9)
                    if kind != "empburst":  # (the EMP crackles: new sparks every frame)
                        for a, b in zip(tail[fading:], tail[fading + 1:]):
                            self.assertLessEqual(light(b), light(a) * 1.05, "once it fades it only fades")
                    self.assertLess(light(tail[-1]), light(tail[0]) / 2, "and ends dark")
                    if kind.startswith("explode"):  # (the EMP and the rocket's smoke are rings)
                        bright = [holes(f) for f in frames if light(f) > light(tail[0]) * 0.4]
                        self.assertLess(max(bright), 0.01, "whole while it is bright, as the stock ones are")

    def test_asteroids_turn_once_through_every_frame_in_their_own_colours(self):
        out = sheet("over1", "prompt", sprite=coins())
        frames = [frame(out, 16, i) for i in range(30)]
        self.assertGreater(difference(frames[14], frames[15]), 0, "row 2 carries on, not a restart")
        self.assertLess(difference(frames[29], frames[0]), difference(frames[7], frames[0]), "and loops back")
        self.assertLess(gap(graphics._hue_of(out, (0, 0, 240, 32)), graphics._hue_of(coins(), (0, 0, 64, 64))), 0.05)

    def test_bricks_and_goals_keep_teams_apart(self):
        for kind, cols in (("wall", 10), ("goal", 9)):
            out = sheet(kind, "prompt", sprite=coins())
            tpl = graphics.load_template(stock(kind))
            for row in (0, 1):
                a = graphics._hue_of(tpl, (0, row * 16, cols * 16, row * 16 + 16))
                b = graphics._hue_of(out, (0, row * 16, cols * 16, row * 16 + 16))
                self.assertLess(gap(a, b), 0.08, (kind, row))


class GraphicTries(unittest.TestCase):
    """/graphic prompts run like prompted ships: Try again shows a take unlike the ones shown."""

    def setUp(self):
        self.calls = []
        looks = [(245, 200, 30), (246, 201, 31), (40, 120, 230), (200, 40, 200), (40, 210, 90), (230, 60, 40)]

        def fake(description, px=16, **kw):
            self.calls.append(description)
            colour = looks[(len(self.calls) - 1) % len(looks)]
            img = coins()
            img.paste(colour + (255,), (22, 20, 42, 40), img.crop((22, 20, 42, 40)))
            body = Image.new("RGBA", img.size, (0, 0, 0, 0))
            body.paste(img, mask=img)
            px_ = body.load()
            for y in range(64):
                for x in range(64):
                    if px_[x, y][3]:
                        px_[x, y] = colour + (255,)
            return body

        for p in (mock.patch.object(graphics, "pixel_lab_sprite", side_effect=fake),
                  mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "test"})):
            p.start()
            self.addCleanup(p.stop)
        service._tries.clear()
        self.template = base64.b64encode(stock("explode1")).decode()

    def ask(self, **body):
        return service.graphic({"kind": "explode1", "template": self.template, "mode": "prompt", **body})

    @staticmethod
    def hue(reply):
        img = graphics.load_template(base64.b64decode(reply["sheet"]))
        return graphics._hue_of(img, (0, 0, img.width, img.height))

    def test_try_again_differs_and_the_next_take_is_drawn_ahead(self):
        first = self.ask(prompt="an explosion bursting into tiny coins")
        self.assertEqual(size(base64.b64decode(first["sheet"])), (288, 288))
        tries = service._found(first["batch"])
        tries._drawing and tries._drawing.join()
        self.assertEqual(len(self.calls), 2)
        self.assertTrue(all(c.startswith("an explosion bursting into tiny coins") for c in self.calls))
        self.assertEqual(sum("Another take" in c for c in self.calls), 1)  # drawn alongside, any order
        # take 2 came back a near-twin of take 1: one more take is drawn rather than shown
        second = self.ask(batch=first["batch"])
        self.assertGreater(gap(self.hue(first), self.hue(second)), 0.1)
        self.assertGreaterEqual(len(self.calls), 3)

    def test_a_run_has_a_cap_and_tokens_stay_with_their_graphic(self):
        first = self.ask(prompt="coins")
        with self.assertRaises(service.Refused) as other:
            service.graphic({"kind": "repel", "template": base64.b64encode(stock("repel")).decode(),
                             "mode": "prompt", "batch": first["batch"]})
        self.assertEqual(other.exception.status, 410)
        with self.assertRaises(service.Refused):
            for _ in range(20):
                self.ask(batch=first["batch"])
        service._found(first["batch"])._drawing and service._found(first["batch"])._drawing.join()
        self.assertLessEqual(len(self.calls), 5)

    def test_gradient_has_no_prompt(self):
        with self.assertRaises(service.Refused) as r:
            service.graphic({"kind": "gradient", "template": base64.b64encode(stock("gradient")).decode(),
                             "mode": "prompt", "prompt": "x"})
        self.assertEqual(r.exception.status, 400)


def spear() -> Image.Image:
    """A stand-in for a drawing that is nothing like a bomb: a long thin spear, gold head, brown shaft."""
    img = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.line((8, 56, 50, 14), fill=(150, 90, 40, 255), width=4)
    d.polygon([(46, 10), (60, 4), (54, 18)], fill=(240, 200, 40, 255))
    return img


def clean_sheet(kind: str, look: "graphics.Look", sprite=None, template=None) -> Image.Image:
    return graphics.load_template(graphics.from_picture(kind, template or stock(kind), sprite or spear(), seed=3, look=look))


class StartClean(unittest.TestCase):
    """How the prompt is used: Start clean draws the subject and keeps it; rows and types on their own."""

    def test_start_clean_asks_for_the_subject_not_a_bomb(self):
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=spear()) as drawn:
            graphics.draw_picture("bombs", "a white cat", look=graphics.Look.of("clean"))
        self.assertEqual(drawn.call_args.args[0], "a white cat")
        self.assertIs(drawn.call_args.kwargs["prompt"], graphics.CLEAN_PROMPT)
        self.assertIsNone(drawn.call_args.kwargs["init_image"])
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=spear()) as drawn:
            graphics.draw_picture("bombs", "a white cat", look=graphics.Look.of("game"))
        self.assertIn("a compact round projectile", drawn.call_args.args[0])

    def test_a_reference_is_the_picture_it_starts_from(self):
        ref = graphics.load_template(stock("mines"))
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=spear()) as drawn:
            graphics.draw_picture("mines", "a sea urchin", look=graphics.Look.of("reference"),
                                  reference=graphics.reference_cell("mines", ref, [5]))
        init = drawn.call_args.kwargs["init_image"]
        img = Image.open(io.BytesIO(base64.b64decode(init["base64"])))
        self.assertEqual(img.size, (64, 64))
        self.assertIsNotNone(img.getchannel("A").getbbox())

    def test_only_the_rows_picked_change(self):
        tpl = graphics.load_template(stock("bombs"))
        for rows in ([5], [4, 5, 6, 7], [12]):
            with self.subTest(rows=rows):
                out = clean_sheet("bombs", graphics.Look.of("clean", rows=rows))
                for r in range(tpl.height // 16):
                    box = (0, r * 16, tpl.width, r * 16 + 16)
                    same = difference(out.crop(box), tpl.crop(box)) == 0
                    self.assertEqual(same, r not in rows, r)

    def test_a_clean_drawing_keeps_its_shape_in_every_row(self):
        """No bomb orb for Thor, no dark halo on bouncing, no shrunken core in the crackle."""
        out = clean_sheet("bombs", graphics.Look.of("clean", tints=False))
        game = clean_sheet("bombs", graphics.Look.of("game"))
        regular = ink(cell(out, "bombs", 0, 0))
        for row in (4, 8, 12):
            with self.subTest(row=row):
                self.assertLess(abs(ink(cell(out, "bombs", row, 0)) - regular), regular * 0.3)
                self.assertLess(gap(graphics._hue_of(cell(out, "bombs", row, 0), (0, 0, 16, 16)),
                                    graphics._hue_of(spear(), (0, 0, 64, 64))), 0.06, "its own colours")
        self.assertGreater(ink(cell(game, "bombs", 8, 0)), regular * 1.6, "the game's look: a filled halo")
        # A bomb (the game's look): Thor is the drawing with a spark circling it, not the stock orb
        self.assertLess(ink(cell(game, "bombs", 12, 0)), regular * 1.4, "thor keeps the drawing's shape")

    def test_the_ring_and_the_crackle_are_optional_and_light(self):
        plain = clean_sheet("bombs", graphics.Look.of("clean", tints=False))
        decorated = clean_sheet("bombs", graphics.Look.of("clean", tints=False, halo=True, crackle=True))
        for row in (4, 8):
            self.assertGreater(ink(cell(decorated, "bombs", row, 0)), ink(cell(plain, "bombs", row, 0)), row)
        # the clean ring is a rim, not the game's filled disc
        game = clean_sheet("bombs", graphics.Look.of("game"))
        self.assertLess(ink(cell(decorated, "bombs", 8, 0)), ink(cell(game, "bombs", 8, 0)))
        # and the game's look can drop them too
        bare = clean_sheet("bombs", graphics.Look.of("game", halo=False, crackle=False))
        self.assertLess(ink(cell(bare, "bombs", 8, 0)), ink(cell(game, "bombs", 8, 0)))

    def test_a_restyled_row_tells_its_levels_apart_from_its_first(self):
        tpl = graphics.load_template(stock("bombs"))
        out = clean_sheet("bombs", graphics.Look.of("clean", rows=[0, 1, 2, 3]))
        drawn = graphics._hue_of(spear(), (0, 0, 64, 64))
        hues = [graphics._hue_of(out, (0, r * 16, 160, r * 16 + 16)) for r in range(4)]
        stock_hues = [graphics._hue_of(tpl, (0, r * 16, 160, r * 16 + 16)) for r in range(4)]
        self.assertLess(gap(hues[0], drawn), 0.06, "level 1 as drawn")
        for r in (1, 2, 3):
            if gap(stock_hues[r], stock_hues[0]) > 0.08:
                self.assertGreater(gap(hues[r], hues[0]), 0.025, r)
                self.assertLess(gap(hues[r], hues[0]), 0.25, "varied within the drawing's palette, not replaced")

    def test_a_grey_drawing_takes_a_light_wash(self):
        cat = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
        ImageDraw.Draw(cat).ellipse((10, 10, 54, 54), fill=(235, 235, 235, 255))
        out = clean_sheet("bombs", graphics.Look.of("clean", rows=[0, 1, 2, 3]), sprite=cat)
        first = cell(out, "bombs", 0, 0).convert("RGB").getcolors(4096)
        self.assertTrue(all(abs(c[0] - c[1]) < 12 and abs(c[1] - c[2]) < 12 for _, c in first), "level 1 stays white")

    def test_a_prompt_colours_win_in_the_games_look_too(self):
        """Chris's "green and black pulsing" Thor came back the stock purple orb: the game's look
        recoloured every row to its stock colour, and Thor didn't use the drawing at all."""
        green = Image.new("RGBA", (64, 64), (0, 0, 0, 0))
        d = ImageDraw.Draw(green)
        d.ellipse((8, 8, 56, 56), fill=(40, 200, 60, 255))
        d.ellipse((22, 22, 42, 42), fill=(20, 30, 20, 255))
        want = graphics._hue_of(green, (0, 0, 64, 64))
        tpl = graphics.load_template(stock("bombs"))
        thor = clean_sheet("bombs", graphics.Look.of("game", rows=[12]), sprite=green)
        self.assertLess(gap(graphics._hue_of(thor, (0, 192, 160, 208)), want), 0.06, "one type: the prompt's colours")
        self.assertGreater(gap(graphics._hue_of(thor, (0, 192, 160, 208)), graphics._hue_of(tpl, (0, 192, 160, 208))), 0.15)
        row = clean_sheet("bombs", graphics.Look.of("game", rows=[4, 5, 6, 7]), sprite=green)
        hues = [graphics._hue_of(row, (0, r * 16, 160, r * 16 + 16)) for r in (4, 5, 6, 7)]
        self.assertLess(gap(hues[0], want), 0.06, "a row: its first level as drawn")
        self.assertGreater(max(gap(h, hues[0]) for h in hues[1:]), 0.08, "the next levels varied from it")

    def test_service_takes_the_look_and_an_upload(self):
        tpl = base64.b64encode(stock("bombs")).decode()
        buf = io.BytesIO()
        spear().save(buf, "PNG")
        pic = base64.b64encode(buf.getvalue()).decode()
        with mock.patch.object(graphics, "pixel_lab_sprite", side_effect=AssertionError("paid")):
            out = service.graphic({"kind": "bombs", "mode": "picture", "template": tpl, "picture": pic,
                                   "look": "clean", "rows": [12]})
            self.assertEqual(size(base64.b64decode(out["sheet"])), size(stock("bombs")))
            for bad in ({"rows": []}, {"rows": ["1"]}, {"rows": [99]}, {"picture": "%%"}):
                with self.subTest(bad=bad), self.assertRaises(service.Refused):
                    body = {"kind": "bombs", "mode": "picture", "template": tpl, "picture": pic, "look": "clean", **bad}
                    if bad.get("rows") == [99]:
                        body["mode"] = "prompt"; body["prompt"] = "x"
                        with mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}):
                            service.graphic(body)
                    else:
                        service.graphic(body)

    def test_service_prompt_passes_the_look_to_the_drawing(self):
        service._tries.clear()
        tpl = base64.b64encode(stock("bombs")).decode()
        with mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}), \
                mock.patch.object(graphics, "pixel_lab_sprite", return_value=spear()) as drawn:
            out = service.graphic({"kind": "bombs", "mode": "prompt", "prompt": "a spear", "template": tpl,
                                   "look": "clean", "rows": [12]})
            tries = service._found(out["batch"])
            tries._drawing and tries._drawing.join()
        self.assertTrue(all(c.kwargs["prompt"] is graphics.CLEAN_PROMPT for c in drawn.call_args_list))
        got = graphics.load_template(base64.b64decode(out["sheet"]))
        base = graphics.load_template(stock("bombs"))
        self.assertEqual(difference(got.crop((0, 0, 160, 192)), base.crop((0, 0, 160, 192))), 0, "levels untouched")


def rgba(png: bytes) -> Image.Image:
    with Image.open(io.BytesIO(png)) as im:
        return im.convert("RGBA")


def cells(img: Image.Image, w: int, h: int, row: int) -> list[Image.Image]:
    return [img.crop((c * w, row * h, c * w + w, row * h + h)) for c in range(img.width // w)]


class Turns(unittest.TestCase):
    """A picture just made, turned another way: tumbling items full or flat, ships relit."""

    def test_only_tumbling_items_and_ships_turn(self):
        dirs = ["right", "left", "toward", "away", "flat"]
        for kind in ("mines", "flag", "prizes", "shield", "over1", "over2", "over3"):
            self.assertEqual(graphics.turnable(kind), dirs, kind)
        self.assertEqual(graphics.turnable("ship"), ["plain", "relit"])
        self.assertEqual(graphics.turnable("ship3"), ["plain", "relit"])
        self.assertEqual(graphics.turnable("bombs"), [])
        self.assertEqual(graphics.default_turn("over2"), "toward", "large asteroids roll toward you, as the stock ones")
        self.assertEqual(graphics.default_turn("over1"), "right")
        with self.assertRaises(graphics.GraphicError):
            graphics.turn_sheet("bombs", stock("bombs"), "right")
        with self.assertRaises(graphics.GraphicError):
            graphics.turn_sheet("mines", stock("mines"), "relit")

    def test_full_remakes_as_made_flat_narrows_and_other_rows_stay(self):
        made = rgba(graphics.generate("mines", "new", stock("mines"), seed=2))
        for how in ("right", "flat"):
            with self.subTest(how=how):
                after = rgba(graphics.turn_sheet("mines", graphics.encode(made.copy()), how))
                self.assertEqual(after.size, made.size)
                for row in range(4):
                    frames = cells(after, 16, 16, row)
                    w0, edge = width(frames[0]), min(width(f) for f in frames[2:4])
                    if how == "right":
                        self.assertEqual(frames[0].tobytes(), cells(made, 16, 16, row)[0].tobytes(), "frame 0 as made")
                        self.assertEqual([f.tobytes() for f in frames], [f.tobytes() for f in cells(made, 16, 16, row)], "right is as made")
                    else:
                        self.assertLess(edge, w0 * 0.7)
                for row in range(4, 8):  # EMP rows crackle as made
                    self.assertEqual([c.tobytes() for c in cells(after, 16, 16, row)], [c.tobytes() for c in cells(made, 16, 16, row)])

    def test_full_turn_keeps_the_drawings_colours_or_steps_of_them(self):
        made = rgba(graphics.from_picture("prizes", stock("prizes"), gem(), seed=1))
        first = cells(made, 16, 16, 0)[0]
        source = {px[:3] for px in first.getdata() if px[3]}
        used = {px[:3] for c in cells(made, 16, 16, 0) for px in c.getdata() if px[3]}
        self.assertLessEqual(len(used), len(source) * len(relief_levels()))

    def test_asteroids_turn_through_every_frame_each_way(self):
        rock = graphics.load_template(stock("over2")).crop((0, 0, 32, 32))
        made = rgba(graphics.from_picture("over2", stock("over2"), rock, seed=1))
        frames = [made.crop((i % 10 * 32, i // 10 * 32, i % 10 * 32 + 32, i // 10 * 32 + 32)) for i in range(30)]
        self.assertEqual(len({f.tobytes() for f in frames}), 30, "one turn through all 30 frames")
        self.assertEqual(rgba(graphics.turn_sheet("over2", graphics.encode(made.copy()), "toward")).tobytes(), made.tobytes(),
                         "made rolling toward you, as the stock large asteroid")
        for how in ("right", "left", "away", "flat"):
            with self.subTest(how=how):
                after = rgba(graphics.turn_sheet("over2", graphics.encode(made.copy()), how))
                self.assertEqual(after.crop((0, 0, 32, 32)).tobytes(), frames[0].tobytes(), "frame 0 as made")
                self.assertNotEqual(after.tobytes(), made.tobytes())
        # a ball stays full as it rolls: no frame loses much of the rock
        drawn = lambda f: sum(1 for a in f.getchannel("A").getdata() if a)
        self.assertGreater(min(drawn(f) for f in frames), drawn(frames[0]) * 0.8)

    def test_right_and_left_turn_opposite_ways(self):
        made = graphics.encode(graphics.load_template(stock("over2")))
        right = rgba(graphics.turn_sheet("over2", made, "right")).crop((32, 0, 64, 32))
        left = rgba(graphics.turn_sheet("over2", made, "left")).crop((9 * 32, 2 * 32, 10 * 32, 3 * 32))
        self.assertEqual(right.tobytes(), left.tobytes(), "a step right is the last step of a turn left")

    def test_shine_is_a_small_bright_glint_that_moves(self):
        import shipgen
        sheet = shipgen.generate_ship("", seed=7)[0]["ship-rotations.png"]
        before = rgba(graphics.encode(graphics.load_template(sheet)))
        after = rgba(graphics.turn_sheet("ship", sheet, "relit"))
        self.assertEqual(after.getchannel("A").tobytes(), before.getchannel("A").tobytes(), "the same pixels drawn")
        self.assertEqual(rgba(graphics.turn_sheet("ship", sheet, "plain")).tobytes(), before.tobytes(), "shine off is the ship as made")
        spots = []
        for i in range(0, 40, 5):
            box = (i % 10 * 36, i // 10 * 36, i % 10 * 36 + 36, i // 10 * 36 + 36)
            b, a = list(before.crop(box).getdata()), list(after.crop(box).getdata())
            drawn = [k for k, p in enumerate(b) if p[3]]
            changed = [k for k in drawn if a[k] != b[k]]
            self.assertLess(len(changed), len(drawn) * 0.15, "a glint, not a wash")
            for k in changed:  # only brighter, never darker
                self.assertGreaterEqual(sum(a[k][:3]), sum(b[k][:3]))
            spots.append(tuple(changed))
        self.assertGreater(len(set(spots)), 4, "the glint moves as the ship turns")
        # the glint is in the pixel's own colour: a coloured pixel keeps its hue (not a grey wash)
        import colorsys
        for k in range(before.width * before.height):
            b, a = before.getpixel((k % before.width, k // before.width)), after.getpixel((k % before.width, k // before.width))
            if a != b and max(b[:3]) - min(b[:3]) > 40 and max(a[:3]) < 250:
                hb = colorsys.rgb_to_hsv(*(v / 255 for v in b[:3]))[0]
                ha = colorsys.rgb_to_hsv(*(v / 255 for v in a[:3]))[0]
                self.assertLess(min(abs(ha - hb), 1 - abs(ha - hb)), 0.05)
        # strength: none changes nothing, stronger shines on more pixels
        changed = lambda st: sum(1 for p, q in zip(before.getdata(), rgba(graphics.turn_sheet("ship", sheet, "relit", st)).getdata()) if p != q)
        self.assertEqual(changed(0.0), 0)
        self.assertLess(changed(0.3), changed(1.0))
        reply = service.turn({"kind": "ship", "turn": "relit", "strength": 0, "sheet": base64.b64encode(sheet).decode()})
        self.assertEqual(rgba(base64.b64decode(reply["sheet"])).tobytes(), before.tobytes(), "the service passes strength through")
        with self.assertRaises(graphics.GraphicError):
            graphics.turn_sheet("ship", stock("mines"), "relit")

    def test_service_turns_and_refuses_clearly(self):
        reply = service.turn({"kind": "shield", "turn": "toward", "sheet": base64.b64encode(stock("shield")).decode()})
        self.assertTrue(reply["ok"])
        self.assertEqual(size(base64.b64decode(reply["sheet"])), size(stock("shield")))
        for body in ({"kind": "bombs", "turn": "right", "sheet": base64.b64encode(stock("bombs")).decode()},
                     {"kind": "shield", "turn": "right", "sheet": "not base64!"},
                     {"kind": "../x", "turn": "right", "sheet": ""}):
            with self.subTest(body=body["kind"]), self.assertRaises(service.Refused):
                service.turn(body)


def relief_levels():
    import relief
    return relief.LEVELS
