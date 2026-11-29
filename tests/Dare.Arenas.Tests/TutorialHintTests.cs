using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

// The hint lines are a wire format the Dare client parses (Task 8): these strings are binding.
public class TutorialHintTests
{
    [Fact] public void Say_KeepsPlaceholders() =>
        Assert.Equal("~tut~ say 5/20 {gun} fires your guns.", TutorialHint.Say(5, 20, "{gun} fires your guns."));

    [Theory]
    [InlineData(HudPart.Radar, "~tut~ reveal radar")]
    [InlineData(HudPart.Energy, "~tut~ reveal energy")]
    [InlineData(HudPart.StatBox, "~tut~ reveal statbox")]
    [InlineData(HudPart.Items, "~tut~ reveal items")]
    [InlineData(HudPart.Chat, "~tut~ reveal chat")]
    public void Reveal_LowercasePartName(HudPart part, string line) => Assert.Equal(line, TutorialHint.Reveal(part));

    [Fact] public void Prompts()
    {
        Assert.Equal("~tut~ prompt skip", TutorialHint.PromptSkip());
        Assert.Equal("~tut~ prompt try", TutorialHint.PromptTry());
    }

    [Fact] public void End()
    {
        Assert.Equal("~tut~ end list", TutorialHint.End(showArenaList: true));
        Assert.Equal("~tut~ end none", TutorialHint.End(showArenaList: false));
    }

    [Fact] public void Objective_KeepsPlaceholders_EmptyClears()
    {
        Assert.Equal("~tut~ objective Shoot down the target: {gun}", TutorialHint.Objective("Shoot down the target: {gun}"));
        Assert.Equal("~tut~ objective", TutorialHint.Objective(null));
        Assert.Equal("~tut~ objective", TutorialHint.Objective(""));
    }

    [Fact] public void Waypoint_TileOrNone()
    {
        Assert.Equal("~tut~ waypoint 450 440", TutorialHint.Waypoint(new TileSpot(450, 440)));
        Assert.Equal("~tut~ waypoint none", TutorialHint.Waypoint(null));
    }

    [Theory]
    [InlineData(HudPart.Radar, "~tut~ point radar")]
    [InlineData(HudPart.Energy, "~tut~ point energy")]
    [InlineData(HudPart.StatBox, "~tut~ point statbox")]
    [InlineData(HudPart.Items, "~tut~ point items")]
    [InlineData(HudPart.Chat, "~tut~ point chat")]
    public void Point_LowercasePartName(HudPart part, string line) => Assert.Equal(line, TutorialHint.Point(part));

    [Fact] public void Countdown() => Assert.Equal("~tut~ countdown 10", TutorialHint.Countdown(10));

    [Fact] public void Prefix_StartsEveryLine() =>
        Assert.All(new[] { TutorialHint.Say(1, 1, "x"), TutorialHint.Reveal(HudPart.Chat), TutorialHint.PromptTry(), TutorialHint.End(false) },
            l => Assert.StartsWith(TutorialHint.Prefix, l));
}

