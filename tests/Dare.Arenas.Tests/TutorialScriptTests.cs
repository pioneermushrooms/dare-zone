using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

public class TutorialScriptTests
{
    private const string Sample = """
    {
      "mentor": "Vex",
      "continuumKeys": { "gun": "Ctrl" },
      "steps": [
        { "id": "hello", "act": 1, "lines": ["Hi."], "check": { "kind": "none" } },
        { "id": "turn", "act": 1, "lines": ["Turn.", "More."], "check": { "kind": "rotate" } }
      ],
      "prompts": []
    }
    """;

    private static string Embedded() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json"));

    // SS.Packets.Game.Prize names Core can't reference; the plugin maps these strings to the enum.
    private static readonly string[] PrizeNames =
        ["Recharge", "Energy", "Rotation", "Stealth", "Cloak", "XRadar", "Warp", "Gun", "Bomb", "Bounce", "Thrust", "Speed", "FullCharge",
         "Shutdown", "Multifire", "Prox", "Super", "Shield", "Shrapnel", "Antiwarp", "Repel", "Burst", "Decoy", "Thor",
         "Multiprize", "Brick", "Rocket", "Portal"];

    [Fact] public void Parse_ReadsStepsInOrder() { var s = TutorialScript.Parse(Sample); Assert.Equal(new[]{"hello","turn"}, s.Steps.Select(x => x.Id)); }
    [Fact] public void Parse_NumbersLinesGloballyInFileOrder() { var s = TutorialScript.Parse(Sample); Assert.Equal(new[]{0,1,2}, s.AllLines().Select(l => l.Index)); }
    [Fact] public void Parse_RejectsUnknownCheck() => Assert.Contains("turn", Assert.Throws<FormatException>(() => TutorialScript.Parse(Sample.Replace("rotate","spin"))).Message);
    [Fact] public void ForContinuum_FillsKeys() => Assert.Equal("Ctrl fires.", TutorialScript.ForContinuum("{gun} fires.", new Dictionary<string,string>{["gun"]="Ctrl"}));
    [Fact] public void ForContinuum_KeepsUnknownPlaceholder() => Assert.Equal("{zap}", TutorialScript.ForContinuum("{zap}", new Dictionary<string,string>()));

    private const string Spots = """
    {
      "mentor": "Vex",
      "steps": [
        { "id": "shoot", "act": 1, "warpPlayer": "460 462", "lines": ["Shoot."], "check": { "kind": "none" },
          "cast": [{ "role": "target", "seat": "in", "script": "idle", "at": "468 456" }, { "role": "swarm", "seat": "in", "script": "idle" }] }
      ]
    }
    """;

    [Fact]
    public void Parse_ReadsWarpPlayerAndCastAt_BothOptional()
    {
        var step = TutorialScript.Parse(Spots).Steps[0];
        Assert.Equal(new TileSpot(460, 462), step.WarpPlayer);
        Assert.Equal(new TileSpot(468, 456), step.Cast[0].At);
        Assert.Null(step.Cast[1].At);
        Assert.Null(TutorialScript.Parse(Sample).Steps[0].WarpPlayer);
    }

    [Theory]
    [InlineData("\"460\"")]
    [InlineData("\"460 462 1\"")]
    [InlineData("\"1024 5\"")]
    [InlineData("\"-1 5\"")]
    [InlineData("\"a b\"")]
    [InlineData("[460, 462]")]
    public void Parse_RejectsBadSpots_NamingTheStep(string bad)
    {
        Assert.Contains("'shoot' warpPlayer", Assert.Throws<FormatException>(() => TutorialScript.Parse(Spots.Replace("\"460 462\"", bad))).Message);
        Assert.Contains("'shoot' at", Assert.Throws<FormatException>(() => TutorialScript.Parse(Spots.Replace("\"468 456\"", bad))).Message);
    }

    [Fact]
    public void ShippedScript_WarpsThePlayerToTheBeaconToShoot_AndSeatsTheSwarmInTheBase()
    {
        var s = TutorialScript.Parse(Embedded());
        TutorialStep St(string id) => s.Steps.Single(x => x.Id == id);
        Assert.Equal(s.Spots["beacon"], St("shoot").WarpPlayer);
        Assert.All(St("shoot").Cast.Concat(St("shoot").LeanCast), c => Assert.Equal(s.Spots["target"], c.At));
        foreach (var id in new[] { "ambush", "shields", "repel", "shootswarm", "super" })
        {
            Assert.Equal(5, St(id).Cast.Count(c => c.Role == "swarm" && c.Seat == "in"));
            Assert.Equal(5, St(id).Cast.Select(c => c.At).Distinct().Count(a => a is not null));
            Assert.Equal(St(id).Cast[0].At, St(id).LeanCast.Single().At);
            Assert.True(St(id).EngineOff, id);
            Assert.Null(St(id).WarpPlayer);
        }
    }

