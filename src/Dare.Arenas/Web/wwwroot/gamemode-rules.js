// Game mode wizard maths for the game panels (Objective, Teams, Scoring, Time, Flags / ball), with no DOM:
// shared by the Game mode tab and node tests. GameModeRules.settings(game, specs) gives Section:Key strings.
// Spec: docs/superpowers/specs/2026-11-28-game-mode-phase2-wizard-design.md. Times are seconds/minutes here,
// ticks (1/100 s) in the settings.
"use strict";

(function (root, factory) {
  const ships = typeof module === "object" && module.exports ? require("./gamemode-ships.js") : root.GameModeShips;
  const api = factory(ships);
  if (typeof module === "object" && module.exports) module.exports = api;
  else root.GameModeRules = api;
})(typeof self !== "undefined" ? self : this, (Ships) => {
  const OBJECTIVES = [
    { id: "fight", name: "Just fight", blurb: "Points for kills. Teams or everyone for themselves." },
    { id: "carryall", name: "Carry all flags", blurb: "Grab every flag and hold them all to win." },
    { id: "ownall", name: "Own all flags", blurb: "Drop flags to claim them. Own every one to win." },
    { id: "rabbit", name: "Rabbit", blurb: "One flag. Kill the carrier to take it. Hold it to win." },
    { id: "turf", name: "Turf", blurb: "Flags fixed on the map. Points every minute for each one you hold." },
    { id: "powerball", name: "Powerball", blurb: "Get the ball into the other team's goal." },
    { id: "king", name: "King of the hill", blurb: "Everyone wears a crown. Last one crowned wins." },
    { id: "ctf", name: "Capture the flag", blurb: "Take their flag back to your base." },
    { id: "holdbase", name: "Hold the base", blurb: "Keep an area clear of enemies." },
    { id: "lives", name: "Lives duel", blurb: "e.g. 4v4, 10 lives each. Last team flying wins." },
    { id: "escort", name: "Escort", blurb: "Red pushes a beacon along a route; Blue holds it off until time runs out." },
  ];
  const GOAL_LAYOUTS = [
    { id: "LeftRight", name: "Left vs right" },
    { id: "TopBottom", name: "Top vs bottom" },
    { id: "All", name: "Any goal" },
    { id: "QuadrantsDefend1", name: "4 corners: defend 1" },
    { id: "QuadrantsDefend3", name: "4 corners: defend 3" },
    { id: "SidesDefend1", name: "4 sides: defend 1" },
    { id: "SidesDefend3", name: "4 sides: defend 3" },
  ];
  const FLAG_GAMES = new Set(["carryall", "ownall", "rabbit", "turf"]);
  const ATTACH_ORDER = ["Kills", "Flags", "Balls", "King", "Ships", "ShipChange"];
  // Flag:FlagMode is an enum setting: the server sends and checks it by name (None, CarryAll, OwnAllDropped).

  function defaults() {
    return {
      objective: "fight",
      // lives: 0 = off (the Lives duel card turns it on, 10 by default)
      teams: { count: 2, perTeam: 8, even: true, private: false, ships: 255, shipChangeSec: 0, lives: 0 },
      scoring: { kill: "bounty", fixedKill: 10, teamKills: false, winReward: 5000, split: false, turfPoints: 100, turfEverySec: 60, goalReward: 1000, kingReward: 1000,
        // "flat": pay the number as written; "players": scale like the server, (pilots)^2 * number / 1000
        winScale: "flat", goalScale: "flat", kingScale: "flat",
        // first to N points (captures, base holds or kills; 0 = off) and points to each pilot of a round's winners
        winScore: 0, roundReward: 0 },
      time: { minutes: 0, warnings: [60, 30, 10] },
      flags: { count: 6, holdSec: 180, dropCenter: false, dropAfterSec: 0, carrierOnRadar: true, carrierSpeed: 0 },
      ball: { count: 1, layout: "LeftRight", bounce: true, guns: true, bombs: false, winBy: 0 },
      king: { deaths: 0, minPlayers: 2 },
      ctf: { returnSec: 30, needOwnFlag: true, captureReward: 1000 },
      hold: { seconds: 30, reward: 500 },
    };
  }

  const isObj = (v) => v && typeof v === "object" && !Array.isArray(v);
  function merge(base, over) {
    const out = { ...base };
    if (!isObj(over)) return out;
    for (const [k, v] of Object.entries(over)) out[k] = isObj(base[k]) ? merge(base[k], v) : v;
    return out;
  }

  /** The game with every missing field from defaults(); an unknown or not-yet-available objective becomes "fight". */
  function withDefaults(game) {
    const g = merge(defaults(), game);
    const o = OBJECTIVES.find((x) => x.id === g.objective);
    if (!o || o.soon) g.objective = "fight";
    if (!Array.isArray(g.time.warnings)) g.time.warnings = defaults().time.warnings;
    return g;
  }

  const usesFlags = (g) => FLAG_GAMES.has(withDefaults(g).objective);
  const usesBall = (g) => withDefaults(g).objective === "powerball";

  /** GameMode:Attach names for the game, in the server's allow-list order. */
  function attach(game) {
    const g = withDefaults(game);
    const set = new Set(["Kills"]);
    if (["carryall", "ownall", "rabbit"].includes(g.objective)) set.add("Flags");
    if (g.objective === "powerball") set.add("Balls");
    if (g.objective === "king") set.add("King");
    if ((+g.teams.ships & 255) !== 255) set.add("Ships");
    if (+g.teams.shipChangeSec > 0) set.add("ShipChange");
    return ATTACH_ORDER.filter((n) => set.has(n));
  }

  /** Capture the flag: one flag per team, two to four. */
  const ctfTeams = (g) => Math.min(4, Math.max(2, Math.round(+g.teams.count || 0)));
  /** Lives per pilot (0 = off); the Lives duel card means at least one. */
  const livesOf = (g) => {
    const n = Math.max(0, Math.round(+g.teams.lives || 0));
    return g.objective === "lives" ? n || 10 : n;
  };
  const ticks = (sec) => Math.round(Math.max(0, +sec || 0) * 100);
  const b = (v) => (v ? 1 : 0);

  function raw(game) {
    const g = withDefaults(game);
    const t = g.teams, s = g.scoring, f = g.flags, ball = g.ball, k = g.king;
    const count = Math.max(0, Math.round(+t.count || 0));
    const v = {
      "Team:DesiredTeams": count || 1,
      "Team:MaxPerTeam": count ? +t.perTeam : 1,
      "Team:ForceEvenTeams": b(t.even && count > 0),
      // Free-for-all needs a public freq per pilot: up to PrivFreqStart (100) keeps private freqs off.
      "Team:MaxFrequency": t.private ? 10000 : count ? count : 100,
      "LegalShip:ArenaMask": +t.ships & 255,
      "Misc:ShipChangeInterval": ticks(t.shipChangeSec),
      "Kill:FixedKillReward": s.kill === "fixed" ? +s.fixedKill : -1,
      "Misc:TeamKillPoints": b(s.teamKills),
      // The plugin's round clock (ArenaOwnership.FlagHold.cs), not Misc:TimedGame: a flag win can start the next
      // round, and at zero the team with the most flags wins. TimedGame 0 so the server's clock stays out of it.
      "Misc:TimedGame": 0,
      "GameMode:RoundTime": Math.round(Math.max(0, +g.time.minutes || 0) * 6000),
      "Misc:TimerWarnings": g.time.warnings.map((w) => Math.round(+w)).filter((w) => w > 0).join(","),
      "GameMode:Attach": attach(g).join(", ") || "None",
      // the zone's rules (ArenaOwnership.Rules.cs)
      "GameMode:Rule": g.objective === "ctf" ? "Ctf" : g.objective === "holdbase" ? "HoldBase" : "None",
      "GameMode:Lives": livesOf(g),
      "GameMode:WinScore": Math.max(0, Math.round(+s.winScore || 0)),
      "GameMode:RoundReward": Math.max(0, Math.round(+s.roundReward || 0)),
    };
    const noBall = { "Soccer:BallCount": 0 };
    // CarryFlags 1 too: CarryFlags 0 is the static (turf) flag game, which runs whenever the map has flag tiles.
    const noFlags = { "Flag:CarryFlags": 1, "Flag:FlagCount": 0, "Flag:FlagMode": "None" };
    const noPeriodic = { "Periodic:RewardDelay": 0 };
    switch (g.objective) {
      case "carryall": case "ownall": case "rabbit":
        Object.assign(v, noBall, noPeriodic, {
          "Flag:CarryFlags": 1,
          "Flag:FlagMode": g.objective === "ownall" ? "OwnAllDropped" : "CarryAll",
          "Flag:FlagCount": g.objective === "rabbit" ? 1 : +f.count,
          "Flag:WinDelay": ticks(f.holdSec),
          "Flag:FlagReward": +s.winReward,
          "GameMode:FlatFlagReward": b(s.winScale !== "players"), // the plugin's flag rule pays it (ArenaOwnership.FlagHold.cs)
          "Flag:SplitPoints": b(s.split),
          "Flag:DropOwned": 1,
          "Flag:DropCenter": b(f.dropCenter),
          "Flag:FlagDropDelay": ticks(f.dropAfterSec),
          "Flag:FlaggerOnRadar": b(f.carrierOnRadar),
          "Flag:FlaggerSpeedAdjustment": +f.carrierSpeed,
        });
        break;
      case "ctf":
        Object.assign(v, noBall, noPeriodic, {
          "Flag:CarryFlags": 1, "Flag:FlagCount": ctfTeams(g), "Flag:FlagMode": "None",
          "Flag:FlagDropDelay": 0, // carriers keep the flag until they capture, die or leave
          "Flag:AutoStart": 1, "Flag:ResetDelay": 0, // a capture restarts the flag game: flags come straight back
          "Flag:FlaggerOnRadar": b(f.carrierOnRadar), "Flag:FlaggerSpeedAdjustment": +f.carrierSpeed,
          "GameMode:CtfReturnSec": Math.round(+g.ctf.returnSec || 0), "GameMode:CtfNeedOwnFlag": b(g.ctf.needOwnFlag),
          "GameMode:CaptureReward": Math.round(+g.ctf.captureReward || 0),
        });
        break;
      case "holdbase":
        Object.assign(v, noFlags, noBall, noPeriodic, {
          "GameMode:HoldBaseSec": Math.round(+g.hold.seconds || 0), "GameMode:HoldBaseReward": Math.round(+g.hold.reward || 0),
        });
        break;
      case "turf":
        Object.assign(v, noBall, {
          "Flag:CarryFlags": 0, "Flag:FlagMode": "None",
          "Periodic:RewardDelay": ticks(s.turfEverySec), "Periodic:RewardPoints": +s.turfPoints,
          "Flag:PersistentTurfOwners": 1,
        });
        break;
      case "powerball":
        Object.assign(v, noFlags, noPeriodic, {
          "Soccer:BallCount": +ball.count, "Soccer:Mode": ball.layout, "Soccer:Reward": s.goalScale === "players" ? +s.goalReward : -Math.abs(+s.goalReward), // negative: as written
          // absolute scoring (1 point a goal): the default 1 is "steal" points, which ends the soccer game on the
          // first goal of a two-goal map. First to N goals (GameMode:WinScore) ends at N; otherwise practically never.
          "Soccer:CapturePoints": -(Math.round(+s.winScore || 0) || 1000),
          "Soccer:WinBy": +ball.winBy, "Soccer:BallBounce": b(ball.bounce), "Soccer:AllowGuns": b(ball.guns),
          "Soccer:AllowBombs": b(ball.bombs),
        });
        break;
      case "king":
        Object.assign(v, noFlags, noBall, noPeriodic, {
          "King:DeathCount": +k.deaths, "King:MinPlayers": +k.minPlayers, // as written: Koth pays nothing and the plugin pays GameMode:KingReward (ArenaOwnership.KingReward.cs)
          "King:RewardFactor": s.kingScale === "players" ? +s.kingReward : 0,
          "GameMode:KingReward": s.kingScale === "players" ? 0 : +s.kingReward, "King:AutoStart": 1,
        });
        break;
      default:
        Object.assign(v, noFlags, noBall, noPeriodic);
    }
    return v;
  }

  /** The game's settings: only keys with a spec; ints and bools clamped, enums only from their choices, text and flags as built. */
  function settings(game, specs) {
    const out = {};
    for (const [name, val] of Object.entries(raw(game))) {
      const spec = specs && specs[name];
      if (!spec) continue;
      if (spec.type === "enum" || (spec.choices && spec.choices.length)) {
        const c = (spec.choices || []).find((x) => String(x).toLowerCase() === String(val).toLowerCase());
        if (c != null) out[name] = String(c);
      } else if (spec.type === "text" || spec.type === "flags") {
        out[name] = String(val);
      } else {
        out[name] = String(Ships.clamp(val, spec));
      }
    }
    return out;
  }

  // ---- summary --------------------------------------------------------------------------------
  const WORDS = ["no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];
  const word = (n) => (n >= 0 && n <= 10 ? WORDS[n] : String(n));
  const num = (n) => Number(n).toLocaleString("en-US");
  function dur(sec) {
    sec = Math.round(+sec || 0);
    if (sec % 60 === 0 && sec >= 60) return `${sec / 60} minute${sec === 60 ? "" : "s"}`;
    return `${sec} second${sec === 1 ? "" : "s"}`;
  }
  const cap = (s) => s.charAt(0).toUpperCase() + s.slice(1);
  const PACE = { slow: "Slow and deliberate", steady: "Steady", standard: "Standard", fast: "Fast", mayhem: "Crazy mayhem" };

  /** A few plain sentences describing the game mode. */
  function summary(game, ships) {
    const g = withDefaults(game);
    const t = g.teams, s = g.scoring, f = g.flags;
    const parts = [];
    const count = Math.round(+t.count || 0);
    let teams = count ? `${cap(word(count))} teams of up to ${t.perTeam}` : "Everyone for themselves";
    if (count && t.even) teams += ", kept even";
    const banned = Ships.SHIPS.filter((_, i) => !((+t.ships >> i) & 1));
    if (banned.length) teams += `, no ${banned.join(" or ")}`;
    parts.push(teams + ".");
    const pays = (n, scale) => scale === "players" ? `points that grow with more pilots (${num(n)} × pilots² ÷ 1,000)` : `${num(n)} points`;
    const win = pays(s.winReward, s.winScale);
    switch (g.objective) {
      case "carryall": parts.push(`Carry all ${f.count} flags for ${dur(f.holdSec)} to win ${win}.`); break;
      case "ownall": parts.push(`Own all ${f.count} dropped flags for ${dur(f.holdSec)} to win ${win}.`); break;
      case "rabbit": parts.push(`One flag: kill the carrier to take it; hold it for ${dur(f.holdSec)} to win ${win}.`); break;
      case "turf": parts.push(`Turf: ${num(s.turfPoints)} points for each flag held, every ${dur(s.turfEverySec)}.`); break;
      case "powerball": parts.push(`Powerball with ${word(+g.ball.count)} ball${+g.ball.count === 1 ? "" : "s"}: ${pays(s.goalReward, s.goalScale)} a goal.`); break;
      case "king": parts.push(`King of the hill: the last crowned pilot wins ${pays(s.kingReward, s.kingScale)}.`); break;
      case "ctf": parts.push(`Capture the flag: take the enemy flag to your base. A capture pays ${num(g.ctf.captureReward)} points to each pilot on the team${g.ctf.needOwnFlag ? ", and only counts while your own flag is home" : ""}.`); break;
      case "holdbase": parts.push(`Hold the base: a team alone in a base for ${dur(g.hold.seconds)} scores and gets ${num(g.hold.reward)} points each.`); break;
      case "lives": parts.push("Lives duel."); break;
      case "escort": parts.push("Escort: Red pushes the beacon along the map's route while Blue holds it off; checkpoints move the spawns up (the Escort script runs it)."); break;
      default: parts.push("Just fight.");
    }
    const lives = livesOf(g);
    if (lives) parts.push(`${lives} ${lives === 1 ? "life" : "lives"} each; out of lives, you watch until the next round, and the last team flying wins.`);
    const winScore = Math.round(+s.winScore || 0);
    if (winScore) parts.push(`First to ${winScore} ${g.objective === "ctf" ? "captures" : g.objective === "holdbase" ? "base holds" : g.objective === "powerball" ? "goals" : "kills"} wins the round.`);
    parts.push(s.kill === "fixed" ? `Kills score ${num(s.fixedKill)} points.` : "Kills score the killed pilot's bounty.");
    const min = Math.round(+g.time.minutes || 0);
    const flagWin = ["carryall", "ownall", "rabbit"].includes(g.objective);
    if (!min) parts.push("No time limit.");
    else if (flagWin) parts.push(`${min}-minute rounds; a flag win starts the next one, and when time runs out the team with the most flags wins (a tie is a draw).`);
    else parts.push(`${min}-minute rounds.`);
    if (ships) parts.push(`${PACE[ships.pace] || "Standard"} pace, ${ships.items || "standard"} items.`);
    return parts.join(" ");
  }

  // ---- the map's Game labels (map editor) -------------------------------------------------------
  const TEAM_NAMES = ["Red", "Blue", "Green", "Yellow"];
  const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;

  // ---- capture the flag on a map: its Game labels, or a classic map's own flags and team regions ----
  // Kept in step with Dare.Arenas.Core.CtfLayout (the server's check): tests/ctf-layout-vectors.json runs
  // through both.
  const N = 1024;
  const TEAM_WORDS = ["red", "blue", "green", "yellow"];
  const NUMBERED = /(?:^|[^a-z])(?:team|freq|base|side)[\s_-]*([0-9])(?![0-9])/;
  const LETTERED = /(?:^|[^a-z])(?:team|base|side)[\s_-]*([a-d])(?![a-z0-9])/;
  const BARE = /^(?:red|blue|green|yellow|(?:team|freq|base|side)[\s_-]*[0-9a-d])$/;

  /** The team a region's name names (Red, Team0, Freq 1, Base A…), or -1. `oneBased`: numbers count from 1. */
  function teamOfName(name, oneBased) {
    const s = String(name || "").trim().toLowerCase();
    const color = TEAM_WORDS.findIndex((w) => new RegExp(`(?:^|[^a-z])${w}(?:[^a-z]|$)`).test(s));
    if (color >= 0) return color;
    let m = NUMBERED.exec(s);
    if (m) return +m[1] - (oneBased ? 1 : 0);
    m = LETTERED.exec(s);
    return m ? "abcd".indexOf(m[1]) : -1;
  }

  /** Whether a region with this name (and the eLVL base flag) is clearly a team's base, not a spawn or a zone. */
  function baseLike(name, isBase) {
    const s = String(name || "").trim().toLowerCase();
    if (isBase || BARE.test(s)) return true;
    return /base|flag|home|goal|cap/.test(s) && !/spawn|start|safe|warp/.test(s);
  }

  const centre = (b) => [b.x + (b.w - 1) / 2, b.y + (b.h - 1) / 2];
  const inBox = (b, x, y) => x >= b.x && x < b.x + b.w && y >= b.y && y < b.y + b.h;

  /** Where capture the flag's bases and flag spots are on a map, for `teams` teams. `labels`: GameLabels.fromRegions
      (our labels by kind, other regions as "foreign" with their region and bounding box); `flagTiles`: [x, y] of
      the map's flag tiles (170). A team's base is its Base label, else a region whose name clearly names it; its
      flag spot is its Flag spot label, else a flag spot label with no team or (when there are none) a flag tile,
      given to the base it lies in or the nearest one (with no bases, two teams split the flags by side).
      Returns { teams: [{ team, base: { name, from: "label"|"region", x, y, w, h } | null,
      spot: { x, y, from: "label"|"tile", label? } | null }], flags, regions }. */
  function ctfLayout(teams, labels, flagTiles) {
    const list = Array.isArray(labels) ? labels : [];
    const flags = (Array.isArray(flagTiles) ? flagTiles : []).map(([x, y]) => [x, y]);
    const box = (l) => ({ x: +l.x || 0, y: +l.y || 0, w: Math.max(1, +l.w || 1), h: Math.max(1, +l.h || 1) });
    const foreign = list.filter((l) => l.kind === "foreign");
    const numbers = foreign.map((l) => NUMBERED.exec(String(l.name || "").toLowerCase())).filter(Boolean).map((m) => +m[1]);
    const oneBased = numbers.length > 0 && !numbers.includes(0);
    const out = [];
    for (let t = 0; t < teams; t++) {
      const lab = list.find((l) => l.kind === "base" && l.team === t);
      let base = lab ? { name: lab.name, from: "label", ...box(lab) } : null;
      if (!base) {
        const regs = foreign.filter((l) => teamOfName(l.name, oneBased) === t && baseLike(l.name, l.region && l.region.base));
        regs.sort((a, b) => Number(!!(b.region && b.region.base)) - Number(!!(a.region && a.region.base)));
        if (regs.length) base = { name: regs[0].name, from: "region", ...box(regs[0]), tiles: regs[0].region && regs[0].region.tiles };
      }
      const spot = list.find((l) => l.kind === "flagspot" && l.team === t);
      out.push({ team: t, base, spot: spot ? { x: spot.x, y: spot.y, from: "label", label: spot.name } : null });
    }
    // The flags no label gives a team: flag spot labels with no team, else the map's flag tiles.
    const loose = list.filter((l) => l.kind === "flagspot" && !(l.team >= 0 && l.team < teams));
    const cands = loose.length ? loose.map((l) => ({ x: l.x, y: l.y, from: "label", label: l.name })) : flags.map(([x, y]) => ({ x, y, from: "tile" }));
    const withBase = out.filter((o) => o.base);
    const owner = (c) => {
      const inside = withBase.find((o) => (o.base.tiles ? o.base.tiles.has(c.y * N + c.x) : inBox(o.base, c.x, c.y)));
      if (inside) return inside.team;
      let best = -1, bd = Infinity;
      for (const o of withBase) {
        const [cx, cy] = centre(o.base), d = (c.x - cx) ** 2 + (c.y - cy) ** 2;
        if (d < bd) { bd = d; best = o.team; }
      }
      return best;
    };
    if (withBase.length) for (const c of cands) c.team = owner(c);
    else if (teams === 2 && cands.length >= 2) {
      // No bases: the flags split along the way they spread, the first side Red's.
      const xs = cands.map((c) => c.x), ys = cands.map((c) => c.y);
      const k = Math.max(...xs) - Math.min(...xs) >= Math.max(...ys) - Math.min(...ys) ? "x" : "y";
      const sorted = [...cands].sort((a, b) => a[k] - b[k] || a.x - b.x || a.y - b.y);
      sorted.forEach((c, i) => { c.team = i < sorted.length / 2 ? 0 : 1; });
    }
    for (const o of out) {
      if (o.spot) continue;
      const mine = cands.filter((c) => c.team === o.team);
      if (!mine.length) continue;
      if (o.base) {
        const [cx, cy] = centre(o.base);
        mine.sort((a, b) => (a.x - cx) ** 2 + (a.y - cy) ** 2 - ((b.x - cx) ** 2 + (b.y - cy) ** 2));
      }
      const c = mine[0];
      o.spot = { x: c.x, y: c.y, from: c.from, ...(c.label ? { label: c.label } : {}) };
    }
    for (const o of out) if (o.base) delete o.base.tiles;
    return { teams: out, flags: flags.length, regions: foreign.length };
  }

  /** Whether the map has what the game needs: { ok, lines } (sentences to show). `flagTiles`: the map's flag
      tiles, [x, y] each (capture the flag can use them, with its team regions, in place of labels). */
  function labelCheck(game, labels, flagTiles = []) {
    const g = withDefaults(game);
    const list = Array.isArray(labels) ? labels : [];
    const bases = list.filter((l) => l.kind === "base");
    if (g.objective === "holdbase")
      return bases.length ? { ok: true, lines: [`Your map has ${plural(bases.length, "base", "bases")}.`] } : { ok: false, lines: ["Hold the base needs a base."] };
    if (g.objective === "escort") {
      const route = list.filter((l) => l.kind === "route").length;
      const need = [];
      if (route < 2) need.push("at least 2 Escort route points");
      for (const t of [0, 1]) if (!list.some((l) => l.kind === "stage" && l.team === t && (l.index ?? 0) === 0)) need.push(`a stage 0 Escort spawn for ${TEAM_NAMES[t]}`);
      return need.length ? { ok: false, lines: [`Escort needs ${need.join(" and ")}.`] } : { ok: true, lines: [`Your map has ${plural(route, "route point", "route points")}.`] };
    }
    if (g.objective !== "ctf") return { ok: true, lines: [] };
    const lay = ctfLayout(ctfTeams(g), list, flagTiles);
    return ctfWords(lay);
  }

  /** capture the flag's check in words, from ctfLayout: { ok, lines }. */
  function ctfWords(lay) {
    const missing = [];
    for (const o of lay.teams) {
      const need = [];
      if (!o.base) need.push("a base");
      if (!o.spot) need.push("a flag spot");
      if (need.length) missing.push(`${need.join(" and ")} for ${TEAM_NAMES[o.team]}`);
    }
    const nb = lay.teams.filter((o) => o.base).length, ns = lay.teams.filter((o) => o.spot).length;
    const classic = lay.teams.some((o) => (o.base && o.base.from === "region") || (o.spot && o.spot.from === "tile"));
    if (!missing.length) {
      if (!classic) return { ok: true, lines: [`Your map has ${plural(nb, "base", "bases")} and ${plural(ns, "flag spot", "flag spots")}.`] };
      const each = lay.teams.map((o) => `${TEAM_NAMES[o.team]}'s base is ${o.base.name}, its flag at ${o.spot.x}, ${o.spot.y}`);
      return { ok: true, lines: [`Using the map's own flags and bases: ${each.join("; ")}.`] };
    }
    // What was found, then what is missing.
    const flagWords = lay.flags ? plural(lay.flags, "flag", "flags") : "no flags";
    const named = lay.teams.filter((o) => o.base).map((o) => `a base for ${TEAM_NAMES[o.team]}`);
    const found = !named.length
      ? `Your map has ${flagWords} ${lay.flags ? "but" : "and"} no labelled bases.`
      : `Your map has ${flagWords} and ${named.join(" and ")}.`;
    return { ok: false, lines: [found, `Capture the flag needs ${missing.join(", ")}.`] };
  }

  /** What the map must have for the game, as one sentence ("" when it needs nothing). */
  function needs(game) {
    switch (withDefaults(game).objective) {
      case "ctf": return "A base and a flag spot for each team.";
      case "holdbase": return "A base.";
      case "turf": return "Flag tiles on the map.";
      case "powerball": return "Goal tiles on the map.";
      case "escort": return "Escort route points and an Escort spawn for each team (map editor, Labels).";
      default: return "";
    }
  }

  return { needs, labelCheck, ctfLayout, ctfWords, teamOfName, OBJECTIVES, GOAL_LAYOUTS, defaults, withDefaults, usesFlags, usesBall, attach, settings, summary };
});
