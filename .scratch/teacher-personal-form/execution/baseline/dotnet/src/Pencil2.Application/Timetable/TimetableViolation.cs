using System.Globalization;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Structured violation emitted when a timetable candidate breaches scheduling rules.
/// Contains rich diagnostic context to identify the affected teacher, class, room, day/time,
/// conflicting lesson, cycle, and baseline lineage.
/// </summary>
public sealed record TimetableViolation
{
    public TimetableViolationKind Kind { get; init; }
    public ViolationSeverity Severity { get; init; }
    public string Message { get; init; }

    public string? Day { get; init; }
    public DayPeriod? Period { get; init; }
    public string? SlotKey { get; init; }

    public string? TeacherKey { get; init; }
    public int? TeacherId { get; init; }

    public string? ClassName { get; init; }
    public string? Subgroup { get; init; }

    public string? Room { get; init; }
    public string? CycleCode { get; init; }

    public string? ActivityId { get; init; }
    public string? ConflictingActivityId { get; init; }

    public string? TargetDescription { get; init; }
    public string? ConflictingDescription { get; init; }

    /// <summary>
    /// True if an equivalent violation already existed in the saved baseline snapshot.
    /// Existing baseline violations are non-blocking unless worsened.
    /// </summary>
    public bool IsBaseline { get; init; }

    /// <summary>
    /// True if this violation represents a new issue or worsened severity compared to baseline.
    /// New or worsened blocking violations cause validation to fail (IsValid = false).
    /// </summary>
    public bool IsWorsened { get; init; }

    /// <summary>
    /// For workload violations, records the observed occupied count.
    /// </summary>
    public int? OccupiedCount { get; init; }

    /// <summary>
    /// Deterministic identity key used to match candidate violations against baseline violations.
    /// </summary>
    public string Fingerprint => ComputeFingerprint();

    public TimetableViolation(
        TimetableViolationKind kind,
        ViolationSeverity severity,
        string message,
        string? day = null,
        DayPeriod? period = null,
        string? slotKey = null,
        string? teacherKey = null,
        int? teacherId = null,
        string? className = null,
        string? subgroup = null,
        string? room = null,
        string? cycleCode = null,
        string? activityId = null,
        string? conflictingActivityId = null,
        string? targetDescription = null,
        string? conflictingDescription = null,
        bool isBaseline = false,
        bool isWorsened = false,
        int? occupiedCount = null)
    {
        Kind = kind;
        Severity = severity;
        Message = message ?? string.Empty;
        Day = day;
        Period = period;
        SlotKey = slotKey;
        TeacherKey = teacherKey;
        TeacherId = teacherId;
        ClassName = className;
        Subgroup = subgroup;
        Room = room;
        CycleCode = cycleCode;
        ActivityId = activityId;
        ConflictingActivityId = conflictingActivityId;
        TargetDescription = targetDescription;
        ConflictingDescription = conflictingDescription;
        IsBaseline = isBaseline;
        IsWorsened = isWorsened;
        OccupiedCount = occupiedCount;
    }

    public TimetableViolation WithBaselineStatus(bool isBaseline, bool isWorsened) =>
        this with { IsBaseline = isBaseline, IsWorsened = isWorsened };

    private string ComputeFingerprint()
    {
        return Kind switch
        {
            TimetableViolationKind.TeacherOverlap =>
                $"{Kind}|{Day}|{Period}|{SlotKey}|{TeacherKey ?? TeacherId?.ToString(CultureInfo.InvariantCulture)}|{FormatIdPair(ActivityId, ConflictingActivityId)}|{CycleCode}",

            TimetableViolationKind.StudentGroupOverlap =>
                $"{Kind}|{Day}|{Period}|{SlotKey}|{ClassName}:{Subgroup}|{FormatIdPair(ActivityId, ConflictingActivityId)}",

            TimetableViolationKind.RoomOverlap =>
                $"{Kind}|{Day}|{Period}|{SlotKey}|{Room}|{FormatIdPair(ActivityId, ConflictingActivityId)}|{CycleCode}",

            TimetableViolationKind.MaxDailyWorkloadExceeded =>
                $"{Kind}|{Day}|{ClassName}:{Subgroup}",

            TimetableViolationKind.InternalGap =>
                $"{Kind}|{Day}|{Period}|{SlotKey}|{TeacherKey}|{ClassName}:{Subgroup}",

            TimetableViolationKind.DuplicateSubject =>
                $"{Kind}|{Day}|{ClassName}:{Subgroup}|{TargetDescription}",

            TimetableViolationKind.DurationOverflow =>
                $"{Kind}|{ActivityId}|{Day}|{Period}|{SlotKey}",

            TimetableViolationKind.MiddayCrossing =>
                $"{Kind}|{ActivityId}|{Day}|{Period}|{SlotKey}",

            TimetableViolationKind.MissingRequiredValue =>
                $"{Kind}|{ActivityId}|{Message}",

            TimetableViolationKind.UnresolvedIdentity =>
                $"{Kind}|{ActivityId}|{TeacherKey}|{Message}",

            _ =>
                $"{Kind}|{ActivityId}|{Day}|{Period}|{SlotKey}|{TargetDescription}"
        };
    }

    private static string FormatIdPair(string? id1, string? id2)
    {
        if (string.IsNullOrEmpty(id1) && string.IsNullOrEmpty(id2))
        {
            return string.Empty;
        }

        string s1 = id1 ?? string.Empty;
        string s2 = id2 ?? string.Empty;

        return string.CompareOrdinal(s1, s2) <= 0
            ? $"{s1}_{s2}"
            : $"{s2}_{s1}";
    }

    public override string ToString() =>
        $"[{Severity}] {Kind} ({Day} {Period} {SlotKey}): {Message}";
}
