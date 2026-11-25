using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Absences;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;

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
    private IReadOnlyList<(string Section, string? Level)> _sectionCatalog = [];

    private DateOnly _weekStart = NextMonday(DateOnly.FromDateTime(DateTime.Today));
    private string _level = AbsenceSectionOptions.AllLevels;
    private string _className = string.Empty;
    private string _schoolYear = string.Empty;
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
        RefreshCommand = GuardedCommand(LoadSheetAsync, () => CanLoadSheet,
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }

    public IAsyncRelayCommand RefreshCommand { get; }

    public ObservableCollection<string> Levels { get; } = [];
    public ObservableCollection<string> Sections { get; } = [];

    public DateOnly WeekStart
    {
        get => _weekStart;
        set
        {
            if (SetProperty(ref _weekStart, value))
            {
                ReloadForScope();
            }
        }
    }

    public string Level
    {
        get => _level;
        set
        {
            if (SetProperty(ref _level, value ?? AbsenceSectionOptions.AllLevels))
            {
                ClassName = string.Empty;
                PopulateSections();
            }
        }
    }

    public string ClassName
    {
        get => _className;
        set
        {
            if (SetProperty(ref _className, value?.Trim() ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSelectedSection));
                RefreshCommand.NotifyCanExecuteChanged();
                ReloadForScope();
            }
        }
    }

    public bool HasSelectedSection => ClassName.Length > 0;

    private bool CanLoadSheet => HasSelectedSection && SchoolYear.Length > 0
        && _students is not null && (_absences is not null || _absenceRepo is not null);

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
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

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_students is null || (_absences is null && _absenceRepo is null))
        {
            return;
        }

        ClassName = string.Empty;
        _sectionCatalog = [];
        Levels.Clear();
        Sections.Clear();
        using IDisposable busy = BeginBusy();
        string? year = _schoolYears is null
            ? null
            : await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        SchoolYear = year ?? string.Empty;
        RefreshCommand.NotifyCanExecuteChanged();
        if (string.IsNullOrWhiteSpace(year))
        {
            Notice = "السنة الدراسية غير محددة";
            return;
        }

        IReadOnlyList<(string Section, string? Level)> catalog =
            await _students.ListSectionLevelsAsync(year, _cycleCode, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        _sectionCatalog = catalog;
        foreach (string level in AbsenceSectionOptions.Levels(catalog))
        {
            Levels.Add(level);
        }
        SetProperty(ref _level, AbsenceSectionOptions.AllLevels, nameof(Level));
        PopulateSections();
        Notice = null;
    }

    private void PopulateSections()
    {
        Sections.Clear();
        foreach (string section in AbsenceSectionOptions.Sections(_sectionCatalog, Level))
        {
            Sections.Add(section);
        }
    }

    private void ReloadForScope()
    {
        RefreshCommand.Cancel();
        Sheet = [];
        if (CanLoadSheet)
        {
            RefreshCommand.Execute(null);
        }
    }

    private async Task LoadSheetAsync(CancellationToken ct)
    {
        if (!CanLoadSheet)
        {
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        (List<(string StudentCode, string FullName)> roster,
            Dictionary<(string StudentCode, DateOnly Date), string> marks) =
            await LoadAsync(SchoolYear, ClassName, WeekStart, linked.Token).ConfigureAwait(true);
        linked.Token.ThrowIfCancellationRequested();
        Generate(roster, marks);
    }

    private async Task<(List<(string StudentCode, string FullName)> Roster,
        Dictionary<(string StudentCode, DateOnly Date), string> Marks)> LoadAsync(
        string year, string section, DateOnly weekStart, CancellationToken ct)
    {
        var students = await _students!.SearchAsync(year, _cycleCode, string.Empty, section, string.Empty, ct)
            .ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        List<(string StudentCode, string FullName)> roster = students
            .OrderBy(s => s.FullName, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: true))
            .Select(s => (s.Code, s.FullName))
            .ToList();

        Dictionary<(string StudentCode, DateOnly Date), string> marks = [];
        if (roster.Count == 0)
        {
            return (roster, marks);
        }
        DateOnly weekEnd = weekStart.AddDays(SchoolDays.Count - 1);

        // Phase C4: consume day-level absences from AbsenceDay via IAbsenceRepository or AbsenceService
        IReadOnlyList<AbsenceDay> dayRows = [];
        if (_absenceRepo is not null)
        {
            dayRows = await _absenceRepo.ListDaysInRangeAsync(year, _cycleCode, section, weekStart, weekEnd, ct).ConfigureAwait(true);
        }
        else if (_absences is not null)
        {
            dayRows = await _absences.ListDaysAsync(year, section, null, ct).ConfigureAwait(true);
        }

        ct.ThrowIfCancellationRequested();
        HashSet<(string StudentCode, DateOnly Date)> keysFromDayRows = [];
        if (dayRows.Count > 0)
        {
            foreach (AbsenceDay row in dayRows)
            {
                DateOnly date = row.AbsenceDate;
                if (date < weekStart || date > weekEnd)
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
            var rosterCodes = students.Select(student => student.Code).ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<AbsenceDto> absences =
                await _absences.ListByYearAsync(year, ct).ConfigureAwait(true);

            foreach (AbsenceDto row in absences)
            {
                if (row.AbsenceDate is not { } date || date < weekStart || date > weekEnd
                    || !rosterCodes.Contains(row.StudentCode))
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
