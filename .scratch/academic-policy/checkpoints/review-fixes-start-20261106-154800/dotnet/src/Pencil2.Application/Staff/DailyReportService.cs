// Shared staff/students reconstruction (§5.6 / rebuild plan §6.5a): the daily report
// aggregates. Ports js/pages/staff-daily-report.js loadReport/getDetailedSessionsForDay:
// - staff absences of the day deduped by "id:<teacherId>" else "name:<name>::subject:<subject>";
// - each absence's timetable rows for that weekday/period produce the schedule blocks,
//   affected sections, detailed compensation sessions (1 slot = 1 hour) and the
//   per-section lost-hours table;
// - the cycle label is the linked session cycle, else the legacy fallback text;
// - detailed sessions are auto-persisted through compensation seeding unless the report
//   context is administrative (or the actor cannot write), then read back for the
//   done/total stat card and the "already persisted" flag;
// - tags are read through ITagNoteService (read-only here).
// Settings: CompensationOptions.HonorAbsencePeriod governs the absence-period filter for
// lost hours/sessions (PF-C1); DailyReportOptions.DedupeSessions dedupes a slot reached
// through several timetable keys (PF-D1). Both default false, preserving legacy.
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public sealed class DailyReportService : IDailyReportService
{
    /// <summary>Legacy formatLinkedCycle fallback (staff-daily-report.js L99).</summary>
    public const string UnlinkedCycleLabel =
        "غير محدد — لم تُربط الحصة بسلك في جدول الحصص";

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
        Action<Exception, DateOnly, int>? reportSeedFailure = null)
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
    }

    [ReadOnlyOperation]
    public async Task<DailyReportDto> BuildAsync(
        DateOnly day, bool administrative = false, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = await RequireSchoolYearAsync(ct).ConfigureAwait(false);
        bool hasTimetable = await _timetable.HasTimetableDataAsync(year, cycle, ct).ConfigureAwait(false);

        IReadOnlyList<StaffAttendanceRecord> absences = await _attendance.QueryAsync(
            new StaffAttendanceEntryFilter(year, day, day, AttendanceType.Absence), ct)
            .ConfigureAwait(false);
        IReadOnlyList<StaffAttendanceRecord> lates = await _attendance.QueryAsync(
            new StaffAttendanceEntryFilter(year, day, day, AttendanceType.Late), ct)
            .ConfigureAwait(false);

        List<StaffAttendanceRecord> uniqueAbsences = DedupeAbsences(absences);
        List<DailyReportAbsenceRow> absenceRows = new(uniqueAbsences.Count);
        List<SessionCandidate> sessions = [];
        Dictionary<string, (double Hours, HashSet<string> Teachers)> hours =
            new(StringComparer.Ordinal);
        HashSet<string> sessionKeys = new(StringComparer.Ordinal);

        foreach (StaffAttendanceRecord absence in uniqueAbsences)
        {
            string name = (absence.TeacherName ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                continue;
            }

            AbsencePeriod period = _compensationOptions.HonorAbsencePeriod
                ? absence.AbsencePeriod
                : AbsencePeriod.FullDay;
            IReadOnlyList<StaffLesson> lessons = await _timetable.GetTeacherLessonsAsync(
                absence.TeacherId, name, year, cycle, ct).ConfigureAwait(false);

            string cycleLabel = ResolveCycleLabel(lessons, day);
            absenceRows.Add(new DailyReportAbsenceRow(
                absence.TeacherId,
                name,
                (absence.Subject ?? string.Empty).Trim(),
                AffectedSectionsResolver.GetScheduleForDay(lessons, day.DayOfWeek, period),
                absence.Reason,
                AffectedSectionsResolver.GetSectionsForDay(lessons, day.DayOfWeek, period),
                cycleLabel,
                absence.Notes));

            foreach (StaffLesson lesson in lessons)
            {
                if (lesson.Day != day.DayOfWeek
                    || !AffectedSectionsResolver.MatchesPeriod(lesson.Period, period))
                {
                    continue;
                }

                string section = SectionNameNormalizer.Normalize(lesson.Section);
                if (section.Length == 0)
                {
                    continue;
                }

                string sessionKey = SessionKey(absence.TeacherId, name, section, lesson.SlotKey);
                if (_options.DedupeSessions && !sessionKeys.Add(sessionKey))
                {
                    continue;
                }

                sessions.Add(new SessionCandidate(
                    absence.TeacherId,
                    name,
                    section,
                    lesson,
                    string.IsNullOrWhiteSpace(lesson.Subject)
                        ? (absence.Subject ?? string.Empty).Trim()
                        : lesson.Subject.Trim()));

                if (!hours.TryGetValue(section, out (double Hours, HashSet<string> Teachers) bucket))
                {
                    bucket = (0, new HashSet<string>(StringComparer.Ordinal));
                }

                bucket.Hours += 1;
                bucket.Teachers.Add(name);
                hours[section] = bucket; // tuples are values: write the updated copy back
            }
        }

        HashSet<string> persisted = await PersistAndReadCompensationAsync(
            day, year, administrative, sessions, ct).ConfigureAwait(false);

        List<DailyReportSessionRow> sessionRows = sessions
            .OrderBy(session => session.Lesson.SlotOrder)
            .ThenBy(session => session.Section, StringComparer.Ordinal)
            .Select(session => new DailyReportSessionRow(
                day,
                session.TeacherName,
                session.Section,
                session.Lesson.SlotKey,
                TimetableSlots.SlotLabel(session.Lesson.SlotKey, session.Lesson.Period),
                session.Subject,
                persisted.Contains(SessionKey(
                    session.TeacherId, session.TeacherName, session.Section, session.Lesson.SlotKey))))
            .ToList();

        (int compensatedDone, int compensatedTotal) = administrative
            ? (0, 0)
            : await CountCompensationAsync(day, year, ct).ConfigureAwait(false);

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
            Tags: tags);
    }

    // ── Helpers ──

    /// <summary>Legacy getAbsenceLookupKey: id first, else name+subject (both trimmed).</summary>
    private static List<StaffAttendanceRecord> DedupeAbsences(
        IReadOnlyList<StaffAttendanceRecord> records)
    {
        List<StaffAttendanceRecord> unique = new(records.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (StaffAttendanceRecord record in records)
        {
            if (record.TeacherId is null or <= 0 && string.IsNullOrWhiteSpace(record.TeacherName))
            {
                continue; // legacy skips rows without a teacher identity
            }

            string key = record.TeacherId is > 0
                ? $"id:{record.TeacherId}"
                : string.Concat(
                    "name:", (record.TeacherName ?? string.Empty).Trim(),
                    "::subject:", (record.Subject ?? string.Empty).Trim());
            if (seen.Add(key))
            {
                unique.Add(record);
            }
        }

        return unique;
    }

    private static string SessionKey(
        int? teacherId, string teacherName, string section, string slot) =>
        teacherId is > 0
            ? $"id:{teacherId}|{section}|{slot}"
            : string.Concat("name:", teacherName.Trim(), "|", section, "|", slot);

    private static string ResolveCycleLabel(IReadOnlyList<StaffLesson> lessons, DateOnly day)
    {
        foreach (StaffLesson lesson in lessons)
        {
            if (lesson.Day == day.DayOfWeek && !string.IsNullOrWhiteSpace(lesson.CycleCode))
            {
                return lesson.CycleCode.Trim();
            }
        }

        return UnlinkedCycleLabel;
    }

    private async Task<HashSet<string>> PersistAndReadCompensationAsync(
        DateOnly day,
        string year,
        bool administrative,
        IReadOnlyList<SessionCandidate> sessions,
        CancellationToken ct)
    {
        HashSet<string> persisted = new(StringComparer.Ordinal);
        if (administrative)
        {
            return persisted;
        }

        if (sessions.Count > 0
            && AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite))
        {
            try
            {
                // Legacy saveBatch: idempotent insert-ignore, one row per detailed session.
                await _compensationService.SeedFromAttendanceAsync(day, day, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Legacy warns and keeps rendering the report when the auto-save fails.
                _reportSeedFailure?.Invoke(ex, day, sessions.Count);
            }
        }

        IReadOnlyList<CompensationSession> rows = await _compensation.QueryAsync(
            new CompensationFilter(
                year, day, day, Section: null, Subject: null, TeacherName: null, Done: null,
                Page: 1, PageSize: int.MaxValue), ct).ConfigureAwait(false);
        foreach (CompensationSession row in rows)
        {
            if (row.AbsenceDate == day)
            {
                persisted.Add(SessionKey(row.TeacherId, row.TeacherName, row.Section, row.PeriodSlot));
            }
        }

        return persisted;
    }

    private async Task<(int Done, int Total)> CountCompensationAsync(
        DateOnly day, string year, CancellationToken ct)
    {
        IReadOnlyList<CompensationSession> rows = await _compensation.QueryAsync(
            new CompensationFilter(
                year, day, day, Section: null, Subject: null, TeacherName: null, Done: null,
                Page: 1, PageSize: int.MaxValue), ct).ConfigureAwait(false);
        List<CompensationSession> forDay = rows.Where(row => row.AbsenceDate == day).ToList();
        return (forDay.Count(row => row.Compensated), forDay.Count);
    }

    private async Task<string> RequireSchoolYearAsync(CancellationToken ct)
    {
        string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(year))
        {
            throw new BusinessRuleException("الموسم الدراسي مطلوب");
        }

        return year.Trim();
    }

    private sealed record SessionCandidate(
        int? TeacherId,
        string TeacherName,
        string Section,
        StaffLesson Lesson,
        string Subject);
}
