# Voice packs Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The 58-line phrase list, a second voice (Vet Pilot 1) the sender picks in the client, and "Need an escort at <square>".

**Architecture:** Each phrase gets a slot 0–63 in `voice/phrases.json`. The client sends `?v <code> <voice>`. The zone sends sound id 128+slot (voice 1) or 192+slot (voice 2), so every Dare client plays the sender's clip, `voice<id>.wav`. The client's receive path (`clip_name`) doesn't change. The voice choice lives in the client config (`[chat] voice`), set in the profile dialog (with a sample) and in Settings.

**Tech Stack:** C# (.NET 9, xUnit) zone plugin. Rust client (`oss-client`). Python clip tooling (`voice/`, ffmpeg).

**Spec:** `docs/superpowers/specs/2026-11-27-voice-packs-design.md`

## Global Constraints

- Repos and branches. Zone: this worktree, branch `voice-packs`. Client: new worktree `~/oss-src/voice-packs`, branch `voice-packs` from `dare/main`. Integration branch is `main` in both. Never touch another session's branch or worktree.
- Kept phrases, in slot order (slot = index): `gy gn gh gb go gq gw gca gcs gcn gcg gra grt grw grd gta gtb gtw aa af ac ag db df dc dm ff ft fe fs bs be bc br nh ne nr na nt tr wc mf mp ms mg sr ca cd cc pp ps pi vy vn vh vs vt vw`. That's 58; `nr` is slot 36.
- `ne` text: "Need an escort at %coords". `nr`: team, label "Need a Terrier", text "Need a Terrier!", delivery urgent.
- Sound id = 128 + slot (voice 1), 192 + slot (voice 2). A missing or unknown voice means voice 1.
- Map square: column letter `A`+⌊x·20/16384⌋, row ⌊y·20/16384⌋+1, each clamped to 0–19 before mapping (x and y in pixels). E.g. "G7".
- Chat text stays plain ASCII. Clip files are `assets/classic/sound/voice<id>.wav`: mono, 16-bit, 11025 Hz.
- Client gates: `cargo fmt` (not `--all`), `cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace`, `RUSTDOCFLAGS="-D warnings" cargo doc --workspace --no-deps`. No private names in client commits. Client builds need `~/oss-src/oss-core` on `dare/netcode-precision-dev9`.
- The ElevenLabs key stays in `~/.config/elevenlabs/key`: never print or commit it.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- No deploy without asking Chris. Deploy only via the guarded scripts with `--by 'voice-packs'`.

## Review Focus

1. `?v` with odd arguments (`?v gw 3`, `?v gw x`, `?v gw  2 `, `?v gw2`) should all play voice 1, or voice 2 only when the arg is exactly "2". Never an unknown-command error for a valid code.
2. `%coords` with the sender as a spectator, or at the map edge (x = 16383, or a negative or garbage position), should give a valid square (A1–T20), never an exception.
3. An old client that sends `?v ne` with no voice still works and hears voice 1.
4. A config with `voice = 7` or `voice = two` should give voice 1 plus a warning, not a crash. The written config round-trips.
5. The profile dialog's Voice line with the browser field set (no Server or Remember line) keeps Tab order and Enter-to-play working.

---

### Task 0: Set up and bring both branches up to date

- [ ] **Step 1:** In this worktree run `git fetch origin && git merge origin/main`. Expected: clean merge.
- [ ] **Step 2:** `cd ~/oss-src/oss-client && git fetch dare && git worktree add -b voice-packs ~/oss-src/voice-packs dare/main`. Expected: the worktree is created.
- [ ] **Step 3:** Link the voice-1 raw takes (git-ignored, local only): `ln -s ~/dare-zone/voice/takes voice/takes`, and create `voice/.venv` the same way: `ln -s ~/dare-zone/voice/.venv voice/.venv`. Expected: `ls voice/takes | wc -l` → 584.

