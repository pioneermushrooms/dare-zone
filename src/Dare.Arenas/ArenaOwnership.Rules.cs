using System.Text;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;
using SS.Core;
using SS.Core.ComponentAdvisors;
using SS.Core.ComponentCallbacks;
using SS.Core.ComponentInterfaces;
using SS.Core.Map;
using SS.Packets.Game;

namespace Dare.Arenas;

// Game mode rules (Phase 4): capture the flag, hold the base, lives and first to N points, as GameMode:* settings the
// wizard writes. Bases and flag spots come from the map's Game labels (eLVL regions, MapLabels). Our clients see a
// score line, their lives and base holds on the Dare HUD; every announcement also goes out as an arena message, so
// Continuum players can play too. Arenas that set none of GameMode:Rule, Lives, WinScore are left alone.
// Spec: docs/superpowers/specs/2026-11-29-game-mode-phase4-rules-design.md. Mainloop only, except CtfFlagBehavior
// (the flag game calls it from its own threads), which locks the state.
public sealed partial class ArenaOwnership
{
    private const byte ScoreTextId = 3, LivesTextId = 4, FirstHoldId = 5, MaxHolds = 4;

    private sealed class RulesState(RulesConfig config, int teams)
    {
        public readonly object Lock = new();
        public RulesConfig Config { get; set; } = config;
        public int Teams { get; } = teams;
        public IReadOnlyList<MapLabel> Labels = [];
        public bool LabelsLoaded;
        public CtfPlan? CtfPlan; // capture the flag's bases and flag spots on the map (labels, or a classic map's own)
        public readonly RoundScore Score = new(config.WinScore);
        public readonly LivesLedger? Lives = config.Lives > 0 ? new LivesLedger(config.Lives) : null;
        public readonly CtfFlags? Ctf = config.Rule == GameRule.Ctf ? new CtfFlags(teams, TimeSpan.FromSeconds(config.CtfReturnSec), config.CtfNeedOwnFlag) : null;
        public readonly BaseHold? Hold = config.Rule == GameRule.HoldBase ? new BaseHold(TimeSpan.FromSeconds(config.HoldBaseSec)) : null;
        public bool CtfActive; // our CTF flags are in play (CtfFlagBehavior in Active mode)
        public readonly Dictionary<short, TileCoordinates> FlagSpots = new();
        public DateTime LastSaid;
        public bool Warned, Ending;
        public bool ScriptOnly; // made only so a running script has a ledger (no rule, no WinScore): goes when the script does
        public readonly List<string> HoldBases = new(); // the base each hold id (FirstHoldId + i) shows
    }

    private readonly Dictionary<Arena, RulesState> _rules = new();
    private readonly HashSet<Arena> _rulesRefiring = new();
    private IMapData? _rulesMap;

    private void StartRules(IComponentBroker broker)
    {
        _rulesMap = broker.GetInterface<IMapData>();
        _rulesPrng = broker.GetInterface<IPrng>();
        KillCallback.Register(broker, Callback_RulesKill);
        BallGoalCallback.Register(broker, Callback_RulesGoal);
        ShipFreqChangeCallback.Register(broker, Callback_RulesShipFreq);
        PlayerActionCallback.Register(broker, Callback_RulesPlayerAction);
        MapRegionCallback.Register(broker, Callback_RulesRegion);
        _mainloopTimer.SetTimer(TickRules, 1000, 1000, null);
    }

    private void StopRules(IComponentBroker broker)
    {
        _mainloopTimer.ClearTimer(TickRules, null);
        KillCallback.Unregister(broker, Callback_RulesKill);
        BallGoalCallback.Unregister(broker, Callback_RulesGoal);
        ShipFreqChangeCallback.Unregister(broker, Callback_RulesShipFreq);
        PlayerActionCallback.Unregister(broker, Callback_RulesPlayerAction);
        MapRegionCallback.Unregister(broker, Callback_RulesRegion);
        foreach (var arena in _rules.Keys.ToList()) ForgetRules(arena);
        foreach (var arena in _ctfTokens.Keys.ToList()) ForgetCtfBehavior(arena);
        if (_rulesMap is not null) broker.ReleaseInterface(ref _rulesMap);
        if (_rulesPrng is not null) broker.ReleaseInterface(ref _rulesPrng);
    }

