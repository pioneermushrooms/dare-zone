"""Foundation ship service: the ship generator behind a small loopback HTTP API.

Only the zone's web server talks to it (it listens on 127.0.0.1); the zone checks the
pilot is signed in and rate-limits them before a request gets here. The PixelLab key is
read from this process's environment (PIXEL_LAB_API_KEY), so it never leaves the server.

    POST /generate  {"mode": "random"}                      a stock-style ship from the pool
                    {"mode": "prompt", "prompt": "..."}       a stock-style ship for the prompt
                    {"mode": "prompt", "prompt": "...", "creative": true}   any subject (Maigent's path)
                    {..., "batch": "<token>"}                 Try again: a ship unlike those shown
      -> 200 {"ok": true, "sheet": <base64 ship-rotations.png>, "art": <base64>|null, "seed": n|null,
              "batch": "<token>", "ready": <whether the next Try again is instant>}
      -> 4xx/5xx {"ok": false, "message": "..."}
    POST /front     {"sheet": <base64 ship-rotations.png>, "frame": 0-39}   that frame becomes the front
      -> 200 {"ok": true, "sheet": <base64>}
    POST /graphic   {"kind", "mode": "recolor"|"new", "template": <base64 current sheet>}
                    {..., "look": "clean"|"game"|"reference", "rows": [sheet rows], "halo", "crackle", "tints",
                     "reference": <base64 sheet>}   how a drawing becomes the sheet (graphics.Look)
                    {"kind", "mode": "picture", "picture": <base64>, "template": ..., look...}   an upload
    Prompts (/generate and /graphic) also take "guide": <base64 picture> with "guideKind" (Restyle: one frame
    of a picture palettes.guided_by allows, redrawn in the description by PixelLab's edit-image) and
    "palette" (palettes.NAMES) the drawing is kept to.
    POST /picture   {"prompt", "width", "height", "layer"}: one part of a HUD icon drawn to size
                    {"kind", "mode": "prompt", "prompt": "...", "template": ...}   drawn from a description
                    {"kind", "mode": "prompt", "batch": "<token>", "template": ...}  Try again: unlike those shown
      -> 200 {"ok": true, "sheet": <base64, the template's size and layout>, "batch"?, "ready"?}
    Tripo (a test option, tripo_ship.py): a 3D model rendered into the sheet by Blender
    POST /generate  {"mode": "prompt", "engine": "tripo", "prompt": "..."}   a new model (paid)
                    {"mode": "prompt", "engine": "tripo", "batch": "<token>"} that one: still being made,
                                                                             made, or made again (free)
      -> 200 {"ok": true, "sheet", "batch", "engine": "tripo"} or {"ok": true, "pending": true, "batch"}
      -> 4xx/5xx {"ok": false, "message", "batch"?: <asking again with it is free and may work>}
    GET  /health    -> 200 {"ok": true, "prompt": <whether a PixelLab key is set>,
                            "tripo": <whether Tripo ships can be made: a key and Blender>}

Run: python3 service.py [--port 8089]
"""

import argparse
import base64
import binascii
import json
import logging
import os
import secrets
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import graphics
import palettes
import tripo_ship
from foundation_ships import designer, shipgen

MAX_BODY = 3 * 1024 * 1024  # a sheet, a reference and an uploaded picture, base64
MAX_PROMPT = 500
# PixelLab is paid: one prompted ship at a time across the zone, and a short gap between them
# (the same pacing the Discord bot uses).
PAID_GAP_SECONDS = 15.0
DEFAULT_PROMPT = (
    "A modern sci-fi interceptor with broad swept wings, a prominent cockpit, "
    "sculpted armor, and recessed twin engines."
)

log = logging.getLogger("dare-ships")
_paid = threading.Lock()
_next_paid = 0.0


class Refused(Exception):
    def __init__(self, status: int, message: str, batch: str | None = None):
        super().__init__(message)
        self.status = status
        self.batch = batch  # asking again with it is free and may work (Tripo)


def _b64(data: bytes | None) -> str | None:
    return base64.b64encode(data).decode("ascii") if data else None


