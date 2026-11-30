// Settings specs like the arena's /api/me list, for the game-mode tests (copied from gamemode-rules.test.js).
"use strict";
const R = require("../../../src/Dare.Arenas/Web/wwwroot/gamemode-rules.js");
const G = require("../../../src/Dare.Arenas/Web/wwwroot/gamemode-ships.js");
const INT_KEYS = ["Team:DesiredTeams", "Team:MaxPerTeam", "Team:MaxFrequency", "Team:MaxTeamDifference", "LegalShip:ArenaMask",
  "Misc:ShipChangeInterval", "Kill:FixedKillReward", "Misc:TimedGame", "GameMode:RoundTime", "Flag:CarryFlags", "Flag:FlagCount",
  "Flag:WinDelay", "Flag:FlagReward", "Flag:FlagDropDelay", "Flag:FlaggerSpeedAdjustment", "Soccer:BallCount", "Soccer:Reward",
  "Soccer:WinBy", "GameMode:KingReward", "Periodic:RewardDelay", "Periodic:RewardPoints", "King:DeathCount", "King:MinPlayers", "King:RewardFactor",
  "GameMode:Lives", "GameMode:WinScore", "GameMode:RoundReward", "GameMode:CaptureReward", "GameMode:CtfReturnSec", "GameMode:HoldBaseSec", "GameMode:HoldBaseReward", "Flag:ResetDelay"];
const BOOL_KEYS = ["GameMode:FlatFlagReward", "Team:ForceEvenTeams", "Misc:TeamKillPoints", "Flag:SplitPoints", "Flag:DropOwned", "Flag:DropCenter",
  "Flag:FlaggerOnRadar", "Flag:PersistentTurfOwners", "Soccer:BallBounce", "Soccer:AllowGuns", "Soccer:AllowBombs", "King:AutoStart", "GameMode:CtfNeedOwnFlag", "Flag:AutoStart"];
function specs(extra = {}) {
  const s = {};
  for (const k of INT_KEYS) s[k] = { type: "int", min: k === "Kill:FixedKillReward" ? -1 : k === "Soccer:Reward" ? -1000000 : 0, max: k === "LegalShip:ArenaMask" ? 255 : k === "Flag:FlagCount" ? 256 : k === "Soccer:BallCount" ? 8 : 1000000 };
  for (const k of BOOL_KEYS) s[k] = { type: "bool" };
  s["Misc:TimerWarnings"] = { type: "text" };
  s["GameMode:Rule"] = { type: "text" };
  s["GameMode:HoldBaseSec"].min = 5;
  s["GameMode:CtfReturnSec"].max = 600;
  s["GameMode:Lives"].max = 999;
  s["GameMode:WinScore"].max = 1000;
  s["GameMode:Attach"] = { type: "flags" };
  s["Soccer:CapturePoints"] = { type: "int" }; // no min/max in the server's help
  s["Soccer:Mode"] = { type: "enum", choices: R.GOAL_LAYOUTS.map((g) => g.id) };
  s["Flag:FlagMode"] = { type: "enum", choices: ["CarryAll", "OwnAllDropped", "None"] }; // as the server sends it
  return { ...s, ...extra };
}
const BITS = { InitialGuns: 3, MaxGuns: 3, InitialBombs: 3, MaxBombs: 3, CloakStatus: 2, StealthStatus: 2, XRadarStatus: 2, AntiWarpStatus: 2 };
const BOOLS = new Set(["DoubleBarrel", "EmpBomb", "SeeMines"]);
function shipSpecs() {
  const s = {};
  for (const [sec, keys] of Object.entries(G.STANDARD))
    for (const k of Object.keys(keys)) {
      if (k in BITS) s[`${sec}:${k}`] = { type: "int", min: 0, max: BITS[k] };
      else if (BOOLS.has(k)) s[`${sec}:${k}`] = { type: "bool" };
      else s[`${sec}:${k}`] = { type: "int", min: 0, max: 65535 };
    }
  return s;
}
/** The keys whose value breaks its spec: [] when every value fits. */
function outOfSpec(out, sp) {
  const bad = [];
  for (const [k, v] of Object.entries(out)) {
    const s = sp[k];
    if (!s) continue;
    if (s.type === "int" && (!/^-?\d+$/.test(v) || (s.min != null && +v < s.min) || (s.max != null && +v > s.max))) bad.push(`${k}=${v}`);
    if (s.type === "bool" && v !== "0" && v !== "1") bad.push(`${k}=${v}`);
    if (s.type === "enum" && !s.choices.includes(v)) bad.push(`${k}=${v}`);
  }
  return bad;
}
module.exports = { specs, shipSpecs, outOfSpec };
