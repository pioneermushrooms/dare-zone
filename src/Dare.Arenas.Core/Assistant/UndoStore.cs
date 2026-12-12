using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dare.Arenas.Core.Assistant;

/// <summary>One setting an assistant change set wrote: its value before and after.</summary>
public sealed record UndoChange(
    [property: JsonPropertyName("section")] string Section,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("old")] string? Old,
    [property: JsonPropertyName("new")] string New);

/// <summary>
/// One assistant change set in an arena: <c>apply</c> (an owner's yes) or <c>undo</c> (putting one
/// back). The request text is not kept here: the file sits in the arena's folder.
/// </summary>
public sealed record UndoSet(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("at")] DateTimeOffset At,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("changes")] IReadOnlyList<UndoChange> Changes,
    [property: JsonPropertyName("undone")] bool Undone = false)
{
    public const string Apply = "apply";
    public const string UndoKind = "undo";
}

/// <summary>
/// The arena's last <see cref="Keep"/> assistant change sets, in <c>arenas/&lt;name&gt;/assistant.json</c>.
/// Read on each use and written whole (to a temporary file, then moved), so a crash mid-write leaves
/// the old file.
/// </summary>
public sealed class UndoStore
{
    public const int Keep = 10;
    public const string FileName = "assistant.json";

    private static readonly object WriteLock = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path;

    public UndoStore(string path) => _path = path;

    private sealed record Document([property: JsonPropertyName("sets")] List<UndoSet> Sets);

    /// <summary>Every kept set, oldest first. A missing or unreadable file reads as none.</summary>
    public IReadOnlyList<UndoSet> All()
    {
        lock (WriteLock) return Load();
    }

    private List<UndoSet> Load()
    {
        try
        {
            if (!File.Exists(_path)) return [];
            return JsonSerializer.Deserialize<Document>(File.ReadAllText(_path))?.Sets ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Save(List<UndoSet> sets)
    {
        if (sets.Count > Keep) sets.RemoveRange(0, sets.Count - Keep);
        var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Document(sets), Json));
        File.Move(tmp, _path, overwrite: true);
    }

    public void Add(UndoSet set)
    {
        lock (WriteLock)
        {
            var sets = Load();
            sets.Add(set);
            Save(sets);
        }
    }

    /// <summary>The newest applied set not yet undone, or null.</summary>
    public UndoSet? NewestUndoable()
    {
        lock (WriteLock) return Load().LastOrDefault(s => s.Kind == UndoSet.Apply && !s.Undone);
    }

    /// <summary>Marks set <paramref name="id"/> undone and records <paramref name="undo"/> after it.</summary>
    public void MarkUndone(string id, UndoSet undo)
    {
        lock (WriteLock)
        {
            var sets = Load();
            var i = sets.FindIndex(s => s.Id == id);
            if (i >= 0) sets[i] = sets[i] with { Undone = true };
            sets.Add(undo);
            Save(sets);
        }
    }
}
