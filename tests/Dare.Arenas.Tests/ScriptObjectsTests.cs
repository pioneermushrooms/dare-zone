using System.Diagnostics;
using Dare.Arenas.Core;
using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

// points(), move_object() and warp(): the script API (argument checks and per-arena limits), the glides the plugin steps
// every 100 ms, and the Escort example built on them, played 10 against 10.
public class ScriptObjectsTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private sealed class NoData : IScriptDataStore
    {
        public string? Load(string arena, long? person) => null;
        public void Save(string arena, long? person, string? name, string json) { }
        public IReadOnlyList<(string Name, double Value)> Top(string arena, string key, int n) => [];
        public IReadOnlyList<long> Persons(string arena) => [];
    }

    private readonly FakeScriptHost _host = new();
    private DateTime _now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    private ArenaScript Loaded(string source, Func<double>? callMs = null)
    {
        var s = new ArenaScript("#test", _host, new NoData(), () => _now, callMs ?? (() => 0));
        _host.Script = s;
        Assert.Null(s.Load(source));
        return s;
    }

    private static ScriptPilot P(int id, short team, int x = 0, int y = 0) => new(id, $"P{id}", 1, team, x, y, 0, 0, 0, 0, null);

    // ---- the API ------------------------------------------------------------------------------------

    [Fact]
    public void Points_lists_a_labels_points_in_pixels()
    {
        _host.PointLists["route"] = [new(24, 40, 1, null), new(56, 40, 2, 1)];
        var s = Loaded("""
            local p = points('route')
            log(#p .. ' ' .. p[1].x .. ',' .. p[1].y .. ' ' .. p[1].index .. ' ' .. tostring(p[1].team) .. ' ' .. p[2].team)
            log(#points('nothing'))
            """);
        Assert.Contains(s.Log, l => l.EndsWith("2 24,40 1 nil 1"));
        Assert.Contains(s.Log, l => l.EndsWith(" 0"));
    }

    [Fact]
    public void Points_are_label_tiles_as_pixels_by_kind_or_name_in_order()
    {
        MapLabel[] labels =
        [
            new("Route 2", "route", null, 2, 30, 10), new("Route 1", "route", null, 1, 10, 10), new("Red stage 0", "stage", 0, 0, 5, 5),
            new("Lobby", "area", null, null, -1, -1), new("route", "area", null, null, -1, -1), new("Gate", "flagspot", null, 0, 2, 3),
        ];
        Assert.Equal([new ScriptPoint(168, 168, 1, null), new ScriptPoint(488, 168, 2, null)], ScriptPoint.Of(labels, "ROUTE"));
        Assert.Equal([new ScriptPoint(88, 88, 0, 0)], ScriptPoint.Of(labels, "stage"));
        Assert.Equal([new ScriptPoint(40, 56, 0, null)], ScriptPoint.Of(labels, "Gate")); // by name
        Assert.Empty(ScriptPoint.Of(labels, "Lobby")); // an area has no single place
    }

    [Fact]
    public void Move_object_and_warp_reach_the_host()
    {
        _host.Pilots.Add(P(3, 0));
        Loaded("move_object(100, 512, 640) move_object(101, 10, 20, 1.5) warp(players()[1], 800, 900) warp(players()[1], 1, 1)");
        Assert.Equal(["MoveObject 100 512 640 0", "MoveObject 101 10 20 1.5", "Warp 3 800 900", "Warp 3 1 1"], _host.Calls);
        Assert.Equal((1, 1), (_host.Pilots[0].X, _host.Pilots[0].Y)); // the last warp wins
    }

    [Theory]
    [InlineData("move_object(-1, 0, 0)", "object id must be from 0 to 32767")]
    [InlineData("move_object(1, 16384, 0)", "x must be from 0 to 16383")]
    [InlineData("move_object(1, 0, 0, 11)", "seconds must be from 0 to 10")]
    [InlineData("move_object(1, 0)", "expects an object id and a position")]
    [InlineData("warp({}, 0, 0)", "should be a pilot")]
    [InlineData("warp(players()[1], 0, -5)", "y must be from 0 to 16383")]
    [InlineData("points(3)", "expects a label name")]
    public void Bad_arguments_are_lua_errors(string call, string error)
    {
        _host.Pilots.Add(P(3, 0));
        var s = Loaded($"local ok, e = pcall(function() {call} end) log(tostring(e))");
        Assert.Contains(s.Log, l => l.Contains(error));
        Assert.DoesNotContain(_host.Calls, c => c.StartsWith("MoveObject") || c.StartsWith("Warp"));
    }

    [Fact]
    public void Moves_and_warps_are_limited_per_second_in_the_arena()
    {
        _host.Pilots.Add(P(3, 0));
        var s = Loaded("for i = 1, 30 do move_object(i, 0, 0) end for i = 1, 50 do warp(players()[1], 0, 0) end");
        Assert.Equal(ScriptApi.MaxMovesPerSecond, _host.Calls.Count(c => c.StartsWith("MoveObject")));
        Assert.Equal(ScriptApi.MaxWarpsPerSecond, _host.Calls.Count(c => c.StartsWith("Warp")));
        Assert.Contains(s.Log, l => l.Contains("too many move_object() calls"));
        Assert.Contains(s.Log, l => l.Contains("too many warps"));
    }

    [Fact]
    public void A_pilot_who_left_is_not_warped()
    {
        var gone = P(9, 0);
        var s = Loaded("on('x', function(e) warp(e.pilot, 5, 5) end)");
        s.Raise(GameEvent.Of("x", ("pilot", gone)));
        Assert.DoesNotContain(_host.Calls, c => c.StartsWith("Warp"));
    }

    // ---- where a warp lands ---------------------------------------------------------------------------

    [Theory]
    [InlineData(0)]    // open space
    [InlineData(170)]  // flag
    [InlineData(171)]  // safe zone
    [InlineData(172)]  // goal
    [InlineData(173)]  // fly-over
    [InlineData(176)]  // fly-under
    [InlineData(220)]  // wormhole
    public void A_warp_onto_a_tile_you_can_fly_on_is_not_moved(byte tile)
    {
        var asked = false;
        Assert.Equal(((short)40, (short)50), WarpSpot.Choose(40, 50, tile, () => { asked = true; return (1, 1); }));
        Assert.False(asked);
    }

    [Theory]
    [InlineData(1)]    // a wall
    [InlineData(160)]
    [InlineData(165)]  // a door
    [InlineData(217)]  // an asteroid
    [InlineData(250)]  // a brick
    public void A_warp_into_a_wall_goes_to_the_nearest_empty_tile(byte tile)
    {
        Assert.True(WarpSpot.IsSolid(tile));
        Assert.Equal(((short)41, (short)50), WarpSpot.Choose(40, 50, tile, () => (41, 50)));
        Assert.Null(WarpSpot.Choose(40, 50, tile, () => null)); // nothing free near: no warp
    }

    [Fact]
    public void Without_the_map_a_warp_goes_where_it_was_asked()
    {
        Assert.Equal(((short)40, (short)50), WarpSpot.Choose(40, 50, null, () => throw new InvalidOperationException("not asked")));
    }

    // ---- glides -------------------------------------------------------------------------------------

    [Fact]
    public void A_glide_steps_in_a_straight_line_and_ends_exactly_there()
    {
        var g = new ObjectGlides();
        var t = _now;
        Assert.Equal((100, 100), g.Move(1, 100, 100, 1, t)); // nowhere known yet: there at once
        Assert.Null(g.Move(1, 200, 300, 1, t));               // from there, over a second
        Assert.Equal([(1, 120, 140)], g.Due(t.AddMilliseconds(200)).Select(d => ((int)d.Id, d.X, d.Y)));
        Assert.Equal([(1, 150, 200)], g.Due(t.AddMilliseconds(500)).Select(d => ((int)d.Id, d.X, d.Y)));
        Assert.Equal([(1, 200, 300)], g.Due(t.AddSeconds(2)).Select(d => ((int)d.Id, d.X, d.Y)));
        Assert.Empty(g.Due(t.AddSeconds(3)));
        Assert.Equal((200, 300), g.At(1));
    }

    [Fact]
    public void A_new_move_starts_from_where_the_object_is_now()
    {
        var g = new ObjectGlides();
        var t = _now;
        Assert.Null(g.Move(5, 1000, 0, 1, t, from: (0, 0))); // the map file's place is the start
        Assert.Null(g.Move(5, 500, 500, 1, t.AddMilliseconds(500))); // halfway: (500, 0)
        Assert.Equal([(5, 500, 250)], g.Due(t.AddMilliseconds(1000)).Select(d => ((int)d.Id, d.X, d.Y)));
        Assert.Equal((7, 7), g.Move(5, 7, 7, 0, t.AddMilliseconds(1100))); // 0 seconds: at once, the glide is gone
        Assert.Empty(g.Due(t.AddSeconds(5)));
    }

    [Fact]
    public void A_move_to_where_the_object_already_is_sends_nothing()
    {
        var g = new ObjectGlides();
        Assert.Equal((10, 10), g.Move(2, 10, 10, 0, _now));          // first: sent
        Assert.Null(g.Move(2, 10, 10, 0, _now.AddSeconds(1)));        // at once, same place: nothing
        Assert.Null(g.Move(2, 10, 10, 1, _now.AddSeconds(2)));        // a glide to where it is: nothing
        Assert.Empty(g.Due(_now.AddSeconds(3)));
        Assert.Null(g.Move(3, 40, 40, 1, _now, from: (40, 40)));      // the map file's place already: nothing
        Assert.Empty(g.Due(_now.AddSeconds(1)));
    }

    [Fact]
    public void At_most_16_objects_glide_at_once()
    {
        var g = new ObjectGlides();
        for (short i = 0; i < 20; i++) g.Move(i, 0, 0, 0, _now);
        for (short i = 0; i < 20; i++) g.Move(i, 50, 50, 1, _now);
        Assert.Equal(ObjectGlides.MaxGliding, g.Gliding);
        Assert.Equal((50, 50), g.At(19)); // past the cap: moved at once
    }

    // ---- the Escort example, 10 against 10 -------------------------------------------------------------

    private static string Escort() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "script-examples", "escort.lua"));

    private void EscortMap()
    {
        // a route of 6 points, 1600 pixels long; spawns for stages 0-2
        _host.PointLists["route"] = [new(1000, 1000, 1, null), new(1400, 1000, 2, null), new(1400, 1400, 3, null),
            new(1800, 1400, 4, null), new(1800, 1800, 5, null), new(2200, 1800, 6, null)];
        _host.PointLists["stage"] = [new(800, 1000, 0, 0), new(1600, 1000, 0, 1), new(1300, 1300, 1, 0), new(2000, 1400, 1, 1),
            new(1700, 1700, 2, 0), new(2400, 1800, 2, 1)];
        for (var i = 0; i < 10; i++) _host.Pilots.Add(P(i + 1, 0));
        for (var i = 0; i < 10; i++) _host.Pilots.Add(P(i + 11, 1));
    }

    private const short Beacon = 31000;
    private const int Half = 72; // the template's HALF: the stock beacon's 144-pixel frame

    /// <summary>The beacon's middle and glide: where the script last sent it, plus HALF (objects are placed by their corner).</summary>
    private (int X, int Y, double Seconds) Middle() =>
        _host.Objects.TryGetValue(Beacon, out var o) ? (o.X + Half, o.Y + Half, o.Seconds) : (1000, 1000, 0);

    /// <summary>Puts every pilot of <paramref name="team"/> on the beacon, others far away.</summary>
    private void Crowd(short? team)
    {
        var (bx, by, _) = Middle();
        for (var i = 0; i < _host.Pilots.Count; i++)
        {
            var p = _host.Pilots[i];
            _host.Pilots[i] = p.Team == team ? p with { X = bx, Y = by } : p with { X = 15000, Y = 15000 };
        }
    }

    private void Seconds(ArenaScript s, int n, short? team)
    {
        for (var i = 0; i < n; i++) { Crowd(team); _now = _now.AddSeconds(1); s.Tick(); }
    }

    [Fact]
    public void Escort_starts_at_the_route_and_sends_everyone_to_their_spawn()
    {
        EscortMap();
        Loaded(Escort());
        Assert.Equal((1000 - Half, 1000 - Half, 0.0), _host.Objects[Beacon]); // centred on route point 1, at once
        Assert.Equal(20, _host.Calls.Count(c => c.StartsWith("Warp")));
        Assert.Contains("Warp 1 800 1000", _host.Calls);
        Assert.Contains("Warp 11 1600 1000", _host.Calls);
        Assert.Contains(_host.Calls, c => c.StartsWith("TimerShow") && c.EndsWith(" 300"));
    }

    [Fact]
    public void Attackers_push_the_beacon_through_the_checkpoints_to_a_win()
    {
        EscortMap();
        var s = Loaded(Escort());
        Seconds(s, 3, 0); // 10 attackers on it: 40 × 1.5 = 60 px a second
        Assert.Equal((1180, 1000, 1.0), Middle());
        Seconds(s, 3, null); // nobody near: it waits (rollback starts after 10 s)
        Assert.Equal((1180, 1000, 1.0), Middle());
        Seconds(s, 2, 1); // only defenders: it holds
        Assert.Equal((1180, 1000, 1.0), Middle());
        Seconds(s, 40, 0);
        Assert.Contains(_host.Calls, c => c.StartsWith("Announce Checkpoint 1 reached"));
        Assert.Contains(_host.Calls, c => c.StartsWith("Announce Checkpoint 2 reached"));
        Assert.Contains("Win 0 Attackers delivered the beacon!", _host.Calls);
        Assert.True(s.On, s.OffReason);
        // no round times in this arena: the next round starts itself 10 seconds later, back at route point 1
        Assert.Single(_host.Calls, c => c.StartsWith("Announce Escort:"));
        Seconds(s, 11, null);
        Assert.Equal(2, _host.Calls.Count(c => c.StartsWith("Announce Escort:")));
        Assert.Equal((1000, 1000), (Middle().X, Middle().Y));
    }

    [Fact]
    public void Contested_and_both_sides_near_holds_it_and_idle_rolls_back_to_the_checkpoint()
    {
        EscortMap();
        var s = Loaded(Escort());
        Seconds(s, 10, 0); // 600 px: past checkpoint 1 (route point 2, 400 px along; checkpoint 2 is point 4, 1200 px)
        Assert.Contains(_host.Calls, c => c.StartsWith("Announce Checkpoint 1 reached"));
        var at = Middle();
        Seconds(s, 15, null); // 10 s idle, then 5 s back at 20 px a second, never behind checkpoint 1 (400 px)
        var back = Middle();
        Assert.NotEqual((at.X, at.Y), (back.X, back.Y));
        Seconds(s, 60, null);
        Assert.Equal((1400, 1000), (Middle().X, Middle().Y)); // checkpoint 1: route point 2
    }

    [Fact]
    public void Time_out_with_an_attacker_on_it_is_overtime_until_they_leave()
    {
        EscortMap();
        var s = Loaded(Escort());
        // both sides on the beacon: it holds, then time runs out
        for (var i = 0; i < _host.Pilots.Count; i++) _host.Pilots[i] = _host.Pilots[i] with { X = 1000, Y = 1000 };
        s.Raise(GameEvent.Of("timer.ended:escort", ("timer", "escort")));
        Assert.Contains("Announce Overtime! The beacon is contested.", _host.Calls);
        Seconds(s, 1, null);
        Assert.Contains("Win 1 Defenders held the beacon!", _host.Calls);
    }

    [Fact]
    public void A_checkpoint_in_overtime_ends_the_overtime()
    {
        EscortMap();
        var s = Loaded(Escort());
        Seconds(s, 5, 0); // 300 px, short of checkpoint 1 (400 px)
        Crowd(0);
        s.Raise(GameEvent.Of("timer.ended:escort", ("timer", "escort")));
        Assert.Contains("Announce Overtime! The beacon is contested.", _host.Calls);
        Seconds(s, 2, 0); // past the checkpoint: a new clock
        Assert.Contains(_host.Calls, c => c.StartsWith("Announce Checkpoint 1 reached"));
        Seconds(s, 1, null); // the attackers leave: no overtime to lose
        Assert.DoesNotContain(_host.Calls, c => c.StartsWith("Win "));
    }

    [Fact]
    public void A_killed_pilot_is_sent_back_to_their_sides_spawn_after_the_enter_delay()
    {
        EscortMap();
        _host.Settings[("Kill", "EnterDelay")] = "300";
        var s = Loaded(Escort());
        _host.Calls.Clear();
        s.Raise(GameEvent.Of("pilot.killed", ("killer", _host.Pilots[10]), ("killed", _host.Pilots[0]), ("bounty", 0), ("flags", 0)));
        _now = _now.AddSeconds(3); s.Tick();
        Assert.DoesNotContain(_host.Calls, c => c.StartsWith("Warp"));
        _now = _now.AddSeconds(1); s.Tick();
        Assert.Contains("Warp 1 800 1000", _host.Calls);
    }

    [Fact]
    public void A_pilot_who_comes_in_or_changes_ship_mid_round_goes_to_this_stages_spawn()
    {
        EscortMap();
        var s = Loaded(Escort());
        Seconds(s, 8, 0); // past checkpoint 1: stage 1 spawns
        Assert.Contains(_host.Calls, c => c.StartsWith("Announce Checkpoint 1 reached"));
        var late = P(40, 1);
        _host.Pilots.Add(late);
        _host.Calls.Clear();
        s.Raise(GameEvent.Of("pilot.entered", ("pilot", late)));
        s.Raise(GameEvent.Of("pilot.ship", ("pilot", _host.Pilots[0]), ("ship", 2), ("old_ship", 1), ("team", (short)0), ("old_team", (short)0)));
        _now = _now.AddSeconds(1); s.Tick();
        Assert.Contains("Warp 40 2000 1400", _host.Calls); // Blue, stage 1
        Assert.Contains("Warp 1 1300 1300", _host.Calls);  // Red, stage 1
    }

    [Fact]
    public void A_big_round_starts_its_warps_30_a_second_so_none_are_dropped()
    {
        EscortMap();
        for (var i = 0; i < 50; i++) _host.Pilots.Add(P(100 + i, (short)(i % 2))); // 70 pilots in all
        var s = Loaded(Escort());
        Assert.Equal(30, _host.Calls.Count(c => c.StartsWith("Warp")));
        for (var i = 0; i < 3; i++) { _now = _now.AddSeconds(1); s.Tick(); }
        Assert.Equal(70, _host.Calls.Count(c => c.StartsWith("Warp")));
        Assert.DoesNotContain(s.Log, l => l.Contains("too many warps"));
    }

    [Fact]
    public void Without_a_route_it_says_what_the_map_needs()
    {
        var s = Loaded(Escort());
        Assert.Contains(s.Log, l => l.Contains("needs at least 2 Escort route point labels"));
        Seconds(s, 3, null);
        Assert.DoesNotContain(_host.Calls, c => c.StartsWith("MoveObject"));
        Assert.True(s.On, s.OffReason);
    }

    [Fact]
    public void Escort_at_20_players_uses_a_small_part_of_the_arenas_script_time()
    {
        // real time, the engine's own clock for each call: the whole arena may use 20 ms a second
        EscortMap();
        var s = Loaded(Escort(), callMs: null);
        var watch = Stopwatch.StartNew();
        Seconds(s, 25, 0);
        watch.Stop();
        Assert.True(s.On, s.OffReason);
        var perSecond = watch.Elapsed.TotalMilliseconds / 25;
        output.WriteLine($"Escort, 20 pilots: {perSecond:F3} ms a second of {ArenaScript.MsPerSecond} ms");
        Assert.True(perSecond < ArenaScript.MsPerSecond / 4, $"{perSecond:F2} ms a second, over a quarter of the budget");
    }
}
