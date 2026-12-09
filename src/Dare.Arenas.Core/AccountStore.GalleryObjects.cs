namespace Dare.Arenas.Core;

/// <summary>
/// Map objects in the Foundry (<see cref="MapObjectFile"/>): shared like any design, and kept in the
/// keeper's Armory (kind "object"), where the arena editor's LVZ layer can add them to an arena.
/// </summary>
public sealed partial class AccountStore
{
    public const string MapObjectKind = "object";

    private static IEnumerable<GalleryFileKind> ObjectGalleryKinds() =>
    [
        new(new GalleryKind(MapObjectKind, "Map object", "Map objects", 0, 0, "armory"), MapObjectFile.MaxBytes,
            MapObjectFile.Looks, MapObjectFile.Check, Extension: "png", ContentType: "image/png"),
    ];
}
