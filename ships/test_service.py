"""Run: python3 -m unittest test_service (needs Pillow and requests)."""

import base64
import io
import os
import unittest
from unittest import mock

from PIL import Image

import service
import shipgen
import test_tripo_ship


def frames(sheet_b64: str) -> list[Image.Image]:
    sheet = Image.open(io.BytesIO(base64.b64decode(sheet_b64)))
    assert sheet.size == (360, 144), sheet.size
    return [sheet.crop((i % 10 * 36, i // 10 * 36, i % 10 * 36 + 36, i // 10 * 36 + 36)) for i in range(40)]


class SheetContract(unittest.TestCase):
    def test_random_sheet_is_40_headings_nose_up_clockwise(self):
        reply = service.generate({"mode": "random", "seed": 7})
        self.assertTrue(reply["ok"])
        self.assertEqual(reply["seed"], 7)
        f = frames(reply["sheet"])
        self.assertTrue(all(fr.getchannel("A").getbbox() for fr in f), "every heading draws")
        up = f[0].getchannel("A").getbbox()
        right = f[10].getchannel("A").getbbox()
        # 90 degrees clockwise (frame 10) turns the frame-0 bounding box on its side.
        self.assertAlmostEqual(up[3] - up[1], right[2] - right[0], delta=2)
        self.assertAlmostEqual(up[2] - up[0], right[3] - right[1], delta=2)
        # Clockwise: what was at the top of frame 0 is at the right of frame 10.
        top_heavy = sum(1 for y in range(18) for x in range(36) if f[0].getpixel((x, y))[3]) - \
            sum(1 for y in range(18, 36) for x in range(36) if f[0].getpixel((x, y))[3])
        right_heavy = sum(1 for x in range(18, 36) for y in range(36) if f[10].getpixel((x, y))[3]) - \
            sum(1 for x in range(18) for y in range(36) if f[10].getpixel((x, y))[3])
        self.assertEqual(top_heavy > 0, right_heavy > 0)
        self.assertNotEqual(top_heavy, 0)

    def test_front_moves_the_chosen_frame_to_frame_0(self):
        f = frames(service.generate({"mode": "random", "seed": 11})["sheet"])
        sheet = shipgen._render_ship_files(f)["ship-rotations.png"]
        for front in (20, 7):
            moved = frames(service.front({"sheet": base64.b64encode(sheet).decode(), "frame": front})["sheet"])
            for i in range(40):
                self.assertEqual(moved[i].tobytes(), f[(i + front) % 40].tobytes(), (front, i))

    def test_refusals(self):
        with self.assertRaises(service.Refused):
            service.generate({"mode": "nope"})
        with self.assertRaises(service.Refused):
            service.generate({"mode": "prompt", "prompt": "x" * 501})
        with self.assertRaises(service.Refused):
            service.generate({"mode": "prompt", "creative": True, "prompt": " "})
        with self.assertRaises(service.Refused):
            service.front({"sheet": "not base64!", "frame": 3})
        with self.assertRaises(service.Refused):
            service.front({"sheet": base64.b64encode(b"x").decode(), "frame": 40})


if __name__ == "__main__":
    unittest.main()


class StockStyleTries(unittest.TestCase):
    """Random and prompted ships come from foundation_ships.designer; PixelLab is mocked here."""

    def setUp(self):
        from unittest import mock
        import os
        from foundation_ships import designer
        self.calls = []

        def fake_batch(description, *, seed=None, refs=None, timeout=270):
            self.calls.append(description)
            # Nose-up arrows: three near-twin blues and two clearly different ones per batch.
            sprites = []
            for colour in [(40, 120, 200), (42, 122, 198), (44, 118, 202), (220, 60, 40), (60, 200, 60)]:
                im = Image.new("RGBA", (36, 36))
                for y in range(6, 30):
                    half = (y - 6) // 2
                    for x in range(18 - half, 18 + half + 1):
                        im.putpixel((x, y), (*colour, 255))
                sprites.append(im)
            return sprites

        patches = [
            mock.patch("foundation_ships.stylegen.draw_batch", side_effect=fake_batch),
            mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "test"}),
            mock.patch.object(designer.RandomPool, "refill_soon", lambda self: None),  # no threads
            mock.patch.object(service, "_pool", designer.RandomPool(low=24, keep_per_batch=4)),
        ]
        for p in patches:
            p.start()
            self.addCleanup(p.stop)
        service._tries.clear()

    @staticmethod
    def colour(reply):
        f = frames(reply["sheet"])[0]
        return max((px for px in f.getdata() if px[3] == 255), key=lambda p: p[0] + p[1] + p[2])

    def test_random_is_nose_up_and_try_again_differs(self):
        first = service.generate({"mode": "random"})
        self.assertEqual(len(self.calls), 1)
        f = frames(first["sheet"])
        self.assertTrue(all(fr.getchannel("A").getbbox() for fr in f))
        # Nose-up: the arrow's tip is in the top of frame 0.
        box = f[0].getchannel("A").getbbox()
        top = sum(1 for y in range(box[1], box[1] + 4) for x in range(36) if f[0].getpixel((x, y))[3])
        bottom = sum(1 for y in range(box[3] - 4, box[3]) for x in range(36) if f[0].getpixel((x, y))[3])
        self.assertLess(top, bottom)
        # The pool kept the batch's 4 most different (dropping a near-twin); Try again picks
        # the ones least like what was shown: three different colours in three tries.
        again = service.generate({"mode": "random", "batch": first["batch"]})
        third = service.generate({"mode": "random", "batch": first["batch"]})
        hues = {max(range(3), key=lambda k: self.colour(r)[k]) for r in (first, again, third)}
        self.assertEqual(len(hues), 3)

    def test_prompt_try_again_gives_different_ships_and_draws_the_next_take_ahead(self):
        reply = service.generate({"mode": "prompt", "prompt": "a bronze gunship"})
        tries = service._found(reply["batch"])
        tries._drawing.join()  # the next take is drawn alongside the first, in the background
        self.assertEqual(len(self.calls), 2)
        self.assertTrue(all("bronze gunship" in c for c in self.calls))
        self.assertEqual(sum("Another take" in c for c in self.calls), 1)
        second = service.generate({"mode": "prompt", "batch": reply["batch"]})
        hues = {max(range(3), key=lambda k: self.colour(r)[k]) for r in (reply, second)}
        self.assertEqual(len(hues), 2, "the second isn't a repaint of the first")
        self.assertTrue(second["ready"], "the next take is already drawn")
        service.generate({"mode": "prompt", "batch": reply["batch"]})  # uses the take drawn ahead
        tries._drawing and tries._drawing.join()
        self.assertEqual(len(self.calls), 3, "and draws the one after that ahead")

    def test_a_run_of_tries_has_a_cap_on_paid_batches(self):
        from foundation_ships import designer
        tries = designer.Tries(prompt="a bronze gunship", max_batches=2)
        with self.assertRaises(RuntimeError):
            for _ in range(20):
                tries.next()
        self.assertEqual(len(self.calls), 2)

    def test_an_unknown_token_without_a_prompt_has_expired(self):
        with self.assertRaises(service.Refused) as gone:
            service.generate({"mode": "prompt", "batch": "nope"})
        self.assertEqual(gone.exception.status, 410)


class StyleRequest(unittest.TestCase):
    """What is sent to PixelLab's style endpoint (requests mocked)."""

    def test_one_or_two_stock_refs_and_an_original_brief(self):
        from unittest import mock
        import os
        from foundation_ships import stylegen
        sent = []
        art = Image.new("RGBA", (36, 36))
        for y in range(8, 28):
            for x in range(10, 26):
                art.putpixel((x, y), (200, 100, 50, 255))
        buf = io.BytesIO()
        art.save(buf, "PNG")
        done = {"status": "completed", "last_response": {"images": [{"base64": base64.b64encode(buf.getvalue()).decode()}]}}

        def post(url, json, headers, timeout):
            sent.append(json)
            return mock.Mock(ok=True, status_code=202, json=lambda: {"background_job_id": "j"})

        with mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}), \
                mock.patch("requests.post", side_effect=post), \
                mock.patch("requests.get", return_value=mock.Mock(ok=True, json=lambda: done)), \
                mock.patch("time.sleep"):
            for seed in range(6):
                self.assertEqual(len(stylegen.draw_batch("a bronze gunship", seed=seed)), 1)
        counts = {len(body["style_images"]) for body in sent}
        self.assertTrue(counts <= {1, 2} and counts, counts)
        for body in sent:
            self.assertTrue(body["description"].startswith(stylegen.ORIGINAL))
            self.assertIn("a bronze gunship", body["description"])
            self.assertIn("Do not copy", body["style_description"])
            self.assertEqual({(r["width"], r["height"]) for r in body["style_images"]}, {(36, 36)})


