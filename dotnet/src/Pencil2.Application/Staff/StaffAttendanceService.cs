// Shared staff/students reconstruction (§5.4 / rebuild plan §6.3): staff-attendance
// service. Ports js/pages/staff-attendance.js `saveRecord` (one record per
// schedulable date; duplicates reported, not written; the no-timetable fallback keeps
// every date), `getSectionsForDay`/`getScheduleForDay`/`getSchedulableDatesInRange`
// (via AffectedSectionsResolver) and `updateStats` (month-scoped cards + year total,
// PQ-A1). Quirks preserved: holidays are not checked (PQ-A2 — only timetable
// presence), and the `medical` reason is stored as «شهادة طبية» (PQ-A3).
// New registrations seed compensation lazily; edits/deletes reconcile already generated sessions.
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class StaffAttendanceService : IStaffAttendanceService
{
    /// <summary>Legacy reason dropdown (staff-attendance.html L117-126); the form
    /// additionally injects a dynamic <see cref="MedicalReasonValue"/> option.</summary>
    public static readonly IReadOnlyList<string> ReasonOptions = StaffAttendanceReasons.Options;

    /// <summary>Option value of the dynamic medical option (staff-attendance.js L27/L242).</summary>
    public const string MedicalReasonValue = StaffAttendanceReasons.MedicalValue;

    /// <summary>Label stored for the medical reason (staff-attendance.js L27, PQ-A3).</summary>
    public const string MedicalCertificateReason = StaffAttendanceReasons.MedicalCertificateLabel;

    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar");

    private readonly IStaffAttendanceRepository _repo;
    private readonly IStaffTimetableReader _timetable;
    private readonly ITeacherRepository _teachers;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly ICompensationRepository? _compensationRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly IAcademicWriteGuard _guard;

    public StaffAttendanceService(
        IStaffAttendanceRepository repo,
        IStaffTimetableReader timetable,
        ITeacherRepository teachers,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        ICompensationRepository? compensationRepo = null,
        IUnitOfWork? unitOfWork = null,
        TimeProvider? clock = null,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(timetable);
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _repo = repo;
        _timetable = timetable;
        _teachers = teachers;
        _actor = actor;
        _schoolYears = schoolYears;
        _compensationRepo = compensationRepo;
        _unitOfWork = unitOfWork ?? new PassthroughUnitOfWork();
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
    }

    // ── Writes ──

    /// <summary>
    /// Legacy <c>saveRecord</c>: absences expand over the range
    /// <c>From..To</c> (To defaults to From; lates always save a single day), one
    /// <see cref="StaffAttendanceRecord"/> per schedulable date. The repository
    /// applies the legacy conflict check (findConflict) and reports duplicates.
    /// </summary>
    public async Task<StaffAttendanceSaveOutcome> SaveAsync(
        StaffAttendanceSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));
        Validate(request, year);
        RequireRequestedTeacherInScope(request, year, cycle, ct);

        bool isLate = request.Type == AttendanceType.Late;
        AbsencePeriod period = isLate ? AbsencePeriod.FullDay : NormalizePeriod(request.Period);
        DateOnly to = isLate ? request.From : (request.To ?? request.From);

        IReadOnlyList<StaffLesson> lessons = await RequireTeacherLessonsAsync(request, year, cycle, ct).ConfigureAwait(false);

        SchedulableRange range = AffectedSectionsResolver.SelectSchedulableDates(
            lessons, request.From, to, period);
        if (range.Dates.Count == 0)
        {
            return new StaffAttendanceSaveOutcome(
                0, [], [], [], TimetableFiltered: true);
        }

        string? arrivalTime = isLate && TimeOnly.TryParseExact(request.ArrivalTime?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToString("HH:mm", CultureInfo.InvariantCulture)
            : null;

        List<StaffAttendanceRecord> records = new(range.Dates.Count);
        foreach (DateOnly date in range.Dates)
        {
            records.Add(new StaffAttendanceRecord
            {
                TeacherId = request.TeacherId,
                TeacherName = request.TeacherName,
                Subject = request.Subject,
                AttendanceDate = date,
                Type = request.Type,
                AbsencePeriod = period,
                ArrivalTime = arrivalTime,
                LateDuration = isLate ? request.LateDurationMinutes : null,
                Reason = MapReason(request.Reason),
                Notes = BlankToNull(request.Notes),
                SchoolYear = year,
            });
        }

        StaffAttendanceBatchOutcome batch = await _repo.SaveBatchAsync(records, ct).ConfigureAwait(false);
        return new StaffAttendanceSaveOutcome(
            batch.SavedCount, batch.SavedDates, batch.Duplicates, range.Dates, range.FilteredByTimetable);
    }

    /// <summary>Edit mode (legacy <c>staffAttendance.update</c>): updates exactly one
    /// record — no multi-date expansion.</summary>
    public async Task UpdateAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));
        Validate(request, year);
        if (request.Id is null or <= 0)
        {
            throw new BusinessRuleException("لم يتم العثور على السجل");
        }

        await _unitOfWork.ExecuteAsync(async innerCt =>
        {
            StaffAttendanceRecord? existing = await _repo.FindByIdAsync(request.Id.Value, innerCt).ConfigureAwait(false);
            if (existing is null)
            {
                throw new BusinessRuleException("لم يتم العثور على السجل");
            }
            if (existing.SchoolYear != year)
            {
                throw new BusinessRuleException("لا يمكن تعديل سجل لا ينتمي إلى سنة الجلسة");
            }

            RequirePersistedTeacherInScope(existing, year, cycle, innerCt);
            RequireRequestedTeacherInScope(request, year, cycle, innerCt);

            IReadOnlyList<StaffLesson> lessons = await RequireTeacherLessonsAsync(request, year, cycle, innerCt).ConfigureAwait(false);

            bool isLate = request.Type == AttendanceType.Late;
            AbsencePeriod period = isLate ? AbsencePeriod.FullDay : NormalizePeriod(request.Period);
            if (AffectedSectionsResolver.SelectSchedulableDates(lessons, request.From, request.From, period).Dates.Count == 0)
            {
                throw new BusinessRuleException("لا توجد حصص مجدولة للأستاذ خلال هذه الفترة");
            }
            string? arrivalTime = isLate && TimeOnly.TryParseExact(request.ArrivalTime?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.ToString("HH:mm", CultureInfo.InvariantCulture)
                : null;

            StaffAttendanceRecord updatedRecord = new()
            {
                Id = request.Id.Value,
                TeacherId = request.TeacherId,
                TeacherName = request.TeacherName,
                Subject = request.Subject,
                AttendanceDate = request.From,
                Type = request.Type,
                AbsencePeriod = period,
                ArrivalTime = arrivalTime,
                LateDuration = isLate ? request.LateDurationMinutes : null,
                Reason = MapReason(request.Reason),
                Notes = BlankToNull(request.Notes),
                SchoolYear = year,
            };

            await _repo.UpdateAsync(updatedRecord, innerCt).ConfigureAwait(false);

            if (_compensationRepo is not null)
            {
                if (existing.Type == AttendanceType.Absence)
                {
                    bool sameTarget = existing.TeacherId == updatedRecord.TeacherId
                        && string.Equals(existing.TeacherName, updatedRecord.TeacherName, StringComparison.Ordinal)
                        && existing.AttendanceDate == updatedRecord.AttendanceDate;

                    if (!sameTarget)
                    {
                        await ReconcileTeacherDateCompensationAsync(
                            year, cycle, existing.TeacherId, existing.TeacherName ?? string.Empty, existing.AttendanceDate, innerCt).ConfigureAwait(false);
                    }
                }

                if (updatedRecord.Type == AttendanceType.Absence || existing.Type == AttendanceType.Absence)
                {
                    await ReconcileTeacherDateCompensationAsync(
                        year, cycle, updatedRecord.TeacherId, updatedRecord.TeacherName, updatedRecord.AttendanceDate, innerCt).ConfigureAwait(false);
                }
            }
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Soft delete + audit (PF-6 replaces the legacy hard delete).</summary>
    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StaffWrite);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StaffWrite, year));

        await _unitOfWork.ExecuteAsync(async innerCt =>
        {
            StaffAttendanceRecord? existing = await _repo.FindByIdAsync(id, innerCt).ConfigureAwait(false);
            if (existing is null)
            {
                throw new BusinessRuleException("لم يتم العثور على السجل");
            }
            if (existing.SchoolYear != year)
            {
                throw new BusinessRuleException("لا يمكن حذف سجل لا ينتمي إلى سنة الجلسة");
            }

            RequirePersistedTeacherInScope(existing, year, cycle, innerCt);

            await _repo.DeleteAsync(id, innerCt).ConfigureAwait(false);

            if (_compensationRepo is not null && existing.Type == AttendanceType.Absence)
            {
                await ReconcileTeacherDateCompensationAsync(
                    year, cycle, existing.TeacherId, existing.TeacherName ?? string.Empty, existing.AttendanceDate, innerCt).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }

    // ── Queries ──

    /// <summary>Legacy <c>renderTable</c>: filtering (date range, type, teacher query) and
    /// paging happen in the repository via <see cref="IStaffAttendanceRepository.QueryPageAsync"/>;
    /// timetable lessons for the distinct teachers on the returned page are loaded in a single
    /// batch call so each row carries the normalized affected sections and merged schedule blocks
    /// for its weekday/period (absence → its stored period, late → full day).</summary>
    [ReadOnlyOperation]
    public async Task<StaffAttendancePage> QueryAsync(
        StaffAttendanceEntryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        StaffAttendanceRecordPage page = await _repo.QueryPageAsync(filter, ct).ConfigureAwait(false);
        if (page.Records.Count == 0)
        {
            return new StaffAttendancePage(page.Total, []);
        }

        List<TeacherIdentity> identities = page.Records
            .Select(r => TeacherIdentity.Normalize(r.TeacherId, r.TeacherName))
            .Distinct()
            .ToList();

        IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> lessonsByTeacher =
            await _timetable.GetTeachersLessonsBatchAsync(identities, filter.SchoolYear, cycle, ct)
                .ConfigureAwait(false);

        List<StaffAttendanceRow> rows = new(page.Records.Count);
        foreach (StaffAttendanceRecord record in page.Records)
        {
            AbsencePeriod period = record.Type == AttendanceType.Late
                ? AbsencePeriod.FullDay
                : record.AbsencePeriod;
            TeacherIdentity key = TeacherIdentity.Normalize(record.TeacherId, record.TeacherName);
            IReadOnlyList<StaffLesson> lessons = lessonsByTeacher.TryGetValue(key, out IReadOnlyList<StaffLesson>? found)
                ? found
                : [];
            IReadOnlyList<string> sections = AffectedSectionsResolver.GetSectionsForDay(
                lessons, record.AttendanceDate.DayOfWeek, period);
            IReadOnlyList<string> schedule = AffectedSectionsResolver.GetScheduleForDay(
                lessons, record.AttendanceDate.DayOfWeek, period);
            rows.Add(new StaffAttendanceRow(record, sections, schedule));
        }

        return new StaffAttendancePage(page.Total, rows);
    }

    /// <summary>Stat cards (legacy <c>updateStats</c>, PQ-A1): absences/lates of the
    /// current calendar month plus the year total; computed by the repository.</summary>
    public async Task<StaffAttendanceMonthStats> GetStatsAsync(CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        return await _repo.GetStatsAsync(year, today, ct).ConfigureAwait(false);
    }

    // ── Form options ──

    /// <summary>
    /// Teacher dropdown (legacy load from <c>teachers.getFromGrades</c> with fallback
    /// <c>getAll</c>; Q6 will add the grades source — for now the teachers table only).
    /// Deduplicates by id when present, else by trimmed name; <paramref name="subject"/>
    /// keeps teachers whose (comma-separated) subject list contains it; Arabic-aware
    /// name order.
    /// </summary>
    public async Task<IReadOnlyList<StaffTeacherOption>> GetTeacherOptionsAsync(
        string? subject, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string? subjectFilter = BlankToNull(subject);

        HashSet<string> seen = new(StringComparer.Ordinal);
        List<StaffTeacherOption> options = new();
        foreach (Teacher teacher in _teachers.List(year, ct))
        {
            if (teacher.DeletedAt is not null)
            {
                continue;
            }

            string name = teacher.FullName.Trim();
            if (name.Length == 0)
            {
                continue;
            }

            string key = teacher.Id > 0
                ? string.Create(CultureInfo.InvariantCulture, $"id:{teacher.Id}")
                : string.Concat("name:", name);
            if (!seen.Add(key))
            {
                continue;
            }

            if (subjectFilter is not null && !TeachesSubject(teacher.Subject, subjectFilter))
            {
                continue;
            }

            options.Add(new StaffTeacherOption(
                teacher.Id > 0 ? teacher.Id : null, name, BlankToNull(teacher.Subject)));
        }

        return options
            .OrderBy(o => o.Name, StringComparer.Create(ArabicCulture, ignoreCase: true))
            .ToList();
    }

    /// <summary>Subject dropdown: distinct subjects of the teacher options
    /// (legacy builds them from the teachers' comma-separated subject lists).</summary>
    public async Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default)
    {
        List<string> subjects = new();
        foreach (StaffTeacherOption teacher in await GetTeacherOptionsAsync(null, ct).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(teacher.Subject))
            {
                continue;
            }

            foreach (string part in teacher.Subject.Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0 && !subjects.Contains(trimmed, StringComparer.Ordinal))
                {
                    subjects.Add(trimmed);
                }
            }
        }

        return subjects.Order(StringComparer.Create(ArabicCulture, ignoreCase: false)).ToList();
    }

    /// <summary>False shows the shared no-timetable banner (§5.3 of the rebuild plan).</summary>
    [ReadOnlyOperation]
    public async Task<bool> HasTimetableDataAsync(CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _timetable.HasTimetableDataAsync(year, cycle, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> GetAffectedSectionsAsync(
        int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        IReadOnlyList<StaffLesson> lessons = await _timetable.GetTeacherLessonsAsync(
            teacherId, teacherName, year, cycle, ct).ConfigureAwait(false);
        return AffectedSectionsResolver.GetSectionsForDay(lessons, day.DayOfWeek, period);
    }

    /// <summary>Merged consecutive blocks for the day, e.g. «08:30-10:30, 14:30-15:30»
    /// (legacy <c>getScheduleForDay</c> + <c>mergeConsecutivePeriods</c>).</summary>
    public async Task<IReadOnlyList<string>> GetScheduleAsync(
        int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        IReadOnlyList<StaffLesson> lessons = await _timetable.GetTeacherLessonsAsync(
            teacherId, teacherName, year, cycle, ct).ConfigureAwait(false);
        return AffectedSectionsResolver.GetScheduleForDay(lessons, day.DayOfWeek, period);
    }

    /// <summary>Schedulable dates for the range (legacy
    /// <c>getSchedulableDatesInRange</c>; no-timetable keeps every date).</summary>
    public async Task<IReadOnlyList<DateOnly>> GetSchedulableDatesAsync(
        int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period,
        CancellationToken ct = default)
    {
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        IReadOnlyList<StaffLesson> lessons = await _timetable.GetTeacherLessonsAsync(
            teacherId, teacherName, year, cycle, ct).ConfigureAwait(false);
        return AffectedSectionsResolver.SelectSchedulableDates(lessons, from, through, period).Dates;
    }

    /// <summary>
    /// Absence impact preview for the form, routed through the shared
    /// <see cref="AbsenceImpactCalculator"/> (review plan §3, candidates 04/08): every
    /// lesson of the teacher that falls on a date of the range and inside the absent
    /// period (full day / morning / afternoon) is a lost session for its section — the
    /// same calculation the report, seeding and reconciliation use. Sections are
    /// normalized like the registry column (<see cref="SectionNameNormalizer"/>); lessons
    /// without a section are skipped, duplicate (date, slot, section) entries collapse,
    /// and a scheduled, identified lesson with a blank subject is retained (the shared
    /// blank-subject policy). A reversed range normalizes to the single From day, like
    /// <see cref="SaveAsync"/>.
    /// </summary>
    [ReadOnlyOperation]
    public async Task<StaffAbsenceImpact> PreviewAbsenceImpactAsync(
        int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period,
        CancellationToken ct = default)
    {
        if (teacherId is not > 0 && string.IsNullOrWhiteSpace(teacherName))
        {
            return StaffAbsenceImpact.Empty;
        }

        AbsencePeriod normalizedPeriod = NormalizePeriod(period);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        bool hasData = await _timetable.HasTimetableDataAsync(year, cycle, ct).ConfigureAwait(false);
        if (!hasData)
        {
            return StaffAbsenceImpact.Empty;
        }

        TeacherIdentity identity = TeacherIdentity.Normalize(teacherId, teacherName ?? string.Empty);
        IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> batch =
            await _timetable.GetTeachersLessonsBatchAsync([identity], year, cycle, ct).ConfigureAwait(false);
        IReadOnlyList<StaffLesson> lessons = batch.TryGetValue(identity, out IReadOnlyList<StaffLesson>? found)
            ? found
            : [];
        if (lessons.Count == 0)
        {
            return new StaffAbsenceImpact(true, false, [], [], []);
        }

        if (through < from)
        {
            through = from;
        }

        // One synthetic absence record per date of the range; the shared calculator
        // expands them exactly like persisted records.
        List<StaffAttendanceRecord> synthetic = new();
        for (DateOnly date = from; date <= through; date = date.AddDays(1))
        {
            synthetic.Add(new StaffAttendanceRecord
            {
                TeacherId = identity.Id,
                TeacherName = identity.Name,
                AttendanceDate = date,
                Type = AttendanceType.Absence,
                AbsencePeriod = normalizedPeriod,
                SchoolYear = year,
            });
        }

        IReadOnlyList<LostSessionCandidate> candidates = AbsenceImpactCalculator.Calculate(
            [new TeacherAbsenceImpact(identity, synthetic)],
            batch,
            new AbsenceImpactOptions());

        List<StaffLostSession> sessions = candidates
            .Select(candidate => new StaffLostSession(
                candidate.Date,
                AffectedSectionsResolver.DayName(candidate.Date.DayOfWeek),
                candidate.Section,
                candidate.SlotKey,
                candidate.PeriodTime,
                candidate.Subject))
            .ToList();
        return new StaffAbsenceImpact(
            true,
            true,
            [.. sessions.Select(s => s.Date).Distinct()],
            [.. sessions.Select(s => s.Section).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            sessions);
    }

    // ── Helpers ──

    /// <summary>
    /// The stored teacher must belong to the session school year and the actor's
    /// active education cycle. A missing or out-of-scope row is reported as not
    /// found so the id alone does not reveal another cycle's record.
    /// </summary>
    private void RequirePersistedTeacherInScope(
        StaffAttendanceRecord existing, string year, string cycle, CancellationToken ct)
    {
        if (!IsTeacherInActiveCycle(TeacherIdentity.Normalize(existing.TeacherId, existing.TeacherName), year, cycle, ct))
        {
            throw new BusinessRuleException("لم يتم العثور على السجل");
        }
    }

    private void RequireRequestedTeacherInScope(
        StaffAttendanceSaveRequest request, string year, string cycle, CancellationToken ct)
    {
        if (!IsTeacherInActiveCycle(TeacherIdentity.Normalize(request.TeacherId, request.TeacherName), year, cycle, ct))
        {
            throw new BusinessRuleException("الأستاذ(ة) غير مرتبط بالسلك التعليمي والسنة الدراسية الحاليين");
        }
    }

    private bool IsTeacherInActiveCycle(TeacherIdentity identity, string year, string cycle, CancellationToken ct)
    {
        int? teacherId = identity.Id is > 0 ? identity.Id : ResolveUnambiguousTeacherId(identity.Name, year, ct);
        return teacherId is > 0
            && _teachers.ListActiveForCycle(year, cycle, ct).Any(teacher => teacher.Id == teacherId.Value);
    }

    private int? ResolveUnambiguousTeacherId(string name, string year, CancellationToken ct)
    {
        if (name.Length == 0)
        {
            return null;
        }

        // Check the year roster before filtering by cycle so a namesake cannot confer access.
        int[] matchingIds = _teachers.List(year, ct)
            .Where(teacher => string.Equals(teacher.FullName.Trim(), name, StringComparison.Ordinal))
            .Select(teacher => teacher.Id)
            .Take(2)
            .ToArray();
        return matchingIds.Length == 1 ? matchingIds[0] : null;
    }

    private async Task<IReadOnlyList<StaffLesson>> RequireTeacherLessonsAsync(
        StaffAttendanceSaveRequest request, string year, string cycle, CancellationToken ct)
    {
        if (!await _timetable.HasTimetableDataAsync(year, cycle, ct).ConfigureAwait(false))
        {
            if (!request.AcknowledgeNoTimetable)
            {
                throw new BusinessRuleException("لا توجد بيانات جدول حصص للمؤسسة. يرجى تأكيد التسجيل اليدوي بدون جدول.");
            }
            return [];
        }

        IReadOnlyList<StaffLesson> lessons = await _timetable.GetTeacherLessonsAsync(
            request.TeacherId, request.TeacherName, year, cycle, ct).ConfigureAwait(false);
        if (lessons.Count == 0)
        {
            throw new BusinessRuleException("لا توجد حصص مجدولة للأستاذ(ة) في جدول الحصص. يرجى التحقق من مطابقة الأستاذ أو تصحيح الربط في جدول الحصص.");
        }
        return lessons;
    }

    private static void Validate(StaffAttendanceSaveRequest request, string year)
    {
        if (request.Type is not (AttendanceType.Absence or AttendanceType.Late))
        {
            throw new BusinessRuleException("نوع السجل غير صحيح");
        }
        // Legacy saveRecord L1005: «الرجاء اختيار أستاذ(ة)».
        if (request.TeacherId is null or <= 0 && string.IsNullOrWhiteSpace(request.TeacherName))
        {
            throw new BusinessRuleException("الرجاء اختيار أستاذ(ة)");
        }

        (int startYear, int endYear) = SchoolYearCalendar.ParseYears(year);
        DateOnly startBound = new(startYear, 8, 1);
        DateOnly endBound = new(endYear, 7, 31);

        if (request.From < startBound || request.From > endBound)
        {
            throw new BusinessRuleException($"تاريخ التسجيل يجب أن يكون ضمن السنة الدراسية ({startBound:dd/MM/yyyy} إلى {endBound:dd/MM/yyyy})");
        }

        if (request.Type == AttendanceType.Late)
        {
            // The form marks the late fields late-only; the service enforces what the
            // inputs constrain (time input + min=1/max=480 on the duration, form L131-143).
            if (string.IsNullOrWhiteSpace(request.ArrivalTime))
            {
                throw new BusinessRuleException("وقت الوصول مطلوب عند تسجيل التأخر");
            }

            if (!TimeOnly.TryParseExact(request.ArrivalTime.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                throw new BusinessRuleException("صيغة وقت الوصول غير صحيحة. يجب أن تكون بتنسيق HH:mm (مثال: 08:30)");
            }

            if (request.LateDurationMinutes is null or < 1 or > 480)
            {
                throw new BusinessRuleException("مدة التأخر يجب أن تكون بين 1 و 480 دقيقة");
            }

            return;
        }

        // Absence only (legacy checks the range inside the absence branch): to >= from.
        NormalizePeriod(request.Period);

        if (request.To is { } to)
        {
            if (to < startBound || to > endBound)
            {
                throw new BusinessRuleException($"تاريخ التسجيل يجب أن يكون ضمن السنة الدراسية ({startBound:dd/MM/yyyy} إلى {endBound:dd/MM/yyyy})");
            }

            if (to < request.From)
            {
                throw new BusinessRuleException("لا يمكن أن يكون تاريخ النهاية قبل تاريخ البداية");
            }
        }
    }

    private async Task ReconcileTeacherDateCompensationAsync(
        string year, string cycle, int? teacherId, string teacherName, DateOnly date, CancellationToken ct)
    {
        if (_compensationRepo is null)
        {
            return;
        }

        IReadOnlyList<CompensationSession> existingSessions = await _compensationRepo.GetSessionsForTeacherAndDateAsync(
            year, teacherId, teacherName, date, ct).ConfigureAwait(false);

        bool ambiguousName = _teachers.List(year, ct)
            .Count(t => !t.DeletedAt.HasValue && string.Equals(t.FullName.Trim(), teacherName.Trim(), StringComparison.Ordinal)) > 1;
        existingSessions = existingSessions
            .Where(s => (string.IsNullOrEmpty(s.CycleCode) || s.CycleCode == cycle)
                && (s.TeacherId is > 0 && s.TeacherId == teacherId || !ambiguousName))
            .ToList();

        if (existingSessions.Count == 0)
        {
            return;
        }

        IReadOnlyList<StaffAttendanceRecord> dayRecords = await _repo.QueryAsync(
            new StaffAttendanceEntryFilter(year, date, date, AttendanceType.Absence), ct).ConfigureAwait(false);

        List<StaffAttendanceRecord> teacherAbsences = dayRecords
            .Where(r => r.Type == AttendanceType.Absence
                && !r.DeletedAt.HasValue
                && (teacherId is > 0 && r.TeacherId == teacherId
                    || r.TeacherId is null && !ambiguousName
                        && string.Equals(r.TeacherName?.Trim(), teacherName.Trim(), StringComparison.Ordinal)))
            .ToList();

        // The expected sessions come from the same shared absence-impact calculation the
        // preview, report and seeding use (review plan §3, candidates 04/08).
        List<(string Section, string SlotKey, LostSessionCandidate Candidate)> expected = [];
        if (teacherAbsences.Count > 0)
        {
            Teacher? teacher = teacherId is > 0 ? _teachers.Find(teacherId.Value, ct) : null;
            string effectiveName = StaffAbsenceTeacherName.Resolve(teacher, year, teacherName);
            TeacherIdentity identity = TeacherIdentity.Normalize(teacherId, effectiveName);
            IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> batch =
                await _timetable.GetTeachersLessonsBatchAsync([identity], year, cycle, ct).ConfigureAwait(false);
            IReadOnlyList<StaffLesson> lessons = batch.TryGetValue(identity, out IReadOnlyList<StaffLesson>? found)
                ? found
                : [];

            if (lessons.Count == 0)
            {
                throw new BusinessRuleException("تعذر تسوية الحصص التعويضية: يرجى التحقق من جدول حصص الأستاذ وربطه قبل تعديل الغياب.");
            }

            IReadOnlyList<LostSessionCandidate> candidates = AbsenceImpactCalculator.Calculate(
                [new TeacherAbsenceImpact(identity, teacherAbsences)],
                batch,
                new AbsenceImpactOptions());
            expected = candidates
                .Select(candidate => (candidate.Section, candidate.SlotKey, candidate))
                .ToList();
        }

        HashSet<string> expectedKeys = expected
            .Select(e => $"{e.Section}|{e.SlotKey}")
            .ToHashSet(StringComparer.Ordinal);

        List<int> toDeleteIds = [];
        foreach (CompensationSession existing in existingSessions)
        {
            string key = $"{existing.Section}|{StaffSessionIdentity.SlotKey(existing)}";
            if (!expectedKeys.Contains(key))
            {
                if (existing.Compensated)
                {
                    throw new BusinessRuleException("لا يمكن تعديل أو حذف الغياب لوجود حصص تعويضية مكتملة مرتبطة به. يرجى التراجع عن إنجاز التعويض أولاً.");
                }

                toDeleteIds.Add(existing.Id);
            }
        }

        HashSet<string> existingKeys = existingSessions
            .Where(s => !toDeleteIds.Contains(s.Id))
            .Select(s => $"{s.Section}|{StaffSessionIdentity.SlotKey(s)}")
            .ToHashSet(StringComparer.Ordinal);

        List<CompensationSession> toAdd = [];
        foreach (var item in expected)
        {
            string key = $"{item.Section}|{item.SlotKey}";
            if (!existingKeys.Contains(key))
            {
                toAdd.Add(new CompensationSession
                {
                    AbsenceDate = date,
                    TeacherId = teacherId,
                    TeacherName = string.IsNullOrWhiteSpace(item.Candidate.Teacher.Name)
                        ? teacherName
                        : item.Candidate.Teacher.Name,
                    Section = item.Section,
                    PeriodSlot = item.SlotKey,
                    PeriodTime = item.Candidate.PeriodTime,
                    Subject = item.Candidate.Subject,
                    SchoolYear = year,
                    Reason = item.Candidate.Reason,
                    Notes = item.Candidate.Notes,
                    CycleCode = cycle,
                });
                existingKeys.Add(key);
            }
        }

        if (toDeleteIds.Count > 0 || toAdd.Count > 0)
        {
            await _compensationRepo.ReconcileSessionsAsync(toDeleteIds, toAdd, ct).ConfigureAwait(false);
        }
    }

    private static AbsencePeriod NormalizePeriod(AbsencePeriod period) =>
        period is AbsencePeriod.FullDay or AbsencePeriod.Morning or AbsencePeriod.Afternoon
            ? period
            : throw new BusinessRuleException("فترة الغياب غير صحيحة");

    private static string? MapReason(string? reason) =>
        string.Equals(reason, StaffAttendanceReasons.MedicalValue, StringComparison.Ordinal)
            ? StaffAttendanceReasons.MedicalCertificateLabel
            : reason;

    private static bool TeachesSubject(string? teacherSubject, string subject)
    {
        if (string.IsNullOrWhiteSpace(teacherSubject))
        {
            return false;
        }

        string wanted = ArabicText.Normalize(subject);
        foreach (string part in teacherSubject.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (string.Equals(trimmed, subject, StringComparison.Ordinal)
                || (wanted.Length > 0 && ArabicText.Normalize(trimmed) == wanted))
            {
                return true;
            }
        }

        return false;
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class PassthroughUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }
}
