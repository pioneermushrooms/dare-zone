"""Copy the picked takes of both voices into the Dare client, finished, plus its generated phrase table.

    .venv/bin/python export.py --client ~/oss-src/oss-client

Writes <client>/assets/classic/sound/voice<id>.wav (mono 16-bit, 11 025 Hz, silence-trimmed,
loudness-normalised): voice 1 (monster treatment, from takes/ and picks.json) as id 128 + slot, voice 2
(radio filter, from voice2/<code>.mp3) as id 192 + slot. Old voice clips are removed first, so cut lines
don't linger. Also writes crates/oss-client/src/game/voice_table.rs. Refuses if any phrase has no take.
"""
import argparse
import json
import re
import shutil
import subprocess
from pathlib import Path

from voicetool import FINISH, MONSTER, PICKS, RADIO, TAKES, VOICE2, ffmpeg, load_phrases, rust_table


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--client", required=True, type=Path)
    client = ap.parse_args().client.expanduser()
    sound_dir = client / "assets/classic/sound"
    table_rs = client / "crates/oss-client/src/game/voice_table.rs"
    if not sound_dir.is_dir() or not table_rs.parent.is_dir():
        raise SystemExit(f"{client} doesn't look like the oss-client checkout")

    table = load_phrases()
    picks = json.loads(PICKS.read_text()) if PICKS.exists() else {}
    sources = {}
    for p in table["phrases"]:
        sources[p["code"]] = (TAKES / f"{p['code']}_{picks.get(p['code'])}.wav", VOICE2 / f"{p['code']}.mp3")
    missing = [f"{c} (voice {n + 1})" for c, pair in sources.items() for n, f in enumerate(pair) if not f.exists()]
    if missing:
        raise SystemExit(f"no usable take for: {', '.join(missing)} (audition.py / audition2.py)")

    for old in sound_dir.glob("voice*.wav"):
        if re.fullmatch(r"voice(1[2-9]\d|2[0-5]\d)\.wav", old.name):
            old.unlink()
    for p in table["phrases"]:
        one, two = sources[p["code"]]
        ffmpeg(one, sound_dir / f"voice{128 + p['slot']}.wav", f"{MONSTER},{FINISH}", "-ar", "11025", "-c:a", "pcm_s16le")
        ffmpeg(two, sound_dir / f"voice{192 + p['slot']}.wav", f"{RADIO},{FINISH}", "-ar", "11025", "-c:a", "pcm_s16le")
    table_rs.write_text(rust_table(table))
    rustfmt = shutil.which("rustfmt") or str(Path.home() / ".cargo/bin/rustfmt")
    subprocess.run([rustfmt, "--edition", "2024", str(table_rs)], check=True)  # the client's fmt gate
    print(f"exported {2 * len(table['phrases'])} clips ({len(table['phrases'])} per voice) to {sound_dir} and {table_rs}")


if __name__ == "__main__":
    main()