### Task 1: Phrase table with slots, and the map square (zone)

**Files:**
- Modify: `voice/phrases.json`
- Modify: `src/Dare.Arenas.Core/VoicePhrases.cs`
- Test: `tests/Dare.Arenas.Tests/VoicePhrasesTests.cs`

**Interfaces:**
- Produces: `VoicePhrase(string Code, int Slot, VoiceScope Scope, string Label, string Text, string Delivery)`; `byte VoicePhrase.SoundFor(int voice)` (2 → 192+Slot, anything else → 128+Slot); `static string VoicePhrases.MapSquare(int x, int y)`; `const int VoicePhrases.MaxSlots = 64`.
- `phrases.json` phrase objects carry `"slot"` (0–63) in place of `"sound"`.

- [ ] **Step 1: Write the failing tests.** Change `Real_table_parses_and_matches_spec_examples` to assert:
  - 58 phrases;
  - `gw` → "Woohoo!" global;
  - `tr` → "He's red!" team;
  - `ne.Text == "Need an escort at %coords"`;
  - `nr` → ("Need a Terrier!", Team, slot 36);
  - `t.TryGet("ml", out _)` is false (cut);
  - slots are exactly 0..57 in order;
  - `gy.SoundFor(1) == 128`, `gy.SoundFor(2) == 192`, `vw.SoundFor(2) == 249`, `gy.SoundFor(0) == 128`, `gy.SoundFor(3) == 128`.

  Add `MapSquare` theory cases:
  - (0,0) → "A1"
  - (16383,16383) → "T20"
  - (8192,8192) → "K11"
  - (5000,4000) → "G5"
  - (-50,-50) → "A1"
  - (40000,0) → "T1"

  Change the bad-table cases to use `"slot"`, and add: slot 64, slot -1, a duplicate slot, and a missing slot.
- [ ] **Step 2:** Run `dotnet test tests/Dare.Arenas.Tests --filter VoicePhrases`. Expected: FAIL (no `Slot`/`MapSquare`).
- [ ] **Step 3: Rewrite `voice/phrases.json`.**
  - Keep only the Global Constraints list, in that order, each with `"slot"` = its index. Insert `nr` after `ne` and set `ne`'s text.
  - Drop `"sound"` everywhere.
  - Keep the menus. Every remaining menu still has a phrase.
  - Check the "very quick" menu `v` still lists vy vn vh vs vt vw.
- [ ] **Step 4: Change `VoicePhrases.cs`.**
  - Parse `slot` (0–63, unique) in place of `sound`.
  - Add `SoundFor` and `MapSquare`, per the Global Constraints.
  - Update the class summary: slots 0–63, sound ids 128+slot or 192+slot.
- [ ] **Step 5:** In `ArenaOwnership.Voice.cs`, replace `phrase.Sound` with `phrase.SoundFor(1)` so the build stays green (Task 2 does it properly). Run `dotnet test tests/Dare.Arenas.Tests --filter VoicePhrases`, then `dotnet build Dare.sln`. Expected: PASS, and the build is clean.
- [ ] **Step 6:** Commit: `voice: 58-line phrase table with slots, map square`.

### Task 2: `?v <code> [voice]` and `%coords` (zone)

**Files:**
- Modify: `src/Dare.Arenas/ArenaOwnership.Voice.cs`
- Modify: `src/Dare.Arenas.Core/VoicePhrases.cs` (parsing helper)
- Test: `tests/Dare.Arenas.Tests/VoicePhrasesTests.cs`

**Interfaces:**
- Consumes: Task 1's `SoundFor`, `MapSquare`.
- Produces: `static (string Code, int Voice) VoicePhrases.ParseCommand(string parameters)`. It splits on whitespace: the first token is the code, and the voice is 2 only if the second token is exactly "2", else 1. It also produces `string VoicePhrase.ChatText(int x, int y)`, which replaces `%coords` with `MapSquare(x, y)`.

