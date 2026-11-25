// November 23 architecture review, candidates 04/08 (§3 of the review plan): the ONE
// shared absence-impact (lost-session) calculation used by staff-attendance preview,
// compensation seeding, the daily report, and compensation reconciliation.
//
// Inputs are teacher identity (stable teacher id when present, else the stored legacy
// name), one or more dates, and the timetable slots — the data school year and education
// cycle are carried by the operation (the batch timetable read and the persistence rows),
// not by this pure calculator. All four callers feed it from one scoped batch timetable
// read (IStaffTimetableReader.GetTeachersLessonsBatchAsync).
//
// Shared rules (staff-attendance-repair spec §2):
// - morning and afternoon records of the same teacher on the same date are processed
//   together: neither half-day is dropped; a full-day record covers both half-days.
// - a morning absence never generates afternoon sessions and vice versa.
// - late arrivals never produce lost sessions (records of Type != Absence are ignored).
// - duplicate timetable rows (same teacher + date + section + global slot) collapse when
//   DedupeSessions is on (the explicit legacy option keeps them when off).
// - blank-subject policy, applied consistently: a scheduled, identified lesson (non-empty
//   normalized section + slot) is a lost session even when its subject text is absent;
//   the absence record's subject is used as the fallback, else the subject stays empty.
// - a lesson without a section is not identifiable and is skipped (legacy
//   `if (!sectionName) continue`).
//
// Persistence-key note (R-name): compensation rows are keyed legacy-faithfully on
// (absence_date, teacher_name, section, period_slot, school_year) — name-based, no
// teacher_id in the unique index. Two distinct teachers sharing one name therefore
// collide on that key for the same date/section/slot; the calculation keeps them
// distinct by stable id (both candidates are produced), and the insert-ignore layer
// keeps the first row. That collision is a known, documented edge — no migration or
// deduplication change is made here.
using Pencil2.Application.Timetable;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

internal static class StaffAbsenceTeacherName
{
    internal static string Resolve(Teacher? teacher, string schoolYear, string fallback) =>
        teacher is { DeletedAt: null }
        && string.Equals(teacher.SchoolYear, schoolYear, StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(teacher.FullName)
            ? teacher.FullName.Trim()
            : fallback.Trim();
}

/// <summary>
/// Options of the shared absence-impact calculation. Both default to the corrected
/// behavior; explicit <c>false</c> values preserve the legacy modes for compatibility
/// checks (PF-C1 / PF-D1): <see cref="HonorAbsencePeriod"/> false treats every absence as
/// a full day, <see cref="DedupeSessions"/> false keeps duplicate timetable rows.
/// </summary>
public sealed record AbsenceImpactOptions(bool HonorAbsencePeriod = true, bool DedupeSessions = true);

/// <summary>
/// One teacher's absence records to process, keyed by the resolved
/// <see cref="TeacherIdentity"/> used for the batch timetable lookup.
/// </summary>
public sealed record TeacherAbsenceImpact(
    TeacherIdentity Teacher,
    IReadOnlyList<StaffAttendanceRecord> Absences);

/// <summary>
/// One lost timetable session: teacher identity + date + section + global slot (h1..h8),
/// with the display fields and the absence context needed to persist a compensation row.
/// </summary>
public sealed record LostSessionCandidate(
    TeacherIdentity Teacher,
    DateOnly Date,
    string Section,
    string SlotKey,
    string PeriodTime,
    string Subject,
    DayPeriod Period,
    int SlotOrder,
    string? Reason,
    string? Notes);

/// <summary>Pure lost-session calculation shared by all staff callers; no I/O.</summary>
public static class AbsenceImpactCalculator
{
    /// <summary>
    /// Combines the half-day periods of one teacher's records on one date: a full-day
    /// record covers both half-days, morning+afternoon together are a full day, and a
    /// single half-day stays that half-day. When <paramref name="honorPeriod"/> is false
    /// (explicit legacy mode) every absence is treated as a full day.
    /// </summary>
    public static AbsencePeriod CombinePeriods(IEnumerable<AbsencePeriod> periods, bool honorPeriod)
    {
        ArgumentNullException.ThrowIfNull(periods);
        if (!honorPeriod)
        {
            return AbsencePeriod.FullDay;
        }

        bool morning = false;
        bool afternoon = false;
        bool fullDay = false;
        foreach (AbsencePeriod period in periods)
        {
            fullDay |= period == AbsencePeriod.FullDay;
            morning |= period == AbsencePeriod.Morning;
            afternoon |= period == AbsencePeriod.Afternoon;
        }

        return fullDay || (morning && afternoon)
            ? AbsencePeriod.FullDay
            : morning ? AbsencePeriod.Morning : AbsencePeriod.Afternoon;
    }

