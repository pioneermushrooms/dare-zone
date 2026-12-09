"""Ships from Tripo (text-to-3D), a test option next to PixelLab's Prompt.

Tripo makes a 3D model (GLB) from the pilot's description; Blender renders it into the ship
sheet (ship-rotations.png: 360x144, 40 frames of 36 px, frame 0 nose-up, 9 degrees clockwise
each). Both steps are the Open SubSpace ship kit's, vendored unchanged in vendor/ship_kit.

Every new model is a paid call (about $0.10-0.20), so:

- only one is made at a time across the zone;
- at most TRIPO_DAILY_CAP (default 20) per UTC day, counted in a ledger file written *before*
  the call, so a crash can't make an uncounted one; if the ledger can't be written, no call;
- a job is kept for JOB_TTL under a token: asking again with the token waits for it, and after a
  failed download or render it fetches or renders the same model again, never a new one.

The key is TRIPO_API_KEY in this process's environment (the server's /etc/dare-ships.env),
never passed to Blender. The zone decides which accounts may ask (its allowlist and limits).
"""

import datetime
import json
import logging
import os
import re
import secrets
import shutil
import struct
import subprocess
import tempfile
import threading
import time

from vendor.ship_kit import prompts
from vendor.ship_kit import providers
from vendor.ship_kit.providers import tripo

log = logging.getLogger("dare-ships.tripo")

KEY_ENV = tripo.KEY_ENV
DAILY_CAP_ENV = "TRIPO_DAILY_CAP"
DEFAULT_DAILY_CAP = 20
# The zone gives up on a ship request at 450 s; answer before that ("still being made").
WAIT_SECONDS = 400.0
RENDER_SECONDS = 180
JOB_TTL = 30 * 60
SHEET_SIZE = (360, 144)
SHIPKIT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "vendor", "ship_kit", "shipkit.py")
PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"
# Keys this process holds that Blender must never see.
SECRET_ENV = (KEY_ENV, "PIXEL_LAB_API_KEY")


class Refused(Exception):
    """A refusal for the pilot: `status` for the zone, a message written for players, and the
    job's token when asking again with it is worth it (free: no new model is paid for)."""

    def __init__(self, status: int, message: str, token: str | None = None):
        super().__init__(message)
        self.status = status
        self.token = token


class RenderError(RuntimeError):
    """Blender didn't make a usable sheet from the model."""


def has_key() -> bool:
    return bool(os.environ.get(KEY_ENV, "").strip())


def blender() -> str | None:
    """The Blender program: BLENDER, else /opt/blender/blender (deploy-ships.sh --with-blender),
    else `blender` on PATH."""
    for path in (os.environ.get("BLENDER", "").strip(), "/opt/blender/blender"):
        if path and os.path.isfile(path) and os.access(path, os.X_OK):
            return path
    return shutil.which("blender")


def ready() -> bool:
    """Whether Tripo ships can be made here: a key and Blender."""
    return has_key() and blender() is not None


def daily_cap() -> int:
    raw = os.environ.get(DAILY_CAP_ENV, "").strip()
    try:
        cap = int(raw) if raw else DEFAULT_DAILY_CAP
    except ValueError:
        return DEFAULT_DAILY_CAP
    return max(0, cap)


def state_dir() -> str:
    """Where the ledger lives: systemd's StateDirectory (/var/lib/dare-ships), else DARE_SHIPS_STATE,
    else .state next to this file (a local run)."""
    return (os.environ.get("STATE_DIRECTORY", "").split(":")[0].strip()
            or os.environ.get("DARE_SHIPS_STATE", "").strip()
            or os.path.join(os.path.dirname(os.path.abspath(__file__)), ".state"))


# --- the ledger ---------------------------------------------------------------------------------


