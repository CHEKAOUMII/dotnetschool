// M6 staff section: tracking-teachers-performance view-model (rebuild plan §6.6,
// old plan §5.7). Wires the golden-tested TeacherPerformanceService to the page:
// subject → semester → teacher cascade, KPI cards, teacher ranking table, the four
// Q8 charts (distribution doughnut, section bars, semester grouped bars, radar),
// compensation/support block, inspections & activities, CSV export and print.
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.UI.Controls;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Staff;

/// <summary>Activity row with the Arabic kind label and formatted date.</summary>
public sealed record PerformanceActivityRow(
    PerformanceActivityItem Source,
    string DateText,
    string KindLabel,
    string TitleText,
    string DetailsText);

public sealed class PerformanceViewModel : PageViewModel, IPageActivation, IDisposable
{
    public const int DebounceMs = 200;

    private readonly ITeacherPerformanceService _service;
    private readonly ICsvExportSink _exportSink;
    private readonly IPerformancePrintService _printer;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts _prompts;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly TimeProvider _clock;
    private readonly Debouncer _debouncer;

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _exportCommand;
    private readonly IAsyncRelayCommand _printCommand;

    private bool _isActivated;
    private bool _reselecting;
    private bool _showSeal;
    private string _schoolYear = string.Empty;
    private string? _loadedSchoolYear;
    private string? _errorMessage;
    private PerformanceAnalysis? _analysis;
    private PerformanceTeacherOption? _selectedTeacher;
    private TeacherPerformanceRow? _selectedRow;

    private IReadOnlyList<string> _subjectOptions = [];
    private IReadOnlyList<string> _semesterOptions = [];
    private IReadOnlyList<PerformanceTeacherOption> _teacherOptions = [];
    private string _selectedSubject = string.Empty;
    private string _selectedSemester = string.Empty;

    private IReadOnlyList<ChartPoint> _sectionPoints = [];
    private IReadOnlyList<ChartPoint> _distributionPoints = [];
    private IReadOnlyList<string> _semesterLabels = [];
    private IReadOnlyList<ChartSeries> _semesterSeries = [];
    private IReadOnlyList<double> _radarValues = [];
    private IReadOnlyList<string> _radarLabels = [];
    private IReadOnlyList<ChartPoint> _supportPoints = [];

