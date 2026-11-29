using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

public class TutorialRunTests
{
    private static readonly CastLine Target = new("target", "in", "idle");
    private static readonly CastLine Swarm = new("swarm", "in", "chase");
    private static readonly CastLine Mate = new("teammate", "spec", "follow");

    private static TutorialLine L(int i) => new(i, $"line {i}");

    private static TutorialStep Step(string id, int act, TutorialCheck check, int pause = 0, int lines = 1,
        HudPart[]? reveal = null, string[]? grant = null, bool engineOff = false, CastLine[]? cast = null, CastLine[]? lean = null) =>
        new(id, act, Enumerable.Range(0, lines).Select(L).ToList(), reveal ?? [], grant ?? [], engineOff, check, pause, cast ?? [], lean ?? []);

    private static TutorialScript Script(params TutorialStep[] steps) =>
        new("Vex", new Dictionary<string, string>(), steps, []);

    private static TutorialScript FourSteps() => Script(
        Step("turn", 1, new(CheckKind.Rotate), lines: 2, reveal: [HudPart.Radar], grant: ["Gun"], engineOff: true, cast: [Target], lean: [Mate]),
        Step("shoot", 1, new(CheckKind.Weapon, Weapon: "bullet")),
        Step("kills", 2, new(CheckKind.Kills, Count: 3, OrAfterSeconds: 20)),
        Step("rest", 2, new(CheckKind.None), pause: 5));