    // ---- settings ---------------------------------------------------------------------------------------

    [ConfigHelp("GameMode", "Rule", ConfigScope.Arena, Default = "None",
        Description = "The game the zone runs: None, Ctf (carry the enemy flag to your base; needs a base and a flag spot per team in the map's Game labels) or HoldBase (a team alone in a base for GameMode:HoldBaseSec scores).")]
    [ConfigHelp<int>("GameMode", "Lives", ConfigScope.Arena, Default = 0, Min = 0, Max = 999,
        Description = "Lives per pilot per round (0 = off). Out of lives: spectator until the next round; the last team flying wins.")]
    [ConfigHelp<int>("GameMode", "WinScore", ConfigScope.Arena, Default = 0, Min = 0, Max = 1000,
        Description = "First team to this many points wins the round (0 = off): captures, base holds, goals in a ball game, or kills in other games.")]
    [ConfigHelp<int>("GameMode", "RoundReward", ConfigScope.Arena, Default = 0, Min = 0, Max = 1000000,
        Description = "Points to each pilot on the team that wins a round (first to N, last team flying, or ahead when time runs out).")]
    [ConfigHelp<int>("GameMode", "CaptureReward", ConfigScope.Arena, Default = 1000, Min = 0, Max = 1000000,
        Description = "Capture the flag: points to each pilot on the capturing team.")]
    [ConfigHelp<bool>("GameMode", "CtfNeedOwnFlag", ConfigScope.Arena, Default = true,
        Description = "Capture the flag: a capture only counts while your own flag is home.")]
    [ConfigHelp<int>("GameMode", "CtfReturnSec", ConfigScope.Arena, Default = 30, Min = 0, Max = 600,
        Description = "Capture the flag: seconds before a dropped flag goes home by itself (0 = only when a teammate touches it).")]
    [ConfigHelp<int>("GameMode", "HoldBaseSec", ConfigScope.Arena, Default = 30, Min = 5, Max = 3600,
        Description = "Hold the base: seconds a team must be alone in a base to score.")]
    [ConfigHelp<int>("GameMode", "HoldBaseReward", ConfigScope.Arena, Default = 500, Min = 0, Max = 1000000,
        Description = "Hold the base: points to each pilot on the team that holds a base.")]
    private void ApplyRules(Arena arena, ConfigHandle cfg)
    {
        int Int(string key, int dflt, int min, int max) => Math.Clamp(_configManager.GetInt(cfg, "GameMode", key, dflt), min, max);
        var config = new RulesConfig(
            RulesConfig.ParseRule(_configManager.GetStr(cfg, "GameMode", "Rule")),
            Int("Lives", 0, 0, 999), Int("WinScore", 0, 0, 1000), Int("RoundReward", 0, 0, 1000000),
            Int("CaptureReward", 1000, 0, 1000000), Int("CtfNeedOwnFlag", 1, 0, 1) != 0, Int("CtfReturnSec", 30, 0, 600),
            Int("HoldBaseSec", 30, 5, 3600), Int("HoldBaseReward", 500, 0, 1000000));
        // A ball game with no rule of its own (Powerball): the round score counts goals, not kills.
        if (config.Rule == GameRule.None && _configManager.GetInt(cfg, "Soccer", "BallCount", 0) > 0) config = config with { Goals = true };
        var teams = config.Rule == GameRule.Ctf ? Math.Clamp(FlagCountMax(_configManager.GetStr(cfg, "Flag", "FlagCount")), 0, 4) : 0;

        // Only rewards changed (or nothing): the round goes on with the new numbers.
        var scripted = HasScript(arena); // a running script keeps a ledger for score() and team_score()
        if (_rules.TryGetValue(arena, out var old) && old.Teams == teams && old.ScriptOnly == !config.Any
            && (config.Any || scripted) && old.Config with { RoundReward = config.RoundReward, CaptureReward = config.CaptureReward, HoldBaseReward = config.HoldBaseReward } == config)
        {
            old.Config = config;
            LoadRuleLabels(arena, old);
            return;
        }
        var hadCtf = ForgetRules(arena, restartFlags: false);
        if (!config.Any && !scripted) { if (hadCtf) RestartFlagGame(arena); return; }
        var state = new RulesState(config, teams) { ScriptOnly = !config.Any };
        _rules[arena] = state;
        if (hadCtf) RestartFlagGame(arena); // our behaviour now waits for the map labels (no flags) or hands over
        for (short t = 0; t < teams; t++) state.Score.Add(t, 0);
        Log(LogLevel.Info, $"{{{arena.Name}}} GameMode: rules on ({config.Rule}, lives {config.Lives}, first to {config.WinScore}).");
        if (state.Lives is not null) JoinAll(arena, state);
        ShowScore(arena, state);
        LoadRuleLabels(arena, state);
    }

