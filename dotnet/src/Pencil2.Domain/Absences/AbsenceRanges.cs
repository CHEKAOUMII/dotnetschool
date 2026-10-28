namespace Pencil2.Domain.Absences;

/// <summary>
/// One expanded absence day produced from a medical-certificate range.
/// </summary>
public sealed record ExpandedAbsenceDay(DateOnly Date, string MonthKey);

/// <summary>
/// Medical-certificate date-range expansion (P0.6 unlocated rule, ported as specified in §6).
/// <list type="bullet">
/// <item>Bounds are <b>inclusive</b>: [start, end]. A single-day certificate (start == end) yields one day.</item>
/// <item>School week is Monday–Saturday; <b>Sundays are skipped</b> (matches DAYS in absence-weekly).</item>
/// <item>Explicit <paramref name="holidays"/> are skipped.</item>
/// <item>Each emitted day carries its <c>YYYY-MM</c> month key so ranges crossing month/year ends
/// split into per-month rows (the upsert key contains month).</item>
/// </list>
/// </summary>
public static class AbsenceRanges
{
    /// <summary>
    /// Configured school holidays excluded from absence recording.
    /// </summary>
    public static readonly HashSet<DateOnly> Holidays = [];

    public static IReadOnlyList<ExpandedAbsenceDay> Expand(
        DateOnly start,
        DateOnly end,
        ISet<DateOnly>? holidays = null)
    {
        if (end < start)
        {
            throw new ArgumentException("Certificate end date must be on or after the start date (inclusive bounds).");
        }

        var days = new List<ExpandedAbsenceDay>();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek == DayOfWeek.Sunday)
            {
                continue;
            }

            if (holidays is not null && holidays.Contains(d))
            {
                continue;
            }

            days.Add(new ExpandedAbsenceDay(d, $"{d.Year:D4}-{d.Month:D2}"));
        }

        return days;
    }

    /// <summary>
    /// Merges overlapping/adjacent certificate ranges before expansion so shared
    /// days are not double-counted. Adjacency (end+1 == next start) merges too.
    /// </summary>
    public static IReadOnlyList<(DateOnly Start, DateOnly End)> MergeOverlaps(
        IEnumerable<(DateOnly Start, DateOnly End)> ranges)
    {
        var ordered = ranges
            .OrderBy(r => r.Start)
            .ThenBy(r => r.End)
            .ToList();
        var merged = new List<(DateOnly Start, DateOnly End)>();
        foreach (var (start, end) in ordered)
        {
            if (end < start)
            {
                throw new ArgumentException("Certificate end date must be on or after the start date (inclusive bounds).");
            }

            if (merged.Count > 0 && start <= merged[^1].End.AddDays(1))
            {
                var prev = merged[^1];
                merged[^1] = (prev.Start, end > prev.End ? end : prev.End);
            }
            else
            {
                merged.Add((start, end));
            }
        }

        return merged;
    }

    /// <summary>Groups expanded days by month key (YYYY-MM), preserving chronological order.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<DateOnly>> GroupByMonth(
        IEnumerable<ExpandedAbsenceDay> days)
    {
        var groups = new Dictionary<string, List<DateOnly>>(StringComparer.Ordinal);
        foreach (var day in days)
        {
            if (!groups.TryGetValue(day.MonthKey, out var list))
            {
                list = [];
                groups[day.MonthKey] = list;
            }

            list.Add(day.Date);
        }

        return groups.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<DateOnly>)kv.Value.OrderBy(d => d).ToList(),
            StringComparer.Ordinal);
    }
}