class Ledger:
    """Paid Tripo calls by UTC day, in a JSON file. A call is recorded before it is made."""

    KEEP_DAYS = 7

    def __init__(self, path: str, now=lambda: datetime.datetime.now(datetime.timezone.utc)):
        self.path = path
        self._now = now
        self._lock = threading.Lock()

    def _read(self) -> list[dict]:
        try:
            with open(self.path, encoding="utf-8") as f:
                data = json.load(f)
        except FileNotFoundError:
            return []
        except (OSError, ValueError) as exc:
            raise Refused(503, "3D ships are paused: their spending record can't be read.") from exc
        calls = data.get("calls") if isinstance(data, dict) else None
        if not isinstance(calls, list):
            raise Refused(503, "3D ships are paused: their spending record can't be read.")
        return [c for c in calls if isinstance(c, dict)]

    def _write(self, calls: list[dict]) -> None:
        folder = os.path.dirname(os.path.abspath(self.path))
        os.makedirs(folder, exist_ok=True)
        fd, tmp = tempfile.mkstemp(prefix=".tripo-ledger-", dir=folder)
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as f:
                json.dump({"calls": calls}, f, indent=1)
                f.flush()
                os.fsync(f.fileno())
            os.replace(tmp, self.path)
        except BaseException:
            try:
                os.remove(tmp)
            except OSError:
                pass
            raise

    def today(self) -> int:
        day = self._now().date().isoformat()
        with self._lock:
            return sum(1 for c in self._read() if c.get("day") == day)

    def take(self, cap: int) -> str:
        """Records one call for today and returns its id; refuses (429) when today has `cap`."""
        now = self._now()
        day = now.date().isoformat()
        oldest = (now.date() - datetime.timedelta(days=self.KEEP_DAYS)).isoformat()
        with self._lock:
            calls = self._read()
            if sum(1 for c in calls if c.get("day") == day) >= cap:
                raise Refused(429, "3D ships are done for today. Try again tomorrow, or use Prompt.")
            entry = {"id": secrets.token_hex(8), "day": day, "at": now.isoformat(timespec="seconds"), "task": None}
            calls = [c for c in calls if str(c.get("day", "")) >= oldest] + [entry]
            try:
                self._write(calls)
            except OSError as exc:
                raise Refused(503, "3D ships are paused: their spending record can't be written.") from exc
            return entry["id"]

    def note_task(self, entry: str, task: str) -> None:
        """Adds Tripo's task id to a recorded call (best effort: the call is counted either way)."""
        with self._lock:
            try:
                calls = self._read()
                for c in calls:
                    if c.get("id") == entry:
                        c["task"] = task
                self._write(calls)
            except (Refused, OSError):
                log.warning("tripo: could not note task %s in the ledger", task)


# --- rendering ----------------------------------------------------------------------------------


def sheet_size(data: bytes) -> tuple[int, int] | None:
    """A PNG's width and height from its header, or None when it isn't a PNG."""
    if len(data) < 24 or not data.startswith(PNG_SIGNATURE) or data[12:16] != b"IHDR":
        return None
    return struct.unpack(">II", data[16:24])


def render(glb: str, out_png: str, timeout: float = RENDER_SECONDS) -> bytes:
    """The ship sheet for a model, rendered by the ship kit in Blender (no keys in its environment)."""
    exe = blender()
    if exe is None:
        raise RenderError("Blender is not installed")
    # --disable-autoexec: a model file never runs its own scripts (only the kit runs, as --python)
    cmd = [exe, "-b", "--factory-startup", "--disable-autoexec", "--python", SHIPKIT, "--",
           "--model", glb, "--out", out_png, "--no-gif"]
    if shutil.which("nice"):
        cmd = ["nice", "-n", "10", *cmd]
    home = os.path.dirname(os.path.abspath(out_png))
    env = {k: v for k, v in os.environ.items() if k not in SECRET_ENV}
    env["HOME"] = home  # Blender writes its settings under HOME; the service's own is read-only
    try:
        done = subprocess.run(cmd, stdin=subprocess.DEVNULL, capture_output=True, timeout=timeout, env=env, check=False)
    except subprocess.TimeoutExpired as exc:
        raise RenderError(f"Blender took longer than {int(timeout)} s") from exc
    if done.returncode != 0:
        tail = done.stderr.decode("utf-8", "replace").strip().splitlines()[-3:]
        raise RenderError(f"Blender exited with {done.returncode}: {' | '.join(tail)[:300]}")
    try:
        with open(out_png, "rb") as f:
            data = f.read()
    except OSError as exc:
        raise RenderError("Blender wrote no sheet") from exc
    if sheet_size(data) != SHEET_SIZE:
        raise RenderError(f"the sheet is {sheet_size(data)}, not {SHEET_SIZE}")
    return data


# --- jobs ---------------------------------------------------------------------------------------


class Job:
    def __init__(self, token: str, brief: str, folder: str, expires: float):
        self.token = token
        self.brief = brief
        self.folder = folder
        self.glb = os.path.join(folder, "model.glb")
        self.out = os.path.join(folder, "ship-rotations.png")
        self.expires = expires
        self.task: str | None = None
        self.sheet: bytes | None = None
        self.message: str | None = None  # the failure, for the pilot
        self.retry = False  # a failure asking again (free) may fix
        self.done = threading.Event()


def _pilot_message(exc: Exception) -> tuple[str, bool]:
    """What the pilot is told about a failure, and whether asking again (free) may fix it."""
    text = str(exc).lower()
    if isinstance(exc, RenderError):
        return "The 3D ship didn't render. Try again: the model is kept, so it's free.", True
    if isinstance(exc, providers.TaskFailed):
        return "Tripo couldn't make that model. Try another description.", False
    if "out of credits" in text:
        return "Tripo is out of credits.", False
    if "key" in text and ("refused" in text or "not allowed" in text):
        return "The 3D generator isn't working right now. Tell the zone staff.", False
    return "Tripo didn't finish the model. Try again in a minute: it's free.", True


