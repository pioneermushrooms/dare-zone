"""Run: python3 -m unittest test_palettes (needs Pillow, numpy, requests).

Use a reference and a palette on prompted pictures: snapping, which kinds guide which, and what the
service sends PixelLab (mocked: nothing is paid for).
"""

import base64
import io
import os
import unittest
from unittest import mock

from PIL import Image

import graphics
import palettes
from foundation_ships import shipgen
import service
from test_graphics import spear, stock


def png(img: Image.Image) -> str:
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return base64.b64encode(buf.getvalue()).decode()


def colours_in(img: Image.Image) -> set:
    return {p[:3] for p in img.convert("RGBA").getdata() if p[3]}


def is_grey(img: Image.Image) -> bool:
    return all(abs(r - g) <= 2 and abs(g - b) <= 2 for r, g, b, a in img.convert("RGBA").getdata() if a)


def ship_cell() -> Image.Image:
    with Image.open(palettes.STYLE_REFS) as refs:
        return refs.convert("RGBA").crop((0, 0, 36, 36))


class Snap(unittest.TestCase):
    def test_every_drawn_pixel_is_a_palette_colour_and_hard_edged(self):
        img = spear()
        for name in palettes.NAMED:
            with self.subTest(name=name):
                out = palettes.snap(img, palettes.NAMED[name], by_light=True)
                self.assertLessEqual(colours_in(out), set(palettes.NAMED[name]))
                self.assertEqual({p[3] for p in out.getdata()} - {0, 255}, set())
                self.assertEqual(out.getchannel("A").getbbox(), img.getchannel("A").point(lambda a: 255 if a >= 40 else 0).getbbox())

    def test_a_recolour_keeps_the_shading(self):
        # Three greys, dark to light, stay in that order of lightness in any named scheme.
        img = Image.new("RGBA", (3, 1))
        for x, v in enumerate((40, 120, 220)):
            img.putpixel((x, 0), (v, v, v, 255))
        luma = lambda c: c[0] * 0.3 + c[1] * 0.59 + c[2] * 0.11  # noqa: E731
        for name, pal in palettes.NAMED.items():
            out = palettes.snap(img, pal, by_light=True)
            levels = [luma(out.getpixel((x, 0))) for x in range(3)]
            self.assertEqual(levels, sorted(levels), name)
            self.assertEqual(len(set(levels)), 3, name)

    def test_no_palette_colour_is_see_through_black(self):
        for pal in [*palettes.NAMED.values(), palettes.game_colours(), palettes.colours_of(ship_cell())]:
            self.assertNotIn((0, 0, 0), pal)

    def test_resolve(self):
        self.assertEqual(palettes.resolve(None), (None, False))
        self.assertEqual(palettes.resolve("ember")[1], True)
        game, by_light = palettes.resolve("default", template=graphics.load_template(stock("bombs")))
        self.assertFalse(by_light)
        self.assertGreaterEqual(len(game), len(palettes.GAME))
        self.assertLessEqual(set(palettes.GAME), set(game))
        ref = palettes.resolve("reference", reference=ship_cell())[0]
        self.assertLessEqual(len(ref), 24)
        self.assertLessEqual(set(ref), colours_in(ship_cell()) | {(8, 8, 8)})
        for bad in ("reference", "plaid"):
            with self.assertRaises(ValueError):
                palettes.resolve(bad)

    def test_the_games_palette_keeps_blue_blue(self):
        """Chris's icy Warbird: blues and reds drawn by PixelLab must survive Default, not turn grey."""
        icy = [(150, 200, 240), (90, 160, 220), (60, 120, 200), (30, 60, 140), (220, 40, 40)]
        img = Image.new("RGBA", (len(icy), 1))
        for i, c in enumerate(icy):
            img.putpixel((i, 0), (*c, 255))
        out = palettes.snap(img, palettes.resolve("default")[0])
        for i, (r, g, b) in enumerate(icy):
            sr, sg, sb, _ = out.getpixel((i, 0))
            if b > r:
                self.assertGreater(sb - max(sr, sg), 20, (icy[i], (sr, sg, sb)))
            else:
                self.assertGreater(sr - max(sg, sb), 60, (icy[i], (sr, sg, sb)))

    def test_shape_only_keeps_lightness_and_drops_colour(self):
        grey = palettes.shape_only(ship_cell())
        self.assertTrue(all(r == g == b for r, g, b, a in grey.getdata() if a))
        self.assertEqual(grey.getchannel("A").tobytes(), ship_cell().getchannel("A").tobytes())

    def test_which_kinds_guide_which(self):
        self.assertIn("ship", palettes.guided_by("bombs"))
        self.assertIn("bombs", palettes.guided_by("ship"))
        self.assertIn("bombs", palettes.guided_by("explode2"))
        self.assertNotIn("explode2", palettes.guided_by("bombs"))
        for kind in ("engyfont", "tallfont", "colors", "icons", "tileset", "banner"):
            self.assertEqual(palettes.guided_by(kind), frozenset(), kind)


