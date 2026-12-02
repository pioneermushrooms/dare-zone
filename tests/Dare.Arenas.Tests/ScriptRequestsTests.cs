using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

public class ScriptRequestsTests
{
    [Theory]
    [InlineData("foo", "#foo")]
    [InlineData("#foo", "#foo")]
    [InlineData("  #foo ", "#foo")]
    public void draft_name_accepts_either_form(string input, string expected) => Assert.Equal(expected, ScriptRequests.DraftName(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#")]
    [InlineData("a/b")]
    [InlineData("..")]
    [InlineData("a b")]
    [InlineData("##x")]
    public void draft_name_refuses_the_rest(string? input) => Assert.Null(ScriptRequests.DraftName(input));

    [Fact]
    public void source_problems()
    {
        Assert.Null(ScriptRequests.SourceProblem(""));
        Assert.Null(ScriptRequests.SourceProblem("log('x')"));
        Assert.NotNull(ScriptRequests.SourceProblem(null));
        Assert.NotNull(ScriptRequests.SourceProblem(new string('a', 64 * 1024 + 1)));
        Assert.NotNull(ScriptRequests.SourceProblem("a\0b"));
        Assert.Null(ScriptRequests.SourceProblem(new string('a', 64 * 1024)));
    }

    [Fact]
    public void error_line_is_read_from_the_message()
    {
        Assert.Equal(12, ScriptRequests.ErrorLine("game.lua line 12: unexpected symbol"));
        Assert.Null(ScriptRequests.ErrorLine("game.lua: boom"));
        Assert.Null(ScriptRequests.ErrorLine(null));
    }

    [Fact]
    public void check_accepts_a_good_script()
    {
        var r = ScriptRequests.Check("on('pilot.killed', function(e) message('hi') end)\nevery(10, function() text('clock', 'x') end)");
        Assert.True(r.Ok);
        Assert.Null(r.Message);
    }

    [Fact]
    public void check_reports_a_syntax_error_with_its_line()
    {
        var r = ScriptRequests.Check("local a = 1\nlocal b = = 2\n");
        Assert.False(r.Ok);
        Assert.Equal(2, r.Line);
        Assert.StartsWith("game.lua line 2:", r.Message);
    }

    [Fact]
    public void check_reports_a_top_level_runtime_error()
    {
        var r = ScriptRequests.Check("\n\nerror('nope')");
        Assert.False(r.Ok);
        Assert.Equal(3, r.Line);
    }

    [Fact]
    public void check_stops_a_top_level_endless_loop_and_top_level_calls_do_nothing_outside()
    {
        var loop = ScriptRequests.Check("while true do end");
        Assert.False(loop.Ok);
        var calls = ScriptRequests.Check("message('x') announce('y') score(1, 5) win(1, 'z') end_round() local d = top('k', 3)");
        Assert.True(calls.Ok, calls.Message);
    }
}
