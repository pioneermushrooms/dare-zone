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
    [InlineData("loadsafe")] [InlineData("loadfile")] [InlineData("loadfilesafe")]
    [InlineData("rawget")] [InlineData("rawequal")] [InlineData("rawlen")]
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
    public void Setmetatable_cannot_replace_a_protected_metatable()
    {
        var r = Run("local t = setmetatable({}, {__metatable='locked', __index=function() return 'orig' end}) " +
                    "local ok = pcall(setmetatable, t, {__index=function() return 'new' end}) return ok, t.x").Tuple;
        Assert.False(r[0].Boolean);
        Assert.Equal("orig", r[1].String);
    }

    [Fact]
    public void Setmetatable_still_works_on_unprotected_tables() =>
        Assert.Equal("hi", Run("local t = setmetatable({}, {__index=function() return 'hi' end}) setmetatable(t, {__index=function() return 'hi' end}) return t.x").String);

    [Theory]
    [InlineData("local function f(n) return pcall(f, n+1) end return f(1)")]
    [InlineData("local function f(n) local t={1,2} table.sort(t, function(a,b) f(n+1) return a<b end) end f(1)")]
    [InlineData("local t t = setmetatable({}, {__index=function(_, k) return t[k] end}) return t.x")]
    [InlineData("local function f(n) return ('a'):gsub('a', function() return f(n+1) end) end return f(1)")]
    [InlineData("local t t = setmetatable({}, {__tostring=function() return tostring(t) end}) return tostring(t)")]
    public void Clr_reentrant_recursion_is_stopped_on_a_small_stack(string code)
    {
        Exception? caught = null;
        var th = new Thread(() =>
        {
            try { Run(code); }
            catch (Exception e) { caught = e; }
        }, 1024 * 1024);
        th.Start();
        th.Join();
        Assert.IsType<ScriptBudgetException>(caught);
    }

    [Fact]
    public void Stack_guard_alone_stops_sort_comparator_recursion()
    {
        // No step or allocation limit can fire here, so only the stack guard stands between this script and a process crash.
        Exception? caught = null;
        var th = new Thread(() =>
        {
            try
            {
                var b = new ScriptBudget(long.MaxValue, long.MaxValue);
                var s = ScriptSandbox.Create(b);
                b.Begin();
                s.DoString("local function f(n) local t={1,2} table.sort(t, function(a,b) f(n+1) return a<b end) end f(1)");
            }
            catch (Exception e) { caught = e; }
        }, 1024 * 1024);
        th.Start();
        th.Join();
        var ex = Assert.IsType<ScriptBudgetException>(caught);
        Assert.Contains("nested too deeply", ex.Message);
    }

    [Fact]
    public void A_call_after_a_too_deep_stop_runs_normally()
    {
        Exception? caught = null;
        double? after = null;
        var th = new Thread(() =>
        {
            var b = new ScriptBudget();
            var s = ScriptSandbox.Create(b);
            try
            {
                b.Begin();
                s.DoString("local function f(n) local t={1,2} table.sort(t, function(a,b) f(n+1) return a<b end) end f(1)");
            }
            catch (Exception e) { caught = e; }
            b.Begin();   // the next call starts clean
            after = s.DoString("return 1 + 1").Number;
        }, 1024 * 1024);
        th.Start();
        th.Join();
        Assert.Contains("nested too deeply", Assert.IsType<ScriptBudgetException>(caught).Message);
        Assert.Equal(2, after);
    }

    [Fact]
    public void Ordinary_deep_but_sane_recursion_is_not_tripped() =>
        Assert.Equal(50, Run("local function f(n) if n == 0 then return 0 end return 1 + f(n-1) end return f(50)").Number);
}