- [ ] **Step 1: Write the failing tests.** `ParseCommand` cases:
  - "gw" → ("gw",1)
  - "gw 2" → ("gw",2)
  - " GW   2 " → ("GW",2) (lookup lower-cases later)
  - "gw 3" → ("gw",1)
  - "gw x" → ("gw",1)
  - "" → ("",1)

  `ChatText`:
  - `ne` at (5000,4000) → "Need an escort at G5";
  - `gw` → "Woohoo!" unchanged.
- [ ] **Step 2:** Run the filter. Expected: FAIL.
- [ ] **Step 3: Implement both, then change `Command_v`.**
  - Use `ParseCommand(parameters.ToString())`, then `TryGet(code)`.
  - `sound = (ChatSound)phrase.SoundFor(voice)`.
  - `text = phrase.ChatText(player.Position.X, player.Position.Y)`.
  - Use `sound` and `text` in both `SendAnyMessage` calls and in `Callback_Chat`.
  - Update `CommandHelp` `Args = "<code> [voice]"` and the description (voice 2 = the second voice pack; the Dare client sends it).
  - Update the file header comment: sound id 128+slot or 192+slot.
- [ ] **Step 4:** Run `dotnet test tests/Dare.Arenas.Tests` (whole project). Expected: all pass. Then `dotnet build Dare.sln`. Expected: no warnings added.
- [ ] **Step 5:** Commit: `voice: ?v takes the sender's voice, %coords fills the map square`.

### Task 3: Tooling: slots, both voices, voice 2 takes (zone repo `voice/`)

