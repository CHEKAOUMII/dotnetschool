// Shared staff/students reconstruction (§5.3–5.7): Application service contracts for
// the staff pages. Implementations live next to these contracts (one file per service,
// owned by that page's work package) and bind actor/cycle/year from IActorProvider /
// ISchoolYearProvider — never from UI input. UI view-models depend on these interfaces
// only, so tests can substitute fakes. StaffOptions defaults to corrected
// half-day accounting and session deduplication; legacy modes remain explicit.

using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

#region Inspectors (§5.3)

public sealed record InspectorFilter(
    string SchoolYear,
    string? SearchText,
    string? Status,
    string? Specialty,
    int Page = 1,
    int PageSize = 20);

public sealed record InspectorRow(Inspector Inspector, int RowNumber);

public sealed record InspectorPage(int Total, IReadOnlyList<InspectorRow> Rows);

/// <summary><see cref="Error"/> is a user-facing Arabic message or null on success.</summary>
public sealed record InspectorSaveResult(string? Error, Inspector? Saved);

public interface IInspectorService
{
    /// <summary>Search over last+first, specialty, email (lowercase, legacy PQ: not trimmed/normalized).</summary>
    Task<InspectorPage> QueryAsync(InspectorFilter filter, CancellationToken ct = default);

    /// <summary>Backend stats (total, active, distinct specialties, visits this month by last_visit_date).</summary>
    Task<InspectorStats> GetStatsAsync(CancellationToken ct = default);

    /// <summary>Specialty dropdown from SubjectCatalog with the legacy junk-name filter
    /// (sheet, sheet1, feuil1, notes, notescc, note, ورقة1, ورقة), trimmed/deduped/sorted.</summary>
    Task<IReadOnlyList<string>> GetSpecialtyOptionsAsync(CancellationToken ct = default);

    /// <summary>Distinct specialties of live rows for the active school year (legacy populateSpecialtyFilter).</summary>
    Task<IReadOnlyList<string>> GetFilterSpecialtiesAsync(CancellationToken ct = default);

    Task<InspectorSaveResult> AddAsync(Inspector inspector, CancellationToken ct = default);

    /// <summary>Update whitelist: names, specialty, phone, email, status, last_visit_date, notes.</summary>
    Task<InspectorSaveResult> UpdateAsync(Inspector inspector, CancellationToken ct = default);

    /// <summary>Soft delete + audit (PF-1/Q5); requires the InspectorsWrite capability.</summary>
    Task DeleteAsync(int id, CancellationToken ct = default);
}

#endregion

#region Staff attendance (§5.4)

public sealed record StaffTeacherOption(int? Id, string Name, string? Subject);

public sealed record StaffAttendanceSaveRequest(
    int? Id,
    int? TeacherId,
    string TeacherName,
    string? Subject,
    AttendanceType Type,
    AbsencePeriod Period,
    DateOnly From,
    DateOnly? To,
    string? Reason,
    string? ArrivalTime,
    int? LateDurationMinutes,
    string? Notes,
    bool AcknowledgeNoTimetable = false);

/// <summary>One record per schedulable date; duplicates skipped and reported; the
/// no-timetable fallback keeps every date (TimetableFiltered=false).</summary>
public sealed record StaffAttendanceSaveOutcome(
    int Saved,
    IReadOnlyList<DateOnly> SavedDates,
    IReadOnlyList<StaffAttendanceDuplicate> Duplicates,
    IReadOnlyList<DateOnly> KeptDates,
    bool TimetableFiltered);

/// <summary>One registry row: the record plus the timetable columns legacy renders —
/// affected sections (absence only) and merged schedule blocks (absence time column).</summary>
public sealed record StaffAttendanceRow(
    StaffAttendanceRecord Record,
    IReadOnlyList<string> AffectedSections,
    IReadOnlyList<string>? ScheduleBlocks = null);

public sealed record StaffAttendancePage(int Total, IReadOnlyList<StaffAttendanceRow> Rows);

