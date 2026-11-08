// Shared staff/students reconstruction (§4): affected-sections resolver.
// Ports js/shared/timetable-utils.js (ttGetPeriodEntries, TT_DAY_NAMES) plus
// the staff-attendance.js day readers: affected-sections collection (dedupe +
// sort), getScheduleForDay (merge consecutive periods for the same section)
// and getSchedulableDatesInRange (dates with >=1 lesson in the period; when
// the lesson list is empty every date is kept — the legacy no-timetable /
// no-teacher-match fallback). Pure and fully tested; no business decisions.
using Pencil2.Application.Timetable;
using Pencil2.Domain.Staff;

namespace Pencil2.Application.Staff;

/// <summary>Date-range plan: schedulable dates plus legacy reporting fields.</summary>
public sealed record SchedulableRange(
    IReadOnlyList<DateOnly> Dates,
    int SkippedCount,
    bool FilteredByTimetable);

public static class AffectedSectionsResolver
{
    /// <summary>Arabic day names indexed like JS <c>getDay()</c> (Sunday = 0).</summary>
    public static readonly IReadOnlyList<string> DayNames = new[]
    {
        "الأحد", "الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت",
    };

    /// <summary>Arabic name for a weekday (legacy <c>ttGetDayName</c>).</summary>
    public static string DayName(DayOfWeek day) => DayNames[(int)day];

    /// <summary>Legacy <c>ttGetPeriodEntries</c>: which half-days a period selects.</summary>
    public static bool MatchesPeriod(DayPeriod lessonPeriod, AbsencePeriod period) => period switch
    {
        AbsencePeriod.FullDay => true,
        AbsencePeriod.Morning => lessonPeriod == DayPeriod.Morning,
        AbsencePeriod.Afternoon => lessonPeriod == DayPeriod.Afternoon,
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, "Unknown absence period."),
    };

    /// <summary>
    /// Affected sections for one teacher/day/period: normalized
    /// (<see cref="SectionNameNormalizer"/>), deduped, sorted. Lessons without a
    /// subject are ignored, like the legacy reader. Empty when there is no data.
    /// </summary>
    public static IReadOnlyList<string> GetSectionsForDay(
        IEnumerable<StaffLesson> lessons, DayOfWeek day, AbsencePeriod period)
    {
        ArgumentNullException.ThrowIfNull(lessons);
        HashSet<string> sections = new(StringComparer.Ordinal);
        foreach (StaffLesson lesson in lessons)
        {
            if (lesson.Day != day || !MatchesPeriod(lesson.Period, period))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(lesson.Subject))
            {
                continue;
            }

            string section = SectionNameNormalizer.Normalize(lesson.Section);
            if (section.Length > 0)
            {
                sections.Add(section);
            }
        }

        return sections.OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Schedule blocks for one teacher/day/period, e.g.
    /// <c>["08:30-10:30", "14:30-15:30"]</c>. Consecutive slots with the same
    /// section merge into one block (legacy <c>mergeConsecutivePeriods</c>);
    /// slots dedupe on <c>time|section</c> first. Unknown slot keys fall back to
    /// the raw key, like legacy <c>hourMap[h] || h</c>.
    /// </summary>
    public static IReadOnlyList<string> GetScheduleForDay(
        IEnumerable<StaffLesson> lessons, DayOfWeek day, AbsencePeriod period)
    {
        ArgumentNullException.ThrowIfNull(lessons);
        List<(string Time, string Section)> slots = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (StaffLesson lesson in lessons)
        {
            if (lesson.Day != day || !MatchesPeriod(lesson.Period, period))
            {
                continue;
            }

            string time = TimetableSlots.SlotLabel(lesson.SlotKey, lesson.Period);
            string section = SectionNameNormalizer.Normalize(lesson.Section);
            string key = string.Concat(time, "|", section);
            if (seen.Add(key))
            {
                slots.Add((time, section));
            }
        }

        return MergeConsecutivePeriods(slots);
    }

    /// <summary>
    /// Schedulable dates in <paramref name="from"/>..<paramref name="to"/>
    /// (inclusive): dates where the teacher has >=1 lesson with a subject in
    /// the period. When <paramref name="lessons"/> is empty every date is kept
    /// with <c>FilteredByTimetable=false</c> (legacy no-timetable fallback).
    /// A reversed range normalizes to a single day (<c>to = from</c>), like the
    /// legacy range UI. Holidays are not checked (PQ-A2).
    /// </summary>
    public static SchedulableRange SelectSchedulableDates(
        IEnumerable<StaffLesson> lessons, DateOnly from, DateOnly to, AbsencePeriod period)
    {
        ArgumentNullException.ThrowIfNull(lessons);
        if (to < from)
        {
            to = from;
        }

        List<DateOnly> allDates = new();
        for (DateOnly date = from; date <= to; date = date.AddDays(1))
        {
            allDates.Add(date);
        }

        List<StaffLesson> list = lessons.ToList();
        if (list.Count == 0)
        {
            return new SchedulableRange(allDates, 0, false);
        }

        List<DateOnly> dates = allDates
            .Where(date => list.Any(lesson =>
                lesson.Day == date.DayOfWeek
                && MatchesPeriod(lesson.Period, period)
                && !string.IsNullOrWhiteSpace(lesson.Subject)))
            .ToList();
        return new SchedulableRange(dates, Math.Max(0, allDates.Count - dates.Count), true);
    }

    /// <summary>
    /// Ports <c>mergeConsecutivePeriods</c>: sorts slots by start time, then
    /// merges runs where the next start equals the running end and the section
    /// matches. Unparsable times are dropped unless every slot is unparsable,
    /// in which case raw times are returned (legacy-faithful).
    /// </summary>
    internal static IReadOnlyList<string> MergeConsecutivePeriods(
        IReadOnlyList<(string Time, string Section)> slots)
    {
        if (slots.Count == 0)
        {
            return Array.Empty<string>();
        }

        if (slots.Count == 1)
        {
            return new[] { slots[0].Time };
        }

        List<(string Start, string End, string Section)> parsed = slots
            .Select(slot =>
            {
                string[] parts = slot.Time.Split('-');
                return parts.Length == 2
                    ? (Start: parts[0].Trim(), End: parts[1].Trim(), slot.Section)
                    : default;
            })
            .Where(item => item != default)
            .OrderBy(item => item.Start, StringComparer.Ordinal)
            .ToList();

        if (parsed.Count == 0)
        {
            return slots.Select(slot => slot.Time).ToList();
        }

        List<(string Start, string End, string Section)> merged = new() { parsed[0] };
        for (int i = 1; i < parsed.Count; i++)
        {
            (string start, string end, string section) = parsed[i];
            (string lastStart, string lastEnd, string lastSection) = merged[^1];
            if (string.Equals(section, lastSection, StringComparison.Ordinal)
                && string.Equals(start, lastEnd, StringComparison.Ordinal))
            {
                merged[^1] = (lastStart, end, lastSection);
            }
            else
            {
                merged.Add(parsed[i]);
            }
        }

        return merged.Select(block => string.Concat(block.Start, "-", block.End)).ToList();
    }
}