# Stock-style ships come from foundation_ships.designer, the same code the Discord bot uses.
# Random hands ships out of a shared pool; each pilot's run of tries (a prompt, or Random) is
# kept under a token so Try again shows a ship unlike the ones they've seen.
TRIES_TTL = 30 * 60
MAX_TRIES = 300
_pool = designer.RandomPool()
_tries: dict[str, tuple[float, designer.Tries]] = {}
_tries_lock = threading.Lock()


def _has_key() -> bool:
    return bool(os.environ.get("PIXEL_LAB_API_KEY", "").strip())


def _keep(tries: designer.Tries) -> str:
    token = secrets.token_urlsafe(18)
    with _tries_lock:
        now = time.monotonic()
        for key in [k for k, (t, _) in _tries.items() if t < now]:
            del _tries[key]
        if len(_tries) >= MAX_TRIES:
            _tries.pop(next(iter(_tries)))
        _tries[token] = (now + TRIES_TTL, tries)
    return token


def _found(token) -> designer.Tries | None:
    if not isinstance(token, str) or not token:
        return None
    with _tries_lock:
        entry = _tries.get(token)
        if entry is None:
            return None
        _tries[token] = (time.monotonic() + TRIES_TTL, entry[1])
        return entry[1]


def _next(tries: designer.Tries, token: str) -> dict:
    try:
        files = tries.next()
    except designer.Busy as exc:
        raise Refused(429, str(exc)) from exc
    except (ValueError, RuntimeError) as exc:
        raise Refused(502, str(exc)) from exc
    return {
        "ok": True,
        "sheet": _b64(files["ship-rotations.png"]),
        "art": _b64(files.get("ship-art-128.png")),
        "seed": None,
        "batch": token,
        "ready": tries.ready,  # whether Try again is instant
    }


MAX_GUIDE_SIDE = 128  # a reference is one frame of a picture, not a sheet


def _guide(body: dict, kind: str):
    """The reference picture a prompt is guided by ("guide", one frame of a "guideKind" picture), or None."""
    data = _image_field(body, "guide")
    if data is None:
        return None
    if body.get("guideKind") not in palettes.guided_by(kind):
        raise Refused(400, "That picture can't be the reference for this one.")
    try:
        img = graphics.read_picture(data)
    except graphics.GraphicError as exc:
        raise Refused(400, str(exc)) from exc
    if max(img.size) > MAX_GUIDE_SIDE:
        raise Refused(400, "Send one frame of the reference.")
    return img


def _restyle_length(prompt: str) -> None:
    """Restyle's description goes to edit-image inside a brief of its own: refused when it can't fit."""
    if len(prompt) > graphics.RESTYLE_MAX:
        raise Refused(400, f"Keep a restyle description under {graphics.RESTYLE_MAX + 1} characters.")


def _palette(body: dict, guide=None, template=None):
    """The colours a prompted drawing is kept to ("palette"), as (colours, by_light); (None, False) for none."""
    name = body.get("palette")
    try:
        return palettes.resolve(name if isinstance(name, str) else None, reference=guide, template=template)
    except ValueError as exc:
        raise Refused(400, str(exc)) from exc


def _snap_ship(files: dict, palette) -> dict:
    """A ship's files kept to `palette` (from _palette)."""
    colours, by_light = palette
    if not colours:
        return files
    out = dict(files)
    for name in ("ship-rotations.png", "ship.png", "ship-art-128.png"):
        if out.get(name):
            out[name] = graphics.encode(palettes.snap(graphics.load_template(out[name]), colours, by_light))
    return out


_tripo = tripo_ship.Maker()


def _prompt_text(body: dict) -> str:
    """The description, checked; empty when none was sent."""
    prompt = body.get("prompt")
    prompt = prompt.strip() if isinstance(prompt, str) else ""
    if len(prompt) > MAX_PROMPT:
        raise Refused(400, f"Keep the description under {MAX_PROMPT + 1} characters.")
    if any(ord(ch) < 32 and ch not in "\t\n" for ch in prompt):
        raise Refused(400, "Use plain text in the description.")
    return prompt


