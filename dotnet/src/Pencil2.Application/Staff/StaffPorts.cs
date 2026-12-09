// Shared staff/students reconstruction (§4.2 of the staff-section rebuild plan):
// async, unit-of-work aware persistence ports for the staff pages. Adapters live in
// Pencil2.Infrastructure/Repositories (Ef*Repository) and lease AmbientDbScope.
// Legacy semantics baked into the contracts:
// - staff_attendance has NO unique key; the repository runs the legacy conflict check
//   (teacher identity + date + type, + absence_period for absences) inside the save
//   transaction and reports duplicates (repos/staff-attendance.js findConflict).
// - compensation_tracking seeds idempotently: insert-ignore on the legacy unique key
//   (absence_date, teacher_name, section, period_slot, school_year).
// - system_tags notes are hard-deleted by note_group (audited via the interceptor).

using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

#region Inspectors (page: inspectors; also feeds daily-report @mentions)

/// <summary>Backend stats for the inspectors page (legacy computes them in the repo, not from the filtered list).</summary>
public sealed record InspectorStats(
    int Total,
    int Active,
    int Specialties,
    int VisitsThisMonth);

public interface IInspectorRepository
{
    /// <summary>Live (non-deleted) inspectors for the school year, ordered last_name, first_name (legacy).</summary>
    Task<IReadOnlyList<Inspector>> ListAsync(string schoolYear, CancellationToken ct = default);

    /// <summary>Stats computed in SQL over live rows; <paramref name="today"/> scopes the visit-month count.</summary>
    Task<InspectorStats> GetStatsAsync(string schoolYear, DateOnly today, CancellationToken ct = default);

    Task<Inspector?> GetAsync(int id, CancellationToken ct = default);

    /// <summary>Distinct specialties of live rows for the year (feeds the filter dropdown).</summary>
    Task<IReadOnlyList<string>> GetSpecialtiesAsync(string schoolYear, CancellationToken ct = default);

    Task AddAsync(Inspector inspector, CancellationToken ct = default);

    Task UpdateAsync(Inspector inspector, CancellationToken ct = default);

    /// <summary>Soft delete (Q5): stamps deleted_at; the audit interceptor records it.</summary>
    Task DeleteAsync(int id, CancellationToken ct = default);
}

#endregion

#region Staff attendance (pages: staff-attendance, daily-report)

/// <summary>A duplicate detected by the repository conflict check during a batch save.</summary>
public sealed record StaffAttendanceDuplicate(
    DateOnly Date,
    AttendanceType Type,
    AbsencePeriod Period,
    int ExistingId);

/// <summary>Outcome of one multi-date save: per schedulable date, kept or duplicate.</summary>
public sealed record StaffAttendanceBatchOutcome(
    int SavedCount,
    IReadOnlyList<DateOnly> SavedDates,
    IReadOnlyList<StaffAttendanceDuplicate> Duplicates);

public sealed record StaffAttendanceEntryFilter(
    string SchoolYear,
    DateOnly? From,
    DateOnly? To,
    AttendanceType? Type,
    int Page = 1,
    int PageSize = 20,
    string? TeacherQuery = null);

public sealed record StaffAttendanceRecordPage(int Total, IReadOnlyList<StaffAttendanceRecord> Records);

public sealed record StaffAttendanceMonthStats(
    int AbsencesThisMonth,
    int LatesThisMonth,
    int YearTotal);

public interface IStaffAttendanceRepository
{
    /// <summary>Returns a detached snapshot of a live record, or null if missing/deleted.
    /// Mutations must not alter this snapshot, which identifies the original compensation scope.</summary>
    Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Saves one record per date inside one transaction, applying the legacy
    /// conflict check; duplicates are skipped (not written) and reported.
    /// </summary>
    Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
        IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default);

    /// <summary>Edit mode updates exactly one record (legacy edit updates a single row).</summary>
    Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default);

    /// <summary>Soft delete + audit (PF-6).</summary>
    Task DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>Live records in the year, optionally date-ranged, type-filtered, and teacher-filtered, newest first.</summary>
    Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
        StaffAttendanceEntryFilter filter, CancellationToken ct = default);

    /// <summary>
    /// Filtered, paged live records for the year (newest first), with total matching count
    /// and clamped page bounds via <see cref="Pagination"/>.
    /// </summary>
    async Task<StaffAttendanceRecordPage> QueryPageAsync(
        StaffAttendanceEntryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        IReadOnlyList<StaffAttendanceRecord> records = await QueryAsync(filter, ct).ConfigureAwait(false);
        int total = records.Count;
        int pageSize = filter.PageSize > 0 ? filter.PageSize : 20;
        int totalPages = Pagination.TotalPages(total, pageSize);
        int page = Pagination.ClampPage(filter.Page, totalPages);
        int start = (page - 1) * pageSize;
        IReadOnlyList<StaffAttendanceRecord> slice = records.Skip(start).Take(pageSize).ToList();
        return new StaffAttendanceRecordPage(total, slice);
    }

    Task<int> CountAsync(string schoolYear, CancellationToken ct = default);

    /// <summary>Month-scoped absence/late counts plus the year total (legacy PQ-A1 stat cards).</summary>
    Task<StaffAttendanceMonthStats> GetStatsAsync(
        string schoolYear, DateOnly today, CancellationToken ct = default);
}

#endregion

#region Compensation tracking (pages: compensation-tracking, daily-report, performance)

/// <summary>Inserted vs ignored counts of one idempotent seed batch (reported as «تم توليد N حصة»).</summary>
public sealed record CompensationSeedOutcome(int Inserted, int Ignored);

