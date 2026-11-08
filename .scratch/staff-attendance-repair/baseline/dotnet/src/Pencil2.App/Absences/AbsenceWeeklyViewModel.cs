using System.Globalization;
using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;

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
public sealed class AbsenceWeeklyViewModel : PageViewModel, IPageActivation
{
    /// <summary>Day marks used by the sheet (غ = unjustified absence, م = justified).</summary>
    public const string UnjustifiedMark = "غ";
    public const string JustifiedMark = "م";

    public static readonly IReadOnlyList<DayOfWeek> SchoolDays =
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday,
        DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday,
    ];

    public static readonly IReadOnlyList<string> SchoolDayNames =
        ["الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];

    private readonly string _cycleCode;
    private readonly IStudentRepository? _students;
    private readonly AbsenceService? _absences;
    private readonly IAbsenceRepository? _absenceRepo;
    private readonly ISchoolYearProvider? _schoolYears;

    private DateOnly _weekStart = NextMonday(DateOnly.FromDateTime(DateTime.Today));
    private string _level = string.Empty;
    private string _className = string.Empty;
    private IReadOnlyList<WeeklySheetRow> _sheet = [];
    private string? _notice;

    public AbsenceWeeklyViewModel(
        ICommandErrorSink errors,
        [CycleCode] string cycleCode = "",
        IStudentRepository? students = null,
        AbsenceService? absences = null,
        ISchoolYearProvider? schoolYears = null,
        IAbsenceRepository? absenceRepo = null)
        : base(errors)
    {
        _cycleCode = cycleCode;
        _students = students;
        _absences = absences;
        _absenceRepo = absenceRepo;
        _schoolYears = schoolYears;
        RefreshCommand = GuardedCommand(ct => ActivateAsync(ct));
    }

    public ICommand RefreshCommand { get; }

    public DateOnly WeekStart
    {
        get => _weekStart;
        set => SetProperty(ref _weekStart, value);
    }

    public string Level
    {
        get => _level;
        set => SetProperty(ref _level, value);
    }

    public string ClassName
    {
        get => _className;
        set => SetProperty(ref _className, value);
    }

    public IReadOnlyList<WeeklySheetRow> Sheet
    {
        get => _sheet;
        private set
        {
            if (SetProperty(ref _sheet, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>No rows to show and no warning already explaining why (for example a missing school year).</summary>
    public bool IsEmpty => Sheet.Count == 0 && string.IsNullOrEmpty(Notice);

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>
    /// H2: builds the sheet from the live roster and the week's absence rows on
    /// navigation (the page used to open empty). The async services are awaited
    /// directly and the sheet is generated on the UI thread.
    /// </summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_students is null || (_absences is null && _absenceRepo is null))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        string? year = _schoolYears is null
            ? null
            : await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(year))
        {
            Notice = "السنة الدراسية غير محددة";
            return;
        }

        (List<(string StudentCode, string FullName)> roster,
            Dictionary<(string StudentCode, DateOnly Date), string> marks) =
            await LoadAsync(year, ct).ConfigureAwait(true);
        Generate(roster, marks);
    }

    private async Task<(List<(string StudentCode, string FullName)> Roster,
        Dictionary<(string StudentCode, DateOnly Date), string> Marks)> LoadAsync(
        string year, CancellationToken ct)
    {
        IReadOnlyList<Student> students =
            await _students!.ListByYearAsync(year, _cycleCode, ct).ConfigureAwait(true);

        List<(string StudentCode, string FullName)> roster = students
            .Where(s => string.IsNullOrWhiteSpace(Level)
                || string.Equals(s.Level, Level.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(s => string.IsNullOrWhiteSpace(ClassName)
                || string.Equals(s.Section, ClassName.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.FullName, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: true))
            .Select(s => (s.Code, s.FullName))
            .ToList();

        Dictionary<(string StudentCode, DateOnly Date), string> marks = [];
        DateOnly weekEnd = WeekStart.AddDays(SchoolDays.Count - 1);

        // Phase C4: consume day-level absences from AbsenceDay via IAbsenceRepository or AbsenceService
        IReadOnlyList<AbsenceDay> dayRows = [];
        string? section = string.IsNullOrWhiteSpace(ClassName) ? null : ClassName.Trim();
        if (_absenceRepo is not null)
        {
            dayRows = await _absenceRepo.ListDaysInRangeAsync(year, _cycleCode, section, WeekStart, weekEnd, ct).ConfigureAwait(true);
        }
        else if (_absences is not null)
        {
            dayRows = await _absences.ListDaysAsync(year, section, null, ct).ConfigureAwait(true);
        }

        HashSet<(string StudentCode, DateOnly Date)> keysFromDayRows = [];
        if (dayRows.Count > 0)
        {
            foreach (AbsenceDay row in dayRows)
            {
                DateOnly date = row.AbsenceDate;
                if (date < WeekStart || date > weekEnd)
                {
                    continue;
                }

                (string StudentCode, DateOnly Date) key = (row.StudentCode, date);
                keysFromDayRows.Add(key);
                string mark = row.AbsenceType == AbsenceType.Justified ? JustifiedMark : UnjustifiedMark;
                // An unjustified row wins when the same day also has a justified one.
                if (!marks.TryGetValue(key, out string? existing) || existing == JustifiedMark)
                {
                    marks[key] = mark;
                }
            }
        }

        if (_absences is not null)
        {
            // Fallback for legacy dated rows in absences table that have no corresponding day row
            IReadOnlyList<AbsenceDto> absences =
                await _absences.ListByYearAsync(year, ct).ConfigureAwait(true);

            foreach (AbsenceDto row in absences)
            {
                if (row.AbsenceDate is not { } date || date < WeekStart || date > weekEnd)
                {
                    continue;
                }

                (string StudentCode, DateOnly Date) key = (row.StudentCode, date);
                if (keysFromDayRows.Contains(key))
                {
                    continue;
                }

                string mark = row.AbsenceType == AbsenceType.Justified ? JustifiedMark : UnjustifiedMark;
                // An unjustified row wins when the same day also has a justified one.
                if (!marks.TryGetValue(key, out string? existing) || existing == JustifiedMark)
                {
                    marks[key] = mark;
                }
            }
        }

        return (roster, marks);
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
            // The StateView empty state carries the "no students" message; keep Notice for page warnings.
            Notice = null;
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
}