def _tripo_ship(body: dict) -> dict:
    """A Tripo ship (tripo_ship.py): a new paid model for a prompt, or the one under "batch"."""
    try:
        batch = body.get("batch")
        if isinstance(batch, str) and batch:
            job = _tripo.again(batch)
        else:
            prompt = _prompt_text(body)
            if not prompt:
                raise Refused(400, "Describe the ship you want.")
            job = _tripo.start(prompt)
        reply = _tripo.answer(job)
    except tripo_ship.Refused as exc:
        raise Refused(exc.status, str(exc), exc.token) from exc
    if "sheet" in reply:
        reply = {**reply, "sheet": _b64(reply["sheet"])}
    return reply


def generate(body: dict) -> dict:
    """One ship, as the files the browser needs. Raises Refused with a message for the pilot.

    "batch" (from an earlier answer) continues that run of tries: a ship unlike the ones shown.
    """
    global _next_paid
    if body.get("engine") == "tripo":
        if body.get("mode") != "prompt":
            raise Refused(400, "3D ships are drawn from a description.")
        return _tripo_ship(body)
    if body.get("engine") not in (None, "pixellab"):
        raise Refused(400, "Unknown ship generator.")
    mode = body.get("mode")
    if mode not in ("random", "prompt"):
        raise Refused(400, "Choose Random or Prompt.")
    batch = body.get("batch")
    tries = _found(batch)
    if tries is not None and getattr(tries, "graphic_kind", None) is None:
        return _next(tries, batch)
    if isinstance(batch, str) and batch and mode == "prompt" and not body.get("prompt"):
        raise Refused(410, "Those options have expired. Draw it again.")

    if mode == "random":
        seed = body.get("seed")
        if seed is not None and not (isinstance(seed, int) and 0 <= seed < 2**31):
            raise Refused(400, "Bad seed.")
        if not _has_key() or seed is not None:
            # Without PixelLab (or asked for a reproducible one): Maigent's procedural ship.
            files, seed = shipgen.generate_ship("", seed=seed)
            return {"ok": True, "sheet": _b64(files["ship-rotations.png"]), "art": None, "seed": seed}
        tries = designer.Tries(pool=_pool)
        return _next(tries, _keep(tries))

    prompt = _prompt_text(body)
    creative = body.get("creative") is True
    if creative and not prompt:
        raise Refused(400, "Describe the subject to draw.")
    prompt = prompt or DEFAULT_PROMPT
    if not _has_key():
        raise Refused(503, "Prompted ships are not set up on this server yet. Try Random.")
    guide = _guide(body, "ship")
    if guide is not None:
        _restyle_length(prompt)
    palette = _palette(body, guide)

    files_fn = (lambda sprite: _snap_ship(designer.sheet_files(sprite), palette)) if palette[0] else None
    if guide is not None:
        # Restyle: the chosen ship redrawn in the description (PixelLab's edit-image), one take at a time;
        # Another take is another drawing, unlike the ones shown.
        def draw(brief: str) -> list:
            if not _picture_slots.acquire(timeout=1):
                raise designer.Busy("The painter is busy. Try again in a few seconds.")
            try:
                return [graphics.restyle_picture(guide, brief, "ship", seed=secrets.randbelow(2**31))]
            finally:
                _picture_slots.release()

        tries = designer.Tries(prompt=prompt, draw_fn=draw, files_fn=files_fn, again_fn=graphics.again, recheck=True)
        return _next(tries, _keep(tries))

    if not creative:
        # A spacecraft: drawn in the stock ships' style, in batches.
        tries = designer.Tries(prompt=prompt, files_fn=files_fn)
        return _next(tries, _keep(tries))

    # Any subject: Maigent's PixelLab path (the stock ships are no style guide for a dragon).
    if not _paid.acquire(blocking=False):
        raise Refused(429, "Another ship is being drawn. Try again in a few seconds.")
    try:
        wait = _next_paid - time.monotonic()
        if wait > 0:
            raise Refused(429, f"The ship painter is cooling down. Try again in {int(wait) + 1} s.")
        _next_paid = time.monotonic() + PAID_GAP_SECONDS
        try:
            files, _ = shipgen.generate_ship(
                prompt, variation=body.get("variation") is True, creative=creative
            )
            files = _snap_ship(files, palette)
        except (ValueError, RuntimeError) as exc:
            # The generator's own messages are written for players ("PixelLab is out of credits.").
            raise Refused(502, str(exc)) from exc
    finally:
        _paid.release()
    return {
        "ok": True,
        "sheet": _b64(files["ship-rotations.png"]),
        "art": _b64(files.get("ship-art-128.png")),
        "seed": None,
    }