    /// <summary>Flag:FlagCount as a number, or the top of a range ("2-4", which the flag game also takes); 2 when unset.</summary>
    private static int FlagCountMax(string? v)
    {
        var t = v?.Trim() ?? "";
        var dash = t.IndexOf('-', 1 < t.Length ? 1 : 0);
        if (dash > 0) t = t[(dash + 1)..];
        return int.TryParse(t, out var n) ? n : 2;
    }

    /// <summary>Reads the map's Game labels off the mainloop, then sets up what needs them (CTF flags).</summary>
    private void LoadRuleLabels(Arena arena, RulesState state)
    {
        if (state.Config.Rule == GameRule.None || _rulesMap is not { } map) return;
        _ = Task.Run(async () =>
        {
            MapContents contents = new([], [], []);
            try
            {
                if (await map.GetMapFilenameAsync(arena, null) is { } path && File.Exists(path))
                    contents = MapLabels.ReadMap(await File.ReadAllBytesAsync(path));
            }
            catch (Exception ex) { Log(LogLevel.Warn, $"{{{arena.Name}}} GameMode: can't read the map's labels: {ex.Message}"); }
            _mainloop.QueueMainWorkItem(s =>
            {
                if (!_rules.TryGetValue(s.arena, out var st) || st != s.state) return; // settings changed meanwhile
                lock (st.Lock)
                {
                    var labels = s.contents.Labels;
                    st.FlagSpots.Clear();
                    st.CtfPlan = null;
                    if (st.Config.Rule == GameRule.Ctf && st.Teams >= 2)
                    {
                        // Capture the flag: the labels, or a classic map's own flags and team regions (CtfLayout). A region
                        // used as a base becomes a base label here, so captures find it by name like a labelled one.
                        var plan = st.CtfPlan = CtfLayout.Resolve(st.Teams, s.contents);
                        (labels, var spots) = CtfLayout.Apply(plan, labels);
                        foreach (var (team, (x, y)) in spots) st.FlagSpots.TryAdd(team, new TileCoordinates((short)x, (short)y));
                    }
                    else
                        foreach (var l in labels)
                            if (l.Kind == "flagspot" && l.Team is { } t && l.X >= 0 && l.Y >= 0) st.FlagSpots.TryAdd(t, new TileCoordinates((short)l.X, (short)l.Y));
                    st.Labels = labels;
                    st.LabelsLoaded = true;
                }
                Log(LogLevel.Info, $"{{{s.arena.Name}}} GameMode: map labels: {st.Labels.Count(l => l.Kind == "base")} base(s), {st.FlagSpots.Count} flag spot(s)"
                    + (st.CtfPlan is { } p && p.Teams.Any(o => o.Base?.From == "region" || o.Spot?.From == "tile") ? " (from the map's own flags and regions)." : "."));
                UpdateCtfBehavior(s.arena, st);
                WarnMissingLabels(s.arena, st);
            }, (arena, state, contents));
        });
    }

    /// <summary>What the rule needs from the map that it doesn't have ("a flag spot for Blue"), or null.</summary>
    private static string? MissingLabels(RulesState s)
    {
        if (!s.LabelsLoaded) return null;
        if (s.Config.Rule == GameRule.HoldBase && !s.Labels.Any(l => l.Kind == "base")) return "Hold the base needs a base";
        if (s.Config.Rule != GameRule.Ctf) return null;
        if (s.Teams < 2) return "Capture the flag needs two or more teams (Flag:FlagCount)";
        return s.CtfPlan is { } plan ? CtfLayout.Missing(plan)?.TrimEnd('.') : "Capture the flag needs a base and a flag spot for each team";
    }

