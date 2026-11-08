// Ported from js/import-center/normalize.js and students-import-parser.js.
// Canonical normalization for digits, keys, student codes, dates, and numbers.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pencil2.Application.ImportCenter;

public static class ImportNormalizer
{
    private static readonly Regex ArabicIndicDigitsRegex = new(@"[\u0660-\u0669\u06F0-\u06F9]", RegexOptions.Compiled);
    private static readonly Regex SchoolYearRegex = new(@"\b(20\d{2})\s*[\/\-_]\s*(20\d{2})\b", RegexOptions.Compiled);
    private static readonly Regex DateYmdRegex = new(@"^(\d{4})[\/\.\-](\d{1,2})[\/\.\-](\d{1,2})$", RegexOptions.Compiled);
    private static readonly Regex DateDmyRegex = new(@"^(\d{1,2})[\/\.\-](\d{1,2})[\/\.\-](\d{4})$", RegexOptions.Compiled);

    public static string Text(object? value)
    {
        if (value is null)
        {
            return string.Empty;
        }

        string raw = value.ToString() ?? string.Empty;
        // Strip unicode directional marks (\u200E, \u200F, \u202A-\u202E)
        raw = Regex.Replace(raw, @"[\u200E\u200F\u202A-\u202E]", string.Empty);
        raw = Regex.Replace(raw, @"\s+", " ");
        return raw.Trim();
    }

    public static string ToLatinDigits(string? value)
    {
        string text = Text(value);
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return ArabicIndicDigitsRegex.Replace(text, match =>
        {
            char ch = match.Value[0];
            int offset = ch >= 0x06F0 ? 0x06F0 : 0x0660;
            return ((char)('0' + (ch - offset))).ToString();
        });
    }

    /// <summary>
    /// Comparison key for importer matching. Deliberately drops <b>all</b> whitespace
    /// (and punctuation); do not swap it for <c>LookupNormalizer.Normalize</c>, which
    /// collapses whitespace to one space and serves the lookup catalogs.
    /// </summary>
    public static string NormalizeKey(string? value)
    {
        string raw = Text(value);
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        string normalized = raw.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }
        string stripped = sb.ToString();

        // Arabic diacritics / tatweel removal
        stripped = Regex.Replace(stripped, @"[\u064B-\u065F\u0670\u0640]", string.Empty);
        // Letter unification
        stripped = Regex.Replace(stripped, @"[\u0623\u0625\u0622\u0671]", "\u0627"); // أ إ آ ٱ -> ا
        stripped = stripped.Replace('\u0624', '\u0648'); // ؤ -> و
        stripped = Regex.Replace(stripped, @"[\u0626\u0649]", "\u064A"); // ئ ى -> ي
        stripped = stripped.Replace('\u0629', '\u0647'); // ة -> ه
        stripped = stripped.ToLowerInvariant();
        stripped = Regex.Replace(stripped, @"[^a-z0-9\u0600-\u06FF]+", string.Empty);

