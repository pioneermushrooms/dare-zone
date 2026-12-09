"""Run: python3 -m unittest test_tripo_ship (standard library only).

Tripo is a fake HTTP server on this machine: no test ever reaches the real service or pays for
anything (a guard fails any request to another host). Blender is a fake program, except in the
optional test at the end, which runs a real Blender when one is installed and never calls Tripo.
"""

import datetime
import hashlib
import json
import os
import re
import shutil
import stat
import struct
import sys
import tempfile
import threading
import unittest
import urllib.parse
import zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from unittest import mock

import tripo_ship
from vendor.ship_kit import providers
from vendor.ship_kit.providers import tripo

HERE = os.path.dirname(os.path.abspath(__file__))
GLB = b"glTF" + b"\x02\x00\x00\x00" + b"\x00" * 64


def png(width: int, height: int) -> bytes:
    """A real (blank) RGBA PNG of that size."""
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    rows = b"".join(b"\x00" + b"\x00" * width * 4 for _ in range(height))
    return (tripo_ship.PNG_SIGNATURE + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))


SHEET = png(360, 144)


class FakeTripo:
    """Tripo's three endpoints. `status` is what a task reports; `ledger_at_create` records the
    ledger file's calls at the moment each create arrives."""

    def __init__(self, ledger_path: str):
        self.creates = 0
        self.task_checks = 0
        self.downloads = 0
        self.status = "success"
        self.fail_downloads = 0  # this many downloads answer 404 first
        self.create_answer = None  # e.g. an HTTP error code for the create
        self.hold = threading.Event()  # tasks stay "running" until set
        self.hold.set()
        self.ledger_path = ledger_path
        self.ledger_at_create: list[int] = []
        fake = self

        class Handler(BaseHTTPRequestHandler):
            def _json(self, code, payload):
                data = json.dumps(payload).encode()
                self.send_response(code)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def do_POST(self):  # noqa: N802
                self.rfile.read(int(self.headers.get("Content-Length") or 0))
                assert self.headers.get("Authorization") == "Bearer test-key"
                fake.creates += 1
                try:
                    with open(fake.ledger_path, encoding="utf-8") as f:
                        fake.ledger_at_create.append(len(json.load(f)["calls"]))
                except FileNotFoundError:
                    fake.ledger_at_create.append(0)
                if fake.create_answer:
                    self._json(fake.create_answer, {"code": 1, "message": "no"})
                    return
                self._json(200, {"code": 0, "data": {"task_id": f"task-{fake.creates}"}})

            def do_GET(self):  # noqa: N802
                path = urllib.parse.urlsplit(self.path).path
                if path.startswith("/v3/tasks/"):
                    fake.task_checks += 1
                    status = fake.status if fake.hold.is_set() else "running"
                    out = {"model_url": f"http://127.0.0.1:{fake.port}/model.glb"} if status == "success" else {}
                    self._json(200, {"code": 0, "data": {"status": status, "progress": 50, "output": out}})
                elif path == "/model.glb":
                    fake.downloads += 1
                    if fake.fail_downloads > 0:
                        fake.fail_downloads -= 1
                        self.send_response(404)
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    self.send_response(200)
                    self.send_header("Content-Length", str(len(GLB)))
                    self.end_headers()
                    self.wfile.write(GLB)
                else:
                    self._json(404, {})

            def log_message(self, *args):
                pass

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.port = self.server.server_address[1]
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def close(self):
        self.hold.set()
        self.server.shutdown()
        self.server.server_close()


class TripoCase(unittest.TestCase):
    """A Maker against the fake Tripo, a fake renderer and a ledger in a temp folder."""

    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="tripo-test-")
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.ledger_path = os.path.join(self.dir, "state", "tripo-ledger.json")
        self.fake = FakeTripo(self.ledger_path)
        self.addCleanup(self.fake.close)
        real_open = providers._open

        def only_here(req, timeout, local=False):
            host = urllib.parse.urlsplit(req.full_url).hostname
            if host != "127.0.0.1":
                raise AssertionError(f"a test tried to reach {host}")
            return real_open(req, timeout, local)

        for p in (
            mock.patch.dict(os.environ, {tripo_ship.KEY_ENV: "test-key", tripo_ship.DAILY_CAP_ENV: ""}),
            mock.patch.object(tripo, "BASE", f"http://127.0.0.1:{self.fake.port}"),
            mock.patch.object(providers, "ALLOW_LOCAL_FOR_TESTS", True),
            mock.patch.object(providers, "POLL_SECONDS", 0.0),
            mock.patch.object(providers, "_open", only_here),
            mock.patch.object(tripo_ship, "blender", lambda: "/fake/blender"),
        ):
            p.start()
            self.addCleanup(p.stop)
        self.renders = []
        self.render_fails = 0
        self.maker = self.new_maker()

    def new_maker(self):
        return tripo_ship.Maker(ledger=tripo_ship.Ledger(self.ledger_path), render_fn=self.render)

    def render(self, glb, out):
        with open(glb, "rb") as f:
            assert f.read(4) == b"glTF"
        self.renders.append(glb)
        if self.render_fails > 0:
            self.render_fails -= 1
            raise tripo_ship.RenderError("fake Blender failed")
        return SHEET

    def ledger(self):
        with open(self.ledger_path, encoding="utf-8") as f:
            return json.load(f)["calls"]

    def make(self, words="a red interceptor", wait=10.0):
        return tripo_ship.Maker.answer(self.maker.start(words), wait)