/// <summary>One timetable session lost because the teacher is absent on <see cref="Date"/>;
/// the section must receive a compensation session for it.</summary>
public sealed record StaffLostSession(
    DateOnly Date,
    string DayName,
    string Section,
    string SlotKey,
    string Time,
    string Subject);

/// <summary>
/// Pre-save impact of an absence: the teacher's assigned sections that lose sessions over
/// the range/period, per date and slot. <see cref="HasTimetableData"/> false = no timetable
/// for the year/cycle; <see cref="TeacherInTimetable"/> false = the teacher has no lessons in
/// it (unmatched or not scheduled) — both mean the impact cannot be computed.
/// </summary>
public sealed record StaffAbsenceImpact(
    bool HasTimetableData,
    bool TeacherInTimetable,
    IReadOnlyList<DateOnly> AffectedDates,
    IReadOnlyList<string> Sections,
    IReadOnlyList<StaffLostSession> Sessions)
{
    public static StaffAbsenceImpact Empty { get; } = new(false, false, [], [], []);
}

public interface IStaffAttendanceService
{
    Task<StaffAttendanceSaveOutcome> SaveAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default);

    /// <summary>Edit mode: updates exactly one existing record (no multi-date expansion).</summary>
    Task UpdateAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default);

    /// <summary>Soft delete + audit (PF-6).</summary>
    Task DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>Rows carry the affected sections for the record's date/period (grid column).</summary>
    Task<StaffAttendancePage> QueryAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default);

    /// <summary>Stat cards: absences/lates of the current calendar month, total for the year (PQ-A1).</summary>
    Task<StaffAttendanceMonthStats> GetStatsAsync(CancellationToken ct = default);

    /// <summary>Teachers from grades with fallback to all teachers; <paramref name="subject"/> narrows like the form filter.</summary>
    Task<IReadOnlyList<StaffTeacherOption>> GetTeacherOptionsAsync(string? subject, CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default);

    /// <summary>False shows the shared no-timetable banner (§5.3 of the rebuild plan).</summary>
    Task<bool> HasTimetableDataAsync(CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetAffectedSectionsAsync(
        int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default);

    /// <summary>Merged consecutive blocks for the day, e.g. «08:30-10:30, 14:30-15:30».</summary>
    Task<IReadOnlyList<string>> GetScheduleAsync(
        int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default);

    Task<IReadOnlyList<DateOnly>> GetSchedulableDatesAsync(
        int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default);

    /// <summary>
    /// Form preview before saving an absence: the assigned sections and the sessions they
    /// lose over <paramref name="from"/>..<paramref name="through"/> for the period (the
    /// sessions that compensation must make up). Read-only.
    /// </summary>
    Task<StaffAbsenceImpact> PreviewAbsenceImpactAsync(
        int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default);
}

#endregion

#region Compensation tracking (§5.5)

public sealed record CompensationRowGroup(IReadOnlyList<CompensationSession> Sessions);

public sealed record CompensationPage(int Total, IReadOnlyList<CompensationRowGroup> Groups);

public sealed record CompensationFilterOptions(
    IReadOnlyList<string> Sections,
    IReadOnlyList<string> Subjects,
    IReadOnlyList<string> Teachers);

public interface ICompensationService
{
    /// <summary>
    /// Seeds one compensation row per timetable lesson of every absence in range
    /// (lates never seed). One transaction per call; idempotent insert-ignore; reports
    /// inserted vs ignored. Skipped entirely when the context is administrative.
    /// Honors CompensationOptions.HonorAbsencePeriod (default true).
    /// </summary>
    Task<CompensationSeedOutcome> SeedFromAttendanceAsync(DateOnly from, DateOnly through, CancellationToken ct = default);

