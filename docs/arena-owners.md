# Owning an arena on Foundation

On the Foundation zone (`5.161.238.245:5000`, Continuum or oss-client) any player can ask for an
arena of their own. If staff say yes, the arena is yours: you choose its settings, its map and
its graphics, and you can pick up to five co-mods to help run it. Everything is public: who asked
for what, who decided, and why.

## First: you need a password on your name

Arena requests and arena powers only work for a **logged-in, password-protected name**. Anyone
could type your name, so the zone only trusts a name once it has been checked against a password.

Foundation has its own accounts (there is no billing server). Every player needs one: the zone
only lets in names that have been claimed, and arena requests and powers only work for a logged-in
name. To claim yours:

1. Go to https://subspacefoundation.com/account/signup and enter your name, a password (8 to 31
   characters) and a recovery email. We email you a 6-digit code; enter it and the name is yours.
   It's first come, first served.
2. In game, log in with that same name and password. That makes you logged in, which you need to
   request or own an arena or to use `?weblogin`.
3. Forgot your password? Use https://subspacefoundation.com/account/forgot: we email a code to your
   recovery email and you choose a new password. You can also change it, and your email, while signed
   in on the site.

**If you played here before:** your old name and password still work in game. The first time you
sign in on the site (https://subspacefoundation.com/account/) with your old name and password, you
will be asked to add a recovery email (we send a code to confirm it). Until you do, you can't
recover the account if you forget the password.

If a login says "This name isn't claimed", this is the step you are missing. Passwords are changed on the site.

## Making an arena

Type, in any arena:

    ?makearena <name> [what the arena is for]

for example `?makearena skyrace Fast racing laps for warbirds`. Or use *Make an arena* in your
hub on the site. There is no approval: the arena is public and yours at once, with a private
draft `#name` to keep building in (`?publish` copies it to the live arena). To build in private
first, use the arena builder (`/build.html`, or `?draft <name>`) and go public when ready.

- The name is 3 to 15 characters of lowercase letters and digits. It must start with a letter
  and must not end in a digit. Names already in use (and `public`, `2v2pub`, `3v3pub`, `4v4pub`,
  `duel`) are taken.
- The description is optional, up to 120 characters. Everyone can read it.
- You can own up to 3 arenas. `?requestarena` still works and does the same thing.

Then go to your arena with `?go <name>`. Staff can still suspend an arena that breaks the rules.

## What owners and co-mods can do

In **your own arena** (the powers do not work anywhere else):

- **Owner:** change settings (`?arenaset` or the web page), upload the map and graphics, pick
  co-mods, and the moderator tools below.
- **Co-mods** (up to 5): change settings and use the moderator tools. They cannot upload files
  or change who the co-mods are.
- **Moderator tools** (both): arena messages (`?a`), the game timer, locking or recycling the
  arena, flags and balls, setting players' ships and teams, prizes, spectating, and chat masks.
  Kicks, bans and zone-wide messages stay with zone staff.

## Commands

For everyone:

| Command | What it does |
| --- | --- |
| `?makearena <name> [pitch]` | Make an arena of your own, right away (needs a password, see above). |
| `?arenarequests` | Lists the newest arenas (and any request still waiting for staff). |
| `?arenalog [name]` | The last 10 public events (requests, decisions, co-mod changes, …), for all arenas or one. |
| `?myarena` | Shows the arena you own: status, co-mods, when someone last entered it. |
| `?weblogin` | Sends you a one-time link to the arena web page (valid 10 minutes, works once). |

Owners and co-mods, in their own arena:

| Command | What it does |
| --- | --- |
| `?arenaset <Section:Key> <value>` | Change one setting, e.g. `?arenaset Warbird:BulletSpeed 3000`. |
| `?arenaget <Section:Key>` | Show the current value of one setting. |

Owners only, in their own arena:

| Command | What it does |
| --- | --- |
| `?comod` | Lists your co-mods. |
| `?comod add <player>` / `?comod remove <player>` | Adds or removes a co-mod (public in `?arenalog`). A new co-mod must have an account (claimed at subspacefoundation.com/account/signup). |
| `?arenamap <file.lvl>` | Uploads a map from your Continuum folder; it becomes the arena's map. |
| `?putlvz <file.lvz>` | Uploads a graphics file from your Continuum folder and adds it to the arena. Uploading a file with the same name as one already there replaces it. |
| `?rmlvz <file.lvz>` | Removes a graphics file from the arena (and deletes it). |

Staff:

| Command | What it does |
| --- | --- |
| `?approvearena <name>` | Approves a request that could not go live on its own: creates the arena and makes the asker its owner (moderators and up). |
| `?declinearena <name> <reason>` | Declines a request; the reason (one line, up to 120 characters) is public (moderators and up). |
| `?createarena <name> [owner]` | Creates an arena at once, without a request; you (or the named player, who needs a Foundation account) own it. Public in `?arenalog` (super moderators and sysops). |
| `?arenaadmin suspend <name> <reason>` | Closes an arena to players (super moderators and sysops). |
| `?arenaadmin revive <name>` | Reopens a suspended or archived arena. |
| `?arenaadmin transfer <name> <player>` | Gives the arena to another player (a name with a Foundation account). |
| `?arenaadmin archive <name>` | Closes the arena at once; its folder is stored away at the next server restart (nothing is deleted). |

To take an arena or its powers away from an owner, use `?arenaadmin` (suspend, transfer or
archive). Removing the owner's group with `?rmgroup` does not last: the module grants it again
the next time they enter their arena.

Staff who own or co-mod an arena keep their own staff group there; their staff group already has
the owner commands, which still work only in the arena they own (or co-mod).

Uploads with `?arenamap`/`?putlvz` need Continuum (it sends the file). With any other client, use
the web page.

## The web page

Sign in at <https://subspacefoundation.com/account/login> (or type `?weblogin` in game for a
one-time link, valid 10 minutes). Your hub is <https://subspacefoundation.com/arena/me>.