public sealed record CompensationFilter(
    string SchoolYear,
    DateOnly From,
    DateOnly To,
    string? Section,
    string? Subject,
    string? TeacherName,
    bool? Done,
    int Page = 1,
    int PageSize = 20);

/// <summary>Stat cards are computed BEFORE the status filter (legacy parity).</summary>
public sealed record CompensationStats(int Total, int Pending, int Done);

/// <summary>Top-3 pending teachers / sections rows (legacy page 6 stat cards).</summary>
public sealed record CompensationTopItem(string Label, int Count);

public interface ICompensationRepository
{
    /// <summary>Insert-ignore batch inside one transaction (unique legacy key); idempotent.</summary>
    Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
        IReadOnlyList<CompensationSession> rows, CancellationToken ct = default);

    /// <summary>Pending rows (all dates in range) + completed rows per-day in range with the
    /// 60-day cap for completed rows (enforced here, legacy-faithful).</summary>
    Task<IReadOnlyList<CompensationSession>> QueryAsync(
        CompensationFilter filter, CancellationToken ct = default);

    /// <summary>
    /// All rows for the school year, no date range and no 60-day cap — the
    /// performance page's «compensation.getAll» channel (main/ipc/compensation.js
    /// → compensationRepo.listByYear). ADDITIVE member (§5.7 work package):
    /// QueryAsync alone cannot reproduce listByYear because of the completed-rows
    /// cap, which would silently change the done/completion KPIs.
    /// </summary>
    Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default);

    /// <summary>
    /// Completed sessions in one data school year whose completion date is
    /// <paramref name="day"/>, or whose completion date is absent and whose
    /// absence date is <paramref name="day"/>. No 60-day retention cap, so a
    /// completion of an earlier absence and a historical null completion date
    /// stay visible. The default filters <see cref="ListByYearAsync"/>; stores
    /// replace it with a targeted query.
    /// </summary>
    async Task<IReadOnlyList<CompensationSession>> ListCompletedOnDateAsync(
        string schoolYear, DateOnly day, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        IReadOnlyList<CompensationSession> yearRows = await ListByYearAsync(schoolYear, ct).ConfigureAwait(false);
        return yearRows.Where(row => row.Compensated && (row.CompensatedDate ?? row.AbsenceDate) == day).ToList();
    }

    Task<int> CountFilteredAsync(CompensationFilter filter, CancellationToken ct = default);

    /// <summary>toggleCompensated: sets compensated + compensated_date = today / NULL.</summary>
    Task SetDoneAsync(IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default);

    /// <summary>Stats over the range BEFORE any status filter.</summary>
    Task<CompensationStats> GetStatsAsync(
        string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default);

    Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
        string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default);

    Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
        string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default);

    /// <summary>Distinct non-empty values of one column for filter dropdowns.</summary>
    Task<IReadOnlyList<string>> GetDistinctValuesAsync(
        string schoolYear, CompensationDistinctField field, CancellationToken ct = default);

    /// <summary>
    /// Gets all live compensation sessions for a specific teacher, date, and school year.
    /// </summary>
    Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
        string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default);

    /// <summary>
    /// Atomically soft-deletes obsolete pending compensation sessions and inserts missing ones.
    /// </summary>
    Task ReconcileSessionsAsync(
        IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default);
}

/// <summary>Column choices for filter dropdowns (sections, subjects, teacher names).</summary>
public enum CompensationDistinctField
{
    Section = 0,
    Subject = 1,
    TeacherName = 2,
}

#endregion

#region Tag notes (page: staff-daily-report; inspections block on performance page)

public interface ITagNoteRepository
{
    /// <summary>All tag rows for one date (general + mention rows), newest first.</summary>
    Task<IReadOnlyList<SystemTag>> ListByDateAsync(
        DateOnly day, string schoolYear, CancellationToken ct = default);

    /// <summary>Tag rows that name an entity (inspections & activities block, performance page).</summary>
    Task<IReadOnlyList<SystemTag>> ListByEntityNameAsync(
        string entityName, string schoolYear, CancellationToken ct = default);

    /// <summary>Saves one note group (general row + one row per mention) in one transaction.</summary>
    Task AddGroupAsync(IReadOnlyList<SystemTag> group, CancellationToken ct = default);

    /// <summary>Legacy edit replaces the whole group: existing rows deleted, new rows inserted.</summary>
    Task ReplaceGroupAsync(
        string noteGroup, IReadOnlyList<SystemTag> group, CancellationToken ct = default);

    /// <summary>Hard delete of every row sharing the note group (audited by the interceptor).</summary>
    Task DeleteGroupAsync(string noteGroup, CancellationToken ct = default);
}

#endregion

#region Support sessions (performance page, read-only)

public interface ISupportSessionReader
{
    /// <summary>All support sessions for the school year (unpaged; the page aggregates in memory).</summary>
    Task<IReadOnlyList<SupportSession>> ListByYearAsync(string schoolYear, CancellationToken ct = default);
}

#endregion

#region School year binding (additive; staff-section services §5.3–5.5)

/// <summary>
/// Application-side seam for the active school year. Application code never takes
/// the year from UI input (StaffServiceContracts header note): parameterless
/// service calls (<c>GetStatsAsync</c>, timetable reads, teacher options) bind the
/// year from here. The host session (AppSession) already implements the App-level
/// <c>ISchoolYearProvider</c> with the same single member, so one class satisfies
/// both interfaces; register the session for this interface in DI.
/// </summary>
public interface ISchoolYearProvider
{
    /// <summary>The active school year (e.g. "2025/2026"); null when none is active.</summary>
    Task<string?> GetActiveAsync(CancellationToken ct = default);
}

#endregion