# Prompted graphics: one PixelLab picture per take (pixflux answers in seconds, not minutes), so
# a few may run at once; each pilot's run of tries is capped by designer.Tries.
_picture_slots = threading.BoundedSemaphore(4)


def _graphic_tries(kind: str, prompt: str, template: bytes, look: graphics.Look = graphics.GAME_LOOK,
                   reference=None, guide=None, palette=(None, False)) -> designer.Tries:
    def draw(brief: str) -> list:
        if not _picture_slots.acquire(timeout=1):
            raise designer.Busy("The painter is busy. Try again in a few seconds.")
        try:
            return [graphics.draw_picture(kind, brief, seed=secrets.randbelow(2**31), look=look, reference=reference,
                                          guide=guide)]
        finally:
            _picture_slots.release()

    def files(picture) -> dict:
        sheet = graphics.from_picture(kind, template, picture, seed=secrets.randbelow(2**31), look=look)
        if palette[0]:
            sheet = graphics.snap_sheet(kind, sheet, palette[0], palette[1], look.rows)
        return {"sheet": sheet}

    tries = designer.Tries(
        prompt=prompt, draw_fn=draw, files_fn=files, again_fn=graphics.again, recheck=True
    )
    tries.graphic_kind = kind  # a token only continues tries for the same graphic
    return tries


def _next_graphic(tries: designer.Tries, token: str) -> dict:
    try:
        files = tries.next()
    except designer.Busy as exc:
        raise Refused(429, str(exc)) from exc
    except graphics.GraphicError as exc:
        raise Refused(400, str(exc)) from exc
    except (ValueError, RuntimeError) as exc:
        raise Refused(502, str(exc)) from exc
    return {"ok": True, "sheet": _b64(files["sheet"]), "batch": token, "ready": tries.ready}


def _image_field(body: dict, key: str) -> bytes | None:
    """A base64 picture in the request (None when absent); refused when it isn't base64 or is too big."""
    value = body.get(key)
    if value is None or value == "":
        return None
    try:
        data = base64.b64decode(value if isinstance(value, str) else "", validate=True)
    except binascii.Error:
        data = b""
    if not data or len(data) > 2 * 1024 * 1024:
        raise Refused(400, "That picture can't be read.")
    return data


def _look(kind: str, body: dict) -> graphics.Look:
    """How the picture becomes the sheet: "look" (clean | game | reference), "halo", "crackle",
    "tints", and "rows" (the sheet rows to draw, the rest kept from the template)."""
    rows = body.get("rows")
    if rows is not None:
        sheet = graphics.SHEETS.get(kind)
        if (sheet is None or not isinstance(rows, list) or not rows or len(rows) > 64
                or not all(isinstance(r, int) and not isinstance(r, bool) and 0 <= r < 64 for r in rows)):
            raise Refused(400, "Pick the types to change.")
    return graphics.Look.of(body.get("look"), halo=body.get("halo"), crackle=body.get("crackle"),
                            tints=body.get("tints"), rows=rows)


