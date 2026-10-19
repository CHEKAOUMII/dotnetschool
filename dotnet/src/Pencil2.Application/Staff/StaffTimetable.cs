// Shared staff/students reconstruction (§4): timetable read seam for the
// staff pages (staff-attendance, compensation-tracking, staff-daily-report).
// The real DB-backed adapter lands in Phase 1b; until then pages run on
// NullStaffTimetableReader, which applies the legacy no-timetable fallback
// (keep every date, no affected sections) instead of failing.
using Pencil2.Application.Timetable;

namespace Pencil2.Application.Staff;

/// <summary>Teacher identity as the staff pages know it (DB id plus display name).</summary>
public sealed record TeacherIdentity(int? Id, string Name);

/// <summary>
/// One weekly timetable lesson for a teacher. <see cref="Day"/> uses
/// <see cref="DayOfWeek"/> (Sunday = 0, like JS <c>getDay()</c>); <see cref="Section"/>
/// keeps the raw stored name (group suffix intact) — pages normalize via
/// <see cref="SectionNameNormalizer"/>.
/// </summary>
public sealed record StaffLesson(
    DayOfWeek Day,
    DayPeriod Period,
    string SlotKey,
    int SlotOrder,
    string Section,
    string Subject,
    string TeacherKey,
    string? CycleCode = null);

/// <summary>
/// Timetable read port for the staff pages. Implementations resolve the teacher
/// (ID → exact → normalized → partial) with <see cref="TeacherKeyResolver"/>
/// over their own stored entries, then return that teacher's weekly lessons.
/// </summary>
public interface IStaffTimetableReader
{
    /// <summary>True when timetable data exists for the school year at all.</summary>
    Task<bool> HasTimetableDataAsync(string schoolYear, CancellationToken ct = default);

    /// <summary>
    /// Weekly lessons for one teacher (all weekdays). Empty when there is no
    /// timetable data or the teacher has no match — callers apply the legacy
    /// fallback (keep every date, no affected sections).
    /// </summary>
    Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
        int? teacherId, string teacherName, string schoolYear, CancellationToken ct = default);
}

/// <summary>
/// No-timetable fallback stub (§4). Returns "no timetable data" so resolvers
/// apply the legacy rule; lets pages 4–6 be built and UAT'd before the real
/// <see cref="IStaffTimetableReader"/> adapter (Phase 1b) lands.
/// </summary>
public sealed class NullStaffTimetableReader : IStaffTimetableReader
{
    public static NullStaffTimetableReader Instance { get; } = new();

    public Task<bool> HasTimetableDataAsync(string schoolYear, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
        int? teacherId, string teacherName, string schoolYear, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StaffLesson>>(Array.Empty<StaffLesson>());
}
