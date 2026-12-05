namespace Dare.Arenas.Tests;

public class GroupDefTests
{
    private static string[] Caps(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dare.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllLines(Path.Combine(dir.FullName, "deploy", "groupdef.dir", file))
            .Select(line => line.Trim())
            .Where(line => line.Length != 0 && !line.StartsWith(';'))
            .ToArray();
    }

    /// <summary>
    /// Global staff keep their own group in an arena they own, so they get the owner commands
    /// from arenastaff. An owner command missing there is silently refused for staff owners
    /// (that is how ?bots did nothing for them).
    /// </summary>
    [Fact]
    public void staff_get_every_owner_command()
    {
        var missing = Caps("arenaowner").Where(cap => cap.StartsWith("cmd_", StringComparison.Ordinal))
            .Except(Caps("arenastaff")).ToArray();
        Assert.Empty(missing);
    }

    /// <summary>The zone-wide PublicScripts switch (?publicscripts) is staff's (smod and up), like ?scriptinfo (ADR 6).</summary>
    [Fact]
    public void staff_admins_get_the_public_scripts_switch()
    {
        Assert.Contains("cmd_publicscripts", Caps("arenaadmin"));
        Assert.DoesNotContain("cmd_publicscripts", Caps("arenaowner"));
        Assert.DoesNotContain("cmd_publicscripts", Caps("arenastaff"));
        Assert.Contains("cmd_scriptrestore", Caps("arenaadmin")); // restoring a kept copy of saved data is staff's
        Assert.DoesNotContain("cmd_scriptrestore", Caps("arenaowner"));
        Assert.DoesNotContain("cmd_scriptrestore", Caps("arenastaff"));
    }

    /// <summary>
    /// The zone puts its bots in [arenabot] on arena entry; excludepopulation keeps them out of the
    /// zone's own player count (ping, zone list, directory), so nothing else has to subtract them.
    /// </summary>
    [Fact]
    public void bots_are_left_out_of_population()
    {
        Assert.Contains("excludepopulation", Caps("arenabot"));
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dare.sln"))) dir = dir.Parent;
        var sections = File.ReadAllLines(Path.Combine(dir!.FullName, "deploy", "groupdef-sections.conf")).Select(l => l.Trim()).ToList();
        int at = sections.IndexOf("[arenabot]");
        Assert.True(at >= 0, "[arenabot] section missing");
        var body = sections.Skip(at + 1).TakeWhile(l => !l.StartsWith('[')).ToList();
        Assert.Contains("#include groupdef.dir/default", body);
        Assert.Contains("#include groupdef.dir/arenabot", body);
    }

    /// <summary>Anyone may ask ?bots which pilots here are bots; the command itself keeps management to owners.</summary>
    [Fact]
    public void every_player_can_ask_which_pilots_are_bots()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dare.sln"))) dir = dir.Parent;
        var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "deploy", "default-caps.txt")).Select(l => l.Trim());
        Assert.Contains("cmd_bots", lines);
    }

    /// <summary>
    /// The settings editor is Dare.Arenas' own ?quickfix, open to every player and checking the arena
    /// role itself; "changesettings" (any arena-scope setting outside owned arenas) stays staff-only.
    /// </summary>
    [Fact]
    public void every_player_may_ask_for_the_settings_editor_but_owners_never_get_changesettings()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dare.sln"))) dir = dir.Parent;
        var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "deploy", "default-caps.txt")).Select(l => l.Trim()).ToList();
        Assert.Contains("cmd_quickfix", lines);
        Assert.Contains("cmd_getsettings", lines);
        Assert.Contains("cmd_settingseditor", lines);
        Assert.DoesNotContain("changesettings", lines);
        foreach (var file in new[] { "arenaowner", "arenamod", "arenacaps", "arenastaff" })
            Assert.DoesNotContain("changesettings", Caps(file));
    }

    /// <summary>The tutorial's own commands are every player's (guests too); its counts are staff-only.</summary>
    [Fact]
    public void every_player_can_play_the_tutorial_and_staff_see_its_counts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Dare.sln"))) dir = dir.Parent;
        var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "deploy", "default-caps.txt")).Select(l => l.Trim()).ToList();
        foreach (var cap in new[] { "cmd_tutorial", "cmd_skip", "cmd_leave", "cmd_tutorialclient" })
            Assert.Contains(cap, lines);
        Assert.DoesNotContain("cmd_tutorialstats", lines);
        Assert.Contains("cmd_tutorialstats", Caps("arenastaff"));
    }
}