def graphic(body: dict) -> dict:
    """A new sheet for one of the game's other graphics, from the arena's current one (the template).

    A prompt starts a run of tries ("batch" in the answer); sending it back draws a take unlike
    the ones shown, as ships do. "look", "rows", "halo", "crackle", "tints" say how the drawing
    becomes the sheet (graphics.Look); "reference" (look "reference") is a picture of the same kind
    the drawing starts from. Mode "picture" with "picture": an uploaded drawing made into the rows
    the same way (nothing paid for).
    """
    kind, mode = body.get("kind"), body.get("mode")
    if not isinstance(kind, str) or not kind.isalnum() or len(kind) > 16:
        raise Refused(400, "Unknown graphic.")
    try:
        template = base64.b64decode(body.get("template") or "", validate=True)
    except binascii.Error:
        template = b""
    if not template or len(template) > 2 * 1024 * 1024:
        raise Refused(400, "Send the current picture.")
    seed = body.get("seed")
    seed = seed if isinstance(seed, int) and 0 <= seed < 2**31 else None
    try:
        if mode == "picture":
            if kind not in graphics.SHEETS:
                raise Refused(400, "That graphic takes a whole picture: upload it instead.")
            picture = _image_field(body, "picture")
            if picture is None:
                raise Refused(400, "Send the picture.")
            look = _look(kind, body)
            return {"ok": True, "sheet": _b64(graphics.from_picture(kind, template, graphics.read_picture(picture), seed=seed, look=look))}
        if mode != "prompt":
            return {"ok": True, "sheet": _b64(graphics.generate(kind, mode, template, seed=seed))}
        if not graphics.promptable(kind):
            raise Refused(400, "That graphic can't be drawn from a description.")
        batch = body.get("batch")
        tries = _found(batch)
        if tries is not None and getattr(tries, "graphic_kind", None) == kind:
            return _next_graphic(tries, batch)
        if isinstance(batch, str) and batch and not body.get("prompt"):
            raise Refused(410, "Those options have expired. Draw it again.")
        prompt = body.get("prompt")
        prompt = prompt.strip() if isinstance(prompt, str) else ""
        if not prompt:
            raise Refused(400, "Describe what you want.")
        if len(prompt) > MAX_PROMPT or any(ord(ch) < 32 and ch not in "\t\n" for ch in prompt):
            raise Refused(400, f"Use plain text, under {MAX_PROMPT + 1} characters.")
        if not os.environ.get("PIXEL_LAB_API_KEY", "").strip():
            raise Refused(503, "Drawing from a description is not set up on this server yet.")
        look = _look(kind, body)
        tpl = graphics.load_template(template)  # a bad template is refused before anything is paid for
        if look.rows is not None and max(look.rows) >= tpl.height // graphics.SHEETS[kind].cell[1]:
            raise Refused(400, "Pick the types to change.")
        reference = None
        if look.mode == "reference" and kind in graphics.SHEETS:
            ref = _image_field(body, "reference")
            reference = graphics.reference_cell(kind, graphics.load_template(ref) if ref else tpl, look.rows)
        guide = _guide(body, kind)
        if guide is not None:
            _restyle_length(prompt)
        palette = _palette(body, guide, tpl)
        tries = _graphic_tries(kind, prompt, template, look, reference, guide, palette)
        return _next_graphic(tries, _keep(tries))
    except graphics.GraphicError as exc:
        raise Refused(400, str(exc)) from exc
    except RuntimeError as exc:
        raise Refused(502, str(exc)) from exc


def turn(body: dict) -> dict:
    """A sheet just made, turned another way: a tumbling item's rows or an asteroid remade in 3D
    ("right", "left", "toward", "away") or "flat", or a ship's headings "relit". Pure code, nothing paid for."""
    kind, how = body.get("kind"), body.get("turn")
    if not isinstance(kind, str) or not kind.isalnum() or len(kind) > 16 or not isinstance(how, str):
        raise Refused(400, "Unknown graphic.")
    try:
        sheet = base64.b64decode(body.get("sheet") or "", validate=True)
    except binascii.Error:
        sheet = b""
    if not sheet or len(sheet) > 2 * 1024 * 1024:
        raise Refused(400, "Send the picture to turn.")
    try:
        strength = body.get("strength")  # a ship's shine, 0..100
        strength = None if not isinstance(strength, (int, float)) or isinstance(strength, bool) else min(100, max(0, strength)) / 100
        return {"ok": True, "sheet": _b64(graphics.turn_sheet(kind, sheet, how, strength))}
    except graphics.GraphicError as exc:
        raise Refused(400, str(exc)) from exc