**Files:**
- Modify: `voice/voicetool.py` (`rust_table`, add `RADIO`, `VOICE2_DIR`)
- Modify: `voice/export.py`, `voice/generate.py`, `voice/audition.py` (any `p["sound"]` use)
- Create: `voice/voice2/<code>.mp3` (the 58 picked takes, copied from `spikes/voice/out_vp1/<code>_<pick>.mp3` per `spikes/voice/picks_vp1.json`)
- Create: `voice/eleven.py` (from `spikes/voice/eleven_pack.py` plus `eleven_design.py`'s `call`, writing takes to `voice/takes2/`)
- Create: `voice/audition2.py` (from `spikes/voice/pick_pack.py`, reading `voice/takes2/`, saving `voice/picks2.json`, and a `--promote` flag that copies picks into `voice/voice2/`)
- Modify: `.gitignore` (`voice/takes2/`)
- Modify: `voice/README.md` (voice 2 section, attribution note)
- Test: `voice/test_voicetool.py`

**Interfaces:**
- Consumes: Task 1's `phrases.json` `slot`.
- Produces: generated `voice_table.rs` with `pub struct VoicePhraseDef { pub code: &'static str, pub slot: u8, pub team: bool, pub label: &'static str }`, plus clips `voice128–185.wav` and `voice192–249.wav` in the client worktree.

- [ ] **Step 1: Write the failing tests.**
  - `test_rust_table_lists_menus_and_phrases` expects `slot: 0` / `slot: 36` and no `sound:`.
  - New `test_radio_is_the_voice2_chain`: `RADIO` equals the string in `spikes/voice/eleven_voices.py`.
  - New `test_every_phrase_has_a_voice2_take`: every code in `phrases.json` has `voice/voice2/<code>.mp3`.
- [ ] **Step 2:** Run `voice/.venv/bin/python -m pytest voice/test_voicetool.py`. Expected: those 3 FAIL.
- [ ] **Step 3: Implement.**
  - `rust_table` writes `slot` and documents it ("sound id = 128 + slot for voice 1, 192 + slot for voice 2").
  - `export.py` writes voice 1 from `takes/` plus `picks.json` with `MONSTER,FINISH` to `voice{128+slot}.wav`, and voice 2 from `voice2/<code>.mp3` with `RADIO,FINISH` to `voice{192+slot}.wav`. Both at 11025 Hz, `pcm_s16le`.
  - Before writing, `export.py` deletes every `voice1[2-9][0-9].wav` / `voice2[0-5][0-9].wav` in the sound dir, so cut lines' old files don't linger.
  - It refuses (as now) if any phrase lacks a voice-1 pick or a voice-2 file.
  - Copy the 58 picked mp3s into `voice/voice2/`.
- [ ] **Step 4:** Run pytest again. Expected: PASS.
- [ ] **Step 5:** Export into the client worktree: `voice/.venv/bin/python voice/export.py --client ~/oss-src/voice-packs`. Expected: "exported 58 clips…" (or 116). `ls ~/oss-src/voice-packs/assets/classic/sound/voice*.wav | wc -l` → 116, and the folder is about 2.4 MB.
- [ ] **Step 6:** Commit in the zone repo: `voice: per-voice export, voice 2 (ElevenLabs) takes and tools`. Leave the client changes for Task 4's commit.

### Task 4: Client voice table and sending the voice

**Files (client worktree):**
- Modify: `crates/oss-client/src/game/voice_table.rs` (generated in Task 3)
- Modify: `crates/oss-client/src/game/voice.rs`
- Modify: `crates/oss-client/src/config.rs`
- Modify: `crates/oss-client/src/app.rs`, `crates/oss-client/src/cli.rs` (options plumbing, same path as `enter_to_chat`)
- Modify: `crates/oss-client/src/game/sandbox.rs` (`send_voice`, a `voice: u8` field, `set_voice`)
- Add: `assets/classic/sound/voice*.wav` (from Task 3; removed old ones deleted)

**Interfaces:**
- Consumes: `VoicePhraseDef.slot`.
- Produces:
  - `pub const VOICES: &[(u8, &str)] = &[(1, "Classic"), (2, "Vet pilot")]`
  - `pub fn sound_for(slot: u8, voice: u8) -> u8`, with the zone's rule
  - `pub fn voice_command(code: &str, voice: u8) -> String`, returning `"?v gw"` for voice 1 and `"?v gw 2"` for voice 2
  - `pub fn next_voice(voice: u8, forward: bool) -> u8`, which wraps
  - `pub const SAMPLE_CODES: [&str; 2] = ["tr", "gw"]`
  - `Config.voice: u8`, default 1
  - `Sandbox::set_voice(u8)`

- [ ] **Step 1: Write the failing tests** in `voice.rs`:
  - `sound_for(0,1)==128`, `sound_for(0,2)==192`, `sound_for(57,2)==249`, `sound_for(3,9)==131`;
  - `voice_command` both forms;
  - `next_voice(1,true)==2`, `next_voice(2,true)==1`, `next_voice(1,false)==2`;
  - every `PHRASES` slot < 64 and unique, and there are 58 of them;
  - every phrase has both `voice{128+slot}.wav` and `voice{192+slot}.wav` under `assets/classic/sound` (use `env!("CARGO_MANIFEST_DIR")`).

  In `config.rs`:
  - `Config::default().voice == 1`;
  - `"[chat]\nvoice = 2\n"` round-trips;
  - `voice = 7` and `voice = two` give 1 plus a warning.

  Replace the old test that asserts `(128..=255).contains(&p.sound)`.
- [ ] **Step 2:** `cargo test -p oss-client voice config`. Expected: FAIL to compile or assert.
- [ ] **Step 3: Implement.**
  - Write the `voice.rs` functions.
  - Add `[chat] voice` to the config, parsed and written next to `enter_to_chat`, with the comment `; 1 or 2: the voice others hear your voice lines in`.
  - Carry it through options to `Sandbox` the way `enter_to_chat` goes, including the mid-game settings-change path (`set_enter_to_chat` call sites).
  - `send_voice` sends `voice_command(code, self.voice)`. Offline it plays `voice{sound_for(p.slot, self.voice)}`.
  - Update the module doc (sound id 128+slot / 192+slot).
- [ ] **Step 4:** Run all four client gates (Global Constraints). Expected: all pass.
- [ ] **Step 5:** Commit in the client: `voice: 58-line table, second voice, ?v sends the voice`.

### Task 5: Voice choice in Settings and the profile dialog (client)

**Files:**
- Modify: `crates/oss-client/src/game/settings_ui.rs` (`Row::Voice`, `Kind::Choice`, in `Section::Accessibility` after `EnterToChat`, label "Voice", value from `VOICES`)
- Modify: `crates/oss-client/src/game/login.rs` (`Field::Voice` on all three profile field lists, after Arena; `Login.voice: u8`; Left/Right/Space cycle it with `next_voice`; a pending `sample: Option<u8>` taken with `pub fn take_sample(&mut self) -> Option<u8>`, like `forget`)
- Modify: `crates/oss-client/src/game/profile_dialog.rs` (draws the Voice line: "< Vet pilot >")
- Modify: the screen that owns the profile dialog (where `forget` is drained). It plays `voice{sound_for(slot of SAMPLE_CODES[0], v)}`, then `SAMPLE_CODES[1]` about 0.9 s later. On Play it saves `voice` to the config the same way the profile's name and arena are saved.

**Interfaces:**
- Consumes: Task 4's `VOICES`, `next_voice`, `sound_for`, `SAMPLE_CODES`, `Config.voice`.

- [ ] **Step 1: Write the failing tests** in `login.rs`:
  - `fields_for(true, _, _)` contains `Field::Voice` for all three combinations;
  - with focus on Voice, ArrowRight changes `voice` 1→2 and `take_sample()` returns `Some(2)`, then `None`;
  - Tab from Arena lands on Voice, and from Voice to the next field (Server, or wrapping in the browser);
  - Enter on Voice with a complete form plays (`DialogResult::Play`) and the choice carries `voice`.

  In `settings_ui.rs`: the Accessibility rows include `Row::Voice`, and Right flips `cfg.voice` 1↔2.
- [ ] **Step 2:** `cargo test -p oss-client login settings_ui`. Expected: FAIL.
- [ ] **Step 3:** Implement per the Files list.
- [ ] **Step 4:** Run all four client gates. Expected: pass.
- [ ] **Step 5: Check it by hand.** Run the desktop client against the local zone, or the deployed one read-only. Open the profile dialog, switch Voice, and hear both samples. Change it in Settings, then restart: it's kept.
- [ ] **Step 6:** Commit: `voice: pick your voice in the profile dialog and Settings`.

### Task 6: Attribution, end-to-end check, ship prep

**Files:**
- Modify: `site/pilot.html` footer. Add a line in the footer's existing style: "Voice 2 by ElevenLabs."

- [ ] **Step 1:** Add the credit line. Commit: `site: credit ElevenLabs for voice 2`.
- [ ] **Step 2: End to end, locally.** Run the zone with this branch and two clients: one on voice 1, one on voice 2.
  - `V G W` from each: both hear the sender's voice.
  - `V N E` shows "Need an escort at <square>" and the square matches the sender's map position.
  - `V N R` → "Need a Terrier!".
  - Continuum or text-only gets the text with no sound.

  Record what was and wasn't checked.
- [ ] **Step 3: Merge the integration branches.** Zone: `git merge origin/main`. Client: `git merge dare/main`. Re-run the zone tests and the client gates.
- [ ] **Step 4:** Stop and ask Chris before pushing to `main` or deploying (zone plugin via `deploy/deploy.sh`, client via `deploy/deploy-client.sh`, both `--by 'voice-packs'`). The zone and client must ship together: an old client sending `?v` is fine with the new zone, but the new zone with old clips would play wrong clips (ids renumbered).
