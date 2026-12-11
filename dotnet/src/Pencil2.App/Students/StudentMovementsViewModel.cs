// M1 Students — movements viewmodel (students-movement page).
// Movement list (newest first) + type stats + add-movement form. Ownership resolves
// from the student code; unknown/foreign-cycle codes surface as validation toasts.

using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Students;
using StudentMovementType = Pencil2.Domain.Students.MovementType;

namespace Pencil2.App.Students;

public sealed partial class StudentMovementsViewModel : PageViewModel, IPageActivation
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private TimeProvider _clock;
    private readonly INavigationService? _navigation;
    private readonly StudentMovementReports? _reports;
    private readonly IPilotStudentManagementGateway? _pilotGateway;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _typeFilter = "";
    [ObservableProperty] private string _scopeFilter = "";
    [ObservableProperty] private IReadOnlyList<MovementOption> _scopeOptions = [new("", "كل المستويات والأقسام")];
    [ObservableProperty] private IReadOnlyList<StudentMovementRow> _filteredRows = [];

    public StudentMovementsViewModel(
        StudentQueryService queries,
        StudentCommandService commands,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? clock = null)
        : this(queries, commands, prompts, errors, schoolYears, null, null, null, null, clock)
    {
    }

    [ActivatorUtilitiesConstructor]
    public StudentMovementsViewModel(
        StudentQueryService queries,
        StudentCommandService commands,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears,
        StudentMovementCorrectionService? movementCorrectionService,
        ICorrectionSession? correctionSession,
        CorrectionExecution? corrections,
        IMessageService? messages,
        TimeProvider? clock = null,
        INavigationService? navigation = null,
        StudentMovementReports? reports = null,
        IPilotStudentManagementGateway? pilotGateway = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _prompts = prompts;
        _schoolYears = schoolYears;
        _navigation = navigation;
        _reports = reports;
        _pilotGateway = pilotGateway;
        _clock = clock ?? TimeProvider.System;
        _movementDate = _clock.GetLocalNow().DateTime.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        AddCommand = GuardedCommand(ct => AddAsync(ct), () => CanAddMovement
            && !string.IsNullOrWhiteSpace(StudentCode) && !string.IsNullOrEmpty(MovementType));
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                OnPropertyChanged(nameof(CanAddMovement));
                AddCommand.NotifyCanExecuteChanged();
            }
        };
        CancelCorrectionCommand = GuardedSyncCommand(CancelCorrection);
        BeginHistoricalCorrectionCommand = GuardedCommand(ct => BeginHistoricalCorrectionAsync(ct), () => CanCorrectHistoricalMovement);
        OpenArrivalsCommand = GuardedCommand(ct => OpenPageAsync("students-arrivals", ct));
        OpenDeparturesCommand = GuardedCommand(ct => OpenPageAsync("students-departures", ct));
        ListReportCommand = GuardedCommand(ct => OutputAsync(false, false, ct), () => _reports is not null && !IsEmpty);
        PrintListCommand = GuardedCommand(ct => OutputAsync(false, true, ct), () => _reports is not null && !IsEmpty);
        StatisticsReportCommand = GuardedCommand(ct => OutputAsync(true, false, ct), () => _reports is not null && !IsEmpty);

        InitializeCorrection(movementCorrectionService, correctionSession, corrections, messages, _clock);
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await LoadAsync(ct).ConfigureAwait(true);
    }

    public IAsyncRelayCommand LoadCommand { get; }
    public IAsyncRelayCommand AddCommand { get; }
    public IAsyncRelayCommand OpenArrivalsCommand { get; }
    public IAsyncRelayCommand OpenDeparturesCommand { get; }
    public IAsyncRelayCommand ListReportCommand { get; }
    public IAsyncRelayCommand PrintListCommand { get; }
    public IAsyncRelayCommand StatisticsReportCommand { get; }
    private static readonly MovementOption[] MovementTypes =
    [
        new(MovementTypeCodes.Departure, "غادر المؤسسة"),
        new(MovementTypeCodes.Dropout, "انقطع عن الدراسة"),
        .. Enum.GetValues<StudentMovementType>().Where(type => type is not (StudentMovementType.Departure or StudentMovementType.Dropout))
            .Select(MovementTypeCodes.ToCode).Select(code => new MovementOption(code, StudentMovementRow.LabelFor(code))),
    ];

    public IReadOnlyList<MovementOption> MovementOptions { get; } = [new("", "اختر نوع الحركة"), .. MovementTypes];
    public IReadOnlyList<MovementOption> FilterOptions { get; } = [new("", "كل الحركات"), .. MovementTypes];

    public bool IsHistoricalYear => CorrectionEligibility.IsHistoricalSchoolYear(SchoolYear, _clock);

    public bool CanAddMovement => !IsHistoricalYear && !IsBusy;

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnPropertyChanged(nameof(IsHistoricalYear));
                OnPropertyChanged(nameof(CanAddMovement));
                AddCommand.NotifyCanExecuteChanged();
                OnCorrectionContextChanged();
            }
        }
    }

    private StudentMovementRow? _selectedRow;
    public StudentMovementRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedMovement));
                CancelCorrection();
                RaiseCorrectionState();
            }
        }
    }

    public bool HasSelectedMovement => SelectedRow is not null && SelectedRow.Id > 0;

    private IReadOnlyList<StudentMovementRow> _rows = Array.Empty<StudentMovementRow>();
    public IReadOnlyList<StudentMovementRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                ScopeOptions = [new("", "كل المستويات والأقسام"), .. value
                    .SelectMany(row => new[] { row.Level, row.CurrentSection, row.FromSection, row.ToSection })
                    .OfType<string>().Where(text => text.Length > 0).Distinct().Order(StringComparer.CurrentCulture)
                    .Select(scope => new MovementOption(scope, scope))];
                if (!ScopeOptions.Any(option => option.Code == ScopeFilter))
                {
                    ScopeFilter = string.Empty;
                }
                FilterRows();
            }
        }
    }

    public bool IsEmpty => FilteredRows.Count == 0;

    private MovementStats? _stats;
    public MovementStats? Stats { get => _stats; private set => SetProperty(ref _stats, value); }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _studentCode = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsDestinationSection), nameof(MovementHint))]
    private string _movementType = string.Empty;

    public bool ShowsDestinationSection => !string.IsNullOrEmpty(MovementType)
        && MovementType is not (MovementTypeCodes.Departure or MovementTypeCodes.Dropout);

    public string? MovementHint => MovementType switch
    {
        MovementTypeCodes.Departure => "غادر التلميذ هذه المؤسسة ويواصل دراسته في مؤسسة أخرى.",
        MovementTypeCodes.Dropout => "توقف التلميذ عن متابعة الدراسة ويُدرج في لائحة المنقطعين.",
        _ => null,
    };

    private string? _fromSection;
    public string? FromSection { get => _fromSection; set => SetProperty(ref _fromSection, value); }

    private string? _toSection;
    public string? ToSection { get => _toSection; set => SetProperty(ref _toSection, value); }

    private string _movementDate = string.Empty;
    public string MovementDate { get => _movementDate; set => SetProperty(ref _movementDate, value); }

    private string? _notes;
    public string? Notes { get => _notes; set => SetProperty(ref _notes, value); }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            if (_pilotGateway is not null)
            {
                Pencil2.Contracts.StudentMovementsResponse response = await _pilotGateway
                    .GetMovementsAsync(SchoolYear, ct)
                    .ConfigureAwait(true);
                Rows = response.Rows;
                Stats = response.Stats;
            }
            else
            {
                Rows = await _queries.ListMovementsAsync(SchoolYear, ct);
                Stats = await _queries.GetMovementStatsAsync(SchoolYear, ct);
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task AddAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            var request = new AddMovementRequest(
                StudentCode, MovementType, FromSection, ShowsDestinationSection ? ToSection : null, MovementDate, Notes, SchoolYear);
            if (_pilotGateway is not null)
            {
                string code = request.StudentCode?.Trim() ?? string.Empty;
                if (code.Length == 0)
                {
                    throw new StudentValidationException("رمز التلميذ مطلوب");
                }

                StudentValidation.RequireSchoolYear(request.SchoolYear);
                MovementTypeCodes.Parse(request.MovementType);
                StudentValidation.RequireDate("movement_date", request.MovementDate);
                await _pilotGateway.RecordMovementAsync(request, ct).ConfigureAwait(true);
            }
            else
            {
                await _commands.AddMovementAsync(request, ct);
            }

            _prompts.Toast("تم تسجيل الحركة");
            StudentCode = string.Empty;
            FromSection = null;
            ToSection = null;
            Notes = null;
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    partial void OnSearchChanged(string value) => FilterRows();
    partial void OnTypeFilterChanged(string value) => FilterRows();
    partial void OnScopeFilterChanged(string value) => FilterRows();

    private void FilterRows()
    {
        string query = ImportNormalizer.FoldArabic(Search);
        FilteredRows = Rows.Where(row =>
            (string.IsNullOrEmpty(TypeFilter) || row.MovementType == TypeFilter)
            && (string.IsNullOrEmpty(ScopeFilter) || ScopeFilter == row.Level || ScopeFilter == row.CurrentSection
                || ScopeFilter == row.FromSection || ScopeFilter == row.ToSection)
            && (query.Length == 0 || ImportNormalizer.FoldArabic(row.StudentFullName).Contains(query, StringComparison.OrdinalIgnoreCase)
                || (row.StudentCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))).ToArray();
        OnPropertyChanged(nameof(IsEmpty));
        ListReportCommand.NotifyCanExecuteChanged();
        PrintListCommand.NotifyCanExecuteChanged();
        StatisticsReportCommand.NotifyCanExecuteChanged();
    }

    private Task OpenPageAsync(string pageId, CancellationToken ct) =>
        _navigation?.NavigateAsync(pageId, ct) ?? Task.CompletedTask;

    private Task OutputAsync(bool statistics, bool print, CancellationToken ct)
    {
        string[] headers = statistics ? ["نوع الحركة", "العدد"] : ["رمز مسار", "التلميذ", "نوع الحركة", "من القسم", "إلى القسم", "التاريخ", "ملاحظات"];
        string[][] values = statistics
            ? FilteredRows.GroupBy(row => row.MovementLabel).Select(group => new[]
            {
                group.Key, group.Count().ToString(System.Globalization.CultureInfo.InvariantCulture),
            }).ToArray()
            : FilteredRows.Select(row => new[]
            {
                row.StudentCode ?? "", row.StudentFullName ?? "", row.MovementLabel, row.FromSection ?? "",
                row.ToSection ?? "", row.MovementDate, row.Notes ?? "",
            }).ToArray();
        return _reports?.OutputAsync(statistics ? "إحصاء حركة التلاميذ" : "لائحة حركة التلاميذ", SchoolYear, headers, values, print, ct)
            ?? Task.CompletedTask;
    }

    public sealed record MovementOption(string Code, string Label);
}
