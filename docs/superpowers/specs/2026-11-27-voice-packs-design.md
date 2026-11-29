# Voice packs and phrase review (design)

Follows the voice menu (`2026-11-25-voice-menu-design.md`). Size: a small change across both
repos, short design.

## Why

Chris didn't like many of the voice lines, wanted fewer phrases, and wants pilots to have a voice
of their own. Tribes did it this way: you pick your voice, and everyone hears you in it.

## What

1. **Phrase list: 58 lines**, from Chris's review on 2026-11-27. All 18 global lines and the
   6 "very quick" lines stay. Cut: ab, nc, ta, tm, tw, tk, we, wb, wm, wi, ml, mr, so, sa, sd,
   pd. New: "Need a Terrier!" (team, urgent, code `nr`, in Need).
   - Single-line menus (Target: tr; Warn: wc; Self: sr) stay as they are, so V T R still means
     "He's red!".
2. **"Need an escort at %coords"** (`ne`). The clip says "Need an escort!". The zone fills the
   chat text with the sender's map square, Continuum style (A–T across, 1–20 down, e.g.
   "Need an escort at G7"). `%coords` is the one placeholder; the validator allows it.
3. **Two voices.**
   - Voice 1 is the current ralph + monster voice.
   - Voice 2 is "Vet Pilot 1", a gravelly old wingman. Chris designed it with ElevenLabs Voice
     Design. It's spoken by `eleven_v3` at 1.15x speed, then put through our radio filter (no
     pitch change). All 58 clips are made and picked (2026-11-28).
     - Yes, No and I'm open are spoken flat ("Yes.", "No.", "I'm open."). Their chat text stays
       as it is (builder's call).
   - Free-plan ElevenLabs audio is non-commercial and needs attribution. Credit "Voice 2 by
     ElevenLabs" where the game lists credits (the site's about or credits page).
   - Each line has a slot 0–57. Voice 1's sound id is 128 + slot and voice 2's is 192 + slot.
     That leaves room for 64 lines per voice and needs no protocol change.
4. **The sender picks (approach A, chosen by Chris).**
   - The choice lives in the client's config (`[chat] voice = 1|2`, default 1).
   - It's set in the profile dialog, as a Voice line next to Name, Password and Arena. Left or
     right switches voices, and each switch plays one or two sample lines locally.
   - The same choice is a row in in-game Settings (Accessibility, next to Enter-to-chat).
   - The client sends the voice with every line: `?v <code> <voice>`. A missing voice means
     voice 1, so older clients keep working. The zone sends 128 + slot or 192 + slot, and
     everyone hears the sender's voice.
   - There's no server state and no account change. A pilot on a new device picks again.
5. **Clips.** The client ships both sets: `voice128.wav`–`voice185.wav` and
   `voice192.wav`–`voice249.wav`, about 1.2 MB each. In the browser they ride in `sounds.pack`,
   which loads after the game starts and stays cached until the next client deploy, so entering
   gets no slower.
6. **Re-audition voice 1** (can follow as its own change; voice 2 doesn't wait for it). Chris dislikes many of the current clips. The audition page gets a
   voice switch (and a Regenerate button). He re-picks voice 1 and picks every voice 2 line,
   regenerating any he doesn't like.

## Approaches considered

- **A. Choice kept in the client and sent with each line (chosen).** No server state, nothing
  breaks when the pilot changes arena, and the work is small.
- **B. Choice saved on the Foundation account.** It follows the pilot across devices, but needs a
  database change, a command, and a site page. Chris turned it down for now.
- Within A, sending the voice once on arena entry was rejected. It's state the zone has to
  remember and could lose (re-entry, recycle). Per line costs two bytes.

## Tooling

`voice/`, a small change:
- Voice 1 keeps its Chatterbox pipeline (`generate.py`, ralph reference, monster chain).
- Voice 2 comes from ElevenLabs. The spike scripts (`spikes/voice/eleven_pack.py`,
  `pick_pack.py`) move into `voice/` as `eleven.py` (generate takes for a saved voice, by name)
  and the picker. The key is read from `~/.config/elevenlabs/key` and is never committed.
- Takes go in `takes/<voice>/`, and `picks.json` keys are `<voice>:<code>`.
- `export.py` takes `--voice 1|2` (voice 2 uses the radio chain) and writes both clip sets plus
  the Rust table. The table gets a slot per line in place of a single sound id.
- Voice 2's picked takes are committed with the tooling, so the pack can be re-exported without
  spending credits.

## Left to the builder

- The exact wording and layout of the dialog line and the settings row.
- Which two sample lines play ("He's red!" and "Woohoo!" unless that sounds wrong).
- The new clip filenames for existing ids. Clip files are renumbered with the slots.

## Not doing

- Account-stored voice.
- More than two voices. (Room exists: Continuum-unused ids 27–99 and 105–127 could hold a third
  pack of 64, since Continuum players get no voice sound.)
- Listener-side voice override.
- Compressing clips.
