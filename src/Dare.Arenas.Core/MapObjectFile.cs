namespace Dare.Arenas.Core;

/// <summary>
/// A map object: a picture placed on the map through LVZ (an objective beacon, a base marker...), as a
/// PNG strip of square frames side by side, played left to right. 1 to <see cref="MaxFrames"/> frames,
/// each <see cref="MinSide"/> to <see cref="MaxSide"/> pixels, at most <see cref="GameGraphics.MaxSide"/>
/// wide in all and <see cref="MaxBytes"/> long. The LVZ
/// layer cuts it into its frames (an LVZ image with that many columns), so it animates in the game.
/// </summary>
public static class MapObjectFile
{
    public const int MinSide = 16, MaxSide = 256, MaxFrames = 40;
    public const int MaxBytes = 512 * 1024;

    /// <summary>Whether a <paramref name="width"/>×<paramref name="height"/> picture is a strip of square frames.</summary>
    public static bool IsStrip(int width, int height) =>
        height is >= MinSide and <= MaxSide && width <= GameGraphics.MaxSide && width % height == 0 && width / height is >= 1 and <= MaxFrames;

    /// <summary>How many frames a strip of this size holds (0 when it isn't one).</summary>
    public static int Frames(int width, int height) => IsStrip(width, height) ? width / height : 0;

    /// <summary>Whether <paramref name="file"/> is a PNG the size of a strip (the Foundry's first look, before <see cref="Check"/>).</summary>
    public static bool Looks(ReadOnlySpan<byte> file) =>
        GameGraphics.TryCheckImage(file, out var ext, out var w, out var h, out _) && ext == ".png" && IsStrip(w, h);

    /// <summary>Null when <paramref name="file"/> is a good map object, else why not.</summary>
    public static string? Check(ReadOnlySpan<byte> file)
    {
        if (file.Length > MaxBytes) return $"Map objects must be {MaxBytes / 1024} KB or smaller.";
        if (!GameGraphics.TryCheckImage(file, out var ext, out var w, out var h, out var error)) return error;
        if (ext != ".png") return "Save map objects as PNG.";
        if (!IsStrip(w, h))
            return $"A map object is a strip of square frames side by side: 1 to {MaxFrames} frames, each {MinSide} to {MaxSide} pixels, at most {GameGraphics.MaxSide} wide " +
                   $"(e.g. 16 frames of 144 pixels is 2304×144). That one is {w}×{h}.";
        return null;
    }
}