    public PerformanceViewModel(
        ITeacherPerformanceService service,
        ICsvExportSink exportSink,
        IPerformancePrintService printer,
        ICommandErrorSink errors,
        ILocalizer localizer,
        IUserPrompts prompts,
        IActorProvider actor,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        ISchoolIdentityStore? identityStore = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(exportSink);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(actor);

        _service = service;
        _exportSink = exportSink;
        _printer = printer;
        _localizer = localizer;
        _prompts = prompts;
        _actor = actor;
        _schoolYears = schoolYears;
        _identityStore = identityStore;
        _clock = timeProvider ?? TimeProvider.System;
        _debouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);

        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _exportCommand = GuardedCommand(ct => ExportCsvAsync(ct), () => !IsBusy && HasRows);
        ExportCsvCommand = _exportCommand;
        _printCommand = GuardedCommand(ct => PrintAsync(ct), () => !IsBusy && HasRows);
        PrintCommand = _printCommand;
    }

    internal Task DebouncePending => _debouncer.Pending;

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public string ContextLabel
    {
        get
        {
            string cycle = _actor.Current.CycleCode?.Trim() ?? string.Empty;
            return cycle.Length == 0 ? _localizer.GetString("Performance.ActiveCycle") : cycle;
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    // ── Filters ──

    public IReadOnlyList<string> SubjectOptions
    {
        get => _subjectOptions;
        private set => SetProperty(ref _subjectOptions, value);
    }

    public IReadOnlyList<string> SemesterOptions
    {
        get => _semesterOptions;
        private set => SetProperty(ref _semesterOptions, value);
    }

    public IReadOnlyList<PerformanceTeacherOption> TeacherOptions
    {
        get => _teacherOptions;
        private set => SetProperty(ref _teacherOptions, value);
    }

    public string SelectedSubject
    {
        get => _selectedSubject;
        set
        {
            if (SetProperty(ref _selectedSubject, value ?? string.Empty) && _isActivated)
            {
                SelectedTeacher = null;
                TriggerReload(reloadOptions: true);
            }
        }
    }

    public string SelectedSemester
    {
        get => _selectedSemester;
        set
        {
            if (SetProperty(ref _selectedSemester, value ?? string.Empty) && _isActivated)
            {
                SelectedTeacher = null;
                TriggerReload(reloadOptions: true);
            }
        }
    }

    public PerformanceTeacherOption? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (SetProperty(ref _selectedTeacher, value) && _isActivated && !_reselecting)
            {
                TriggerReload(reloadOptions: false);
            }
        }
    }

    // ── Analysis state ──

    public PerformanceAnalysis? Analysis
    {
        get => _analysis;
        private set
        {
            if (SetProperty(ref _analysis, value))
            {
                OnPropertyChanged(nameof(Rows));
                OnPropertyChanged(nameof(HasRows));
                OnPropertyChanged(nameof(TeacherCount));
                OnPropertyChanged(nameof(Average));
                OnPropertyChanged(nameof(PassRate));
                OnPropertyChanged(nameof(StudentsCount));
                OnPropertyChanged(nameof(CompSupport));
                OnPropertyChanged(nameof(Activities));
                OnPropertyChanged(nameof(ActivityRows));
                OnPropertyChanged(nameof(HasActivities));
                OnPropertyChanged(nameof(WarningsText));
                OnPropertyChanged(nameof(HasWarnings));
                _exportCommand.NotifyCanExecuteChanged();
                _printCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public IReadOnlyList<TeacherPerformanceRow> Rows => Analysis?.Rows ?? [];

    public bool HasRows => Rows.Count > 0;

    public int TeacherCount => Rows.Count;

    public double Average => Rows.Count == 0 ? 0 : Math.Round(Rows.Average(row => row.Average), 2);

    public double PassRate => Rows.Count == 0 ? 0 : Math.Round(Rows.Average(row => row.PassRate), 1);

    public int StudentsCount => Rows.Sum(row => row.StudentsCount);

    public PerformanceCompSupport? CompSupport => Analysis?.CompSupport;

    public IReadOnlyList<PerformanceActivityItem> Activities => Analysis?.Activities ?? [];

    public IReadOnlyList<PerformanceActivityRow> ActivityRows => Activities
        .Select(activity => new PerformanceActivityRow(
            activity,
            activity.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—",
            string.Equals(activity.Kind, "inspection", StringComparison.Ordinal)
                ? _localizer.GetString("Performance.InspectionKind")
                : _localizer.GetString("Performance.ActivityKind"),
            activity.Title,
            activity.Details ?? string.Empty))
        .ToList();

    public bool HasActivities => Activities.Count > 0;

    public string? WarningsText => Analysis is null || Analysis.Warnings.Count == 0
        ? null
        : string.Join("  ", Analysis.Warnings);

    public bool HasWarnings => !string.IsNullOrEmpty(WarningsText);

    public TeacherPerformanceRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value) && value is not null && !_reselecting)
            {
                PerformanceTeacherOption? match = TeacherOptions.FirstOrDefault(option =>
                    string.Equals(option.Key, value.TeacherKey, StringComparison.Ordinal));
                if (match is not null)
                {
                    SelectedTeacher = match;
                }
            }
        }
    }

    // ── Chart data ──

    public IReadOnlyList<ChartPoint> SectionPoints
    {
        get => _sectionPoints;
        private set => SetProperty(ref _sectionPoints, value);
    }

    public IReadOnlyList<ChartPoint> DistributionPoints
    {
        get => _distributionPoints;
        private set => SetProperty(ref _distributionPoints, value);
    }

    public IReadOnlyList<string> SemesterLabels
    {
        get => _semesterLabels;
        private set => SetProperty(ref _semesterLabels, value);
    }

    public IReadOnlyList<ChartSeries> SemesterSeries
    {
        get => _semesterSeries;
        private set => SetProperty(ref _semesterSeries, value);
    }

    public IReadOnlyList<double> RadarValues
    {
        get => _radarValues;
        private set => SetProperty(ref _radarValues, value);
    }

    public IReadOnlyList<string> RadarLabels
    {
        get => _radarLabels;
        private set => SetProperty(ref _radarLabels, value);
    }

    public IReadOnlyList<ChartPoint> SupportPoints
    {
        get => _supportPoints;
        private set => SetProperty(ref _supportPoints, value);
    }

    // ── Commands ──

    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand ExportCsvCommand { get; }
    public IRelayCommand PrintCommand { get; }

    // ── Lifecycle ──

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        _service.InvalidateCache();
        _isActivated = true;
        await ResolveYearAsync(ct).ConfigureAwait(true);
        await ReloadAsync(reloadOptions: true, ct).ConfigureAwait(true);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        _service.InvalidateCache();
        await ReloadAsync(reloadOptions: true, ct).ConfigureAwait(true);
    }

    public override void Dispose()
    {
        _debouncer.Dispose();
        base.Dispose();
    }

    // ── Loading ──

    private void TriggerReload(bool reloadOptions)
    {
        _debouncer.Debounce(async ct =>
        {
            using IDisposable busy = BeginBusy();
            await ReloadAsync(reloadOptions, ct).ConfigureAwait(true);
        });
    }

    private async Task ReloadAsync(bool reloadOptions, CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await ResolveYearAsync(ct).ConfigureAwait(true);
            string year = SchoolYear;
            string cycle = _actor.Current.CycleCode?.Trim() ?? string.Empty;
            if (year.Length == 0)
            {
                ErrorMessage = _localizer.GetString("Performance.NoYear");
                return;
            }

            if (_service is IPerformanceScreenLoader screenLoader)
            {
                TeacherPerformanceScreenResponse screen = await screenLoader
                    .LoadScreenAsync(BuildInputs(year, cycle), ct).ConfigureAwait(true);
                if (reloadOptions)
                {
                    ApplyScreenOptions(screen);
                }

                _loadedSchoolYear = screen.SchoolYear;
                ApplyAnalysis(screen.Analysis, screen.EffectiveTeacherKey ?? SelectedTeacher?.Key);
                ErrorMessage = null;
                return;
            }

            if (reloadOptions)
            {
                await LoadOptionsAsync(year, cycle, ct).ConfigureAwait(true);
            }

            PerformanceInputs inputs = BuildInputs(year, cycle);
            PerformanceAnalysis analysis = await _service.AnalyzeAsync(inputs, ct).ConfigureAwait(true);
            _loadedSchoolYear = inputs.SchoolYear;
            ApplyAnalysis(analysis, inputs.TeacherKey);
            ErrorMessage = null;
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetBannerError(ex, "Performance.LoadError");
        }
    }

    private async Task ResolveYearAsync(CancellationToken ct)
    {
        if (SchoolYear.Length > 0 || _schoolYears is null)
        {
            return;
        }

        string? active = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        if (!string.IsNullOrWhiteSpace(active))
        {
            SchoolYear = active.Trim();
        }
    }

    private void ApplyScreenOptions(TeacherPerformanceScreenResponse screen)
    {
        SubjectOptions = screen.SubjectOptions;
        if (!string.Equals(SelectedSubject, screen.EffectiveSubject ?? string.Empty, StringComparison.Ordinal))
        {
            _selectedSubject = screen.EffectiveSubject ?? string.Empty;
            OnPropertyChanged(nameof(SelectedSubject));
        }

        SemesterOptions = screen.SemesterOptions;
        if (!string.Equals(SelectedSemester, screen.EffectiveSemester ?? string.Empty, StringComparison.Ordinal))
        {
            _selectedSemester = screen.EffectiveSemester ?? string.Empty;
            OnPropertyChanged(nameof(SelectedSemester));
        }

        TeacherOptions = screen.TeacherOptions;
        PerformanceTeacherOption? current = screen.EffectiveTeacherKey is null
            ? null
            : screen.TeacherOptions.FirstOrDefault(option =>
                string.Equals(option.Key, screen.EffectiveTeacherKey, StringComparison.Ordinal));
        _reselecting = true;
        try
        {
            SelectedTeacher = current;
        }
        finally
        {
            _reselecting = false;
        }
    }

    private async Task LoadOptionsAsync(string year, string cycle, CancellationToken ct)
    {
        IReadOnlyList<string> subjects =
            await _service.GetSubjectOptionsAsync(year, cycle, ct).ConfigureAwait(true);
        SubjectOptions = subjects;
        if (SelectedSubject.Length > 0 && !subjects.Contains(SelectedSubject, StringComparer.Ordinal))
        {
            _selectedSubject = string.Empty;
            OnPropertyChanged(nameof(SelectedSubject));
        }

        IReadOnlyList<string> semesters =
            await _service.GetSemesterOptionsAsync(year, cycle, NullIfBlank(SelectedSubject), ct)
                .ConfigureAwait(true);
        SemesterOptions = semesters;
        if (SelectedSemester.Length > 0 && !semesters.Contains(SelectedSemester, StringComparer.Ordinal))
        {
            _selectedSemester = string.Empty;
            OnPropertyChanged(nameof(SelectedSemester));
        }

        IReadOnlyList<PerformanceTeacherOption> teachers =
            await _service.GetTeacherOptionsAsync(BuildInputs(year, cycle), ct).ConfigureAwait(true);
        TeacherOptions = teachers;
        PerformanceTeacherOption? current = SelectedTeacher is null
            ? null
            : teachers.FirstOrDefault(option =>
                string.Equals(option.Key, SelectedTeacher.Key, StringComparison.Ordinal));
        _reselecting = true;
        try
        {
            SelectedTeacher = current;
        }
        finally
        {
            _reselecting = false;
        }
    }

    private void ApplyAnalysis(PerformanceAnalysis analysis, string? requestedTeacherKey)
    {
        string selectedKey = requestedTeacherKey
                             ?? (SelectedTeacher?.Key ?? string.Empty);
        Analysis = analysis;

        TeacherPerformanceRow? first = analysis.Rows.Count > 0 ? analysis.Rows[0] : null;
        TeacherPerformanceRow? selected = selectedKey.Length == 0
            ? first
            : analysis.Rows.FirstOrDefault(row =>
                  string.Equals(row.TeacherKey, selectedKey, StringComparison.Ordinal))
              ?? first;

        _reselecting = true;
        try
        {
            _selectedRow = selected;
            OnPropertyChanged(nameof(SelectedRow));
            if (selected is not null && SelectedTeacher is null)
            {
                PerformanceTeacherOption? option = TeacherOptions.FirstOrDefault(item =>
                    string.Equals(item.Key, selected.TeacherKey, StringComparison.Ordinal));
                if (option is not null)
                {
                    _selectedTeacher = option;
                    OnPropertyChanged(nameof(SelectedTeacher));
                }
            }
        }
        finally
        {
            _reselecting = false;
        }

        SectionPoints = analysis.SectionBars
            .Select(bar => new ChartPoint(bar.Section, Math.Round(bar.Average, 2)))
            .ToList();
        DistributionPoints = BuildDistribution(analysis.Distribution);
        SemesterLabels = analysis.SemesterCompare.Select(row => row.TeacherName).ToList();
        SemesterSeries =
        [
            new ChartSeries(
                _localizer.GetString("Performance.Semester1"),
                analysis.SemesterCompare.Select(row => row.Sem1 ?? 0).ToList()),
            new ChartSeries(
                _localizer.GetString("Performance.Semester2"),
                analysis.SemesterCompare.Select(row => row.Sem2 ?? 0).ToList()),
        ];
        RadarValues = analysis.Radar is { } radar
            ? [radar.Average, radar.PassRate, radar.Consistency, radar.Sections, radar.SemesterProgress]
            : [];
        RadarLabels =
        [
            _localizer.GetString("Performance.RadarAverage"),
            _localizer.GetString("Performance.RadarPassRate"),
            _localizer.GetString("Performance.RadarConsistency"),
            _localizer.GetString("Performance.RadarSections"),
            _localizer.GetString("Performance.RadarProgress"),
        ];
        SupportPoints = analysis.CompSupport.TopSections
            .Select(section => new ChartPoint(section.Section, Math.Round(section.Average, 2)))
            .ToList();
    }

    private List<ChartPoint> BuildDistribution(PerformanceDistribution distribution) =>
    [
        new(_localizer.GetString("Performance.BandExcellent"), distribution.Excellent),
        new(_localizer.GetString("Performance.BandGood"), distribution.Good),
        new(_localizer.GetString("Performance.BandFair"), distribution.Fair),
        new(_localizer.GetString("Performance.BandAcceptable"), distribution.Acceptable),
        new(_localizer.GetString("Performance.BandInsufficient"), distribution.Insufficient),
    ];

    private PerformanceInputs BuildInputs(string year, string cycle) =>
        new(year, cycle, NullIfBlank(SelectedSubject), NullIfBlank(SelectedSemester),
            SelectedTeacher?.Key);

    // ── Export / print ──

    private async Task ExportCsvAsync(CancellationToken ct)
    {
        try
        {
            (string fileName, string content) = await _service
                .ExportCsvAsync(BuildInputs(SchoolYear, _actor.Current.CycleCode?.Trim() ?? string.Empty), ct)
                .ConfigureAwait(true);
            bool saved = await _exportSink.SaveAsync(fileName, content, ct).ConfigureAwait(true);
            if (saved)
            {
                _prompts.Toast(_localizer.GetString("Performance.Exported"));
            }
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            SetBannerError(ex, "Performance.ExportError");
        }
    }

    private void SetBannerError(Exception ex, string fallbackKey)
    {
        UserError error = DescribeError(ex);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return;
        }

        ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
            ? error.Message
            : _localizer.GetString(fallbackKey) + error.ReferenceSuffix;
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        PerformanceAnalysis? analysis = Analysis;
        if (analysis is null || !HasRows)
        {
            return;
        }

        string documentYear = _loadedSchoolYear ?? SchoolYear;
        try
        {
            DocumentBrandingSnapshot? branding = _identityStore is null
                ? null
                : DocumentBrandingSnapshot.FromIdentity(
                    await _identityStore.GetAsync(ct).ConfigureAwait(true),
                    documentSchoolYear: documentYear,
                    showSeal: ShowSeal);

            await _printer.PrintAsync(
                new PerformancePrintRequest(analysis, documentYear, ContextLabel, _clock.GetLocalNow().DateTime)
                {
                    Branding = branding,
                    ShowSeal = ShowSeal,
                },
                ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