class PictureParts(unittest.TestCase):
    """/picture: one part of a HUD icon drawn to size (the cell editor's Prompt)."""

    def _drawn(self, *_a, **_k):
        from PIL import Image
        img = Image.new("RGBA", (40, 20), (0, 0, 0, 0))
        img.paste((200, 40, 40, 255), (0, 0, 40, 20))
        return img

    def test_contents_keep_their_shape_and_parts_fill_the_size(self):
        import base64, io
        from PIL import Image
        with mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}), \
                mock.patch.object(service.graphics, "pixel_lab_sprite", side_effect=self._drawn):
            out = service.picture({"prompt": "a key", "width": 21, "height": 20, "layer": "contents"})
            img = Image.open(io.BytesIO(base64.b64decode(out["sheet"])))
            self.assertEqual(img.size, (21, 20))
            self.assertIsNotNone(img.getchannel("A").getbbox())
            self.assertLess(img.getchannel("A").getbbox()[3] - img.getchannel("A").getbbox()[1], 20)  # wide picture, fitted
            out = service.picture({"prompt": "dark steel", "width": 21, "height": 20, "layer": "background"})
            bg = Image.open(io.BytesIO(base64.b64decode(out["sheet"])))
            self.assertEqual(bg.getchannel("A").getbbox(), (0, 0, 21, 20))

    def test_bad_requests_are_refused_before_anything_is_paid_for(self):
        with mock.patch.dict(os.environ, {"PIXEL_LAB_API_KEY": "k"}), \
                mock.patch.object(service.graphics, "pixel_lab_sprite", side_effect=AssertionError("paid")):
            for body in ({"prompt": "", "width": 8, "height": 8, "layer": "contents"},
                         {"prompt": "x", "width": 500, "height": 8, "layer": "contents"},
                         {"prompt": "x", "width": 8, "height": 8, "layer": "sky"},
                         {"prompt": "x", "width": "8", "height": 8, "layer": "frame"}):
                with self.assertRaises(service.Refused):
                    service.picture(body)


