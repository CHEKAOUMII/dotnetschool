// Shared staff/students reconstruction (§5.5 / rebuild plan §6.4): compensation
// tracking. Ports js/pages/compensation-tracking.js: `autoSeedFromAttendance`
// (absences in range → one row per timetable lesson, INSERT OR IGNORE — lates never
// seed, teachers without timetable lessons produce nothing) and the display query
// (pending rows always + completed in range with the 60-day cap, enforced by the
// repository; merge via CompensationMerge; stats computed before the status filter).
// PF-C1: legacy ignores absence_period when seeding (CompensationOptions.
// HonorAbsencePeriod=false preserves that; true seeds only the absent half-day).
// Seeding routes through the shared AbsenceImpactCalculator over one scoped batch
// timetable read (review plan §3, candidates 04/08); SeedCalculatedSessionsAsync seeds
// exactly the candidates the daily report already computed.
// Identity resolution prefers teacher_id (R-name mitigation, legacy
// resolveTeacherIdentity id-branch returning the canonical full_name).
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class CompensationService : ICompensationService
{
    /// <summary>Legacy top-3 stat cards (compensation-tracking.js `renderStats`).</summary>
    private const int TopCount = 3;

    private readonly ICompensationRepository _repo;
    private readonly IStaffAttendanceRepository _attendance;
    private readonly IStaffTimetableReader _timetable;
    private readonly ITeacherRepository _teachers;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly CompensationOptions _options;
    private readonly TimeProvider _clock;
    private readonly IAcademicWriteGuard _guard;

    public CompensationService(
        ICompensationRepository repo,
        IStaffAttendanceRepository attendance,
        IStaffTimetableReader timetable,
        ITeacherRepository teachers,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        CompensationOptions? options = null,
        TimeProvider? clock = null,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(attendance);
        ArgumentNullException.ThrowIfNull(timetable);
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _repo = repo;
        _attendance = attendance;
        _timetable = timetable;
        _teachers = teachers;
        _actor = actor;
        _schoolYears = schoolYears;
        _options = options ?? new CompensationOptions();
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
    }

    /// <summary>
    /// Legacy <c>autoSeedFromAttendance</c> routed through the shared absence-impact
    /// calculation (<see cref="AbsenceImpactCalculator"/>): for every absence of the
    /// school year in range (lates never seed), resolve the teacher identity
    /// (teacher_id first), read the whole scope's timetable in ONE batch call, and emit
    /// one row per matching lost session of the absence's weekday — all of them when
    /// <see cref="CompensationOptions.HonorAbsencePeriod"/> is false (explicit legacy
    /// mode, PF-C1), only the absent half-day's lessons when true. Lessons without a
    /// section are skipped; a teacher with no timetable lessons produces nothing. The
    /// insert is idempotent (unique legacy key + insert-ignore in the repository) and
    /// reports inserted vs ignored.
    /// </summary>
    public async Task<CompensationSeedOutcome> SeedFromAttendanceAsync(
        DateOnly from, DateOnly through, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        // Legacy filters the year's attendance to type==='absence' within the range.
        IReadOnlyList<StaffAttendanceRecord> absences = await _attendance.QueryAsync(
            new StaffAttendanceEntryFilter(year, from, through, AttendanceType.Absence), ct)
            .ConfigureAwait(false);

        // Group by resolved stable identity (teacher_id first) so same-name teachers stay
        // distinct candidates here; the name-based persistence key collision is handled
        // (and documented) at the insert-ignore layer, not by merging identities.
        Dictionary<TeacherIdentity, List<StaffAttendanceRecord>> byTeacher = new();
        foreach (StaffAttendanceRecord absence in absences)
        {
            if (absence.Type != AttendanceType.Absence)
            {
                continue; // lates never seed
            }

            (int? teacherId, string teacherName) = ResolveIdentity(absence, year, ct);
            TeacherIdentity key = TeacherIdentity.Normalize(teacherId, teacherName);
            if (!byTeacher.TryGetValue(key, out List<StaffAttendanceRecord>? group))
            {
                group = [];
                byTeacher[key] = group;
            }

            group.Add(absence);
        }

        if (byTeacher.Count == 0)
        {
            return new CompensationSeedOutcome(0, 0);
        }

        // One scoped batch timetable read for all teachers in the scope.
        IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> batch =
            await _timetable.GetTeachersLessonsBatchAsync([.. byTeacher.Keys], year, cycle, ct)
                .ConfigureAwait(false);

        IReadOnlyList<LostSessionCandidate> candidates = AbsenceImpactCalculator.Calculate(
            [.. byTeacher.Select(pair => new TeacherAbsenceImpact(pair.Key, pair.Value))],
            batch,
            new AbsenceImpactOptions(HonorAbsencePeriod: _options.HonorAbsencePeriod));

        if (candidates.Count == 0)
        {
            // Legacy getDetailedSessionsForDay: no timetable data or no teacher key
            // match → no rows (a no-lesson teacher produces nothing).
            return new CompensationSeedOutcome(0, 0);
        }

        List<CompensationSession> rows = candidates
            .Select(candidate => AbsenceImpactCalculator.ToCompensationSession(candidate, year, cycle))
            .ToList();
        return await _repo.InsertIgnoreBatchAsync(rows, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Seeds exactly the given pre-calculated compensation rows (candidates produced by
    /// <see cref="AbsenceImpactCalculator"/> for the daily report) instead of
    /// recomputing them. The write guard is evaluated against the same captured
    /// <paramref name="schoolYear"/> scope used for the calculation; every row must
    /// belong to that scope. Idempotent insert-ignore inside the repository.
    /// </summary>
    public async Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(
        string schoolYear, IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(rows);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, schoolYear));

        foreach (CompensationSession row in rows)
        {
            if (!string.Equals(row.SchoolYear, schoolYear, StringComparison.Ordinal)
                || (!string.IsNullOrWhiteSpace(row.CycleCode)
                    && !string.Equals(row.CycleCode.Trim(), cycle, StringComparison.OrdinalIgnoreCase)))
            {
                throw new BusinessRuleException("لا يمكن حفظ حصص تعويضية خارج نطاق السنة الدراسية والسلك التعليمي للعملية الحالية.");
            }
        }

        if (rows.Count == 0)
        {
            return new CompensationSeedOutcome(0, 0);
        }

        foreach (CompensationSession row in rows)
        {
            row.CycleCode = cycle;
        }

        return await _repo.InsertIgnoreBatchAsync(rows, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Legacy <c>loadTrackingData</c> + <c>applyFilters</c>: the repository returns
    /// pending rows (all dates) plus completed rows in range with the 60-day cap;
    /// consecutive slots merge into groups (<c>mergeConsecutiveSessions</c>);
    /// <see cref="CompensationPage.Total"/> is the filtered row count
    /// (<c>CountFilteredAsync</c>).
    /// </summary>
    [ReadOnlyOperation]
    public async Task<CompensationPage> QueryAsync(CompensationFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        IReadOnlyList<CompensationSession> rows = await _repo.QueryAsync(filter, ct).ConfigureAwait(false);
        IReadOnlyList<CompensationRowGroup> groups = CompensationMerge.MergeConsecutive(rows);
        int total = await _repo.CountFilteredAsync(filter, ct).ConfigureAwait(false);
        return new CompensationPage(total, groups);
    }

    /// <summary>Legacy <c>toggleCompensated</c>: sets compensated + compensated_date
    /// = today / NULL for every underlying id of the merged group. Rows are never
    /// deleted.</summary>
    public Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        ArgumentNullException.ThrowIfNull(ids);
        return _repo.SetDoneAsync(ids, done, Today(), ct);
    }

    /// <summary>Stat cards (total/pending/done) — computed before the status filter
    /// (legacy parity; the repository contract owns that rule).</summary>
    public async Task<CompensationStats> GetStatsAsync(
        DateOnly from, DateOnly through, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        return await _repo.GetStatsAsync(year, from, through, ct).ConfigureAwait(false);
    }

    /// <summary>Top-3 pending teachers by (teacher, subject) count.</summary>
    [ReadOnlyOperation]
    public async Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
        DateOnly from, DateOnly through, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        return await _repo.TopPendingTeachersAsync(year, from, through, TopCount, ct).ConfigureAwait(false);
    }

    /// <summary>Top-3 pending sections by pending-session count.</summary>
    [ReadOnlyOperation]
    public async Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
        DateOnly from, DateOnly through, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        return await _repo.TopPendingSectionsAsync(year, from, through, TopCount, ct).ConfigureAwait(false);
    }

    /// <summary>Distinct section/subject/teacher values for the filter dropdowns.</summary>
    public async Task<CompensationFilterOptions> GetFilterOptionsAsync(
        DateOnly from, DateOnly through, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        return new CompensationFilterOptions(
            await _repo.GetDistinctValuesAsync(year, CompensationDistinctField.Section, ct).ConfigureAwait(false),
            await _repo.GetDistinctValuesAsync(year, CompensationDistinctField.Subject, ct).ConfigureAwait(false),
            await _repo.GetDistinctValuesAsync(year, CompensationDistinctField.TeacherName, ct).ConfigureAwait(false));
    }

    // ── Helpers ──

    /// <summary>
    /// Teacher identity for seeding — teacher_id first (R-name mitigation): when the
    /// record carries an id, the canonical teacher's full name replaces the stored
    /// name for the timetable lookup and the seeded rows, mirroring legacy
    /// <c>resolveTeacherIdentity</c>'s id branch
    /// (<c>teacher_name: row.full_name || teacherName</c>). Name-only records keep
    /// their stored name.
    /// </summary>
    private (int? TeacherId, string TeacherName) ResolveIdentity(
        StaffAttendanceRecord absence, string year, CancellationToken ct)
    {
        Teacher? teacher = absence.TeacherId is > 0 ? _teachers.Find(absence.TeacherId.Value, ct) : null;
        string name = StaffAbsenceTeacherName.Resolve(teacher, year, absence.TeacherName ?? string.Empty);
        return (name.Length == 0 ? null : absence.TeacherId, name);
    }

    private DateOnly Today() => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
}
