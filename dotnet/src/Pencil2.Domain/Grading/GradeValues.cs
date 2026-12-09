// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Value rules ported from js/student-averages.js (isGradeEntered, round2,
// formatAverage) and js/student-profile/pure.js (gradeHex).
using System.Globalization;

namespace Pencil2.Domain.Grading;

/// <summary>Grade-value primitives shared by the averaging engines.</summary>
public static class GradeValues
{
    public const string AveragePlaceholder = "—";
    public const double MinGrade = 0;
    public const double MaxGrade = 20;

    /// <summary>grades.absence value for a justified absence (no mark is stored).</summary>
    public const string JustifiedAbsence = "justified";

    /// <summary>
    /// Entered-vs-placeholder discriminator on the RAW value, before coercion.
    /// A genuine 0 / "0" (exam absence/cheating) is ENTERED and counts.
    /// </summary>
    public static bool IsGradeEntered(object? raw) =>
        raw switch
        {
            null => false,
            double d => double.IsFinite(d),
            float f => float.IsFinite(f),
            sbyte or byte or short or ushort or int or uint or long or ulong or decimal => true,
            string s => !string.IsNullOrWhiteSpace(s)
                && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                && double.IsFinite(parsed),
            _ => false,
        };

    /// <summary>Coerces an entered value to double; null when not entered.</summary>
    public static double? CoerceEntered(object? raw)
    {
        if (!IsGradeEntered(raw))
        {
            return null;
        }

        return Convert.ToDouble(raw, CultureInfo.InvariantCulture);
    }

    /// <summary>JS Math.round(x*100)/100 parity: half-up (towards +∞).</summary>
    public static double Round2(double value) => Math.Floor(value * 100 + 0.5) / 100;

    public static double MaximumForCycle(string? cycle) => cycle == CycleCodes.Primary ? 10 : MaxGrade;

    public static bool IsInRange(double value, string? cycle) => value >= MinGrade && value <= MaximumForCycle(cycle);

    public static bool IsValidEntry(double? mark, string? absence, string? cycle) =>
        (mark is null || IsInRange(mark.Value, cycle)) &&
        (absence is null || (absence == JustifiedAbsence && mark is null));

    public static bool IsInRange(double value) => value is >= MinGrade and <= MaxGrade;

    /// <summary>Display text + color; placeholders never receive a grade color.</summary>
    public static (string Text, string? Color) FormatAverage(double? value) =>
        value is { } v && !double.IsNaN(v) && !double.IsInfinity(v) && IsInRange(v)
            ? (Round2(v).ToString("F2", CultureInfo.InvariantCulture), GradeHex(GradeBands.Classify(v)))
            : (AveragePlaceholder, null);

    public static string FormatResultAverage(double? value, string? cycle)
    {
        if (cycle != CycleCodes.Primary)
        {
            return FormatAverage(value).Text;
        }

        return value is { } mark && IsInRange(mark, cycle)
            ? Round2(mark).ToString("F2", CultureInfo.InvariantCulture) + "/10"
            : AveragePlaceholder;
    }

    public static string GradeHex(double value) => GradeHex(GradeBands.Classify(value));

    public static string GradeHex(GradeBand band) =>
        band switch
        {
            GradeBand.Excellent => "#4caf50",
            GradeBand.Good => "#8bc34a",
            GradeBand.Average => "#ff9800",
            GradeBand.Pass => "#ffc107",
            GradeBand.Poor or _ => "#f44336",
        };
}
