using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dare.Arenas.Core.Assistant;

/// <summary>
/// The assistant's limits. Defaults are the ones the maintainer delegated (2026-12-12); each is a
/// zone setting (<c>[Assistant]</c> in global config). A money cap of 0 or less turns the assistant off.
/// </summary>
public sealed record AssistantCaps
{
    public decimal DailyUsd { get; init; } = 2m;
    public decimal MonthlyUsd { get; init; } = 20m;
    public int PerOwnerPerHour { get; init; } = 20;
    public int PerOwnerPerDay { get; init; } = 60;
    public int InFlightPerOwner { get; init; } = 1;
    public int InFlightZone { get; init; } = 2;
    /// <summary>The model's price, in dollars per million tokens, used for the ledger's costs.</summary>
    public decimal InputUsdPerMTok { get; init; } = 0.40m;
    public decimal OutputUsdPerMTok { get; init; } = 1.60m;
    /// <summary>False when the model's price is unknown: then the ledger can't count, and the assistant is off.</summary>
    public bool PricesKnown { get; init; } = true;
    public int MaxOutputTokens { get; init; } = 500;

    public bool IsOff => DailyUsd <= 0 || MonthlyUsd <= 0 || PerOwnerPerHour <= 0 || PerOwnerPerDay <= 0
        || InFlightPerOwner <= 0 || InFlightZone <= 0 || !PricesKnown;

    /// <summary>
    /// Prices per million tokens (input, output) of the models the zone knows, from the provider's
    /// published list. Another model needs both <c>InputUsdPerMTok</c> and <c>OutputUsdPerMTok</c> set.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (decimal Input, decimal Output)> KnownPrices =
        new Dictionary<string, (decimal, decimal)>(StringComparer.OrdinalIgnoreCase)
        {
            ["gpt-4.1-mini"] = (0.40m, 1.60m),
            ["gpt-4.1-nano"] = (0.10m, 0.40m),
            ["gpt-4o-mini"] = (0.15m, 0.60m),
        };