- **Everyone** can see <https://subspacefoundation.com/arena/>: every player-owned arena with its
  owner, co-mods and players online, waiting requests, decisions and the public log. The home page
  lists every SubSpace zone, live from the directory servers, A to Z.
- **Without an arena**, the hub's *Make an arena* page launches one (same rules as
  `?makearena`).
- **Owners and co-mods** see their arena: *Settings* (grouped by section, with a description,
  default and range for each).
- **Owners** also get *Map*: **Open the map editor** shows the arena's current map in the browser
  (pencil, rectangle, eraser, undo/redo, zoom and pan; tiles from the map's own tileset, or flat
  colours, or a tileset file of your own that stays in your browser). **Publish** saves it as the
  arena's map and recycles the arena, so players inside come straight back in with the new map.
  You can also upload a `.lvl` made elsewhere. Co-mods can open the editor to look and download,
  not publish. Then *Graphics* (upload `.lvz` files by drag-and-drop,
  remove one with its **Remove** button; a file with the same name replaces the old one) and
  *Crew* (add or remove co-mods; same rules as `?comod`).
- **Staff** get a *Staff* page (<https://subspacefoundation.com/arena/staff>): waiting requests
  with Approve and Decline (moderators and up; a decline needs a public reason), *Create arena*
  (super moderators and sysops, same as `?createarena`), every arena and the event log.
  Suspend, revive, transfer and archive stay in game (`?arenaadmin`).

## Scripts (testing)

An arena can have **scripts**: small Lua files that react to what happens in the arena (kills, flag
captures, a timer) and can show messages, banners and HUD lines, keep scores, and save numbers per pilot
(credits, streaks). An arena runs **up to 8**, side by side: for example a streak bonus, a credits economy
and a season ladder. Each one is a file in the arena's folder: `game.lua` is the script **game** (every
arena's first script, as before), and any other is `scripts/<name>.lua` (a name is 1 to 24 lowercase
letters, digits and `-`). You write and run them on the **Script** tab of the Arena Editor
(`/arena/me#script`).

**Each script is its own.** It has its own sandbox (one script can't read another's variables), its own
**On/Off switch**, its own staff lock, log and **saved data**. An event reaches every running script, one
after another, in the arena's order (the order they were added; `?script order` changes it), and each gets
the same event: no script can change what the next one sees. A script that breaks a limit is switched off
alone; the others keep running.

**Owners' model** (2026-12-05): draft a script and work on it; when it's ready, switch it **On** in the
arena; if it breaks, switch it **Off**, fix it and switch it on again. Players aren't told that a script runs.

