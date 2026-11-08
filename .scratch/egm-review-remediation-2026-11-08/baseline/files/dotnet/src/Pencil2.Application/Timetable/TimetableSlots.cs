// M7: slot-to-time maps + consecutive-slot merge. Spec: Electron js/utils.js
// (MORNING_HOUR_MAP, AFTERNOON_HOUR_MAP, CONSECUTIVE_SLOT_MAP) and
// js/shared/timetable-view.js (ttBuildSlotLookup). DB is the SSOT; these maps
// are presentation + merge helpers only.
namespace Pencil2.Application.Timetable;

public enum DayPeriod
{
    Morning,
    Afternoon
}

/// <summary>Slot key (H1..H4) with its day period.</summary>
public sealed record TimetableSlot(string Key, DayPeriod Period)
{
    public string NormalizedKey => Key.ToUpperInvariant();
}

public static class TimetableSlots
{
    public static readonly IReadOnlyDictionary<string, string> MorningHourMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["H1"] = "08:30-09:30",
            ["H2"] = "09:30-10:30",
            ["H3"] = "10:30-11:30",
            ["H4"] = "11:30-12:30",
        };

    public static readonly IReadOnlyDictionary<string, string> AfternoonHourMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["H1"] = "14:30-15:30",
            ["H2"] = "15:30-16:30",
            ["H3"] = "16:30-17:30",
            ["H4"] = "17:30-18:30",
        };

    /// <summary>Consecutive-slot chain used for merging (flat h1..h8 form).</summary>
    public static readonly IReadOnlyDictionary<string, string> ConsecutiveSlotMap =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["h1"] = "h2",
            ["h2"] = "h3",
            ["h3"] = "h4",
            ["h5"] = "h6",
            ["h6"] = "h7",
            ["h7"] = "h8",
        };

    /// <summary>
    /// Time label for a slot key. The Electron timetable stores afternoon hours with the
    /// global h5..h8 keys (PERIOD_MAP in js/utils.js), so those map to the afternoon
    /// labels regardless of the passed period; h1..h4 keep the per-period mapping used by
    /// the per-period timetable editor (H1..H4 within morning or afternoon).
    /// </summary>
    public static string SlotLabel(string key, DayPeriod period)
    {
        string slot = key?.Trim() ?? string.Empty;
        if (slot.Length >= 2
            && (slot[0] is 'h' or 'H')
            && char.IsAsciiDigit(slot[1])
            && slot[1] - '0' is >= 5 and <= 8)
        {
            string afternoonKey = string.Concat("H", (char)('0' + (slot[1] - '0' - 4)));
            if (AfternoonHourMap.TryGetValue(afternoonKey, out string? afternoon))
            {
                return afternoon;
            }
        }

        var map = period == DayPeriod.Afternoon ? AfternoonHourMap : MorningHourMap;
        return map.TryGetValue(slot, out string? label) ? label : slot;
    }

    /// <summary>
    /// Merge consecutive lessons with identical (time, section) into single blocks,
    /// preserving the Electron `{time, section}` merge quirk (rules/timetable.md).
    /// </summary>
    public static IReadOnlyList<MergedBlock> MergeConsecutive(IEnumerable<LessonCell> lessons)
    {
        var ordered = lessons
            .OrderBy(l => l.DayIndex)
            .ThenBy(l => l.Period)
            .ThenBy(l => l.SlotOrder)
            .ToList();

        var merged = new List<MergedBlock>();
        foreach (var lesson in ordered)
        {
            var last = merged.Count > 0 ? merged[^1] : null;
            if (last is not null
                && last.DayIndex == lesson.DayIndex
                && last.Period == lesson.Period
                && last.Section == lesson.Section
                && last.Subject == lesson.Subject
                && last.TeacherKey == lesson.TeacherKey
                && last.Room == lesson.Room
                && IsConsecutive(last.LastSlotKey, lesson.SlotKey))
            {
                last.Extend(lesson.SlotKey);
            }
            else
            {
                merged.Add(new MergedBlock(lesson));
            }
        }

        return merged;
    }

    private static bool IsConsecutive(string previous, string next) =>
        ConsecutiveSlotMap.TryGetValue(previous, out string? expected)
        && string.Equals(expected, next, StringComparison.OrdinalIgnoreCase);
}

public sealed record LessonCell(
    int DayIndex,
    DayPeriod Period,
    string SlotKey,
    int SlotOrder,
    string Section,
    string Subject,
    string TeacherKey,
    string? Room,
    string? CanonicalClassName = null,
    string? Subgroup = null,
    string? OriginalSourceSection = null,
    IReadOnlyList<string>? JointSections = null,
    string? ActivityId = null);

public sealed class MergedBlock
{
    private readonly List<string> _slots = new();

    public MergedBlock(LessonCell first)
    {
        DayIndex = first.DayIndex;
        Period = first.Period;
        Section = first.Section;
        Subject = first.Subject;
        TeacherKey = first.TeacherKey;
        Room = first.Room;
        _slots.Add(first.SlotKey);
    }

    public int DayIndex { get; }
    public DayPeriod Period { get; }
    public string Section { get; }
    public string Subject { get; }
    public string TeacherKey { get; }
    public string? Room { get; }
    public IReadOnlyList<string> SlotKeys => _slots;
    public string LastSlotKey => _slots[^1];
    public int DurationHours => _slots.Count;

    public void Extend(string slotKey) => _slots.Add(slotKey);
}
