namespace Pencil2.Application.Timetable;

/// <summary>
/// Categories of timetable rule violations.
/// </summary>
public enum TimetableViolationKind
{
    /// <summary>Same teacher assigned to overlapping distinct activities.</summary>
    TeacherOverlap,

    /// <summary>Overlapping student group resources (whole-class vs subgroup, or same subgroup).</summary>
    StudentGroupOverlap,

    /// <summary>Overlapping bookings of the same room.</summary>
    RoomOverlap,

    /// <summary>Lesson duration overflows the 4-period half-day boundary (exceeds H4).</summary>
    DurationOverflow,

    /// <summary>Lesson crosses the midday lunch break boundary between morning and afternoon.</summary>
    MiddayCrossing,

    /// <summary>Occupied periods for a class or student group on a single day exceed the policy maximum.</summary>
    MaxDailyWorkloadExceeded,

    /// <summary>Unoccupied slot strictly between the first and last occupied lessons in a half-day.</summary>
    InternalGap,

    /// <summary>Class or student group scheduled for multiple sessions of the same subject on the same day.</summary>
    DuplicateSubject,

    /// <summary>Mandatory scheduling attributes (subject, class/group, teacher, span) are missing.</summary>
    MissingRequiredValue,

    /// <summary>Teacher or subject reference could not be matched to an active database catalog entity.</summary>
    UnresolvedIdentity,

    /// <summary>Lesson placed at an invalid day or slot position.</summary>
    InvalidPosition
}