**The Script tab.** At the top is the list of the arena's scripts. Each row has the script's name (click it to
open it in the editor), a line saying *Running* or plainly why not (switched off, changed since it was
published, locked by staff, scripts in public arenas switched off zone-wide, a ranked arena, a mistake in the
file), and **one On/Off switch**: it means "this script runs in this arena" and nothing else. The arena's
public/private setting is not on this tab (it is *Privacy* on Overview). **New script** starts an empty one
under a name; it exists once you save it. Under the list, the editor (colours, line numbers; Tab indents,
Ctrl/Cmd+S saves) and **Save**, which checks the script first: a mistake shows its message and marks the
line, and nothing is saved; a saved script loads at once. The **log** (last 200 lines, refreshed every 5
seconds) links `game.lua line 12` (or `scripts/ladder.lua line 12`) to that line. Unsaved changes stay in this
browser. At the side, **Examples** (*Use this* puts one in the editor) and **Reference** (every function and
event, with a filter, and the limits). **Saved data** at the bottom shows what the script keeps, with
**Download saved data** (one JSON file) and **Delete saved data**. Co-mods see the tab and can switch scripts
on and off, but can't save, use examples, download or delete.

**In a public arena** the scripts can't be edited (edit them in the draft and `?publish`, or make the arena
private on Overview while you work), but each one's switch works: switching a script **On publishes the copy
the arena has** (the same check as Save: it must compile) and runs it. A co-mod can switch on only a copy
that is already published. Zone arenas run by staff say scripts don't run there.

A script runs only while its arena is running, so enter the arena (or have a tester in it) to see it work.

### Scripts in public arenas

A public arena runs a script only if that exact text was **published**:

- `?publish` (or *Publish* on the web) copies every script from the draft with the rest, each after the
  same check as *Save*: it must compile, and it must be switched on and not locked by staff in the draft.
  A script that fails isn't published (the live arena keeps the copy it had) and the publish says why;
  the others publish. A script no longer in the draft is removed from the live arena (its saved data is
  kept and shows in the list as removed until it is deleted). The live arena runs them in the draft's order.
- Switching a script On on the Script tab, or `?script on <name>` in the arena, publishes the arena's copy
  too (owner). `?script publish [name]` in a private arena does the same, so it keeps running when the
  arena goes public.
- The zone records each published script's SHA-256, who and when. If its file changes any other way (by
  hand, or a staff rollback) it stops at its next load and its status says why; switch it on again (or
  publish) to run that copy.
- Staff can stop scripts: `?script off <arena> [script]` locks one script, or all of them, off (only staff
  can lift it); `?publicscripts off` stops every public arena's scripts at once.
- An arena in a ranked playlist runs no script, so ratings stay fair.
- Public arenas get lower limits: **3 messages a second** and **`pay()` 25,000 points a minute** for the
  whole arena (drafts and private arenas keep 10 and 100,000).
- The draft `#foo` and the live `foo` keep separate saved data: publishing copies scripts, never data.

**An arena built from a live draft** shows its draft's scripts: if the arena `foo` has a live draft `#foo`,
the Script tab for `foo` says "This arena is built from its draft #foo" and edits **#foo's** scripts and data;
`?publish` puts them live.

### Saved data

Each script keeps its own data: the arena's (`arena.data`, at most 64 KB) and each pilot's (`pilot.data`, at
most 4 KB). Together an arena's scripts keep at most **256 KB** of arena data and **16 KB per pilot**. One
script can never read or overwrite another's data.

- **Switching a script off never deletes its data**, whoever or whatever switches it off (you, a co-mod,
  staff, the zone switch, an overrun, the arena going public, a publish removing it). Switched on again,
  it picks up where it stopped.
- **Deleting is its own action**: *Delete saved data* on the Script tab, or `?script wipe <script>` in game
  (owner only). In a live or private arena (the only copy), or when the data is over 4 KB or more than 10
  pilots, you type `<arena>/<script>` to confirm (for example `skyrace/ladder`); a small draft's data needs
  one confirm (`?script wipe <script> yes`). Download it first if you may want it back.
- **The safety net**: deleted data is kept 7 days, and once a day the zone keeps a copy of each script's data
  for 7 days. Staff can put one back (`?scriptrestore`), for example after a season reset with a bug. A restore
  that would go over the caps is refused with the sizes.
- When a draft becomes a private arena (leftover drafts do, when the zone starts) every script's data, switch,
  staff lock and order move with it.

What a script can't do, in plain words:

