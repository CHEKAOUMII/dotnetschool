// M6 teachers view model: list/add/edit/delete + affiliations + review queue.
// Staff-list slice (§5.2): client-side search (debounced 150 ms), filters,
// stat cards, pager (20/page) — ported from teachers-list.js. Filtering runs
// over the scoped set loaded by RefreshAsync. Server mode pages and searches
// through GET /teachers/list and does not read SQLite.

using System.ComponentModel;
using Pencil2.App.Common.Documents;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>One grid row: global (cross-page) row number plus the teacher.</summary>
public sealed record TeacherGridRow(int RowNumber, TeacherListItem Teacher);

/// <summary>One filter dropdown entry: stored value plus Arabic label.</summary>
public sealed record TeacherFilterOption(string Value, string Label);

public sealed partial class TeachersViewModel : PageViewModel, IPageActivation, INavigationTarget, IDirtyAware, IDisposable
{
    private sealed record DirectoryFilters(
        string Search, string Gender, string Subject, string Cadre, string Source, string Function, bool SurplusOnly);

    public object? NavigationParameter { get; private set; }

    public void SetNavigationParameter(object? parameter)
    {
        NavigationParameter = parameter;
        if (parameter is DirectoryFilters filters)
        {
            SearchText = filters.Search;
            GenderFilter = filters.Gender;
            SubjectFilter = filters.Subject;
            CadreFilter = filters.Cadre;
            SourceFilter = filters.Source;
            FunctionFilter = filters.Function;
            SurplusOnly = filters.SurplusOnly;
        }
    }
    internal const int SearchDebounceMs = 150;
    private const string LoadErrorMessage = "تعذر تحميل قائمة الأساتذة. حاول مرة أخرى.";

    private readonly TeacherService _teachers;
    private readonly AffiliationService _affiliations;
    private readonly IMessageService? _messages;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly INavigationService? _navigation;
    private readonly ITeacherListPrintService? _printer;
    private readonly IDocumentOutputService? _documents;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IActorProvider? _documentActor;
    private readonly IAsyncRelayCommand _pdfPreviewCommand;
    private string _loadedCycle = string.Empty;
    private bool _loadedReviewOnly;
    private bool _hasPendingSearch;
    private bool _showSeal;
    private readonly TimeProvider _clock;
    private readonly TeacherWorkspaceViewModel? _workspace;
    private readonly IAsyncRelayCommand _returnToListCommand;
    private bool _isWorkspaceOpen;
    private readonly TeacherEditorViewModel? _editor;
    private IReadOnlyList<TeacherListItem> _resolveTeacherOptions = [];
    private bool _isEditorOpen;
    private string _schoolYear = string.Empty;
    private readonly AssignmentReviewService? _assignmentReview;

    private readonly Debouncer _searchDebouncer;

    /// <summary>Task 22: the pending debounce run, so tests await it instead of sleeping.</summary>
    internal Task SearchDebouncePending => _searchDebouncer.Pending;
    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _deleteSelectedCommand;
    private readonly IAsyncRelayCommand _addAffiliationCommand;
    private readonly IAsyncRelayCommand _removeAffiliationCommand;
    private readonly IRelayCommand _toggleSurplusOnlyCommand;
    private readonly IRelayCommand<string?> _selectCategoryCommand;
    private readonly IRelayCommand _nextPageCommand;
    private readonly IRelayCommand _prevPageCommand;
    private readonly IRelayCommand<object?> _goToPageCommand;
    private readonly IAsyncRelayCommand<object?> _deleteRowCommand;
    private readonly IAsyncRelayCommand _openImportCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand<UnresolvedGradeGroup> _resolveGradeCommand;
    private IReadOnlyList<UnresolvedGradeGroup> _unresolvedGroups = [];
    private TeacherListItem? _selectedResolveTeacher;
    private string? _statusMessage;
    private string? _errorMessage;
    private bool _showReviewQueueOnly;
    private TeacherListItem? _selectedTeacher;
    private TeacherGridRow? _selectedRow;
    private CancellationTokenSource? _editorLoadCancellation;
    private string _affiliationCycleCode = string.Empty;
    private string? _affiliationNote;
    private string? _loadedSchoolYear;
    private long _refreshGeneration;
    private List<TeacherListItem> _allItems = [];
    private IReadOnlyList<TeacherListItem> _filteredItems = [];
    private string _searchText = string.Empty;
    private string _genderFilter = string.Empty;
    private string _subjectFilter = string.Empty;
    private string _cadreFilter = string.Empty;
    private string _sourceFilter = string.Empty;
    private string _functionFilter = string.Empty;
    private bool _surplusOnly;
    private bool _showAdvancedFilters;
    private TeacherStats _stats = new(0, 0, 0, 0, 0);
    private IReadOnlyList<TeacherFilterOption> _cadreOptions = [];
    private IReadOnlyList<TeacherFilterOption> _subjectOptions = [];
    private int _page = 1;
    private int _totalPages = 1;
    private int _pageSize = TeacherQuery.DefaultPageSize;
    private int _serverTotalCount;
    private readonly PilotSessionState? _pilotSession;
    private readonly ITeachersStaffAttendanceScreenGateway? _teachersStaffScreen;

    /// <summary>Uses the read-only teachers list facade until the server advertises teacher management.</summary>
    public bool IsServerReadOnly => _pilotSession is { IsPilotMode: true }
        && (!_teachers.IsRemote || _pilotSession.Bootstrap?.SupportsTeacherManagement != true);

    /// <summary>Detailed filters require the full teacher roster.</summary>
    public bool SupportsDetailedTeacherFilters => !IsServerReadOnly;

