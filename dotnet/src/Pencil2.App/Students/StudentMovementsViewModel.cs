// M1 Students — movements viewmodel (students-movement page).
// Movement list (newest first) + type stats + add-movement form. Ownership resolves
// from the student code; unknown/foreign-cycle codes surface as validation toasts.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.InputProtection;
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

public sealed partial class StudentMovementsViewModel : PageViewModel, IPageActivation, IProtectedPage, IOfficeWatchGrid
{
    public const string OtherTypeFilterCode = "__other__";
    private static readonly string[] AcceptedDateFormats = ["yyyy-M-d", "d-M-yyyy"];

    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private TimeProvider _clock;
    private readonly INavigationService? _navigation;
    private readonly StudentMovementReports? _reports;
    private readonly IPilotStudentManagementGateway? _pilotGateway;
    private IReadOnlyList<string> _canonicalSections = [];
    private string? _resolvedStudentSection;
    private readonly Debouncer _studentLookupDebouncer;
    internal Task StudentLookupPending => _studentLookupDebouncer.Pending;
    private bool _syncingDate;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _typeFilter = "";
    [ObservableProperty] private string _scopeFilter = "";
    [ObservableProperty] private IReadOnlyList<MovementOption> _scopeOptions = [new("", "كل الأقسام")];
    [ObservableProperty] private IReadOnlyList<string> _sectionChoices = [];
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
        IPilotStudentManagementGateway? pilotGateway = null,
        PilotSessionState? pilotSession = null, ILocalizer? localizer = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _prompts = prompts;
        _schoolYears = schoolYears;
        _navigation = navigation;
        _reports = reports;
        _pilotGateway = pilotGateway;
        _draftPilot = pilotSession;
        _draftLocalizer = localizer ?? new ResxLocalizer();
        _clock = clock ?? TimeProvider.System;
        _studentLookupDebouncer = new Debouncer(TimeSpan.FromMilliseconds(250), timeProvider: _clock);
        DateTime today = _clock.GetLocalNow().DateTime.Date;
        _selectedMovementDate = today;
        _movementDate = today.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        AddCommand = GuardedCommand(ct => AddAsync(ct), () => CanAddMovement
            && !string.IsNullOrWhiteSpace(StudentCode)
            && !string.IsNullOrEmpty(MovementType)
            && !string.IsNullOrWhiteSpace(MovementDate));
        SelectTypeFilterCommand = GuardedSyncCommand<string?>(SelectTypeFilter);
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(StudentCode) or nameof(MovementType) or nameof(MovementDate)
                or nameof(FromSection) or nameof(ToSection) or nameof(Notes))
            {
                MovementEdited();
            }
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
        using IDisposable busy = BeginBusy();
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await LoadAsync(ct).ConfigureAwait(true);
        await OpenMovementDraftAsync(ct);
    }

    public IAsyncRelayCommand LoadCommand { get; }
    public IAsyncRelayCommand AddCommand { get; }
    public IRelayCommand<string?> SelectTypeFilterCommand { get; }
    public IAsyncRelayCommand OpenArrivalsCommand { get; }
    public IAsyncRelayCommand OpenDeparturesCommand { get; }
    public IAsyncRelayCommand ListReportCommand { get; }
    public IAsyncRelayCommand PrintListCommand { get; }
    public IAsyncRelayCommand StatisticsReportCommand { get; }
    private static readonly MovementOption[] MovementTypes =
    [
        new(MovementTypeCodes.Arrival, "وافد"),
        new(MovementTypeCodes.Departure, "مغادر"),
        new(MovementTypeCodes.Dropout, "منقطع"),
        new(MovementTypeCodes.Internal, "تغيير القسم"),
        .. Enum.GetValues<StudentMovementType>()
            .Where(type => type is not (
                StudentMovementType.Arrival or StudentMovementType.Departure or
                StudentMovementType.Dropout or StudentMovementType.Internal))
            .Select(MovementTypeCodes.ToCode)
            .Select(code => new MovementOption(code, StudentMovementRow.LabelFor(code))),
    ];

    public IReadOnlyList<MovementOption> MovementOptions { get; } = MovementTypes;
    public IReadOnlyList<MovementOption> FilterOptions { get; } = [new("", "كل الحركات"), .. MovementTypes];

    public bool IsHistoricalYear => CorrectionEligibility.IsHistoricalSchoolYear(SchoolYear, _clock);

    public bool CanAddMovement => !IsBusy && MovementTargetWritable;

    private bool MovementTargetWritable => !IsHistoricalYear && (_movementDraft?.CanEdit ?? true)
        && (_movementTarget is null || _movementTarget.Year == SchoolYear);

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                StopRealtime();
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
                RebuildSectionAndScopeOptions();
                FilterRows();
            }
        }
    }

    public bool IsEmpty => FilteredRows.Count == 0;

    private MovementStats? _stats;
    public MovementStats? Stats
    {
        get => _stats;
        private set
        {
            if (SetProperty(ref _stats, value))
            {
                RaiseCountProperties();
            }
        }
    }

    public int TotalCount => Rows.Count;
    public int ShownCount => FilteredRows.Count;
    public int ArrivalCount => Stats?.Arrival ?? Rows.Count(r => r.MovementType == MovementTypeCodes.Arrival);
    public int DepartureCount => Stats?.Departure ?? Rows.Count(r => r.MovementType == MovementTypeCodes.Departure);
    public int DropoutCount => Stats?.Dropout ?? Rows.Count(r => r.MovementType == MovementTypeCodes.Dropout);
    public int InternalCount => Stats?.Internal ?? Rows.Count(r => r.MovementType == MovementTypeCodes.Internal);
    public int OtherCount => Rows.Count(r => IsOtherMovementType(r.MovementType));
    public bool HasOtherMovements => OtherCount > 0;
    public bool IsFiltered => !string.IsNullOrEmpty(TypeFilter) || !string.IsNullOrEmpty(ScopeFilter) || !string.IsNullOrWhiteSpace(Search);
    public bool IsAllTypesSelected => string.IsNullOrEmpty(TypeFilter);
    public bool IsArrivalSelected => TypeFilter == MovementTypeCodes.Arrival;
    public bool IsDepartureSelected => TypeFilter == MovementTypeCodes.Departure;
    public bool IsDropoutSelected => TypeFilter == MovementTypeCodes.Dropout;
    public bool IsInternalSelected => TypeFilter == MovementTypeCodes.Internal;
    public bool IsOtherTypeSelected => TypeFilter == OtherTypeFilterCode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    private string _studentCode = string.Empty;

    [ObservableProperty]
    private string _resolvedStudentName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StudentNameHint))]
    private bool _isUnknownStudentCode;

    public string StudentNameHint => IsUnknownStudentCode ? "رمز غير معروف في هذه السنة" : "يُملأ تلقائيًا";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    [NotifyPropertyChangedFor(nameof(ShowsSourceSection), nameof(ShowsDestinationSection), nameof(MovementHint))]
    private string _movementType = MovementTypeCodes.Arrival;

    public bool ShowsSourceSection => !string.IsNullOrEmpty(MovementType)
        && MovementType is not (MovementTypeCodes.Arrival or MovementTypeCodes.TransferredIn);

    public bool ShowsDestinationSection => MovementType is
        MovementTypeCodes.Arrival or MovementTypeCodes.Internal or MovementTypeCodes.TransferredIn;

    public string? MovementHint => MovementType switch
    {
        MovementTypeCodes.Departure => "غادر التلميذ هذه المؤسسة ويواصل دراسته في مؤسسة أخرى.",
        MovementTypeCodes.Dropout => "توقف التلميذ عن متابعة الدراسة ويُدرج في لائحة المنقطعين.",
        _ => null,
    };

    private string? _fromSection = string.Empty;
    public string? FromSection { get => _fromSection; set => SetProperty(ref _fromSection, value); }

    private string? _toSection = string.Empty;
    public string? ToSection { get => _toSection; set => SetProperty(ref _toSection, value); }

    private string _movementDate = string.Empty;
    public string MovementDate
    {
        get => _movementDate;
        set
        {
            if (SetProperty(ref _movementDate, value))
            {
                AddCommand.NotifyCanExecuteChanged();
                if (!_syncingDate)
                {
                    _syncingDate = true;
                    try
                    {
                        SelectedMovementDate = TryParseDate(value, out DateOnly parsed)
                            ? parsed.ToDateTime(TimeOnly.MinValue)
                            : null;
                    }
                    finally
                    {
                        _syncingDate = false;
                    }
                }
            }
        }
    }

    private DateTime? _selectedMovementDate;
    public DateTime? SelectedMovementDate
    {
        get => _selectedMovementDate;
        set
        {
            if (SetProperty(ref _selectedMovementDate, value) && !_syncingDate)
            {
                _syncingDate = true;
                try
                {
                    MovementDate = value.HasValue
                        ? value.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                        : string.Empty;
                }
                finally
                {
                    _syncingDate = false;
                }
            }
        }
    }

    private string? _notes = string.Empty;
    public string? Notes { get => _notes; set => SetProperty(ref _notes, value); }

    public Task LoadAsync(CancellationToken ct = default) => LoadMovementsAsync(ct);

    private async Task<bool> LoadMovementsAsync(CancellationToken ct, Func<bool>? mayApply = null)
    {
        bool automatic = mayApply is not null;
        if (automatic && !mayApply!()) { return false; }
        using var load = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        int generation = ++_movementLoadGeneration;
        string year = SchoolYear;
        using IDisposable? busy = automatic ? null : BeginBusy();
        ct = load.Token;
        bool CanApply() => !ct.IsCancellationRequested && year == SchoolYear
            && generation == _movementLoadGeneration && (mayApply?.Invoke() ?? true);
        try
        {
            IReadOnlyList<StudentMovementRow> loadedRows;
            MovementStats loadedStats;
            if (_pilotGateway is not null)
            {
                Pencil2.Contracts.StudentMovementsResponse response = await _pilotGateway
                    .GetMovementsAsync(SchoolYear, ct)
                    .ConfigureAwait(true);
                loadedRows = response.Rows;
                loadedStats = response.Stats;
            }
            else
            {
                loadedRows = await _queries.ListMovementsAsync(SchoolYear, ct);
                loadedStats = await _queries.GetMovementStatsAsync(SchoolYear, ct);
            }

            if (!CanApply()) { return false; }
            var sections = await LoadCanonicalSectionsBestEffortAsync(ct, throwOnFailure: automatic).ConfigureAwait(true);
            if (!CanApply()) { return false; }

            long? selection = SelectedRow?.Id;
            Action restoreScroll = OfficeWatchGrid.CaptureScroll(automatic ? _realtimeGrid : null);
            _canonicalSections = sections;
            string? keptScope = automatic ? ScopeFilter : null;
            _keepMovementScope = keptScope;
            try
            {
                if (ReferenceEquals(Rows, loadedRows)) { RebuildSectionAndScopeOptions(); }
                else { Rows = loadedRows; }
            }
            finally { _keepMovementScope = null; }
            Stats = loadedStats;
            if (automatic && selection is { } id)
            {
                SelectedRow = FilteredRows.FirstOrDefault(row => row.Id == id);
                if (SelectedRow is null) { _realtime?.SelectedRowRemoved(); }
            }
            restoreScroll();
            StartRealtime(year);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return false; }
        catch (Exception ex) when (!automatic)
        {
            ReportError(ex);
            return false;
        }
    }

    public async Task AddAsync(CancellationToken ct = default)
    {
        if (_movementDraft is not null && !MovementTargetWritable) { return; }
        using IDisposable busy = BeginBusy();
        try
        {
            string? trimmedFrom = ShowsSourceSection && !string.IsNullOrWhiteSpace(FromSection)
                ? FromSection.Trim()
                : null;
            string? trimmedTo = ShowsDestinationSection && !string.IsNullOrWhiteSpace(ToSection)
                ? ToSection.Trim()
                : null;
            string? trimmedNotes = string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim();

            var request = new AddMovementRequest(
                StudentCode, MovementType, trimmedFrom, trimmedTo, MovementDate, trimmedNotes, SchoolYear);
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
                if (!await SubmitMovementAsync(request, ct)) { return; }
            }
            else
            {
                await _commands.AddMovementAsync(request, ct);
            }

            string toast = string.IsNullOrWhiteSpace(ResolvedStudentName)
                ? "تم تسجيل الحركة"
                : $"تم تسجيل حركة «{ResolvedStudentName}» بنجاح.";
            _prompts.Toast(toast);
            _resettingMovement = true;
            StudentCode = string.Empty;
            FromSection = string.Empty;
            ToSection = string.Empty;
            Notes = string.Empty;
            ResolvedStudentName = string.Empty;
            IsUnknownStudentCode = false;
            _resolvedStudentSection = null;
            _resettingMovement = false;
            ClearDirty();
            if (_movementDraft is not null) { await _movementDraft.CompleteAsync(false); }
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    partial void OnStudentCodeChanged(string value)
    {
        _studentLookupDebouncer.Cancel();

        string trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            ResolvedStudentName = string.Empty;
            _resolvedStudentSection = null;
            IsUnknownStudentCode = false;
            return;
        }

        StudentMovementRow? existing = Rows.FirstOrDefault(r =>
            !string.IsNullOrWhiteSpace(r.StudentCode)
            && string.Equals(r.StudentCode.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ResolvedStudentName = existing.StudentFullName ?? string.Empty;
            _resolvedStudentSection = existing.CurrentSection ?? existing.ToSection ?? existing.FromSection;
            IsUnknownStudentCode = false;
            PrefillSourceSectionIfEmpty();
            return;
        }

        ResolvedStudentName = string.Empty;
        _resolvedStudentSection = null;
        IsUnknownStudentCode = false;

        if (_queries is not null && !string.IsNullOrWhiteSpace(SchoolYear) && trimmed.Length >= 3)
        {
            _studentLookupDebouncer.Debounce(ct => LookupStudentByCodeAsync(trimmed, ct));
        }
    }

    partial void OnMovementTypeChanged(string value)
    {
        if (!ShowsSourceSection)
        {
            FromSection = string.Empty;
        }
        else
        {
            PrefillSourceSectionIfEmpty();
        }

        if (!ShowsDestinationSection)
        {
            ToSection = string.Empty;
        }
    }

    partial void OnSearchChanged(string value) => FilterRows();
    partial void OnTypeFilterChanged(string value) => FilterRows();
    partial void OnScopeFilterChanged(string value) => FilterRows();

    private void SelectTypeFilter(string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            TypeFilter = string.Empty;
            ScopeFilter = string.Empty;
            Search = string.Empty;
            return;
        }

        TypeFilter = string.Equals(TypeFilter, code, StringComparison.Ordinal) ? string.Empty : code;
    }

    private void FilterRows()
    {
        string query = ImportNormalizer.FoldArabic(Search);
        FilteredRows = Rows.Where(row =>
            (string.IsNullOrEmpty(TypeFilter)
                || (TypeFilter == OtherTypeFilterCode
                    ? IsOtherMovementType(row.MovementType)
                    : row.MovementType == TypeFilter))
            && (string.IsNullOrEmpty(ScopeFilter) || ScopeFilter == row.Level || ScopeFilter == row.CurrentSection
                || ScopeFilter == row.FromSection || ScopeFilter == row.ToSection)
            && (query.Length == 0 || ImportNormalizer.FoldArabic(row.StudentFullName).Contains(query, StringComparison.OrdinalIgnoreCase)
                || (row.StudentCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))).ToArray();
        OnPropertyChanged(nameof(IsEmpty));
        RaiseCountProperties();
        RaiseFilterSelectionProperties();
        ListReportCommand.NotifyCanExecuteChanged();
        PrintListCommand.NotifyCanExecuteChanged();
        StatisticsReportCommand.NotifyCanExecuteChanged();
    }

    private async Task LookupStudentByCodeAsync(string code, CancellationToken ct)
    {
        StudentDto? student = await _queries.GetByCodeAsync(code, SchoolYear, ct).ConfigureAwait(true);
        if (ct.IsCancellationRequested
            || !string.Equals(StudentCode.Trim(), code, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (student is not null)
        {
            ResolvedStudentName = student.FullName;
            _resolvedStudentSection = student.Section;
            IsUnknownStudentCode = false;
            PrefillSourceSectionIfEmpty();
        }
        else
        {
            ResolvedStudentName = string.Empty;
            _resolvedStudentSection = null;
            IsUnknownStudentCode = true;
        }
    }

    private void PrefillSourceSectionIfEmpty()
    {
        if (ShowsSourceSection
            && string.IsNullOrWhiteSpace(FromSection)
            && !string.IsNullOrWhiteSpace(_resolvedStudentSection))
        {
            FromSection = _resolvedStudentSection;
        }
    }

    private async Task<IReadOnlyList<string>> LoadCanonicalSectionsBestEffortAsync(CancellationToken ct, bool throwOnFailure = false)
    {
        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            return [];
        }

        try
        {
            if (_pilotGateway is not null)
            {
                return await _pilotGateway.GetMovementSectionsAsync(SchoolYear, ct).ConfigureAwait(true);
            }

            if (_movementCorrectionService is not null && _correctionSession is not null)
            {
                return await _movementCorrectionService
                    .ListCanonicalSectionsAsync(SchoolYear, _correctionSession.Current.CycleCode, ct)
                    .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch when (!throwOnFailure)
        {
            // Best-effort section lookup; fall back to sections present in loaded rows.
        }

        return [];
    }

    private string? _keepMovementScope;

    private void RebuildSectionAndScopeOptions()
    {
        string[] sections = _canonicalSections
            .Concat(Rows.SelectMany(row => new[] { row.CurrentSection, row.FromSection, row.ToSection }))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => text!.Trim())
            .Distinct(StringComparer.CurrentCulture)
            .Order(NaturalSectionComparer.Instance)
            .ToArray();

        SectionChoices = sections;

        IEnumerable<string> scopeNames = !string.IsNullOrEmpty(_keepMovementScope)
            ? sections.Append(_keepMovementScope) : sections;
        string[] scopes = scopeNames
            .Concat(Rows.Select(row => row.Level).Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => text!.Trim()))
            .Distinct(StringComparer.CurrentCulture)
            .Order(NaturalSectionComparer.Instance)
            .ToArray();

        ScopeOptions = [new("", "كل الأقسام"), .. scopes.Select(scope => new MovementOption(scope, scope))];
        if (!ScopeOptions.Any(option => option.Code == ScopeFilter))
        {
            ScopeFilter = string.Empty;
        }
    }

    private void RaiseCountProperties()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(ArrivalCount));
        OnPropertyChanged(nameof(DepartureCount));
        OnPropertyChanged(nameof(DropoutCount));
        OnPropertyChanged(nameof(InternalCount));
        OnPropertyChanged(nameof(OtherCount));
        OnPropertyChanged(nameof(HasOtherMovements));
    }

    private void RaiseFilterSelectionProperties()
    {
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(IsAllTypesSelected));
        OnPropertyChanged(nameof(IsArrivalSelected));
        OnPropertyChanged(nameof(IsDepartureSelected));
        OnPropertyChanged(nameof(IsDropoutSelected));
        OnPropertyChanged(nameof(IsInternalSelected));
        OnPropertyChanged(nameof(IsOtherTypeSelected));
    }

    private static bool IsOtherMovementType(string movementType) =>
        movementType is not (
            MovementTypeCodes.Arrival or MovementTypeCodes.Departure or
            MovementTypeCodes.Dropout or MovementTypeCodes.Internal);

    private static bool TryParseDate(string? value, out DateOnly parsed)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            parsed = default;
            return false;
        }

        return DateOnly.TryParseExact(
            text.Replace('/', '-'),
            AcceptedDateFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out parsed);
    }

    private Task OpenPageAsync(string pageId, CancellationToken ct) =>
        _navigation?.NavigateAsync(pageId, ct) ?? Task.CompletedTask;

    private Task OutputAsync(bool statistics, bool print, CancellationToken ct)
    {
        string[] headers = statistics ? ["نوع الحركة", "العدد"] : ["رمز مسار", "التلميذ", "نوع الحركة", "من القسم", "إلى القسم", "التاريخ", "ملاحظات"];
        string[][] values = statistics
            ? FilteredRows.GroupBy(row => row.MovementLabel).Select(group => new[]
            {
                group.Key, group.Count().ToString(CultureInfo.InvariantCulture),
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

    private sealed class NaturalSectionComparer : IComparer<string>
    {
        public static readonly NaturalSectionComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            int ix = 0, iy = 0;
            while (ix < x.Length && iy < y.Length)
            {
                if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
                {
                    int numStartX = ix;
                    while (ix < x.Length && char.IsDigit(x[ix]))
                    {
                        ix++;
                    }

                    int numStartY = iy;
                    while (iy < y.Length && char.IsDigit(y[iy]))
                    {
                        iy++;
                    }

                    ReadOnlySpan<char> numX = x.AsSpan(numStartX, ix - numStartX).TrimStart('0');
                    ReadOnlySpan<char> numY = y.AsSpan(numStartY, iy - numStartY).TrimStart('0');

                    int lenCmp = numX.Length.CompareTo(numY.Length);
                    if (lenCmp != 0)
                    {
                        return lenCmp;
                    }

                    int digitsCmp = numX.CompareTo(numY, StringComparison.Ordinal);
                    if (digitsCmp != 0)
                    {
                        return digitsCmp;
                    }
                }
                else
                {
                    int textStartX = ix;
                    while (ix < x.Length && !char.IsDigit(x[ix]))
                    {
                        ix++;
                    }

                    int textStartY = iy;
                    while (iy < y.Length && !char.IsDigit(y[iy]))
                    {
                        iy++;
                    }

                    int textCmp = string.Compare(
                        x[textStartX..ix],
                        y[textStartY..iy],
                        StringComparison.OrdinalIgnoreCase);
                    if (textCmp != 0)
                    {
                        return textCmp;
                    }
                }
            }

            return (x.Length - ix).CompareTo(y.Length - iy);
        }
    }
}