    private sealed class Clock { public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); public void Add(int s) => Now = Now.AddSeconds(s); }

    private static (TutorialRun Run, Clock Clock) Run(TutorialScript? s = null, bool lean = false, int startStep = 0)
    {
        var clock = new Clock();
        return (new TutorialRun(s ?? FourSteps(), () => clock.Now, lean, startStep), clock);
    }

    private static (TutorialRun Run, Clock Clock) Started(TutorialScript? s = null, bool lean = false, int startStep = 0)
    {
        var r = Run(s, lean, startStep);
        r.Run.Start();
        return r;
    }

    private static void Turn(TutorialRun run)
    {
        for (var r = 0; r < 40; r += 5) run.Handle(new Rotated(r));
        run.Handle(new Rotated(0));
    }

    [Fact] public void Start_SaysFirstLines_WithStepCount()
    {
        var fx = Run().Run.Start();
        Assert.Equal(2, fx.OfType<Say>().Count());
        Assert.All(fx.OfType<Say>(), s => { Assert.Equal(1, s.Step); Assert.Equal(4, s.Of); });
    }

    [Fact] public void RotateStep_NeedsAFullTurn()
    {
        var (run, _) = Started();
        for (var r = 0; r < 20; r += 5) run.Handle(new Rotated(r));
        Assert.Equal(0, run.StepIndex);
        Turn(run);
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void RotateStep_CountsEitherDirection_AcrossTheWrap()
    {
        var (run, _) = Started();
        for (var r = 35; r > 35 - 40; r -= 5) run.Handle(new Rotated(((r % 40) + 40) % 40));
        Assert.Equal(0, run.StepIndex); // 35 steps of turning so far
        run.Handle(new Rotated(35));
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void RotateStep_FirstRotationOnlySetsBaseline()
    {
        var (run, _) = Started();
        run.Handle(new Rotated(30));
        run.Handle(new Rotated(30));
        Assert.Equal(0, run.StepIndex);
    }

    [Fact] public void WeaponStep_IgnoresOtherWeapons()
    {
        var (run, _) = Started(startStep: 1);
        run.Handle(new Fired("bomb"));
        Assert.Equal(1, run.StepIndex);
        run.Handle(new Fired("bullet"));
        Assert.Equal(2, run.StepIndex);
    }

    [Fact] public void KillsStep_AdvancesAtCount_AnyRole()
    {
        var (run, _) = Started(startStep: 2);
        run.Handle(new Killed("swarm")); run.Handle(new Killed("target"));
        Assert.Equal(2, run.StepIndex);
        run.Handle(new Killed("swarm"));
        Assert.Equal(3, run.StepIndex);
    }

    [Fact] public void KillsStep_AdvancesOnTimerWithoutKills()
    {
        var (run, clock) = Started(startStep: 2);
        clock.Add(19); run.Handle(new Tick());
        Assert.Equal(2, run.StepIndex);
        clock.Add(2); run.Handle(new Tick());
        Assert.Equal(3, run.StepIndex);
    }

    [Fact] public void KillAll_Lean_NeedsOneKill()
    {
        var s = Script(Step("k", 1, new(CheckKind.KillAll), cast: [Swarm, Swarm, Swarm], lean: [Swarm]), Step("n", 1, new(CheckKind.None)));
        var (run, _) = Started(s, lean: true);
        run.Handle(new Killed("swarm"));
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void KillAll_Full_NeedsEverySwarmBot()
    {
        var s = Script(Step("k", 1, new(CheckKind.KillAll), cast: [Target, Swarm, Swarm, Swarm, Swarm, Swarm]), Step("n", 1, new(CheckKind.None)));
        var (run, _) = Started(s);
        for (var i = 0; i < 4; i++) run.Handle(new Killed("swarm"));
        run.Handle(new Killed("target"));
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Killed("swarm"));
        Assert.Equal(1, run.StepIndex);
    }

    // A run whose bot names ran short places fewer bots than the script wants: the swarm checks follow the bots placed.
    [Fact] public void KillAll_Full_NeedsOnlyTheSwarmBotsPlaced()
    {
        var s = Script(Step("k", 1, new(CheckKind.KillAll), cast: [Target, Swarm, Swarm, Swarm, Swarm, Swarm]), Step("n", 1, new(CheckKind.None)));
        var run = new TutorialRun(s, () => DateTimeOffset.UnixEpoch, false, placed: [Target, Swarm, Swarm]);
        run.Start();
        run.Handle(new Killed("swarm"));
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Killed("swarm"));
        Assert.Equal(1, run.StepIndex);
    }

    // With no bot to shoot, a kill step moves on by itself once its lines have shown (the zone ticks only then).
    [Theory]
    [InlineData(CheckKind.KillAll)]
    [InlineData(CheckKind.Kills)]
    public void KillStep_NoBotsPlaced_MovesOnAtTheNextTick(CheckKind kind)
    {
        var s = Script(Step("k", 1, new(kind, Count: 1), cast: [Target, Swarm], lean: [Swarm]), Step("n", 1, new(CheckKind.Rotate)));
        foreach (var lean in new[] { false, true })
        {
            var run = new TutorialRun(s, () => DateTimeOffset.UnixEpoch, lean, placed: []);
            run.Start();
            run.Handle(new Fired("bullet"));
            Assert.Equal(0, run.StepIndex);
            run.Handle(new Tick());
            Assert.Equal(1, run.StepIndex);
        }
    }

    [Fact] public void KillStep_BotsPlaced_DoesNotMoveOnByItself()
    {
        var s = Script(Step("k", 1, new(CheckKind.Kills, Count: 1), cast: [Target], lean: [Target]), Step("n", 1, new(CheckKind.Rotate)));
        var run = new TutorialRun(s, () => DateTimeOffset.UnixEpoch, true, placed: [Target]);
        run.Start();
        run.Handle(new Tick());
        Assert.Equal(0, run.StepIndex);
    }

    [Fact] public void PauseStep_AdvancesAfterPause()
    {
        var (run, clock) = Started(startStep: 3);
        clock.Add(4); run.Handle(new Tick());
        Assert.False(run.Done);
        clock.Add(1); run.Handle(new Tick());
        Assert.True(run.Done);
    }

    [Fact] public void PauseZero_AdvancesOnNextTick()
    {
        var s = Script(Step("a", 1, new(CheckKind.None)), Step("b", 1, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Tick());
        Assert.Equal(1, run.StepIndex);
    }

    [Theory]
    [InlineData(CheckKind.SafeZone)] [InlineData(CheckKind.Green)] [InlineData(CheckKind.PublicChat)]
    [InlineData(CheckKind.ShipChange)] [InlineData(CheckKind.Flag)] [InlineData(CheckKind.BallGoal)]
    public void EventChecks_AdvanceOnTheirOwnEventOnly(CheckKind kind)
    {
        TutorialEvent mine = kind switch
        {
            CheckKind.SafeZone => new EnteredSafe(), CheckKind.Green => new PickedGreen(), CheckKind.PublicChat => new SaidPublic(),
            CheckKind.ShipChange => new ChangedShip(3), CheckKind.Flag => new GotFlag(), _ => new ScoredGoal(),
        };
        var s = Script(Step("a", 1, new(kind)), Step("b", 1, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        foreach (TutorialEvent other in new TutorialEvent[] { new EnteredSafe(), new PickedGreen(), new SaidPublic(), new ChangedShip(3), new GotFlag(), new ScoredGoal(), new Tick() })
            if (other.GetType() != mine.GetType()) run.Handle(other);
        Assert.Equal(0, run.StepIndex);
        run.Handle(mine);
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void ReachStep_AdvancesWithinRadiusTiles()
    {
        var s = Script(Step("r", 1, new(CheckKind.Reach, X: 100, Y: 100, Radius: 5)), Step("n", 1, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        run.Handle(new Moved(106, 100));
        run.Handle(new Moved(104, 104)); // 5.66 away
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Moved(103, 103)); // 4.24 away
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void Advance_EmitsRevealGrantEngineCastThenLines()
    {
        var fx = Run().Run.Start();
        Assert.Equal(new[] { typeof(RevealPart), typeof(Grant), typeof(EngineOff), typeof(SetCast), typeof(ShowObjective), typeof(SetWaypoint), typeof(Say), typeof(Say) },
            fx.Select(f => f.GetType()));
        Assert.Equal(HudPart.Radar, ((RevealPart)fx[0]).Part);
        Assert.Equal("Gun", ((Grant)fx[1]).Prize);
    }

    [Fact] public void Advance_EmitsEngineOn_WhenStepIsNotEngineOff_AndSetCastEveryStep()
    {
        var (run, _) = Started();
        var fx = run.Handle(new Skip());
        Assert.Contains(fx, e => e is EngineOn);
        Assert.DoesNotContain(fx, e => e is EngineOff);
        Assert.Empty(((SetCast)fx.Single(e => e is SetCast)).Cast);
    }

    [Fact] public void Lean_UsesLeanCast()
    {
        Assert.Equal(new[] { Mate }, ((SetCast)Run(lean: true).Run.Start().Single(e => e is SetCast)).Cast);
        Assert.Equal(new[] { Target }, ((SetCast)Run().Run.Start().Single(e => e is SetCast)).Cast);
    }

    [Fact] public void NoProgress_For60s_ShowsSkipPromptOnce_ThenEvery60s()
    {
        var (run, clock) = Started();
        clock.Add(59); Assert.Empty(run.Handle(new Tick()));
        clock.Add(1); Assert.Single(run.Handle(new Tick()), e => e is ShowSkipPrompt);
        clock.Add(30); Assert.Empty(run.Handle(new Tick()));
        clock.Add(30); Assert.Single(run.Handle(new Tick()), e => e is ShowSkipPrompt);
    }

    [Fact] public void SkipPromptTimer_RestartsOnEveryStep()
    {
        var (run, clock) = Started();
        clock.Add(50); run.Handle(new Skip());
        clock.Add(50); Assert.Empty(run.Handle(new Tick()));
        clock.Add(10); Assert.Single(run.Handle(new Tick()), e => e is ShowSkipPrompt);
    }

    [Fact] public void Skip_AlwaysAdvances()
    {
        var s = Script(
            Step("rot", 1, new(CheckKind.Rotate)), Step("wpn", 1, new(CheckKind.Weapon, Weapon: "mine")), Step("ka", 1, new(CheckKind.KillAll)),
            Step("k", 1, new(CheckKind.Kills, Count: 2)), Step("none", 1, new(CheckKind.None), pause: 99), Step("flag", 1, new(CheckKind.Flag)));
        var (run, _) = Started(s);
        for (var i = 1; i <= 5; i++) { run.Handle(new Skip()); Assert.Equal(i, run.StepIndex); }
    }

    [Fact] public void Death_DoesNotResetStep()
    {
        var (run, _) = Started(startStep: 1);
        run.Handle(new Died());
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void LastStep_EmitsFinished_AndDone_ThenIgnoresEverything()
    {
        var (run, clock) = Started(startStep: 3);
        clock.Add(5);
        var fx = run.Handle(new Tick());
        Assert.Contains(fx, e => e is Finished);
        Assert.True(run.Done);
        clock.Add(500);
        Assert.Empty(run.Handle(new Tick()));
        Assert.Empty(run.Handle(new Skip()));
    }

    [Fact] public void Skip_OnLastStep_Finishes()
    {
        var (run, _) = Started(startStep: 3);
        Assert.Contains(run.Handle(new Skip()), e => e is Finished);
        Assert.True(run.Done);
    }

    [Fact] public void StartAtAct_BeginsAtThatActsFirstStep()
    {
        var s = FourSteps();
        Assert.Equal(2, TutorialRun.FirstStepOfAct(s, 2));
        var (run, _) = (new TutorialRun(s, () => DateTimeOffset.UnixEpoch, false, TutorialRun.FirstStepOfAct(s, 2)), 0);
        var fx = run.Start();
        Assert.Equal(2, run.StepIndex);
        Assert.All(fx.OfType<Say>(), say => Assert.Equal(3, say.Step));
        Assert.Equal(2, run.ActOf(run.StepIndex));
    }

    [Fact] public void FirstStepOfAct_IsMinusOne_WhenNoSuchAct() => Assert.Equal(-1, TutorialRun.FirstStepOfAct(FourSteps(), 9));

    [Fact] public void ActGrants_TheActsGrantsUpToTheStep_NotLaterOnesOrOtherActs()
    {
        var s = Script(
            Step("a", 1, new(CheckKind.None), grant: ["Gun"]),
            Step("b", 2, new(CheckKind.None), grant: ["Shield", "Repel"]),
            Step("c", 2, new(CheckKind.None)),
            Step("d", 2, new(CheckKind.None), grant: ["Super"]),
            Step("e", 3, new(CheckKind.None), grant: ["Thor"]));
        Assert.Equal(["Shield", "Repel"], TutorialRun.ActGrants(s, 2));
        Assert.Equal(["Shield", "Repel", "Super"], TutorialRun.ActGrants(s, 3));
        Assert.Equal(["Gun"], TutorialRun.ActGrants(s, 0));
        Assert.Equal(["Thor"], TutorialRun.ActGrants(s, 4));
        Assert.Empty(TutorialRun.ActGrants(s, 9));
    }

    [Fact] public void ActGrants_ShippedScript_NoneAfterTheFight()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        Assert.Empty(TutorialRun.ActGrants(s, s.Steps.ToList().FindIndex(x => x.Id == "flag")));
    }

    [Fact] public void ActGrants_ShippedScript_RepelStepStillHasRepel()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        var repel = s.Steps.ToList().FindIndex(x => x.Id == "repel");
        Assert.Contains("Repel", TutorialRun.ActGrants(s, repel));
        Assert.Contains("Shield", TutorialRun.ActGrants(s, repel));
    }

    [Fact] public void Enter_WarpsThePlayer_OnlyForAStepWithWarpPlayer()
    {
        var s = Script(Step("a", 1, new(CheckKind.None)) with { WarpPlayer = new TileSpot(460, 462) }, Step("b", 1, new(CheckKind.None)));
        var (run, _) = Run(s);
        Assert.Equal(new TileSpot(460, 462), Assert.Single(run.Start().OfType<Warp>()).To);
        Assert.Empty(run.Handle(new Skip()).OfType<Warp>());
    }

    [Fact] public void FightEnd_RevokesTheFightsRepels_OnceAndNoWarp()
    {
        var s = Script(Step("a", 2, new(CheckKind.Rotate)), Step("fight", 2, new(CheckKind.Rotate), engineOff: true, grant: ["Shield", "Repel"]),
            Step("more", 2, new(CheckKind.Rotate), engineOff: true, grant: ["Super", "Repel"]),
            Step("flag", 2, new(CheckKind.Rotate)), Step("next", 3, new(CheckKind.Rotate)));
        var (run, _) = Run(s);
        Assert.Single(run.Start().OfType<EngineOn>());
        Assert.Empty(run.Handle(new Skip()).OfType<Revoke>());
        Assert.Empty(run.Handle(new Skip()).OfType<Revoke>());
        var fx = run.Handle(new Skip());
        Assert.Single(fx.OfType<EngineOn>());
        // only the Repels: a negative Super or Shield gives them in the Dare client; they run out by themselves
        Assert.Equal([new Revoke("Repel", 2)], fx.OfType<Revoke>());
        Assert.Empty(fx.OfType<Warp>());
        Assert.Empty(run.Handle(new Skip()).OfType<Revoke>());
        // a respawn after the fight gives none of them back
        Assert.Empty(TutorialRun.ActGrants(s, 3));
        Assert.Equal(["Shield", "Repel", "Super", "Repel"], TutorialRun.ActGrants(s, 2));
    }

    [Fact] public void ShippedScript_TheFlagStepEndsTheShutdown_AndTakesOnlyTheRepel()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        var flag = s.Steps.ToList().FindIndex(x => x.Id == "flag");
        var run = new TutorialRun(s, () => DateTimeOffset.UnixEpoch, false, flag - 1);
        run.Start();
        var fx = run.Handle(new Skip());
        Assert.Single(fx.OfType<EngineOn>());
        Assert.Equal([new Revoke("Repel", 1)], fx.OfType<Revoke>());
        Assert.Empty(fx.OfType<Warp>());
        Assert.Equal(flag, run.StepIndex);
    }

    // ---- FlagHome: bring the flag to a spot ----

    private static TutorialScript FlagHome() => Script(
        Step("flag", 2, new(CheckKind.FlagHome, X: 50, Y: 90, Radius: 5, Spot: "home")) with { Waypoint = "home" },
        Step("next", 3, new(CheckKind.Rotate))) with
    { Spots = new Dictionary<string, TileSpot> { ["flag"] = new(50, 10), ["home"] = new(50, 90) } };

    [Fact] public void FlagHome_WithoutTheFlag_PointsAtTheFlag_AndHomeDoesNothing()
    {
        var (run, _) = Run(FlagHome());
        Assert.Equal(new SetWaypoint("flag", new TileSpot(50, 10)), run.Start().OfType<SetWaypoint>().Single());
        run.Handle(new Moved(50, 90));
        Assert.Equal(0, run.StepIndex);
    }

    [Fact] public void FlagHome_CarryingTheFlagHome_MovesOn()
    {
        var (run, _) = Started(FlagHome());
        Assert.Equal([new SetWaypoint("home", new TileSpot(50, 90))], run.Handle(new GotFlag()));
        Assert.Empty(run.Handle(new GotFlag())); // already carried: nothing new
        run.Handle(new Moved(50, 80));
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Moved(52, 86)); // 4.5 away
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void FlagHome_LosingTheFlag_PointsBackAtIt()
    {
        var (run, _) = Started(FlagHome());
        run.Handle(new GotFlag());
        Assert.Equal([new SetWaypoint("flag", new TileSpot(50, 10))], run.Handle(new LostFlag()));
        run.Handle(new Moved(50, 90));
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Skip()); // Skip always works
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void FlagHome_DroppedFlag_PointsAtWhereItLies_ThenHomeOncePickedUp()
    {
        var (run, _) = Started(FlagHome());
        run.Handle(new GotFlag());
        run.Handle(new LostFlag());
        // dropped somewhere: the bare tile (no marker stands there), not the spawn spot
        Assert.Equal([new SetWaypoint(null, new TileSpot(30, 40))], run.Handle(new FlagOnMap(new TileSpot(30, 40))));
        Assert.Equal([new SetWaypoint("home", new TileSpot(50, 90))], run.Handle(new GotFlag()));
        // back at its spawn (a reset): the flag spot, with its marker
        Assert.Equal([new SetWaypoint("flag", new TileSpot(50, 10))], run.Handle(new FlagOnMap(new TileSpot(50, 10))));
    }

    [Fact] public void FlagHome_FlagDroppedBeforeTheStep_StartsPointingWhereItLies()
    {
        var s = Script(Step("before", 2, new(CheckKind.Rotate)), FlagHome().Steps[0], FlagHome().Steps[1]) with { Spots = FlagHome().Spots };
        var (run, _) = Started(s);
        Assert.Empty(run.Handle(new FlagOnMap(new TileSpot(20, 20)))); // not the flag step: nothing to point at yet
        Assert.Equal(new SetWaypoint(null, new TileSpot(20, 20)), run.Handle(new Skip()).OfType<SetWaypoint>().Single());
        run.Handle(new GotFlag());
        // picked up in an earlier step: where it lay is forgotten
        var (run2, _) = Started(s);
        run2.Handle(new FlagOnMap(new TileSpot(20, 20)));
        run2.Handle(new GotFlag());
        Assert.Equal(new SetWaypoint("flag", new TileSpot(50, 10)), run2.Handle(new Skip()).OfType<SetWaypoint>().Single());
    }

    [Fact] public void ShippedScript_FlagStep_BringsTheFlagHome()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        var flag = s.Steps.ToList().FindIndex(x => x.Id == "flag");
        var home = s.Spots["home"];
        var (run, _) = Started(s, startStep: flag);
        run.Handle(new Moved(home.X, home.Y));
        Assert.Equal(flag, run.StepIndex);
        run.Handle(new GotFlag());
        run.Handle(new Moved(home.X, home.Y));
        Assert.Equal(flag + 1, run.StepIndex);
    }

    // ---- Draft 3: objective, waypoint, point, bot line, countdown, warp on skip, energy ----

    private static readonly BotLine Hi = new("teammate", "Hey rookie");

    private static TutorialScript Guided() => new("Vex", new Dictionary<string, string>(), [
        Step("a", 1, new(CheckKind.None), lines: 2, reveal: [HudPart.Energy], grant: ["Gun"], engineOff: true, cast: [Mate]) with
        {
            WarpPlayer = new TileSpot(1, 2), Objective = "Do {gun}", Waypoint = "base", Point = HudPart.Energy, BotSay = Hi, CountdownSeconds = 10,
        },
        Step("b", 1, new(CheckKind.Rotate)),
        Step("c", 1, new(CheckKind.Rotate)) with { Objective = "Third" },
    ], []) { Spots = new Dictionary<string, TileSpot> { ["flag"] = new(5, 5), ["base"] = new(9, 8) } };

    [Fact] public void Enter_EffectOrder_WithEveryNewEffect()
    {
        var fx = Run(Guided()).Run.Start();
        Assert.Equal(new[]
        {
            typeof(RevealPart), typeof(Grant), typeof(EngineOff), typeof(SetCast), typeof(Warp), typeof(ShowObjective), typeof(SetWaypoint),
            typeof(PointAt), typeof(Say), typeof(Say), typeof(BotSays), typeof(Countdown),
        }, fx.Select(f => f.GetType()));
        Assert.Equal(new ShowObjective("Do {gun}", 0), fx.OfType<ShowObjective>().Single());
        Assert.Equal(new SetWaypoint("base", new TileSpot(9, 8)), fx.OfType<SetWaypoint>().Single());
        Assert.Equal(HudPart.Energy, fx.OfType<PointAt>().Single().Part);
        Assert.Equal(Hi, fx.OfType<BotSays>().Single().Line);
        Assert.Equal(10, fx.OfType<Countdown>().Single().Seconds);
    }

    [Fact] public void Enter_AStepWithoutObjectiveOrWaypoint_ClearsThem_AndHasNoPointBotLineOrCountdown()
    {
        var (run, _) = Started(Guided());
        var fx = run.Handle(new Skip());
        Assert.Equal(new ShowObjective(null, null), fx.OfType<ShowObjective>().Single());
        Assert.Equal(new SetWaypoint(null, null), fx.OfType<SetWaypoint>().Single());
        Assert.Empty(fx.OfType<PointAt>());
        Assert.Empty(fx.OfType<BotSays>());
        Assert.Empty(fx.OfType<Countdown>());
        // the objective index counts only the steps that have one
        Assert.Equal(new ShowObjective("Third", 1), run.Handle(new Skip()).OfType<ShowObjective>().Single());
    }

    [Fact] public void Completing_AStepWithABotReply_TheBotAnswersFirst_ThenTheNextStep()
    {
        var s = new TutorialScript("Vex", new Dictionary<string, string>(), [
            Step("chat", 3, new(CheckKind.PublicChat), cast: [Mate]) with { BotReply = Hi },
            Step("next", 3, new(CheckKind.Rotate)),
        ], []);
        var run = Run(s).Run;
        Assert.Empty(run.Start().OfType<BotSays>()); // nothing said before the player speaks
        var fx = run.Handle(new SaidPublic());
        Assert.Equal(1, run.StepIndex);
        Assert.IsType<BotSays>(fx[0]);
        Assert.Equal(Hi, ((BotSays)fx[0]).Line);
        Assert.Single(fx.OfType<BotSays>());
    }

    [Fact] public void Skipping_AStepWithABotReply_SaysNothing()
    {
        var s = new TutorialScript("Vex", new Dictionary<string, string>(), [
            Step("chat", 3, new(CheckKind.PublicChat), cast: [Mate]) with { BotReply = Hi },
            Step("next", 3, new(CheckKind.Rotate)),
        ], []);
        var (run, _) = Started(s);
        Assert.Empty(run.Handle(new Skip()).OfType<BotSays>());
    }

    [Fact] public void Skip_OfAStepWithWarpOnSkip_WarpsThereFirst()
    {
        var s = Script(Step("m", 2, new(CheckKind.Rotate)) with { WarpOnSkip = new TileSpot(450, 455) }, Step("n", 2, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        var fx = run.Handle(new Skip());
        Assert.Equal(new Warp(new TileSpot(450, 455)), fx[0]);
        Assert.Single(fx.OfType<Warp>());
        Assert.Equal(1, run.StepIndex);
        Assert.Empty(run.Handle(new Skip()).OfType<Warp>()); // n has none
    }

    [Fact] public void WarpOnSkip_NotUsedWhenTheStepIsDone()
    {
        var s = Script(Step("m", 2, new(CheckKind.Weapon, Weapon: "bomb")) with { WarpOnSkip = new TileSpot(450, 455) }, Step("n", 2, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        Assert.Empty(run.Handle(new Fired("bomb")).OfType<Warp>());
        Assert.Equal(1, run.StepIndex);
    }

    private static TutorialScript EnergyStep(int orAfter) =>
        Script(Step("e", 2, new(CheckKind.EnergyBelow, Count: 30, OrAfterSeconds: orAfter)), Step("n", 2, new(CheckKind.Rotate)));

    [Fact] public void EnergyBelow_DoneUnderThePercent()
    {
        var (run, _) = Started(EnergyStep(25));
        run.Handle(new EnergyRead(1200, 1200));
        run.Handle(new EnergyRead(360, 1200)); // exactly 30%: not under
        Assert.Equal(0, run.StepIndex);
        run.Handle(new EnergyRead(359, 1200));
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void EnergyBelow_UnknownMax_NeverCounts()
    {
        var (run, _) = Started(EnergyStep(25));
        run.Handle(new EnergyRead(0, 0));
        Assert.Equal(0, run.StepIndex);
    }

    [Fact] public void EnergyBelow_DoneOnTheTimer()
    {
        var (run, clock) = Started(EnergyStep(25));
        run.Handle(new EnergyRead(1000, 1200));
        clock.Add(24); run.Handle(new Tick());
        Assert.Equal(0, run.StepIndex);
        clock.Add(1); run.Handle(new Tick());
        Assert.Equal(1, run.StepIndex);
    }

    [Fact] public void EnergyBelow_NoTimer_MovesOnWhenNoEnergyArrives()
    {
        var (run, clock) = Started(EnergyStep(0));
        clock.Add(19); run.Handle(new Tick());
        Assert.Equal(0, run.StepIndex);
        clock.Add(1); run.Handle(new Tick());
        Assert.Equal(1, run.StepIndex);

        var (fed, fedClock) = Started(EnergyStep(0));
        fed.Handle(new EnergyRead(1000, 1200));
        fedClock.Add(60); fed.Handle(new Tick());
        Assert.Equal(0, fed.StepIndex); // readings come: it waits for the energy
    }

    [Fact] public void EnergyBelow_IgnoresOtherEvents()
    {
        var (run, _) = Started(EnergyStep(25));
        run.Handle(new Moved(1, 1)); run.Handle(new Fired("bullet")); run.Handle(new Killed("swarm"));
        Assert.Equal(0, run.StepIndex);
    }

    [Fact] public void KillAll_ABotKilledTwice_CountsOnce()
    {
        var s = Script(Step("k", 2, new(CheckKind.KillAll), cast: [Swarm, Swarm]), Step("n", 2, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        run.Handle(new Killed("swarm", 0));
        run.Handle(new Killed("swarm", 0));
        Assert.Equal(0, run.StepIndex);
        run.Handle(new Killed("swarm", 1));
        Assert.Equal(1, run.StepIndex);
    }

    // a swarm bot killed earlier in the act is out for good: the act's KillAll still counts it
    [Fact] public void KillAll_CountsSwarmBotsKilledEarlierInTheAct_NotInAnEarlierAct()
    {
        var s = Script(
            Step("a", 1, new(CheckKind.Rotate), cast: [Swarm, Swarm]),
            Step("b", 2, new(CheckKind.Rotate), cast: [Swarm, Swarm]),
            Step("k", 2, new(CheckKind.KillAll), cast: [Swarm, Swarm]),
            Step("n", 2, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        run.Handle(new Killed("swarm", 1)); // act 1: does not count in act 2
        run.Handle(new Skip());
        run.Handle(new Killed("swarm", 0));
        run.Handle(new Skip());
        Assert.Equal(2, run.StepIndex);
        run.Handle(new Killed("swarm", 0)); // the same bot again
        Assert.Equal(2, run.StepIndex);
        run.Handle(new Killed("swarm", 1)); // counts here though bot 1 was killed in act 1
        Assert.Equal(3, run.StepIndex);
    }

    [Fact] public void KillAll_EveryBotKilledEarlier_MovesOnAtTheNextEvent()
    {
        var s = Script(
            Step("b", 2, new(CheckKind.Rotate), cast: [Swarm]),
            Step("k", 2, new(CheckKind.KillAll), cast: [Swarm]),
            Step("n", 2, new(CheckKind.Rotate)));
        var (run, _) = Started(s);
        run.Handle(new Killed("swarm", 0));
        run.Handle(new Skip());
        run.Handle(new Tick());
        Assert.Equal(2, run.StepIndex);
    }
}

public class TutorialWaypointTests
{
    [Theory]
    [InlineData(0, -50, 0)] [InlineData(40, -40, 2)] [InlineData(50, 0, 4)] [InlineData(40, 40, 6)]
    [InlineData(0, 50, 8)] [InlineData(-40, 40, 10)] [InlineData(-50, 0, 12)] [InlineData(-40, -40, 14)]
    [InlineData(20, -50, 1)] [InlineData(50, -20, 3)] [InlineData(-20, 50, 9)] [InlineData(-20, -50, 15)]
    [InlineData(5, -50, 0)] [InlineData(-5, -50, 0)] [InlineData(50, -5, 4)]
    public void ArrowFor_SixteenDirections(int dx, int dy, int dir) =>
        Assert.Equal(dir, TutorialWaypoint.ArrowFor(new TileSpot(500, 500), new TileSpot(500 + dx, 500 + dy)));

    [Theory]
    [InlineData(0, 0)] [InlineData(20, 0)] [InlineData(0, -20)] [InlineData(14, 14)]
    public void ArrowFor_Near_IsNull(int dx, int dy) =>
        Assert.Null(TutorialWaypoint.ArrowFor(new TileSpot(500, 500), new TileSpot(500 + dx, 500 + dy)));

    [Fact] public void ArrowFor_JustPastTwentyTiles_Points() =>
        Assert.Equal(4, TutorialWaypoint.ArrowFor(new TileSpot(500, 500), new TileSpot(521, 500)));
}
