"""Voice 2 takes from ElevenLabs: a voice saved in the ElevenLabs account (made with Voice Design on
the website), spoken by eleven_v3 at 1.15x. Take 0 is plain; take 1 adds a mood tag from the line's
delivery. Skips takes already made.

    .venv/bin/python eleven.py "Vet Pilot 1"               all phrases, 2 takes each
    .venv/bin/python eleven.py "Vet Pilot 1" --only gy,pi  just these
    .venv/bin/python eleven.py "Vet Pilot 1" --only gy --tag "[calm] " --take 5

The API key is read from ~/.config/elevenlabs/key (never commit it). Takes go to takes2/<code>_<n>.mp3
(git-ignored); pick with audition2.py. Free-plan audio is non-commercial and needs attribution.
"""
import argparse
import json
import urllib.error
import urllib.request
from pathlib import Path

from voicetool import HERE, load_phrases, spoken

API = "https://api.elevenlabs.io/v1"
TAKES2 = HERE / "takes2"
TAG = {"hype": "[excited] ", "smug": "[sarcastic] ", "urgent": "[shouting] ", "calm": ""}


def key() -> str:
    return (Path.home() / ".config/elevenlabs/key").read_text().strip()


def call(method: str, path: str, body: dict | None = None, raw: bool = False):
    req = urllib.request.Request(API + path, method=method,
                                 data=json.dumps(body).encode() if body is not None else None,
                                 headers={"xi-api-key": key(), "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=120) as r:
            return r.read() if raw else json.load(r)
    except urllib.error.HTTPError as e:
        raise SystemExit(f"{method} {path}: {e.code} {e.read().decode()[:300]}")


def tts(voice_id: str, text: str) -> bytes:
    return call("POST", f"/text-to-speech/{voice_id}?output_format=mp3_44100_128",
                {"text": text, "model_id": "eleven_v3", "voice_settings": {"speed": 1.15}}, raw=True)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("voice", help="the voice's name in the ElevenLabs account")
    ap.add_argument("--only", default="", help="comma-separated codes")
    ap.add_argument("--tag", help="one take with this tag (e.g. '[calm] ') instead of the usual two")
    ap.add_argument("--take", type=int, default=2, help="take number for --tag")
    a = ap.parse_args()
    TAKES2.mkdir(exist_ok=True)
    vid = next((v["voice_id"] for v in call("GET", "/voices")["voices"] if v["name"] == a.voice), None)
    if vid is None:
        raise SystemExit(f"no voice named {a.voice!r} in the account")
    only = set(filter(None, a.only.split(",")))
    for p in load_phrases()["phrases"]:
        if only and p["code"] not in only:
            continue
        takes = {a.take: a.tag} if a.tag is not None else {0: "", 1: TAG[p["delivery"]]}
        for n, tag in takes.items():
            out = TAKES2 / f"{p['code']}_{n}.mp3"
            if not out.exists():
                out.write_bytes(tts(vid, tag + spoken(p["text"])))
            print(p["code"], n, flush=True)
    s = call("GET", "/user/subscription")
    print(f"credits left {s['character_limit'] - s['character_count']}")


if __name__ == "__main__":
    main()
