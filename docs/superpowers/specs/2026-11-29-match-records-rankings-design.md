# Match records and rankings (draft, 2026-11-29)

Steps 1–2 of the social and competitive plan. Steps 3–5 (friends, cross-zone channels, a matchmaking queue)
are at the end, for Chris to order before they're built.

The split: **the zone and the site are authoritative** (every record and rating is in the accounts db,
`dare-arenas.db`). **Clients only show** them, through chat replies everyone gets and a generic table window our
client draws (experimental extension 128, below).

## 1. Match records

A **match** is one round of an arena that has rounds: `GameMode:RoundTime`, a game mode rule
(`GameMode:Rule`, `Lives`, `WinScore`), or a flag game (`FlagHold`). Arenas with none of these record nothing.

- It starts when a round starts (`round.started`) and ends where the round code already ends it: time up
  (`RoundOver`), a win (`round.won`: first to N, last team flying, a flag win) or a timer's `endround`. A settings
  change that restarts the round throws the unfinished match away.
- **Who played:** every pilot in a ship at any point, by name, with their team (the freq they spent most time on),
  kills, deaths (team kills don't count) and seconds in a ship. Guests are recorded by their guest name, and never
  rated.
- **Teams:** score (captures, holds or kills, the round's own score line; kills when the mode has no score),
  and place (the winner first, then by score; equal scores share a place).
- **Kept when** it lasted at least 30 s and two or more teams had a pilot present for a real part of it
  (`max(30 s, 40 %)` of the match). Otherwise it's dropped (one pilot alone in a ctf arena records nothing).
- Event names are the game mode's (`round.started`, `round.won`, `round.ended`); this adds none.

## 2. Rankings

- **Playlists** are what's ranked: a short name (`ctf`, `duel`, `4v4`). **Staff** put an arena in a playlist
  (`?rankedarena <arena> <playlist>`, or `off`); owners can't, so nobody farms rating in their own arena with an
  alt. Matches in other arenas are recorded but not rated. Later the queue (step 5) matches players per playlist.
- **Glicko-2**, one rating per pilot name per playlist: start 1500, RD 350, volatility 0.06, τ 0.5. Each match is
  one rating period. Idle time raises RD (one period per day away, at most back to 350).
- **Teams:** each counted pilot plays one game against each other team, rated as that team's average rating
  and RMS RD; the result comes from the places (higher place wins, the same place draws).
- A match is **unrated** when fewer than two teams have a signed-in pilot counted, or one person flies two names in
  it (`person_id`), so alts can't feed each other.
- **Leaderboard:** pilots with 5 or more rated games in the playlist, by rating. Fewer games show as
  "provisional" on the pilot page.

## Where it shows

- **Chat (Continuum too):** `?rank [name] [playlist]`, `?top [playlist] [page]`, `?matches [name]`. After a rated
  match each rated pilot gets `Rating (ctf): 1523 (+23)`.
- **Site:** the pilot page (`/pilot/<name>`) gets Ratings and Recent matches; `/account/leaderboard` is the
  leaderboard, a tab per playlist. Data: `GET /account/api/ratings?name=`, `GET /account/api/leaderboard?playlist=&page=`,
  `GET /account/api/match?id=`. All public reads; nothing new is written from the web.
- **Our client:** a generic table window (below). `?top` and `?rank` send it to clients that announced it; others
  get the chat lines.

## Experimental extension 128: zone tables

Until the SCX hello lands (client-extensions-v0 §7), a client announces it with **bit 4 (`0x0004`)** in the legacy
Dare hello's caps. Messages ride packet `0x3F` with byte 1 = `0x80` (no legacy HUD message uses it, so older
clients drop them):

| msg | dir | payload |
|---|---|---|
| `3F 80 01` table | Z→C | id u8, title str, foot str, columns: u8 count × { title str, width u8 (characters), align u8 (0 left, 1 right) }, rows: u8 count × { command str (sent as chat when the row is picked; may be empty), cells: one str per column } |
| `3F 80 02` close | Z→C | id u8 |

Strings are u8 length + UTF-8. At most 8 columns and 40 rows; big messages use the base protocol's big-packet
support. The client draws it in its own menu style, Esc closes it, and picking a row sends its command (for
example `?rank Kim ctf`). Nothing in it is about rankings, so it moves under `zoneui` (ext 4) once that's
designed. Fallback: the command's chat lines.

## Steps 3–5: proposed order (for Chris)

1. **Friends and online list** (next): `?friend add|remove|list`, an accounts-db table keyed by person, an online
   list from the zone (and the directory for other zones later), `?goto <friend>` joining their arena. The friends
   window reuses the table window. Small, and the queue and channels both want it.
2. **Matchmaking queue** (`?play <playlist>`): needs ratings (done) and playlists (done). Arenas opt in by being in
   a playlist with `Queue = on`; the zone groups queued players by rating, then sends them in and starts the round.
   SubspaceServer already ships `SS.Matchmaking` (`?next`, 1v1 and team-versus matches, boxes); build on it and
   feed it our ratings rather than writing a second queue.
3. **Cross-zone chat channels on the account**: the biggest; needs a channel store, the web chat bridge, and a way
   for other zones to relay (biller-style or the site). Last, because it touches other zones.

## Step 3 as built: friends (2026-11-30)

- **Between people, not names:** a pilot's other names share their friends. One asks, the other accepts (or both
  ask). Either side ends it, or withdraws or turns down a request. At most 200 friends and 25 open requests.
