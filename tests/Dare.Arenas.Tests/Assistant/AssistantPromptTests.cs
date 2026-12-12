using Dare.Arenas.Core.Assistant;
using static Dare.Arenas.Tests.Assistant.AssistantTestData;

namespace Dare.Arenas.Tests.Assistant;

public class AssistantPromptTests
{
    [Fact]
    public void Ship_settings_are_listed_once_under_AllShips()
    {
        var text = AssistantPrompt.Catalogue(Catalogue());
        Assert.Contains("AllShips:BombBounceCount | int 0..255 | default 0 | Number of bounces", text);
        Assert.DoesNotContain("Warbird:", text);
        Assert.Contains("Flag:FlaggerOnRadar | bool 0/1", text);
        Assert.Contains("Soccer:Mode | one of All/LeftRight/TopBottom", text);
        Assert.DoesNotContain("General:Map", text);
    }

    [Fact]
    public void Current_values_list_only_what_differs_from_the_default()
    {
        var all = AssistantCatalogue.Ships.Select(s => (s, "BombSpeed", "2400")).ToList();
        var current = Values([.. all, ("Warbird", "BombBounceCount", "1"), ("Bullet", "BulletDamageLevel", "200")]);
        var text = AssistantPrompt.CurrentValues(Catalogue(), current);
        Assert.Contains("AllShips:BombSpeed = 2400", text);
        Assert.Contains("Warbird:BombBounceCount = 1", text);
        Assert.DoesNotContain("Javelin:BombBounceCount", text);
        Assert.DoesNotContain("BulletDamageLevel", text);
    }

    [Fact]
    public void The_request_carries_history_and_the_owners_message_last()
    {
        var r = AssistantPrompt.Build(Catalogue(), Values(), [new AssistantTurn("make bombs bounce", "Proposed 2 bounces")], "a bit less");
        Assert.Equal(AssistantPrompt.Instructions, r.Instructions);
        Assert.Contains("Owner: make bombs bounce", r.Input);
        Assert.EndsWith("The owner's message:\na bit less", r.Input);
    }

    [Fact]
    public void Parses_an_answer_of_the_schemas_shape()
    {
        var p = AssistantPrompt.Parse("""{"say":"Bombs bounce twice.","changes":[{"section":"AllShips","key":"BombBounceCount","value":"2","why":"two bounces"}]}""");
        Assert.NotNull(p);
        Assert.Equal("Bombs bounce twice.", p.Say);
        Assert.Equal(new ProposedChange("AllShips", "BombBounceCount", "2", "two bounces"), Assert.Single(p.Changes));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"changes":[]}""")]
    [InlineData("""{"say":"x","changes":{}}""")]
    [InlineData("""{"say":"x","changes":[1]}""")]
    public void Refuses_an_answer_of_another_shape(string json) => Assert.Null(AssistantPrompt.Parse(json));

    [Fact]
    public void Answer_text_is_cleaned_and_cut()
    {
        var p = AssistantPrompt.Parse("{\"say\":\"line one\\n\\u0007line   two" + new string('x', 300) + "\",\"changes\":[]}");
        Assert.NotNull(p);
        Assert.StartsWith("line one line two", p.Say);
        Assert.Equal(AssistantPrompt.SayChars, p.Say.Length);
    }
}
