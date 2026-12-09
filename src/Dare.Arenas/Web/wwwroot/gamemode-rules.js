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

  /** Whether the map has the labels the game needs: { ok, lines } (sentences to show). */
  function labelCheck(game, labels) {
    const g = withDefaults(game);
    const list = Array.isArray(labels) ? labels : [];
    const bases = list.filter((l) => l.kind === "base"), spots = list.filter((l) => l.kind === "flagspot");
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
    const missing = [];
    for (let t = 0; t < ctfTeams(g); t++) {
      const need = [];
      if (!bases.some((l) => l.team === t)) need.push("a base");
      if (!spots.some((l) => l.team === t)) need.push("a flag spot");
      if (need.length) missing.push(`${need.join(" and ")} for ${TEAM_NAMES[t]}`);
    }
    if (missing.length) return { ok: false, lines: [`Capture the flag needs ${missing.join(", ")}.`] };
    return { ok: true, lines: [`Your map has ${plural(bases.length, "base", "bases")} and ${plural(spots.length, "flag spot", "flag spots")}.`] };
  }

  /** What the map must have for the game, as one sentence ("" when it needs nothing). */
  function needs(game) {
    switch (withDefaults(game).objective) {
      case "ctf": return "A base and a flag spot for each team.";
      case "holdbase": return "A base.";
      case "turf": return "Flag tiles on the map.";
      case "powerball": return "Goal tiles on the map.";
      case "escort": return "Escort route points and an Escort spawn for each team, then the Escort script (Script tab) and the Escort beacon (LVZ panel).";
      default: return "";
    }
  }

  return { needs, labelCheck, OBJECTIVES, GOAL_LAYOUTS, defaults, withDefaults, usesFlags, usesBall, attach, settings, summary };
});
