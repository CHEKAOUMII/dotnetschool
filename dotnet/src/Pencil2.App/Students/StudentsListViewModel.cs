// M1 Students — students-list viewmodel.
// Electron sources: students-list page + FilterManager + message-system contracts.
// MVVM plumbing comes from Common/Mvvm (PageViewModel, GuardedCommand, Debouncer).
// No business logic lives in these viewmodels — role/cycle checks stay in
// Application services.

using System.ComponentModel;
using System.Globalization;
using Microsoft.Win32;
using System.Windows.Input;
using Pencil2.App.Common.Documents;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.StudentProfile;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

/// <summary>
/// students-list page: read-only roster with free-text search (name/Massar code,
/// birth-date fallback), level/class/gender filters, sortable headers (ar),
/// 25/page paging, count badge, inline student profile, print of all filtered rows,
/// and an import shortcut. Legacy parity: searchStudents,
/// sl_filters persistence, PAGE_SIZE 25, '#' unsortable, Ctrl+F in the view.
/// The delete command is kept for compatibility with existing callers.
/// </summary>
public sealed record StudentsListNavigationRequest(
    string? SchoolYear,
    string? CycleCode,
    string? CanonicalLevelKey,
    string? AgeRiskFilter);

public sealed record StudentArchiveReviewRequest(long StudentId, string SchoolYear);