class SheetRows(unittest.TestCase):
    def test_only_the_rows_drawn_are_snapped(self):
        sheet = stock("bombs")
        out = graphics.load_template(graphics.snap_sheet("bombs", sheet, palettes.NAMED["ice"], True, rows=frozenset({5})))
        tpl = graphics.load_template(sheet)
        for r in range(tpl.height // 16):
            box = (0, r * 16, tpl.width, r * 16 + 16)
            same = out.crop(box).tobytes() == tpl.crop(box).tobytes()
            self.assertEqual(same, r != 5, r)
        self.assertLessEqual(colours_in(out.crop((0, 80, tpl.width, 96))), set(palettes.NAMED["ice"]))


class GuidedGraphics(unittest.TestCase):
    """/graphic with a ship as the reference for bombs, kept to a palette."""

    def setUp(self):
        service._tries.clear()
        for p in (mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}),):
            p.start()
            self.addCleanup(p.stop)

    def test_a_ship_guides_a_bomb_and_the_sheet_keeps_to_the_palette(self):
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=spear()) as drawn:
            reply = service.graphic({"kind": "bombs", "mode": "prompt", "prompt": "a plasma orb", "look": "game",
                                     "template": base64.b64encode(stock("bombs")).decode(),
                                     "guide": png(ship_cell()), "guideKind": "ship", "palette": "toxic"})
        init = drawn.call_args.kwargs["init_image"]
        self.assertIsNotNone(init, "the reference is the picture it starts from")
        self.assertEqual(drawn.call_args.kwargs["init_strength"], graphics.GUIDE_STRENGTH, "and it stays close to it")
        sent = Image.open(io.BytesIO(base64.b64decode(init["base64"]))).convert("RGBA")
        self.assertIsNotNone(sent.getchannel("A").getbbox())
        self.assertTrue(is_grey(sent), "its shape, not its colours: the description says those")
        sheet = graphics.load_template(base64.b64decode(reply["sheet"]))
        self.assertLessEqual(colours_in(sheet), set(palettes.NAMED["toxic"]))

    def test_the_reference_palette_takes_the_references_colours(self):
        with mock.patch.object(graphics, "pixel_lab_sprite", return_value=spear()) as drawn:
            reply = service.graphic({"kind": "mines", "mode": "prompt", "prompt": "an urchin", "look": "clean",
                                     "template": base64.b64encode(stock("mines")).decode(),
                                     "guide": png(ship_cell()), "guideKind": "ship", "palette": "reference"})
        sheet = graphics.load_template(base64.b64decode(reply["sheet"]))
        self.assertLessEqual(colours_in(sheet), set(palettes.colours_of(ship_cell())))
        init = Image.open(io.BytesIO(base64.b64decode(drawn.call_args.kwargs["init_image"]["base64"]))).convert("RGBA")
        self.assertFalse(is_grey(init), "with its colours as the palette, the reference goes in coloured")

    def test_refusals_before_anything_is_paid_for(self):
        base = {"kind": "bombs", "mode": "prompt", "prompt": "an orb", "template": base64.b64encode(stock("bombs")).decode()}
        with mock.patch.object(graphics, "pixel_lab_sprite", side_effect=AssertionError("paid")):
            for extra in ({"guide": png(ship_cell()), "guideKind": "engyfont"},  # can't guide a bomb
                          {"guide": png(ship_cell())},  # no kind
                          {"guide": png(Image.new("RGBA", (300, 300), (9, 9, 9, 255))), "guideKind": "ship"},  # a sheet, not a frame
                          {"palette": "plaid"}, {"palette": "reference"}):
                with self.subTest(extra=list(extra)):
                    with self.assertRaises(service.Refused) as no:
                        service.graphic({**base, **extra})
                    self.assertEqual(no.exception.status, 400)
            with self.assertRaises(service.Refused):  # digits take no reference
                service.graphic({**base, "kind": "engyfont", "template": base64.b64encode(stock("engyfont")).decode(),
                                 "guide": png(ship_cell()), "guideKind": "ship"})


