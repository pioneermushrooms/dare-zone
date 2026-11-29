# Voice menu clips

The Dare client's voice menu (V, then letters) plays one short clip per phrase. This folder makes
those clips. `phrases.json` is the single phrase table: the plugin embeds it, these scripts read
it, and `export.py` writes the client's copy.

Voice: [Chatterbox](https://github.com/resemble-ai/chatterbox) (MIT, runs locally)
copying `ref/ralph_low.wav` (macOS "Ralph", pitched down), then the "monster" treatment in
`voicetool.py` — approved by Chris on 2026-11-25.

## Setup (once)

About **1 GB** for the Python environment and **3 GB** for the model (downloaded to
`~/.cache/huggingface` on first run). Neither goes in git.

```bash
uv venv --python 3.11 .venv && uv pip install --python .venv/bin/python -r requirements.txt
```

## Making clips

```bash
PYTORCH_ENABLE_MPS_FALLBACK=1 .venv/bin/python generate.py --takes 4          # all phrases
PYTORCH_ENABLE_MPS_FALLBACK=1 .venv/bin/python generate.py --only gw,tr       # redo some
.venv/bin/python audition.py                                                  # pick at http://localhost:28417
.venv/bin/python export.py --client ~/oss-src/oss-client                      # into the client
```

`picks.json` (committed) records which take was picked per phrase. Adding a phrase: add it to
`phrases.json` with the next unused sound id (never reuse one), generate, pick, export, and commit
both repos.

Tests: `.venv/bin/python -m pytest -q`.

## Voice 2 (ElevenLabs)

Players pick voice 1 or 2 in the client; the zone sends sound id 128 + slot or 192 + slot, so each
phrase has a `slot` in `phrases.json` and two clips. Voice 2 is "Vet Pilot 1", designed with
ElevenLabs Voice Design and spoken by `eleven_v3` at 1.15x, then given the `RADIO` filter.

- `voice2/<code>.mp3` holds the picked take per phrase (committed), so `export.py` needs no credits.
- New or changed lines: `eleven.py "Vet Pilot 1" --only <codes>` (key in `~/.config/elevenlabs/key`,
  never committed), pick with `audition2.py`, then `audition2.py --promote` and `export.py`.
- A line's clip says `spoken(text)`: "Need an escort at %coords" is spoken "Need an escort!".
- Free-plan ElevenLabs audio is non-commercial and must be credited ("Voice 2 by ElevenLabs").