class Making(TripoCase):
    def test_a_model_is_made_rendered_and_recorded_with_its_task(self):
        reply = self.make()
        self.assertEqual(reply["sheet"], SHEET)
        self.assertEqual(reply["engine"], "tripo")
        self.assertEqual(self.fake.creates, 1)
        calls = self.ledger()
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0]["task"], "task-1")
        self.assertEqual(calls[0]["day"], datetime.datetime.now(datetime.timezone.utc).date().isoformat())

    def test_the_call_is_recorded_before_it_is_made(self):
        self.make()
        self.make()
        self.assertEqual(self.fake.ledger_at_create, [1, 2])

    def test_without_a_key_nothing_is_sent_or_recorded(self):
        with mock.patch.dict(os.environ, {tripo_ship.KEY_ENV: ""}):
            with self.assertRaises(tripo_ship.Refused) as r:
                self.maker.start("a ship")
        self.assertEqual(r.exception.status, 503)
        self.assertEqual(self.fake.creates, 0)
        self.assertFalse(os.path.exists(self.ledger_path))

    def test_without_blender_nothing_is_sent(self):
        with mock.patch.object(tripo_ship, "blender", lambda: None):
            with self.assertRaises(tripo_ship.Refused) as r:
                self.maker.start("a ship")
        self.assertEqual(r.exception.status, 503)
        self.assertEqual(self.fake.creates, 0)

    def test_the_daily_cap_holds_and_survives_a_restart(self):
        with mock.patch.dict(os.environ, {tripo_ship.DAILY_CAP_ENV: "2"}):
            self.make()
            self.make()
            with self.assertRaises(tripo_ship.Refused) as r:
                self.maker.start("a third")
            self.assertEqual(r.exception.status, 429)
            self.maker = self.new_maker()  # the service restarted
            with self.assertRaises(tripo_ship.Refused):
                self.maker.start("a third")
        self.assertEqual(self.fake.creates, 2)

    def test_the_default_cap_is_20_a_day_and_yesterday_does_not_count(self):
        yesterday = (datetime.datetime.now(datetime.timezone.utc) - datetime.timedelta(days=1)).date().isoformat()
        today = datetime.datetime.now(datetime.timezone.utc).date().isoformat()
        os.makedirs(os.path.dirname(self.ledger_path))
        calls = [{"id": str(i), "day": yesterday, "task": None} for i in range(30)]
        calls += [{"id": f"t{i}", "day": today, "task": None} for i in range(19)]
        with open(self.ledger_path, "w", encoding="utf-8") as f:
            json.dump({"calls": calls}, f)
        self.make()  # the 20th today
        with self.assertRaises(tripo_ship.Refused):
            self.maker.start("the 21st")
        self.assertEqual(self.fake.creates, 1)

    def test_an_unreadable_ledger_stops_every_call(self):
        os.makedirs(os.path.dirname(self.ledger_path))
        with open(self.ledger_path, "w", encoding="utf-8") as f:
            f.write("{not json")
        with self.assertRaises(tripo_ship.Refused) as r:
            self.maker.start("a ship")
        self.assertEqual(r.exception.status, 503)
        self.assertEqual(self.fake.creates, 0)

    def test_one_model_at_a_time(self):
        self.fake.hold.clear()
        first = self.maker.start("the first")
        with self.assertRaises(tripo_ship.Refused) as r:
            self.maker.start("the second")
        self.assertEqual(r.exception.status, 429)
        self.fake.hold.set()
        self.assertEqual(tripo_ship.Maker.answer(first, 10)["sheet"], SHEET)
        self.make("the second, now")
        self.assertEqual(self.fake.creates, 2)
        self.assertEqual(len(self.ledger()), 2)

    def test_a_slow_model_answers_pending_then_is_picked_up_with_its_token(self):
        self.fake.hold.clear()
        job = self.maker.start("a slow one")
        reply = tripo_ship.Maker.answer(job, 0.05)
        self.assertTrue(reply["pending"])
        self.assertNotIn("sheet", reply)
        self.fake.hold.set()
        again = self.maker.again(reply["batch"])
        self.assertEqual(tripo_ship.Maker.answer(again, 10)["sheet"], SHEET)
        self.assertEqual(self.fake.creates, 1)

    def test_an_unknown_token_has_expired(self):
        with self.assertRaises(tripo_ship.Refused) as r:
            self.maker.again("nope")
        self.assertEqual(r.exception.status, 410)


