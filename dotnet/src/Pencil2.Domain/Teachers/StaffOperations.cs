// Shared staff/students reconstruction (§5.4–5.7) + staff-section rebuild plan §4.1:
// daily absence/late events (staff_attendance), lost-timetable-session compensation
// rows (compensation_tracking) and the read-only support_sessions import copy.
// Legacy column names are authoritative (schema.final.sql staff_attendance L471,
// compensation_tracking L33, support_sessions L705). Attendance rows are user data:
// audited + soft delete (PF-6). Compensation rows are never deleted by the UI (only
// toggled) and are keyed legacy-faithfully on teacher_name (R-name, accepted).
// support_sessions is a read-only import copy of an Electron table (no audit).

using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;

namespace Pencil2.Domain.Teachers;

/// <summary>
/// One absence or late event (legacy <c>staff_attendance</c>). Legacy has no unique
/// key: the repository applies the application-level conflict check (same teacher
/// identity + date + type, plus <c>absence_period</c> for absences) inside the save
/// transaction and reports duplicates instead of failing.
/// </summary>
public sealed class StaffAttendanceRecord : AuditableEntity, IAudited
{
    public int? TeacherId { get; set; }

    public string? TeacherName { get; set; }

    public string? Subject { get; set; }

    public DateOnly AttendanceDate { get; set; }

    public AttendanceType Type { get; set; } = AttendanceType.Absence;

    /// <summary>Half-day selector; only meaningful for absences (late spans its slot).</summary>
    public AbsencePeriod AbsencePeriod { get; set; } = AbsencePeriod.FullDay;

    /// <summary>Legacy <c>arrival_time</c> TEXT ("HH:MM"), late records only.</summary>
    public string? ArrivalTime { get; set; }

    /// <summary>Late duration in minutes (1–480), late records only.</summary>
    public int? LateDuration { get; set; }

    public string? Reason { get; set; }

    public string? Notes { get; set; }

    public string SchoolYear { get; set; } = string.Empty;
}

/// <summary>
/// One lost timetable session to compensate (legacy <c>compensation_tracking</c>).
/// Unique legacy key: (absence_date, teacher_name, section, period_slot, school_year) —
/// seeding is idempotent insert-ignore on it. <see cref="TeacherId"/>,
/// <see cref="Reason"/> and <see cref="CycleCode"/> extend the legacy shape (plan §3)
/// and stay NULL for imported rows.
/// </summary>
public sealed class CompensationSession : AuditableEntity, IAudited, ICycleScoped
{
    public DateOnly AbsenceDate { get; set; }

    public int? TeacherId { get; set; }

    public string TeacherName { get; set; } = string.Empty;

    public string Section { get; set; } = string.Empty;

    /// <summary>Timetable slot key h1..h8 (legacy <c>period_slot</c>).</summary>
    public string PeriodSlot { get; set; } = string.Empty;

    public string? PeriodTime { get; set; }

    public string? Subject { get; set; }

    public bool Compensated { get; set; }

    public DateOnly? CompensatedDate { get; set; }

    public string? Reason { get; set; }

    public string? Notes { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public string? CycleCode { get; set; }
}

/// <summary>
/// Read-only support-session row (legacy <c>support_sessions</c>, schema.final.sql
/// L705). Populated by the Electron importer; the performance page only reads it.
/// </summary>
public sealed class SupportSession
{
    public int Id { get; set; }

    public int? TeacherId { get; set; }

    public string? TeacherName { get; set; }

    public string Subject { get; set; } = string.Empty;

    public string Section { get; set; } = string.Empty;

    public string? Room { get; set; }

    public DateOnly SessionDate { get; set; }

    public string TimeFrom { get; set; } = string.Empty;

    public string TimeTo { get; set; } = string.Empty;

    public double? DurationHours { get; set; }

    /// <summary>Legacy check constraint: full | partial | absent.</summary>
    public string AttendanceStatus { get; set; } = "full";

    public string SchoolYear { get; set; } = string.Empty;
}
