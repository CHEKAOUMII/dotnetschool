// M7: FET XML timetable import. Spec: js/shared/fet-import.js (FET_DAY_MAPPINGS,
// FET_ARABIC_DAYS, getBaseClassName, ensureFetDaySkeleton). Parses FET-exported
// XML (<Activity> entries with day/hour teachers/subjects/students) into the
// DB-backed timetable model. Note the mixed-case day keys (lundi_m vs Mardi_m).
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Pencil2.Infrastructure.FetParser;

public enum FetDayPeriod
{
    Morning,
    Afternoon
}

public sealed record FetDayMapping(string ArabicDay, FetDayPeriod Period, int DayIndex);

public sealed record FetActivity(
    string DayKey,
    string ArabicDay,
    FetDayPeriod Period,
    int DayIndex,
    string HourKey,
    string TeacherName,
    string Subject,
    string ClassName,
    string BaseClassName,
    string? Room);

public sealed partial class FetXmlParser
{
    /// <summary>FET day attribute name -> Arabic day + period. Case-sensitive keys.</summary>
    public static readonly IReadOnlyDictionary<string, FetDayMapping> DayMappings =
        new Dictionary<string, FetDayMapping>
        {
            ["lundi_m"] = new("الاثنين", FetDayPeriod.Morning, 0),
            ["lundi_s"] = new("الاثنين", FetDayPeriod.Afternoon, 0),
            ["Mardi_m"] = new("الثلاثاء", FetDayPeriod.Morning, 1),
            ["Mardi_s"] = new("الثلاثاء", FetDayPeriod.Afternoon, 1),
            ["Mercredi_m"] = new("الأربعاء", FetDayPeriod.Morning, 2),
            ["Mercredi_s"] = new("الأربعاء", FetDayPeriod.Afternoon, 2),
            ["Jeudi_m"] = new("الخميس", FetDayPeriod.Morning, 3),
            ["Jeudi_s"] = new("الخميس", FetDayPeriod.Afternoon, 3),
            ["Vendredi_m"] = new("الجمعة", FetDayPeriod.Morning, 4),
            ["Vendredi_s"] = new("الجمعة", FetDayPeriod.Afternoon, 4),
            ["Samedi_m"] = new("السبت", FetDayPeriod.Morning, 5),
            ["Samedi_s"] = new("السبت", FetDayPeriod.Afternoon, 5),
        };

    public static readonly IReadOnlyList<string> ArabicDays = new[]
    {
        "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت",
    };

    /// <summary>
    /// Strip FET grouping suffixes (:G1, :G2) only; keep class numbers like -1.
    /// Mirrors getBaseClassName.
    /// </summary>
    public static string GetBaseClassName(string? className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return string.Empty;
        }

        return GroupSuffixRegex().Replace(className.Trim(), string.Empty).Trim();
    }

    public static IReadOnlyList<FetActivity> Parse(XDocument doc, List<string> unmappedDays)
    {
        var activities = new List<FetActivity>();
        foreach (var activity in doc.Descendants("Activity"))
        {
            string day = (string?)activity.Attribute("Day") ?? string.Empty;
            string hour = (string?)activity.Attribute("Hour") ?? string.Empty;
            if (!DayMappings.TryGetValue(day, out var mapping))
            {
                if (!unmappedDays.Contains(day, StringComparer.Ordinal))
                {
                    unmappedDays.Add(day);
                }

                continue;
            }

            string className = (string?)activity.Element("Students") ?? string.Empty;
            activities.Add(new FetActivity(
                day,
                mapping.ArabicDay,
                mapping.Period,
                mapping.DayIndex,
                NormalizeHour(hour),
                (string?)activity.Element("Teacher") ?? string.Empty,
                (string?)activity.Element("Subject") ?? string.Empty,
                className,
                GetBaseClassName(className),
                (string?)activity.Element("Room")));
        }

        return activities;
    }

    private static string NormalizeHour(string hour)
    {
        string h = hour.Trim().ToUpperInvariant();
        return h.StartsWith('H') ? h : $"H{h}";
    }

    [GeneratedRegex(@":[Gg]\d+$")]
    private static partial Regex GroupSuffixRegex();
}