class Failures(TripoCase):
    def test_a_failed_render_is_rendered_again_free_from_the_same_model(self):
        self.render_fails = 1
        job = self.maker.start("a ship")
        with self.assertRaises(tripo_ship.Refused) as r:
            tripo_ship.Maker.answer(job, 10)
        self.assertEqual(r.exception.status, 502)
        self.assertEqual(r.exception.token, job.token)
        reply = tripo_ship.Maker.answer(self.maker.again(r.exception.token), 10)
        self.assertEqual(reply["sheet"], SHEET)
        self.assertEqual(self.fake.creates, 1)
        self.assertEqual(self.fake.downloads, 1)
        self.assertEqual(len(self.renders), 2)
        self.assertEqual(len(self.ledger()), 1)

    def test_a_failed_download_is_fetched_again_free_from_the_same_task(self):
        self.fake.fail_downloads = 1
        job = self.maker.start("a ship")
        with self.assertRaises(tripo_ship.Refused) as r:
            tripo_ship.Maker.answer(job, 10)
        self.assertEqual(r.exception.token, job.token)
        reply = tripo_ship.Maker.answer(self.maker.again(r.exception.token), 10)
        self.assertEqual(reply["sheet"], SHEET)
        self.assertEqual(self.fake.creates, 1)
        self.assertEqual(self.fake.downloads, 2)

    def test_a_failed_task_is_not_offered_again(self):
        self.fake.status = "failed"
        job = self.maker.start("a ship")
        with self.assertRaises(tripo_ship.Refused) as r:
            tripo_ship.Maker.answer(job, 10)
        self.assertIsNone(r.exception.token)
        self.assertIn("another description", str(r.exception))
        self.assertEqual(self.fake.creates, 1)
        # the slot is free again for the next model
        self.fake.status = "success"
        self.make()

    def test_a_refused_create_is_counted_and_never_retried(self):
        self.fake.create_answer = 402
        job = self.maker.start("a ship")
        with self.assertRaises(tripo_ship.Refused) as r:
            tripo_ship.Maker.answer(job, 10)
        self.assertEqual(str(r.exception), "Tripo is out of credits.")
        self.assertIsNone(r.exception.token)
        self.assertEqual(self.fake.creates, 1)
        self.assertEqual(len(self.ledger()), 1)

    def test_a_server_error_on_create_is_not_retried(self):
        self.fake.create_answer = 500
        job = self.maker.start("a ship")
        with self.assertRaises(tripo_ship.Refused) as r:
            tripo_ship.Maker.answer(job, 10)
        self.assertEqual(self.fake.creates, 1)
        # no task was made, so there is nothing to fetch for free: no token to ask again with
        self.assertIsNone(r.exception.token)
        with self.assertRaises(tripo_ship.Refused):
            tripo_ship.Maker.answer(self.maker.again(job.token), 1)
        self.assertEqual(self.fake.creates, 1)