class TripoRoute(unittest.TestCase):
    """engine "tripo" goes to tripo_ship (a fake model maker and renderer here: nothing is paid for)."""

    def setUp(self):
        import json
        import shutil
        import tempfile

        import tripo_ship

        self.tripo_ship, self.json = tripo_ship, json
        self.dir = tempfile.mkdtemp(prefix="tripo-route-")
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.sheet = test_tripo_ship.SHEET
        self.render_fails = 0
        self.creates = 0
        route = self

        class FakeTripo:
            def generate(self, brief, glb, log=print):
                route.creates += 1
                log("tripo: task fake-1 started")
                with open(glb, "wb") as f:
                    f.write(test_tripo_ship.GLB)

            def resume(self, task, glb, log=print):
                with open(glb, "wb") as f:
                    f.write(test_tripo_ship.GLB)

        def render(glb, out):
            if self.render_fails:
                self.render_fails -= 1
                raise tripo_ship.RenderError("fake")
            return self.sheet

        maker = tripo_ship.Maker(ledger=tripo_ship.Ledger(os.path.join(self.dir, "ledger.json")),
                                 provider=FakeTripo(), render_fn=render)
        for p in (mock.patch.object(service, "_tripo", maker),
                  mock.patch.dict(os.environ, {tripo_ship.KEY_ENV: "k"}),
                  mock.patch.object(tripo_ship, "blender", lambda: "/fake/blender")):
            p.start()
            self.addCleanup(p.stop)

    def test_a_tripo_ship_comes_back_as_a_sheet(self):
        reply = service.generate({"mode": "prompt", "engine": "tripo", "prompt": "a red interceptor"})
        self.assertEqual(base64.b64decode(reply["sheet"]), self.sheet)
        self.assertEqual(reply["engine"], "tripo")
        self.assertTrue(reply["batch"])
        self.assertEqual(self.creates, 1)

    def test_bad_tripo_requests_are_refused_before_anything_is_paid_for(self):
        for body in ({"mode": "random", "engine": "tripo"}, {"mode": "prompt", "engine": "tripo", "prompt": " "},
                     {"mode": "prompt", "engine": "tripo", "prompt": "x" * 501},
                     {"mode": "prompt", "engine": "other", "prompt": "a ship"}):
            with self.assertRaises(service.Refused) as r:
                service.generate(body)
            self.assertEqual(r.exception.status, 400, body)
        self.assertEqual(self.creates, 0)

    def test_over_http_a_failed_render_carries_its_free_retry_and_health_says_tripo(self):
        import threading
        import urllib.error
        import urllib.request
        from http.server import ThreadingHTTPServer

        server = ThreadingHTTPServer(("127.0.0.1", 0), service.Handler)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        url = f"http://127.0.0.1:{server.server_address[1]}"

        def post(body):
            req = urllib.request.Request(url + "/generate", data=self.json.dumps(body).encode(), method="POST",
                                         headers={"Content-Type": "application/json"})
            try:
                with urllib.request.urlopen(req, timeout=30) as r:
                    return r.status, self.json.load(r)
            except urllib.error.HTTPError as e:
                with e:
                    return e.code, self.json.load(e)

        with urllib.request.urlopen(url + "/health", timeout=10) as r:
            self.assertIs(self.json.load(r)["tripo"], True)
        self.render_fails = 1
        status, body = post({"mode": "prompt", "engine": "tripo", "prompt": "a ship"})
        self.assertEqual(status, 502)
        self.assertFalse(body["ok"])
        self.assertTrue(body["batch"])
        status, body = post({"mode": "prompt", "engine": "tripo", "batch": body["batch"]})
        self.assertEqual(status, 200)
        self.assertEqual(base64.b64decode(body["sheet"]), self.sheet)
        self.assertEqual(self.creates, 1)
