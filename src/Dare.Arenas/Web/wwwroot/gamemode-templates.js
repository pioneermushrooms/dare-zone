// Starting points for a new game mode: Classic CTF, Rabbit, Turf, Powerball and a 4v4 lives duel. Each is the
// wizard's own answers (GameModeRules game + GameModeShips ships) merged over the defaults, so every value stays
// editable. Spec: docs/superpowers/specs/2026-11-30-game-mode-phase6-templates-design.md. No DOM: node tests too.
"use strict";

(function (root, factory) {
  const node = typeof module === "object" && module.exports;
  const api = factory(node ? require("./gamemode-rules.js") : root.GameModeRules, node ? require("./gamemode-ships.js") : root.GameModeShips);
  if (node) module.exports = api;
  else root.GameModeTemplates = api;
})(typeof self !== "undefined" ? self : this, (Rules, Ships) => {
  const allRoles = (role) => Object.fromEntries(Ships.SHIPS.map((s) => [s, role]));

  const TEMPLATES = [
    { id: "ctf", name: "Classic CTF", blurb: "Two teams. Take the enemy flag to your base; first to 3 captures.",
      game: { objective: "ctf", teams: { count: 2, perTeam: 8, even: true }, scoring: { winScore: 3 }, time: { minutes: 20 },
        ctf: { returnSec: 30, needOwnFlag: true, captureReward: 1000 } },
      ships: { roles: { Spider: "flagrunner" } } },
    { id: "rabbit", name: "Rabbit", blurb: "One flag, everyone for themselves. Kill the rabbit, hold it for a minute.",
      game: { objective: "rabbit", teams: { count: 0 }, flags: { holdSec: 60, carrierOnRadar: true }, scoring: { kill: "bounty" }, time: { minutes: 15 } },
      ships: {} },
    { id: "turf", name: "Turf", blurb: "Two teams fight over the map's flags; points every minute for each one held.",
      game: { objective: "turf", teams: { count: 2, perTeam: 10 }, scoring: { turfPoints: 100, turfEverySec: 60 }, time: { minutes: 30 } },
      ships: {} },
    { id: "powerball", name: "Powerball", blurb: "Two teams, one ball, goals left and right; first to 5 goals.",
      game: { objective: "powerball", teams: { count: 2, perTeam: 8 }, ball: { count: 1, layout: "LeftRight" },
        scoring: { goalReward: 1000, winScore: 5 }, time: { minutes: 20 } },
      ships: {} },
    { id: "duel", name: "4v4 lives duel", blurb: "Four against four, 10 lives each, stock ships. Last team flying wins.",
      game: { objective: "lives", teams: { count: 2, perTeam: 4, even: true, private: false, lives: 10, shipChangeSec: 10 }, time: { minutes: 30 } },
      ships: { pace: "standard", roles: allRoles("standard") } },
  ];

  const isObj = (v) => v && typeof v === "object" && !Array.isArray(v);
  function merge(base, over) {
    const out = { ...base };
    for (const [k, v] of Object.entries(over || {})) out[k] = isObj(base[k]) && isObj(v) ? merge(base[k], v) : v;
    return out;
  }

  function build(t) {
    const game = merge(Rules.defaults(), t.game);
    return { id: t.id, name: t.name, blurb: t.blurb, needs: Rules.needs(game), game, ships: merge(Ships.defaults(), t.ships) };
  }

  /** The five starting points, fully merged (fresh objects each call). */
  const list = () => TEMPLATES.map(build);
  /** One starting point by id, or null. */
  const find = (id) => { const t = TEMPLATES.find((x) => x.id === id); return t ? build(t) : null; };

  return { list, find };
});