    /// <summary>
    /// Seeds exactly the given pre-calculated compensation rows (the shared
    /// absence-impact candidates of <see cref="AbsenceImpactCalculator"/>) instead of
    /// recomputing them. The write guard is evaluated against the captured
    /// <paramref name="schoolYear"/> scope; every row must belong to that scope.
    /// Idempotent insert-ignore; reports inserted vs ignored.
    /// </summary>
    Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(
        string schoolYear, IReadOnlyList<CompensationSession> rows, CancellationToken ct = default);

    /// <summary>Pending rows always, completed rows in range (60-day cap); consecutive slots
    /// of the same teacher/date/section/subject merged into one group (CONSECUTIVE_SLOT_MAP).</summary>
    Task<CompensationPage> QueryAsync(CompensationFilter filter, CancellationToken ct = default);

    /// <summary>Mark done / undo for a merged group (all underlying ids) — compensation rows are never deleted.</summary>
    Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default);

    /// <summary>Computed before the status filter (legacy parity).</summary>
    Task<CompensationStats> GetStatsAsync(DateOnly from, DateOnly through, CancellationToken ct = default);

    Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(DateOnly from, DateOnly through, CancellationToken ct = default);

    Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(DateOnly from, DateOnly through, CancellationToken ct = default);

    Task<CompensationFilterOptions> GetFilterOptionsAsync(DateOnly from, DateOnly through, CancellationToken ct = default);
}

#endregion

#region Daily report (§5.6) — slice 7a aggregates + print; slice 7b tags + mentions

/// <summary>Terminal states of the daily report's compensation persistence step.</summary>
public enum DailyReportPersistenceStatus
{
    /// <summary>Seeding was attempted (guard allowed) and completed; rows were read back.</summary>
    Seeded,

    /// <summary>No write was attempted: administrative context, viewer, or an expected
    /// academic-write-guard refusal (historical/closed year). Carries the refusal code.</summary>
    Skipped,

    /// <summary>Seeding was attempted but failed; the report still renders.</summary>
    Failed,
}

/// <summary>
/// Visible persistence contract of one daily-report build: what happened to the
/// auto-seeded compensation candidates of the day — <see cref="DailyReportPersistenceStatus.Seeded"/>
/// (with inserted/ignored counts), <see cref="DailyReportPersistenceStatus.Skipped"/>
/// (with the guard/administrative code), or <see cref="DailyReportPersistenceStatus.Failed"/>
/// (with the error message). Session rows are marked persisted only from the actual
/// read-back of stored compensation rows.
/// </summary>
public sealed record DailyReportCompensationPersistence(
    DailyReportPersistenceStatus Status,
    int Inserted = 0,
    int Ignored = 0,
    string? Code = null,
    string? Error = null)
{
    public static DailyReportCompensationPersistence Seeded(int inserted, int ignored) =>
        new(DailyReportPersistenceStatus.Seeded, inserted, ignored);

    public static DailyReportCompensationPersistence Skipped(string? code) =>
        new(DailyReportPersistenceStatus.Skipped, Code: code);

    public static DailyReportCompensationPersistence Failed(string error) =>
        new(DailyReportPersistenceStatus.Failed, Error: error);
}

public sealed record DailyReportAbsenceRow(
    int? TeacherId,
    string TeacherName,
    string Subject,
    IReadOnlyList<string> ScheduleBlocks,
    string? Reason,
    IReadOnlyList<string> AffectedSections,
    string LinkedCycleLabel,
    string? Notes = null);

/// <summary>Screen-only grid: timetable sessions hit by an absence and needing compensation.</summary>
public sealed record DailyReportSessionRow(
    DateOnly Date,
    string TeacherName,
    string Section,
    string PeriodSlot,
    string? PeriodTime,
    string? Subject,
    bool Persisted);

public sealed record DailyReportTardinessRow(
    string TeacherName,
    string? ArrivalTime,
    int? LateDuration,
    string? Reason);

public sealed record DailyReportSectionHours(string Section, double Hours, IReadOnlyList<string> AbsentTeachers);

