using System.Globalization;

namespace Pencil2.Domain.Absences;

/// <summary>One analytics band/bucket over a continuous scale.</summary>
public sealed record AnalyticsBand(string Key, string Label, double Min, double Max, int Count, double Ratio);

/// <summary>
/// Absence aggregation + analytics buckets. Ports the Electron analytics ladder:
/// <list type="bullet">
/// <item><b>Preserved quirk:</b> band max = previous band min − 0.01
/// (<c>max: i === 0 ? 20 : res.bands[i - 1].min - 0.01</c> in analytics.js).
/// Display labels subtract another 0.01 (<c>(row.max - 0.01).toFixed(2)</c>).</item>
/// <item>Ratio buckets are half-open: <c>ratio &gt;= min &amp;&amp; ratio &lt; max</c>
/// (absence-analytics.js), with the top band capped by +Infinity.</item>
/// </list>
/// </summary>
public static class AbsenceAnalytics
{
    /// <summary>
    /// Builds a descending ladder from (key, min, label) rungs. The first (top) rung
    /// keeps <paramref name="scaleMax"/>; every lower rung gets max = previous min − 0.01.
    /// </summary>
    public static IReadOnlyList<AnalyticsBand> BuildLadder(
        IReadOnlyList<(string Key, double Min, string Label)> rungs,
        IEnumerable<double> values,
        double scaleMax = 20.0)
    {
        if (rungs.Count == 0)
        {
            return [];
        }

        var ordered = rungs.OrderByDescending(r => r.Min).ToList();
        var snapshot = values.ToList();
        var bands = new List<AnalyticsBand>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            var rung = ordered[i];
            double max = i == 0 ? scaleMax : ordered[i - 1].Min - 0.01;
            int count = snapshot.Count(v => v >= rung.Min && (i == 0 || v <= max));
            bands.Add(new AnalyticsBand(rung.Key, rung.Label, rung.Min, max, count, 0));
        }

        double total = (double)snapshot.Count;
        return bands
            .Select(b => b with { Ratio = total > 0 ? b.Count / total * 100.0 : 0 })
            .ToList();
    }

    /// <summary>Legacy-compatible display label: top band shows the scale max, others show (max − 0.01).</summary>
    public static string DisplayMaxLabel(AnalyticsBand band, double scaleMax = 20.0) =>
        band.Max == scaleMax
            ? scaleMax.ToString("0", CultureInfo.InvariantCulture)
            : (band.Max - 0.01).ToString("F2", CultureInfo.InvariantCulture);

    /// <summary>
    /// Half-open ratio buckets [min, max): default absence-rate buckets
    /// 0–5 / 5–10 / 10–15 / 15–25 / 25–50 / 50+ (absence-analytics.js).
    /// </summary>
    public static IReadOnlyList<AnalyticsBand> BucketRatios(
        IEnumerable<double> ratios,
        IReadOnlyList<(double Min, double Max, string Label)>? buckets = null)
    {
        var defs = buckets ?? [
            (0.0, 5.0, "0-5%"),
            (5.0, 10.0, "5-10%"),
            (10.0, 15.0, "10-15%"),
            (15.0, 25.0, "15-25%"),
            (25.0, 50.0, "25-50%"),
            (50.0, double.PositiveInfinity, "50%+"),
        ];
        var snapshot = ratios.ToList();
        double total = (double)snapshot.Count;
        return defs
            .Select((b, i) =>
            {
                int count = snapshot.Count(r => r >= b.Min && r < b.Max);
                return new AnalyticsBand($"bucket{i}", b.Label, b.Min, b.Max, count,
                    total > 0 ? count / total * 100.0 : 0);
            })
            .ToList();
    }

    /// <summary>Attendance rate with divide-by-zero guards (Math.max(...,1) in the source).</summary>
    public static double AttendanceRate(double absentHours, double expectedHours) =>
        Math.Max(0, 100.0 * (1.0 - (absentHours / Math.Max(expectedHours, 1.0))));

    /// <summary>Zero-absence count guard: max(0, pool − absent) (absence-analytics.js).</summary>
    public static int ZeroAbsenceCount(int studentPool, int absentCount) =>
        Math.Max(0, Math.Max(studentPool, absentCount) - absentCount);
}
