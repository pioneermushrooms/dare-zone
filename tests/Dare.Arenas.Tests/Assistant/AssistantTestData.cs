using Dare.Arenas.Core.Assistant;

namespace Dare.Arenas.Tests.Assistant;

/// <summary>A small, known config help set for the assistant's tests.</summary>
internal static class AssistantTestData
{
    public static readonly HelpRecord[] Help =
    [
        new("All", "BombBounceCount", CatalogueKind.Int, 0, 255, "0", "Number of bounces a bomb makes before exploding"),
        new("All", "BombSpeed", CatalogueKind.Int, -32768, 32767, "2000", "How fast bombs travel"),
        new("Bullet", "BulletDamageLevel", CatalogueKind.Int, int.MinValue, int.MaxValue, "200", "Maximum amount of damage that a L1 bullet will cause"),
        new("Flag", "FlaggerOnRadar", CatalogueKind.Bool, 0, 1, "0", "Whether the flaggers appear on radar in red"),
        new("Soccer", "Mode", CatalogueKind.Enum, 0, 0, "All", "Goal configuration", ["All", "LeftRight", "TopBottom"]),
        new("Misc", "GreetMessage", CatalogueKind.Text, 0, 0, null, "Greeting message sent to players entering the arena"),
        new("General", "Map", CatalogueKind.Text, 0, 0, null, "The map file"),
        new("Modules", "AttachModules", CatalogueKind.Text, 0, 0, null, "Modules to attach"),
        new("Misc", "LevelFilesUpload", CatalogueKind.Text, 0, 0, null, "Upload-only in this test"),
    ];

    public static bool Editable(string section, string key) =>
        !section.Equals("Modules", StringComparison.OrdinalIgnoreCase)
        && !(section.Equals("General", StringComparison.OrdinalIgnoreCase) && key.Equals("Map", StringComparison.OrdinalIgnoreCase));

    public static bool UploadOnly(string section, string key) => key.Equals("LevelFilesUpload", StringComparison.OrdinalIgnoreCase);

    public static AssistantCatalogue Catalogue() => AssistantCatalogue.Build(Help, Editable, UploadOnly);

    public static Func<string, string, string?> Values(params (string Section, string Key, string Value)[] values) =>
        (section, key) => values.FirstOrDefault(v =>
            v.Section.Equals(section, StringComparison.OrdinalIgnoreCase) && v.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;

    public static string TempFile() =>
        Path.Combine(Path.GetTempPath(), "dare-assistant-" + Guid.NewGuid().ToString("N"), "ledger.jsonl");
}

/// <summary>A clock tests move by hand.</summary>
internal sealed class TestClock(DateTimeOffset now)
{
    public DateTimeOffset Now { get; set; } = now;
    public DateTimeOffset Get() => Now;
}
