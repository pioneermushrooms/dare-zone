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

    /// <summary>
    /// What the zone does with a pilot's Tripo request, before anything reaches the ship service.
    /// <paramref name="allowed"/>: the account is on the list. With a <paramref name="batch"/> token the
    /// pilot asks again for a model already started (still being made, or fetched or rendered again):
    /// nothing new is paid for, so it takes only <paramref name="takeAgain"/> (the Random limit). A new
    /// model takes <paramref name="takeTripo"/> (per account) and then <paramref name="takeIp"/> (the
    /// prompt limit per IP). Limits are taken only once the request is otherwise good.
    /// </summary>
    public static TripoGate Gate(bool allowed, string? prompt, string? batch,
        Func<bool> takeTripo, Func<bool> takeIp, Func<bool> takeAgain)
    {
        if (!allowed) return TripoGate.Refuse(403, "3D ships are a test open to a few pilots for now.");
        if (batch is { Length: > 0 and <= 64 })
            return takeAgain() ? TripoGate.Again(batch) : TripoGate.Refuse(429, null);
        var words = (prompt ?? "").Trim();
        if (words.Length == 0) return TripoGate.Refuse(400, "Describe the ship you want.");
        if (words.Length > 500) return TripoGate.Refuse(400, "Keep the description under 501 characters.");
        if (!takeTripo())
            return TripoGate.Refuse(429, $"You've made {PerAccountPerHour} 3D ships this hour. Try Prompt, or come back later.");
        if (!takeIp()) return TripoGate.Refuse(429, null);
        return TripoGate.New(words);
    }

    /// <summary>Where the list lives, relative to the zone folder.</summary>
    public const string ListPath = "conf/dare-tripo.conf";

    /// <summary>The accounts a list file's text allows (<c>[Tripo] Accounts</c>); none when it isn't there.</summary>
    public static IReadOnlySet<long> AllowedIn(string? text) =>
        ParseAccounts(text is null ? null : SecretsFile.Get(text, "Tripo", "Accounts"));
}

/// <summary>
/// The zone's answer to a Tripo request (<see cref="TripoShips.Gate"/>): send <see cref="Prompt"/> (a new,
/// paid model) or <see cref="Batch"/> (one already started) to the ship service, or refuse with
/// <see cref="Status"/> and <see cref="Message"/> (null: the zone's usual "too many requests").
/// </summary>
public sealed record TripoGate(int Status, string? Message, string? Prompt, string? Batch)
{
    public bool Go => Status == 0;
    public static TripoGate New(string prompt) => new(0, null, prompt, null);
    public static TripoGate Again(string batch) => new(0, null, null, batch);
    public static TripoGate Refuse(int status, string? message) => new(status, message, null, null);
}
