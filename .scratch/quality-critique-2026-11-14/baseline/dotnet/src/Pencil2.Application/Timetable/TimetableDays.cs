using System.Text;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Normalization and ordering for Moroccan school timetable days.
/// Standard week runs Monday through Saturday (الاثنين..السبت).
/// Sunday (الأحد) is supported for legacy compatibility.
/// </summary>
public static class TimetableDays
{
    public const string Monday = "الاثنين";
    public const string Tuesday = "الثلاثاء";
    public const string Wednesday = "الأربعاء";
    public const string Thursday = "الخميس";
    public const string Friday = "الجمعة";
    public const string Saturday = "السبت";
    public const string Sunday = "الأحد";

    /// <summary>
    /// Standard six-day Moroccan school week: Monday through Saturday.
    /// </summary>
    public static readonly IReadOnlyList<string> StandardDays =
    [
        Monday,
        Tuesday,
        Wednesday,
        Thursday,
        Friday,
        Saturday,
    ];

    /// <summary>
    /// All recognized days, including legacy Sunday.
    /// </summary>
    public static readonly IReadOnlyList<string> AllDays =
    [
        Monday,
        Tuesday,
        Wednesday,
        Thursday,
        Friday,
        Saturday,
        Sunday,
    ];

    private static readonly Dictionary<string, (string Arabic, DayOfWeek DayOfWeek, int Index)> Lookup =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [Monday] = (Monday, DayOfWeek.Monday, 0),
            [Tuesday] = (Tuesday, DayOfWeek.Tuesday, 1),
            [Wednesday] = (Wednesday, DayOfWeek.Wednesday, 2),
            [Thursday] = (Thursday, DayOfWeek.Thursday, 3),
            [Friday] = (Friday, DayOfWeek.Friday, 4),
            [Saturday] = (Saturday, DayOfWeek.Saturday, 5),
            [Sunday] = (Sunday, DayOfWeek.Sunday, 6),

            // English variants
            ["monday"] = (Monday, DayOfWeek.Monday, 0),
            ["mon"] = (Monday, DayOfWeek.Monday, 0),
            ["tuesday"] = (Tuesday, DayOfWeek.Tuesday, 1),
            ["tue"] = (Tuesday, DayOfWeek.Tuesday, 1),
            ["wednesday"] = (Wednesday, DayOfWeek.Wednesday, 2),
            ["wed"] = (Wednesday, DayOfWeek.Wednesday, 2),
            ["thursday"] = (Thursday, DayOfWeek.Thursday, 3),
            ["thu"] = (Thursday, DayOfWeek.Thursday, 3),
            ["friday"] = (Friday, DayOfWeek.Friday, 4),
            ["fri"] = (Friday, DayOfWeek.Friday, 4),
            ["saturday"] = (Saturday, DayOfWeek.Saturday, 5),
            ["sat"] = (Saturday, DayOfWeek.Saturday, 5),
            ["sunday"] = (Sunday, DayOfWeek.Sunday, 6),
            ["sun"] = (Sunday, DayOfWeek.Sunday, 6),
        };

    public static bool IsKnownDay(string? day) =>
        !string.IsNullOrWhiteSpace(day) && TryNormalizeDay(day, out _, out _);

    public static bool IsStandardDay(string? day) =>
        TryNormalizeDay(day, out string normalized, out _) && normalized != Sunday;

    public static bool TryNormalizeDay(
        string? input,
        out string normalizedArabic,
        out DayOfWeek dayOfWeek)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            normalizedArabic = string.Empty;
            dayOfWeek = DayOfWeek.Monday;
            return false;
        }

        string trimmed = input.Trim().Normalize(NormalizationForm.FormKC);
        if (Lookup.TryGetValue(trimmed, out var match))
        {
            normalizedArabic = match.Arabic;
            dayOfWeek = match.DayOfWeek;
            return true;
        }

        // Handle common Arabic orthography variations (e.g. without hamza or with different alef)
        string simplified = StripDiacriticsAndAlef(trimmed);
        foreach (var pair in Lookup)
        {
            if (string.Equals(StripDiacriticsAndAlef(pair.Key), simplified, StringComparison.OrdinalIgnoreCase))
            {
                normalizedArabic = pair.Value.Arabic;
                dayOfWeek = pair.Value.DayOfWeek;
                return true;
            }
        }

        normalizedArabic = string.Empty;
        dayOfWeek = DayOfWeek.Monday;
        return false;
    }

    public static string NormalizeDay(string? input)
    {
        if (TryNormalizeDay(input, out string normalized, out _))
        {
            return normalized;
        }

        throw new TimetableSpanException(
            $"Unrecognized or unsupported day name '{input}'. Supported days are Monday through Saturday (الاثنين..السبت).");
    }

    public static DayOfWeek ToDayOfWeek(string arabicDay)
    {
        if (TryNormalizeDay(arabicDay, out _, out DayOfWeek dayOfWeek))
        {
            return dayOfWeek;
        }

        throw new TimetableSpanException(
            $"Cannot convert unrecognized day '{arabicDay}' to DayOfWeek.");
    }

    public static string FromDayOfWeek(DayOfWeek dayOfWeek) =>
        dayOfWeek switch
        {
            DayOfWeek.Monday => Monday,
            DayOfWeek.Tuesday => Tuesday,
            DayOfWeek.Wednesday => Wednesday,
            DayOfWeek.Thursday => Thursday,
            DayOfWeek.Friday => Friday,
            DayOfWeek.Saturday => Saturday,
            DayOfWeek.Sunday => Sunday,
            _ => throw new ArgumentOutOfRangeException(nameof(dayOfWeek), dayOfWeek, null),
        };

    public static int DayIndex(string arabicDay)
    {
        if (TryNormalizeDay(arabicDay, out _, out DayOfWeek dayOfWeek))
        {
            return dayOfWeek switch
            {
                DayOfWeek.Monday => 0,
                DayOfWeek.Tuesday => 1,
                DayOfWeek.Wednesday => 2,
                DayOfWeek.Thursday => 3,
                DayOfWeek.Friday => 4,
                DayOfWeek.Saturday => 5,
                DayOfWeek.Sunday => 6,
                _ => -1,
            };
        }

        return -1;
    }

    private static string StripDiacriticsAndAlef(string s) =>
        s.Replace("أ", "ا", StringComparison.Ordinal)
         .Replace("إ", "ا", StringComparison.Ordinal)
         .Replace("آ", "ا", StringComparison.Ordinal)
         .Replace("ى", "ي", StringComparison.Ordinal)
         .Replace("ة", "ه", StringComparison.Ordinal);
}
