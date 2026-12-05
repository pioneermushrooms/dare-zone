# Requirements and must-not-regress list

What the product owner has asked for, and behaviour that must not break again. Each line names the
automated test that guards it, or says "needs test". Product owner
review of this list is pending. When you add or change required behaviour, update its line and its guard
in the same pull request; never remove a line to make a change pass.

Tests run in CI on every pull request and every push to `main`: `dotnet test Dare.sln`, `node --test tests/js/*.test.js`, `deploy/test-live-guard.sh`, `tools/check-site.sh`, `tools/test-sync-tutorial-vectors.sh`. Tests under `ships/` exist but are not yet run by CI; lines that rely on them say "(not in CI)".

## Must not regress

| # | Behaviour | Guard |
|---|---|---|
| NR1 | A deploy never rolls back work already live from another branch (the live commit must be contained in what is deployed). | `deploy/test-live-guard.sh` |
| NR2 | Every site file is published; pages keep their font stylesheet; the home page loads the client with a version parameter. | `tools/check-site.sh` |
| NR3 | Flag-hold modes: holding every flag starts a countdown; the win comes only when it ends; losing a flag cancels it. | `FlagHoldTests` |
| NR4 | Arena bots deploy per arena and keep running across plugin deploys. | `BotLineupTests`, `BotDirectorTests`; plugin deploy keeping the bot binary: needs test |
| NR5 | Arena bots fly when only guests are in the arena. | needs test |
| NR6 | Imported `.lvl` maps show their real tiles, never solid placeholder blocks; maps without a tileset show the standard tiles. | needs test |
| NR7 | Generated ship sheets keep the game's layout: 40 headings, nose up first, clockwise. | `ships/test_service.py` (not in CI) |
| NR8 | Ship generator image quality is not reduced by lighting or turning modes; every mode keeps the sheet size. | `ships/test_graphics.py` (not in CI); visual quality: needs review step |
| NR9 | The voice menu works in the live client, with the phrase table intact. | `VoicePhrasesTests` (table only); live menu: needs test |
| NR10 | Signing in is remembered across server restarts and returns to the page the user was going to. | `WebSessionPersistenceTests`, `SafeNextTests` |
| NR11 | Everything saved belongs to the account, not the pilot name; switching names loses nothing. | `PersonTests` |
| NR12 | Arena owners cannot change zone-level settings. | `SettingsPolicyTests` |
| NR13 | The header is the same on every page and does not shift on navigation. | needs test |
| NR14 | Entering the game from the home page takes one press for a signed-in pilot, and nothing downloads before it. | needs test |
| NR15 | A script runs in a public arena only if its exact text was published (hash match). | `PublicScriptsTests` (run rule, publish plan, hash record), `DraftFilesTests` (a refused script keeps the live copy) |
| NR16 | Turning off `PublicScripts` stops every public arena's script and none starts until it is on. | `PublicScriptsTests` (zone switch wins over every other fact; the staff flip overrides the config and is kept across restarts) |
| NR17 | A staff lock can't be lifted by the owner, in public as elsewhere. | `ScriptRightsTests`, `PublicScriptsTests` (a staff lock stops a public script even with its switch on) |
| NR18 | Switching a script off never deletes its saved data; only *Delete saved data* does, and it needs `<arena>/<script>` typed when the data is the only copy or large. | `MultiScriptTests` (off keeps data and on resumes; delete keeps a 7-day copy), `ScriptRulesTests` (typed confirmation) |
| NR19 | One script can't read or overwrite another script's saved data, and adding scripts never raises an arena's message, HUD or `pay()` limits. | `MultiScriptTests` (two scripts' data, shared message and `pay()` budget, shared HUD ids, per-arena data caps) |

## Site and play flow