- It can only use the game functions listed at `GET /api/arena/script/reference`; no files, no network, no
  zone settings or other arenas, no other script's variables or data.
- Each time it runs it gets a small time and memory budget. **The arena's scripts together** may use 20 ms in
  any second; when a second goes over, the script that used most of it is charged an overrun. Three overruns
  inside a minute switch **that** script off. A script keeps at most 16 MB, and an arena's scripts 32 MB together.
- Limits shared by the whole arena (adding scripts never raises them): 10 messages a second (200 characters
  each), banners and HUD lines of 48 characters, 20 HUD updates a second, `pay()` at most 10 calls a second
  and 100,000 points a minute. Per script: 8 repeating timers (`every`, at least 1 second).
- `?script on` and `?script reload` (and switching on from the web) work at most once every 2 seconds per
  arena. A reload doesn't reset the overrun count.
- Each script is at most 64 KB. Saving checks it first and tells you the line of a mistake.

Things that may surprise you:

- `message("a", "b")` sends only `"a"`: to send to one pilot or a team, pass the pilot or the team
  number first (`message(pilot, "hi")`, `message(2, "hi")`).
- A handler stopped by its budget keeps the changes it made before it stopped; nothing is rolled back.
- Keep a pilot's `data` only while they are in the arena: read `pilot.data` again when they come back.
- `hud.json` has no supported `"script"` item: a script's HUD lines and timers can't be moved there.

Commands, for owners and co-mods in the draft, the private arena or the public arena (each means the arena you stand in):

| Command | What it does |
| --- | --- |
| `?script` | Each script: on or off and why, published or not, last error, time and memory used. |
| `?script on [script]` / `?script off [script]` | Switch one script (or all) on or off; off keeps its data. In a public arena, the owner's On publishes the copy. |
| `?script reload [script]` | Read the script(s) again. |
| `?script publish [script]` | Owner, in a private arena: pin the script(s) so they keep running when the arena goes public. |
| `?script order <scripts...>` | The order events reach the scripts. |
| `?script wipe <script> <confirm>` | Owner: delete one script's saved data (`<arena>/<script>`, or `yes` for a small draft). |

Staff (super moderators and sysops): `?script off <arena> [script]` switches one script or all of an arena's
off and locks them, public ones too (`#<arena>` for its draft); `?script on <arena> [script]` lifts it;
`?scriptinfo [arena]` shows every script's numbers and last log lines; `?scriptrestore <arena> [script]`
lists the kept copies of saved data and `?scriptrestore <number>` restores one; `?publicscripts [on | off |
config]` flips `[DareArenas] PublicScripts`, the zone-wide switch for scripts in public arenas (kept across
restarts; default on). The web API: `GET/POST /api/arena/script` take `"script"` (default `game`);
`POST /api/arena/script/wipe` takes `{"arena", "script", "confirm"}`; `GET /api/arena/script/export?arena=&script=`
downloads the data.

## Voice menu

Pilots on the Dare client press **V** and a few letters to send spoken lines ("He's red!",
"Woohoo!") to their team or the whole arena. Each player gets 3 lines per 6 seconds, then 10
seconds of voice silence. Change that with `Voice:Burst`, `Voice:Window` and `Voice:Silence`, or
turn voice off in your arena with `?arenaset Voice:Enabled 0`.

## Limits

- Up to 3 arenas, 3 drafts and 3 waiting requests per pilot.
- Up to 5 co-mods per arena.
- Map: one `.lvl` per arena, at most 2 MB.
- Graphics: `.lvz` files of at most 5 MB each, at most 10 per arena. Replacing a file keeps its
  slot; `?rmlvz` (or the web page) frees one.
- Settings: at most 20 changes per minute per arena (in game and web together). `Modules`
  settings can't be changed, and the map and graphics lists change only through uploads.
- An arena nobody enters for **30 days** is archived (never while players are in it): it closes
  and its files are stored away at the next server restart, not deleted. Staff can bring it back with `?arenaadmin revive`.
- Every decision (request, approval, decline, staff create, transfer, suspend, revive, archive, co-mod change)
  is public in `?arenalog` and on the web page.

## Arena bots

Owners can use **Arena editor → Bots** to add, edit, or remove bots. Choose a
behavior and ship, and click the arena map to add waypoints. The editor also
accepts greetings and keyword replies, and has Team and Priority fields. Save
stores the bot in the selected arena. Click **Deploy** to enable it or **Stop** to take it out
while keeping its settings.

