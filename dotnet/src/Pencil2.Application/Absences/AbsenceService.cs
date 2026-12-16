using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Absences;

/// <summary>Student ownership lookup so absence writes resolve codes like the Electron repos.</summary>
public sealed record AbsenceStudentOwner(long Id, string Code, string CycleCode, bool ForeignCycle);

/// <summary>Async student ownership lookup used by absence and correspondence writes.</summary>
public interface IAbsenceStudentResolver
{
    /// <returns>Owner when the code exists; null when unknown.</returns>
    Task<AbsenceStudentOwner?> ResolveAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>Batch form of <see cref="ResolveAsync"/>; results align with input order.</summary>
    Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
        IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
        string cycleCode,
        CancellationToken ct = default);

    /// <returns>Owner when the id exists in the school year; null when unknown.</returns>
    Task<AbsenceStudentOwner?> FindByIdAsync(
        long id, string schoolYear, string cycleCode, CancellationToken ct = default);
}

/// <summary>
/// Absence application service. Ports validation + bulk/replace semantics from
/// <c>main/ipc/absences.js</c> + <c>main/repos/absences.js</c>:
/// required fields, date/month rule, hours 0–24, days 0–31, 5000-row batch cap,
/// SCHOOL_YEAR_MISMATCH / CYCLE_SCOPE_MISMATCH / INCOMPLETE_COVERAGE.
/// The cycle always comes from the session actor and every write is
/// viewer-forbidden, matching Electron <c>handleWrite</c>.
/// </summary>
public sealed class AbsenceService
{
    public const int MaxBatchSize = 5000;

    private readonly IAbsenceRepository _repo;
    private readonly IAbsenceStudentResolver _students;
    private readonly IUnitOfWork _unit;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _timeProvider;
    private readonly IHolidayProvider _holidays;
    private readonly IAcademicWriteGuard _guard;
    private readonly IAbsenceCorrectionStore? _correctionStore;

