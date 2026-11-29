# Live HUD timers: implementation plan

> For agentic workers: executed inline (superpowers:executing-plans). Steps follow TDD.

**Goal:** game-mode timers that start, stop and end on game events, drawn natively by our clients.

**Architecture:**
- The zone plugin runs timers in its Core (pure, tested).
- It speaks a small "Dare HUD" protocol on packet type 0x3F, in both directions, only to clients that
  sent a hello.
- oss-client (the dare-client repo) sends the hello, decodes the packets and draws timers and banners on
  its HUD at the 12 screen anchors.
- No Continuum fallback (Chris: "dont worry about og continuum").

**Spec:** `docs/superpowers/specs/2026-11-28-live-hud-timers-design.md`, with these approved changes:
- no LVZ fallback;
- timers are arena-wide by default, and a timer may be marked team-only (`team`).

## Global constraints

- **Packet type byte 0x3F in both directions.**
  - The server accepts client packet types below 0x40 only.
  - 0x3F is unused by SubspaceServer and by Continuum.
- **Little-endian; strings are a u8 length plus UTF-8, at most 64 bytes.**
- **Hello (client to zone):** `3F 01 <caps u16>`.
  - Version 1.
  - Capabilities: bit 0 = timers, bit 1 = banners.
- **Zone to client:** `3F <msg u8> …`, sent reliable.
  - `01` TimerSet: `id u8, flags u8 (bit0 paused, bit1 counts up), ms u32 (left, or elapsed when counting up), anchor u8 (0–11, Lvz.REFS order), dx i16, dy i16, style u8 (0 small, 1 large), colour u32 RGBA, label str`
  - `02` TimerClear: `id u8`
  - `03` Banner: `ms u16, style u8, colour u32 RGBA, text str`
  - `04` ClearAll
- **The client counts down locally from receipt time.** The zone resends on any change.
- **Repos and branches:**
  - Zone: dare-zone branch `claude/game-mode-wizard-904376`.
  - Client: `~/oss-src/hud-timers`, branch `hud-timers` from `dare/main`, building against `~/oss-src/oss-core`.

## Review focus

- A client that never sends the hello gets no 0x3F packets: Continuum and old builds stay safe.
- A pilot entering an arena mid-timer sees it at once, with the right time left.
- Timers clear when the arena's game mode stops them, or when the pilot changes arena.
- Bad or short 0x3F data in either direction is ignored, never a crash.
- A team-only timer reaches only that team.

## Tasks

1. **Core protocol** (`src/Dare.Arenas.Core/DareHud.cs`; tests `DareHudTests`).
   - `DareHud.TimerSet(...)`, `TimerClear(id)`, `Banner(...)` and `ClearAll()` return `byte[]`.
   - `DareHud.TryParseHello(ReadOnlySpan<byte>, out int version, out ushort caps)`.
   - Tests: exact bytes for each message, the label cut at 64 bytes, a short hello refused.
2. **Core timers** (`src/Dare.Arenas.Core/HudTimers.cs`; tests `HudTimersTests`).
   - `TimerDef` is parsed from `GameMode:Timers` (JSON list): `id, label, seconds, anchor, dx, dy, style, colour, team?, start[], stop[], restart[], end[]`.
   - `HudTimerSet.On(event, now)` returns the timers it started, stopped or ended.
   - Ending a timer raises `timer.ended:<id>`, which can start the next one.
   - Actions: `message:<text>`, `banner:<text>`, `start:<id>`, `endround`.
   - Tests: parse (including bad JSON giving an empty list and a reason); start, stop, restart, chaining;
     each end action; `TimeLeft`.
3. **Plugin wiring** (`ArenaOwnership.Hud.cs`).
   - Register C2S 0x3F, and keep the set of players who sent the hello.
   - Send the arena's live timers when the hello arrives. Forget the player on leave.
   - Built-in timers:
     - round clock: id 1 "Round", anchor 6;
     - flag hold: id 2 "Freq N holds", anchor 6, dy 20.
   - Banners on flag win, round end and King of the Hill win.
   - Raise the game events into each arena's `HudTimerSet` and run end actions.
   - Document `GameMode:Timers` (ConfigHelp, text) so owners can set it.
4. **Client session** (`crates/oss-session`).
   - `SessionEvent::DareHud(Vec<u8>)` for S2C 0x3F.
   - `Session::send_dare_hello()` sends the hello reliable after each arena entry.
   - Test: the replay or unit test sees the event; the hello bytes are `3F 01 03 00`.
5. **Client HUD** (`crates/oss-client/src/game/dare_hud.rs`; unit tests in the file).
   - `DareHud::apply(bytes, now_ms)` is the decoder and holds the state.
   - `DareHud::draw(...)` draws timers as `m:ss` (or `s.t` under 10 s) with their label, at
     `screen_refs[anchor] + (dx, dy)`, centred on the anchor's x. Banners show for `ms`.
   - Wired into `sandbox.rs` (events) and `hud.rs` (draw).
6. **Test both together locally.**
   - Local zone, a native client build, and the browser build if possible.
   - Hold the flags, watch the hold timer, lose a flag, watch it clear.
   - Round clock restarts after a win.
   - Custom timer: `GameMode:Timers` with a chain.
7. **Merge and push.**
   - dare-zone: merge into main and push.
   - Client: merge `dare/main`, test, merge into `dare/main` and push.
   - No deploy without Chris.