    private void WarnMissingLabels(Arena arena, RulesState s)
    {
        if (s.Warned || MissingLabels(s) is not { } what) return;
        s.Warned = true;
        _chat.SendArenaMessage(arena, $"{what} (map editor, Game labels).");
        Log(LogLevel.Warn, $"{{{arena.Name}}} GameMode: {what}.");
    }

    /// <summary>Drops the arena's rules; true when our CTF flags were in play (restarted here unless the caller will).</summary>
    private bool ForgetRules(Arena arena, bool destroying = false, bool restartFlags = true)
    {
        if (destroying) ForgetCtfBehavior(arena);
        if (!_rules.Remove(arena, out var s)) return false;
        if (destroying) return false;
        if (s.CtfActive && restartFlags) RestartFlagGame(arena); // our flags leave with the rule; the behaviour hands over
        ClearText(arena, ScoreTextId);
        for (byte i = 0; i < MaxHolds; i++) ClearBuiltIn(arena, (byte)(FirstHoldId + i));
        foreach (var p in PlayersIn(arena, ships: false)) ClearTextTo(p, LivesTextId);
        Log(LogLevel.Info, $"{{{arena.Name}}} GameMode: rules off.");
        return s.CtfActive;
    }

    // ---- score, win, reset ------------------------------------------------------------------------------

    private void ShowScore(Arena arena, RulesState s)
    {
        if (s.Config.Rule == GameRule.None && s.Config.WinScore == 0) return;
        var line = s.Score.Line();
        if (s.Config.WinScore > 0 && line.Length > 0) line += $"  (first to {s.Config.WinScore})";
        if (line.Length == 0) ClearText(arena, ScoreTextId); else ShowText(arena, ScoreTextId, "score", ScorePlace, line);
    }

    private void RulesScore(Arena arena, short team, int n, string why)
    {
        if (!_rules.TryGetValue(arena, out var s)) return;
        s.Score.Add(team, n);
        ShowScore(arena, s);
        if (s.Score.Winner == team && !s.Ending)
        {
            HudEvent(arena, "score.reached", ("team", team), ("score", s.Score.Scores.GetValueOrDefault(team)));
            RulesWin(arena, team, $"{MapLabels.TeamName(team)} {why} and wins the round ({s.Score.Line()}).", endRound: true);
        }
    }

    /// <summary>A team won the round (null: a draw): pay the round reward, announce, then the next round.</summary>
    private void RulesWin(Arena arena, short? team, string message, bool endRound)
    {
        if (!_rules.TryGetValue(arena, out var s)) return;
        MatchWinner(arena, team);
        if (team is { } t)
        {
            PayTeam(arena, t, s.Config.RoundReward);
            HudEvent(arena, "round.won", ("team", t), ("score", s.Score.Line()));
        }
        RulesAnnounce(arena, message, force: true, bannerText: team is { } w ? $"{MapLabels.TeamName(w)} wins the round!" : "Draw");
        if (endRound && _rounds.ContainsKey(arena))
        {
            s.Ending = true;
            try { EndRoundNow(arena); } finally { s.Ending = false; } // RoundOver → RulesRoundOver resets
        }
        else if (endRound) RulesReset(arena);
    }

    /// <summary>The round's time ran out (or a timer ended it): with a score, the leader wins; then everything resets.</summary>
    private void RulesRoundOver(Arena arena)
    {
        if (!_rules.TryGetValue(arena, out var s)) return;
        if (!s.Ending && (s.Config.WinScore > 0 || s.Config.Rule != GameRule.None))
        {
            if (s.Score.Leader() is { } leader) RulesWin(arena, leader, $"Time's up: {MapLabels.TeamName(leader)} wins the round ({s.Score.Line()}).", endRound: false);
            else if (s.Score.Scores.Values.Any(v => v > 0)) RulesAnnounce(arena, $"Time's up: a draw ({s.Score.Line()}).", force: true);
        }
        RulesReset(arena);
    }

