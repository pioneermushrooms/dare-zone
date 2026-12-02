# Architecture

How the Foundation zone fits together. Decisions behind it are in `adr/`; required behaviour in
`requirements.md`.

## Pieces

```
 players (Continuum, desktop client, browser client)
        │ UDP game protocol                    │ HTTPS
        ▼                                      ▼
 SubspaceServer (vendor/, upstream)        Caddy (web server)
   + Dare.Arenas plugin ◄── loopback HTTP ──┤  /arena/*, /account/*, /pilot/* → plugin web API
        │                                    │  /play/*  → browser client files (dare-client)
        ▼                                    │  WebTransport gateway → zone UDP (dare-client)
 Dare.Arenas.Core (pure logic, stores)       │  static site (site/)
        │                                    │  /clientlog → log collector (deploy/clientlog)
        ▼                                    │  ship/graphics generator service (ships/)
 files on the server: accounts, arenas, maps, settings, script data
```

- **Plugin (`src/Dare.Arenas`)**: SubspaceServer modules. `ArenaOwnership` is split into partial
  classes by feature (`ArenaOwnership.Bots.cs`, `.Scripting.cs`, `.Tutorial.cs`, ...). It handles
  game events and commands and runs an `HttpListener` on loopback for the web tools; handlers that
  touch server state run on the server's main loop (`WebServer.OnMain`).
- **Core (`src/Dare.Arenas.Core`)**: everything that can be tested without the server: account and
  arena stores (file-backed, thread-safe), game rules (flag hold, base hold, rounds, matchmaking,
  ratings), the bot director and lineups, the tutorial, the voice phrase table and limiter, HUD layout,
  and arena scripting (`Scripting/`, MoonSharp Lua in a sandbox with budgets).
- **Web tools (`src/Dare.Arenas/Web/wwwroot`)**: the arena editor (map, tiles, LVZ, settings, game
  modes, scripts, bots), Armory and account pages; plain JS, served by the plugin.
- **Site (`site/`)**: static public pages (home with live chat and the play entry, features board,
  Foundry, arena lists, tutorial page). The home page loads the browser client from `/play/`.
- **Client**: built from `subspace-foundation/dare-client` (Rust, desktop and wasm). The browser build
  talks to the zone through a WebTransport-to-UDP gateway. Zone-specific behaviour reaches the client
  through server data and a capability hello (packet `0x3F`), so stock clients still play.
- **Bots**: the zone starts `oss-bot` processes (from dare-client) for arena owners' bots and the
  tutorial cast; `BotDirector` decides who flies.
- **Generators (`ships/`, `voice/`)**: Python tools and a small service for ship, item and tile art, and
  the voice clips; output lands in the Armory or `voice/`.

## Deploy

`deploy/` holds the guarded scripts. Every deploy records what it shipped (commit, file hashes, who)
on the server, refuses to roll back live commits or overwrite hand-changed files, and takes a server-wide
lock. Only the pushed tip of `main` is deployed. See `deploy/README.md`.

## Boundaries worth knowing

- Never edit `vendor/SubspaceServer`; extend through the plugin.
- Game protocol compatibility: Continuum and stock clients must keep working; extensions are opt-in.
- Owner content (maps, settings, scripts, uploads) is untrusted input: validated by `UploadPolicy`,
  `SettingsPolicy`, `DraftRules` and the script sandbox.