class Maker:
    """Makes Tripo ships, one paid model at a time, each under a token for JOB_TTL."""

    def __init__(self, ledger: Ledger | None = None, provider=tripo, render_fn=None, clock=time.monotonic):
        self.ledger = ledger
        self.provider = provider
        self.render_fn = render_fn or render
        self.clock = clock
        self._paid = threading.Lock()  # one paid model at a time
        self._render = threading.Lock()  # one Blender at a time
        self._jobs: dict[str, Job] = {}
        self._jobs_lock = threading.Lock()

    def _ledger(self) -> Ledger:
        if self.ledger is None:
            self.ledger = Ledger(os.path.join(state_dir(), "tripo-ledger.json"))
        return self.ledger

    def _sweep(self) -> None:
        now = self.clock()
        with self._jobs_lock:
            old = [t for t, j in self._jobs.items() if j.expires < now and j.done.is_set()]
            for t in old:
                shutil.rmtree(self._jobs.pop(t).folder, ignore_errors=True)

    def start(self, words: str) -> Job:
        """A new model for the pilot's words: checks, records the call, then starts it."""
        if not has_key():
            raise Refused(503, "3D ships are not set up on this server yet. Try Prompt.")
        if blender() is None:
            raise Refused(503, "3D ships are not set up on this server yet. Try Prompt.")
        self._sweep()
        if not self._paid.acquire(blocking=False):
            raise Refused(429, "Another 3D ship is being made. Try again in a minute.")
        try:
            entry = self._ledger().take(daily_cap())
            job = Job(secrets.token_urlsafe(18), prompts.brief_3d(words), tempfile.mkdtemp(prefix="tripo-"),
                      self.clock() + JOB_TTL)
            with self._jobs_lock:
                self._jobs[job.token] = job
        except BaseException:
            self._paid.release()
            raise
        threading.Thread(target=self._make, args=(job, entry), daemon=True).start()
        return job

    def again(self, token) -> Job:
        """The job under `token`: still being made, made, or (after a failure that may pass) made
        again from the same model, never a new paid one."""
        with self._jobs_lock:
            job = self._jobs.get(token) if isinstance(token, str) else None
            if job is None:
                raise Refused(410, "That 3D ship has expired. Draw it again.")
            job.expires = self.clock() + JOB_TTL
            if not job.done.is_set() or job.sheet is not None or not job.retry:
                return job
            job.done.clear()
            job.message, job.retry = None, False
        threading.Thread(target=self._finish, args=(job,), daemon=True).start()
        return job

    def _make(self, job: Job, entry: str) -> None:
        def note(line: str) -> None:
            m = re.search(r"task (\S+) started", line)
            if m and job.task is None:
                job.task = m.group(1)
                log.info("tripo: task %s started", job.task)
                self._ledger().note_task(entry, job.task)

        try:
            try:
                self.provider.generate(job.brief, job.glb, log=note)
            except Exception as exc:  # noqa: BLE001  every failure ends the job with a message
                self._fail(job, exc)
                return
            self._render_job(job)
        finally:
            self._paid.release()

    def _finish(self, job: Job) -> None:
        """A failed job again, free: the model if it isn't here yet (Tripo's task), then the render."""
        try:
            if not os.path.isfile(job.glb):
                if job.task is None:
                    self._fail(job, providers.ProviderError("no task"))
                    return
                self.provider.resume(job.task, job.glb, log=lambda line: None)
        except Exception as exc:  # noqa: BLE001
            self._fail(job, exc)
            return
        self._render_job(job)

    def _render_job(self, job: Job) -> None:
        try:
            with self._render:
                if os.path.exists(job.out):
                    os.remove(job.out)
                job.sheet = self.render_fn(job.glb, job.out)
            log.info("tripo: task %s rendered", job.task)
        except Exception as exc:  # noqa: BLE001
            self._fail(job, exc if isinstance(exc, RenderError) else RenderError(str(exc)))
            return
        job.done.set()

    def _fail(self, job: Job, exc: Exception) -> None:
        job.message, job.retry = _pilot_message(exc)
        if job.task is None:
            job.retry = False  # nothing was made to fetch again
        log.warning("tripo: task %s failed: %s", job.task, type(exc).__name__)
        job.done.set()

    @staticmethod
    def answer(job: Job, wait: float = WAIT_SECONDS) -> dict:
        """The reply for the pilot once `job` is done, or "still being made" after `wait` seconds."""
        if not job.done.wait(wait):
            return {"ok": True, "pending": True, "batch": job.token,
                    "message": "Your 3D ship is still being made. It's checked again for you."}
        if job.sheet is None:
            raise Refused(502, job.message or "The 3D ship didn't come out.", job.token if job.retry else None)
        return {"ok": True, "sheet": job.sheet, "art": None, "seed": None, "batch": job.token, "engine": "tripo"}
