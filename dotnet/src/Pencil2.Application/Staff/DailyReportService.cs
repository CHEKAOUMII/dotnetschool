// Shared staff/students reconstruction (§5.6 / rebuild plan §6.5a): the daily report
// aggregates. Ports js/pages/staff-daily-report.js loadReport/getDetailedSessionsForDay
// and enriches the institutional daily report with:
// - staff absences of the day deduped by "id:<teacherId>" else "name:<name>::subject:<subject>";
// - each absence's timetable rows for that weekday/period produce the schedule blocks,
//   affected sections, detailed compensation sessions (1 slot = 1 hour) and the
//   per-section lost-hours table;
// - the cycle label is the linked session cycle (localized for standard cycle codes),
//   else the legacy fallback text;
// - lost sessions come from the shared AbsenceImpactCalculator over ONE scoped batch
//   timetable read (review plan §3, candidates 04/08), so preview, report, seeding and
//   reconciliation agree;
// - detailed sessions are auto-persisted through compensation seeding of the exact
//   calculated candidates unless the report context is administrative or the academic
//   write guard refuses the captured scope (viewer / historical / closed year); the
//   outcome is exposed as a typed seeded/skipped/failed contract and the rows are read
//   back from actual persistence for the done/total stat card, the "already persisted"
//   flag, and sessions compensated today;
// - student daily absences and unheld class sessions aggregated by section;
// - tags are read through ITagNoteService (read-only here).
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class DailyReportService : IDailyReportService
{
    /// <summary>Legacy formatLinkedCycle fallback (staff-daily-report.js L99).</summary>
    public const string UnlinkedCycleLabel =
        "غير محدد — لم تُربط الحصة بسلك في جدول الحصص";

    /// <summary>Honest Arabic display label when a teacher ID has no resolved or stored name.</summary>
    public const string MissingTeacherNameLabel = "أستاذ بدون اسم";

    /// <summary><see cref="DailyReportCompensationPersistence"/> skip code for the administrative context.</summary>
    public const string AdministrativeSkipCode = "ADMINISTRATIVE";

    private readonly IStaffAttendanceRepository _attendance;
    private readonly IStaffTimetableReader _timetable;
    private readonly ICompensationRepository _compensation;
    private readonly ICompensationService _compensationService;
    private readonly ITagNoteService _tagNotes;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly DailyReportOptions _options;
    private readonly CompensationOptions _compensationOptions;
    private readonly Action<Exception, DateOnly, int>? _reportSeedFailure;
    private readonly IAbsenceRepository? _studentAbsences;
    private readonly IStudentRepository? _students;
    private readonly ITeacherRepository? _teachers;
    private readonly TimeProvider _clock;
    private readonly IAcademicWriteGuard _guard;

    public DailyReportService(
        IStaffAttendanceRepository attendance,
        IStaffTimetableReader timetable,
        ICompensationRepository compensation,
        ICompensationService compensationService,
        ITagNoteService tagNotes,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        DailyReportOptions? options = null,
        CompensationOptions? compensationOptions = null,
        Action<Exception, DateOnly, int>? reportSeedFailure = null,
        IAbsenceRepository? studentAbsences = null,
        IStudentRepository? students = null,
        ITeacherRepository? teachers = null,
        TimeProvider? clock = null,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(attendance);
        ArgumentNullException.ThrowIfNull(timetable);
        ArgumentNullException.ThrowIfNull(compensation);
        ArgumentNullException.ThrowIfNull(compensationService);
        ArgumentNullException.ThrowIfNull(tagNotes);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);

        _attendance = attendance;
        _timetable = timetable;
        _compensation = compensation;
        _compensationService = compensationService;
        _tagNotes = tagNotes;
        _actor = actor;
        _schoolYears = schoolYears;
        _options = options ?? new DailyReportOptions();
        _compensationOptions = compensationOptions ?? new CompensationOptions();
        _reportSeedFailure = reportSeedFailure;
        _studentAbsences = studentAbsences;
        _students = students;
        _teachers = teachers;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
    }

    /// <summary>Translates canonical cycle codes to their Arabic labels while keeping custom codes intact.</summary>
    public static string FormatCycleLabel(string? cycleCode)
    {
        string trimmed = cycleCode?.Trim() ?? string.Empty;
        return trimmed switch
        {
            CycleCodes.Collegial => "الثانوي الإعدادي",
            CycleCodes.Qualifiant or "secondary_qualifying" => "الثانوي التأهيلي",
            CycleCodes.Primary => "الابتدائي",
            _ => trimmed,
        };
    }

    /// <summary>
    /// Builds the day report. The lost sessions come from the shared
    /// <see cref="AbsenceImpactCalculator"/> over one scoped batch timetable read; the
    /// compensation auto-seed is an explicit, guarded step whose outcome is exposed as
    /// <see cref="DailyReportDto.CompensationPersistence"/> (seeded / skipped / failed).
    /// This method can write (the guarded seed), so it is not a read-only operation.
    /// </summary>
    public async Task<DailyReportDto> BuildAsync(
        DateOnly day, bool administrative = false, CancellationToken ct = default)
    {
        // Captured scope: the calculation, the guard evaluation, and the persistence all
        // run against this one data school year + session cycle pair.
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        bool hasTimetable = await _timetable.HasTimetableDataAsync(year, cycle, ct).ConfigureAwait(false);

        IReadOnlyList<StaffAttendanceRecord> absences = await _attendance.QueryAsync(
            new StaffAttendanceEntryFilter(year, day, day, AttendanceType.Absence), ct)
            .ConfigureAwait(false);
        IReadOnlyList<StaffAttendanceRecord> lates = await _attendance.QueryAsync(
            new StaffAttendanceEntryFilter(year, day, day, AttendanceType.Late), ct)
            .ConfigureAwait(false);

        var absencesByTeacher = absences
            .Where(a => (a.TeacherId is > 0) || !string.IsNullOrWhiteSpace(a.TeacherName))
            .GroupBy(a => a.TeacherId is > 0
                ? $"id:{a.TeacherId}"
                : string.Concat("name:", (a.TeacherName ?? string.Empty).Trim(), "::subject:", (a.Subject ?? string.Empty).Trim()),
                StringComparer.Ordinal);

        // Resolve each group's lookup name/identity, then read the whole scope's
        // timetable in ONE scoped batch call shared by the display rows and the
        // lost-session calculation.
        List<(List<StaffAttendanceRecord> Records, string DisplayName, TeacherIdentity Identity)> groups = new();
        foreach (var group in absencesByTeacher)
        {
            List<StaffAttendanceRecord> records = [.. group];
            string lookupName = ResolveTeacherName(records, year, ct);
            string displayName = lookupName.Length == 0 ? MissingTeacherNameLabel : lookupName;
            groups.Add((records, displayName, TeacherIdentity.Normalize(records[0].TeacherId, lookupName)));
        }

        IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> lessonsByTeacher =
            groups.Count == 0
                ? new Dictionary<TeacherIdentity, IReadOnlyList<StaffLesson>>()
                : await _timetable.GetTeachersLessonsBatchAsync(
                    [.. groups.Select(group => group.Identity).Distinct()], year, cycle, ct)
                    .ConfigureAwait(false);

        bool honorPeriod = _compensationOptions.HonorAbsencePeriod;

        // The shared absence-impact calculation — the exact candidates the report
        // displays, seeds, and reconciles with (preview/seeding/reconciliation agree).
        IReadOnlyList<LostSessionCandidate> candidates = AbsenceImpactCalculator.Calculate(
            [.. groups.Select(group => new TeacherAbsenceImpact(group.Identity, group.Records))],
            lessonsByTeacher,
            new AbsenceImpactOptions(
                HonorAbsencePeriod: honorPeriod,
                DedupeSessions: _options.DedupeSessions));

        List<DailyReportAbsenceRow> absenceRows = new(groups.Count);
        Dictionary<string, (double Hours, HashSet<string> Teachers)> hours =
            new(StringComparer.Ordinal);

        foreach (var (records, displayName, identity) in groups)
        {
            StaffAttendanceRecord first = records[0];
            IReadOnlyList<StaffLesson> lessons = lessonsByTeacher.TryGetValue(identity, out IReadOnlyList<StaffLesson>? found)
                ? found
                : [];

            string subject = records
                .Select(r => (r.Subject ?? string.Empty).Trim())
                .FirstOrDefault(s => s.Length > 0) ?? string.Empty;

            AbsencePeriod period = AbsenceImpactCalculator.CombinePeriods(
                records.Select(r => r.AbsencePeriod), honorPeriod);

            string cycleLabel = ResolveCycleLabel(lessons, day);

            string? reason = string.Join("، ", records
                .Select(r => r.Reason)
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Distinct(StringComparer.Ordinal));
            if (string.IsNullOrWhiteSpace(reason))
            {
                reason = null;
            }

            string? notes = string.Join("\n", records
                .Select(r => r.Notes)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal));
            if (string.IsNullOrWhiteSpace(notes))
            {
                notes = null;
            }

            absenceRows.Add(new DailyReportAbsenceRow(
                first.TeacherId,
                displayName,
                subject,
                AffectedSectionsResolver.GetScheduleForDay(lessons, day.DayOfWeek, period),
                reason,
                AffectedSectionsResolver.GetSectionsForDay(lessons, day.DayOfWeek, period),
                cycleLabel,
                notes));
        }

        // Lost hours per section come from the exact calculated candidates (1 slot = 1 hour).
        foreach (LostSessionCandidate candidate in candidates)
        {
            if (!hours.TryGetValue(candidate.Section, out (double Hours, HashSet<string> Teachers) bucket))
            {
                bucket = (0, new HashSet<string>(StringComparer.Ordinal));
            }

            bucket.Hours += 1;
            bucket.Teachers.Add(DisplayNameOf(candidate.Teacher));
            hours[candidate.Section] = bucket;
        }

        // Explicit persistence contract. The capability check happens here; the academic
        // write guard is evaluated against the same captured scope inside the helper.
        bool writer = AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite);
        (DailyReportCompensationPersistence persistence, HashSet<string> persisted) =
            await PersistAndReadCompensationAsync(
                day, year, cycle, administrative, writer, candidates, ct).ConfigureAwait(false);

        List<DailyReportSessionRow> sessionRows = candidates
            .OrderBy(session => session.Period)
            .ThenBy(session => session.SlotOrder)
            .ThenBy(session => session.Section, StringComparer.Ordinal)
            .Select(session =>
            {
                string teacherName = DisplayNameOf(session.Teacher);
                return new DailyReportSessionRow(
                    day,
                    teacherName,
                    session.Section,
                    session.SlotKey,
                    session.PeriodTime,
                    session.Subject,
                    persisted.Contains(SessionKey(session.Teacher.Id, teacherName, session.Section, session.SlotKey)));
            })
            .ToList();

        (int compensatedDone, int compensatedTotal, IReadOnlyList<DailyReportCompensatedSessionRow> compensatedToday) = administrative
            ? (0, 0, [])
            : await CountAndListCompensationAsync(day, year, ct).ConfigureAwait(false);

        List<DailyReportSectionHours> hoursBySection = hours
            .Select(pair => new DailyReportSectionHours(
                pair.Key,
                pair.Value.Hours,
                pair.Value.Teachers.Order(StringComparer.Ordinal).ToList()))
            .OrderByDescending(row => row.Hours)
            .ThenBy(row => row.Section, StringComparer.Ordinal)
            .ToList();

        IReadOnlyList<TagNoteGroup> tagGroups =
            await _tagNotes.ListByDateAsync(day, ct).ConfigureAwait(false);
        List<DailyReportTagRow> tags = tagGroups
            .Select(group => new DailyReportTagRow(
                group.NoteGroup,
                group.TagKey,
                group.TagLabel,
                group.EventTime,
                group.Title,
                group.NoteText,
                group.Mentions))
            .ToList();

        (int absentStudents, double unjustifiedHours, double justifiedHours, IReadOnlyList<DailyReportStudentSectionRow> studentSections) =
            await BuildStudentSummaryAsync(day, year, cycle, hoursBySection.Select(h => h.Section), ct).ConfigureAwait(false);

        return new DailyReportDto(
            Date: day,
            SchoolYear: year,
            CycleCode: cycle,
            HasTimetableData: hasTimetable,
            AbsentTeachers: absenceRows.Count,
            Lates: lates.Count,
            AffectedSections: hoursBySection.Count,
            LostHours: hoursBySection.Sum(row => row.Hours),
            CompensatedDone: compensatedDone,
            CompensatedTotal: compensatedTotal,
            Absences: absenceRows,
            SessionsNeedingCompensation: sessionRows,
            Tardiness: lates.Select(row => new DailyReportTardinessRow(
                (row.TeacherName ?? string.Empty).Trim(),
                row.ArrivalTime,
                row.LateDuration,
                row.Reason)).ToList(),
            HoursBySection: hoursBySection,
            Tags: tags,
            CompensatedToday: compensatedToday,
            AbsentStudents: absentStudents,
            StudentUnjustifiedHours: unjustifiedHours,
            StudentJustifiedHours: justifiedHours,
            StudentSections: studentSections,
            CompensationPersistence: persistence);
    }

    // ── Helpers ──

    private string ResolveTeacherName(List<StaffAttendanceRecord> records, string year, CancellationToken ct)
    {
        string? storedName = records.Select(row => row.TeacherName?.Trim())
            .FirstOrDefault(name => !string.IsNullOrEmpty(name));
        int? teacherId = records[0].TeacherId;
        Teacher? teacher = teacherId is > 0
            ? _teachers?.Find(teacherId.Value, ct)
            : null;
        return StaffAbsenceTeacherName.Resolve(teacher, year, storedName ?? string.Empty);
    }

    private static string SessionKey(
        int? teacherId, string teacherName, string section, string slot) =>
        teacherId is > 0
            ? $"id:{teacherId}|{section}|{slot}"
            : string.Concat("name:", teacherName.Trim(), "|", section, "|", slot);

    private static string DisplayNameOf(TeacherIdentity teacher) =>
        teacher.Name.Length == 0 ? MissingTeacherNameLabel : teacher.Name;

    private static string ResolveCycleLabel(IReadOnlyList<StaffLesson> lessons, DateOnly day)
    {
        foreach (StaffLesson lesson in lessons)
        {
            if (lesson.Day == day.DayOfWeek && !string.IsNullOrWhiteSpace(lesson.CycleCode))
            {
                return FormatCycleLabel(lesson.CycleCode);
            }
        }

        return UnlinkedCycleLabel;
    }

    /// <summary>
    /// The report's visible persistence contract. Administrative context performs zero
    /// compensation reads/writes; otherwise the academic write guard is evaluated against
    /// the same captured <paramref name="year"/> scope used for the calculation — an
    /// expected refusal (viewer, historical or closed year) counts as skipped with zero
    /// writes. When allowed, seeding uses the exact calculated candidates (no recompute),
    /// and the persisted flags are read back from actual persistence afterwards. Ordinary
    /// seed failures are reported as failed and the report still renders; cancellation
    /// propagates.
    /// </summary>
    private async Task<(DailyReportCompensationPersistence Persistence, HashSet<string> Persisted)> PersistAndReadCompensationAsync(
        DateOnly day,
        string year,
        string cycle,
        bool administrative,
        bool writer,
        IReadOnlyList<LostSessionCandidate> candidates,
        CancellationToken ct)
    {
        if (administrative)
        {
            return (DailyReportCompensationPersistence.Skipped(AdministrativeSkipCode),
                new HashSet<string>(StringComparer.Ordinal));
        }

        AcademicWriteDecision seedDecision = writer
            ? _guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StaffWrite, year))
            : AcademicWriteDecision.Refused(AuthorizationErrorCodes.Forbidden, AcademicWriteGuard.DefaultForbiddenReason);

        DailyReportCompensationPersistence persistence;
        if (seedDecision.IsRefused)
        {
            persistence = DailyReportCompensationPersistence.Skipped(seedDecision.Code);
        }
        else if (candidates.Count == 0)
        {
            persistence = DailyReportCompensationPersistence.Seeded(0, 0);
        }
        else
        {
            try
            {
                // Seed from the exact calculated candidates instead of recomputing them;
                // the insert stays idempotent (unique legacy key + insert-ignore).
                List<CompensationSession> rows = candidates
                    .Select(candidate => AbsenceImpactCalculator.ToCompensationSession(candidate, year, cycle))
                    .ToList();
                CompensationSeedOutcome seed = await _compensationService
                    .SeedCalculatedSessionsAsync(year, rows, ct).ConfigureAwait(false);
                persistence = DailyReportCompensationPersistence.Seeded(seed.Inserted, seed.Ignored);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Legacy warns and keeps rendering the report when the auto-save fails.
                _reportSeedFailure?.Invoke(ex, day, candidates.Count);
                persistence = DailyReportCompensationPersistence.Failed(ex.Message);
            }
        }

        // Read the stored compensation back from actual persistence; the persisted flags
        // of the session rows come only from this read-back.
        HashSet<string> persisted = new(StringComparer.Ordinal);
        IReadOnlyList<CompensationSession> stored = await _compensation.QueryAsync(
            new CompensationFilter(
                year, day, day, Section: null, Subject: null, TeacherName: null, Done: null,
                Page: 1, PageSize: int.MaxValue), ct).ConfigureAwait(false);
        foreach (CompensationSession row in stored)
        {
            if (row.AbsenceDate == day)
            {
                persisted.Add(SessionKey(row.TeacherId, row.TeacherName, row.Section, StaffSessionIdentity.SlotKey(row)));
            }
        }

        return (persistence, persisted);
    }

    private async Task<(int Done, int Total, IReadOnlyList<DailyReportCompensatedSessionRow> CompensatedToday)> CountAndListCompensationAsync(
        DateOnly day, string year, CancellationToken ct)
    {
        IReadOnlyList<CompensationSession> rows = await _compensation.QueryAsync(
            new CompensationFilter(
                year, day, day, Section: null, Subject: null, TeacherName: null, Done: null,
                Page: 1, PageSize: int.MaxValue), ct).ConfigureAwait(false);
        List<CompensationSession> forDay = rows.Where(row => row.AbsenceDate == day).ToList();

        IReadOnlyList<CompensationSession> yearRows = await _compensation.ListByYearAsync(year, ct).ConfigureAwait(false);
        IEnumerable<CompensationSession> sourceRows = yearRows.Count > 0 ? yearRows : rows;
        List<DailyReportCompensatedSessionRow> compensatedToday = sourceRows
            .Where(row => row.Compensated && (row.CompensatedDate == day || (row.CompensatedDate is null && row.AbsenceDate == day)))
            .OrderBy(row => row.PeriodSlot, StringComparer.Ordinal)
            .ThenBy(row => row.Section, StringComparer.Ordinal)
            .Select(row => new DailyReportCompensatedSessionRow(
                row.AbsenceDate,
                row.TeacherName,
                row.Section,
                StaffSessionIdentity.SlotKey(row),
                row.PeriodTime,
                row.Subject))
            .ToList();

        return (forDay.Count(row => row.Compensated), forDay.Count, compensatedToday);
    }

    private async Task<(int AbsentStudents, double UnjustifiedHours, double JustifiedHours, IReadOnlyList<DailyReportStudentSectionRow> Sections)> BuildStudentSummaryAsync(
        DateOnly day,
        string year,
        string cycle,
        IEnumerable<string> impactedSections,
        CancellationToken ct)
    {
        if (_studentAbsences is null)
        {
            return (0, 0, 0, []);
        }

        IReadOnlyList<AbsenceDay> dayRows = await _studentAbsences
            .ListDaysAsync(year, cycle, section: null, targetDate: day, ct)
            .ConfigureAwait(false);

        Dictionary<string, (string Section, string FullName)> studentLookup = new(StringComparer.OrdinalIgnoreCase);
        if (_students is not null && dayRows.Count > 0)
        {
            IReadOnlyList<Student> roster = await _students.ListByYearAsync(year, cycle, ct).ConfigureAwait(false);
            foreach (Student student in roster)
            {
                string code = student.Code?.Trim() ?? string.Empty;
                if (code.Length > 0)
                {
                    string sec = SectionNameNormalizer.Normalize(student.Section ?? string.Empty);
                    studentLookup[code] = (sec.Length > 0 ? sec : "غير محدد", student.FullName?.Trim() ?? code);
                }
            }
        }

        Dictionary<string, SectionAbsenceAccumulator> bySection = new(StringComparer.Ordinal);
        HashSet<string> distinctAbsentCodes = new(StringComparer.OrdinalIgnoreCase);
        double totalUnjustified = 0;
        double totalJustified = 0;

        foreach (AbsenceDay row in dayRows)
        {
            if (row.Hours <= 0 && !row.IsFullDay)
            {
                continue;
            }

            string code = row.StudentCode?.Trim() ?? string.Empty;
            if (code.Length == 0)
            {
                continue;
            }

            distinctAbsentCodes.Add(code);
            (string section, string fullName) = studentLookup.TryGetValue(code, out var info)
                ? info
                : ("غير محدد", code);

            if (!bySection.TryGetValue(section, out SectionAbsenceAccumulator? acc))
            {
                acc = new SectionAbsenceAccumulator();
                bySection[section] = acc;
            }

            acc.StudentCodes.Add(code);
            double hrs = row.Hours > 0 ? row.Hours : (row.IsFullDay ? 4 : 0);
            if (row.AbsenceType == AbsenceType.Justified)
            {
                acc.JustifiedHours += hrs;
                totalJustified += hrs;
            }
            else
            {
                acc.UnjustifiedHours += hrs;
                totalUnjustified += hrs;
            }

            if (row.IsFullDay && acc.FullDayNames.Count < 4)
            {
                acc.FullDayNames.Add(fullName);
            }
        }

        HashSet<string> candidateSections = new(bySection.Keys, StringComparer.Ordinal);
        foreach (string sec in impactedSections)
        {
            if (!string.IsNullOrWhiteSpace(sec))
            {
                candidateSections.Add(sec);
            }
        }

        foreach (string sec in candidateSections)
        {
            if (string.Equals(sec, "غير محدد", StringComparison.Ordinal))
            {
                continue;
            }

            IReadOnlyList<ClassSessionStatus> statuses = await _studentAbsences
                .GetSessionStatusesAsync(year, cycle, sec, day, ct)
                .ConfigureAwait(false);
            List<string> unheld = statuses
                .Where(s => string.Equals(s.Status, ClassSessionStatus.NotHeld, StringComparison.Ordinal))
                .Select(s => s.Slot)
                .Where(slot => !string.IsNullOrWhiteSpace(slot))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (unheld.Count > 0)
            {
                if (!bySection.TryGetValue(sec, out SectionAbsenceAccumulator? acc))
                {
                    acc = new SectionAbsenceAccumulator();
                    bySection[sec] = acc;
                }

                acc.UnheldSlots.AddRange(unheld);
            }
        }

        List<DailyReportStudentSectionRow> sectionRows = bySection
            .Select(pair => new DailyReportStudentSectionRow(
                pair.Key,
                pair.Value.StudentCodes.Count,
                pair.Value.UnjustifiedHours,
                pair.Value.JustifiedHours,
                pair.Value.FullDayNames.ToList(),
                pair.Value.UnheldSlots))
            .OrderByDescending(row => row.AbsentStudents)
            .ThenByDescending(row => row.UnjustifiedHours + row.JustifiedHours)
            .ThenBy(row => row.Section, StringComparer.Ordinal)
            .ToList();

        return (distinctAbsentCodes.Count, totalUnjustified, totalJustified, sectionRows);
    }

    private sealed class SectionAbsenceAccumulator
    {
        public HashSet<string> StudentCodes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public double UnjustifiedHours { get; set; }
        public double JustifiedHours { get; set; }
        public HashSet<string> FullDayNames { get; } = new(StringComparer.Ordinal);
        public List<string> UnheldSlots { get; } = [];
    }
}