In the Open SubSpace client, choose **Esc → B (Manage bots)**. The panel has
Create, List, Change, Deploy, Stop, Remove and Help. Rows that need a bot name
put the command on the chat line and say what to type. The same commands work
directly in chat:

```text
?bots                              help
?bots create Sparring fighter 3    make a bot and send it in now (ship 3 = Spider)
?bots list                         your bots, their teams and whether each is in
?bots set Sparring team 2          put it on team (frequency) 2 (the web Team field does the same)
?bots set Sparring priority 8      1-9; when room is short, lower priority bots step aside first
?bots match 2 4                    field 4 bots on team 2 (?bots match 2 off removes it)
?bots set Sparring patrol ship 2   change behavior or ship; waypoints and chat are kept
?bots set Sparring chat on         answer when a pilot says its name (chat off to stop)
?bots stop Sparring                take it out, keeping its settings
?bots deploy Sparring              send it back in
?bots remove Sparring              delete it
?bots stopall                      stop every bot in the arena (keeps settings)
```

Behaviors are `fighter` (chases and shoots pilots), `patrol` (flies its
waypoints), `sentry` (guards a spot) and `idle` (sits still). A fighter with no
one to chase and no route, or a patrol with no waypoints, roams the map. Without a behavior
or ship, `create` makes a fighter in ship 1. Waypoints, greetings and replies
are set in the Arena editor. If the zone has no bot program installed, the
commands say so instead of claiming the bot will join.

Bot names are plain: type `Sparring`, not `Sparring [bot]`, and a name can't be a
pilot account's. An arena can have up to 16 bots. Each has a team (0-9999,
default 0) and a priority (1-9, default 5). A match size (`?bots match <team> <size>`)
says how many bots a team fields.

Bots make room for pilots. When a pilot flies on a team whose bots are over
its size, a bot breaks off within 8 seconds, spectates, and leaves the arena 20-60
seconds later; the lowest priority goes first. When the pilots go, a bot returns
3-15 seconds later. Only flying pilots count, so spectators never push a bot
out. Real players are never moved. Bots are not counted as players anywhere
(arena counts, the web page), and anyone can type `?bots` to see which pilots in
the arena are bots.

Bots run while a pilot is in the arena and for about a minute after the last
pilot leaves.

For a zone install, set `OSS_BOT_LINUX` to the Linux x86-64 `oss-bot` executable
when running `deploy/deploy.sh`. The deploy bundles it with the plugin. The
`[DareArenas]` settings `BotProgram`, `BotServer`, and `MaxBots` override the
bundled executable, loopback game address, and zone-wide cap (30 by default).
Set `MaxBots = 0` to disable launches. The in-game tutorial's bots are separate:
they don't count against `MaxBots` and have their own `[Tutorial]` settings
(`deploy/README.md`, "Zone settings: the tutorial and bots").

### Optional generated bot banter

Deploy the updated plugin with a fresh Linux build of `oss-bot`. On the zone
server, create `conf/bot-chat-secrets.conf` with mode 0600, readable by the zone
service account. Restart the zone after setting or changing the key.

```ini
[OpenAI]
ApiKey = <project API key>
Model = gpt-4.1-mini
```

Players can address a deployed bot in public chat with
`Sparring anyone up for a round?` (use the saved bot label). Public messages that
mention a bot can go to the API, along with at most the previous exchange from
the same pilot. Replies are public. The zone allows at most 12 conversation
requests per hour. The activity slider controls the per-bot cooldown. Ordinary
chat and private flight orders stay local. Replies use a brief typing delay
that scales with message length. Enable **Chat with other bots** on two bots in the
same arena for occasional two-line public exchanges while pilots are present.
These exchanges use a separate zone-wide limit of one every 20 minutes.

### Private flight orders

The arena owner can send a private message to a deployed bot while both are in
the arena. For example, type `:Sparring [bot]:follow me` in game.

- **Come here** flies to where your ship was when you sent the message.
- **Follow me** follows your ship until you leave the arena or give a new order.
- **Stay here** or **stay here until I say go** holds the bot's current position.
- **Go** or **resume** restores its configured behavior.

These orders run locally and take priority over configured flight and combat.
Updating the zone plugin requires a matching Linux build of `oss-bot`.