- The home page is the way into the game. A signed-in pilot presses Enter once to fly. Nothing loads before that press. — needs test
- Leaving the game returns to the home page. — needs test
- The home page shows live zone chat for the selected arena, resizable from corners and sides, with the arena and player lists attached to it. Signed-out visitors are invited to sign in to chat. — needs test
- The arena picker lists every arena with its pilot count. — `PublicCountsTests` (counts)
- One header on every page: the same buttons, evenly spaced, with the pilot button as the single account control centre. The pilot menu always opens on top. — needs test
- One visual theme with no toggle. Text must be bright enough to read; buttons must not glare. — needs test
- Long-running drawing or generation shows one shared progress popup with Cancel. — needs test
- A public features page shows the roadmap and lets signed-in pilots suggest and vote (up, down, net), with suggested, implemented and cancelled columns. — `FeaturesBoardTests`
- Staff have an admin page that lists all zone commands. — `StaffConfTests` (partial)

## Accounts and profiles

- A pilot name can be claimed with a password only. More names can share the account. The page states clearly that password recovery may be impossible without an email. — `NoEmailAccountTests`; warning text: needs test
- Guests get a new, playful space-style name each time, with no setup. — `GuestNamesTests`
- One account can hold several names. Changing the recovery email does not reset every name's password. — `PersonTests`
- Each account may own up to 10 arenas across all its names. Staff can raise the limit on request. Deleting a name hands its arenas to another name on the account. — `ArenaAccountTests`, `ArenaCreateTests`
- Arenas are public or private by a simple switch that the owner can flip at any time. The owner can discard an arena. — `ArenaVisibilityTests`
- The account page shows its cards side by side, all collapsed except the main account card. — needs test
- Public profiles: a grid by category with a small avatar; a wall with dated messages, replies and @mentions that notify the mentioned pilot; direct messages. — `ProfileWallTests`, `PilotProfileTests`
- Profiles show only what the pilot shared publicly, with contributions in the left column above arenas. — needs test

## Arena editor

- Restart from the editor. If players are online, show the count, offer an announcement with a countdown or scheduled time, and allow skipping every prompt. — `RestartStoreTests`, `RestartTimesTests`
- "Enter arena" enters the game. If saved changes are not live yet, offer "Restart and enter". — needs test
- Zone administrators can open and edit every arena, including the public one. — needs test
- A dropped `.lvl` opens as a draft and needs an explicit Publish. Uploaded maps go to a personal map library and can be applied to any owned arena. — `PilotMapsTests`
- The map editor shows real tile images and offers a full drawing tool set: shapes with automatic corners and caps, lines, text, wall thickness, selection, mirror. — `drawtools.test.js`, `tiles.test.js`
- Tilesets follow a documented, machine-readable tile layout that can be replaced without code changes; walls auto-join. — `tiles.test.js`, `tileart.test.js`
- A Tile Editor tab creates and saves tilesets and applies them to a map. Default tilesets are listed in both editors. Each tileset appears once, with only the colours it has. — `tileart.test.js`
- Settings tab: descriptions on hover, sliders and toggles, named presets that can be applied to other arenas, settings file upload. Out-of-range values are refused. — `PilotSettingSetsTests`, `SettingSpecTests`, `SettingValueTests`
- LVZ overlays can be created, placed with snapping guides and saved with the map. Stock countdown and banner images are provided. — `lvz.test.js`, `lvz-screen.test.js`, `labels.test.js`
- The editor has a chat that toggles open, does not cover the work area, and defaults to the arena being edited. — needs test
- Ready-made maps and a random map generator are available. — `mapgen.test.js`

## Game modes and scripting

- A game mode wizard offers a quick start with simple toggles, and sandboxed Lua for advanced owners. — `ArenaScriptTests` and the `Script*Tests` suite
- Public arenas run a script only as a published, hash-pinned copy, with owner, staff and zone-wide off switches, no scripts in ranked arenas, and lower message and `pay()` limits (ADR 6). — `PublicScriptsTests`, `ScriptApiTests` (public limits)
- An arena runs up to 8 scripts (`game.lua` and `scripts/<name>.lua`), each with its own sandbox, switch, staff lock and saved data, sharing the arena's limits; deleting saved data is its own action with a typed `<arena>/<script>`, export and a 7-day safety net staff can restore from (ADR 6). The Script tab lists them, each with one On/Off switch; the arena's privacy is not on it. — `MultiScriptTests`, `DraftFilesTests`, `script-tab.test.js`
- Timers are programmable from game events (flag taken, all flags held, and so on), run end actions, and can be placed on the map or the player's screen through a screen designer. — `gamemode-timers.test.js`, `HudTimersTests`, `hud-layer.test.js`
- Game modes can be published and kept like other shared items. — `GalleryGameModesTests`
- Matchmaking with a visible queue, ratings, and a balancer that keeps teams as even as possible; a friends list. — `TeamBalancerTests`, `MatchRatingTests`, `FriendsTests`
- The wizard should expose every server game-design setting. — partial; needs coverage test