    public AbsenceService(
        IAbsenceRepository repo,
        IAbsenceStudentResolver students,
        IUnitOfWork unit,
        IActorProvider actor,
        TimeProvider? timeProvider = null,
        IHolidayProvider? holidays = null,
        IAcademicWriteGuard? guard = null,
        IAbsenceCorrectionStore? correctionStore = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(students);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _students = students;
        _unit = unit;
        _actor = actor;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _holidays = holidays ?? new ConfiguredHolidayProvider();
        _guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveAbsenceCalendarSnapshot(), _timeProvider);
        _correctionStore = correctionStore;
    }

    public async Task<AbsenceCorrectionSnapshot?> GetHistoricalCorrectionSnapshotAsync(
        long studentId, string schoolYear, DateOnly date, CancellationToken ct = default)
    {
        string year = RequireCorrectionContext(schoolYear, date, null);
        ActorContext actor = _actor.Current;
        string cycle = AccessPolicy.RequireCycle(actor);
        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Absence correction storage is not configured.");
        }
        AbsenceStudentOwner? owner = await _students.FindByIdAsync(studentId, year, cycle, ct).ConfigureAwait(false);
        if (owner is null || owner.ForeignCycle)
        {
            return null;
        }
        return await _correctionStore.ReadSnapshotAsync(studentId, year, cycle, absenceDate: date, ct).ConfigureAwait(false);
    }

    public async Task CorrectHistoricalDayAsync(AbsenceCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        AbsenceCorrection.Validate(request);
        string year = RequireCorrectionContext(request.SchoolYear, request.AbsenceDate, request);
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("A historical absence correction requires a confirmed operation.");
        if (!confirmation.Matches(AbsenceCorrection.For(request)) || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The absence correction does not match its confirmation.");
        }
        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Absence correction storage is not configured.");
        }
        _guard.Require(new AcademicWriteIntent(Capability.AbsencesWrite, year,
            Section: request.Section, Date: request.AbsenceDate, StudentId: request.StudentId,
            Operation: AbsenceCorrection.Operation));
        AbsenceStudentOwner? owner = await _students.FindByIdAsync(
            request.StudentId, year, request.CycleCode, ct).ConfigureAwait(false);
        if (owner is null || owner.ForeignCycle || owner.Code != request.StudentCode)
        {
            throw new BusinessRuleException("تغير التلميذ أو السلك الدراسي؛ أعد تحميل البيانات.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }
        if (request.AbsenceDate > DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime))
        {
            throw new AbsenceValidationException("لا يمكن تصحيح الغياب لتاريخ مستقبلي", "FUTURE_DATE");
        }
        await _correctionStore.CorrectAsync(request, ct).ConfigureAwait(false);
    }

    private string RequireCorrectionContext(
        string schoolYear, DateOnly date, AbsenceCorrectionRequest? request)
    {
        string year = RequireSchoolYear(schoolYear);
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.AbsencesWrite);
        AccessPolicy.Require(actor, Capability.YearReopen);
        if (_actor is not ICorrectionSession session || session.CorrectionStamp.SelectedYear != year
            || SchoolYearCalendar.FromDate(date) != year
            || string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(_timeProvider)) >= 0
            || request is not null && (request.CycleCode != actor.CycleCode || request.SchoolYear != year))
        {
            throw new BusinessRuleException("وجهة التصحيح لا تطابق جلسة العمل أو السنة الدراسية.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }
        return year;
    }

    public async Task<MonthlyAbsenceImportResult> ImportMonthlyAsync(
        string schoolYear,
        IReadOnlyList<MonthlyAbsenceWrite> writes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writes);
        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.AbsencesWrite, year));
        if (writes.Count == 0)
        {
            return new MonthlyAbsenceImportResult(0, 0, 0);
        }

        foreach (MonthlyAbsenceWrite write in writes)
        {
            ValidateRow(new Absence
            {
                StudentCode = write.StudentCode,
                Month = write.Month,
                AbsenceType = write.AbsenceType,
                Days = write.Days,
                Hours = write.Hours,
                SchoolYear = year,
            }, year);
        }

        return await _unit.ExecuteAsync(async unitCt =>
        {
            // Own the locks inside this guarded workflow: canonicalize, deduplicate and
            // order the (student, data school year, month) keys and acquire them before
            // ApplyMonthlyBatchAsync reads or writes any stored total, so a direct caller
            // cannot race a concurrent daily save or monthly import on stale totals.
            // Import callers that already hold the same locks (AbsencesCommitter) simply
            // re-acquire them re-entrantly on the same transaction.
            await AcquireMonthLocksAsync(
                writes.Select(w => (StudentCode: w.StudentCode, SchoolYear: year, Month: w.Month)),
                unitCt).ConfigureAwait(false);
            return await _repo.ApplyMonthlyBatchAsync(year, cycle, writes, unitCt).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Acquires the ordered per-(student, data school year, canonical month) transaction
    /// locks shared with daily saves, inside the current unit of work. Monthly import
    /// callers take these before reading stored totals so blank cells resolve from rows
    /// no concurrent daily save or monthly import can change underneath; validation and
    /// persistence then stay in the same transaction. No-op on SQLite, where the ambient
    /// transaction serializes writers instead.
    /// </summary>
    /// <remarks>
    /// Internal to the guarded absence workflow (the import committer and
    /// <see cref="ImportMonthlyAsync"/>): it is not a public forwarding surface. Keys are
    /// canonicalized (student code and data school year trimmed, month canonicalized),
    /// blank keys dropped, duplicates collapsed, and the remainder sorted deterministically
    /// by student, data school year, then month — the same order the repository applies —
    /// so overlapping batches in any input order serialize instead of deadlocking. Every
    /// distinct data school year is re-checked through the academic write guard
    /// (capability, actor cycle, closed/non-current year) before any lock is taken; monthly
    /// locks carry no confirmed-correction bypass, matching <see cref="ImportMonthlyAsync"/>.
    /// Historical single-day corrections go through <see cref="CorrectHistoricalDayAsync"/>
    /// and never take monthly locks here.
    /// </remarks>
    internal Task AcquireMonthLocksAsync(
        IEnumerable<(string StudentCode, string SchoolYear, string Month)> lockKeys,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lockKeys);
        AccessPolicy.Require(_actor.Current, Capability.AbsencesWrite);

        List<(string StudentCode, string SchoolYear, string Month)> keys = lockKeys
            .Select(k => (
                StudentCode: (k.StudentCode ?? string.Empty).Trim(),
                SchoolYear: (k.SchoolYear ?? string.Empty).Trim(),
                Month: AbsenceMonth.Canonicalize(k.Month)))
            .Where(k => k.StudentCode.Length > 0 && k.SchoolYear.Length > 0 && k.Month.Length > 0)
            .Distinct()
            .OrderBy(k => k.StudentCode, StringComparer.Ordinal)
            .ThenBy(k => k.SchoolYear, StringComparer.Ordinal)
            .ThenBy(k => k.Month, StringComparer.Ordinal)
            .ToList();

        if (keys.Count == 0)
        {
            return Task.CompletedTask;
        }

        foreach (string year in keys.Select(k => k.SchoolYear).Distinct(StringComparer.Ordinal))
        {
            _guard.Require(AcademicWriteIntent.ForYear(Capability.AbsencesWrite, year));
        }

        return _repo.AcquireMonthLocksAsync(keys, ct);
    }

    public async Task<int> CountAsync(string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.CountAsync(RequireSchoolYear(schoolYear), cycle, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.ListByYearAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
        string studentCode, string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetByStudentCodeAsync(
            studentCode.Trim(), RequireSchoolYear(schoolYear), cycle, ct).ConfigureAwait(false);
    }

    public async Task<AbsenceStatsDto> GetStatsAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetStatsAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetSummaryByStudentAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetAnalyticsAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public Task<int> DeleteByIdAsync(long id, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.AbsencesWrite);
        return DeleteByIdCoreAsync(id, selectedSchoolYear: null, AccessPolicy.RequireCycle(actor), ct);
    }

    public Task<int> DeleteByIdAsync(
        long id, string schoolYear, CancellationToken ct = default)
    {
        string year = RequireSchoolYear(schoolYear);
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.AbsencesWrite);
        return DeleteByIdCoreAsync(id, year, AccessPolicy.RequireCycle(actor), ct);
    }

    private async Task<int> DeleteByIdCoreAsync(
        long id, string? selectedSchoolYear, string cycle, CancellationToken ct)
    {
        if (id <= 0)
        {
            return 0;
        }

        if (selectedSchoolYear is not null)
        {
            _guard.Require(AcademicWriteIntent.ForYear(
                Capability.AbsencesWrite, selectedSchoolYear));
        }

        return await _unit.ExecuteAsync(async unitCt =>
        {
            AbsenceDto? row = await _repo.FindByIdAsync(id, unitCt).ConfigureAwait(false);
            if (row is null || !string.Equals(row.CycleCode, cycle, StringComparison.Ordinal))
            {
                return 0;
            }

            if (string.IsNullOrWhiteSpace(row.SchoolYear))
            {
                throw new BusinessRuleException("السنة الدراسية غير صالحة.", AcademicWriteGuardErrorCodes.InvalidSchoolYear);
            }

            if (selectedSchoolYear is not null
                && !string.Equals(row.SchoolYear, selectedSchoolYear, StringComparison.Ordinal))
            {
                throw new BusinessRuleException(
                    "لا يمكن حذف سجل غياب خارج سنة الجلسة المحددة.",
                    "SESSION_SCHOOL_YEAR_MISMATCH");
            }

            _guard.Require(AcademicWriteIntent.ForYear(Capability.AbsencesWrite, row.SchoolYear));
            return await _repo.DeleteByIdAsync(id, cycle, unitCt).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public async Task<int> DeleteByYearAsync(string schoolYear, CancellationToken ct = default)
    {
        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.AbsencesWrite, year));
        return await _unit.ExecuteAsync(
            unitCt => _repo.DeleteByYearAsync(year, cycle, unitCt), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
        string schoolYear, string? section, DateOnly? targetDate, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.ListDaysAsync(RequireSchoolYear(schoolYear), cycle, section, targetDate, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodeAsync(
        string studentCode, string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetDaysByStudentCodeAsync(
            studentCode.Trim(), RequireSchoolYear(schoolYear), cycle, ct).ConfigureAwait(false);
    }

    public void ValidateDailyDate(DateOnly date)
    {
        DateOnly today = DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);
        if (date > today)
        {
            throw new AbsenceValidationException("لا يمكن تسجيل الغياب لتاريخ مستقبلي", "FUTURE_DATE");
        }

        if (_holidays.IsHoliday(date))
        {
            throw new AbsenceValidationException("التاريخ المحدد يوافق عطلة مدرسية", "HOLIDAY");
        }

        if (date.DayOfWeek == DayOfWeek.Sunday)
        {
            throw new AbsenceValidationException("يوم الأحد عطلة أسبوعية", "SUNDAY");
        }
    }

    public Task<int> SaveDailyAbsencesAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        IReadOnlyList<AbsenceDay> dayRows,
        IReadOnlyList<string> deleteStudentCodes,
        CancellationToken ct = default) =>
        RecordDailySaveAsync(schoolYear, section, absenceDate, dayRows, deleteStudentCodes, sessionStatuses: null, ct);

    public Task<int> RecordDailySaveAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        IReadOnlyList<AbsenceDay> dayRows,
        IReadOnlyList<string> deleteStudentCodes,
        IReadOnlyList<ClassSessionStatus>? sessionStatuses = null,
        CancellationToken ct = default) =>
        RecordDailySaveAsync(schoolYear, section, absenceDate, dayRows, deleteStudentCodes, sessionStatuses, null, ct);

    public async Task<int> RecordDailySaveAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        IReadOnlyList<AbsenceDay> dayRows,
        IReadOnlyList<string> deleteStudentCodes,
        IReadOnlyList<ClassSessionStatus>? sessionStatuses,
        IReadOnlyList<AbsenceDay>? expectedDays,
        CancellationToken ct,
        IReadOnlyList<ClassSessionStatusChange>? sessionStatusChanges = null)
    {
        ArgumentNullException.ThrowIfNull(dayRows);
        ArgumentNullException.ThrowIfNull(deleteStudentCodes);
        if (sessionStatuses is not null && sessionStatusChanges is not null)
        {
            throw new ArgumentException("Specify either session status changes or a full replacement.");
        }

        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForAbsenceDate(year, absenceDate, section));

        ValidateDailyDate(absenceDate);

        Task SaveStatusesAsync(CancellationToken token) =>
            sessionStatusChanges is not null
                ? _repo.SaveSessionStatusChangesAsync(year, cycle, section, absenceDate, sessionStatusChanges, token)
                : sessionStatuses is not null
                    ? _repo.SaveSessionStatusesAsync(year, cycle, section, absenceDate, sessionStatuses, token)
                    : Task.CompletedTask;

        return await _unit.ExecuteAsync(async unitCt =>
        {
            HashSet<string> affectedCodes = new(StringComparer.Ordinal);
            foreach (AbsenceDay r in dayRows)
            {
                if (!string.IsNullOrWhiteSpace(r.StudentCode))
                {
                    affectedCodes.Add(r.StudentCode.Trim());
                }
            }

            foreach (string code in deleteStudentCodes)
            {
                if (!string.IsNullOrWhiteSpace(code))
                {
                    affectedCodes.Add(code.Trim());
                }
            }

            if (affectedCodes.Count > 0)
            {
                var keys = affectedCodes.Select(c => (StudentCode: c, SchoolYear: year)).ToList();
                IReadOnlyList<AbsenceStudentOwner?> owners = await _students
                    .ResolveManyAsync(keys, cycle, unitCt).ConfigureAwait(false);

                for (int i = 0; i < keys.Count; i++)
                {
                    AbsenceStudentOwner? owner = owners[i];
                    string code = keys[i].StudentCode;
                    if (owner is null)
                    {
                        throw new AbsenceValidationException(
                            $"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
                    }

                    if (owner.ForeignCycle)
                    {
                        throw new AbsenceValidationException(
                            $"سجل الغياب للرمز {code} لا ينتمي إلى السلك النشط",
                            "CYCLE_SCOPE_MISMATCH");
                    }
                }
            }

            if (affectedCodes.Count == 0)
            {
                await SaveStatusesAsync(unitCt).ConfigureAwait(false);

                return await _repo.SaveDailyAbsencesAsync(
                    year, cycle, section, absenceDate, dayRows, deleteStudentCodes, unitCt).ConfigureAwait(false);
            }

            List<string> affectedList = affectedCodes.ToList();
            string canonicalMonth = absenceDate.Month.ToString(System.Globalization.CultureInfo.InvariantCulture);

            // Acquire deterministic per-(student, year, month) transaction locks BEFORE reading
            // baseline oldDays so concurrent daily saves or monthly imports on PostgreSQL cannot
            // compute stale deltas and double-count hours/days.
            await _repo.AcquireMonthLocksAsync(year, canonicalMonth, affectedList, unitCt).ConfigureAwait(false);

            IReadOnlyList<AbsenceDay> oldDays = await _repo.GetDaysByStudentCodesAsync(
                affectedList, year, cycle, unitCt).ConfigureAwait(false);
            if (expectedDays is not null)
            {
                // Compare under the monthly locks before changing any row in the batch.
                // Identical concurrent submissions converge without a spurious conflict.
                var opened = expectedDays.ToDictionary(day => day.StudentCode, StringComparer.Ordinal);
                var current = oldDays.Where(day => day.AbsenceDate == absenceDate)
                    .ToDictionary(day => day.StudentCode, StringComparer.Ordinal);
                var proposed = dayRows.ToDictionary(day => day.StudentCode.Trim(), StringComparer.Ordinal);
                foreach (string code in affectedCodes)
                {
                    var stored = current.GetValueOrDefault(code);
                    if (!SameDailyEntry(stored, opened.GetValueOrDefault(code)) &&
                        !SameDailyEntry(stored, proposed.GetValueOrDefault(code)))
                    {
                        throw new BusinessRuleException(
                            "تغيّر غياب أحد التلاميذ في جلسة أخرى. راجع الغياب قبل إعادة الحفظ.",
                            "ABSENCE_DAY_CONFLICT");
                    }
                }
            }
            var oldDaysForMonth = oldDays
                .Where(d => d.AbsenceDate.Year == absenceDate.Year && d.AbsenceDate.Month == absenceDate.Month)
                .ToList();

            // D-SF14: the ordered per-(student, year, month) locks acquired above are held for the
            // whole unit, so storedTotals is read under the same locks monthly imports take before
            // resolving blank cells. On PostgreSQL (READ COMMITTED) a lock wait exposes the winner's
            // committed totals to the next read; on SQLite the ambient transaction serializes writers.
            int saved = await _repo.SaveDailyAbsencesAsync(
                year, cycle, section, absenceDate, dayRows, deleteStudentCodes, unitCt).ConfigureAwait(false);

            IReadOnlyList<AbsenceDto> storedTotals = await _repo.GetByStudentCodesAsync(
                affectedList, year, cycle, unitCt).ConfigureAwait(false);
            var storedForMonth = storedTotals
                .Where(a => string.Equals(AbsenceMonth.Canonicalize(a.Month), canonicalMonth, StringComparison.Ordinal))
                .ToList();

            IReadOnlyList<AbsenceDay> newDays = await _repo.GetDaysByStudentCodesAsync(
                affectedList, year, cycle, unitCt).ConfigureAwait(false);
            var newDaysForMonth = newDays
                .Where(d => d.AbsenceDate.Year == absenceDate.Year && d.AbsenceDate.Month == absenceDate.Month)
                .ToList();

            List<MonthlyAbsenceWrite> monthlyWrites = [];

            foreach (string studentCode in affectedList)
            {
                foreach (AbsenceType type in Enum.GetValues<AbsenceType>())
                {
                    var oldTypeDays = oldDaysForMonth
                        .Where(d => string.Equals(d.StudentCode, studentCode, StringComparison.Ordinal) && d.AbsenceType == type)
                        .ToList();
                    double oldDayHours = oldTypeDays.Sum(d => d.Hours);
                    double oldDayDays = oldTypeDays.Count(d => d.IsFullDay);

                    var newTypeDays = newDaysForMonth
                        .Where(d => string.Equals(d.StudentCode, studentCode, StringComparison.Ordinal) && d.AbsenceType == type)
                        .ToList();
                    double newDayHours = newTypeDays.Sum(d => d.Hours);
                    double newDayDays = newTypeDays.Count(d => d.IsFullDay);

                    double deltaHours = newDayHours - oldDayHours;
                    double deltaDays = newDayDays - oldDayDays;

                    if (Math.Abs(deltaHours) < 1e-6 && Math.Abs(deltaDays) < 1e-6)
                    {
                        continue;
                    }

                    var storedRows = storedForMonth
                        .Where(a => string.Equals(a.StudentCode, studentCode, StringComparison.Ordinal) && a.AbsenceType == type)
                        .ToList();

                    bool hadStored = storedRows.Count > 0;
                    double storedHours = storedRows.Sum(a => a.Hours);
                    double storedDays = storedRows.Sum(a => a.Days);

                    double newTotalHours;
                    double newTotalDays;

                    if (hadStored)
                    {
                        newTotalHours = Math.Max(0.0, storedHours + deltaHours);
                        newTotalDays = Math.Max(0.0, storedDays + deltaDays);
                    }
                    else
                    {
                        newTotalHours = Math.Max(0.0, newDayHours);
                        newTotalDays = Math.Max(0.0, newDayDays);
                    }

                    if (newTotalHours <= 0.0 && newTotalDays <= 0.0)
                    {
                        monthlyWrites.Add(new MonthlyAbsenceWrite(
                            studentCode,
                            canonicalMonth,
                            type,
                            Days: 0,
                            Hours: 0,
                            IsCleared: true));
                    }
                    else
                    {
                        monthlyWrites.Add(new MonthlyAbsenceWrite(
                            studentCode,
                            canonicalMonth,
                            type,
                            Days: newTotalDays,
                            Hours: newTotalHours,
                            IsCleared: false));
                    }
                }
            }

            if (monthlyWrites.Count > 0)
            {
                await _repo.ApplyMonthlyBatchAsync(year, cycle, monthlyWrites, unitCt).ConfigureAwait(false);
            }

            await SaveStatusesAsync(unitCt).ConfigureAwait(false);

            return saved;
        }, ct).ConfigureAwait(false);
    }

    private static bool SameDailyEntry(AbsenceDay? left, AbsenceDay? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.IsFullDay == right.IsFullDay && left.Hours == right.Hours &&
            left.AbsenceType == right.AbsenceType &&
            (left.IsFullDay || (left.Slots ?? "").Trim() == (right.Slots ?? "").Trim()) &&
            (left.Reason ?? "").Trim() == (right.Reason ?? "").Trim();
    }

    public async Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
        string schoolYear, string section, DateOnly sessionDate, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetSessionStatusesAsync(
            RequireSchoolYear(schoolYear), cycle, section, sessionDate, ct).ConfigureAwait(false);
    }

    public async Task SaveSessionStatusesAsync(
        string schoolYear, string section, DateOnly sessionDate, IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForAbsenceDate(year, sessionDate, section));

        await _unit.ExecuteAsync(
            unitCt => _repo.SaveSessionStatusesAsync(year, cycle, section, sessionDate, statuses, unitCt), ct)
            .ConfigureAwait(false);
    }

    public async Task<BulkAbsenceResultDto> SaveOneAsync(
        Absence row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        string year = RequireSchoolYear(row.SchoolYear);
        AcademicWriteIntent intent = row.AbsenceDate.HasValue
            ? AcademicWriteIntent.ForAbsenceDate(year, row.AbsenceDate.Value)
            : !string.IsNullOrWhiteSpace(row.Month)
                ? AcademicWriteIntent.ForAbsenceMonth(year, row.Month)
                : AcademicWriteIntent.ForYear(Capability.AbsencesWrite, year);
        string cycle = _guard.Require(intent);
        RequireFields(row);
        if (row.AbsenceDate is null)
        {
            throw new AbsenceValidationException("absence_date: تاريخ الغياب مطلوب");
        }

        ValidateRow(row);
        return await _unit.ExecuteAsync(async unitCt =>
        {
            Absence resolved = await ResolveOrThrowAsync(row, cycle, unitCt).ConfigureAwait(false);
            int applied = await _repo.UpsertAsync(resolved, unitCt).ConfigureAwait(false);
            return new BulkAbsenceResultDto(true, applied, 0, applied > 0 ? 0 : 1, []);
        }, ct).ConfigureAwait(false);
    }

    public async Task<BulkAbsenceResultDto> SaveBulkAsync(
        IEnumerable<Absence> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var items = rows.ToList();
        if (items.Count == 0)
        {
            RequireWriteCycle();
            return new BulkAbsenceResultDto(true, 0, 0, 0, []);
        }

        string cycle = string.Empty;
        foreach (Absence r in items)
        {
            string rowYear = RequireSchoolYear(r.SchoolYear);
            AcademicWriteIntent intent = r.AbsenceDate.HasValue
                ? AcademicWriteIntent.ForAbsenceDate(rowYear, r.AbsenceDate.Value)
                : !string.IsNullOrWhiteSpace(r.Month)
                    ? AcademicWriteIntent.ForAbsenceMonth(rowYear, r.Month)
                    : AcademicWriteIntent.ForYear(Capability.AbsencesWrite, rowYear);
            cycle = _guard.Require(intent);
        }
        if (items.Count > MaxBatchSize)
        {
            return new BulkAbsenceResultDto(false, 0, 0, 0, [], Error: "Batch size exceeds maximum of 5000");
        }

        int applied = 0;
        var skipped = new List<SkippedRowDto>();
        await _unit.ExecuteAsync(async unitCt =>
        {
            List<(string StudentCode, string SchoolYear)> keys = items
                .Select(a => ((a.StudentCode ?? string.Empty).Trim(), a.SchoolYear))
                .ToList();
            IReadOnlyList<AbsenceStudentOwner?> owners = await _students
                .ResolveManyAsync(keys, cycle, unitCt).ConfigureAwait(false);

            List<(int Index, Absence Row)> prepared = new(items.Count);
            bool[] skippedFlags = new bool[items.Count];
            string?[] skippedCodes = new string?[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                ValidateRow(items[i]);
                AbsenceStudentOwner? owner = owners[i];
                if (owner is null)
                {
                    // Reuse the single-row path for its exact validation message;
                    // this only runs for malformed input, not the happy path.
                    await ResolveOrThrowAsync(items[i], cycle, unitCt).ConfigureAwait(false);
                    continue;
                }

                if (owner.ForeignCycle)
                {
                    skippedFlags[i] = true;
                    skippedCodes[i] = owner.Code;
                    continue;
                }

                prepared.Add((i, WithOwner(items[i], owner)));
            }

            IReadOnlyList<bool> results = await _repo.UpsertBatchAsync(
                prepared.Select(p => p.Row).ToList(), unitCt).ConfigureAwait(false);
            for (int i = 0; i < prepared.Count; i++)
            {
                if (!results[i])
                {
                    int index = prepared[i].Index;
                    skippedFlags[index] = true;
                    skippedCodes[index] = prepared[i].Row.StudentCode;
                }
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (skippedFlags[i])
                {
                    skipped.Add(new SkippedRowDto(
                        skippedCodes[i] ?? items[i].StudentCode, items[i].SchoolYear));
                }
                else
                {
                    applied++;
                }
            }
        }, ct).ConfigureAwait(false);
        return new BulkAbsenceResultDto(true, applied, 0, skipped.Count, skipped);
    }

    /// <summary>
    /// All-or-nothing year replacement. Without <paramref name="confirm"/>, refuses
    /// with INCOMPLETE_COVERAGE when staged keys do not cover stored keys. The
    /// delete and every upsert share one unit, so a mid-replace failure keeps the
    /// stored year intact.
    /// </summary>
    public async Task<BulkAbsenceResultDto> ReplaceByYearAsync(
        string schoolYear, IEnumerable<Absence> rows, bool confirm = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.AbsencesWrite, year));
        var items = rows.ToList();
        if (items.Count > MaxBatchSize)
        {
            return new BulkAbsenceResultDto(false, 0, 0, 0, [], Error: "Batch size exceeds maximum of 5000");
        }

        foreach (var absence in items)
        {
            ValidateRow(absence, year);
        }

        BulkAbsenceResultDto result = new(true, 0, 0, 0, []);
        await _unit.ExecuteAsync(async unitCt =>
        {
            // The coverage snapshot and owner resolution must see the same state as
            // the delete/upsert, so they run inside the unit rather than before it.
            if (!confirm)
            {
                BulkAbsenceResultDto? guard =
                    await CheckCoverageAsync(year, cycle, items, unitCt).ConfigureAwait(false);
                if (guard is not null)
                {
                    result = guard;
                    return;
                }
            }

            List<(string StudentCode, string SchoolYear)> keys = items
                .Select(a => ((a.StudentCode ?? string.Empty).Trim(), a.SchoolYear))
                .ToList();
            IReadOnlyList<AbsenceStudentOwner?> owners = await _students
                .ResolveManyAsync(keys, cycle, unitCt).ConfigureAwait(false);

            var prepared = new List<Absence>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                Absence absence = items[i];
                if (!string.Equals(absence.SchoolYear.Trim(), year.Trim(), StringComparison.Ordinal))
                {
                    throw new AbsenceValidationException(
                        "سنة سجل الغياب لا تطابق سنة الاستبدال", "SCHOOL_YEAR_MISMATCH");
                }

                AbsenceStudentOwner owner = owners[i]
                    ?? throw new AbsenceValidationException(
                        $"لا يوجد تلميذ بالرمز {absence.StudentCode.Trim()} في السنة الدراسية المحددة");
                if (owner.ForeignCycle)
                {
                    throw new AbsenceValidationException(
                        $"سجل الغياب للرمز {absence.StudentCode.Trim()} لا ينتمي إلى السلك النشط",
                        "CYCLE_SCOPE_MISMATCH");
                }

                prepared.Add(WithOwner(absence, owner));
            }

            int deleted = await _repo.DeleteByYearAsync(year, cycle, unitCt).ConfigureAwait(false);
            IReadOnlyList<bool> results = await _repo.UpsertBatchAsync(prepared, unitCt)
                .ConfigureAwait(false);
            int applied = 0;
            var skipped = new List<SkippedRowDto>();
            for (int i = 0; i < prepared.Count; i++)
            {
                if (!results[i])
                {
                    skipped.Add(new SkippedRowDto(prepared[i].StudentCode, prepared[i].SchoolYear));
                }
                else
                {
                    applied++;
                }
            }

            result = new BulkAbsenceResultDto(true, applied, deleted, skipped.Count, skipped);
        }, ct).ConfigureAwait(false);
        return result;
    }

    private async Task<BulkAbsenceResultDto?> CheckCoverageAsync(
        string year, string cycle, List<Absence> items, CancellationToken ct)
    {
        var existing = await _repo.DistinctKeysByYearAsync(year, cycle, ct).ConfigureAwait(false);
        if (existing.Count == 0)
        {
            return null;
        }

        static string Key(string code, string month, string type) =>
            $"{code.Trim().ToUpperInvariant()}|{AbsenceMonth.Canonicalize(month)}|{type.Trim()}";

        var existingKeys = new HashSet<string>(
            existing.Select(r => Key(r.StudentCode, r.Month, r.AbsenceType)).Where(k => k != "||"),
            StringComparer.Ordinal);
        var stagedKeys = new HashSet<string>(
            items.Select(a => Key(a.StudentCode, a.Month, AbsenceTypeText.ToText(a.AbsenceType)))
                .Where(k => k != "||"),
            StringComparer.Ordinal);
        var missing = existingKeys.Where(k => !stagedKeys.Contains(k)).ToList();
        if (missing.Count == 0)
        {
            return null;
        }

        var stagedMonths = new HashSet<string>(
            items.Select(a => AbsenceMonth.Canonicalize(a.Month)).Where(m => m.Length > 0),
            StringComparer.Ordinal);
        var missingMonths = existing
            .Select(r => AbsenceMonth.Canonicalize(r.Month))
            .Where(m => m.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Where(m => !stagedMonths.Contains(m))
            .ToList();

        return new BulkAbsenceResultDto(
            false, 0, 0, 0, [],
            Code: "INCOMPLETE_COVERAGE",
            Error: "الملف لا يغطي كل سجلات الغياب المسجلة سابقاً لهذه السنة والسلك؛ الاستيراد سيحذف السجلات غير المغطاة. أعد تصدير ملف كامل أو أكد الاستبدال صراحة.",
            MissingMonths: missingMonths,
            MissingKeys: missing.Take(20).ToList());
    }

    private async Task<Absence> ResolveOrThrowAsync(
        Absence absence, string cycle, CancellationToken ct)
    {
        var owner = await _students.ResolveAsync(
            absence.StudentCode, absence.SchoolYear, cycle, ct).ConfigureAwait(false)
            ?? throw new AbsenceValidationException(
                $"لا يوجد تلميذ بالرمز {absence.StudentCode.Trim()} في السنة الدراسية المحددة");
        if (owner.ForeignCycle || !string.Equals(owner.CycleCode, cycle, StringComparison.Ordinal))
        {
            throw new AbsenceValidationException(
                $"سجل الغياب للرمز {absence.StudentCode.Trim()} لا ينتمي إلى السلك النشط",
                "CYCLE_SCOPE_MISMATCH");
        }

        return WithOwner(absence, owner);
    }

    private static Absence WithOwner(Absence absence, AbsenceStudentOwner owner) => new()
    {
        Id = absence.Id,
        StudentId = owner.Id,
        StudentCode = owner.Code,
        AbsenceDate = absence.AbsenceDate,
        Month = absence.Month,
        AbsenceType = absence.AbsenceType,
        Hours = absence.Hours,
        Days = absence.Days,
        Reason = absence.Reason,
        SchoolYear = absence.SchoolYear,
        CycleCode = owner.CycleCode,
        DeletedAt = absence.DeletedAt,
        CreatedAt = absence.CreatedAt,
    };

    private string RequireWriteCycle()
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.AbsencesWrite);
        return AccessPolicy.RequireCycle(actor);
    }

    /// <summary>Ports <c>validateAbsenceRow</c>: both date and month empty is rejected.</summary>
    public static void ValidateRow(Absence absence, string? expectedYear = null)
    {
        RequireFields(absence);
        string rowYear = RequireSchoolYear(absence.SchoolYear);
        if (expectedYear is not null && !string.Equals(rowYear.Trim(), expectedYear.Trim(), StringComparison.Ordinal))
        {
            throw new AbsenceValidationException("سنة سجل الغياب لا تطابق سنة الاستبدال", "SCHOOL_YEAR_MISMATCH");
        }

        if (!AbsenceMonth.IsValid(absence.Month))
        {
            throw new AbsenceValidationException("month: صيغة الشهر غير صحيحة (رقم 1-12 أو YYYY-MM أو «سنوي»)", "INVALID_MONTH");
        }
        if (absence.AbsenceDate is null && string.IsNullOrWhiteSpace(absence.Month))
        {
            throw new AbsenceValidationException("month: يجب تحديد الشهر (month) أو تاريخ الغياب (absence_date)");
        }

        if (absence.AbsenceDate is not null)
        {
            if (!double.IsFinite(absence.Hours) || absence.Hours is < 0 or > 24)
            {
                throw new AbsenceValidationException("hours: يجب أن تكون بين 0 و 24");
            }

            if (!double.IsFinite(absence.Days) || absence.Days is < 0 or > 31)
            {
                throw new AbsenceValidationException("days: يجب أن تكون بين 0 و 31");
            }
        }
        else
        {
            if (!double.IsFinite(absence.Hours) || absence.Hours is < 0 or > 300)
            {
                throw new AbsenceValidationException("hours: يجب أن تكون بين 0 و 300");
            }

            if (!double.IsFinite(absence.Days) || absence.Days is < 0 or > 31)
            {
                throw new AbsenceValidationException("days: يجب أن تكون بين 0 و 31");
            }

            if (Math.Abs(absence.Days * 2 - Math.Round(absence.Days * 2)) > 1e-6)
            {
                throw new AbsenceValidationException("days: يجب أن تكون بمضاعفات 0.5");
            }
        }
    }

    private static void RequireFields(Absence absence)
    {
        if (string.IsNullOrWhiteSpace(absence.StudentCode))
        {
            throw new AbsenceValidationException("student_code: مطلوب");
        }

        RequireSchoolYear(absence.SchoolYear);
    }

    private static string RequireSchoolYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AbsenceValidationException("school_year: مطلوب");
        }

        return value;
    }
}

/// <summary>Validation failure carrying an optional legacy error code.</summary>
public sealed class AbsenceValidationException : UserFacingException
{
    public override string? Code { get; }

    public AbsenceValidationException(string message, string? code = null)
        : base(message) => Code = code;
}


file sealed class PermissiveAbsenceCalendarSnapshot : Pencil2.Application.Calendar.ISchoolYearCalendarSnapshot
{
    public bool IsClosed(string schoolYear) => false;
}