        return stripped;
    }

    public static string FoldArabic(string? value)
    {
        string raw = ToLatinDigits(value);
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        raw = raw.Replace('\u00A0', ' ').Replace('\u202F', ' ');
        raw = Regex.Replace(raw, @"\s+", " ").Trim();
        string normalized = raw.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }
        string stripped = sb.ToString();
        stripped = Regex.Replace(stripped, @"[\u064B-\u065F\u0670\u0640]", string.Empty);
        stripped = Regex.Replace(stripped, @"[\u0623\u0625\u0622\u0671]", "\u0627");
        stripped = stripped.Replace('\u0624', '\u0648');
        stripped = Regex.Replace(stripped, @"[\u0626\u0649]", "\u064A");
        stripped = stripped.Replace('\u0629', '\u0647');
        return stripped;
    }

    public static string NormalizeSchoolName(string? value)
    {
        string raw = FoldArabic(value).ToLowerInvariant();
        raw = Regex.Replace(raw, @"[«»“”""'`]", string.Empty);
        raw = Regex.Replace(raw, @"[()\[\]{}.,،:؛;|/\\_\-]+", " ");
        raw = Regex.Replace(raw, @"\s+", " ");
        return raw.Trim();
    }

    public static string NormalizeStudentCode(object? value)
    {
        string raw = ToLatinDigits(value?.ToString());
        raw = Regex.Replace(raw, @"^'+", string.Empty);
        raw = Regex.Replace(raw, @"\s+", string.Empty);
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        if (Regex.IsMatch(raw, @"^\d+\.0+$"))
        {
            raw = Regex.Replace(raw, @"\.0+$", string.Empty);
        }

        return raw.ToUpperInvariant();
    }

    public static string? NormalizeSchoolYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string latin = ToLatinDigits(value);
        var match = SchoolYearRegex.Match(latin);
        if (match.Success)
        {
            if (int.TryParse(match.Groups[1].Value, out int y1) &&
                int.TryParse(match.Groups[2].Value, out int y2) &&
                y2 == y1 + 1)
            {
                return $"{y1}/{y2}";
            }
        }

        return null;
    }

    public static DateOnly? ParseDateOnly(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is DateOnly dateOnly)
        {
            return dateOnly;
        }

        if (value is DateTime dateTime)
        {
            return DateOnly.FromDateTime(dateTime);
        }

        if (value is double or int or long or decimal)
        {
            double serial = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (serial >= 20000 && serial <= 60000)
            {
                try
                {
                    // Excel base date: 1899-12-30 accounting for the 1900 leap year bug
                    var dt = new DateTime(1899, 12, 30).AddDays(serial);
                    return DateOnly.FromDateTime(dt);
                }
                catch (ArgumentOutOfRangeException)
                {
                    return null;
                }
            }
            return null;
        }

        string raw = ToLatinDigits(value.ToString()).Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        // Try numeric serial string
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedSerial) &&
            parsedSerial >= 20000 && parsedSerial <= 60000)
        {
            try
            {
                var dt = new DateTime(1899, 12, 30).AddDays(parsedSerial);
                return DateOnly.FromDateTime(dt);
            }
            catch (ArgumentOutOfRangeException)
            {
                // continue to string patterns
            }
        }

        var matchYmd = DateYmdRegex.Match(raw);
        if (matchYmd.Success)
        {
            if (int.TryParse(matchYmd.Groups[1].Value, out int y) &&
                int.TryParse(matchYmd.Groups[2].Value, out int m) &&
                int.TryParse(matchYmd.Groups[3].Value, out int d))
            {
                if (m >= 1 && m <= 12 && d >= 1 && d <= 31)
                {
                    try { return new DateOnly(y, m, d); } catch (ArgumentOutOfRangeException) { return null; }
                }
            }
            return null;
        }

        var matchDmy = DateDmyRegex.Match(raw);
        if (matchDmy.Success)
        {
            if (int.TryParse(matchDmy.Groups[1].Value, out int d) &&
                int.TryParse(matchDmy.Groups[2].Value, out int m) &&
                int.TryParse(matchDmy.Groups[3].Value, out int y))
            {
                if (m >= 1 && m <= 12 && d >= 1 && d <= 31)
                {
                    try { return new DateOnly(y, m, d); } catch (ArgumentOutOfRangeException) { return null; }
                }
            }
            return null;
        }

        return null;
    }

    public static string ExcelDateToIso(object? value)
    {
        var date = ParseDateOnly(value);
        return date.HasValue ? date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
    }

    public static double? ParseStrictNumber(object? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value is double d)
        {
            return double.IsFinite(d) ? d : null;
        }

        if (value is int i)
        {
            return i;
        }

        if (value is decimal dec)
        {
            return (double)dec;
        }

        string raw = ToLatinDigits(value.ToString()).Trim();
        if (raw.Length == 0)
        {
            return null;
        }

        // M6: French/English grouping must not silence the value. Strip grouping
        // spaces; when both separators occur, the last one is the decimal point.
        raw = raw
            .Replace("\u00A0", string.Empty, StringComparison.Ordinal)
            .Replace("\u202F", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        int comma = raw.LastIndexOf(',');
        int dot = raw.LastIndexOf('.');
        if (comma >= 0 && dot >= 0)
        {
            raw = comma > dot
                ? raw.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.')
                : raw.Replace(",", string.Empty, StringComparison.Ordinal);
        }
        else if (comma >= 0)
        {
            raw = raw.Replace(',', '.');
        }

        if (!Regex.IsMatch(raw, @"^-?(?:\d+)(?:\.\d+)?$"))
        {
            return null;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) && double.IsFinite(result))
        {
            return result;
        }

        return null;
    }
}