    /// <summary>
    /// Reads each cap from <paramref name="get"/> (a key of <c>[Assistant]</c>), keeping the default when
    /// absent or unreadable. The prices are the configured pair when both are set, else
    /// <paramref name="model"/>'s known price (the default model's when null); for an unknown model with
    /// no prices set, <see cref="PricesKnown"/> is false.
    /// </summary>
    public static AssistantCaps From(Func<string, string?> get, string? model = null)
    {
        var d = new AssistantCaps();
        decimal Dec(string key, decimal fallback) =>
            decimal.TryParse(get(key)?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        int Int(string key, int fallback) =>
            int.TryParse(get(key)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        decimal? Price(string key) =>
            decimal.TryParse(get(key)?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
        (decimal Input, decimal Output)? prices =
            Price("InputUsdPerMTok") is { } pin && Price("OutputUsdPerMTok") is { } pout ? (pin, pout)
            : model is null ? (d.InputUsdPerMTok, d.OutputUsdPerMTok)
            : KnownPrices.TryGetValue(model, out var known) ? known
            : null;
        return new AssistantCaps
        {
            DailyUsd = Dec("DailyCapUsd", d.DailyUsd),
            MonthlyUsd = Dec("MonthlyCapUsd", d.MonthlyUsd),
            PerOwnerPerHour = Int("PerOwnerPerHour", d.PerOwnerPerHour),
            PerOwnerPerDay = Int("PerOwnerPerDay", d.PerOwnerPerDay),
            InFlightPerOwner = Int("InFlightPerOwner", d.InFlightPerOwner),
            InFlightZone = Int("InFlightZone", d.InFlightZone),
            InputUsdPerMTok = prices?.Input ?? d.InputUsdPerMTok,
            OutputUsdPerMTok = prices?.Output ?? d.OutputUsdPerMTok,
            PricesKnown = prices is not null,
            MaxOutputTokens = Math.Clamp(Int("MaxOutputTokens", d.MaxOutputTokens), 64, 2000),
        };
    }

    /// <summary>The most a request can cost: its prompt at about 3 characters a token, plus a full answer.</summary>
    public decimal WorstCaseUsd(int promptChars) =>
        Usd((promptChars + 2) / 3, MaxOutputTokens);

    public decimal Usd(long inputTokens, long outputTokens) =>
        (Math.Max(0, inputTokens) * InputUsdPerMTok + Math.Max(0, outputTokens) * OutputUsdPerMTok) / 1_000_000m;
}

/// <summary>Why a request may not go to the model now.</summary>
public enum CapRefusal { None, ZoneDaily, ZoneMonthly, OwnerHourly, OwnerDaily, OwnerBusy, ZoneBusy }

/// <summary>
/// The assistant's spending ledger: an append-only file of JSON lines. A <c>reserve</c> row is written
/// before each call, at the call's worst-case cost; a <c>usage</c> row after it, with the tokens and
/// the actual cost. The caps are computed from the ledger, so a restart does not reset them, and a call
/// whose usage row is missing (a crash, a failed call) counts at its worst case. A line torn by a crash
/// counts as one call at <see cref="TornLineUsd"/> in every window. Before appending, a file whose last
/// byte is not a newline gets one first, so a torn row never merges with the next.
/// Owner names are kept in lower case; the file stays on the server.
/// </summary>
public sealed class AssistantLedger
{
    /// <summary>What a line that can't be read counts as: more than any one call costs at the default caps.</summary>
    public const decimal TornLineUsd = 0.05m;

    private sealed record Row
    {
        [JsonPropertyName("t")] public long T { get; init; }
        [JsonPropertyName("kind")] public string Kind { get; init; } = "";
        [JsonPropertyName("id")] public string Id { get; init; } = "";
        [JsonPropertyName("owner")] public string? Owner { get; init; }
        [JsonPropertyName("arena")] public string? Arena { get; init; }
        [JsonPropertyName("model")] public string? Model { get; init; }
        [JsonPropertyName("usd")] public decimal Usd { get; init; }
        [JsonPropertyName("in")] public long? In { get; init; }
        [JsonPropertyName("out")] public long? Out { get; init; }
    }

    private sealed class Call
    {
        public DateTimeOffset At;
        public string Owner = "";
        public decimal Usd;
    }

    private readonly string _path;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly Dictionary<string, Call> _calls = new(StringComparer.Ordinal);
    private int _tornLines;
    private readonly Dictionary<string, int> _ownerInFlight = new(StringComparer.Ordinal);
    private int _zoneInFlight;

    public AssistantLedger(string path, Func<DateTimeOffset> clock)
    {
        _path = path;
        _clock = clock;
        Load();
    }

    private void Load()
    {
        if (!File.Exists(_path)) return;
        foreach (var line in File.ReadAllLines(_path))
        {
            if (line.Trim().Length == 0) continue;
            Row? row;
            try { row = JsonSerializer.Deserialize<Row>(line); }
            catch (JsonException) { row = null; }
            if (row is null || row.Id.Length == 0) { _tornLines++; continue; }
            Apply(row);
        }
    }

    private void Apply(Row row)
    {
        if (row.Kind == "reserve")
            _calls[row.Id] = new Call { At = DateTimeOffset.FromUnixTimeSeconds(row.T), Owner = row.Owner ?? "", Usd = row.Usd };
        else if (row.Kind == "usage" && _calls.TryGetValue(row.Id, out var call))
            call.Usd = row.Usd;
    }

    /// <summary>Money spent today and this month (UTC), counting every call at its actual or worst-case cost.</summary>
    public (decimal Day, decimal Month) Spent()
    {
        lock (_gate)
        {
            var now = _clock().ToUniversalTime();
            decimal day = _tornLines * TornLineUsd, month = _tornLines * TornLineUsd;
            foreach (var c in _calls.Values)
            {
                var at = c.At.ToUniversalTime();
                if (at.Year != now.Year || at.Month != now.Month) continue;
                month += c.Usd;
                if (at.Day == now.Day) day += c.Usd;
            }
            return (day, month);
        }
    }

    /// <summary>Calls by <paramref name="owner"/> in the last hour and since midnight UTC.</summary>
    public (int Hour, int Day) Requests(string owner)
    {
        lock (_gate)
        {
            var key = owner.ToLowerInvariant();
            var now = _clock().ToUniversalTime();
            int hour = 0, day = 0;
            foreach (var c in _calls.Values)
            {
                if (c.Owner != key) continue;
                var at = c.At.ToUniversalTime();
                if (now - at < TimeSpan.FromHours(1) && at <= now) hour++;
                if (at.Date == now.Date) day++;
            }
            return (hour, day);
        }
    }

    /// <summary>
    /// Checks every cap for a call costing at most <paramref name="worstUsd"/>; when none refuses,
    /// writes its reserve row and counts it in flight. Returns the call's id, or null and the refusal.
    /// </summary>
    public (string? Id, CapRefusal Refusal) TryReserve(string owner, string arena, string model, decimal worstUsd, AssistantCaps caps)
    {
        lock (_gate)
        {
            var key = owner.ToLowerInvariant();
            if (_ownerInFlight.GetValueOrDefault(key) >= caps.InFlightPerOwner) return (null, CapRefusal.OwnerBusy);
            if (_zoneInFlight >= caps.InFlightZone) return (null, CapRefusal.ZoneBusy);
            var (hour, day) = Requests(key);
            if (hour >= caps.PerOwnerPerHour) return (null, CapRefusal.OwnerHourly);
            if (day >= caps.PerOwnerPerDay) return (null, CapRefusal.OwnerDaily);
            var (spentDay, spentMonth) = Spent();
            if (spentMonth + worstUsd > caps.MonthlyUsd) return (null, CapRefusal.ZoneMonthly);
            if (spentDay + worstUsd > caps.DailyUsd) return (null, CapRefusal.ZoneDaily);

            var row = new Row
            {
                T = _clock().ToUnixTimeSeconds(), Kind = "reserve", Id = Guid.NewGuid().ToString("N"),
                Owner = key, Arena = arena, Model = model, Usd = worstUsd,
            };
            Append(row);
            Apply(row);
            _ownerInFlight[key] = _ownerInFlight.GetValueOrDefault(key) + 1;
            _zoneInFlight++;
            return (row.Id, CapRefusal.None);
        }
    }

    /// <summary>Ends a call: writes its usage row when the provider reported usage, and takes it out of flight.</summary>
    public void Finish(string id, string owner, long? inputTokens, long? outputTokens, decimal? usd)
    {
        lock (_gate)
        {
            var key = owner.ToLowerInvariant();
            if (_ownerInFlight.TryGetValue(key, out var n)) { if (n <= 1) _ownerInFlight.Remove(key); else _ownerInFlight[key] = n - 1; }
            if (_zoneInFlight > 0) _zoneInFlight--;
            if (usd is null) return;
            var row = new Row { T = _clock().ToUnixTimeSeconds(), Kind = "usage", Id = id, In = inputTokens, Out = outputTokens, Usd = usd.Value };
            Append(row);
            Apply(row);
        }
    }

    private void Append(Row row)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var fs = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (fs.Length > 0)
        {
            fs.Seek(-1, SeekOrigin.End);
            if (fs.ReadByte() != '\n') fs.WriteByte((byte)'\n');
        }
        fs.Seek(0, SeekOrigin.End);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row) + "\n");
        fs.Write(bytes);
        fs.Flush(flushToDisk: true);
    }
}
