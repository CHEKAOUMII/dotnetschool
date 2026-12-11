// Pencil2 — legacy grade subject suffixes (design §3.2, §6.2).
// Old imports encoded the assessment in grades.subject; the backfill reads that
// suffix once so the new assessment column can be populated without guessing.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Pencil2.Application.Grading;

public static class LegacyAssessmentSuffix
{
    private static readonly Regex ExamSuffix = new(
        @"\(\s*فرض\s*([0-9٠-٩]+)\s*\)\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex OralSuffix = new(
        @"\(\s*الفرض\s*الشفهي\s*\)\s*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ActivitySuffix = new(
        @"\(\s*الأنشطة\s*المندمجة\s*\)\s*$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns the assessment code encoded in the subject suffix, or null when the
    /// subject carries none (or an unsupported one). Digits 1–4 map to EXAM_1..4.
    /// </summary>
    public static string? Parse(string? subject)
    {
        string value = (subject ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return null;
        }

        if (ActivitySuffix.IsMatch(value))
        {
            return "ACTIVITIES";
        }

        if (OralSuffix.IsMatch(value))
        {
            return "ORAL";
        }

        Match exam = ExamSuffix.Match(value);
        if (!exam.Success)
        {
            return null;
        }

        string digits = new(exam.Groups[1].Value.Select(ToAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && number is >= 1 and <= 4 ? $"EXAM_{number}" : null;
    }

    private static char ToAsciiDigit(char value) =>
        value is >= '٠' and <= '٩' ? (char)('0' + (value - '٠')) : value;
}