public class TutorialLvzTests
{
    [Fact] public void Beacon_ShowsOnlyInTheFlyStep()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        Assert.Equal(["fly"], s.Steps.Where(TutorialLvz.BeaconShown).Select(x => x.Id));
    }

    [Fact] public void AllMarkers_OnePerSpot()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        Assert.Equal(Enumerable.Range(4210, s.Spots.Count).Select(i => (short)i), TutorialLvz.AllMarkers(s));
    }

    [Fact] public void Ids()
    {
        Assert.Equal(4100, TutorialLvz.MentorBox);
        Assert.Equal(4101, TutorialLvz.Portrait);
        Assert.Equal(4102, TutorialLvz.PortraitTalking);
        Assert.Equal(4110, TutorialLvz.SkipPopup);
        Assert.Equal(4111, TutorialLvz.TryPopup);
        Assert.Equal(4200, TutorialLvz.Beacon);
        Assert.Equal(5007, TutorialLvz.Line(new TutorialLine(7, "x")));
    }

    [Fact] public void Arrows_4300To4307_NToNw()
    {
        Assert.Equal(Enumerable.Range(4300, 16).Select(i => (short)i), TutorialLvz.AllArrows);
        Assert.Equal(4300, TutorialLvz.Arrow(0));
        Assert.Equal(4315, TutorialLvz.Arrow(15));
        Assert.Throws<ArgumentOutOfRangeException>(() => TutorialLvz.Arrow(16));
    }

    [Fact] public void Markers_4210To4219_InScriptSpotOrder()
    {
        Assert.Equal(4210, TutorialLvz.Marker(0));
        Assert.Equal(4219, TutorialLvz.Marker(9));
        Assert.Throws<ArgumentOutOfRangeException>(() => TutorialLvz.Marker(10));
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        Assert.Equal(["beacon", "target", "base", "flag", "safe", "ball", "home"], s.Spots.Keys);
        Assert.Equal((short)4210, TutorialLvz.MarkerOf(s, "beacon"));
        Assert.Equal((short)4213, TutorialLvz.MarkerOf(s, "flag"));
        Assert.Equal((short)4215, TutorialLvz.MarkerOf(s, "ball"));
        Assert.Null(TutorialLvz.MarkerOf(s, "nowhere"));
    }

    [Theory]
    [InlineData(HudPart.Radar, 4320)] [InlineData(HudPart.Energy, 4321)] [InlineData(HudPart.StatBox, 4322)]
    [InlineData(HudPart.Items, 4323)] [InlineData(HudPart.Chat, 4324)]
    public void Pointers_4320To4324(HudPart part, short id) => Assert.Equal(id, TutorialLvz.Pointer(part));

    [Fact] public void Objectives_6000PlusTheIndexAmongStepsWithOne()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        var ids = s.Steps.Select(st => st.Id).ToList();
        Assert.Null(TutorialLvz.ObjectiveIndex(s, ids.IndexOf("hello")));
        Assert.Equal(0, TutorialLvz.ObjectiveIndex(s, ids.IndexOf("turn")));
        Assert.Equal(1, TutorialLvz.ObjectiveIndex(s, ids.IndexOf("fly")));
        Assert.Null(TutorialLvz.ObjectiveIndex(s, ids.IndexOf("energy")));
        Assert.Equal(2, TutorialLvz.ObjectiveIndex(s, ids.IndexOf("shoot")));
        var withObjective = s.Steps.Count(st => st.Objective is not null);
        Assert.Equal(withObjective - 1, TutorialLvz.ObjectiveIndex(s, ids.IndexOf("end")));
        Assert.Null(TutorialLvz.ObjectiveIndex(s, 99));
        Assert.Equal(6000, TutorialLvz.Objective(0));
        Assert.Equal(6007, TutorialLvz.Objective(7));
    }

    [Fact] public void CountdownDigits_4400To4410()
    {
        Assert.Equal(Enumerable.Range(4400, 11).Select(i => (short)i), TutorialLvz.AllCountdownDigits);
        Assert.Equal(4400, TutorialLvz.CountdownDigit(0));
        Assert.Equal(4410, TutorialLvz.CountdownDigit(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => TutorialLvz.CountdownDigit(11));
    }

    [Fact] public void NoNewIdIn2000To2999() =>
        Assert.All(TutorialLvz.AllArrows.Concat(TutorialLvz.AllPointers).Concat(TutorialLvz.AllCountdownDigits)
            .Concat(Enumerable.Range(0, 10).Select(TutorialLvz.Marker)).Append(TutorialLvz.Objective(0)), id => Assert.False(id is >= 2000 and <= 2999));
}

public class TutorialDestinationTests
{
    [Fact] public void Replay_GoesBackToOrigin() =>
        Assert.Equal(("duel", false), TutorialDestination.Pick([("0", 9)], "duel", replay: true));

    [Fact] public void Replay_WithoutOrigin_PicksLikeANewcomer() =>
        Assert.Equal(("0", false), TutorialDestination.Pick([("0", 9)], null, replay: true));

    [Fact] public void Newcomer_MostRealPilots() =>
        Assert.Equal(("duel", false), TutorialDestination.Pick([("0", 2), ("duel", 5), ("big", 3)], "0", replay: false));

    [Fact] public void Newcomer_IgnoresOrigin() =>
        Assert.Equal(("big", false), TutorialDestination.Pick([("big", 3)], "duel", replay: false));

    [Fact] public void Tie_PublicFirst_ThenName()
    {
        Assert.Equal(("1", false), TutorialDestination.Pick([("alpha", 4), ("1", 4), ("2", 4)], null, false));
        Assert.Equal(("alpha", false), TutorialDestination.Pick([("beta", 4), ("alpha", 4)], null, false));
        Assert.Equal(("2", false), TutorialDestination.Pick([("10", 4), ("2", 4)], null, false));
    }

    [Fact] public void PrivateAndTutorialArenas_AreNotDestinations() =>
        Assert.Equal(("0", true), TutorialDestination.Pick([("#secret", 9), ("#training1", 1), ("#training", 1)], null, false));

    [Fact] public void NobodyOn_MainPublicArena() =>
        Assert.Equal((TutorialDestination.MainPublicArena, true), TutorialDestination.Pick([("0", 0), ("duel", 0)], null, false));

    [Fact] public void MainPublicArena_IsPublicZero() => Assert.Equal("0", TutorialDestination.MainPublicArena);

    [Fact] public void Offline() => Assert.Equal("~tut~ offline", TutorialHint.Offline());

    [Theory][InlineData("offline", true)][InlineData(" OFFLINE ", true)][InlineData("", false)][InlineData("offlinex", false)]
    public void ClientCanTrainOffline(string parameters, bool expected) => Assert.Equal(expected, TutorialHint.ClientCanTrainOffline(parameters));
}