    /// <summary>
    /// Computes the lost sessions of every teacher's absence records against the batch
    /// timetable read. Records of type late are ignored (lates never seed). The result is
    /// deterministic: ordered by date, period, slot order, section, slot.
    /// </summary>
    public static IReadOnlyList<LostSessionCandidate> Calculate(
        IReadOnlyList<TeacherAbsenceImpact> teachers,
        IReadOnlyDictionary<TeacherIdentity, IReadOnlyList<StaffLesson>> lessonsByTeacher,
        AbsenceImpactOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(lessonsByTeacher);
        options ??= new AbsenceImpactOptions();

        List<LostSessionCandidate> result = [];
        // Dedupe across all requests: same teacher identity + date + section + global slot
        // is one lost session (the report historically deduped across its teacher groups
        // on exactly this key).
        HashSet<(TeacherIdentity Teacher, DateOnly Date, string Section, string Slot)> seen = new();

        foreach (TeacherAbsenceImpact impact in teachers)
        {
            TeacherIdentity key = TeacherIdentity.Normalize(impact.Teacher.Id, impact.Teacher.Name);
            if (impact.Absences.Count == 0
                || !lessonsByTeacher.TryGetValue(key, out IReadOnlyList<StaffLesson>? lessons)
                || lessons.Count == 0)
            {
                continue;
            }

            foreach (var dateGroup in impact.Absences
                .Where(record => record.Type == AttendanceType.Absence)
                .GroupBy(record => record.AttendanceDate))
            {
                DateOnly date = dateGroup.Key;
                List<StaffAttendanceRecord> records = [.. dateGroup];
                AbsencePeriod period = CombinePeriods(
                    records.Select(record => record.AbsencePeriod), options.HonorAbsencePeriod);

                // Absence-subject fallback: first non-blank subject of the date's records.
                string dateSubject = records
                    .Select(record => (record.Subject ?? string.Empty).Trim())
                    .FirstOrDefault(subject => subject.Length > 0) ?? string.Empty;
                string? reason = JoinDistinct(records.Select(record => record.Reason), "، ");
                string? notes = JoinDistinct(records.Select(record => record.Notes), "\n");

                foreach (StaffLesson lesson in lessons)
                {
                    if (lesson.Day != date.DayOfWeek
                        || !AffectedSectionsResolver.MatchesPeriod(lesson.Period, period))
                    {
                        continue;
                    }

                    string section = SectionNameNormalizer.Normalize(lesson.Section);
                    if (section.Length == 0)
                    {
                        continue; // not identifiable without a section
                    }

                    string slotKey = StaffSessionIdentity.SlotKey(lesson);
                    if (options.DedupeSessions
                        && !seen.Add((key, date, section, slotKey)))
                    {
                        continue;
                    }

                    // Blank-subject policy: the scheduled, identified session is retained;
                    // the absence subject is the fallback when the lesson text is absent.
                    string subject = !string.IsNullOrWhiteSpace(lesson.Subject)
                        ? lesson.Subject.Trim()
                        : dateSubject;

                    result.Add(new LostSessionCandidate(
                        key,
                        date,
                        section,
                        slotKey,
                        TimetableSlots.SlotLabel(lesson.SlotKey, lesson.Period),
                        subject,
                        lesson.Period,
                        lesson.SlotOrder,
                        reason,
                        notes));
                }
            }
        }

        return result
            .OrderBy(candidate => candidate.Date)
            .ThenBy(candidate => candidate.Period)
            .ThenBy(candidate => candidate.SlotOrder)
            .ThenBy(candidate => candidate.Section, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.SlotKey, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Maps a calculated candidate to a scoped compensation row: the data school year and
    /// the education cycle are stamped from the operation's captured scope.
    /// </summary>
    public static CompensationSession ToCompensationSession(
        LostSessionCandidate candidate, string schoolYear, string? cycleCode)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return new CompensationSession
        {
            AbsenceDate = candidate.Date,
            TeacherId = candidate.Teacher.Id,
            TeacherName = candidate.Teacher.Name,
            Section = candidate.Section,
            PeriodSlot = candidate.SlotKey,
            PeriodTime = candidate.PeriodTime,
            Subject = candidate.Subject,
            SchoolYear = schoolYear,
            Reason = candidate.Reason,
            Notes = candidate.Notes,
            CycleCode = cycleCode,
        };
    }

    private static string? JoinDistinct(IEnumerable<string?> values, string separator)
    {
        string? joined = string.Join(separator, values
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal));
        return string.IsNullOrWhiteSpace(joined) ? null : joined;
    }
}
