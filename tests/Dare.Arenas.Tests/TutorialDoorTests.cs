using Dare.Arenas.Core;

namespace Dare.Arenas.Tests;

public class TutorialDoorTests
{
    private static readonly (TileSpot From, TileSpot To) Wall = (new(447, 458), new(453, 459));

    [Fact] public void StopAt_KeepsAPlayerWellInsideWhereTheyAre() => Assert.Equal(new TileSpot(440, 450), TutorialDoor.StopAt(new(440, 450), Wall));
    [Fact] public void StopAt_KeepsTheRowJustClearOfTheBricks() => Assert.Equal(new TileSpot(452, 455), TutorialDoor.StopAt(new(452, 455), Wall));

    [Theory]
    [InlineData(450, 458, 450)]
    [InlineData(453, 459, 453)]
    [InlineData(450, 461, 450)] // already past the door: back inside
    [InlineData(440, 457, 447)] // kept between the door's posts
    [InlineData(460, 456, 453)]
    public void StopAt_PutsAPlayerInTheDoorwayJustInside(int x, int y, int stopX) =>
        Assert.Equal(new TileSpot(stopX, 455), TutorialDoor.StopAt(new(x, y), Wall));

    [Fact]
    public void Brick_OneRowADrop_TheRowsTakingTurns()
    {
        Assert.Equal((new TileSpot(447, 458), new TileSpot(453, 458)), TutorialDoor.Brick(Wall, 0));
        Assert.Equal((new TileSpot(447, 459), new TileSpot(453, 459)), TutorialDoor.Brick(Wall, 1));
        Assert.Equal(TutorialDoor.Brick(Wall, 0), TutorialDoor.Brick(Wall, 2));
        Assert.Equal(2, TutorialDoor.Rows(Wall));
    }

    [Fact]
    public void ShippedScript_HasTheDoorWall()
    {
        var s = TutorialScript.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tutorial.script.json")));
        Assert.Equal(Wall, s.DoorWall);
    }

    [Theory]
    [InlineData("{\"from\": \"447 458\"}")]
    [InlineData("{\"from\": \"453 458\", \"to\": \"447 459\"}")]
    [InlineData("\"447 458\"")]
    public void Parse_RejectsBadDoorWalls(string bad)
    {
        var json = "{\"mentor\": \"Vex\", \"doorWall\": " + bad + ", \"steps\": [{\"id\": \"a\", \"act\": 1, \"lines\": [\"x\"], \"check\": {\"kind\": \"none\"}}]}";
        Assert.Contains("doorWall", Assert.Throws<FormatException>(() => TutorialScript.Parse(json)).Message);
    }
}