    [Fact]
    public void ShippedScript_Parses_AndEveryLineFitsOneBubble()
    {
        var s = TutorialScript.Parse(Embedded());
        Assert.All(s.AllLines(), l => Assert.True(l.Text.Length <= 90, l.Text));
        Assert.All(s.Steps.Where(x => x.Objective is not null), x => Assert.True(x.Objective!.Length <= 90, x.Objective));
        Assert.Equal(20, s.Steps.Count);
    }

    [Fact]
    public void ShippedScript_TitlesEveryAct()
    {
        var s = TutorialScript.Parse(Embedded());
        Assert.Equal(s.Steps.Select(x => x.Act).Distinct().Order(), s.Acts.Keys.Order());
        Assert.Equal("CONTROLS", s.Acts[1]);
        Assert.Equal("THE AMBUSH", s.Acts[2]);
        Assert.Equal("OBJECTIVES", s.Acts[3]);
    }

    [Fact]
    public void ShippedScript_LineIndexesAreContiguous_PromptsLast()
    {
        var s = TutorialScript.Parse(Embedded());
        var all = s.AllLines().ToList();
        Assert.Equal(Enumerable.Range(0, all.Count), all.Select(l => l.Index));
        Assert.Equal(s.Prompts.Select(p => p.Index), all.TakeLast(s.Prompts.Count).Select(l => l.Index));
        Assert.All(s.Prompts, p => Assert.False(string.IsNullOrEmpty(p.Id)));
        Assert.Contains(s.Prompts, p => p.Id == "skip_popup");
        Assert.Contains(s.Prompts, p => p.Id == "try_tutorial");
        Assert.Contains(s.Prompts, p => p.Id == "arena_pointer");
        Assert.Equal("Got yourself killed? Shake it off and get back out there.", s.Prompts.Single(p => p.Id == "death").Text);
    }

    [Fact]
    public void ShippedScript_GrantsAreRealPrizes_SuperAtSuper_ShieldsAndRepelAtShields()
    {
        var s = TutorialScript.Parse(Embedded());
        Assert.All(s.Steps.SelectMany(x => x.Grant), g => Assert.Contains(g, PrizeNames));
        Assert.Equal(new[] { "Super" }, s.Steps[11].Grant);
        Assert.Equal(new[] { "Shield", "Repel" }, s.Steps[8].Grant);
        // the bomb step fills the bar: target practice can leave less than a bomb costs (300)
        Assert.Equal(new[] { "FullCharge" }, s.Steps.Single(x => x.Id == "bomb").Grant);
    }

