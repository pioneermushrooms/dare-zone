namespace Dare.Arenas.Core;

/// <summary>
/// The enemy base's door during the fight (<see cref="TutorialScript.DoorWall"/>): when the ambush shuts the engines
/// off the zone stops the player where they are and bricks the door shut, so momentum can't carry them out of the base.
/// </summary>
public static class TutorialDoor
{
    /// <summary>Rows between the player's stop tile and the bricks: a Warbird (14 px radius) clears them by a tile.</summary>
    public const int Clearance = 3;

    /// <summary>
    /// Where the player is stopped: their own tile, unless that is in the doorway or outside it (the reach check takes
    /// the door rows), then just inside the door in the same column, kept between the door's posts.
    /// </summary>
    public static TileSpot StopAt(TileSpot at, (TileSpot From, TileSpot To) wall)
    {
        var insideY = wall.From.Y - Clearance;
        return at.Y <= insideY ? at : new TileSpot(Math.Clamp(at.X, wall.From.X, wall.To.X), insideY);
    }

    /// <summary>
    /// The brick of the door's <paramref name="drop"/>-th drop (0 first): one row of the door, across its columns, the rows
    /// taking turns. A client ignores a brick on a tile that is already a brick (it would not extend it), so the zone
    /// never drops onto a row that is still up: dropped every <c>P</c> seconds with bricks lasting <c>T</c>, a row comes
    /// round again after rows x P, so P &lt;= T &lt; rows x P keeps one row always up and each row gone before its next drop.
    /// </summary>
    public static (TileSpot From, TileSpot To) Brick((TileSpot From, TileSpot To) wall, int drop)
    {
        var rows = wall.To.Y - wall.From.Y + 1;
        var y = wall.From.Y + (int)((uint)drop % (uint)rows);
        return (new TileSpot(wall.From.X, y), new TileSpot(wall.To.X, y));
    }

    /// <summary>Rows in the door wall: drops before the same row comes round again.</summary>
    public static int Rows((TileSpot From, TileSpot To) wall) => wall.To.Y - wall.From.Y + 1;
}