/// <summary>Compensation session completed on the report date (for a previous or current absence).</summary>
public sealed record DailyReportCompensatedSessionRow(
    DateOnly AbsenceDate,
    string TeacherName,
    string Section,
    string PeriodSlot,
    string? PeriodTime,
    string? Subject);

/// <summary>Per-section summary of student absences and unheld sessions for the report date.</summary>
public sealed record DailyReportStudentSectionRow(
    string Section,
    int AbsentStudents,
    double UnjustifiedHours,
    double JustifiedHours,
    IReadOnlyList<string> FullDayStudents,
    IReadOnlyList<string> UnheldSlots);

public sealed record DailyReportTagRow(
    string NoteGroup,
    string TagKey,
    string TagLabel,
    string? EventTime,
    string? Title,
    string? NoteText,
    IReadOnlyList<string> Mentions);

public sealed record DailyReportDto(
    DateOnly Date,
    string SchoolYear,
    string CycleCode,
    bool HasTimetableData,
    int AbsentTeachers,
    int Lates,
    int AffectedSections,
    double LostHours,
    int CompensatedDone,
    int CompensatedTotal,
    IReadOnlyList<DailyReportAbsenceRow> Absences,
    IReadOnlyList<DailyReportSessionRow> SessionsNeedingCompensation,
    IReadOnlyList<DailyReportTardinessRow> Tardiness,
    IReadOnlyList<DailyReportSectionHours> HoursBySection,
    IReadOnlyList<DailyReportTagRow> Tags,
    IReadOnlyList<DailyReportCompensatedSessionRow>? CompensatedToday = null,
    int AbsentStudents = 0,
    double StudentUnjustifiedHours = 0,
    double StudentJustifiedHours = 0,
    IReadOnlyList<DailyReportStudentSectionRow>? StudentSections = null,
    DailyReportCompensationPersistence? CompensationPersistence = null);

public interface IDailyReportService
{
    /// <summary>
    /// Builds the whole day report: dedupe absences by teacher id or name+subject,
    /// lost hours per section (1 slot = 1 hour), auto-persists the exactly calculated
    /// detailed sessions through compensation seeding unless <paramref name="administrative"/>
    /// (legacy reportContext.administrative) or the academic write guard refuses the captured
    /// scope (viewer, historical or closed year) — the outcome is exposed as
    /// <see cref="DailyReportDto.CompensationPersistence"/> (seeded / skipped / failed),
    /// cycle-label fallback «غير محدد — لم تُربط الحصة بسلك في جدول الحصص».
    /// DailyReportOptions.DedupeSessions (default true) toggles PF-D1.
    /// </summary>
    Task<DailyReportDto> BuildAsync(
        DateOnly day, bool administrative = false, CancellationToken ct = default);
}

public sealed record TagNoteSaveRequest(
    DateOnly Date,
    string TagKey,
    string? EventTime,
    string? Title,
    string NoteText);

public sealed record TagNoteGroup(
    string NoteGroup,
    string TagKey,
    string TagLabel,
    string? EventTime,
    string? Title,
    string? NoteText,
    IReadOnlyList<string> Mentions);

public interface ITagNoteService
{
    /// <summary>One note = one general row + one row per @mention (teachers ≤ 8, inspectors ≤ 4,
    /// subjects ≤ 4, all sections); only mentions still present in the text are saved;
    /// event time stored as "time::HH:MM|title" in Details.</summary>
    Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default);

    /// <summary>Legacy edit replaces the whole group (tag/details/legacy event).</summary>
    Task UpdateAsync(string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default);

    /// <summary>Hard delete of the group (annotations; audited via the interceptor).</summary>
    Task DeleteAsync(string noteGroup, CancellationToken ct = default);

    Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(DateOnly day, CancellationToken ct = default);
}

#endregion

#region Teacher performance (§5.7)

public sealed record PerformanceInputs(
    string SchoolYear,
    string CycleCode,
    string? Subject,
    string? Semester,
    string? TeacherKey);

public sealed record PerformanceTeacherOption(string Key, string Name);

