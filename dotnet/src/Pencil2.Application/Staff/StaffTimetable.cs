// Shared staff/students reconstruction (§4): timetable read seam for the
// staff pages (staff-attendance, compensation-tracking, staff-daily-report).
// The infrastructure adapter reads the active (school year, cycle) JSON store;
// NullStaffTimetableReader preserves the legacy no-timetable fallback for compositions
// that do not bind the database-backed reader (keep every date, no affected sections).
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;

namespace Pencil2.Application.Staff;

/// <summary>Teacher identity as the staff pages know it (DB id plus display name).</summary>
public sealed record TeacherIdentity(int? Id, string Name)
{
    /// <summary>
    /// Canonical key form used by batch timetable lookups: preserves <paramref name="id"/>
    /// and trims <paramref name="name"/> (coalescing <c>null</c> to <see cref="string.Empty"/>).
    /// </summary>
    public static TeacherIdentity Normalize(int? id, string? name) =>
        new(id, (name ?? string.Empty).Trim());
}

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
    string? CycleCode = null,
    string? Room = null,
    string? ActivityId = null);

/// <summary>
/// Timetable read port for the staff pages, scoped to a school year and session cycle.
/// Implementations resolve the teacher
/// (ID → exact → normalized → partial) with <see cref="TeacherKeyResolver"/>
/// over their own stored entries, then return that teacher's weekly lessons.
/// </summary>
public interface IStaffTimetableReader
{
    /// <summary>True when timetable data exists for the school year and cycle.</summary>
    Task<bool> HasTimetableDataAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Weekly lessons for one teacher (all weekdays). Empty when there is no
    /// timetable data or the teacher has no match — callers apply the legacy
    /// fallback (keep every date, no affected sections).
    /// </summary>
    Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
        int? teacherId, string teacherName, string schoolYear, string cycleCode,
        CancellationToken ct = default);

    /// <summary>
    /// Weekly lessons for a batch of teachers in one call. Implementations backed by a
    /// shared store (such as <c>JsonStaffTimetableReader</c>) load and decode the timetable
    /// once per batch instead of once per teacher. Keys in the returned dictionary are
    /// normalized via <see cref="TeacherIdentity.Normalize(int?, string?)"/>.
    /// </summary>
    async Task<IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>>> GetTeachersLessonsBatchAsync(
        IReadOnlyCollection<TeacherIdentity> teachers,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        Dictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> result = new();
        foreach (TeacherIdentity teacher in teachers)
        {
            TeacherIdentity key = TeacherIdentity.Normalize(teacher.Id, teacher.Name);
            if (result.ContainsKey(key))
            {
                continue;
            }

            result[key] = await GetTeacherLessonsAsync(key.Id, key.Name, schoolYear, cycleCode, ct)
                .ConfigureAwait(false);
        }

        return result;
    }
}

/// <summary>
/// No-timetable fallback stub (§4). Returns "no timetable data" so resolvers
/// apply the legacy rule in compositions without the database-backed reader.
/// </summary>
public sealed class NullStaffTimetableReader : IStaffTimetableReader
{
    public static NullStaffTimetableReader Instance { get; } = new();

    [ReadOnlyOperation]
    public Task<bool> HasTimetableDataAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
        int? teacherId, string teacherName, string schoolYear, string cycleCode,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StaffLesson>>(Array.Empty<StaffLesson>());

    public Task<IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>>> GetTeachersLessonsBatchAsync(
        IReadOnlyCollection<TeacherIdentity> teachers,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        Dictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> result = new();
        foreach (TeacherIdentity teacher in teachers)
        {
            TeacherIdentity key = TeacherIdentity.Normalize(teacher.Id, teacher.Name);
            result[key] = Array.Empty<StaffLesson>();
        }

        return Task.FromResult<IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>>>(result);
    }
}
