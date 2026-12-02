---
paths:
  - "ships/**"
  - "voice/**"
---
# Generator rules (ships, tiles, voice)

- Sheets keep the game's layout exactly (40 headings, nose up first, clockwise; black is transparent).
  Lighting or turning modes must not reduce image quality or change sheet size.
- Run the tests before a PR: `cd ships && python3 -m unittest`, `cd voice && python3 -m pytest`.
- Voice: `voice/phrases.json` is the single phrase table (the zone's `VoicePhrasesTests` read it).
  Raw takes and the venv stay local (gitignored); only picks are committed. Check the rights of any
  source audio before committing clips.