class Rendering(unittest.TestCase):
    """render() with a fake Blender program (a small script) in place of the real one."""

    def setUp(self):
        self.dir = tempfile.mkdtemp(prefix="tripo-render-")
        self.addCleanup(shutil.rmtree, self.dir, True)
        self.seen = os.path.join(self.dir, "seen.json")

    def fake_blender(self, size=(360, 144), code=0):
        exe = os.path.join(self.dir, "blender")
        with open(exe, "w", encoding="utf-8") as f:
            f.write(f"""#!{sys.executable}
import json, os, sys
sys.path.insert(0, {HERE!r})
from test_tripo_ship import png
args = sys.argv[1:]
json.dump({{"args": args, "env": sorted(os.environ)}}, open({self.seen!r}, "w"))
out = args[args.index("--out") + 1]
open(out, "wb").write(png{size!r})
sys.exit({code})
""")
        os.chmod(exe, os.stat(exe).st_mode | stat.S_IXUSR)
        return exe

    def run_render(self, exe):
        glb = os.path.join(self.dir, "model.glb")
        with open(glb, "wb") as f:
            f.write(GLB)
        env = {"BLENDER": exe, tripo_ship.KEY_ENV: "secret-1", "PIXEL_LAB_API_KEY": "secret-2"}
        with mock.patch.dict(os.environ, env):
            return tripo_ship.render(glb, os.path.join(self.dir, "ship-rotations.png"), timeout=60)

    def test_the_kit_renders_the_model_without_any_key_in_its_environment(self):
        sheet = self.run_render(self.fake_blender())
        self.assertEqual(tripo_ship.sheet_size(sheet), (360, 144))
        with open(self.seen, encoding="utf-8") as f:
            seen = json.load(f)
        args = seen["args"]
        self.assertEqual(args[:5], ["-b", "--factory-startup", "--disable-autoexec", "--python", tripo_ship.SHIPKIT])
        self.assertEqual(args[args.index("--model") + 1], os.path.join(self.dir, "model.glb"))
        self.assertIn("--no-gif", args)
        self.assertNotIn(tripo_ship.KEY_ENV, seen["env"])
        self.assertNotIn("PIXEL_LAB_API_KEY", seen["env"])

    def test_a_sheet_of_the_wrong_size_is_refused(self):
        with self.assertRaises(tripo_ship.RenderError):
            self.run_render(self.fake_blender(size=(36, 36)))

    def test_a_failed_blender_is_a_render_error(self):
        with self.assertRaises(tripo_ship.RenderError):
            self.run_render(self.fake_blender(code=3))

    def test_sheet_size_reads_only_pngs(self):
        self.assertEqual(tripo_ship.sheet_size(SHEET), (360, 144))
        self.assertIsNone(tripo_ship.sheet_size(b"GIF89a" + b"\x00" * 30))


class Vendored(unittest.TestCase):
    def test_the_ship_kit_files_are_unchanged(self):
        folder = os.path.join(HERE, "vendor", "ship_kit")
        with open(os.path.join(folder, "SOURCE.md"), encoding="utf-8") as f:
            listed = dict(re.findall(r"^\| `([^`]+)` \| `([0-9a-f]{64})` \|$", f.read(), re.M))
        self.assertEqual(sorted(listed), ["prompts.py", "providers/__init__.py", "providers/tripo.py",
                                          "shipkit.py", "shipsheet.py"])
        for name, want in listed.items():
            with open(os.path.join(folder, name), "rb") as f:
                self.assertEqual(hashlib.sha256(f.read()).hexdigest(), want, name)

    def test_the_licence_comes_with_them(self):
        folder = os.path.join(HERE, "vendor", "ship_kit")
        with open(os.path.join(folder, "COPYING"), encoding="utf-8") as f:
            text = f.read()
        self.assertIn("GNU GENERAL PUBLIC LICENSE", text)
        self.assertIn("Version 2, June 1991", text)
        with open(os.path.join(folder, "SOURCE.md"), encoding="utf-8") as f:
            self.assertIn("GPL-2.0-or-later", f.read())

    def test_the_brief_is_the_kits_3d_brief(self):
        self.assertTrue(tripo_ship.prompts.brief_3d("a red interceptor").startswith("a red interceptor. "))


@unittest.skipUnless(tripo_ship.blender(), "Blender is not installed (set BLENDER to run this)")
class RealBlender(unittest.TestCase):
    """The kit's own test fighter through the real Blender: no Tripo, nothing paid."""

    def test_the_kit_renders_a_sheet_the_game_reads(self):
        folder = tempfile.mkdtemp(prefix="tripo-blender-")
        self.addCleanup(shutil.rmtree, folder, True)
        glb = os.path.join(folder, "fighter.glb")
        import subprocess
        subprocess.run([tripo_ship.blender(), "-b", "--factory-startup", "--disable-autoexec", "--python", tripo_ship.SHIPKIT, "--",
                        "--make-test-ship", glb, "--out", os.path.join(folder, "made.png"), "--no-gif"],
                       check=True, capture_output=True, timeout=300)
        sheet = tripo_ship.render(glb, os.path.join(folder, "ship-rotations.png"), timeout=300)
        self.assertEqual(tripo_ship.sheet_size(sheet), (360, 144))


if __name__ == "__main__":
    unittest.main()