    public TeachersViewModel(
        TeacherService teachers, AffiliationService affiliations,
        ICommandErrorSink errors,
        IMessageService? messages = null, ISchoolYearProvider? schoolYears = null,
        TimeProvider? timeProvider = null,
        INavigationService? navigation = null,
        ITeacherListPrintService? printer = null,
        TeacherWorkspaceViewModel? workspace = null,
        AssignmentReviewService? assignmentReview = null,
        TeacherEditorViewModel? editor = null,
        Pencil2.Application.Auth.IActorProvider? actorProvider = null,
        CorrectionExecution? corrections = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        RosterArchiveService? archive = null,
        ILocalizer? localizer = null,
        PilotSessionState? pilotSession = null,
        ITeachersStaffAttendanceScreenGateway? teachersStaffScreen = null)
        : base(errors)
    {
        _teachers = teachers;
        _affiliations = affiliations;
        _messages = messages;
        _schoolYears = schoolYears;
        _navigation = navigation;
        _printer = printer;
        _documents = documentOutput;
        _identityStore = identityStore;
        _documentActor = actorProvider;
        _workspace = workspace;
        _editor = editor;
        _archive = archive;
        _pilotSession = pilotSession;
        _teachersStaffScreen = teachersStaffScreen;
        _archiveLocalizer = localizer ?? new ResxLocalizer();
        if (archive is not null && actorProvider is not null && !IsServerReadOnly)
        {
            ArchiveBrowser = new RosterArchiveViewModel(
                ct => archive.ListTeachersAsync(SchoolYear, AccessPolicy.RequireCycle(actorProvider.Current), RosterListScope.Archived, ct),
                OpenArchivedTeacherAsync, _archiveLocalizer, errors);
            ArchiveBrowser.PropertyChanged += OnArchiveBrowserPropertyChanged;
        }
        ArchiveSelectedCommand = GuardedCommand<TeacherGridRow>(
            ArchiveTeacherAsync, _ => !IsServerReadOnly && ArchiveBrowser is not null);
        InitializeCorrection(actorProvider, schoolYears, corrections, timeProvider);
        if (_editor is not null)
        {
            _editor.Saved += OnEditorSaved;
            _editor.CloseRequested += OnEditorCloseRequested;
        }
        if (_schoolYears is not null) { _schoolYears.ActiveYearChanged += OnSchoolYearChanged; }
        _assignmentReview = assignmentReview;
        _clock = timeProvider ?? TimeProvider.System;
        _searchDebouncer = new Debouncer(TimeSpan.FromMilliseconds(SearchDebounceMs), errors.Report, timeProvider);
        _refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _deleteSelectedCommand = GuardedCommand(
            ct => DeleteSelectedAsync(ct), () => !IsServerReadOnly && !IsBusy && SelectedTeacher is not null);
        DeleteSelectedCommand = _deleteSelectedCommand;
        _addAffiliationCommand = GuardedCommand(
            ct => AddSelectedAffiliationAsync(ct), HasSelectionAndCycle);
        AddAffiliationCommand = _addAffiliationCommand;
        _removeAffiliationCommand = GuardedCommand(
            ct => RemoveSelectedAffiliationAsync(ct), HasSelectionAndCycle);
        RemoveAffiliationCommand = _removeAffiliationCommand;
        _toggleSurplusOnlyCommand = GuardedSyncCommand(ToggleSurplusOnly, () => !IsServerReadOnly && !IsBusy);
        ToggleSurplusOnlyCommand = _toggleSurplusOnlyCommand;
        _selectCategoryCommand = GuardedSyncCommand<string?>(SelectCategory, _ => !IsServerReadOnly && !IsBusy);
        SelectCategoryCommand = _selectCategoryCommand;
        _nextPageCommand = GuardedSyncCommand(() => SetPage(_page + 1), () => !IsBusy && _page < _totalPages);
        NextPageCommand = _nextPageCommand;
        _prevPageCommand = GuardedSyncCommand(() => SetPage(_page - 1), () => !IsBusy && _page > 1);
        PrevPageCommand = _prevPageCommand;
        _goToPageCommand = GuardedSyncCommand<object?>(
            p => { if (p is int target) { SetPage(target); } },
            p => !IsBusy && p is int target && target >= 1 && target <= _totalPages && target != _page);
        GoToPageCommand = _goToPageCommand;
        _deleteRowCommand = GuardedCommand<object?>(
            (p, ct) => p is TeacherGridRow row ? DeleteRowAsync(row, ct) : Task.CompletedTask,
            _ => !IsServerReadOnly && !IsBusy);
        DeleteRowCommand = _deleteRowCommand;
        _openImportCommand = GuardedCommand(OpenImportCenterAsync, () => CanAccessTeacherImport);
        OpenImportCommand = _openImportCommand;
        PilotImportAccess.Observe(_pilotSession, () =>
        {
            OnPropertyChanged(nameof(CanAccessTeacherImport));
            OpenImportCommand.NotifyCanExecuteChanged();
        }, PageToken);
        _printCommand = GuardedCommand(
            ct => PrintAsync(ct), () => !IsServerReadOnly && !IsBusy && _filteredItems.Count > 0);
        PrintCommand = _printCommand;
        _pdfPreviewCommand = GuardedCommand(
            PreviewPdfAsync,
            () => !IsServerReadOnly && _documents is not null && !IsBusy && _filteredItems.Count > 0);
        PdfPreviewCommand = _pdfPreviewCommand;
        _resolveGradeCommand = GuardedCommand<UnresolvedGradeGroup>(
            (row, ct) => ResolveGradeAsync(row, ct),
            row => !IsServerReadOnly && !IsBusy && CanReviewGrades && row is not null && SelectedResolveTeacher is not null);
        ResolveGradeCommand = _resolveGradeCommand;
        ClearFiltersCommand = GuardedSyncCommand(ClearFilters);
        AddTeacherCommand = GuardedCommand(ct => OpenEditorAsync(ct), CanOpenEditor);
        OpenRowCommand = GuardedCommand<object?>((p, ct) => OpenTeacherAsync(p, ct), _ => !IsServerReadOnly && !IsBusy);
        _returnToListCommand = GuardedCommand(ReturnToListAsync);
        if (_workspace is not null) { _workspace.CloseRequested += OnWorkspaceCloseRequested; }
    }

    public IRelayCommand OpenImportCommand { get; }

    public IRelayCommand PrintCommand { get; }
    public IRelayCommand PdfPreviewCommand { get; }

    public IRelayCommand ResolveGradeCommand { get; }

    /// <summary>Managers can resolve unresolved grade-teacher identities.</summary>
    public bool CanReviewGrades => _assignmentReview?.CanReview == true;

    public IReadOnlyList<TeacherListItem> ResolveTeacherOptions => _resolveTeacherOptions;

    public TeacherListItem? SelectedResolveTeacher
    {
        get => _selectedResolveTeacher;
        set => SetProperty(ref _selectedResolveTeacher, value);
    }

