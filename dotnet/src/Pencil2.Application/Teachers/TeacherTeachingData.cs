// Teacher teaching data for the window and the two individual documents.
// Pure records + workload arithmetic stay here; EF and WPF consume this contract.
// The saved timetable is authoritative for weekly teaching periods; manual weekly
// support/activity hours are a separate source and are never turned into slots.
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

/// <summary>One class/section with its real roster enrolment count.</summary>
public sealed record TeacherRosterSection(
    string SectionCode, string? LevelCode, string? LevelLabel, int PupilCount);

/// <summary>Institution sections used for pupil counts and the educational-structure table.</summary>
public interface ITeacherRosterQuery
{
    Task<IReadOnlyList<TeacherRosterSection>> ListSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}

/// <summary>One weekly lesson copy (groups are expanded; the workload dedupes slots).</summary>
public sealed record TeacherLessonRow(
    DayOfWeek DayOfWeek, string Day, DayPeriod Period, string SlotKey, int SlotOrder,
    string Section, string Subject, string? Room, string? ActivityId, string CycleCode);

/// <summary>Assigned classes summary row for the personal form.</summary>
public sealed record TeacherSectionSummary(
    string Section, string? LevelLabel, string Subject, double? WeeklyHours, int? PupilCount);

/// <summary>Institution educational structure for the document year and cycle.</summary>
public sealed record TeacherInstitutionStructureRow(
    string CycleCode, string LevelCode, string LevelLabel, int SectionCount, string Sections);

/// <summary>Weekly planned workload. Null manual values mean "not recorded", not zero.</summary>
public sealed record TeacherWorkloadSummary(
    int? ReferenceHours,
    int TeachingHours,
    double? SupportHours,
    double? ActivityHours,
    double PlannedTotal,
    double? Remaining,
    double? Excess,
    bool HasUnrecordedManual);
/// <summary>Everything the window/document needs for one teacher, year and cycle.</summary>
public sealed record TeacherTeachingData(
    Teacher Teacher,
    TeacherProfileDetailsSnapshot? Profile,
    bool HasTimetable,
    IReadOnlyList<TeacherLessonRow> Lessons,
    IReadOnlyList<TeacherSectionSummary> TimetableSections,
    IReadOnlyList<TeacherInstitutionStructureRow> Structure,
    TeacherWorkloadSummary Workload,
    string? Warning)
{
    public bool HasLessons => Lessons.Count > 0;
}

/// <summary>Load outcome; a null data value carries the actionable Arabic error.</summary>
public sealed record TeacherTeachingLoadResult(TeacherTeachingData? Data, string? Error);

/// <summary>
/// Pure weekly-workload arithmetic. Teaching hours are distinct saved timetable
/// periods (joint groups and duplicate copies count once). Manual support/activity
/// totals are added as entered; they never create timetable slots.
/// </summary>
public static class TeacherWorkloadCalculator
{
    public static TeacherWorkloadSummary Calculate(
        int? referenceHours,
        IEnumerable<TeacherLessonRow> lessons,
        double? supportHours,
        double? activityHours)
    {
        ArgumentNullException.ThrowIfNull(lessons);
        int teaching = lessons
            .Select(l => (l.CycleCode, l.DayOfWeek, l.Period, l.SlotOrder))
            .Distinct()
            .Count();
        double manual = (supportHours ?? 0) + (activityHours ?? 0);
        double total = teaching + manual;
        bool incomplete = supportHours is null || activityHours is null;
        double? remaining = referenceHours is null ? null : Math.Max(0, referenceHours.Value - total);
        double? excess = referenceHours is null ? null : Math.Max(0, total - referenceHours.Value);
        return new(referenceHours, teaching, supportHours, activityHours, total, remaining, excess, incomplete);
    }
}
/// <summary>
/// Derives teaching sections and workload from the saved timetable for one teacher,
/// school year and cycle, with enrolment counts and annual profile data.
/// </summary>
public sealed class TeacherTeachingDataService
{
    private readonly ITeacherRepository _teachers;
    private readonly IStaffTimetableReader _timetable;
    private readonly ITeacherRosterQuery _roster;
    private readonly ITeacherProfileDetailsRepository _profiles;