public sealed class StudentsListViewModel :
    PageViewModel, IPageActivation, INavigationTarget, IDisposable
{
    /// <summary>Legacy students-list page size (students-list.js PAGE_SIZE = 25; PQ §5.1).</summary>
    public const int ListPageSize = 25;

    internal const int SearchDebounceMs = 300;

    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private readonly IMessageService? _messages;
    private readonly IStudentListQueryService _listQueries;
    private readonly Func<StudentProfileViewModel> _createProfile;
    private readonly IStudentProfileRemoteSource? _remoteProfile;
    private readonly IStudentListFilterStore _filterStore;
    private readonly IStudentListPrintService _printer;
    private readonly IDocumentOutputService? _documents;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IAsyncRelayCommand _pdfPreviewCommand;
    private readonly INavigationService? _navigation;
    private readonly ISchoolYearProvider? _yearProvider;
    private readonly TimeProvider _clock;
    private readonly IStudentAgeRiskQueryService? _ageRisk;
    private readonly IAgeRiskExcelExporter? _ageRiskExcel;
    private readonly DatabaseLifecycle? _databaseLifecycle;
    private readonly Debouncer _searchDebouncer;
    private readonly RosterArchiveService? _archive;
    private readonly ILocalizer _localizer;
    private readonly PilotSessionState? _pilotSession;

    /// <summary>Task 22: the pending debounce run, so tests await it instead of sleeping.</summary>
    internal Task SearchDebouncePending => _searchDebouncer.Pending;

    private readonly IAsyncRelayCommand _loadCommand;
    private readonly IAsyncRelayCommand _firstPageCommand;
    private readonly IAsyncRelayCommand _prevPageCommand;
    private readonly IAsyncRelayCommand _nextPageCommand;
    private readonly IAsyncRelayCommand _lastPageCommand;
    private readonly IAsyncRelayCommand<object?> _goToPageCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand _openImportCommand;
    private readonly IAsyncRelayCommand _openRosterPreviewCommand;
    private readonly IAsyncRelayCommand _deleteCommand;

    private bool _restoringFilters;
    private bool _optionsLoaded;
    private bool _hasPendingSearch;
    private bool _showSeal;
    private int _loadGeneration;
    private CancellationTokenSource? _loadCts;
    private string? _loadedSchoolYear;
    private List<StudentDto> _roster = [];
    private List<StudentDto> _filtered = [];
    private IReadOnlyDictionary<string, string> _sectionToLevel =
        new Dictionary<string, string>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string>? _derivedLevels;
    private AgeRiskCohortSnapshot? _ageRiskSnapshot;
    private IReadOnlyDictionary<string, StudentAgeEvaluation> _ageEvaluations =
        new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal);
    private string? _canonicalLevelFilter;
    private string? _canonicalLevelOption;
    private bool _navigationFiltersApplied;
    private bool _boundedPages;
    private IReadOnlyList<StudentSectionLevel>? _sectionLevels;
    private IReadOnlyList<string> _boundedClasses = [];
    private List<StudentDto>? _documentRows;
    private IReadOnlyDictionary<string, StudentAgeEvaluation>? _documentEvaluations;
    private LevelAgePolicy? _documentPolicy;

    public StudentsListViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts,
        ICommandErrorSink errors,
        IStudentListQueryService listQueries,
        Func<StudentProfileViewModel> createProfile,
        IStudentListFilterStore filterStore,
        IStudentListPrintService printer,
        INavigationService? navigation = null,
        ISchoolYearProvider? yearProvider = null,
        TimeProvider? timeProvider = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null,
        IStudentAgeRiskQueryService? ageRisk = null,
        IAgeRiskExcelExporter? ageRiskExcel = null,
        RosterArchiveService? archive = null,
        ILocalizer? localizer = null,
        DatabaseLifecycle? databaseLifecycle = null,
        PilotSessionState? pilotSession = null,
        IStudentProfileRemoteSource? remoteProfile = null)
        : base(errors)
    {
        _ = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        _messages = messages;
        _listQueries = listQueries;
        _createProfile = createProfile;
        _remoteProfile = remoteProfile;
        _filterStore = filterStore;
        _printer = printer;
        _documents = documentOutput;
        _identityStore = identityStore;
        _navigation = navigation;
        _yearProvider = yearProvider;
        _clock = timeProvider ?? TimeProvider.System;
        _ageRisk = ageRisk;
        _ageRiskExcel = ageRiskExcel;
        _archive = archive;
        _localizer = localizer ?? new ResxLocalizer();
        _pilotSession = pilotSession;
        // Only local roster reads participate in the SQLite lifecycle.
        _databaseLifecycle = IsPilotMode ? null : databaseLifecycle;
        if (archive is not null)
        {
            ArchiveBrowser = new RosterArchiveViewModel(
                ct => archive.ListStudentsAsync(SchoolYear, AccessPolicy.RequireCycle(_actor.Current), RosterListScope.Archived, ct),
                OpenArchivedStudentAsync, _localizer, errors);
        }
        ArchiveSelectedCommand = GuardedCommand<StudentListRow>(ArchiveStudentAsync, _ => _archive is not null);
        _searchDebouncer = new Debouncer(TimeSpan.FromMilliseconds(SearchDebounceMs), errors.Report, timeProvider);

        _loadCommand = GuardedCommand(
            ct => LoadAsync(ct),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadCommand = _loadCommand;
        SearchCommand = GuardedCommand(ct => SearchNowAsync(ct));
        ClearFiltersCommand = GuardedCommand(ct => ClearFiltersAsync(ct));
        SortCommand = GuardedCommand<object?>((parameter, _) => ApplySort(parameter as string));
        _firstPageCommand = GuardedCommand(_ => GoToPageAsync(1), () => Page > 1);
        _prevPageCommand = GuardedCommand(_ => GoToPageAsync(Page - 1), () => Page > 1);
        _nextPageCommand = GuardedCommand(_ => GoToPageAsync(Page + 1), () => Page < TotalPages);
        _lastPageCommand = GuardedCommand(_ => GoToPageAsync(TotalPages), () => Page < TotalPages);
        FirstPageCommand = _firstPageCommand;
        PrevPageCommand = _prevPageCommand;
        NextPageCommand = _nextPageCommand;
        LastPageCommand = _lastPageCommand;
        _goToPageCommand = GuardedCommand<object?>(
            (parameter, _) => parameter is int page ? GoToPageAsync(page) : Task.CompletedTask,
            parameter => parameter is int page && page >= 1 && page <= TotalPages && page != Page);
        GoToPageCommand = _goToPageCommand;
        OpenProfileCommand = GuardedCommand<StudentListRow>(OpenProfileAsync, _ => CanOpenProfile);
        _printCommand = GuardedCommand(ct => PrintAsync(ct), () => Total > 0);
        PrintCommand = _printCommand;
        _pdfPreviewCommand = GuardedCommand(PreviewPdfAsync, () => _documents is not null && Total > 0 && !IsBusy);
        PdfPreviewCommand = _pdfPreviewCommand;
        AgeRiskPdfPreviewCommand = GuardedCommand(
            ct => PreviewPdfDocumentAsync(includeAgeRisk: true, ct),
            () => _documents is not null && _ageRiskSnapshot is not null && Total > 0 && !IsBusy);
        _openImportCommand = GuardedCommand(
            ct => OpenImportCenterAsync(ct),
            () => !IsPilotMode || CanOpenPilotImportCenter);
        OpenImportCommand = _openImportCommand;
        _openRosterPreviewCommand = GuardedCommand(
            ct => OpenRosterPreviewAsync(ct),
            () => CanOpenPilotRosterPreviewOnly);
        OpenRosterPreviewCommand = _openRosterPreviewCommand;
        PilotImportAccess.Observe(_pilotSession, RefreshPilotImportCommands, PageToken);
        _deleteCommand = GuardedCommand(ct => DeleteSelectedAsync(ct), () => Selected is not null);
        DeleteCommand = _deleteCommand;
        ExportAgeRiskExcelCommand = GuardedCommand(
            ct => ExportAgeRiskExcelAsync(ct),
            () => _ageRiskExcel is not null && _ageRiskSnapshot is not null && Total > 0);
    }

    public bool IsPilotMode => _pilotSession is { IsPilotMode: true };
    private bool CanOpenProfile => !IsPilotMode
        || (_remoteProfile?.IsRemote == true
            && _pilotSession?.Bootstrap?.AllowedPages.Contains("student-profile-prototype", StringComparer.OrdinalIgnoreCase) == true);
    private bool CanOpenPilotImportCenter =>
        IsPilotMode
        && _navigation is not null
        && _pilotSession is { IsAuthenticated: true, Bootstrap: { } bootstrap }
        && PilotImportAccess.AllowsImport(bootstrap)
        && HasImportWriteCapability();
    private bool CanOpenPilotRosterPreview =>
        IsPilotMode
        && _navigation is not null
        && _pilotSession is { IsAuthenticated: true, Bootstrap: { } bootstrap }
        && HasPilotRosterPreviewAccess(bootstrap);
    // The contextual roster preview is exposed in the header only when it is the sole
    // available entry (server mode without a usable import center).
    private bool CanOpenPilotRosterPreviewOnly =>
        CanOpenPilotRosterPreview && !CanOpenPilotImportCenter;
    public bool ShowImport => !IsPilotMode || CanOpenPilotImportCenter;
    public bool ShowRosterPreviewFallback => CanOpenPilotRosterPreviewOnly;
    public bool SupportsDetailedFilters => _pilotSession is not null || !IsPilotMode;

    public ICommand LoadCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand SortCommand { get; }
    public ICommand FirstPageCommand { get; }
    public ICommand PrevPageCommand { get; }
    public ICommand NextPageCommand { get; }
    public ICommand LastPageCommand { get; }
    public ICommand GoToPageCommand { get; }
    public ICommand OpenProfileCommand { get; }
    public ICommand PrintCommand { get; }
    public ICommand PdfPreviewCommand { get; }
    public IAsyncRelayCommand AgeRiskPdfPreviewCommand { get; }
    public ICommand OpenImportCommand { get; }
    public ICommand OpenRosterPreviewCommand { get; }
    public ICommand DeleteCommand { get; }
    public RosterArchiveViewModel? ArchiveBrowser { get; }
    public ICommand ArchiveSelectedCommand { get; }
    public string ArchiveActionLabel => _localizer.GetString("RosterArchive_Action");
    public ICommand ExportAgeRiskExcelCommand { get; }
    public Func<string, string?>? SaveAgeRiskExcelPathPicker { get; set; }
    public object? NavigationParameter { get; private set; }

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value) && _optionsLoaded)
            {
                _loadCommand.Execute(null);
            }
        }
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedLevel = string.Empty;
    public string SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (SetProperty(ref _selectedLevel, value ?? string.Empty) && !_restoringFilters)
            {
                _canonicalLevelFilter = string.Equals(_selectedLevel, _canonicalLevelOption, StringComparison.Ordinal)
                    ? _selectedLevel.ToUpperInvariant()
                    : null;
                CascadeClasses();
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedClass = string.Empty;
    public string SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (SetProperty(ref _selectedClass, value ?? string.Empty))
            {
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedGender = string.Empty;
    public string SelectedGender
    {
        get => _selectedGender;
        set
        {
            if (SetProperty(ref _selectedGender, value ?? string.Empty))
            {
                TriggerAutoSearch();
            }
        }
    }

    private string _selectedAgeRisk = string.Empty;
    public string SelectedAgeRisk
    {
        get => _selectedAgeRisk;
        set
        {
            if (SetProperty(ref _selectedAgeRisk, value ?? string.Empty))
            {
                TriggerAutoSearch();
            }
        }
    }

    public IReadOnlyList<GenderOption> AgeRiskOptions =>
    [
        new(string.Empty, "الكل"),
        new("risk_or_critical", "خطر أو حرج"),
        new("risk", "خطر فقط"),
        new("critical", "حرج فقط"),
        new(
            "within_compulsory_at_risk",
            (_ageRiskSnapshot?.Policy.CompulsorySchoolingMaxAge
                ?? LevelAgePolicy.DefaultCompulsorySchoolingMaxAge)
                    == LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
                ? "ضمن السن الإلزامي وفي حالة خطر"
                : "ضمن الحد المبلّغ المضبوط وفي حالة خطر"),
    ];

    private IReadOnlyList<string> _levels = [];
    public IReadOnlyList<string> Levels
    {
        get => _levels;
        private set => SetProperty(ref _levels, value);
    }

    private IReadOnlyList<string> _classes = [];
    public IReadOnlyList<string> Classes
    {
        get => _classes;
        private set => SetProperty(ref _classes, value);
    }

    public IReadOnlyList<GenderOption> GenderOptions { get; } =
    [
        new GenderOption(string.Empty, "كل الأجناس"),
        new GenderOption(StudentGender.MaleFilter, "ذكر"),
        new GenderOption(StudentGender.FemaleFilter, "أنثى"),
    ];

    private string? _sortColumn;
    public string? SortColumn
    {
        get => _sortColumn;
        private set => SetProperty(ref _sortColumn, value);
    }

    private bool _sortDescending;
    public bool SortDescending
    {
        get => _sortDescending;
        private set => SetProperty(ref _sortDescending, value);
    }

    private IReadOnlyList<StudentListRow> _rows = [];
    public IReadOnlyList<StudentListRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    private int _total;
    public int Total { get => _total; private set => SetProperty(ref _total, value); }

    private int _page = 1;
    public int Page { get => _page; private set => SetProperty(ref _page, value); }

    private int _totalPages = 1;
    public int TotalPages { get => _totalPages; private set => SetProperty(ref _totalPages, value); }

    public int PageSize { get; set; } = ListPageSize;

    private IReadOnlyList<PageNumberItem> _pageNumbers = [];
    public IReadOnlyList<PageNumberItem> PageNumbers
    {
        get => _pageNumbers;
        private set => SetProperty(ref _pageNumbers, value);
    }

    private string _rangeText = string.Empty;
    public string RangeText
    {
        get => _rangeText;
        private set => SetProperty(ref _rangeText, value);
    }

    private bool _hasRows;
    public bool HasRows
    {
        get => _hasRows;
        private set => SetProperty(ref _hasRows, value);
    }

    private bool _isEmpty;
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    private StudentListRow? _selected;
    public StudentListRow? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                _deleteCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private string _feedbackMessage = string.Empty;
    public string FeedbackMessage
    {
        get => _feedbackMessage;
        private set => SetProperty(ref _feedbackMessage, value);
    }

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    private StudentProfileViewModel? _openedProfile;
    public StudentProfileViewModel? OpenedProfile
    {
        get => _openedProfile;
        private set => SetProperty(ref _openedProfile, value);
    }

    public bool HasActiveSearch =>
        SearchText.Trim().Length > 0 || SelectedLevel.Length > 0 ||
        SelectedClass.Length > 0 || SelectedGender.Length > 0
        || SelectedAgeRisk.Length > 0 || _canonicalLevelFilter is not null;

    /// <summary>Called by the shell each time the page is shown.</summary>
    public Task ActivateAsync(CancellationToken ct = default) =>
        IsBusy ? Task.CompletedTask : LoadAsync(ct);

    public void SetNavigationParameter(object? parameter)
    {
        NavigationParameter = parameter;
        if (parameter is StudentsListNavigationRequest or StudentArchiveReviewRequest && _optionsLoaded)
        {
            _loadCommand.Execute(null);
        }
    }

    /// <summary>Cancels a pending debounced search. The shell disposes pages on navigation.</summary>
    public override void Dispose()
    {
        _loadGeneration++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _searchDebouncer.Dispose();
        ArchiveBrowser?.Dispose();
        CloseProfile();
        base.Dispose();
    }

    /// <summary>Initial load: restores persisted filters, loads the roster, renders page 1.</summary>
    public async Task LoadAsync(CancellationToken ct = default)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = _loadCts.Token;
        int myGen = ++_loadGeneration;
        IDisposable busy = BeginBusy();
        try
        {
            if (NavigationParameter is StudentArchiveReviewRequest review)
            {
                NavigationParameter = null;
                await OpenArchiveReviewAsync(review, loadToken);
            }
            StudentsListNavigationRequest? request = NavigationParameter as StudentsListNavigationRequest;
            if (request?.CycleCode is { Length: > 0 } cycle
                && !string.Equals(cycle, AccessPolicy.RequireCycle(_actor.Current), StringComparison.Ordinal))
            {
                NavigationParameter = null;
                throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
            }

            if (request is null && !_navigationFiltersApplied && _yearProvider is not null)
            {
                string activeYear = await _yearProvider.GetActiveAsync(loadToken).ConfigureAwait(true) ?? string.Empty;
                if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
                {
                    return;
                }

                SetProperty(ref _schoolYear, activeYear, nameof(SchoolYear));
            }

            if (request is null && !_navigationFiltersApplied)
            {
                RestoreFilters();
            }

            if (!string.IsNullOrWhiteSpace(request?.SchoolYear))
            {
                SetProperty(ref _schoolYear, request.SchoolYear.Trim(), nameof(SchoolYear));
            }
            if (ArchiveBrowser?.IsShowingArchived == true)
            {
                await ArchiveBrowser.RefreshAsync(loadToken);
            }

            if (request is not null)
            {
                ApplyNavigationRequest(request);
            }

            // The production list service returns one database page. Doubles that
            // only implement the full-roster load get null and keep the path below.
            string requestedYear = SchoolYear;
            StudentListPageRequest pageRequest = CurrentPageRequest(requestedYear, page: 1);
            StudentListBoundedPage? bounded = await ReadPageWithValidFiltersAsync(pageRequest, loadToken)
                .ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            if (bounded is not null)
            {
                PublishBounded(bounded, requestedYear, persist: false);
                StartVisibleAgeRiskLoad(bounded, requestedYear, myGen, loadToken);
                return;
            }

            // Microsoft.Data.Sqlite "async" calls run synchronously, so the
            // load runs on the thread pool to keep the UI responsive; the
            // continuation returns to the UI thread before any bound state changes.
            // Candidate 07: one scoped application load returns the roster rows,
            // the derived levels, and the initial filter options together, so a
            // refresh performs exactly one roster read and one derived-level read.
            // Filter options merge the sections-table level derivation (Step 3);
            // building them from the stored students.level alone leaves the level
            // filter empty whenever that column is blank.
            string year = SchoolYear;
            (List<StudentDto> roster, StudentListFilterOptions options,
                AgeRiskCohortSnapshot? loadedAgeRisk) = await Task.Run(async () =>
            {
                StudentListLoad load = await _listQueries.LoadListAsync(year, loadToken)
                    .ConfigureAwait(false);
                AgeRiskCohortSnapshot? ageRisk = _ageRisk is null
                    ? null
                    : await _ageRisk.BuildAsync(year, loadToken).ConfigureAwait(false);
                return (load.Roster.ToList(), load.Options, ageRisk);
            }, loadToken).ConfigureAwait(true);
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            _boundedPages = false;
            _sectionLevels = null;
            _roster = roster;
            _loadedSchoolYear = year;
            _sectionToLevel = options.SectionToLevel;
            _derivedLevels = options.DerivedLevels;
            AgeRiskCohortSnapshot? ageRisk = loadedAgeRisk;
            _ageRiskSnapshot = ageRisk;
            OnPropertyChanged(nameof(AgeRiskOptions));
            _ageEvaluations = ageRisk?.ByStudentCode
                ?? new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal);
            if (request is not null)
            {
                ApplyNavigationRequest(request);
            }

            UpdateLevelOptions(options.Levels);
            _optionsLoaded = true;
            ErrorMessage = null;
            ApplyView(resetPage: true, persist: false);
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (loadToken.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            ShowLoadFailure(ex);
        }
        finally
        {
            busy.Dispose();
            RefreshDerivedFlags();
        }
    }

    public Task SearchNowAsync(CancellationToken ct = default)
    {
        _searchDebouncer.Cancel();
        if (!_optionsLoaded)
        {
            return LoadAsync(ct);
        }

        return RefreshViewAsync(resetPage: true, persist: true, ct);
    }

    public Task ClearFiltersAsync(CancellationToken ct = default)
    {
        _searchDebouncer.Cancel();
        _restoringFilters = true;
        try
        {
            SearchText = string.Empty;
            SelectedLevel = string.Empty;
            SelectedClass = string.Empty;
            SelectedGender = string.Empty;
            SelectedAgeRisk = string.Empty;
            _canonicalLevelFilter = null;
            _navigationFiltersApplied = false;
            SortColumn = null;
            SortDescending = false;
            CascadeClasses();
        }
        finally
        {
            _restoringFilters = false;
        }

        if (!_optionsLoaded)
        {
            return LoadAsync(ct);
        }

        return RefreshViewAsync(resetPage: true, persist: true, ct);
    }

    private Task OpenProfileAsync(StudentListRow? row, CancellationToken ct) => row is null
        ? Task.CompletedTask
        : OpenStudentProfileAsync(row.Student.Code, row.Student.FullName, _loadedSchoolYear ?? SchoolYear, false, ct);

    private Task OpenArchivedStudentAsync(RosterArchiveCandidate row, CancellationToken ct) =>
        OpenStudentProfileAsync(row.Identifier, row.DisplayName, row.SchoolYear, true, ct);

    private async Task OpenArchiveReviewAsync(StudentArchiveReviewRequest review, CancellationToken ct)
    {
        if (_archive is null)
        {
            return;
        }

        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        RosterArchivePage page = await _archive.ListStudentsAsync(review.SchoolYear, cycle, RosterListScope.Archived, ct);
        if (page.Rows.FirstOrDefault(row => row.Id == review.StudentId) is { } match)
        {
            await OpenArchivedStudentAsync(match, ct);
        }
        else
        {
            _prompts.Toast(_localizer.GetString("RosterArchive_ReviewUnavailable"), isError: true);
        }
    }

    private async Task OpenStudentProfileAsync(string? code, string name, string schoolYear, bool archived, CancellationToken ct)
    {
        if (!CanOpenProfile || (IsPilotMode && archived) || OpenedProfile is not null || string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        StudentProfileViewModel profile = _createProfile();
        profile.PropertyChanged += OnProfilePropertyChanged;
        try
        {
            Task loading = profile.LoadFromRosterAsync(
                code, name, schoolYear, archived, ReturnToRosterAsync, ct);
            OpenedProfile = profile;
            await loading.ConfigureAwait(true);
        }
        catch
        {
            if (ReferenceEquals(OpenedProfile, profile))
            {
                CloseProfile();
            }
            throw;
        }
    }

    private async Task ArchiveStudentAsync(StudentListRow row, CancellationToken ct)
    {
        if (_archive is null)
        {
            return;
        }

        StudentDto student = row.Student;
        string message = _localizer.GetString("RosterArchive_Confirm", student.FullName, student.SchoolYear);
        if (!await _prompts.ConfirmAsync(ArchiveActionLabel, message, ct))
        {
            return;
        }

        var request = new RosterArchiveRequest(student.Id, student.SchoolYear, student.CycleCode, student.UpdatedAt);
        RosterArchiveResult archived = await _archive.ArchiveStudentAsync(request, ct);
        bool success = archived.Status is RosterArchiveStatus.Archived or RosterArchiveStatus.AlreadyArchived;
        _prompts.Toast(archived.Message, isError: !success);
        if (success)
        {
            await LoadAsync(ct);
        }
    }

    private async Task ReturnToRosterAsync(CancellationToken ct)
    {
        StudentProfileViewModel? profile = OpenedProfile;
        if (IsDirty && (_navigation is null || !await _navigation.CanLeaveAsync(ct).ConfigureAwait(true)))
        {
            return;
        }
        if (ReferenceEquals(OpenedProfile, profile))
        {
            CloseProfile();
        }
    }

    private void CloseProfile()
    {
        if (OpenedProfile is { } profile)
        {
            profile.PropertyChanged -= OnProfilePropertyChanged;
            OpenedProfile = null;
            IsDirty = false;
            profile.Dispose();
        }
    }

    private void OnProfilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsDirty) && sender is StudentProfileViewModel profile)
        {
            IsDirty = profile.IsDirty;
        }
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    public async Task PrintAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            StudentListDocumentSnapshot? snapshot = await PrepareDocumentSnapshotAsync(
                DocumentOutputTarget.Print, ct).ConfigureAwait(true);
            if (snapshot is null)
            {
                return;
            }

            await _printer.PrintAsync(snapshot.ToPrintRequest(), ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(ex);
        }
    }

    public Task PreviewPdfAsync(CancellationToken ct = default) =>
        PreviewPdfDocumentAsync(includeAgeRisk: false, ct);

    private async Task PreviewPdfDocumentAsync(bool includeAgeRisk, CancellationToken ct)
    {
        if (_documents is null)
        {
            return;
        }

        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        StudentListDocumentSnapshot? snapshot = await PrepareDocumentSnapshotAsync(
            DocumentOutputTarget.Pdf, admission.Token).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }

        if (includeAgeRisk && snapshot.AgeRiskRows.IsEmpty)
        {
            return;
        }

        ISealToggleablePdfDocument document;
        PdfInputSize inputSize;
        if (includeAgeRisk)
        {
            AgeRiskListPdfDocument ageRiskDocument = snapshot.ToAgeRiskPdfDocument();
            document = ageRiskDocument;
            inputSize = ageRiskDocument.InputSize;
        }
        else
        {
            StudentListPdfDocument studentDocument = snapshot.ToPdfDocument();
            document = studentDocument;
            inputSize = studentDocument.InputSize;
        }

        PreviewAdmission result = await _documents.TryOpenPreviewAsync(
            new(document.Metadata, document, inputSize),
            admission.Token).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);
    }

    private Task<StudentListDocumentSnapshot?> PrepareDocumentSnapshotAsync(
        DocumentOutputTarget target, CancellationToken ct) =>
        DocumentSnapshotFactory.PrepareAsync(target, new DocumentSnapshotPreparation<StudentListDocumentSnapshot>
        {
            ResolveSelectionAsync = EnsureSelectionFreshAsync,
            CaptureSelection = CaptureDocumentSnapshot,
            IdentityStore = _identityStore,
            // Tenant pin (wave-3 batch 08): refuse a preparation that
            // straddles a school switch instead of mixing letterheads.
            CurrentSchool = () => _pilotSession?.School,
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
            OnEmpty = () => _prompts.Toast(target == DocumentOutputTarget.Print
                ? "لا توجد بيانات للطباعة" : "لا توجد بيانات للمعاينة", isError: true),
        }, ct);

    private async Task EnsureSelectionFreshAsync(CancellationToken ct)
    {
        if (!_optionsLoaded || _hasPendingSearch)
        {
            await SearchNowAsync(ct).ConfigureAwait(true);
        }

        if (!_boundedPages)
        {
            return;
        }

        string year = _loadedSchoolYear ?? SchoolYear;
        StudentListPageRequest pageRequest = CurrentPageRequest(year);
        int generation = _loadGeneration;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = operation.Token;
        StudentListMatchSet? matches = await Task.Run(
            () => _databaseLifecycle is null
                ? _listQueries.TryListMatchesAsync(pageRequest, token)
                : _databaseLifecycle.RunSharedAsync(
                    readToken => _listQueries.TryListMatchesAsync(pageRequest, readToken), token),
            token).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        if (generation != _loadGeneration || pageRequest != CurrentPageRequest(_loadedSchoolYear ?? SchoolYear))
        {
            throw new OperationCanceledException();
        }

        if (matches is null)
        {
            return;
        }

        _documentRows = matches.Rows.ToList();
        _documentEvaluations = matches.Evaluations;
        _documentPolicy = matches.Policy ?? _ageRiskSnapshot?.Policy;
    }

    private StudentListDocumentSnapshot CaptureDocumentSnapshot() =>
        StudentListDocumentSnapshot.Capture(new StudentListDocumentSelection
        {
            Rows = _documentRows ?? _filtered,
            DocumentSchoolYear = _loadedSchoolYear ?? SchoolYear,
            SelectedClass = SelectedClass,
            SelectedLevel = _canonicalLevelFilter ?? SelectedLevel,
            SelectedGender = SelectedGender,
            SearchText = SearchText,
            SortColumn = SortColumn,
            SortDescending = SortDescending,
            AgeRiskFilter = AgeRiskOptions.FirstOrDefault(option => option.Value == SelectedAgeRisk)?.Label
                ?? string.Empty,
            AgeEvaluations = _documentEvaluations ?? _ageEvaluations,
            Policy = _documentPolicy ?? _ageRiskSnapshot?.Policy,
        },
            _clock.GetLocalNow(), ShowSeal);

    /// <summary>Strict header import entry: only ever opens the import center
    /// (<c>settings-imports</c> / <see cref="ImportKind.MassarStudents"/>). In server mode it
    /// requires the import center to be supported and allowed with ImportWrite; it never
    /// falls back to the roster preview (see <see cref="OpenRosterPreviewAsync"/>).</summary>
    public async Task OpenImportCenterAsync(CancellationToken ct = default)
    {
        if (_navigation is null)
        {
            return;
        }

        if (IsPilotMode && !CanOpenPilotImportCenter)
        {
            return;
        }

        PersistFilters();
        await _navigation.NavigateAsync("settings-imports", ImportKind.MassarStudents, ct).ConfigureAwait(true);
    }

    /// <summary>Independent roster-preview-only fallback for server mode when the import
    /// center itself is unavailable but the contextual Massar preview is allowed. The header
    /// shows it (“معاينة ملف مسار”) only when this is the sole available entry.</summary>
    public async Task OpenRosterPreviewAsync(CancellationToken ct = default)
    {
        if (_navigation is null || !CanOpenPilotRosterPreview)
        {
            return;
        }

        PersistFilters();
        await _navigation.NavigateAsync("students-roster-preview", ct).ConfigureAwait(true);
    }

    private bool HasImportWriteCapability()
    {
        try
        {
            return AccessPolicy.IsAllowed(_actor.Current, Capability.ImportWrite);
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }

    private bool HasPilotRosterPreviewAccess(Contracts.SettingsBootstrapResponse bootstrap)
    {
        if (!PilotPageAccessStore.AllowsRosterPreview(bootstrap))
        {
            return false;
        }

        return HasImportWriteCapability();
    }

    private void RefreshPilotImportCommands()
    {
        _openImportCommand.NotifyCanExecuteChanged();
        _openRosterPreviewCommand.NotifyCanExecuteChanged();
        (OpenProfileCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowImport));
        OnPropertyChanged(nameof(ShowRosterPreviewFallback));
    }

    public async Task DeleteSelectedAsync(CancellationToken ct = default)
    {
        StudentDto? student = Selected?.Student;
        if (student is null)
        {
            return;
        }

        string confirmMessage = $"سيتم حذف التلميذ {student.FullName} ({student.Code}). يمكن استرجاعه لاحقاً.";
        bool ok = _messages is not null
            ? (await _messages.ConfirmAsync(new ConfirmRequest(
                "تأكيد حذف التلميذ",
                confirmMessage,
                ConfirmType.Danger,
                ConfirmText: "حذف التلميذ"), ct)).Confirmed
            : await _prompts.ConfirmAsync("تأكيد الحذف", confirmMessage, ct);
        if (!ok)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            var (success, error, deleted) = await _commands.DeleteAsync(student.Id, ct);
            if (!success || deleted == 0)
            {
                _prompts.Toast(error ?? "لم يتم الحذف", isError: true);
            }
            else
            {
                _prompts.Toast("تم حذف التلميذ");
                await LoadAsync(ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportError(ex);
        }
    }

    private Task GoToPageAsync(int page)
    {
        Page = Math.Max(1, Math.Min(page, TotalPages));
        return RefreshViewAsync(resetPage: false, persist: false, CancellationToken.None);
    }

    private Task ApplySort(string? column)
    {
        if (string.IsNullOrEmpty(column) || !StudentListSortColumns.IsSortable(column))
        {
            return Task.CompletedTask;
        }

        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortColumn = column;
            SortDescending = false;
        }

        return RefreshViewAsync(resetPage: false, persist: false, CancellationToken.None);
    }

    /// <summary>Legacy renderStudents(): filter → sort → slice, all client-side.</summary>
    private void ApplyView(bool resetPage, bool persist)
    {
        _hasPendingSearch = false;
        string rawLevelFilter = _canonicalLevelFilter is null
            ? SelectedLevel
            : string.Empty;
        _filtered = StudentListFiltering.Sort(
            StudentListFiltering.Apply(
                _roster, SearchText, rawLevelFilter, SelectedClass, SelectedGender,
                _sectionToLevel, _derivedLevels),
            SortColumn,
            SortDescending);
        if (_canonicalLevelFilter is not null)
        {
            _filtered = _filtered.Where(MatchesCanonicalLevel).ToList();
        }
        if (SelectedAgeRisk.Length > 0)
        {
            _filtered = _filtered.Where(row =>
                _ageEvaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation)
                && StudentAgeRiskFilter.Matches(evaluation, SelectedAgeRisk)).ToList();
        }

        _documentRows = null;
        _documentEvaluations = null;
        _documentPolicy = null;
        PagedResult<StudentDto> paged = StudentListFiltering.Page(_filtered, resetPage ? 1 : Page, PageSize);
        WritePage(paged.Rows, paged.Total, paged.Page, paged.PageSize, paged.TotalPages, persist);
    }

    private Task RefreshViewAsync(bool resetPage, bool persist, CancellationToken ct)
    {
        if (_boundedPages)
        {
            return RefreshBoundedAsync(resetPage, persist, ct);
        }

        ApplyView(resetPage, persist);
        return Task.CompletedTask;
    }

    private async Task RefreshBoundedAsync(bool resetPage, bool persist, CancellationToken ct)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _loadCts.Token;
        int myGen = ++_loadGeneration;
        _hasPendingSearch = false;
        try
        {
            string year = _loadedSchoolYear ?? SchoolYear;
            StudentListPageRequest pageRequest = CurrentPageRequest(year, resetPage ? 1 : Page);
            StudentListBoundedPage? page = await ReadPageWithValidFiltersAsync(pageRequest, token)
                .ConfigureAwait(true);
            if (token.IsCancellationRequested || myGen != _loadGeneration || page is null)
            {
                return;
            }

            PublishBounded(page, year, persist);
            StartVisibleAgeRiskLoad(page, year, myGen, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (token.IsCancellationRequested || myGen != _loadGeneration)
            {
                return;
            }

            ShowLoadFailure(ex);
        }
    }

    private Task<StudentListBoundedPage?> ReadPageWithValidFiltersAsync(
        StudentListPageRequest request, CancellationToken ct) =>
        Task.Run(async () =>
        {
            async Task<StudentListBoundedPage?> ReadAsync(CancellationToken token)
            {
                StudentListBoundedPage? page =
                    await _listQueries.TryQueryBoundedPageAsync(request, token).ConfigureAwait(false);
                if (page is null || (request.Level.Length == 0 && request.ClassName.Length == 0))
                {
                    return page;
                }

                string level = page.Options.Levels.Contains(request.Level) ? request.Level : string.Empty;
                IReadOnlyList<string> classes = request.CanonicalLevel is null && page.Options.SectionLevels is not null
                    ? StudentListChoices.ClassesFor(page.Options.SectionLevels, level)
                    : page.Options.Classes;
                string section = classes.Contains(request.ClassName) ? request.ClassName : string.Empty;
                if (level == request.Level && section == request.ClassName)
                {
                    return page;
                }

                return await _listQueries.TryQueryBoundedPageAsync(
                    request with { Level = level, ClassName = section }, token).ConfigureAwait(false);
            }

            return _databaseLifecycle is null
                ? await ReadAsync(ct).ConfigureAwait(false)
                : await _databaseLifecycle.RunSharedAsync(ReadAsync, ct).ConfigureAwait(false);
        }, ct);

    private void PublishBounded(StudentListBoundedPage page, string year, bool persist)
    {
        _boundedPages = true;
        _roster = [];
        _filtered = page.Rows.ToList();
        _documentRows = null;
        _documentEvaluations = null;
        _documentPolicy = null;
        _loadedSchoolYear = year;
        _sectionToLevel = page.Options.SectionToLevel;
        _derivedLevels = page.Options.DerivedLevels;
        _sectionLevels = page.Options.SectionLevels;
        _boundedClasses = page.Options.Classes;
        ApplyPageAgeRisk(page.Rows, year, page.CycleCode, page.AgeEvaluations, page.Policy);
        UpdateLevelOptions(page.Options.Levels);
        _optionsLoaded = true;
        _hasPendingSearch = false;
        ErrorMessage = null;
        WritePage(page.Rows, page.Total, page.Page, page.PageSize, page.TotalPages, persist);
    }

    private void ApplyPageAgeRisk(
        IReadOnlyList<StudentDto> rows, string year, string cycle,
        IReadOnlyDictionary<string, StudentAgeEvaluation> evaluations, LevelAgePolicy? policy)
    {
        _ageEvaluations = evaluations;
        if (policy is null)
        {
            _ageRiskSnapshot = null;
        }
        else
        {
            AgeRiskStudent[] annotated = rows
                .Where(row => evaluations.ContainsKey(row.Code))
                .Select(row => new AgeRiskStudent(ToStudent(row), evaluations[row.Code]))
                .ToArray();
            _ageRiskSnapshot = new AgeRiskCohortSnapshot(
                year,
                cycle,
                policy,
                [],
                evaluations,
                [],
                [],
                new Dictionary<string, IReadOnlyList<AgeRiskBucket>>(StringComparer.OrdinalIgnoreCase),
                annotated);
        }

        OnPropertyChanged(nameof(AgeRiskOptions));
    }

    private void StartVisibleAgeRiskLoad(
        StudentListBoundedPage page, string year, int generation, CancellationToken ct)
    {
        if (_ageRisk is not null && page.Policy is null && page.Rows.Count > 0)
        {
            _ = LoadVisibleAgeRiskAsync(_ageRisk, page, year, generation, ct);
        }
    }

    private async Task LoadVisibleAgeRiskAsync(
        IStudentAgeRiskQueryService ageRisk, StudentListBoundedPage page,
        string year, int generation, CancellationToken ct)
    {
        try
        {
            Task<AgeRiskVisibleAnnotation> pending;
            // An annotation can outlive navigation activation. Take its own
            // shared lease instead of inheriting the activation's ambient lease.
            using (ExecutionContext.SuppressFlow())
            {
                pending = Task.Run(() => _databaseLifecycle is null
                    ? ageRisk.AnnotateAsync(year, page.Rows, ct)
                    : _databaseLifecycle.RunSharedAsync(
                        token => ageRisk.AnnotateAsync(year, page.Rows, token), ct), ct);
            }

            AgeRiskVisibleAnnotation annotation = await pending.ConfigureAwait(true);
            if (ct.IsCancellationRequested || generation != _loadGeneration
                || !string.Equals(annotation.CycleCode, page.CycleCode, StringComparison.Ordinal))
            {
                return;
            }

            long? selectedId = Selected?.Student.Id;
            ApplyPageAgeRisk(page.Rows, year, page.CycleCode, annotation.ByStudentCode, annotation.Policy);
            WritePage(page.Rows, page.Total, page.Page, page.PageSize, page.TotalPages, persist: false);
            if (selectedId is not null)
            {
                Selected = Rows.FirstOrDefault(row => row.Student.Id == selectedId);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested && generation == _loadGeneration)
            {
                ReportError(ex);
            }
        }
    }

    private void WritePage(
        IReadOnlyList<StudentDto> pageRows,
        int total,
        int page,
        int pageSize,
        int totalPages,
        bool persist)
    {
        Total = total;
        Page = page;
        TotalPages = totalPages;
        Rows = pageRows
            .Select((row, index) => new StudentListRow(
                (page - 1) * pageSize + index + 1,
                row,
                StudentListFiltering.EffectiveLevel(row, _sectionToLevel, _derivedLevels),
                _ageEvaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation)
                    ? evaluation
                    : null,
                _ageRiskSnapshot?.Policy.CompulsorySchoolingMaxAge
                    ?? LevelAgePolicy.DefaultCompulsorySchoolingMaxAge))
            .ToList();
        PageNumbers = BuildPageNumbers(page, totalPages);
        RangeText = total == 0
            ? "0 من 0"
            : $"{(page - 1) * pageSize + 1}-{Math.Min(page * pageSize, total)} من {total}";
        FeedbackMessage = $"تم عرض {total} تلميذ(ة).";
        if (Selected is not null && Rows.All(row => row.Student.Id != Selected.Student.Id))
        {
            Selected = null;
        }

        if (persist)
        {
            PersistFilters();
        }

        RefreshDerivedFlags();
        RefreshCommands();
    }

    private void ShowLoadFailure(Exception ex)
    {
        UserError error = DescribeError(ex);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return;
        }

        _roster = [];
        _filtered = [];
        _hasPendingSearch = false;
        Rows = [];
        Total = 0;
        Page = 1;
        TotalPages = 1;
        PageNumbers = [];
        RangeText = string.Empty;
        ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
            ? error.Message
            : "تعذر جلب بيانات التلاميذ. حاول مرة أخرى." + error.ReferenceSuffix;
        FeedbackMessage = "تعذر جلب بيانات التلاميذ.";
        _prompts.Toast("حدث خطأ أثناء جلب البيانات" + error.ReferenceSuffix, isError: true);
        RefreshDerivedFlags();
        RefreshCommands();
    }

    private StudentListPageRequest CurrentPageRequest(string year, int? page = null) =>
        new(
            year,
            SearchText,
            _canonicalLevelFilter is null ? SelectedLevel : string.Empty,
            SelectedClass,
            SelectedGender,
            SortColumn,
            SortDescending,
            page ?? Page,
            PageSize <= 0 ? ListPageSize : PageSize,
            _canonicalLevelFilter,
            SelectedAgeRisk);

    private static Student ToStudent(StudentDto dto)
    {
        StudentStatus status;
        try
        {
            status = StudentStatusCodes.Parse(dto.Status);
        }
        catch (StudentValidationException)
        {
            status = StudentStatus.Inactive;
        }

        DateOnly? birthDate = DateOnly.TryParseExact(
            dto.BirthDate,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out DateOnly parsed)
            ? parsed
            : null;
        return new Student
        {
            Id = dto.Id > int.MaxValue ? 0 : (int)dto.Id,
            Code = dto.Code,
            FullName = dto.FullName,
            FamilyName = dto.FamilyName,
            BirthDate = birthDate,
            Gender = dto.Gender,
            Section = dto.Section,
            Level = dto.Level,
            SchoolYear = dto.SchoolYear,
            CycleCode = dto.CycleCode,
            Status = status,
            UpdatedAt = dto.UpdatedAt ?? default,
        };
    }

    private void RefreshDerivedFlags()
    {
        HasRows = Total > 0;
        IsEmpty = Total == 0 && !IsBusy && string.IsNullOrEmpty(ErrorMessage);
    }

    private static List<PageNumberItem> BuildPageNumbers(int page, int totalPages)
    {
        if (totalPages <= 1)
        {
            return [];
        }

        const int window = 7;
        int start = Math.Max(1, Math.Min(page - window / 2, totalPages - window + 1));
        int end = Math.Min(totalPages, start + window - 1);
        List<PageNumberItem> items = [];
        for (int number = start; number <= end; number++)
        {
            items.Add(new PageNumberItem(number, number == page));
        }

        return items;
    }

    private void UpdateLevelOptions(IReadOnlyList<string> availableLevels)
    {
        List<string> options = WithAllOption(availableLevels);
        _canonicalLevelOption = null;
        if (_canonicalLevelFilter is { } canonical)
        {
            _canonicalLevelOption = options.FirstOrDefault(level =>
                string.Equals(level, canonical, StringComparison.OrdinalIgnoreCase));
            if (_canonicalLevelOption is null)
            {
                options.Add(canonical);
                _canonicalLevelOption = canonical;
            }
        }

        string selectedLevel = _canonicalLevelOption
            ?? (options.Contains(SelectedLevel) ? SelectedLevel : string.Empty);
        PublishLevelOptions(options, selectedLevel);
    }

    private void PublishLevelOptions(List<string> options, string selectedLevel)
    {
        _restoringFilters = true;
        try
        {
            if (!Levels.SequenceEqual(options, StringComparer.Ordinal))
            {
                Levels = options;
            }
            _selectedLevel = selectedLevel;
            OnPropertyChanged(nameof(SelectedLevel));
            CascadeClasses();
        }
        finally
        {
            _restoringFilters = false;
        }
    }

    private bool MatchesCanonicalLevel(StudentDto row) =>
        _ageEvaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation)
        && string.Equals(evaluation.CanonicalLevelKey, _canonicalLevelFilter, StringComparison.OrdinalIgnoreCase);

    private void CascadeClasses()
    {
        string selectedClass = SelectedClass;
        IReadOnlyList<string> classes;
        if (_boundedPages && _canonicalLevelFilter is not null)
        {
            classes = _boundedClasses;
        }
        else if (_boundedPages && _sectionLevels is not null)
        {
            classes = StudentListChoices.ClassesFor(_sectionLevels, SelectedLevel);
        }
        else
        {
            IEnumerable<StudentDto> scoped = _canonicalLevelFilter is null
                ? _roster
                : _roster.Where(MatchesCanonicalLevel);
            classes = StudentListFiltering.DistinctClasses(
                scoped, _canonicalLevelFilter is null ? SelectedLevel : string.Empty,
                _sectionToLevel, _derivedLevels);
        }

        Classes = WithAllOption(classes);
        SelectedClass = Classes.Contains(selectedClass) ? selectedClass : string.Empty;
    }

    private static List<string> WithAllOption(IReadOnlyList<string> values)
    {
        List<string> options = new(values.Count + 1) { string.Empty };
        options.AddRange(values);
        return options;
    }

    private void TriggerAutoSearch()
    {
        if (_restoringFilters || !_optionsLoaded)
        {
            return;
        }

        _hasPendingSearch = true;
        _searchDebouncer.Debounce(ct => RefreshViewAsync(resetPage: true, persist: true, ct));
    }

    private void RestoreFilters()
    {
        _restoringFilters = true;
        try
        {
            StudentListFilterState saved = _filterStore.Load();
            SearchText = saved.Query;
            SelectedLevel = saved.Level;
            SelectedClass = saved.Class;
            SelectedGender = saved.Gender;
            SelectedAgeRisk = saved.AgeRisk;
            _canonicalLevelFilter = saved.CanonicalLevel;
        }
        finally
        {
            _restoringFilters = false;
        }
    }

    private void PersistFilters() =>
        _filterStore.Save(new StudentListFilterState(
            SearchText, SelectedLevel, SelectedClass, SelectedGender, SelectedAgeRisk, _canonicalLevelFilter));

    private void ApplyNavigationRequest(StudentsListNavigationRequest request)
    {
        _restoringFilters = true;
        try
        {
            SearchText = string.Empty;
            SelectedLevel = string.Empty;
            SelectedClass = string.Empty;
            SelectedGender = string.Empty;
            SelectedAgeRisk = request.AgeRiskFilter?.Trim() ?? string.Empty;
            _canonicalLevelFilter = string.IsNullOrWhiteSpace(request.CanonicalLevelKey)
                ? null
                : request.CanonicalLevelKey.Trim();
            _navigationFiltersApplied = true;
            NavigationParameter = null;
        }
        finally
        {
            _restoringFilters = false;
        }
    }

    private async Task ExportAgeRiskExcelAsync(CancellationToken ct)
    {
        await EnsureSelectionFreshAsync(ct).ConfigureAwait(true);
        if (_ageRiskExcel is null || _ageRiskSnapshot is null || _filtered.Count == 0)
        {
            return;
        }

        string defaultName = $"age-risk_{(_loadedSchoolYear ?? SchoolYear).Replace('/', '-')}.xlsx";
        string? path = SaveAgeRiskExcelPathPicker is { } pickPath
            ? pickPath(defaultName)
            : PickExcelPath(defaultName);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        IReadOnlyList<StudentDto> exportRows = _documentRows ?? _filtered;
        IReadOnlyDictionary<string, StudentAgeEvaluation> exportEvaluations =
            _documentEvaluations ?? _ageEvaluations;
        Dictionary<string, AgeRiskStudent> available = _documentRows is null
            ? _ageRiskSnapshot.Students.ToDictionary(row => row.Student.Code, StringComparer.Ordinal)
            : [];
        IReadOnlyList<AgeRiskStudent> visible = exportRows
            .Select(dto => _documentRows is null && available.TryGetValue(dto.Code, out AgeRiskStudent? row)
                ? row
                : exportEvaluations.TryGetValue(dto.Code, out StudentAgeEvaluation? evaluation)
                    ? new AgeRiskStudent(ToStudent(dto), evaluation)
                    : AgeRiskReportText.FromUnevaluatedRosterRow(dto))
            .ToArray();
        var request = new AgeRiskExportRequest(
            _loadedSchoolYear ?? SchoolYear,
            _ageRiskSnapshot.CycleCode,
            _ageRiskSnapshot.CycleCode,
            CurrentAgeRiskFilters(),
            _ageRiskSnapshot.Policy,
            visible,
            path);
        await Task.Run(() => _ageRiskExcel.ExportAsync(request, ct), ct).ConfigureAwait(true);
        _prompts.Toast("تم تصدير لائحة مؤشرات السن والتكرار بصيغة Excel.");
    }

    private static string? PickExcelPath(string defaultName)
    {
        var dialog = new SaveFileDialog
        {
            FileName = defaultName,
            DefaultExt = ".xlsx",
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private Dictionary<string, string> CurrentAgeRiskFilters()
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        string level = _canonicalLevelFilter ?? SelectedLevel;
        if (!string.IsNullOrWhiteSpace(level))
        {
            filters["المستوى"] = level;
        }
        if (!string.IsNullOrWhiteSpace(SelectedClass))
        {
            filters["القسم"] = SelectedClass;
        }
        if (!string.IsNullOrWhiteSpace(SelectedGender))
        {
            filters["الجنس"] = SelectedGender;
        }
        if (!string.IsNullOrWhiteSpace(SelectedAgeRisk))
        {
            filters["خطر السن / التكرار"] =
                AgeRiskOptions.FirstOrDefault(option => option.Value == SelectedAgeRisk)?.Label
                ?? SelectedAgeRisk;
        }
        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            filters["البحث"] = SearchText;
        }

        return filters;
    }

    private void RefreshCommands()
    {
        _firstPageCommand.NotifyCanExecuteChanged();
        _prevPageCommand.NotifyCanExecuteChanged();
        _nextPageCommand.NotifyCanExecuteChanged();
        _lastPageCommand.NotifyCanExecuteChanged();
        _printCommand.NotifyCanExecuteChanged();
        _pdfPreviewCommand.NotifyCanExecuteChanged();
        _openImportCommand.NotifyCanExecuteChanged();
        _openRosterPreviewCommand.NotifyCanExecuteChanged();
        _goToPageCommand.NotifyCanExecuteChanged();
        AgeRiskPdfPreviewCommand.NotifyCanExecuteChanged();
        (ExportAgeRiskExcelCommand as IRelayCommand)?.NotifyCanExecuteChanged();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            _pdfPreviewCommand?.NotifyCanExecuteChanged();
            AgeRiskPdfPreviewCommand?.NotifyCanExecuteChanged();
        }
    }

}

