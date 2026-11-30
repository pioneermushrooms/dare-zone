using Dare.Arenas.Core.Scripting;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Tests;

public class ScriptValuesTests
{
    private static Script NewScript()
    {
        var b = new ScriptBudget();
        var s = ScriptSandbox.Create(b);
        b.Begin();
        return s;
    }

    [Theory]
    [InlineData("return {credits=5, unlocks={'a','b'}, vip=true}", "{\"credits\":5,\"unlocks\":[\"a\",\"b\"],\"vip\":true}")]
    [InlineData("return {}", "{}")]
    public void To_json(string lua, string json)
    {
        var s = NewScript();
        Assert.True(ScriptValues.TryToJson(s.DoString(lua), ScriptValues.MaxArenaBytes, out var got, out var err), err);
        Assert.Equal(json, got);
    }

    [Theory]
    [InlineData("return {f=function() end}", "function")]
    [InlineData("local t={} t.t=t return t", "loop")]
    [InlineData("return {x=0/0}", "number")]
    [InlineData("return {x=1/0}", "number")]
    [InlineData("return {1,2,x=3}", "mixed")]
    [InlineData("return {[1]=1,[3]=3}", "mixed")]
    public void Refuses(string lua, string word)
    {
        var s = NewScript();
        Assert.False(ScriptValues.TryToJson(s.DoString(lua), ScriptValues.MaxArenaBytes, out _, out var err));
        Assert.Contains(word, err);
    }

    [Fact]
    public void Over_the_cap_is_refused()
    {
        var s = NewScript();
        Assert.False(ScriptValues.TryToJson(s.DoString("return {s=('x'):rep(5000)}"), ScriptValues.MaxPilotBytes, out _, out var err));
        Assert.Contains("4 KB", err);
    }

    [Theory]
    [InlineData("return {credits=5, unlocks={'a','b'}, vip=true, n={x=1.5}}")]
    [InlineData("return {}")]
    public void Round_trips(string lua)
    {
        var s = NewScript();
        var v = s.DoString(lua);
        Assert.True(ScriptValues.TryToJson(v, ScriptValues.MaxArenaBytes, out var json, out _));
        var back = ScriptValues.FromJson(s, json);
        Assert.True(ScriptValues.TryToJson(back, ScriptValues.MaxArenaBytes, out var json2, out _));
        Assert.Equal(json, json2);
        Assert.Equal(v.Table.Keys.Count(), back.Table.Keys.Count());
    }

    [Fact]
    public void From_json_of_nothing_is_an_empty_table()
    {
        var s = NewScript();
        Assert.Empty(ScriptValues.FromJson(s, null).Table.Keys);
        Assert.Empty(ScriptValues.FromJson(s, "").Table.Keys);
    }
}
