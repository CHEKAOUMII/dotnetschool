// Shared staff/students reconstruction (§5.7): pure port of the legacy teacher-name
// sanitizer from js/pages/tracking-teachers-performance.js (sanitizeTeacherName +
// normalizeLoose). Grade sheets imported from spreadsheet files carry junk in the
// teacher column (numbers, class codes like "2BACPC-3", placeholder headers like
// «ملاحظة الأستاذ», "Teacher", "N/A") that must never become a teacher identity.
// The sanitizer is the golden-tested seam: what it rejects here never appears as a
// teacher option or performance row.
using System.Text;

namespace Pencil2.Application.Staff;

public static class TeacherNameSanitizer
{
    /// <summary>
    /// Returns the cleaned display name, or <see cref="string.Empty"/> when the
    /// value is a number, a class-code placeholder, an invalid exact name, or a
    /// name containing a note/observation label — exactly like the legacy page.
    /// </summary>
    public static string Sanitize(string? value)
    {
        // Legacy: underscores become spaces, whitespace collapses, then trim.
        string raw = (value ?? string.Empty)
            .Replace('_', ' ')
            .CollapseWhitespace()
            .Trim();
        if (raw.Length == 0)
        {
            return string.Empty;
        }

        // Pure numbers ("12", "12,5") are column artifacts, not names.
        if (IsPureNumber(raw))
        {
            return string.Empty;
        }

        // Class-code placeholders: TCS, 2BAC, 2BACPC-3, 1BACSM_2 …
        if (IsClassCode(raw))
        {
            return string.Empty;
        }

        string normalized = NormalizeLoose(raw);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        if (InvalidExact.Contains(normalized))
        {
            return string.Empty;
        }

        foreach (string token in InvalidContains)
        {
            if (normalized.Contains(token, StringComparison.Ordinal))
            {
                return string.Empty;
            }
        }

        return raw;
    }

    /// <summary>
    /// Legacy normalizeLoose (tracking-teachers-performance.js): NFD form, Latin
    /// combining marks stripped, trimmed, lowercased, Arabic harakat stripped,
    /// then every character outside [a-z0-9\u0600-\u06FF] removed (spaces too).
    /// </summary>
    public static string NormalizeLoose(string? value)
    {
        string text = value ?? string.Empty;
        if (text.Length == 0)
        {
            return string.Empty;
        }

        StringBuilder builder = new(text.Length);
        foreach (char ch in text.Normalize(NormalizationForm.FormD))
        {
            if (ch is >= (char)0x0300 and <= (char)0x036F)
            {
                continue; // Latin combining diacritics
            }

            builder.Append(ch);
        }

        string lowered = builder.ToString().Trim().ToLowerInvariant();

        builder.Clear();
        foreach (char ch in lowered)
        {
            bool harakat = ch is >= (char)0x064B and <= (char)0x065F;
            bool keep = harakat
                ? false
                : ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or (>= (char)0x0600 and <= (char)0x06FF);
            if (keep)
            {
                builder.Append(ch);
            }
        }

        return builder.ToString();
    }

    private static bool IsPureNumber(string raw) =>
        RegexCache.PureNumber.IsMatch(raw);

    private static bool IsClassCode(string raw) =>
        RegexCache.ClassCode.IsMatch(RegexCache.Whitespace.Replace(raw, string.Empty));

    private static string CollapseWhitespace(this string value) =>
        RegexCache.Whitespace.Replace(value, " ");

    private static partial class RegexCache
    {
        // ^\d+([.,]\d+)?$
        public static readonly System.Text.RegularExpressions.Regex PureNumber = new(
            @"^\d+([.,]\d+)?$",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        // ^(TCS|[12]BAC[A-Z]*)\s*[-_]?\s*\d*$ applied to the whitespace-stripped
        // text (so the inner \s* are already moot), case-insensitive like the /i flag.
        public static readonly System.Text.RegularExpressions.Regex ClassCode = new(
            @"^(TCS|[12]BAC[A-Z]*)[-_]?\d*$",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // \s+
        public static readonly System.Text.RegularExpressions.Regex Whitespace = new(
            @"\s+",
            System.Text.RegularExpressions.RegexOptions.Compiled);
    }

    /// <summary>Placeholder header names that must never become teachers (legacy
    /// invalidExact set, normalized the same way at first use).</summary>
    private static readonly HashSet<string> InvalidExact = new(
        new[]
        {
            "teacher", "teachername", "enseignant", "prof", "professeur",
            "استاذ", "الاستاذ", "الأستاذ", "اساتذ", "ملاحظات", "ملاحظة",
            "ملاحظاتالاستاذ", "ملاحظاتالأستاذ", "notes", "note", "observation",
            "observations", "comment", "comments", "remarque", "remarques",
            "غيرمحدد", "unknown", "na", "n/a",
        }.Select(NormalizeLoose),
        StringComparer.Ordinal);

    /// <summary>Substrings that disqualify a name (legacy invalidContains list):
    /// any note/observation label — «ملاحظة الأستاذ» is a column header, not a teacher.</summary>
    private static readonly string[] InvalidContains =
    [
        "ملاحظات", "ملاحظة", "observation", "comment", "remarque", "notes", "note",
    ];
}