## Graphics, Armory and Foundry

- Generators follow each sheet's row and frame meaning (weapon levels, bouncing, special variants) and keep black transparent. — `ships/test_graphics.py` (not in CI)
- Ships can turn flat with relighting, or in 3D as a tilted solid; tumbling items turn as solids. — `ships/test_graphics.py` (not in CI)
- The Armory covers all game art, including HUD art, and has a top-menu link. — `armory-icons.test.js`
- Generating does not require assigning the result first. Results can be added to the Armory without applying them. Groups of pictures can be saved as sets and applied together, with a warning that shows what will be replaced. — `armory-sets.test.js`, `ArmorySetStoreTests`
- Pictures across the site are a still frame that animates on hover, shown with their given name only, never the prompt. — needs test
- The shared gallery holds ships, graphics, maps, tilesets, banners and game modes, credits the contributor, detects the kind of an upload, and offers "Add to my Armory" only for items not already kept. — `GalleryMapsTests`, `GalleryStoreTests`
- A pilot's own graphics override the arena's, with a switch to go back to the arena's. — `PilotGraphicsStoreTests`
- Item count digits keep identical glyph shapes when restyled, and all digits can be styled at once. — `ships/test_digits.py` (not in CI)
- Item icons can be edited by frame, background and contents separately. — partial; needs test
- Slots the game has no use for are still offered as free images. — needs test

## Client

- An in-game settings window opens from the Esc menu for arena owners and administrators. While it is open, keys do not move the ship or camera; navigation hints are shown; the mouse works. — needs test
- Esc menu options: zoom by a readable scale, radar and HUD size, saved per pilot. — needs test
- Accessibility and clarity settings live in the regular settings UI. A player's clarity choices always win over zone styling. — client clarity test
- The loading screen shows steady progress and a sequence of ship-preparation messages, in order, without repeats. — client connect-screen test
- Replays, a spectator camera and a killcam. — needs test
- The client stays close to standard game behaviour. Zones customise through server data and zone-driven HUD and menus. A zone that needs the extended client tells a standard client why it cannot join. — partial; needs test
- The desktop client is the main form factor; the browser stays at parity as long as practical. — not started
- The browser port can be packaged as a neutral, ready-to-host bundle with no zone-specific content. — in progress

## Bots and tutorial

- Arena owners run bots only in arenas they own, managed from an in-game menu: create step by step, list with status, deploy, stop all. — `BotCommandTests`, `BotDataTests`
- Bots report position as a normal client does, make room for players, and play recognisable styles. — `BotDirectorTests` (partial)
- New players get a short tutorial in a private arena, then go to the public arena, or to an arena list if it is empty. — `TutorialHintTests`, `tutorial.test.js`
- Up to 10 tutorials can run at once; beyond that each gets a single bot. — `TutorialCastTests`
- The tutorial's base door closes behind the player, and the engine shutdown never pushes the player out. — `TutorialDoorTests`
- Browser and desktop tutorials share one script and timing. — `TutorialVectorTests`
- New players use on-screen buttons and prompts instead of typed commands. — `tutorial-lvz.test.js` (partial)

## Voice

- A canned voice menu: one key opens it, short key sequences send phrases, team or arena scope, spam protection, the menu closes after sending. — `VoicePhrasesTests`, `VoiceLimiterTests`
- A second voice pack, chosen by the sender and heard by everyone. — needs test
