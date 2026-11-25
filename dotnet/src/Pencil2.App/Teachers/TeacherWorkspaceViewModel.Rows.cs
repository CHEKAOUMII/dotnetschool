// Profile projection records and the saved-timetable grid builder. Kept separate from
// profile state so timetable formatting and workload display stay pure and testable.
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.App.Teachers.Documents;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Pencil2.Application.Staff;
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

public static class TeacherAssignmentConsistency
{
    public static string? Problem(
        IEnumerable<TeacherAssignmentRow> assignments,
        IEnumerable<TeacherSectionSummary> timetableSections,
        string cycleCode)
    {
        List<TeacherAssignmentRow> active = assignments
            .Where(row =>
                row.IsActive
                && string.Equals(row.Cycle, cycleCode, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (active.Count == 0)
        {
            return null;
        }

        List<TeacherSectionSummary> timetable = timetableSections.ToList();
        List<TeacherAssignmentRow> unconfirmed = active
            .Where(row => row.IsReviewRequired)
            .ToList();
        List<TeacherAssignmentRow> missingFromTimetable = active
            .Where(row => !timetable.Any(section => Matches(row, section)))
            .ToList();
        List<TeacherSectionSummary> missingFromAssignments = timetable
            .Where(section => !active.Any(row => Matches(row, section)))
            .ToList();
        if (unconfirmed.Count == 0
            && missingFromTimetable.Count == 0
            && missingFromAssignments.Count == 0)
        {
            return null;
        }

        List<string> details = [];
        if (unconfirmed.Count > 0)
        {
            details.Add($"{unconfirmed.Count} إسناد غير مؤكد");
        }

        if (missingFromTimetable.Count > 0)
        {
            details.Add("إسنادات لا تظهر في الجدول: "
                + string.Join("، ", missingFromTimetable.Select(AssignmentLabel).Distinct()));
        }

        if (missingFromAssignments.Count > 0)
        {
            details.Add("حصص بلا إسناد مطابق: "
                + string.Join("، ", missingFromAssignments.Select(TimetableLabel).Distinct()));
        }

        return "لا يمكن إصدار الورقة الشخصية قبل تسوية فرق الإسناد والجدول المحفوظ: "
            + string.Join("؛ ", details);
    }

    private static bool Matches(
        TeacherAssignmentRow assignment,
        TeacherSectionSummary timetable)
    {
        string assignedSection = SectionNameNormalizer.Normalize(
            assignment.Source.Assignment.Section ?? string.Empty);
        string timetableSection = SectionNameNormalizer.Normalize(timetable.Section);
        if (!string.Equals(assignedSection, timetableSection, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? subjectLabel = assignment.Source.Assignment.SubjectLabel?.Trim();
        string? subjectCode = assignment.Source.Assignment.SubjectCode?.Trim();
        return string.IsNullOrWhiteSpace(subjectLabel) && string.IsNullOrWhiteSpace(subjectCode)
            || string.Equals(subjectLabel, timetable.Subject, StringComparison.OrdinalIgnoreCase)
            || string.Equals(subjectCode, timetable.Subject, StringComparison.OrdinalIgnoreCase);
    }

    private static string AssignmentLabel(TeacherAssignmentRow row)
    {
        string subject = row.Source.Assignment.SubjectLabel
            ?? row.Source.Assignment.SubjectCode
            ?? "مادة غير محددة";
        return $"{row.Source.Assignment.Section ?? "قسم غير محدد"} / {subject}";
    }

    private static string TimetableLabel(TeacherSectionSummary row) =>
        $"{row.Section} / {row.Subject}";
}

internal static class TeacherDateFormats
{
    internal const string DisplayFormat = "dd/MM/yyyy";
    internal const string StorageFormat = "yyyy-MM-dd";

    internal static bool TryParsePickerDate(string? value, out DateTime date)
    {
        if (!string.IsNullOrWhiteSpace(value)
            && DateTime.TryParseExact(value.Trim(), new[] { DisplayFormat, StorageFormat },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        date = default;
        return false;
    }

    internal static string FormatForStorage(DateTime date) =>
        date.ToString(StorageFormat, CultureInfo.InvariantCulture);
}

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
    private bool _isToDateOpenEnded;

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
        _isToDateOpenEnded = string.Equals(toDate, "إلى الآن", StringComparison.OrdinalIgnoreCase);
    }

    public DateTime? FromDateSelectedDate
    {
        get => TeacherDateFormats.TryParsePickerDate(FromDate, out DateTime date) ? date : null;
        set
        {
            FromDate = value.HasValue
                ? TeacherDateFormats.FormatForStorage(value.Value)
                : null;
        }
    }

    public DateTime? ToDateSelectedDate
    {
        get => TeacherDateFormats.TryParsePickerDate(ToDate, out DateTime date) ? date : null;
        set
        {
            if (value.HasValue)
            {
                ToDate = TeacherDateFormats.FormatForStorage(value.Value);
            }
            else if (!IsToDateOpenEnded)
            {
                ToDate = null;
            }
        }
    }

    public bool IsToDateOpenEnded
    {
        get => _isToDateOpenEnded;
        set
        {
            if (SetProperty(ref _isToDateOpenEnded, value))
            {
                ToDate = value ? "إلى الآن" : null;
                OnPropertyChanged(nameof(ToDateSelectedDate));
            }
        }
    }

    partial void OnFromDateChanged(string? value) =>
        OnPropertyChanged(nameof(FromDateSelectedDate));

    partial void OnToDateChanged(string? value)
    {
        bool openEnded = string.Equals(value, "إلى الآن", StringComparison.OrdinalIgnoreCase);
        if (SetProperty(ref _isToDateOpenEnded, openEnded))
        {
            OnPropertyChanged(nameof(IsToDateOpenEnded));
        }
        OnPropertyChanged(nameof(ToDateSelectedDate));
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
