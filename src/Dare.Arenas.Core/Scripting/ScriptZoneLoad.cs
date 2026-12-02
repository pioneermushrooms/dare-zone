using System.Globalization;

namespace Dare.Arenas.Core.Scripting;

/// <summary>
/// The zone-wide script time: when the running scripts together used more than 100 ms in a second, one staff log line
/// names the three busiest arenas. At most one line a minute (a busy zone would otherwise print four a second).
/// </summary>
public sealed class ScriptZoneLoad
{
    public const double ThresholdMs = 100;
    public static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);
    public const int Named = 3;

    private DateTime _lastWarned = DateTime.MinValue;

    /// <summary>The warning to log for these per-arena script times (ms in the last second), or null (under the limit, or already warned this minute).</summary>
    public string? Check(DateTime nowUtc, IEnumerable<(string Arena, double Ms)> loads)
    {
        var list = loads.Where(l => l.Ms > 0).ToList();
        var total = list.Sum(l => l.Ms);
        if (total <= ThresholdMs || nowUtc - _lastWarned < WarnEvery) return null;
        _lastWarned = nowUtc;
        var top = list.OrderByDescending(l => l.Ms).ThenBy(l => l.Arena, StringComparer.OrdinalIgnoreCase).Take(Named)
            .Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Arena} {l.Ms:0} ms"));
        return string.Create(CultureInfo.InvariantCulture, $"Arena scripts used {total:0} ms in a second (limit {ThresholdMs:0}); busiest: {string.Join(", ", top)}.");
    }
}