    private void RulesReset(Arena arena)
    {
        if (!_rules.TryGetValue(arena, out var s)) return;
        if (s.Config.Rule != GameRule.None || s.Config.WinScore > 0) MatchScores(arena, s.Score.Scores);
        if (!_rounds.ContainsKey(arena)) MatchFinish(arena); // no round clock: a win ends the match here
        lock (s.Lock)
        {
            s.Score.Reset();
            for (short t = 0; t < s.Teams; t++) s.Score.Add(t, 0);
            s.Ctf?.Reset();
            s.Hold?.Reset();
            s.Warned = false;
        }
        for (byte i = 0; i < MaxHolds; i++) ClearBuiltIn(arena, (byte)(FirstHoldId + i));
        s.HoldBases.Clear();
        if (s.Lives is not null) { s.Lives.StartRound(); JoinAll(arena, s); }
        if (s.CtfActive)
        {
            var game = arena.GetInterface<ICarryFlagGame>();
            if (game is not null) { try { game.ResetGame(arena, -1, 0, true); } finally { arena.ReleaseInterface(ref game); } }
        }
        ShowScore(arena, s);
        WarnMissingLabels(arena, s);
    }

    private void PayTeam(Arena arena, short team, int points)
    {
        if (points <= 0) return;
        foreach (var p in PlayersIn(arena, ships: true))
            if (p.Freq == team) _allPlayerStats?.IncrementStat(p, StatCodes.FlagPoints, null, points);
        _scoreStats?.SendUpdates(arena, null);
    }

    /// <summary>Pilots in the arena (in a ship, when <paramref name="ships"/>).</summary>
    private List<Player> PlayersIn(Arena arena, bool ships)
    {
        var list = new List<Player>();
        _playerData.Lock();
        try
        {
            foreach (var p in _playerData.Players)
                if (p.Arena == arena && p.Status == PlayerState.Playing && (!ships || p.Ship != ShipType.Spec)) list.Add(p);
        }
        finally { _playerData.Unlock(); }
        return list;
    }

    /// <summary>An arena message, at most one a second (a forced one always goes), and the same as a banner for our clients.</summary>
    private void RulesAnnounce(Arena arena, string text, bool force = false, bool banner = true, string? bannerText = null)
    {
        if (banner) { var b = bannerText ?? text; HudBanner(arena, b.Length > 48 ? b[..48] : b); }
        text = text.Replace(" · ", ", "); // arena messages are Latin-1 in Continuum; the HUD takes UTF-8
        if (!_rules.TryGetValue(arena, out var s)) { _chat.SendArenaMessage(arena, text); return; }
        var now = DateTime.UtcNow;
        if (!force && now - s.LastSaid < TimeSpan.FromSeconds(1)) return;
        s.LastSaid = now;
        _chat.SendArenaMessage(arena, text);
    }

    /// <summary>Lets the flag game see our ICarryFlagBehavior change: it picks one on ConfChanged. Our own handler skips it.</summary>
    private void RefireConfChanged(Arena arena)
    {
        if (!_rulesRefiring.Add(arena)) return;
        try { ArenaActionCallback.Fire(_broker, arena, ArenaAction.ConfChanged); }
        finally { _rulesRefiring.Remove(arena); }
    }

    // ---- the 1 s tick -----------------------------------------------------------------------------------

    private bool TickRules()
    {
        var now = DateTime.UtcNow;
        foreach (var (arena, s) in _rules.ToList())
        {
            if (s.Ctf is not null && s.CtfActive) TickCtf(arena, s, now);
            if (s.Hold is not null) TickHold(arena, s, now);
        }
        return true;
    }

    // ---- kills, ship changes, arrivals ----------------------------------------------------------------

    private void Callback_RulesKill(Arena arena, Player killer, Player killed, short bounty, short flagCount, short points, Prize green)
    {
        // scripts hear every kill, rules or not, and before the score or lives it causes
        if (HasScript(arena))
            ScriptEvent(arena, GameEvent.Of("pilot.killed", ("killer", ScriptPilotOf(killer)), ("killed", ScriptPilotOf(killed)), ("bounty", (int)bounty), ("flags", (int)flagCount)));
        if (!_rules.TryGetValue(arena, out var s)) return;
        if (s.Config.Rule == GameRule.None && !s.Config.Goals && s.Config.WinScore > 0 && killer != killed && killer.Freq != killed.Freq)
            RulesScore(arena, killer.Freq, 1, $"reaches {s.Config.WinScore} {s.Config.ScoreWord}");
        if (s.Lives is not null) LivesDied(arena, s, killed);
    }

