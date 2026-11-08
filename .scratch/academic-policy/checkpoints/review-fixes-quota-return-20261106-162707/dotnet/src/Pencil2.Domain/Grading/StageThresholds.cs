// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Bands + fail-closed contract ported from js/shared/education/stage-thresholds.js,
// including both official wordings ('حسن جدا' vs 'حسن جداً') which are NOT unified.
namespace Pencil2.Domain.Grading;

/// <summary>Threshold-band lookup result.</summary>
public sealed record ThresholdBandResult(
    bool Ok,
    string? Code,
    string Stage,
    string? Key = null,
    string? Label = null,
    double Min = 0,
    double Max = 0);

public static class StageThresholds
{
    public const double PassMark = 10;
    public const double ScaleMax = 20;
    public const string MentionUnavailableNotice = "التقديرات غير متوفرة لهذا السلك بعد — تُعرض المعدلات بدون تقدير";

    /// <summary>5-band mention scale (dashboards + semester reports).</summary>
    public static readonly IReadOnlyList<(string Key, string Label, double Min, double Max)> MentionBandsQualifiant =
        new (string, string, double, double)[]
        {
            ("excellent", "ممتاز", 16, 20),
            ("veryGood", "حسن جدا", 14, 16),
            ("good", "حسن", 12, 14),
            ("acceptable", "مقبول", 10, 12),
            ("weak", "ضعيف", 0, 10),
        };

    /// <summary>6-band class-report comment scale (official class report).</summary>
    public static readonly IReadOnlyList<(string Key, string Label, double Min, double Max)> GradeCommentBandsQualifiant =
        new (string, string, double, double)[]
        {
            ("excellent", "ممتاز", 16, 20),
            ("veryGood", "حسن جداً", 14, 16),
            ("good", "حسن", 12, 14),
            ("average", "متوسط", 10, 12),
            ("belowAverage", "دون المتوسط", 8, 10),
            ("weak", "ضعيف", 0, 8),
        };

    public static bool IsValidAverage(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value) && value is >= 0 and <= 20;

    /// <summary>System-wide pass check; takes no cycle by design.</summary>
    public static bool IsPassingAverage(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value) && value >= PassMark;

    public static ThresholdBandResult ResolveMentionBand(double average, string? cycleCode)
    {
        var bands = ResolveBands(cycleCode, forComments: false);
        return bands is null ? Fail(cycleCode) : Match(bands, average, NormalizeCycle(cycleCode));
    }

    public static ThresholdBandResult ResolveGradeComment(double average, string? cycleCode)
    {
        var bands = ResolveBands(cycleCode, forComments: true);
        return bands is null ? Fail(cycleCode) : Match(bands, average, NormalizeCycle(cycleCode));
    }

    private static IReadOnlyList<(string Key, string Label, double Min, double Max)>? ResolveBands(
        string? cycleCode, bool forComments)
    {
        string cycle = NormalizeCycle(cycleCode);
        if (cycle.Length == 0 || cycle != CycleCodes.Qualifiant)
        {
            // Collegial (bulletin pending) and primary (no mention scale) fail closed;
            // unknown stages never borrow another stage's vocabulary.
            return null;
        }

        return forComments ? GradeCommentBandsQualifiant : MentionBandsQualifiant;
    }

    private static ThresholdBandResult Fail(string? cycleCode)
    {
        string cycle = NormalizeCycle(cycleCode);
        return cycle.Length == 0
            ? new ThresholdBandResult(false, StageRuleErrorCodes.RulesUnavailable, string.Empty)
            : new ThresholdBandResult(false, StageRuleErrorCodes.MissingRule, cycle);
    }

    private static ThresholdBandResult Match(
        IReadOnlyList<(string Key, string Label, double Min, double Max)> bands,
        double average,
        string stage)
    {
        if (!IsValidAverage(average))
        {
            return new ThresholdBandResult(false, StageRuleErrorCodes.InvalidAverage, stage);
        }

        foreach (var band in bands)
        {
            if (average >= band.Min && (average < band.Max || (band.Max == 20 && average <= 20)))
            {
                return new ThresholdBandResult(true, null, stage, band.Key, band.Label, band.Min, band.Max);
            }
        }

        return new ThresholdBandResult(false, StageRuleErrorCodes.InvalidAverage, stage);
    }

    private static string NormalizeCycle(string? cycleCode) => cycleCode?.Trim() ?? string.Empty;
}