- **Zone:** `?friend` (list; a table window for our clients, where picking a friend joins them and picking a request
  accepts it), `?friend add|accept|remove|decline <name>`, `?join <friend>` (their arena, when public: private
  arenas and `#` drafts show as "a private arena" and can't be joined). On logging in, online friends get
  "Friend: Kim is online in ctf (?join Kim)" and the pilot gets who's on and any requests. Guests can't keep friends.
- **Site:** `/account/friends` (online first with arena, requests to accept or decline, ask by name, remove), an
  Add friend button on pilot pages, Friends in the pilot menu. API: `GET /account/api/friends`,
  `POST /account/api/friends/add|remove {name}`; a request made on the site is told to the other pilot in game.

## Step 4 as built: the matchmaking queue on SS.Matchmaking (2026-11-30)

SubspaceServer already runs the queues and the matches (`SS.Matchmaking`: `?next`, `?cancelnext`, `?group`, 1v1
and team-versus boxes in `conf/TeamVersusMatch.conf`). Upstream, its stats and its team balancing go through an
`IGameStatsRepository` backed by PostgreSQL, which Foundation doesn't run, so matches weren't kept and teams were
random. Now:

- **`Dare.Arenas.MatchmakingStats`** (a second module in our plugin, listed right after `MatchmakingQueues` by
  `deploy/apply-local.sh`) is that repository, over the accounts db:
  - `SaveGameAsync`: the game JSON (`MatchmakingGame`) becomes a match record and is rated; each rated pilot gets
    "Rating (2v2): ...". Playlist: the arena's when staff ranked it, else the queue's name (GameTypeId → Queue in
    `TeamVersusMatch.conf`), "1v1" for duels. Everyone the matchmaker put in counts (no farming: it picks teams).
  - `GetPlayerRatingsAsync`: our ratings, so the matchmaker's balancer (best pilot to team A, next two to team B,
    and so on) uses real skill; unrated pilots count as 1500.
  - SS.Matchmaking loads in its own assembly context, so the module finds it at run time and registers a
    `DispatchProxy` implementing its interface. If the matchmaking modules aren't loaded it logs and does nothing.
- **`?play`**: the queues as a window (our clients) or chat lines: each queue, how many are searching, whether you
  are, your rating there. Picking a queue runs `?next <queue>`, or `?cancelnext <queue>` if you're searching, and
  the window refreshes. `?next` itself is unchanged for Continuum.

Later: a fairer balancer than the snake order (try swaps until team totals are closest), parties from friends
(`?group` exists; invite from the friends window), a widening rating window while waiting, visible tiers after
placement games. The balancer lives in `TeamVersusStats`, so that is an upstream change.

## Fairer teams (2026-11-30)

- **`Dare.Arenas.TeamBalance`** (loaded right after `TeamVersusStats`, before `TeamVersusMatch`; `apply-local.sh`
  places it) wraps the matchmaker's stats behaviour: `BalanceTeamsAsync` is ours, everything else goes on to
  `TeamVersusStats` unchanged. `TeamBalancer` picks the split with the smallest gap between the teams' average
  ratings (every split is tried for two teams of up to 16 pilots; beyond that a greedy split improved by swaps), at
  random among equally fair ones. Each pilot is told "your team 1600, theirs 1550 (57% to win)". Premade groups are
  kept together by the matchmaker, as before.
- **Team rating changed:** pilots now win and lose as a team. The expected result uses the team averages, and each
  member moves by the team's change scaled by their own RD. Before, each pilot was rated against the other team on
  their own, so in a fair draw the strongest pilot lost points and the weakest gained.