    public TeacherTeachingDataService(
        ITeacherRepository teachers,
        IStaffTimetableReader timetable,
        ITeacherRosterQuery roster,
        ITeacherProfileDetailsRepository profiles)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(timetable);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(profiles);
        _teachers = teachers;
        _timetable = timetable;
        _roster = roster;
        _profiles = profiles;
    }

    public async Task<TeacherTeachingLoadResult> LoadAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string year = schoolYear?.Trim() ?? string.Empty;
        string cycle = cycleCode?.Trim() ?? string.Empty;
        if (teacherId <= 0 || year.Length == 0 || cycle.Length == 0)
        {
            return new(null, "معرف الأستاذ والسنة الدراسية والسلك مطلوبة");
        }

        Teacher? teacher = _teachers.Find(teacherId, ct);
        if (teacher is null || teacher.DeletedAt is not null)
        {
            return new(null, "الأستاذ غير موجود");
        }
        if (!string.Equals(teacher.SchoolYear, year, StringComparison.Ordinal))
        {
            return new(null, "بيانات الأستاذ لا تنتمي إلى سنة الوثيقة المحددة");
        }
        bool hasTimetable = await _timetable.HasTimetableDataAsync(year, cycle, ct).ConfigureAwait(false);
        IReadOnlyList<StaffLesson> rawLessons = hasTimetable
            ? await _timetable.GetTeacherLessonsAsync(teacher.Id, teacher.FullName, year, cycle, ct).ConfigureAwait(false)
            : [];
        IReadOnlyList<TeacherRosterSection> roster =
            await _roster.ListSectionsAsync(year, cycle, ct).ConfigureAwait(false);
        TeacherProfileDetailsSnapshot? profile =
            await _profiles.GetAsync(teacher.Id, year, ct).ConfigureAwait(false);

        List<TeacherLessonRow> lessons = rawLessons.Select(lesson => Map(lesson, cycle)).ToList();
        List<TeacherSectionSummary> timetableSections = BuildTimetableSections(lessons, roster);
        List<TeacherInstitutionStructureRow> structure = BuildStructure(roster, cycle);
        int? reference = profile?.Data.ReferenceWeeklyHours ?? TeacherWorkloadReference.ForCycle(cycle);
        TeacherWorkloadSummary workload = TeacherWorkloadCalculator.Calculate(
            reference, lessons, profile?.Data.WeeklySupportHours, profile?.Data.WeeklyActivityHours);
        string? warning = BuildWarning(hasTimetable, lessons.Count, reference);
        return new(new(teacher, profile, hasTimetable, lessons, timetableSections, structure, workload, warning), null);
    }
    private static TeacherLessonRow Map(StaffLesson lesson, string cycle)
    {
        string day = TimetableDays.FromDayOfWeek(lesson.Day);
        return new TeacherLessonRow(
            lesson.Day, day, lesson.Period, lesson.SlotKey, lesson.SlotOrder,
            lesson.Section?.Trim() ?? string.Empty, lesson.Subject?.Trim() ?? string.Empty,
            string.IsNullOrWhiteSpace(lesson.Room) ? null : lesson.Room.Trim(),
            string.IsNullOrWhiteSpace(lesson.ActivityId) ? null : lesson.ActivityId.Trim(),
            string.IsNullOrWhiteSpace(lesson.CycleCode) ? cycle : lesson.CycleCode);
    }

    private static List<TeacherSectionSummary> BuildTimetableSections(
        IReadOnlyList<TeacherLessonRow> lessons, IReadOnlyList<TeacherRosterSection> roster)
    {
        List<TeacherSectionSummary> rows = [];
        foreach (var group in lessons.GroupBy(l => (
            Section: NormalizeSection(l.Section), l.Subject)))
        {
            string section = group.Key.Section;
            if (section.Length == 0)
            {
                section = "غير محدد";
            }
            double hours = group.Select(l => (l.DayOfWeek, l.Period, l.SlotOrder)).Distinct().Count();
            rows.Add(new TeacherSectionSummary(
                section, LevelOf(section, roster), group.Key.Subject, hours,
                PupilsOf(section, roster)));
        }
        return rows
            .OrderBy(r => r.Section, StringComparer.Ordinal)
            .ThenBy(r => r.Subject, StringComparer.Ordinal)
            .ToList();
    }
    private static List<TeacherInstitutionStructureRow> BuildStructure(
        IReadOnlyList<TeacherRosterSection> roster, string cycle)
    {
        return roster
            .GroupBy(r => (Code: r.LevelCode ?? string.Empty, Label: r.LevelLabel ?? string.Empty))
            .Select(g => new TeacherInstitutionStructureRow(
                cycle,
                g.Key.Code,
                g.Key.Label.Length > 0 ? g.Key.Label : (g.Key.Code.Length > 0 ? g.Key.Code : "غير محدد"),
                g.Select(r => r.SectionCode).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                string.Join("، ", g.Select(r => r.SectionCode).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(s => s, StringComparer.Ordinal))))
            .OrderBy(r => r.LevelLabel, StringComparer.Ordinal)
            .ToList();
    }

    private static string? BuildWarning(
        bool hasTimetable, int lessonCount, int? reference)
    {
        List<string> warnings = [];
        if (!hasTimetable)
        {
            warnings.Add("لا يوجد جدول حصص محفوظ لهذه السنة والسلك. افتح استعمال الزمن واحفظه قبل إصدار الورقة الشخصية.");
        }
        else if (lessonCount == 0)
        {
            warnings.Add("يوجد جدول محفوظ لكن لم تُطابق أي حصة لهوية هذا الأستاذ. تحقق من ربط هوية الأستاذ بالجدول أو من مطابقة الاسم؛ لا يتم التخمين.");
        }
        if (reference is null)
        {
            warnings.Add("لم يُحدد النصاب المرجعي. اختر 24 ساعة للإعدادي أو 21 ساعة للتأهيلي.");
        }
        return warnings.Count == 0 ? null : string.Join(" ", warnings);
    }
    private static string NormalizeSection(string? section) =>
        SectionNameNormalizer.Normalize(section);

    private static string? LevelOf(string section, IReadOnlyList<TeacherRosterSection> roster) =>
        roster.FirstOrDefault(r => string.Equals(r.SectionCode, section, StringComparison.OrdinalIgnoreCase))
            ?.LevelLabel;

    private static int? PupilsOf(string section, IReadOnlyList<TeacherRosterSection> roster) =>
        roster.FirstOrDefault(r => string.Equals(r.SectionCode, section, StringComparison.OrdinalIgnoreCase))
            ?.PupilCount;
}