    public IReadOnlyList<UnresolvedGradeGroup> UnresolvedGroups
    {
        get => _unresolvedGroups;
        private set
        {
            if (SetProperty(ref _unresolvedGroups, value))
            {
                OnPropertyChanged(nameof(HasUnresolvedGroups));
            }
        }
    }

    public bool HasUnresolvedGroups => UnresolvedGroups.Count > 0;

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                _editorLoadCancellation?.Cancel();
                OnPropertyChanged(nameof(HeaderBadge));
            }
        }
    }

    public string HeaderBadge
    {
        get
        {
            string year = SchoolYear.Trim();
            string? cycleCode = !string.IsNullOrWhiteSpace(_loadedCycle)
                ? _loadedCycle
                : _documentActor?.Current.CycleCode;
            string? cycleLabel = AppSession.GetCycleLabel(cycleCode);
            if (year.Length > 0 && !string.IsNullOrWhiteSpace(cycleLabel))
            {
                return $"{year}، {cycleLabel}";
            }

            return year.Length > 0 ? year : (cycleLabel ?? string.Empty);
        }
    }
    public TeacherEditorViewModel? Editor => _editor;
    public TeacherWorkspaceViewModel? Workspace => _workspace;
    bool IDirtyAware.IsDirty => base.IsDirty
        || (IsEditorOpen && _editor?.IsDirty == true)
        || (IsWorkspaceOpen && _workspace?.HasPendingChanges == true);
    public bool IsWorkspaceOpen
    {
        get => _isWorkspaceOpen;
        private set
        {
            if (SetProperty(ref _isWorkspaceOpen, value))
            {
                _editorLoadCancellation?.Cancel();
            }
        }
    }
    internal Task ReturnToListPending => _returnToListCommand.ExecutionTask ?? Task.CompletedTask;
    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        private set => SetProperty(ref _isEditorOpen, value);
    }
    public IAsyncRelayCommand AddTeacherCommand { get; }
    public ICommand OpenRowCommand { get; }
    private readonly RosterArchiveService? _archive;
    private readonly ILocalizer _archiveLocalizer;
    public RosterArchiveViewModel? ArchiveBrowser { get; }
    public ICommand ArchiveSelectedCommand { get; }
    public string ArchiveActionLabel => _archiveLocalizer.GetString("RosterArchive_Action");

    private bool CanOpenEditor() =>
        !IsServerReadOnly && _editor is not null && !IsBusy && !IsWorkspaceOpen && !IsEditorOpen;

    private async Task OpenEditorAsync(CancellationToken ct)
    {
        if (_editor is null || IsWorkspaceOpen || IsEditorOpen || _editorLoadCancellation is not null)
        {
            return;
        }

        string year = string.IsNullOrWhiteSpace(SchoolYear) ? _loadedSchoolYear ?? string.Empty : SchoolYear;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        _editorLoadCancellation = cancellation;
        try
        {
            await _editor.BeginNewAsync(year, cancellation.Token).ConfigureAwait(true);

            cancellation.Token.ThrowIfCancellationRequested();
            IsEditorOpen = true;
        }
        finally
        {
            _editorLoadCancellation = null;
        }
    }
    private async Task OpenTeacherAsync(object? parameter, CancellationToken ct)
    {
        if (IsServerReadOnly || parameter is not TeacherGridRow row)
        {
            return;
        }
        SelectedRow = row;
        if (_workspace is null)
        {
            StatusMessage = "عرض بيانات الأستاذ غير متاح في هذا التشغيل.";
            return;
        }
        string year = _loadedSchoolYear ?? SchoolYear;
        string cycle = _loadedCycle;
        IsWorkspaceOpen = true;
        await _workspace.LoadAsync(row.Teacher.Id, year, cycle, ct).ConfigureAwait(true);
    }

    private async Task OpenArchivedTeacherAsync(RosterArchiveCandidate row, CancellationToken ct)
    {
        if (_workspace is null)
        {
            return;
        }

        IsWorkspaceOpen = true;
        await _workspace.LoadAsync(checked((int)row.Id), row.SchoolYear, row.CycleCode, ct).ConfigureAwait(true);
    }

    private async Task ArchiveTeacherAsync(TeacherGridRow row, CancellationToken ct)
    {
        if (_archive is null || _messages is null || _loadedSchoolYear is not { } year)
        {
            return;
        }

        var request = new RosterArchiveRequest(row.Teacher.Id, year, _loadedCycle, null);
        string message = _archiveLocalizer.GetString("RosterArchive_Confirm", row.Teacher.FullName, year);
        ConfirmResult confirmation = await _messages.ConfirmAsync(new ConfirmRequest(ArchiveActionLabel, message, ConfirmType.Warning), ct);
        if (!confirmation.Confirmed)
        {
            return;
        }

        RosterArchiveResult archived = await _archive.ArchiveTeacherAsync(request, ct);
        bool success = archived.Status is RosterArchiveStatus.Archived or RosterArchiveStatus.AlreadyArchived;
        StatusMessage = archived.Message;
        _messages.Toast(archived.Message, success ? MessageSeverity.Success : MessageSeverity.Error);
        if (success)
        {
            await RefreshAsync(ct);
        }
    }

    private void OnWorkspaceCloseRequested(object? sender, EventArgs e) =>
        _returnToListCommand.Execute(null);

    private async Task ReturnToListAsync(CancellationToken ct)
    {
        int? teacherId = _workspace?.HasTeacher == true ? _workspace.TeacherId : SelectedRow?.Teacher.Id;
        IsWorkspaceOpen = false;
        await RefreshAsync(ct).ConfigureAwait(true);
        SelectedRow = PagedRows.FirstOrDefault(row => row.Teacher.Id == teacherId);
    }

    private void OnEditorSaved(object? sender, TeacherSavedEventArgs e)
    {
        IsEditorOpen = false;
        SelectedRow = null;
        _refreshCommand.Execute(null);
    }

    private void OnEditorCloseRequested(object? sender, EventArgs e) => IsEditorOpen = false;
    private void OnSchoolYearChanged(string year)
    {
        SchoolYear = year;
        SelectedRow = null;

        if (IsEditorOpen)
        {
            _editor?.Cancel();
            IsEditorOpen = false;
        }
        _refreshCommand.Execute(null);
    }

    private bool IsCurrentRefresh(long generation, string year, CancellationToken ct) =>
        !ct.IsCancellationRequested
        && generation == Volatile.Read(ref _refreshGeneration)
        && string.Equals(year, SchoolYear, StringComparison.Ordinal);

    private bool HasSelectionAndCycle() =>
        !IsServerReadOnly && !IsBusy && SelectedTeacher is not null && !string.IsNullOrWhiteSpace(AffiliationCycleCode);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(IsEditorOpen) or nameof(IsWorkspaceOpen))
        {
            AddTeacherCommand.NotifyCanExecuteChanged();
        }
        if (e.PropertyName == nameof(IsBusy))
        {
            _pdfPreviewCommand?.NotifyCanExecuteChanged();
        }
        if (e.PropertyName is nameof(SelectedTeacher) or nameof(SchoolYear) or nameof(IsBusy))
        {
            RaiseCorrectionState();
        }

        if (e.PropertyName is null
            or nameof(IsBusy)
            or nameof(SelectedTeacher)
            or nameof(SelectedRow)
            or nameof(AffiliationCycleCode)
            or nameof(Page)
            or nameof(TotalPages)
            or nameof(SelectedResolveTeacher)
            or nameof(CanReviewGrades))
        {
            _refreshCommand.NotifyCanExecuteChanged();
            _deleteSelectedCommand.NotifyCanExecuteChanged();
            _addAffiliationCommand.NotifyCanExecuteChanged();
            _removeAffiliationCommand.NotifyCanExecuteChanged();
            _toggleSurplusOnlyCommand.NotifyCanExecuteChanged();
            _selectCategoryCommand.NotifyCanExecuteChanged();
            _nextPageCommand.NotifyCanExecuteChanged();
            _prevPageCommand.NotifyCanExecuteChanged();
            _goToPageCommand.NotifyCanExecuteChanged();
            _deleteRowCommand.NotifyCanExecuteChanged();
            _printCommand.NotifyCanExecuteChanged();
            _resolveGradeCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Cancels a pending debounced search. The shell disposes pages on navigation.</summary>
    public override void Dispose()
    {
        if (_workspace is not null)
        {
            _workspace.CloseRequested -= OnWorkspaceCloseRequested;
            _workspace.Dispose();
        }
        if (_editor is not null)
        {
            _editor.Saved -= OnEditorSaved;
            _editor.CloseRequested -= OnEditorCloseRequested;
            _editor.Dispose();
        }
        if (_schoolYears is not null) { _schoolYears.ActiveYearChanged -= OnSchoolYearChanged; }
        _searchDebouncer.Dispose();
        if (ArchiveBrowser is not null)
        {
            ArchiveBrowser.PropertyChanged -= OnArchiveBrowserPropertyChanged;
            ArchiveBrowser.Dispose();
        }
        DisposeCorrection();
        base.Dispose();
    }

    partial void InitializeCorrection(
        Pencil2.Application.Auth.IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        CorrectionExecution? corrections,
        TimeProvider? timeProvider);

    partial void DisposeCorrection();

    /// <summary>Filtered (unpaged) list; the grid binds <see cref="PagedRows"/>.</summary>
    public List<TeacherListItem> Items { get; private set; } = [];

    public List<TeacherGridRow> PagedRows { get; private set; } = [];

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Friendly page-level load error shown by the shared StateView.</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public bool ShowReviewQueueOnly
    {
        get => _showReviewQueueOnly;
        set
        {
            if (SetProperty(ref _showReviewQueueOnly, value))
            {
                OnPropertyChanged(nameof(HasAdvancedFiltersActive));
                _refreshCommand.Execute(null);
            }
        }
    }

    public TeacherListItem? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            SetProperty(ref _selectedTeacher, value);
        }
    }

    public TeacherGridRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                SelectedTeacher = value?.Teacher;
            }
        }
    }

    public string AffiliationCycleCode
    {
        get => _affiliationCycleCode;
        set
        {
            string previous = _affiliationCycleCode;
            if (SetProperty(ref _affiliationCycleCode, value))
            {
                OnAffiliationCycleCodeChanged(previous, value);
            }
        }
    }

    partial void OnAffiliationCycleCodeChanged(string? previous, string? current);

    public string? AffiliationNote
    {
        get => _affiliationNote;
        set => SetProperty(ref _affiliationNote, value);
    }

    public ICommand RefreshCommand { get; }

    public ICommand DeleteSelectedCommand { get; }

    public ICommand AddAffiliationCommand { get; }

    public ICommand RemoveAffiliationCommand { get; }

    public ICommand ToggleSurplusOnlyCommand { get; }

    public IRelayCommand<string?> SelectCategoryCommand { get; }

    public ICommand NextPageCommand { get; }

    public ICommand PrevPageCommand { get; }

    public ICommand GoToPageCommand { get; }

    public ICommand DeleteRowCommand { get; }

    public ICommand ClearFiltersCommand { get; }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (IsServerReadOnly)
        {
            await RefreshFromServerAsync(ct).ConfigureAwait(true);
            return;
        }

        long generation = Interlocked.Increment(ref _refreshGeneration);
        string year = SchoolYear;
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        ErrorMessage = null;
        try
        {
            if (ArchiveBrowser?.IsShowingArchived == true)
            {
                await ArchiveBrowser.RefreshAsync(ct);
            }
            string cycle = _documentActor?.Current.CycleCode ?? string.Empty;
            bool reviewOnly = _showReviewQueueOnly;
            var items = await Task.Run(() => _teachers.List(year, ct), ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentRefresh(generation, year, ct))
            {
                return;
            }
            _loadedSchoolYear = year;
            _loadedCycle = cycle;
            _loadedReviewOnly = reviewOnly;
            _resolveTeacherOptions = items;
            SelectedResolveTeacher = null;
            _allItems = (reviewOnly ? items.Where(t => t.NeedsReview) : items).ToList();
            RebuildOptions();
            _stats = TeacherListPredicates.ComputeStats(_allItems);
            OnPropertyChanged(nameof(HeaderBadge));
            OnPropertyChanged(nameof(Stats));
            RaiseKpiSummaryProperties();
            OnPropertyChanged(nameof(ResolveTeacherOptions));
            ApplyFilters();
            await LoadUnresolvedAsync(generation, year, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!IsCurrentRefresh(generation, year, ct))
            {
                return;
            }
            // Keep the page usable and show friendly copy instead of the raw store error.
            var error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }
            _allItems = [];
            _stats = new TeacherStats(0, 0, 0, 0, 0);
            OnPropertyChanged(nameof(Stats));
            RaiseKpiSummaryProperties();
            ApplyFilters();
            ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : LoadErrorMessage + error.ReferenceSuffix;
        }
    }

    private async Task RefreshFromServerAsync(CancellationToken ct)
    {
        long generation = Interlocked.Increment(ref _refreshGeneration);
        string year = SchoolYear;
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        ErrorMessage = null;
        try
        {
            if (_teachersStaffScreen is null)
            {
                throw new BusinessRuleException(
                    "عميل شاشة الأساتذة غير مسجّل في وضع الخادم.",
                    "PILOT_SCREEN_NOT_REGISTERED");
            }

            string cycle = _documentActor?.Current.CycleCode ?? string.Empty;
            _pilotSession?.SyncDestination(cycle, year);
            int pageSize = Math.Clamp(_pageSize, 1, TeachersStaffAttendanceScreenClient.MaxPageSize);
            string? search = string.IsNullOrWhiteSpace(_searchText) ? null : _searchText.Trim();
            TeachersListPageResponse response = await _teachersStaffScreen
                .ListTeachersAsync(year, search, Math.Max(1, _page), pageSize, ct)
                .ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (!IsCurrentRefresh(generation, year, ct))
            {
                return;
            }

            PublishServerTeacherPage(response, cycle);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!IsCurrentRefresh(generation, year, ct))
            {
                return;
            }

            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            PublishServerTeacherPage(null, string.Empty);
            ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : LoadErrorMessage + error.ReferenceSuffix;
        }
    }

    private void PublishServerTeacherPage(TeachersListPageResponse? response, string cycle)
    {
        List<TeacherListItem> mapped = response is null
            ? []
            : response.Items.Select(MapServerTeacher).ToList();
        _loadedSchoolYear = response?.SchoolYear ?? SchoolYear;
        _loadedCycle = response is null || string.IsNullOrWhiteSpace(response.CycleCode)
            ? cycle
            : response.CycleCode;
        _loadedReviewOnly = false;
        _allItems = mapped;
        _filteredItems = mapped;
        _resolveTeacherOptions = mapped;
        SelectedResolveTeacher = null;
        UnresolvedGroups = [];
        _serverTotalCount = Math.Max(0, response?.TotalCount ?? 0);
        int pageSize = Math.Max(1, response?.PageSize ?? _pageSize);
        _pageSize = pageSize;
        _page = response is null ? 1 : Math.Max(1, response.Page);
        _totalPages = _serverTotalCount == 0
            ? 1
            : Math.Max(1, (int)Math.Ceiling(_serverTotalCount / (double)pageSize));
        _stats = new TeacherStats(_serverTotalCount, 0, 0, 0, 0);
        int start = (_page - 1) * pageSize;
        PagedRows = mapped.Select((teacher, index) => new TeacherGridRow(start + index + 1, teacher)).ToList();
        Items = mapped;
        if (_selectedRow is not null && PagedRows.All(row => row.Teacher.Id != _selectedRow.Teacher.Id))
        {
            SelectedRow = null;
        }

        _hasPendingSearch = false;
        if (response is not null)
        {
            StatusMessage = "عرض للقراءة فقط من الخادم. البحث والترقيم يعملان؛ التصفية التفصيلية والطباعة والتعديل غير متاحة.";
        }

        OnPropertyChanged(nameof(HeaderBadge));
        OnPropertyChanged(nameof(Stats));
        RaiseKpiSummaryProperties();
        OnPropertyChanged(nameof(ResolveTeacherOptions));
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(PagedRows));
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(PageSize));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CounterText));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasNoResults));
        OnPropertyChanged(nameof(ShowPager));
        RaiseCategoryAndFilterProperties();
        _printCommand.NotifyCanExecuteChanged();
        _pdfPreviewCommand.NotifyCanExecuteChanged();
        _nextPageCommand.NotifyCanExecuteChanged();
        _prevPageCommand.NotifyCanExecuteChanged();
        _goToPageCommand.NotifyCanExecuteChanged();
    }

    private static TeacherListItem MapServerTeacher(TeacherListItemDto dto)
    {
        int id = dto.Id is > 0 and <= int.MaxValue ? (int)dto.Id : 0;
        return new TeacherListItem(
            id,
            dto.FullName,
            dto.Ppr,
            Subject: dto.SubjectName,
            Scope: TeacherScopeType.TeachingAssignment,
            NeedsReview: false,
            FunctionTitle: dto.FunctionName,
            SpecialtySubject: dto.SubjectName);
    }

    /// <summary>H17: the page opened with an empty year and never loaded; seed it, then refresh.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null)
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(year))
            {
                SchoolYear = year;
            }
        }

        await RefreshAsync(ct).ConfigureAwait(true);
    }

    public TeacherStats Stats => _stats;

    public int TeachingCount => _allItems.Count(t => t.IsTeachingRole);

    public int AdministrativeCount => _allItems.Count(t => !t.IsTeachingRole);

    public string GenderRatioText => $"{Stats.Male} / {Stats.Female}";

    public bool IsAllCategoriesSelected => string.IsNullOrEmpty(FunctionFilter) && !SurplusOnly;

    public bool IsTeachingCategorySelected =>
        string.Equals(FunctionFilter, TeacherQuery.FunctionTeaching, StringComparison.Ordinal) && !SurplusOnly;

    public bool IsAdministrativeCategorySelected =>
        string.Equals(FunctionFilter, TeacherQuery.FunctionNonTeaching, StringComparison.Ordinal) && !SurplusOnly;

    public bool HasSurplus => Stats.Surplus > 0;

    public bool ShowAdvancedFilters
    {
        get => _showAdvancedFilters;
        set
        {
            if (SetProperty(ref _showAdvancedFilters, value))
            {
                OnPropertyChanged(nameof(IsAdvancedFiltersPanelVisible));
            }
        }
    }

    public bool IsAdvancedFiltersPanelVisible =>
        ShowAdvancedFilters || ArchiveBrowser?.IsShowingArchived == true;

    public bool HasAdvancedFiltersActive =>
        !string.IsNullOrEmpty(CadreFilter)
        || !string.IsNullOrEmpty(SourceFilter)
        || ShowReviewQueueOnly
        || ArchiveBrowser?.IsShowingArchived == true;

    public int FilteredCount => IsServerReadOnly ? _serverTotalCount : _filteredItems.Count;

    public int TotalCount => IsServerReadOnly ? _serverTotalCount : _allItems.Count;

    public string CounterText => _surplusOnly
        ? $"{FilteredCount} / {TotalCount} أستاذ (فائضون)"
        : $"{FilteredCount} / {TotalCount} أستاذ";

    public string RangeText
    {
        get
        {
            int count = IsServerReadOnly ? _serverTotalCount : _filteredItems.Count;
            if (count == 0 || (IsServerReadOnly && PagedRows.Count == 0))
            {
                return string.Empty;
            }

            int from = ((_page - 1) * _pageSize) + 1;
            int to = IsServerReadOnly
                ? Math.Min(from + PagedRows.Count - 1, count)
                : Math.Min(_page * _pageSize, _filteredItems.Count);
            return $"{from}–{to} من {FilteredCount}";
        }
    }

    public string PageText => $"صفحة {_page} / {_totalPages}";

    public bool HasResults => _filteredItems.Count > 0;

    public bool HasNoResults => !HasResults;

    public bool ShowPager => HasResults && _totalPages > 1;

    public static string EmptyText => "لا توجد بيانات بخصوص معايير البحث المحددة";

    public int Page => _page;

    public int TotalPages => _totalPages;

    public int PageSize
    {
        get => _pageSize;
        set
        {
            if (SetProperty(ref _pageSize, Math.Max(1, value)))
            {
                if (IsServerReadOnly)
                {
                    _page = 1;
                    if (_refreshCommand.CanExecute(null))
                    {
                        _refreshCommand.Execute(null);
                    }

                    return;
                }

                ResetAndApply();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ClearSurplusOnly();
                DebouncedApply();
            }
        }
    }

    public string GenderFilter
    {
        get => _genderFilter;
        set => SetFilter(ref _genderFilter, value);
    }

    public string SubjectFilter
    {
        get => _subjectFilter;
        set => SetFilter(ref _subjectFilter, value);
    }

    public string CadreFilter
    {
        get => _cadreFilter;
        set => SetFilter(ref _cadreFilter, value);
    }

    public string SourceFilter
    {
        get => _sourceFilter;
        set => SetFilter(ref _sourceFilter, value);
    }

    public string FunctionFilter
    {
        get => _functionFilter;
        set => SetFilter(ref _functionFilter, value);
    }

    public bool SurplusOnly
    {
        get => _surplusOnly;
        set
        {
            if (SetProperty(ref _surplusOnly, value))
            {
                ResetAndApply();
            }
        }
    }

    public IReadOnlyList<TeacherFilterOption> GenderOptions { get; } =
    [
        new(string.Empty, "كل الأنواع"),
        new(TeacherQuery.GenderMale, TeacherQuery.GenderMale),
        new(TeacherQuery.GenderFemale, TeacherQuery.GenderFemale),
    ];

    public IReadOnlyList<TeacherFilterOption> SourceOptions { get; } =
    [
        new(string.Empty, "كل المصادر"),
        new(TeacherQuery.SourceMinistryFile, "ملف الوزارة"),
        new(TeacherQuery.SourceFet, "FET"),
        new(TeacherQuery.SourceManual, "يدوي"),
    ];

    public IReadOnlyList<TeacherFilterOption> FunctionOptions { get; } =
    [
        new(string.Empty, "كل الوظائف"),
        new(TeacherQuery.FunctionTeaching, TeacherQuery.FunctionTeaching),
        new(TeacherQuery.FunctionNonTeaching, TeacherQuery.FunctionNonTeaching),
    ];

    public IReadOnlyList<TeacherFilterOption> CadreOptions
    {
        get => _cadreOptions;
        private set => SetProperty(ref _cadreOptions, value);
    }

    public IReadOnlyList<TeacherFilterOption> SubjectOptions
    {
        get => _subjectOptions;
        private set => SetProperty(ref _subjectOptions, value);
    }

    /// <summary>
    /// Applies the current filters + paging over the loaded set (legacy
    /// `applyFilters` + `renderTeachers`). Public as a test seam.
    /// </summary>
    public void ApplyFilters()
    {
        if (IsServerReadOnly)
        {
            return;
        }

        _hasPendingSearch = false;
        var query = new TeacherQuery(
            Text: _searchText,
            Gender: _genderFilter,
            Subject: _subjectFilter,
            Cadre: _cadreFilter,
            Source: _sourceFilter,
            Function: _functionFilter,
            SurplusOnly: _surplusOnly);
        _filteredItems = TeacherListPredicates.Apply(_allItems, query);
        _totalPages = TeacherListPaging.TotalPages(_filteredItems.Count, _pageSize);
        _page = TeacherListPaging.ClampPage(_page, _totalPages);
        Items = _filteredItems.ToList();

        int start = (_page - 1) * _pageSize;
        PagedRows = _filteredItems.Skip(start).Take(_pageSize)
            .Select((t, i) => new TeacherGridRow(start + i + 1, t))
            .ToList();

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(PagedRows));
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(TotalPages));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(CounterText));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(PageText));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(HasNoResults));
        OnPropertyChanged(nameof(ShowPager));
        RaiseCategoryAndFilterProperties();
        _printCommand.NotifyCanExecuteChanged();
        _pdfPreviewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Opens the Import Center (legacy agent-xml import shortcut).</summary>
    public async Task OpenImportCenterAsync(CancellationToken ct = default)
    {
        if (_navigation is null || !CanAccessTeacherImport)
        {
            return;
        }

        NavigationParameter = new DirectoryFilters(
            SearchText, GenderFilter, SubjectFilter, CadreFilter, SourceFilter, FunctionFilter, SurplusOnly);
        await _navigation.NavigateAsync("settings-imports", ImportKind.PprTeachers, ct).ConfigureAwait(true);
    }

    public bool CanAccessTeacherImport => _pilotSession is not { IsPilotMode: true }
        || PilotImportAccess.AllowsImport(_pilotSession.Bootstrap);

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    /// <summary>Prints every filtered teacher grouped by specialty (legacy full-list print).</summary>
    public async Task PrintAsync(CancellationToken ct = default)
    {
        if (IsServerReadOnly || _printer is null)
        {
            return;
        }

        TeacherListDocumentSnapshot? snapshot = await PrepareDocumentSnapshotAsync(
            DocumentOutputTarget.Print, ct).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }

        await _printer.PrintAsync(snapshot.ToPrintRequest(), ct).ConfigureAwait(true);
    }

    public async Task PreviewPdfAsync(CancellationToken ct = default)
    {
        if (IsServerReadOnly || _documents is null)
        {
            return;
        }

        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        TeacherListDocumentSnapshot? snapshot = await PrepareDocumentSnapshotAsync(
            DocumentOutputTarget.Pdf, admission.Token).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }

        var document = snapshot.ToPdfDocument();
        PdfDocumentMetadata metadata = document.Metadata;
        PreviewAdmission result = await _documents.TryOpenPreviewAsync(
            new(metadata, document, document.InputSize),
            admission.Token).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(result, _messages, message => StatusMessage = message);
    }

    private Task<TeacherListDocumentSnapshot?> PrepareDocumentSnapshotAsync(
        DocumentOutputTarget target, CancellationToken ct) =>
        DocumentSnapshotFactory.PrepareAsync(target, new DocumentSnapshotPreparation<TeacherListDocumentSnapshot>
        {
            ResolveSelectionAsync = EnsureSelectionFreshAsync,
            CaptureSelection = CaptureDocumentSnapshot,
            IdentityStore = _identityStore,
            // Tenant pin (wave-3 batch 08): refuse a preparation that
            // straddles a school switch instead of mixing letterheads.
            CurrentSchool = () => _pilotSession?.School,
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
        }, ct);

    private Task EnsureSelectionFreshAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _searchDebouncer.Cancel();
        if (_hasPendingSearch)
        {
            ResetAndApply();
        }
        else
        {
            ApplyFilters();
        }

        return Task.CompletedTask;
    }

    private TeacherListDocumentSnapshot CaptureDocumentSnapshot() =>
        TeacherListDocumentSnapshot.Capture(new TeacherListDocumentSelection
        {
            Rows = _filteredItems,
            DocumentSchoolYear = _loadedSchoolYear ?? SchoolYear,
            Cycle = _loadedCycle,
            SearchText = _searchText,
            GenderFilter = _genderFilter,
            SubjectFilter = _subjectFilter,
            CadreFilter = _cadreFilter,
            SourceFilter = _sourceFilter,
            FunctionFilter = _functionFilter,
            SurplusOnly = _surplusOnly,
            ReviewOnly = _loadedReviewOnly
        },
            _clock.GetLocalNow(), ShowSeal);

    /// <summary>Resets the search, dropdown filters and surplus toggle without reloading.</summary>
    public void ClearFilters()
    {
        _searchDebouncer.Cancel();
        bool surplusWasOn = _surplusOnly;
        _searchText = string.Empty;
        _genderFilter = string.Empty;
        _subjectFilter = string.Empty;
        _cadreFilter = string.Empty;
        _sourceFilter = string.Empty;
        _functionFilter = string.Empty;
        _surplusOnly = false;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(GenderFilter));
        OnPropertyChanged(nameof(SubjectFilter));
        OnPropertyChanged(nameof(CadreFilter));
        OnPropertyChanged(nameof(SourceFilter));
        OnPropertyChanged(nameof(FunctionFilter));
        if (surplusWasOn)
        {
            OnPropertyChanged(nameof(SurplusOnly));
        }

        RaiseCategoryAndFilterProperties();

        if (IsServerReadOnly)
        {
            _page = 1;
            if (_refreshCommand.CanExecute(null))
            {
                _refreshCommand.Execute(null);
            }

            return;
        }

        ResetAndApply();
    }

    public void SetPage(int page)
    {
        if (IsServerReadOnly)
        {
            int clampedServerPage = Math.Clamp(page, 1, Math.Max(1, _totalPages));
            if (clampedServerPage == _page)
            {
                return;
            }

            _page = clampedServerPage;
            OnPropertyChanged(nameof(Page));
            if (_refreshCommand.CanExecute(null))
            {
                _refreshCommand.Execute(null);
            }

            return;
        }

        int clamped = TeacherListPaging.ClampPage(page, _totalPages);
        if (clamped == _page && PagedRows.Count > 0)
        {
            return;
        }

        _page = clamped;
        ApplyFilters();
    }

    public void ToggleSurplusOnly() => SurplusOnly = !SurplusOnly;

    private void SelectCategory(string? category)
    {
        if (string.IsNullOrEmpty(category))
        {
            if (_surplusOnly)
            {
                SurplusOnly = false;
            }

            FunctionFilter = string.Empty;
            return;
        }

        if (_surplusOnly)
        {
            _surplusOnly = false;
            OnPropertyChanged(nameof(SurplusOnly));
            if (string.Equals(_functionFilter, category, StringComparison.Ordinal))
            {
                ResetAndApply();
                return;
            }
        }

        if (string.Equals(FunctionFilter, category, StringComparison.Ordinal))
        {
            FunctionFilter = string.Empty;
            return;
        }

        FunctionFilter = category;
    }

    private void RaiseKpiSummaryProperties()
    {
        OnPropertyChanged(nameof(TeachingCount));
        OnPropertyChanged(nameof(AdministrativeCount));
        OnPropertyChanged(nameof(GenderRatioText));
        OnPropertyChanged(nameof(HasSurplus));
        RaiseCategoryAndFilterProperties();
    }

    private void RaiseCategoryAndFilterProperties()
    {
        OnPropertyChanged(nameof(IsAllCategoriesSelected));
        OnPropertyChanged(nameof(IsTeachingCategorySelected));
        OnPropertyChanged(nameof(IsAdministrativeCategorySelected));
        OnPropertyChanged(nameof(HasAdvancedFiltersActive));
    }

    private void OnArchiveBrowserPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(RosterArchiveViewModel.IsShowingArchived))
        {
            OnPropertyChanged(nameof(HasAdvancedFiltersActive));
            OnPropertyChanged(nameof(IsAdvancedFiltersPanelVisible));
        }
    }

    private void SetFilter(ref string field, string? value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value ?? string.Empty, name))
        {
            ClearSurplusOnly();
            ResetAndApply();
        }
    }

    private void ResetAndApply()
    {
        _page = 1;
        ApplyFilters();
    }

    private void ClearSurplusOnly()
    {
        if (_surplusOnly)
        {
            _surplusOnly = false;
            OnPropertyChanged(nameof(SurplusOnly));
        }
    }

    private void DebouncedApply()
    {
        _hasPendingSearch = true;
        if (IsServerReadOnly)
        {
            _searchDebouncer.Debounce(async ct =>
            {
                _page = 1;
                await RefreshAsync(ct).ConfigureAwait(true);
            });
            return;
        }

        _searchDebouncer.Debounce(_ =>
        {
            ResetAndApply();
            return Task.CompletedTask;
        });
    }

    private void RebuildOptions()
    {
        CadreOptions = PrependAll("كل الأطر", TeacherListPredicates.DistinctCadres(_allItems));
        SubjectOptions = PrependAll("كل المواد والمهام", TeacherListPredicates.DistinctSubjects(_allItems));

        if (CadreOptions.All(o => o.Value != _cadreFilter))
        {
            _cadreFilter = string.Empty;
            OnPropertyChanged(nameof(CadreFilter));
        }

        if (SubjectOptions.All(o => o.Value != _subjectFilter))
        {
            _subjectFilter = string.Empty;
            OnPropertyChanged(nameof(SubjectFilter));
        }
    }

    private static List<TeacherFilterOption> PrependAll(
        string allLabel, IReadOnlyList<string> values)
    {
        var options = new List<TeacherFilterOption>(values.Count + 1)
        {
            new(string.Empty, allLabel)
        };
        options.AddRange(values.Select(v => new TeacherFilterOption(v, v)));
        return options;
    }

    private async Task LoadUnresolvedAsync(long generation, string year, CancellationToken ct)
    {
        if (!IsCurrentRefresh(generation, year, ct))
        {
            return;
        }

        if (_assignmentReview is null || !_assignmentReview.CanReview)
        {
            UnresolvedGroups = [];
            return;
        }

        try
        {
            IReadOnlyList<UnresolvedGradeGroup> groups = await _assignmentReview.GetUnresolvedGradesAsync(ct)
                .ConfigureAwait(true);
            if (IsCurrentRefresh(generation, year, ct))
            {
                UnresolvedGroups = groups;
            }
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentRefresh(generation, year, ct))
            {
                ReportError(ex);
                UnresolvedGroups = [];
            }
        }
    }

    private async Task ResolveGradeAsync(UnresolvedGradeGroup? row, CancellationToken ct)
    {
        if (_assignmentReview is null || row is null || SelectedResolveTeacher is null)
        {
            return;
        }

        long generation = Volatile.Read(ref _refreshGeneration);
        string year = SchoolYear;
        using IDisposable busy = BeginBusy();
        ResolveGradeResult result = await _assignmentReview.ResolveGradesAsync(
            new ResolveGradeRequest(
                SelectedResolveTeacher.Id,
                row.TeacherName,
                row.Subject,
                row.Section),
            ct).ConfigureAwait(true);
        if (result.Error is not null)
        {
            StatusMessage = result.Error;
            _messages?.Toast(result.Error, MessageSeverity.Error);
            return;
        }

        StatusMessage = $"تم حسم {result.Updated} سجل نقط وتوليد {result.SuggestionsCreated} اقتراح تعيين";
        _messages?.Toast(StatusMessage, MessageSeverity.Success);
        await LoadUnresolvedAsync(generation, year, ct).ConfigureAwait(true);
    }

    public async Task<bool> AddAsync(TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.AddAsync(upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(true);

    public async Task<bool> UpdateAsync(int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.UpdateAsync(id, upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(true);

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default)
    {
        if (IsServerReadOnly)
        {
            return false;
        }

        return await MutateAsync(token => _teachers.DeleteAsync(id, token), ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Deletes the grid selection after a danger Confirm (Electron shows a
    /// confirm before delete). Without a message service the confirm is skipped.
    /// </summary>
    public async Task<bool> DeleteSelectedAsync(CancellationToken ct = default)
    {
        if (IsServerReadOnly || SelectedTeacher is null)
        {
            return false;
        }

        if (!await ConfirmDeleteAsync(SelectedTeacher, ct).ConfigureAwait(true))
        {
            return false;
        }

        return await DeleteAsync(SelectedTeacher.Id, ct).ConfigureAwait(true);
    }

    public async Task<bool> DeleteRowAsync(TeacherGridRow row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (IsServerReadOnly)
        {
            return false;
        }

        if (!await ConfirmDeleteAsync(row.Teacher, ct).ConfigureAwait(true))
        {
            return false;
        }

        return await DeleteAsync(row.Teacher.Id, ct).ConfigureAwait(true);
    }

    private async Task<bool> ConfirmDeleteAsync(TeacherListItem teacher, CancellationToken ct)
    {
        if (_messages is null)
        {
            return true;
        }

        ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
            "حذف الأستاذ",
            $"هل تريد حذف «{teacher.FullName}»؟",
            ConfirmType.Danger), ct).ConfigureAwait(true);
        return answer.Confirmed;
    }

    public async Task<bool> AddSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await AddAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), AffiliationNote, ct)
            .ConfigureAwait(true);
    }

    public async Task<bool> RemoveSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await RemoveAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), ct)
            .ConfigureAwait(true);
    }

    public async Task<bool> AddAffiliationAsync(int teacherId, string cycleCode, string? note,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string year = SchoolYear;
        var failure = await _affiliations.AddManualAsync(teacherId, year, cycleCode, note, ct)
            .ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تمت إضافة الانتماء";
        return failure is null;
    }

    public async Task<bool> RemoveAffiliationAsync(int teacherId, string cycleCode,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string year = SchoolYear;
        var failure = await _affiliations.RemoveManualAsync(teacherId, year, cycleCode, ct)
            .ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تم حذف الانتماء";
        return failure is null;
    }

    private async Task<bool> MutateAsync(Func<CancellationToken, Task<TeacherFailure?>> action,
        CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        var failure = await action(ct).ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تم الحفظ";
        if (failure is null)
        {
            await RefreshAsync(ct).ConfigureAwait(true);
        }

        return failure is null;
    }
}
