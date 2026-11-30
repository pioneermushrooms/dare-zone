using Dare.Arenas.Core.Scripting;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Tests;

public class ScriptSandboxTests
{
    private static DynValue Run(string code)
    {
        var b = new ScriptBudget();
        var s = ScriptSandbox.Create(b);
        b.Begin();
        return s.DoString(code);
    }

    [Theory]
    [InlineData("io")] [InlineData("os")] [InlineData("debug")] [InlineData("package")] [InlineData("require")]
    [InlineData("load")] [InlineData("loadstring")] [InlineData("dofile")] [InlineData("coroutine")] [InlineData("dynamic")]
    [InlineData("json")] [InlineData("collectgarbage")] [InlineData("getmetatable")] [InlineData("rawset")] [InlineData("print")]
    [InlineData("_MOONSHARP")] [InlineData("string.dump")]
    public void Sandbox_hides(string name) => Assert.True(Run($"return {name} == nil").Boolean);

    [Theory]
    [InlineData("while true do end")] [InlineData("::a:: goto a")] [InlineData("local function f() return f() end return f()")]
    [InlineData("local function f(n) return 1 + f(n+1) end return f(1)")]
    [InlineData("while true do pcall(function() while true do end end) end")]
    [InlineData("local t={3,2,1} table.sort(t, function(a,b) while true do end end)")]
    [InlineData("return (('abc'):gsub('.', function() while true do end end))")]
    [InlineData("local t = setmetatable({}, {__index=function() while true do end end}) return t.x")]
    public void Budget_stops_every_loop(string code)
    {
        var ex = Assert.Throws<ScriptBudgetException>(() => Run(code));
        Assert.Contains("too many steps", ex.Message);
    }

    [Fact]
    public void Budget_stops_growth() => Assert.Contains("allocated", Assert.Throws<ScriptBudgetException>(() =>
        Run("local s=('x'):rep(1024) for i=1,40 do s=s..s end")).Message);

    [Fact]
    public void Script_still_works_after_a_stop()
    {
        var b = new ScriptBudget();
        var s = ScriptSandbox.Create(b);
        b.Begin();
        s.DoString("count=0 function spin() count=count+1 while true do end end function ok() return count end");
        for (int i = 1; i <= 3; i++)
        {
            b.Begin();
            Assert.Throws<ScriptBudgetException>(() => s.Call(s.Globals.Get("spin")));
            b.Begin();
            Assert.Equal(i, s.Call(s.Globals.Get("ok")).Number);
        }
    }

    [Fact]
    public void Setmetatable_cannot_replace_a_protected_metatable() =>
        Assert.False(Run("local t = setmetatable({}, {__metatable='locked'}) return pcall(setmetatable, t, {})").Tuple[0].Boolean);
}