/// <summary>One grid row: global 1-based index, student, and its effective level.</summary>
public sealed record StudentListRow(
    int Index,
    StudentDto Student,
    string Level = "",
    StudentAgeEvaluation? AgeEvaluation = null,
    int ReportingCutoff = LevelAgePolicy.DefaultCompulsorySchoolingMaxAge)
{
    public string AgeRiskText => AgeEvaluation is null
        ? "—"
        : $"{(AgeEvaluation.Age.HasValue ? AgeEvaluation.Age.Value.ToString(CultureInfo.InvariantCulture) : "—")}"
            + (AgeEvaluation.AgeGap.HasValue ? $" ({AgeEvaluation.AgeGap:+0;-0;0})" : string.Empty)
            + " · تكرار "
            + (AgeEvaluation.HistoryAvailable
                ? AgeEvaluation.TotalObservedRepetitions.ToString(CultureInfo.InvariantCulture)
                : AgeRiskReportText.RepetitionUnavailable)
            + $" · {CompulsoryText(AgeEvaluation, ReportingCutoff)}";

    private static string CompulsoryText(StudentAgeEvaluation evaluation, int cutoff) =>
        evaluation.CompulsoryStatus switch
        {
            CompulsorySchoolingStatus.WithinCompulsoryAge
                when cutoff != LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
                    => "ضمن الحد المبلّغ المضبوط",
            CompulsorySchoolingStatus.PastCompulsoryAge
                when cutoff != LevelAgePolicy.DefaultCompulsorySchoolingMaxAge
                    => "فوق الحد المبلّغ المضبوط",
            CompulsorySchoolingStatus.WithinCompulsoryAge => "ضمن السن الإلزامي",
            CompulsorySchoolingStatus.PastCompulsoryAge => "فوق سن التمدرس الإلزامي",
            _ => "سن إبلاغ غير معروف",
        };
}

/// <summary>One pager button.</summary>
public sealed record PageNumberItem(int Number, bool IsCurrent);

/// <summary>One gender filter option.</summary>
public sealed record GenderOption(string Value, string Label);
