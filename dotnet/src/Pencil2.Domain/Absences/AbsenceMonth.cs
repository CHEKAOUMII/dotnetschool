using System.Globalization;
using System.Text.RegularExpressions;

namespace Pencil2.Domain.Absences;

/// <summary>
/// Absence month value: "1"-"12", "YYYY-MM", or annual
/// (سنوي/annuel/annual). Ports <c>validateAbsenceMonth</c> and
/// <c>canonicalMonth</c> from the Electron app.
/// </summary>
public static partial class AbsenceMonth
{
    public const string AnnualCanonical = "سنوي";

    /// <summary>Checks whether the month value is valid (empty is allowed).</summary>
    public static bool IsValid(string? value)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return true;
        }

        if (AnnualPattern().IsMatch(text))
        {
            return true;
        }

        if (PlainNumberPattern().IsMatch(text))
        {
            int n = int.Parse(text, CultureInfo.InvariantCulture);
            if (n is >= 1 and <= 12)
            {
                return true;
            }
        }
        else if (YearMonthPattern().IsMatch(text))
        {
            int monthNum = int.Parse(text.AsSpan(5, 2), CultureInfo.InvariantCulture);
            if (monthNum is >= 1 and <= 12)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Throws <see cref="ArgumentException"/> when invalid; empty is allowed (date may carry the row).</summary>
    public static void Validate(string? value)
    {
        if (!IsValid(value))
        {
            throw new ArgumentException("month: صيغة الشهر غير صحيحة (رقم 1-12 أو YYYY-MM أو «سنوي»)", nameof(value));
        }
    }

    /// <summary>
    /// Canonical form used by the replace-by-year coverage guard:
    /// annual words collapse to سنوي, YYYY-MM collapses to the month number.
    /// </summary>
    public static string Canonicalize(string? value)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (AnnualPattern().IsMatch(text))
        {
            return AnnualCanonical;
        }

        var m = YearMonthCapturePattern().Match(text);
        if (m.Success)
        {
            int month = int.Parse(m.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
            // M: only canonicalize a valid 1-12 month; otherwise "2024-13"
            // would key the coverage guard as "13" while Validate rejects it.
            if (month is >= 1 and <= 12)
            {
                return month.ToString(CultureInfo.InvariantCulture);
            }
        }

        if (int.TryParse(text, CultureInfo.InvariantCulture, out int n) && n is >= 1 and <= 12)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }

        return text;
    }

    [GeneratedRegex("^(سنوي|annuel|annual)$", RegexOptions.IgnoreCase)]
    private static partial Regex AnnualPattern();

    [GeneratedRegex(@"^\d{1,2}$")]
    private static partial Regex PlainNumberPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}$")]
    private static partial Regex YearMonthPattern();

    [GeneratedRegex(@"^(\d{4})-(\d{1,2})$")]
    private static partial Regex YearMonthCapturePattern();
}