def picture(body: dict) -> dict:
    """POST /picture {"prompt", "width", "height", "layer": contents|background|frame}: one part of a
    HUD icon drawn to size from a description (the cell editor's Prompt). One paid call."""
    prompt = body.get("prompt")
    prompt = prompt.strip() if isinstance(prompt, str) else ""
    if not prompt:
        raise Refused(400, "Describe what you want.")
    if len(prompt) > MAX_PROMPT or any(ord(ch) < 32 and ch not in "\t\n" for ch in prompt):
        raise Refused(400, f"Use plain text, under {MAX_PROMPT + 1} characters.")
    width, height, layer = body.get("width"), body.get("height"), body.get("layer")
    if not isinstance(width, int) or not isinstance(height, int) or not isinstance(layer, str):
        raise Refused(400, "Send the part's width, height and layer.")
    if not os.environ.get("PIXEL_LAB_API_KEY", "").strip():
        raise Refused(503, "Drawing from a description is not set up on this server yet.")
    seed = body.get("seed")
    seed = seed if isinstance(seed, int) and 0 <= seed < 2**31 else None
    try:
        return {"ok": True, "sheet": _b64(graphics.draw_part(layer, prompt, width, height, seed=seed))}
    except graphics.GraphicError as exc:
        raise Refused(400, str(exc)) from exc
    except RuntimeError as exc:
        raise Refused(502, str(exc)) from exc


def front(body: dict) -> dict:
    """The sheet with another frame as its front (frame 0), clockwise order kept."""
    sheet, frame = body.get("sheet"), body.get("frame")
    try:
        raw = base64.b64decode(sheet, validate=True) if isinstance(sheet, str) else b""
    except binascii.Error:
        raw = b""
    if not raw or not isinstance(frame, int):
        raise Refused(400, "Send the sheet and the frame (0-39) that faces forward.")
    try:
        files = shipgen.rebase_ship_heading({"ship-rotations.png": raw}, frame)
    except ValueError as exc:
        raise Refused(400, str(exc)) from exc
    except Exception as exc:  # unreadable PNG
        raise Refused(400, "That isn't a ship rotation sheet.") from exc
    return {"ok": True, "sheet": _b64(files["ship-rotations.png"])}


class Handler(BaseHTTPRequestHandler):
    server_version = "dare-ships"

    def _reply(self, status: int, payload: dict) -> None:
        data = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self) -> None:  # noqa: N802
        if self.path == "/health":
            self._reply(200, {"ok": True, "prompt": bool(os.environ.get("PIXEL_LAB_API_KEY", "").strip()),
                              "tripo": tripo_ship.ready()})
        else:
            self._reply(404, {"ok": False, "message": "Not found."})

    def do_POST(self) -> None:  # noqa: N802
        routes = {"/generate": generate, "/front": front, "/graphic": graphic, "/picture": picture, "/turn": turn}
        handler = routes.get(self.path)
        if handler is None:
            self._reply(404, {"ok": False, "message": "Not found."})
            return
        try:
            length = int(self.headers.get("Content-Length") or 0)
        except ValueError:
            length = -1
        if not 0 <= length <= MAX_BODY:
            self._reply(413, {"ok": False, "message": "Request too large."})
            return
        try:
            body = json.loads(self.rfile.read(length) or b"{}")
            if not isinstance(body, dict):
                raise ValueError
        except ValueError:
            self._reply(400, {"ok": False, "message": "Bad request."})
            return
        started = time.monotonic()
        try:
            payload = handler(body)
            status = 200
        except Refused as exc:
            payload, status = {"ok": False, "message": str(exc)}, exc.status
            if exc.batch:
                payload["batch"] = exc.batch
        except Exception:
            log.exception("ship %s failed", self.path)
            payload, status = {"ok": False, "message": "Ship generation failed. Try again."}, 500
        mode = body.get("mode", "") if body.get("engine") != "tripo" else "tripo"
        log.info("%s %s -> %d in %.1fs", self.path, mode, status, time.monotonic() - started)
        self._reply(status, payload)

    def log_message(self, *args) -> None:  # requests are logged above, without bodies
        pass


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8089)
    args = parser.parse_args()
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(name)s %(levelname)s %(message)s")
    server = ThreadingHTTPServer((args.host, args.port), Handler)
    if _has_key():
        _pool.refill_soon()  # have random ships ready before the first pilot asks
    log.info("listening on %s:%d (prompted ships %s)", args.host, args.port,
             "on" if os.environ.get("PIXEL_LAB_API_KEY", "").strip() else "off: no PIXEL_LAB_API_KEY")
    server.serve_forever()


if __name__ == "__main__":
    main()
