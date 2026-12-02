using Dare.Arenas.Core.Scripting;

namespace Dare.Arenas.Tests;

public class GameEventTests
{
    private static ScriptPilot P(int id) => new(id, "P" + id, 1, 0, 1, 2, 3, 0, 0, 0, null);

    [Fact]
    public void MapPilots_ReplacesSingleAndListedPilots_AndKeepsOtherFields()
    {
        var ev = GameEvent.Of("x", ("pilot", P(1)), ("pilots", (IReadOnlyList<ScriptPilot>)[P(2), P(3)]), ("team", (short)2), ("label", "A"), ("none", null));
        var mapped = ev.MapPilots(p => p with { PersonId = p.Id * 10 });
        var f = mapped.Fields.ToDictionary(k => k.Key, k => k.Value);
        Assert.Equal("x", mapped.Name);
        Assert.Equal(10L, ((ScriptPilot)f["pilot"]!).PersonId);
        Assert.Equal([20L, 30L], ((IReadOnlyList<ScriptPilot>)f["pilots"]!).Select(p => p.PersonId!.Value));
        Assert.Equal((short)2, f["team"]);
        Assert.Equal("A", f["label"]);
        Assert.Null(f["none"]);
        Assert.Equal(["pilot", "pilots", "team", "label", "none"], mapped.Fields.Select(k => k.Key));
    }
}