    [Fact]
    public void ShippedScript_KeysAndPlaceholders()
    {
        var s = TutorialScript.Parse(Embedded());
        Assert.Equal("Ctrl", s.ContinuumKeys["gun"]);
        Assert.Equal("Tab", s.ContinuumKeys["bomb"]);
        Assert.Equal("Left", s.ContinuumKeys["left"]);
        Assert.Equal("Right", s.ContinuumKeys["right"]);
        Assert.Equal("Up", s.ContinuumKeys["forward"]);
        Assert.Equal("Down", s.ContinuumKeys["backward"]);
        var known = new[] { "gun", "bomb", "repel", "afterburner", "left", "right", "forward", "backward" };
        foreach (var l in s.AllLines())
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l.Text, @"\{(\w+)\}"))
                Assert.Contains(m.Groups[1].Value, known);
        Assert.DoesNotContain("{", string.Join(" ", s.AllLines().Select(l => TutorialScript.ForContinuum(l.Text, s.ContinuumKeys))));
    }

    [Fact]
    public void ShippedScript_StepDetails()
    {
        var s = TutorialScript.Parse(Embedded());
        TutorialStep St(string id) => s.Steps.Single(x => x.Id == id);
        Assert.Equal(new[] { "energy", "shields", "statbox" }, s.Steps.Where(x => x.PauseSeconds == 4).Select(x => x.Id));
        Assert.Equal((CheckKind.Reach, "beacon"), (St("fly").Check.Kind, St("fly").Check.Spot));
        Assert.Equal((CheckKind.Kills, 1), (St("shoot").Check.Kind, St("shoot").Check.Count));
        Assert.Equal((CheckKind.Weapon, "bomb"), (St("bomb").Check.Kind, St("bomb").Check.Weapon));
        Assert.Equal((CheckKind.Reach, "base"), (St("mission").Check.Kind, St("mission").Check.Spot));
        Assert.NotNull(St("mission").WarpOnSkip);
        Assert.Equal((CheckKind.EnergyBelow, 30, 25), (St("ambush").Check.Kind, St("ambush").Check.Count, St("ambush").Check.OrAfterSeconds));
        Assert.Equal([HudPart.Radar], St("ambush").Reveal);
        Assert.Equal(HudPart.Radar, St("ambush").Point);
        Assert.Equal(CheckKind.None, St("shields").Check.Kind);
        Assert.Equal([HudPart.Items], St("shields").Reveal);
        Assert.Equal(HudPart.Items, St("shields").Point);
        Assert.Equal(new[] { "Shield", "Repel" }, St("shields").Grant);
        Assert.Equal((CheckKind.Weapon, "repel"), (St("repel").Check.Kind, St("repel").Check.Weapon));
        Assert.Equal((CheckKind.EnergyBelow, 15, 15), (St("shootswarm").Check.Kind, St("shootswarm").Check.Count, St("shootswarm").Check.OrAfterSeconds));
        Assert.Equal(CheckKind.KillAll, St("super").Check.Kind);
        Assert.Equal((CheckKind.FlagHome, "home", 5), (St("flag").Check.Kind, St("flag").Check.Spot, St("flag").Check.Radius));
        Assert.False(St("flag").EngineOff);
        Assert.Equal([HudPart.StatBox], St("statbox").Reveal);
        Assert.Equal(HudPart.StatBox, St("statbox").Point);
        Assert.Equal([HudPart.Energy], St("energy").Reveal);
        Assert.Equal(HudPart.Energy, St("energy").Point);
        Assert.Equal(CheckKind.SafeZone, St("safezone").Check.Kind);
        Assert.Equal(CheckKind.Green, St("green").Check.Kind);
        Assert.Equal(CheckKind.PublicChat, St("chat").Check.Kind);
        // the player says hi first; the teammate answers (Chris, 2026-11-29)
        Assert.Null(St("chat").BotSay);
        Assert.Equal(new BotLine("teammate", "Hey rookie, welcome aboard!"), St("chat").BotReply);
        Assert.Contains(St("chat").Cast, c => c.Role == "teammate" && c.Seat == "in");
        Assert.Equal(CheckKind.ShipChange, St("ship").Check.Kind);
        Assert.Equal(CheckKind.BallGoal, St("ball").Check.Kind);
        Assert.Equal(10, St("end").CountdownSeconds);
        Assert.Equal(new[] { "fly", "shoot", "mission", "flag", "safezone", "ball" }, s.Steps.Where(x => x.Waypoint is not null).Select(x => x.Id));
        Assert.Equal(new[] { "beacon", "target", "flag", "home", "safe", "ball" }, s.Steps.Where(x => x.Waypoint is not null).Select(x => x.Waypoint));
    }

    // Draft 3, approved as is by Chris on 2026-11-28: every word verbatim ("..." for the end objective's ellipsis: chat is ASCII).
    private static readonly (string Id, string[] Lines, string? Objective)[] Draft3 =
    [
        ("hello", ["Vex here. Top of the leaderboard, in case you were wondering. You weren't? Rude.", "Command says I babysit you. Fine. Try to keep up, rookie."], null),
        ("turn", ["{left} and {right} turn the ship. Spin all the way around. I'm timing you."], "Spin a full circle: {left} / {right}"),
        ("fly", ["{forward} thrusts, {backward} reverses. I've marked the beacon. Go touch it. Gently.", "Walls don't move, by the way. They win every argument."], "Fly to the beacon"),
        ("energy", ["That bar up top? Energy. It's your health AND your ammo.", "Fire everything and you die tired. Ask me how I know. Actually, don't."], null),
        ("shoot", ["Target practice. {gun} fires your guns. It's not even dodging. Embarrass it."], "Shoot down the target: {gun}"),
        ("bomb", ["{bomb} drops a bomb. Slower, meaner. Throw one anywhere. Live a little."], "Drop a bomb: {bomb}"),
        ("mission", ["See that base? Enemy flag's sitting in it, unguarded. Go grab it.", "Easy money. What could possibly go wrong?"], "Fly into the enemy base"),
        ("ambush", ["Huh. Your engines just died. That's... not me. Definitely not me.", "It's a trap! Blue dots on your radar, blue names in the list: enemies. Yellow is us."], "Survive"),
        ("shields", ["You're in the red! Here, take my spare Shields. They eat the hits so you don't have to.", "Your items are on the left. There's a Repel in there. Guess what it does."], null),
        ("repel", ["{repel}! Shove them off you. Go on, make some space."], "Push them back: {repel}"),
        ("shootswarm", ["Now shoot them with {gun}. Careful, guns aren't free."], "Shoot them down: {gun}"),
        ("super", ["Here, this should help. Super, on the house. Infinite ammo, zero excuses. Finish them."], "Destroy every enemy"),
        ("flag", ["Engines back. Not bad, rookie.", "Now get that flag home. It's why we came."], "Bring the flag home"),
        ("statbox", ["That list? Everyone out here. Bounty is what you're worth. Mine's higher."], null),
        ("green", ["Those little boxes are greens. Enemies drop them when they die.", "Fly through one to loot their destroyed ship. You could find something nice."], "Pick up a green"),
        ("safezone", ["Banged up? The safe zone's on your radar. Nobody shoots in there. Rest up."], "Fly into the safe zone"),
        ("chat", ["Say hi to our friend. Press Enter, type something, then Enter again to send.", "Be nice."], "Say hi in chat"),
        ("ship", ["Press Esc, then a number between 1 and 8 to swap your ship. Try one.", "Then crawl back to the Warbird, ship 1."], "Change ship, then back to ship 1"),
        ("ball", ["The ball: fly over it, {gun} shoots it. Put it in the goal. Like I would."], "Score a goal"),
        ("end", ["That's the basics. You're almost not terrible. Almost.", "F1 has the full manual. Need a refresher? ?tutorial.", "Shipping you out to the real arena in 10 seconds. Go lose to someone."], "Heading out in 10..."),
    ];

    [Fact]
    public void ShippedScript_IsDraft3_StepIdsInOrder_WordsVerbatim()
    {
        var s = TutorialScript.Parse(Embedded());
        Assert.Equal(Draft3.Select(d => d.Id), s.Steps.Select(x => x.Id));
        foreach (var (d, st) in Draft3.Zip(s.Steps))
        {
            Assert.Equal(d.Lines, st.Lines.Select(l => l.Text));
            Assert.Equal(d.Objective, st.Objective);
        }
    }

    [Fact]
    public void ShippedScript_EveryWaypointAndReachNamesASpot()
    {
        var s = TutorialScript.Parse(Embedded());
        Assert.All(s.Steps.Where(x => x.Waypoint is not null), x => Assert.Contains(x.Waypoint!, s.Spots.Keys));
        Assert.All(s.Steps.Where(x => x.Check.Spot is not null), x =>
        {
            Assert.Equal(s.Spots[x.Check.Spot!], new TileSpot(x.Check.X, x.Check.Y));
            Assert.True(x.Check.Radius > 0, x.Id);
        });
    }

    // ---- the Draft 3 fields --------------------------------------------------------------------------

    private const string Draft3Fields = """
    {
      "mentor": "Vex",
      "spots": { "base": "450 452", "flag": "450 440" },
      "steps": [
        { "id": "mission", "act": 2, "lines": ["Go."], "objective": "Fly into the enemy base", "waypoint": "flag", "warpOnSkip": "450 455",
          "check": { "kind": "reach", "spot": "base", "radius": 6 } },
        { "id": "ambush", "act": 2, "lines": ["Trap."], "point": "radar", "check": { "kind": "energybelow", "count": 30, "orAfterSeconds": 25 } },
        { "id": "chat", "act": 3, "lines": ["Hi."], "botSay": { "role": "teammate", "text": "Hey rookie, welcome aboard!" },
          "botReply": { "role": "teammate", "text": "Good to meet you." }, "check": { "kind": "publicchat" } },
        { "id": "end", "act": 3, "lines": ["Bye."], "countdownSeconds": 10, "check": { "kind": "none" } }
      ],
      "prompts": [{ "id": "death", "text": "Got yourself killed? Shake it off and get back out there." }]
    }
    """;

    [Fact]
    public void Parse_ReadsTheDraft3Fields()
    {
        var s = TutorialScript.Parse(Draft3Fields);
        Assert.Equal(new TileSpot(450, 452), s.Spots["base"]);
        Assert.Equal(new TileSpot(450, 440), s.Spots["flag"]);
        var (mission, ambush, chat, end) = (s.Steps[0], s.Steps[1], s.Steps[2], s.Steps[3]);
        Assert.Equal("Fly into the enemy base", mission.Objective);
        Assert.Equal("flag", mission.Waypoint);
        Assert.Equal(new TileSpot(450, 455), mission.WarpOnSkip);
        Assert.Equal(new TutorialCheck(CheckKind.Reach, 450, 452, 6, Spot: "base"), mission.Check);
        Assert.Equal(HudPart.Radar, ambush.Point);
        Assert.Equal(new TutorialCheck(CheckKind.EnergyBelow, Count: 30, OrAfterSeconds: 25), ambush.Check);
        Assert.Equal(new BotLine("teammate", "Hey rookie, welcome aboard!"), chat.BotSay);
        Assert.Equal(new BotLine("teammate", "Good to meet you."), chat.BotReply);
        Assert.Equal(10, end.CountdownSeconds);
        Assert.Equal("Got yourself killed? Shake it off and get back out there.", s.Prompts.Single().Text);
    }

    [Fact]
    public void Parse_TheDraft3FieldsAreOptional()
    {
        var st = TutorialScript.Parse(Sample).Steps[0];
        Assert.Empty(TutorialScript.Parse(Sample).Spots);
        Assert.Null(st.Objective);
        Assert.Null(st.Waypoint);
        Assert.Null(st.Point);
        Assert.Null(st.WarpOnSkip);
        Assert.Null(st.BotSay);
        Assert.Null(st.BotReply);
        Assert.Equal(0, st.CountdownSeconds);
        Assert.Null(st.Check.Spot);
    }

    [Theory]
    [InlineData("\"waypoint\": \"flag\"", "\"waypoint\": \"moon\"", "'mission' waypoint 'moon' is not a spot")]
    [InlineData("\"spot\": \"base\"", "\"spot\": \"moon\"", "'mission' reach spot 'moon' is not a spot")]
    [InlineData("\"radius\": 6", "\"radius\": 0", "'mission' reach check needs radius")]
    [InlineData("\"warpOnSkip\": \"450 455\"", "\"warpOnSkip\": \"450\"", "'mission' warpOnSkip must be")]
    [InlineData("\"point\": \"radar\"", "\"point\": \"moon\"", "'ambush' unknown point 'moon'")]
    [InlineData("\"count\": 30", "\"count\": 0", "'ambush' energybelow check needs count 1-99")]
    [InlineData("\"count\": 30", "\"count\": 100", "'ambush' energybelow check needs count 1-99")]
    [InlineData("\"role\": \"teammate\"", "\"role\": \"boss\"", "'chat' unknown botSay role 'boss'")]
    [InlineData("\"text\": \"Hey rookie, welcome aboard!\"", "\"text\": \"\"", "'chat' botSay needs role and text")]
    [InlineData("\"text\": \"Good to meet you.\"", "\"text\": \"\"", "'chat' botReply needs role and text")]
    [InlineData("\"botReply\": { \"role\": \"teammate\"", "\"botReply\": { \"role\": \"boss\"", "'chat' unknown botReply role 'boss'")]
    [InlineData("\"countdownSeconds\": 10", "\"countdownSeconds\": -1", "'end' countdownSeconds must be 0 or more")]
    [InlineData("\"objective\": \"Fly into the enemy base\"", "\"objective\": \"\"", "'mission' objective must be non-empty plain ASCII text")]
    [InlineData("\"base\": \"450 452\"", "\"base\": \"450 1024\"", "'spots' base must be")]
    public void Parse_RejectsBadDraft3Fields(string good, string bad, string message)
    {
        Assert.Contains(good, Draft3Fields);
        Assert.Contains(message, Assert.Throws<FormatException>(() => TutorialScript.Parse(Draft3Fields.Replace(good, bad))).Message);
    }

    [Theory]
    [InlineData("{\"kind\": \"flaghome\", \"spot\": \"base\"}", "flaghome check needs radius")]
    [InlineData("{\"kind\": \"flaghome\", \"radius\": 5}", "flaghome check needs spot")]
    public void Parse_FlagHomeNeedsSpotAndRadius(string check, string message)
    {
        var json = Draft3Fields.Replace("\"kind\": \"reach\", \"spot\": \"base\", \"radius\": 6", check.Trim('{', '}'));
        Assert.NotEqual(Draft3Fields, json);
        Assert.Contains(message, Assert.Throws<FormatException>(() => TutorialScript.Parse(json)).Message);
    }

    [Fact] public void Parse_FlagHome()
    {
        var json = Draft3Fields.Replace("\"kind\": \"reach\"", "\"kind\": \"flaghome\"");
        var c = TutorialScript.Parse(json).Steps.Single(x => x.Id == "mission").Check;
        Assert.Equal((CheckKind.FlagHome, "base", 450, 452, 6), (c.Kind, c.Spot, c.X, c.Y, c.Radius));
    }
}
