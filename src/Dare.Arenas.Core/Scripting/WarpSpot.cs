namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// warp(): where a pilot lands. Only a solid tile moves the warp: walls (1-169, doors too), asteroids and the station
/// (216-219) and bricks (250). A safe zone, flag, goal, fly-over or fly-under tile, a wormhole or open space is a fine place
/// to land, so a stage spawn on one stays where its maker put it.
/// </summary>
public static class WarpSpot
{
    public static bool IsSolid(byte tile) => tile is (>= 1 and <= 169) or (>= 216 and <= 219) or 250;

    /// <summary>
    /// The tile to warp to: (x, y) itself unless <paramref name="tile"/> there is solid; then the nearest empty tile
    /// <paramref name="nearestEmpty"/> finds, or null (no warp) when there is none. A null tile (the map isn't loaded) warps
    /// unchanged.
    /// </summary>
    public static (short X, short Y)? Choose(short x, short y, byte? tile, Func<(short X, short Y)?> nearestEmpty) =>
        tile is { } t && IsSolid(t) ? nearestEmpty() : (x, y);
}
