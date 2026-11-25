// Profile projection records and the saved-timetable grid builder. Kept separate from
// profile state so timetable formatting and workload display stay pure and testable.
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Teachers.Documents;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Teachers;

public sealed record TeacherSectionRow(
    string Level, string Section, string Subject, string WeeklyHours, string Pupils);

public sealed record TeacherTimetableDayRow(
    string Day, string Morning1, string Morning2, string Morning3, string Morning4,
    string Afternoon1, string Afternoon2, string Afternoon3, string Afternoon4);

public sealed record TeacherStructureRow(string Cycle, string Level, string SectionCount, string Sections);

public sealed record TeacherWorkloadReferenceOption(int Hours, string Label);

public sealed record TeacherCardScopeOption(TeacherCardScope Scope, string Label);

public sealed record TeacherChoiceOption(string Value, string Label);

public sealed partial class TeacherQualificationRow : ObservableObject
{
    [ObservableProperty] private string _kind = TeacherQualification.AcademicKind;
    [ObservableProperty] private string? _title;
    [ObservableProperty] private string? _specialty;
    [ObservableProperty] private string? _awardingInstitution;
    [ObservableProperty] private string? _year;

    public TeacherQualificationRow(string kind, string? title, string? specialty,
        string? awardingInstitution, string? year)
    {
        _kind = string.Equals(kind, TeacherQualification.ProfessionalKind, StringComparison.Ordinal)
            ? TeacherQualification.ProfessionalKind : TeacherQualification.AcademicKind;
        _title = title;
        _specialty = specialty;
        _awardingInstitution = awardingInstitution;
        _year = year;
    }

    public IReadOnlyList<TeacherChoiceOption> KindOptions { get; } =
        [new("academic", "مدرسية أو جامعية"), new("professional", "مهنية")];

    public TeacherQualificationEntry ToEntry() =>
        new(Kind, Title, Specialty, AwardingInstitution, Year);
}

public sealed partial class TeacherPostingRow : ObservableObject
{
    [ObservableProperty] private string? _task;
    [ObservableProperty] private string? _institution;
    [ObservableProperty] private string? _locality;
    [ObservableProperty] private string? _directorate;
    [ObservableProperty] private string? _fromDate;
    [ObservableProperty] private string? _toDate;

    public TeacherPostingRow(string? task, string? institution, string? locality,
        string? directorate, string? fromDate, string? toDate)
    {
        _task = task;
        _institution = institution;
        _locality = locality;
        _directorate = directorate;
        _fromDate = fromDate;
        _toDate = toDate;
    }

    public TeacherServiceEntry ToEntry() =>
        new(Task, Institution, Locality, Directorate, FromDate, ToDate);
}
public sealed partial class TeacherWorkspaceViewModel
{
    public IReadOnlyList<TeacherChoiceOption> SpouseEmploymentOptions { get; } =
        [new(string.Empty, "غير مسجل"), new("yes", "نعم"), new("no", "لا")];

    private static List<TeacherTimetableDayRow> BuildTimetableRows(IReadOnlyList<TeacherLessonRow> lessons)
    {
        List<(string Name, DayOfWeek Day)> days =
        [
            (TimetableDays.Monday, DayOfWeek.Monday),
            (TimetableDays.Tuesday, DayOfWeek.Tuesday),
            (TimetableDays.Wednesday, DayOfWeek.Wednesday),
            (TimetableDays.Thursday, DayOfWeek.Thursday),
            (TimetableDays.Friday, DayOfWeek.Friday),
            (TimetableDays.Saturday, DayOfWeek.Saturday),
        ];
        if (lessons.Any(l => l.DayOfWeek == DayOfWeek.Sunday))
        {
            days.Add((TimetableDays.Sunday, DayOfWeek.Sunday));
        }
        return days.Select(day => new TeacherTimetableDayRow(
            day.Name,
            Cell(lessons, day.Day, DayPeriod.Morning, 1),
            Cell(lessons, day.Day, DayPeriod.Morning, 2),
            Cell(lessons, day.Day, DayPeriod.Morning, 3),
            Cell(lessons, day.Day, DayPeriod.Morning, 4),
            Cell(lessons, day.Day, DayPeriod.Afternoon, 1),
            Cell(lessons, day.Day, DayPeriod.Afternoon, 2),
            Cell(lessons, day.Day, DayPeriod.Afternoon, 3),
            Cell(lessons, day.Day, DayPeriod.Afternoon, 4))).ToList();
    }
    private static string Cell(
        IReadOnlyList<TeacherLessonRow> lessons, DayOfWeek day, DayPeriod period, int order)
    {
        var groups = lessons
            .Where(l => l.DayOfWeek == day && l.Period == period && l.SlotOrder == order)
            .GroupBy(l => l.ActivityId ?? string.Concat(l.Subject, "|", l.Section))
            .Select(g => g.ToList())
            .ToList();
        if (groups.Count == 0)
        {
            return "—";
        }
        return string.Join("\n", groups.Select(group =>
        {
            string subject = string.Join(" / ", group.Select(x => x.Subject)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal));
            string sections = string.Join(" + ", group.Select(x => x.Section)
                .Where(x => x.Length > 0).Distinct(StringComparer.Ordinal));
            string rooms = string.Join("، ", group.Select(x => x.Room)
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal));
            string text = subject;
            if (sections.Length > 0)
            {
                text += "\n" + sections;
            }
            if (rooms.Length > 0)
            {
                text += " | " + rooms;
            }
            return text.Length == 0 ? "—" : text;
        }));
    }
    private static string Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string? Format(double? value) =>
        value?.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Text(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? "—";

    private static string Text(double? value) =>
        value?.ToString("0.##", CultureInfo.InvariantCulture) ?? "—";

    private static string GenderLabel(string? gender) =>
        TeacherListPredicates.ClassifyGender(gender) switch
        {
            TeacherGenderKind.Male => "ذكر",
            TeacherGenderKind.Female => "أنثى",
            _ => "—",
        };

    private static string BuildInitials(string fullName)
    {
        string[] parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "؟";
        }
        string first = parts[0];
        string last = parts.Length > 1 ? parts[^1] : string.Empty;
        return string.Concat(first.Length > 0 ? first[..1] : string.Empty,
            last.Length > 0 ? last[..1] : string.Empty);
    }
}