    private void Callback_RulesGoal(Arena arena, Player player, byte ballId, TileCoordinates goalCoordinates)
    {
        if (!_rules.TryGetValue(arena, out var s) || !s.Config.Goals || s.Config.WinScore == 0) return;
        RulesScore(arena, player.Freq, 1, $"reaches {s.Config.WinScore} {s.Config.ScoreWord}");
    }

    private void Callback_RulesShipFreq(Player player, ShipType newShip, ShipType oldShip, short newFreq, short oldFreq)
    {
        if (player.Arena is { } sa && HasScript(sa))
            ScriptEvent(sa, GameEvent.Of("pilot.ship", ("pilot", ScriptPilotOf(player)), ("ship", (int)newShip), ("old_ship", (int)oldShip), ("team", newFreq), ("old_team", oldFreq)));
        if (player.Arena is not { } arena || !_rules.TryGetValue(arena, out var s) || s.Lives is null) return;
        if (newShip == ShipType.Spec) { s.Lives.Leave(player.Id); ClearTextTo(player, LivesTextId); CheckLastTeam(arena, s); }
        else if (oldShip == ShipType.Spec) LivesJoin(arena, s, player);
        else if (newFreq != oldFreq) { s.Lives.Moved(player.Id, newFreq); CheckLastTeam(arena, s); }
    }

    private void Callback_RulesPlayerAction(Player player, PlayerAction action, Arena? arena)
    {
        if (arena is not null && HasScript(arena) && action is PlayerAction.EnterArena or PlayerAction.LeaveArena)
            ScriptEvent(arena, GameEvent.Of(action == PlayerAction.EnterArena ? "pilot.entered" : "pilot.left", ("pilot", ScriptPilotOf(player))));
        if (arena is null || !_rules.TryGetValue(arena, out var s)) return;
        // a game that can't run on this map yet says so to everyone who arrives (the arena message went out once)
        if (action == PlayerAction.EnterArena && MissingLabels(s) is { } what) _chat.SendMessage(player, $"{what} (map editor, Game labels).");
        if (action == PlayerAction.LeaveArena && s.Lives is not null) { s.Lives.Leave(player.Id); CheckLastTeam(arena, s); }
    }

    // ---- lives ------------------------------------------------------------------------------------------

    private void JoinAll(Arena arena, RulesState s)
    {
        foreach (var p in PlayersIn(arena, ships: true)) LivesJoin(arena, s, p);
    }

    private void LivesJoin(Arena arena, RulesState s, Player p)
    {
        var left = s.Lives!.Join(p.Id, p.Freq);
        if (left > 0) { ShowLives(p, left); return; }
        // out of lives (or a team that's out): back to spectator for the round (queued: we may be inside a ship change)
        _mainloop.QueueMainWorkItem(x =>
        {
            if (x.Arena != arena || x.Ship == ShipType.Spec || !_rules.TryGetValue(arena, out var now) || now.Lives?.LivesOf(x.Id) != 0) return;
            _game.SetShipAndFreq(x, ShipType.Spec, arena.SpecFreq);
            _chat.SendMessage(x, "You're out of lives until the next round.");
        }, p);
    }

    private void ShowLives(Player p, int left) => ShowTextTo(p, LivesTextId, "lives", LivesPlace, left == 1 ? "Last life" : $"Lives {left}");

