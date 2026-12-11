using System.Globalization;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences;

public enum WeeklyScheduleMode
{
    SplitMorningAfternoon,
    Continuous,
}

public enum WeeklyRecordedAbsenceMode
{
    Show,
    Shade,
    Hide,
}

public sealed record WeeklyOption<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One timetable slot in the generated weekly attendance register.</summary>
public sealed record WeeklySlot(
    string Day,
    DateOnly Date,
    int DayIndex,
    string PeriodLabel,
    string StartTime,
    string Subject,
    IReadOnlyList<string> AttendanceSlots,
    DayPeriod Period = DayPeriod.Morning,
    int SlotNumber = 0)
{
    public string DateText => Date.ToString("dd/MM", CultureInfo.InvariantCulture);
    public string DayHeader => $"{Day} — {DateText}";
    public string CompactHeader => string.IsNullOrWhiteSpace(Subject)
        ? PeriodLabel
        : $"{PeriodLabel}\n{Subject}";
    public string SlotHeader => string.IsNullOrWhiteSpace(Subject)
        ? $"{PeriodLabel}\n{StartTime}"
        : $"{PeriodLabel}\n{StartTime}\n{Subject}";
}

/// <summary>One student/slot value after registered absences have been applied.</summary>
public sealed record WeeklySheetCell(
    WeeklySlot Slot,
    AbsenceType? AbsenceType,
    bool IsAbsent,
    WeeklyRecordedAbsenceMode RecordedMode)
{
    public bool IsJustified => AbsenceType == global::Pencil2.Domain.Absences.AbsenceType.Justified;

    public string DisplayMark
    {
        get
        {
            if (!IsAbsent || RecordedMode != WeeklyRecordedAbsenceMode.Show)
            {
                return string.Empty;
            }

            return IsJustified
                ? AbsenceWeeklyViewModel.JustifiedMark
                : AbsenceWeeklyViewModel.UnjustifiedMark;
        }
    }

    public bool IsShaded => IsAbsent && RecordedMode == WeeklyRecordedAbsenceMode.Shade;

    public string AccessibleDescription => IsAbsent
        ? $"{(IsJustified ? "غياب مبرر" : "غياب غير مبرر")} — {Slot.Day} {Slot.PeriodLabel}"
        : string.Empty;
}

/// <summary>One row in the printable weekly register.</summary>
public sealed record WeeklySheetRow(
    string StudentCode,
    string FullName,
    IReadOnlyList<string> DayMarks,
    int OrderNumber = 0,
    IReadOnlyList<WeeklySheetCell>? Cells = null)
{
    public IReadOnlyList<WeeklySheetCell> SlotCells => Cells ?? [];
}

public sealed record WeeklyAbsenceSheetData(
    string SchoolYear,
    string CycleLabel,
    string Section,
    string? Level,
    DateOnly WeekStart,
    DateOnly WeekEnd,
    IReadOnlyList<WeeklySlot> Slots,
    IReadOnlyList<WeeklySheetRow> Rows,
    WeeklyScheduleMode ScheduleMode,
    WeeklyRecordedAbsenceMode RecordedMode,
    DateTimeOffset CapturedAt,
    DocumentBrandingSnapshot? Branding = null,
    bool ShowSeal = false)
{
    public bool IsEmpty => Rows.Count == 0;
}

internal static class AbsenceSlotMapping
{
    private static readonly char[] SlotSeparators = [',', ' ', ';'];

    private static readonly Dictionary<(DayPeriod Period, string Slot), string[]> AttendanceSlots =
        new Dictionary<(DayPeriod Period, string Slot), string[]>
        {
            [(DayPeriod.Morning, "H1")] = ["8-9", "9-10"],
            [(DayPeriod.Morning, "H2")] = ["9-10", "10-11"],
            [(DayPeriod.Morning, "H3")] = ["10-11", "11-12"],
            [(DayPeriod.Morning, "H4")] = ["11-12", "12-13"],
            [(DayPeriod.Afternoon, "H1")] = ["14-15", "15-16"],
            [(DayPeriod.Afternoon, "H2")] = ["15-16", "16-17"],
            [(DayPeriod.Afternoon, "H3")] = ["16-17", "17-18"],
            [(DayPeriod.Afternoon, "H4")] = ["17-18", "18-19"],
        };

    // Disjoint partition of all 11 daily slots (8-9..18-19) across the 8 weekly slots so a single-hour
    // absence marks exactly one weekly cell and 13-14 is never dropped.
    private static readonly Dictionary<(DayPeriod Period, string Slot), string[]> WeeklyAttendanceSlots =
        new Dictionary<(DayPeriod Period, string Slot), string[]>
        {
            [(DayPeriod.Morning, "H1")] = ["8-9"],
            [(DayPeriod.Morning, "H2")] = ["9-10"],
            [(DayPeriod.Morning, "H3")] = ["10-11"],
            [(DayPeriod.Morning, "H4")] = ["11-12", "12-13"],
            [(DayPeriod.Afternoon, "H1")] = ["13-14", "14-15"],
            [(DayPeriod.Afternoon, "H2")] = ["15-16"],
            [(DayPeriod.Afternoon, "H3")] = ["16-17"],
            [(DayPeriod.Afternoon, "H4")] = ["17-18", "18-19"],
        };

    public static IReadOnlyList<string> AttendanceSlotsFor(DayPeriod period, string slotKey) =>
        LookupSlots(AttendanceSlots, period, slotKey);

    public static IReadOnlyList<string> WeeklyAttendanceSlotsFor(DayPeriod period, string slotKey) =>
        LookupSlots(WeeklyAttendanceSlots, period, slotKey);

    public static HashSet<string> ParseRecordedSlots(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        return raw
            .Split(SlotSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string[] LookupSlots(
        Dictionary<(DayPeriod Period, string Slot), string[]> map,
        DayPeriod period,
        string slotKey)
    {
        string normalized = (slotKey ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 2 && normalized[0] == 'H'
            && normalized[1] is >= '5' and <= '8')
        {
            if (period != DayPeriod.Afternoon)
            {
                return [];
            }
            normalized = $"H{normalized[1] - '4'}";
        }

        return map.TryGetValue((period, normalized), out string[]? slots)
            ? slots
            : [];
    }
}
