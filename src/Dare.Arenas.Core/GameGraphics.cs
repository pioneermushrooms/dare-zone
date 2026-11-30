namespace Dare.Arenas.Core;

/// <summary>
/// One of the game's graphics an arena can replace through a .lvz (the file inside is
/// <c>&lt;Name&gt;.bm2</c>). <see cref="Generate"/> lists the generator modes the ship service offers for it.
/// </summary>
public sealed record GraphicSlot(string Name, string Label, string Group, string Hint, IReadOnlyList<string> Generate);

/// <summary>The replaceable graphics (the client's OVERRIDABLE list plus ship1..ship8) and image checks.</summary>
public static class GameGraphics
{
    public const string LvzName = "arena-graphics.lvz";
    public const int MaxImageBytes = 1024 * 1024;
    public const int MaxSide = 4096;

    private static readonly string[] ShipNames = ["Warbird", "Javelin", "Spider", "Leviathan", "Terrier", "Weasel", "Lancaster", "Shark"];
    private static readonly string[] ShipModes = ["ship", "ship-prompt"];
    private static readonly string[] SpriteModes = ["recolor", "new", "prompt"];
    private static readonly string[] BurstModes = ["recolor", "new", "prompt"];
    private static readonly string[] DrawnModes = ["recolor", "prompt"]; // no procedural look of their own
    private static readonly string[] RecolorOnly = ["recolor"]; // the colour gradient: a table, not a picture

    public static readonly IReadOnlyList<GraphicSlot> Slots =
    [
        .. ShipNames.Select((n, i) => new GraphicSlot($"ship{i + 1}", n, "Ships",
            "40 frames in 10 columns and 4 rows; frame 0 nose-up, each next one 9° clockwise.", ShipModes)),
        new("bullets", "Bullets", "Weapons", "5×5 frames, 4 to a row. Rows: levels 1–4, burst item, bouncing levels 1–4, burst going off.", SpriteModes),
        new("bombs", "Bombs", "Weapons", "16×16 frames, 10 to a row. Rows: levels 1–4, EMP 1–4, bouncing 1–4, then thor.", SpriteModes),
        new("mines", "Mines", "Weapons", "16×16 frames, 10 to a row. Rows: levels 1–4 (tumbling), then EMP 1–4.", SpriteModes),
        new("shrapnel", "Shrapnel", "Weapons", "8×8 frames, 10 to a row. Rows: levels 1–3, then bouncing 1–3.", SpriteModes),
        new("repel", "Repel", "Weapons", "The repel's ring, growing frame by frame.", BurstModes),
        new("rocket", "Rocket", "Weapons", "The rocket's trail: a flash, a glow that swells, then smoke, growing frame by frame.", BurstModes),
        new("prizes", "Greens", "Items", "16×16 frames, 10 to a row: the prize tumbling like a coin.", SpriteModes),
        new("powerb", "Powerball", "Items", "16×16 frames: normal, phased and trail (burning out), a row each.", SpriteModes),
        new("flag", "Flag", "Items", "16×16 frames, 10 to a row, tumbling: the enemy's row, then yours.", SpriteModes),
        new("goal", "Goal", "Items", "16×16 frames, 9 to a row: the enemy's goal, then yours.", DrawnModes),
        new("explode0", "Bullet hit", "Effects", "The small explosion.", BurstModes),
        new("explode1", "Explosion", "Effects", "Bomb and ship explosion.", BurstModes),
        new("explode2", "Big explosion", "Effects", "The large ship explosion.", BurstModes),
        new("empburst", "EMP burst", "Effects", "EMP bomb explosion.", BurstModes),
        new("warp", "Warp", "Effects", "Warping in and out.", BurstModes),
        new("warppnt", "Warp point", "Effects", "16×16 frames.", SpriteModes),
        new("exhaust", "Exhaust", "Effects", "Thruster puffs, played once along each row.", BurstModes),
        new("shield", "Shield", "Effects", "The shields effect, tumbling like a coin.", SpriteModes),
        new("super", "Super", "Effects", "The super effect, spinning flat.", SpriteModes),
        new("over1", "Small asteroid", "Map", "16×16 frames: one small asteroid turning through all 30.", DrawnModes),
        new("over2", "Large asteroid", "Map", "32×32 frames: one large asteroid turning through all 30.", DrawnModes),
        new("over3", "Small asteroid 2", "Map", "16×16 frames: the other small asteroid, turning through all 30.", DrawnModes),
        new("over4", "Space station", "Map", "96×96 frames: the space station turning through all 10.", DrawnModes),
        new("over5", "Wormhole", "Map", "80×80 frames: the wormhole swirling through all 24.", DrawnModes),
        new("wall", "Bricks", "Map", "16×16 tiles, 10 to a row: the enemy's bricks, then your team's.", DrawnModes),
        new("gradient", "Gradient", "Screen", "Colour gradient.", RecolorOnly),
        // The HUD's own art (the browser game draws these; a pilot or an arena can replace them).
        new("hlthbar", "Energy bar", "HUD", "The frame over the middle of the energy bar: two halves, 116×28 each.", RecolorOnly),
        new("engyfont", "Energy digits", "HUD", "The energy readout's digits 0–9, 16×24 each. Random: a new number style; Prompt: one in the style you describe.", SpriteModes),
        new("icons", "Item icons", "HUD", "The icons down the side for items you carry, 26×24 each, 9 to a row.", RecolorOnly),
        new("icondoor", "Item counts", "HUD", "The small numbers beside an item icon, 11×13 each.", RecolorOnly),
        new("tallfont", "Text font", "HUD", "The game's text: letters 8×12 from the space on, a row per text colour.", RecolorOnly),
        new("colors", "UI colours", "HUD", "The colours of panels and borders, a row each; read as colours, not drawn.", RecolorOnly),
    ];

    public static GraphicSlot? Find(string? name) =>
        Slots.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>1..8 for ship1..ship8, else 0.</summary>
    public static int ShipIndex(string name) =>
        name.Length == 5 && name.StartsWith("ship", StringComparison.OrdinalIgnoreCase) && name[4] is >= '1' and <= '8' ? name[4] - '0' : 0;

    /// <summary>
    /// A PNG or BMP of at most 1 MB and 4096 px a side. <paramref name="extension"/> is ".png" or ".bmp".
    /// </summary>
    public static bool TryCheckImage(ReadOnlySpan<byte> data, out string extension, out int width, out int height, out string error)
    {
        extension = ""; width = height = 0; error = "";
        if (data.Length == 0 || data.Length > MaxImageBytes) { error = "Images must be 1 MB or smaller."; return false; }
        if (data.Length >= 24 && data[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
        {
            width = BigEndian(data[16..20]); height = BigEndian(data[20..24]); extension = ".png";
        }
        else if (data.Length >= 54 && data[0] == 'B' && data[1] == 'M')
        {
            width = BitConverter.ToInt32(data[18..22]); height = Math.Abs(BitConverter.ToInt32(data[22..26])); extension = ".bmp";
        }
        else { error = "Upload a PNG or BMP (.bm2) image."; return false; }
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide)
        {
            error = $"Images must be 1–{MaxSide} pixels a side.";
            return false;
        }
        return true;
    }

    private static int BigEndian(ReadOnlySpan<byte> b) => b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3];
}
