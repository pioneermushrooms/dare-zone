using Dare.Arenas.Core.Scripting;
using MoonSharp.Interpreter;

namespace Dare.Arenas.Tests;

public class ScriptLibraryTests
{
    private static DynValue Run(string code)
    {
        var b = new ScriptBudget();
        var s = ScriptSandbox.Create(b);
        b.Begin();
        return s.DoString(code);
    }

    [Theory]
    [InlineData("return #('x'):rep(1e9)", "string.rep")]
    [InlineData("local s=('x'):rep(1048576) local t={} for i=1,1000 do t[i]=s end return #table.concat(t)", "table.concat")]
    [InlineData("local s=('x'):rep(1000) local r=('y'):rep(2000) return #s:gsub('.', r)", "string.gsub")]
    [InlineData("local s=('x'):rep(600000) return #string.format('%s%s', s, s)", "string.format")]
    public void Big_results_are_refused(string code, string fn) =>
        Assert.Contains(fn, Assert.Throws<ScriptRuntimeException>(() => Run(code)).Message);

    [Theory]
    [InlineData("return ('hello world'):gsub('(o)', '[%1%0]')", "hell[oo] w[oo]rld", 2)]
    [InlineData("return ('$name has $n'):gsub('%$(%w+)', {name='Dare', n=5})", "Dare has 5", 2)]
    [InlineData("return ('a b c'):gsub('%w', function(w) return w:upper() end)", "A B C", 3)]
    [InlineData("return ('a b c'):gsub('%w', '-', 2)", "- - c", 2)]
    [InlineData("return ('aaa'):gsub('^a', 'b')", "baa", 1)]
    public void Gsub_keeps_lua_results(string code, string text, int n)
    {
        var r = Run(code).Tuple;
        Assert.Equal(text, r[0].String);
        Assert.Equal(n, (int)r[1].Number);
    }

    [Theory]
    [InlineData("return (('a'):rep(2049)):find('a')")]
    [InlineData("return ('abc'):find(('[a]'):rep(33))")]
    [InlineData("for _ in (('a'):rep(3000)):gmatch('a') do end")]
    [InlineData("return (('a'):rep(2049)):match('a')")]
    [InlineData("return (('a'):rep(2049)):gsub('a', 'b')")]
    public void Pattern_caps(string code) =>
        Assert.Contains("too long", Assert.Throws<ScriptRuntimeException>(() => Run(code)).Message);

    [Fact]
    public void Plain_find_is_not_capped() =>
        Assert.Equal(3000, (int)Run("return (('a'):rep(2999)..'b'):find('b', 1, true)").Tuple[0].Number);

    [Fact]
    public void Small_calls_still_work()
    {
        Assert.Equal("a,b", Run("return table.concat({'a','b'}, ',')").String);
        Assert.Equal("x=5", Run("return string.format('x=%d', 5)").String);
        Assert.Equal("ab-ab", Run("return ('ab'):rep(2, '-')").String);
        Assert.Equal("", Run("return ('ab'):rep(0)").String);
        Assert.Equal("hello", Run("return ('say hello'):match('%a+$')").String);
    }
}
