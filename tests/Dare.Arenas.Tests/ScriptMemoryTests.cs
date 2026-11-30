using Dare.Arenas.Core.Scripting;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Tests;

public class ScriptMemoryTests
{
    private static Script New()
    {
        var b = new ScriptBudget(long.MaxValue, long.MaxValue);
        var s = ScriptSandbox.Create(b);
        b.Begin();
        return s;
    }

    [Fact]
    public void Counts_data_hidden_in_closures()
    {
        var s = New();
        s.DoString("local h={} function add(n) for i=1,n do h[#h+1]={name='p'..i} end end");
        var e0 = ScriptMemory.Estimate(s);
        s.DoString("add(5000)");
        Assert.True(ScriptMemory.Estimate(s) - e0 > 5000 * 100);
    }

    [Fact]
    public void Shared_tables_count_once()
    {
        var a = New();
        a.DoString("local t={} for i=1,1000 do t[i]=('x'):rep(100) end a=t b=t");
        var b = New();
        b.DoString("local t={} for i=1,1000 do t[i]=('x'):rep(100) end a=t b=false");
        var ea = ScriptMemory.Estimate(a);
        var eb = ScriptMemory.Estimate(b);
        Assert.Equal(eb, ea);
    }

    [Fact]
    public void Cycles_terminate()
    {
        var s = New();
        s.DoString("a={} a.self=a");
        Assert.True(ScriptMemory.Estimate(s) > 0);
    }

    [Fact]
    public void Extra_roots_are_counted()
    {
        var s = New();
        var f = s.DoString("local h={} for i=1,100 do h[i]={i} end return function() return h end");
        var e0 = ScriptMemory.Estimate(s);
        Assert.True(ScriptMemory.Estimate(s, new[] { f }) > e0);
    }
}
