using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Pencil2.App.Absences;

/// <summary>One timetable slot merged into the weekly sheet (day + explicit period time).</summary>
public sealed record WeeklySlot(string Day, string PeriodLabel, string StartTime, string Subject, string? Room);

/// <summary>One student row of the weekly absence sheet.</summary>
public sealed record WeeklySheetRow(string StudentCode, string FullName, IReadOnlyList<string> DayMarks);

/// <summary>
/// Weekly absence sheet model (absence-weekly): Monday–Saturday sheet per class,
/// merged with imported timetable slots, printable on portrait A4.
/// Week start defaults to next Monday. Period times are explicit strings
/// (the Electron H1/H2→time mapping bug from absence-weekly-audit.md is not ported).
/// </summary>
public sealed class AbsenceWeeklyViewModel : INotifyPropertyChanged
{
    public static readonly IReadOnlyList<DayOfWeek> SchoolDays =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
        DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday,
    ];

    public static readonly IReadOnlyList<string> SchoolDayNames =
        ["الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];

    private DateOnly _weekStart = NextMonday(DateOnly.FromDateTime(DateTime.Today));
    private string _level = string.Empty;
    private string _className = string.Empty;
    private IReadOnlyList<WeeklySheetRow> _sheet = [];
    private string? _notice;

    public event PropertyChangedEventHandler? PropertyChanged;

    public DateOnly WeekStart
    {
        get => _weekStart;
        set { _weekStart = value; OnPropertyChanged(); }
    }

    public string Level
    {
        get => _level;
        set { _level = value; OnPropertyChanged(); }
    }

    public string ClassName
    {
        get => _className;
        set { _className = value; OnPropertyChanged(); }
    }

    public IReadOnlyList<WeeklySheetRow> Sheet
    {
        get => _sheet;
        private set { _sheet = value; OnPropertyChanged(); }
    }

    public string? Notice
    {
        get => _notice;
        private set { _notice = value; OnPropertyChanged(); }
    }

    /// <summary>
    /// Generates an empty-mark sheet for the class roster. Absence marks are
    /// filled from <paramref name="marksByStudentDay"/> keyed by (studentCode, date).
    /// </summary>
    public void Generate(
        IReadOnlyList<(string StudentCode, string FullName)> roster,
        IReadOnlyDictionary<(string StudentCode, DateOnly Date), string>? marksByStudentDay = null)
    {
        if (roster.Count == 0)
        {
            Sheet = [];
            Notice = "لا يوجد تلاميذ في هذا القسم";
            return;
        }

        var dates = SchoolDays.Select((_, i) => WeekStart.AddDays(i)).ToList();
        Sheet = roster
            .Select(s => new WeeklySheetRow(
                s.StudentCode,
                s.FullName,
                dates.Select(d => marksByStudentDay != null &&
                    marksByStudentDay.TryGetValue((s.StudentCode, d), out string? mark) ? mark : string.Empty)
                .ToList()))
            .ToList();
        Notice = null;
    }

    public static DateOnly NextMonday(DateOnly from)
    {
        int delta = ((int)DayOfWeek.Monday - (int)from.DayOfWeek + 7) % 7;
        return from.AddDays(delta == 0 ? 7 : delta);
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
