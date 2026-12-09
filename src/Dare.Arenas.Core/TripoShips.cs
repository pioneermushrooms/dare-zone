namespace Dare.Arenas.Core;

/// <summary>
/// Tripo (text-to-3D) ships, a test option next to PixelLab's Prompt in the shipyard. Each new model
/// is a paid call (about $0.10-0.20), so only the accounts listed in the server's
/// <c>conf/dare-tripo.conf</c> (<c>[Tripo] Accounts = 12, 34</c>, set by
/// <c>deploy/deploy-ships.sh --tripo-accounts</c>) see the option, and each may start a few an hour.
/// The ship service adds its own limits: one model at a time, and a daily cap.
/// </summary>
public static class TripoShips
{
    /// <summary>New (paid) Tripo models one account may start in an hour.</summary>
    public const int PerAccountPerHour = 3;

    /// <summary>The account ids in an <c>Accounts</c> value: positive numbers, separated by commas, semicolons or spaces.</summary>
    public static IReadOnlySet<long> ParseAccounts(string? value)
    {
        var ids = new HashSet<long>();
        foreach (var part in (value ?? "").Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            if (long.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0)
                ids.Add(id);
        return ids;
    }

    /// <summary>Where the list lives, relative to the zone folder.</summary>
    public const string ListPath = "conf/dare-tripo.conf";

    /// <summary>The accounts a list file's text allows (<c>[Tripo] Accounts</c>); none when it isn't there.</summary>
    public static IReadOnlySet<long> AllowedIn(string? text) =>
        ParseAccounts(text is null ? null : SecretsFile.Get(text, "Tripo", "Accounts"));
}