    private void LivesDied(Arena arena, RulesState s, Player killed)
    {
        var teamWasOut = s.Lives!.TeamOut(killed.Freq);
        var left = s.Lives.Died(killed.Id);
        if (left > 0) { ShowLives(killed, left); return; }
        ClearTextTo(killed, LivesTextId);
        _mainloop.QueueMainWorkItem(p =>
        {
            // still out? (a round won meanwhile gives everyone fresh lives)
            if (p.Arena == arena && p.Ship != ShipType.Spec && _rules.TryGetValue(arena, out var now) && now.Lives is { } l && l.Knows(p.Id) && l.LivesOf(p.Id) == 0)
                _game.SetShipAndFreq(p, ShipType.Spec, arena.SpecFreq);
        }, killed);
        RulesAnnounce(arena, $"{killed.Name} is out of lives.", banner: false);
        if (HudHello(killed) && BannerBytes(arena, "You're out", 0xFF6B6BFF, 3000) is { } outBanner) Send(killed, outBanner);
        HudEvent(arena, "pilot.out", ("pilot", Pilot(arena, killed)), ("team", killed.Freq));
        if (!teamWasOut && s.Lives.TeamOut(killed.Freq))
        {
            RulesAnnounce(arena, $"{MapLabels.TeamName(killed.Freq)} is out!", force: true);
            HudEvent(arena, "team.out", ("team", killed.Freq));
        }
        CheckLastTeam(arena, s);
    }

    private void CheckLastTeam(Arena arena, RulesState s)
    {
        if (s.Lives?.LastTeam() is { } last && !s.Ending)
            RulesWin(arena, last, $"{MapLabels.TeamName(last)} wins the round: last team flying.", endRound: true);
    }

    /// <summary>A pilot out of lives can't come back into the game until the next round (the plugin is the arena's freq advisor too).</summary>
    bool IFreqManagerEnforcerAdvisor.CanEnterGame(Player player, StringBuilder? errorMessage)
    {
        if (IsAssistantPlayer(player)) return false; // the assistant bot never plays (Assistant/AssistantBot.cs)
        if (player.Arena is not { } arena || !_rules.TryGetValue(arena, out var s) || s.Lives is null) return true;
        if (s.Lives.Knows(player.Id) ? s.Lives.LivesOf(player.Id) > 0 : !s.Lives.TeamOut(player.Freq)) return true;
        errorMessage?.Append("You're out of lives until the next round.");
        return false;
    }

    // ---- hold the base ---------------------------------------------------------------------------------

    private void TickHold(Arena arena, RulesState s, DateTime now)
    {
        if (_rulesMap is not { } map) return;
        var bases = s.Labels.Where(l => l.Kind == "base").Take(MaxHolds).ToList();
        if (bases.Count == 0) return;
        var pilots = PlayersIn(arena, ships: true).Where(p => !p.Flags.IsDead).ToList();
        foreach (var b in bases)
        {
            if (map.FindRegionByName(arena, b.Name) is not { } region) continue;
            var inside = new HashSet<short>();
            foreach (var p in pilots)
                if (region.ContainsCoordinate((short)(p.Position.X >> 4), (short)(p.Position.Y >> 4))) inside.Add(p.Freq);
            foreach (var e in s.Hold!.Update(b.Name, inside, now))
            {
                var id = HoldId(s, b.Name);
                var team = MapLabels.TeamName(e.Team);
                switch (e.Kind)
                {
                    case HoldKind.Started:
                        ShowBuiltIn(arena, id, "bases", BasesPlace, $"{team} holding {b.Name}", e.Left, about: e.Team, stack: (short)(30 * (id - FirstHoldId)), baseName: b.Name);
                        HudEvent(arena, "base.started", ("team", e.Team), ("label", b.Name));
                        break;
                    case HoldKind.Contested:
                        ClearBuiltIn(arena, id);
                        HudEvent(arena, "base.contested", ("team", e.Team), ("label", b.Name));
                        break;
                    case HoldKind.Held:
                        PayTeam(arena, e.Team, s.Config.HoldBaseReward);
                        RulesAnnounce(arena, $"{team} holds {b.Name}!");
                        HudEvent(arena, "base.held", ("team", e.Team), ("label", b.Name));
                        RulesScore(arena, e.Team, 1, $"holds bases {s.Config.WinScore} times");
                        if (!_rules.ContainsKey(arena) || s.Hold.Running(now).All(r => r.Base != b.Name)) return; // the round ended
                        break;
                }
            }
        }
    }

    private static byte HoldId(RulesState s, string baseName)
    {
        var i = s.HoldBases.IndexOf(baseName);
        if (i < 0) { s.HoldBases.Add(baseName); i = s.HoldBases.Count - 1; }
        return (byte)(FirstHoldId + Math.Min(i, MaxHolds - 1));
    }
}