class GuidedShips(unittest.TestCase):
    """/generate: a reference (a ship, a bomb) is the shape one PixelLab drawing starts from; the sheet keeps to the palette."""

    def setUp(self):
        service._tries.clear()
        service._next_paid = 0  # the "Any subject" path's gap between paid drawings
        self.sent = []
        art = Image.new("RGBA", (36, 36))
        for y in range(6, 30):
            half = (y - 6) // 2
            for x in range(18 - half, 18 + half + 1):
                art.putpixel((x, y), (40 + x * 5, 120, 200 - y * 3, 255))
        done = {"status": "completed", "last_response": {"images": [{"base64": png(art)}] * 3}}

        def post(url, json, headers, timeout):
            self.sent.append(json)
            return mock.Mock(ok=True, status_code=202, json=lambda: {"background_job_id": "j"})

        for p in (mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}),
                  mock.patch("requests.post", side_effect=post),
                  mock.patch("requests.get", return_value=mock.Mock(ok=True, json=lambda: done)),
                  mock.patch("time.sleep")):
            p.start()
            self.addCleanup(p.stop)

    def _sheet(self, reply) -> Image.Image:
        tries = service._found(reply["batch"])
        if tries._drawing:
            tries._drawing.join()
        return Image.open(io.BytesIO(base64.b64decode(reply["sheet"]))).convert("RGBA")

    def _drawn(self, body):
        """service.generate with PixelLab's one-picture endpoint mocked: (reply, the request sent)."""
        art = Image.new("RGBA", (128, 128))
        art.paste((90, 160, 220, 255), (40, 30, 88, 100))
        with mock.patch("requests.post", return_value=mock.Mock(ok=True, status_code=200, json=lambda: {"image": {"base64": png(art)}})) as post:
            reply = service.generate(body)
        return reply, post.call_args.kwargs["json"]

    def test_a_spaceship_over_a_default_ship_starts_from_its_shape(self):
        """Draw it as A spaceship + Default Warbird: one drawing from the Warbird's shape, coloured as described."""
        reply, body = self._drawn({"mode": "prompt", "prompt": "sparkling blue icy spikes", "guide": png(ship_cell()),
                                   "guideKind": "ship", "palette": "default"})
        self.assertEqual(self.sent, [], "not the stock-style batches")
        self.assertIn("sparkling blue icy spikes", body["description"])
        self.assertEqual(body["init_image_strength"], shipgen.GUIDE_STRENGTH)
        init = Image.open(io.BytesIO(base64.b64decode(body["init_image"]["base64"]))).convert("RGBA")
        self.assertTrue(is_grey(init), "the Warbird's shape and shading, not its grey and white paint")
        sheet = Image.open(io.BytesIO(base64.b64decode(reply["sheet"]))).convert("RGBA")
        blues = [c for c in colours_in(sheet) if c[2] > max(c[0], c[1]) + 20]
        self.assertTrue(blues, "the drawing's blue survives the game's palette")

    def test_the_reference_palette_sends_the_reference_coloured(self):
        _, body = self._drawn({"mode": "prompt", "prompt": "a gunship", "guide": png(ship_cell()), "guideKind": "ship", "palette": "reference"})
        self.assertFalse(is_grey(Image.open(io.BytesIO(base64.b64decode(body["init_image"]["base64"]))).convert("RGBA")))

    def test_a_bomb_as_the_reference_is_blown_up(self):
        bomb = graphics.reference_cell("bombs", graphics.load_template(stock("bombs")))
        _, body = self._drawn({"mode": "prompt", "prompt": "a round ship", "guide": png(bomb), "guideKind": "bombs"})
        box = Image.open(io.BytesIO(base64.b64decode(body["init_image"]["base64"]))).getchannel("A").getbbox()
        self.assertGreater(box[2] - box[0], 60)

    def test_a_named_palette_on_stock_style_ships_and_another_take(self):
        reply = service.generate({"mode": "prompt", "prompt": "a bronze gunship", "palette": "ember"})
        self.assertLessEqual(colours_in(self._sheet(reply)), set(palettes.NAMED["ember"]))
        again = service.generate({"mode": "prompt", "batch": reply["batch"]})
        self.assertLessEqual(colours_in(self._sheet(again)), set(palettes.NAMED["ember"]), "Another take keeps it")

    def test_no_reference_no_palette_is_as_before(self):
        self._sheet(service.generate({"mode": "prompt", "prompt": "a bronze gunship"}))
        self.assertTrue(self.sent[0]["description"].startswith("An original design"))

    def test_what_i_describe_with_a_reference_starts_from_it(self):
        """Draw it as: What I describe (creative) over a reference: PixelLab's drawing starts from the reference."""
        art = Image.new("RGBA", (128, 128))
        art.paste((200, 60, 40, 255), (40, 30, 88, 100))
        with mock.patch("requests.post", return_value=mock.Mock(ok=True, status_code=200, json=lambda: {"image": {"base64": png(art)}})) as post:
            reply = service.generate({"mode": "prompt", "prompt": "a white cat", "creative": True,
                                      "guide": png(ship_cell()), "guideKind": "ship", "palette": "ice"})
        body = post.call_args.kwargs["json"]
        self.assertIn("init_image", body)
        self.assertTrue(is_grey(Image.open(io.BytesIO(base64.b64decode(body["init_image"]["base64"]))).convert("RGBA")))
        self.assertEqual(body["init_image_strength"], shipgen.GUIDE_STRENGTH)
        self.assertIn("a white cat", body["description"])
        sheet = Image.open(io.BytesIO(base64.b64decode(reply["sheet"]))).convert("RGBA")
        self.assertLessEqual(colours_in(sheet), set(palettes.NAMED["ice"]))

    def test_what_i_describe_without_a_reference_has_no_init_image(self):
        art = Image.new("RGBA", (128, 128))
        art.paste((200, 60, 40, 255), (40, 30, 88, 100))
        with mock.patch("requests.post", return_value=mock.Mock(ok=True, status_code=200, json=lambda: {"image": {"base64": png(art)}})) as post:
            service.generate({"mode": "prompt", "prompt": "a white cat", "creative": True})
        self.assertNotIn("init_image", post.call_args.kwargs["json"])

    def test_a_font_cant_guide_a_ship(self):
        with self.assertRaises(service.Refused):
            service.generate({"mode": "prompt", "prompt": "x", "guide": png(ship_cell()), "guideKind": "tallfont"})
        self.assertEqual(self.sent, [])


if __name__ == "__main__":
    unittest.main()