/// <summary>
/// One teacher row: equal-weight average (no coefficients), pass rate, semester
/// averages + diff, rating (Excellent ≥14 & ≥85 etc.), rank + benchmark among peers,
/// improvement/decline trend (±0.5 on the student mean of last−first exam deltas).
/// </summary>
public sealed record TeacherPerformanceRow(
    string TeacherKey,
    string TeacherName,
    string Subject,
    IReadOnlyList<string> Sections,
    int StudentsCount,
    double Average,
    double PassRate,
    double? Sem1Average,
    double? Sem2Average,
    double? SemesterDiff,
    string Rating,
    int Rank,
    int PeerCount,
    int BenchmarkPercent,
    string Trend,
    double? TrendDelta);

/// <summary>Doughnut bins: 16–20 ممتاز, 14–16 جيد, 12–14 حسن, 10–12 مقبول, 0–10 غير كافٍ (20 included).</summary>
public sealed record PerformanceDistribution(int Excellent, int Good, int Fair, int Acceptable, int Insufficient);

public sealed record PerformanceSectionBar(string Section, double Average);

public sealed record PerformanceSemesterCompare(string TeacherName, double? Sem1, double? Sem2, double? Diff);

/// <summary>Radar 0–100: average·5, pass rate, consistency (1−σ/10)·100, sections·20, semester progress 50+diff·10.</summary>
public sealed record PerformanceRadar(double Average, double PassRate, double Consistency, double Sections, double SemesterProgress);

public sealed record PerformanceCompSupport(
    int Done,
    int Pending,
    int CompletionPercent,
    string PendingBadge,
    int SupportSessions,
    double SupportHours,
    IReadOnlyList<string> SupportSections,
    IReadOnlyList<PerformanceSectionBar> TopSections);

public sealed record PerformanceActivityItem(DateOnly? Date, string Kind, string Title, string? Details);

public sealed record PerformanceAnalysis(
    IReadOnlyList<TeacherPerformanceRow> Rows,
    IReadOnlyList<PerformanceSectionBar> SectionBars,
    PerformanceDistribution Distribution,
    IReadOnlyList<PerformanceSemesterCompare> SemesterCompare,
    PerformanceRadar? Radar,
    PerformanceCompSupport CompSupport,
    IReadOnlyList<PerformanceActivityItem> Activities,
    IReadOnlyList<string> Warnings);

public interface ITeacherPerformanceService
{
    /// <summary>Invalidates any cached grade data held by the analysis service.</summary>
    [Pencil2.Application.Auth.ReadOnlyOperation("Clears in-memory grade context memoization cache")]
    void InvalidateCache()
    {
    }

    Task<IReadOnlyList<string>> GetSubjectOptionsAsync(string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>ADDITIVE member (§5.7 work package, legacy renderSemesterFilter): semester
    /// numbers present in the subject-filtered grades, ascending, as option text ("1", "2").</summary>
    Task<IReadOnlyList<string>> GetSemesterOptionsAsync(
        string schoolYear, string cycleCode, string? subject, CancellationToken ct = default);

    /// <summary>Cascade: teachers derived from the subject+semester-filtered grades (keyed id:/name:).</summary>
    Task<IReadOnlyList<PerformanceTeacherOption>> GetTeacherOptionsAsync(
        PerformanceInputs inputs, CancellationToken ct = default);

    /// <summary>Pure analysis over unfiltered-year data; runs off the UI thread (VM responsibility).</summary>
    Task<PerformanceAnalysis> AnalyzeAsync(PerformanceInputs inputs, CancellationToken ct = default);

    /// <summary>Legacy CSV: BOM, Arabic header row, sorted pass desc then avg desc,
    /// filename tracking-teachers-performance-YYYY-MM-DD.csv.</summary>
    Task<(string FileName, string Content)> ExportCsvAsync(PerformanceInputs inputs, CancellationToken ct = default);
}

#endregion
