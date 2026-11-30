"""The energy digits in a new number style: they must read as numbers and stay steady."""

import base64
import io
import os
import random
import unittest
from unittest import mock

from PIL import Image, ImageChops

import digits
import graphics

GFX = os.path.join(os.path.dirname(__file__), "..", "src", "Dare.Arenas", "Web", "gfx")


def stock() -> bytes:
    with open(os.path.join(GFX, "engyfont.bm2"), "rb") as f:
        return f.read()


def load(png: bytes) -> Image.Image:
    return graphics.load_template(png)


def cell(sheet: Image.Image, d: int) -> Image.Image:
    return sheet.crop((d * 16, 0, d * 16 + 16, 24))


def reads_as(c: Image.Image, fmt: str, lean: float = 0.0) -> int:
    score = digits.likeness(c, fmt, lean)
    return max(range(10), key=score.__getitem__)


def answer(img: Image.Image):
    """A PixelLab reply carrying `img`."""
    buf = io.BytesIO()
    img.save(buf, "PNG")
    reply = mock.Mock(ok=True, status_code=200)
    reply.json.return_value = {"image": {"base64": base64.b64encode(buf.getvalue()).decode()}}
    return reply


def restyled(fmt: str, lean: float = 0.0, order=range(10)) -> Image.Image:
    """A stand-in for PixelLab's answer: the guide recoloured orange, its digits in `order`."""
    g = digits.guide(fmt, lean)
    out = Image.new("RGBA", g.size, (0, 0, 0, 0))
    for place, d in enumerate(order):
        x, y = digits._place(d)
        piece = g.crop((x, y, x + 32, y + 48))
        r, gg, b, a = piece.split()
        piece = Image.merge("RGBA", (r, gg.point(lambda v: v * 6 // 10), b.point(lambda v: v // 4), a))
        out.alpha_composite(piece, digits._place(place))
    return out


class CodeDrawn(unittest.TestCase):
    """Random: a number format drawn by code."""

    def test_every_format_reads_and_stays_steady(self):
        tpl = load(stock())
        for fmt in digits.FORMATS:
            with self.subTest(fmt=fmt):
                sheet = digits.new_digits(tpl, random.Random(3), fmt)
                self.assertEqual(sheet.size, (160, 24))
                boxes = []
                for d in range(10):
                    lit, ghost = digits.shape(fmt, d)
                    self.assertEqual(reads_as(_as_cell(lit), fmt), d, f"{d} reads as itself")
                    # (a display's unlit segments or dots count: they are part of its box)
                    boxes.append((ImageChops.lighter(lit, ghost) if fmt in ("segment", "dots") else lit).getbbox())
                # same height and baseline for all ten (the 1 may be narrower)
                self.assertEqual(len({(b[1], b[3]) for b in boxes}), 1, boxes)
                for b in boxes:
                    self.assertTrue(b[0] >= 0 and b[2] <= 16 and b[3] <= 23, b)

    def test_random_through_the_generator(self):
        png = graphics.generate("engyfont", "new", stock(), seed=5)
        self.assertEqual(load(png).size, (160, 24))
        self.assertNotEqual(png, graphics.generate("engyfont", "new", stock(), seed=6))

    def test_the_wrong_size_is_refused(self):
        buf = io.BytesIO()
        Image.new("RGB", (100, 24), (9, 9, 9)).save(buf, "PNG")
        with self.assertRaises(graphics.GraphicError):
            graphics.generate("engyfont", "new", buf.getvalue(), seed=1)


def _as_cell(lit: Image.Image) -> Image.Image:
    c = Image.new("RGBA", lit.size, (200, 200, 200, 0))
    c.putalpha(lit)
    return c


class FromADescription(unittest.TestCase):
    """Prompt: one PixelLab call redraws a guide of 0..9; the code cuts, fits and checks."""

    def test_the_description_picks_the_format(self):
        self.assertEqual(digits.format_for("green LCD calculator")[0], "segment")
        self.assertEqual(digits.format_for("retro arcade")[0], "pixel")
        self.assertEqual(digits.format_for("stadium scoreboard")[0], "dots")
        self.assertEqual(digits.format_for("molten lava")[0], "round")
        self.assertGreater(digits.format_for("racing italic chrome")[1], 0)
        self.assertEqual(digits.format_for(graphics.again("molten lava", 1, random.Random(4)))[0], "round",
                         "Try again keeps the format")

    def test_one_call_with_the_guide(self):
        with mock.patch.object(digits.requests, "post", return_value=answer(restyled("round"))) as post, \
                mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}):
            picture = graphics.draw_picture("engyfont", "molten lava", seed=2)
        self.assertEqual(post.call_count, 1)
        body = post.call_args.kwargs["json"]
        self.assertIn("molten lava", body["description"])
        self.assertEqual(body["init_image_strength"], digits.GUIDE_STRENGTH)
        self.assertEqual((body["image_size"]["width"], body["image_size"]["height"]), digits.GUIDE_SIZE)
        png = graphics.from_picture("engyfont", stock(), picture)
        sheet = load(png)
        for d in range(10):
            self.assertEqual(reads_as(cell(sheet, d), "round"), d)

    def test_digits_drawn_out_of_order_are_put_right_or_stood_in_for(self):
        # PixelLab rewrote the order: 0 1 2 3 4 4 5 6 7 8 (no 9)
        picture = restyled("round", order=[0, 1, 2, 3, 4, 4, 5, 6, 7, 8])
        picture.info["digit_format"] = "round:0.0"
        sheet, how = digits.from_drawing(picture, load(stock()))
        for d in range(10):
            self.assertEqual(reads_as(cell(sheet, d), "round"), d, how)
        self.assertEqual(how[9], "turned", "a 6 turned over is the 9")
        self.assertNotIn("missing", how)

    def test_an_unreadable_drawing_still_gives_a_working_counter(self):
        scribble = Image.new("RGBA", digits.GUIDE_SIZE, (0, 0, 0, 0))
        for d in range(10):
            x, y = digits._place(d)
            scribble.paste((230, 120, 40, 255), (x + 4, y + 4, x + 28, y + 44))  # a solid block, not a digit
        scribble.info["digit_format"] = "square:0.0"
        sheet, how = digits.from_drawing(scribble, load(stock()))
        self.assertEqual(how, ["painted"] * 10)
        for d in range(10):
            self.assertEqual(reads_as(cell(sheet, d), "square"), d)
        colours = {px[:3] for px in cell(sheet, 5).getdata() if px[3]}
        self.assertIn((230, 120, 40), colours, "painted in the drawing's colours")


if __name__ == "__main__":
    unittest.main()
