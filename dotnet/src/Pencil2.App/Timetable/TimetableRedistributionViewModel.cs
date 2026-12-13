using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;

namespace Pencil2.App.Timetable;

/// <summary>
/// Row item view model for the redistribution grid.
/// Represents an independently assignable whole-week class+subgroup+subject row.
/// </summary>
public sealed class TimetableRedistributionRowItemViewModel : ObservableObject
{
    private readonly TimetableRedistributionRow _row;
    private readonly Action<TimetableRedistributionRowItemViewModel> _onSelectionChanged;
    private RedistributionCandidateTeacher? _selectedTargetTeacher;
    private string? _validationMessage;
    private bool _hasConflict;

    public TimetableRedistributionRowItemViewModel(
        TimetableRedistributionRow row,
        IReadOnlyList<RedistributionCandidateTeacher> candidateTeachers,
        Action<TimetableRedistributionRowItemViewModel> onSelectionChanged)
    {
        _row = row ?? throw new ArgumentNullException(nameof(row));
        CandidateTeachers = candidateTeachers ?? [];
        _onSelectionChanged = onSelectionChanged ?? throw new ArgumentNullException(nameof(onSelectionChanged));
    }

    public string RowKey => _row.RowKey;
    public string ClassName => _row.ClassName;
    public string? Subgroup => _row.Subgroup;
    public bool IsWholeClass => _row.IsWholeClass;
    public string FormattedGroup => _row.FormattedGroup;
    public string SubjectCode => _row.SubjectCode;
    public string SubjectName => _row.SubjectName;
    public string Level => _row.Level;
    public IReadOnlyList<string> OriginalTeacherKeys => _row.OriginalTeacherKeys;
    public IReadOnlyList<string> OriginalTeacherNames => _row.OriginalTeacherNames;
    public string OriginalTeacherLabel => _row.OriginalTeacherLabel;
    public string? PrimaryTeacherKey => _row.PrimaryTeacherKey;
    public int? PrimaryTeacherId => _row.PrimaryTeacherId;
    public int WeeklyPeriodsCount => _row.WeeklyPeriodsCount;
    public IReadOnlyList<string> TimeChips => _row.TimeChips;
    public IReadOnlyList<string> ActivityIds => _row.ActivityIds;
    public TimetableRedistributionRow DomainRow => _row;

    public IReadOnlyList<RedistributionCandidateTeacher> CandidateTeachers { get; }

    public RedistributionCandidateTeacher? SelectedTargetTeacher
    {
        get => _selectedTargetTeacher;
        set
        {
            if (SetProperty(ref _selectedTargetTeacher, value))
            {
                OnPropertyChanged(nameof(IsModified));
                _onSelectionChanged(this);
            }
        }
    }

    public bool IsModified =>
        _selectedTargetTeacher is not null
        && !_row.IsAssignedTo(_selectedTargetTeacher);

    public string? ValidationMessage
    {
        get => _validationMessage;
        set => SetProperty(ref _validationMessage, value);
    }

    public bool HasConflict
    {
        get => _hasConflict;
        set => SetProperty(ref _hasConflict, value);
    }

    internal void SetSelectedWithoutNotify(RedistributionCandidateTeacher? teacher)
    {
        _selectedTargetTeacher = teacher;
        OnPropertyChanged(nameof(SelectedTargetTeacher));
        OnPropertyChanged(nameof(IsModified));
    }
}

/// <summary>
/// View model for the separate Timetable Redistribution destination (إعادة توزيع أقسام المادة).
/// Features:
/// - Filters (Level, Subject, Current Teacher, Search text)
/// - 20-row pagination with First/Previous/Next/Last controls
/// - Counters for filtered assignments, scheduled periods, and pending changes
/// - Complete-week subgroup-aware rows (G1, G2 separate from whole-class)
/// - Pure candidate validation preview against ITimetableValidator and OtherCycleOccupancy
/// - Atomic Apply Batch command creating ONE Undo unit on the shared ITimetableWorkspace
/// - Reset Selections command clearing unapplied choices without discarding applied draft changes
/// - Shared Save executing transactional whole-workspace persistence
/// </summary>
public sealed class TimetableRedistributionViewModel : PageViewModel, IPageActivation, IDirtyAware, IDisposable
{
    private const int PageSize = 20;
    private const string AllLevelsOption = "كل المستويات";
    private const string AllSubjectsOption = "كل المواد";
    private const string AllTeachersOption = "كل الأساتذة";
    private static readonly StringComparer ArabicComparer = StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: false);
    private readonly TimetableUiDispatcher _uiDispatcher = new();

    private readonly ITimetableWorkspaceSession _session;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly ICycleProvider _cycleProvider;
    private readonly ITimetableSaveService _saveService;
    private readonly ITimetableValidator _validator;
    private readonly ICandidateTeachersProvider _candidateProvider;
    private readonly IActorProvider? _actorProvider;
    private readonly ITimetableOutputService? _output;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IMessageService? _messages;
    private readonly TimeProvider _clock;
    private readonly IPilotTimetableRedistributionGateway? _pilotGateway;
    private readonly INavigationService? _navigation;
    private readonly PilotSessionState? _pilotSession;
    private readonly ITimetableSaveService? _pilotSaveService;
    private readonly CancellationToken _pageLifetime;
    private ITimetableWorkspace? _subscribedWorkspace;
    private CancellationTokenSource? _activationCancellation;
    private IReadOnlyList<RedistributionCandidateTeacher> _pilotCandidateTeachers = [];
    private bool _pilotReadOnly;
    private string? _pilotReadOnlyReason;
    private bool _pilotCanSyncGrades;

    private bool IsPilotActive => _pilotGateway is { IsRemote: true };

    private readonly Dictionary<string, RedistributionCandidateTeacher> _pendingAssignments = new(StringComparer.OrdinalIgnoreCase);

    private List<TimetableRedistributionRowItemViewModel> _allRowItems = [];
    private List<TimetableRedistributionRowItemViewModel> _filteredRowItems = [];

    private string _selectedLevel = AllLevelsOption;
    private string _selectedSubject = AllSubjectsOption;
    private string _selectedTeacher = AllTeachersOption;
    private string _searchText = string.Empty;
    private bool _isUpdatingFilterOptions;

    private int _currentPage = 1;
    private int _totalPages = 1;
    private int _filteredAssignmentsCount;
    private int _scheduledPeriodsCount;

    private bool _hasValidationConflicts;
    private string? _validationSummary;
    private readonly ObservableCollection<string> _validationErrors = [];
    private readonly GradeReassignmentReviewService? _gradeReviewService;
    private bool _syncGrades;
    private bool _semesterOne;
    private bool _semesterTwo;
    private bool _gradeReviewValid;
    private CancellationTokenSource? _gradeReviewCancellation;
    public ObservableCollection<GradeSyncReviewItem> GradeReviewItems { get; } = [];
    public ObservableCollection<string> GradeReviewMessages { get; } = [];
    public bool CanSyncGrades => (IsPilotActive
            ? (_pilotCanSyncGrades && !_pilotReadOnly)
            : _gradeReviewService is not null)
        && _actorProvider is not null
        && AccessPolicy.IsAllowed(_actorProvider.Current, Capability.GradesWrite)
        && AccessPolicy.IsAllowed(_actorProvider.Current, Capability.TimetableWrite);
    public bool SyncGrades
    {
        get => _syncGrades;
        set { if (SetProperty(ref _syncGrades, value && CanSyncGrades)) { InvalidateGradeReview(); } }
    }
    public bool SemesterOne
    {
        get => _semesterOne;
        set { if (SetProperty(ref _semesterOne, value)) { InvalidateGradeReview(); } }
    }
    public bool SemesterTwo
    {
        get => _semesterTwo;
        set { if (SetProperty(ref _semesterTwo, value)) { InvalidateGradeReview(); } }
    }
    public IAsyncRelayCommand ReviewGradesCommand { get; }

    public TimetableRedistributionViewModel(
        ITimetableWorkspaceSession session,
        ISchoolYearProvider schoolYearProvider,
        ICycleProvider cycleProvider,
        ITimetableSaveService saveService,
        ITimetableValidator validator,
        ICommandErrorSink errors,
        ICandidateTeachersProvider? candidateProvider = null,
        IActorProvider? actorProvider = null,
        GradeReassignmentReviewService? gradeReviewService = null,
        ITimetableOutputService? output = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null,
        TimeProvider? clock = null,
        INavigationService? navigation = null,
        IPilotTimetableRedistributionGateway? pilotGateway = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _schoolYearProvider = schoolYearProvider ?? throw new ArgumentNullException(nameof(schoolYearProvider));
        _cycleProvider = cycleProvider ?? throw new ArgumentNullException(nameof(cycleProvider));
        _saveService = saveService ?? throw new ArgumentNullException(nameof(saveService));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _candidateProvider = candidateProvider ?? new TimetableCandidateTeachersProvider();
        _actorProvider = actorProvider;
        _output = output;
        _documents = documentOutput;
        _identityStore = identityStore;
        _gradeReviewService = gradeReviewService;
        _messages = messages;
        _clock = clock ?? TimeProvider.System;
        _pilotGateway = pilotGateway;
        _navigation = navigation;
        _pilotSession = pilotSession;
        _pilotSaveService = pilotGateway is not null ? new PilotTimetableRedistributionSaveService(pilotGateway) : null;
        _pageLifetime = PageToken;
        ValidationErrors = new ReadOnlyObservableCollection<string>(_validationErrors);

        // Commands
        PrintCommand = GuardedCommand(PrintAsync, () => Workspace is not null && _output is not null && !IsBusy);
        PdfPreviewCommand = GuardedCommand(PreviewPdfAsync, () => Workspace is not null && _documents is not null && !IsBusy);
        OpenImportCommand = GuardedCommand(
            ct => navigation?.NavigateAsync("settings-imports", ImportKind.FetTimetable, ct) ?? Task.CompletedTask,
            () => !IsBusy && CanOpenImportCenter);
        ExportXmlCommand = GuardedCommand(ct => ExportAsync(null, ct), () => Workspace is not null && _output is not null && !IsBusy);
        ExportCsvCommand = GuardedCommand(ct => ExportAsync(TimetableChangeReportFormat.Csv, ct), () => Workspace is not null && _output is not null && !IsBusy);
        ExportJsonCommand = GuardedCommand(ct => ExportAsync(TimetableChangeReportFormat.Json, ct), () => Workspace is not null && _output is not null && !IsBusy);
        ApplyBatchCommand = GuardedCommand(ct => ApplyBatchAsync(ct), () => CanApplyBatch);
        ReviewGradesCommand = GuardedCommand(ReviewGradesAsync, () => CanMutate && SyncGrades
            && _pendingAssignments.Count > 0 && (SemesterOne || SemesterTwo));
        ResetSelectionsCommand = GuardedSyncCommand(ResetSelections, () => CanResetSelections);
        SaveCommand = GuardedCommand(ct => SaveChangesAsync(ct), () => IsDirty && CanMutate);
        CancelChangesCommand = GuardedSyncCommand(CancelChanges, () => IsDirty && CanMutate);
        UndoCommand = GuardedSyncCommand(Undo, () => CanUndo);
        RedoCommand = GuardedSyncCommand(Redo, () => CanRedo);

        FirstPageCommand = GuardedSyncCommand(GoToFirstPage, () => CanGoFirst);
        PreviousPageCommand = GuardedSyncCommand(GoToPreviousPage, () => CanGoPrevious);
        NextPageCommand = GuardedSyncCommand(GoToNextPage, () => CanGoNext);
        LastPageCommand = GuardedSyncCommand(GoToLastPage, () => CanGoLast);

        PilotImportAccess.Observe(_pilotSession, RefreshImportVisibility, PageToken);
    }

    public ITimetableWorkspace? Workspace => IsPilotActive
        ? _subscribedWorkspace
        : (ReferenceEquals(_subscribedWorkspace, _session.CurrentWorkspace) ? _subscribedWorkspace : null);
    public string SchoolYear => Workspace?.SchoolYear ?? string.Empty;

    public override bool IsDirty => IsPilotActive
        ? (_subscribedWorkspace?.IsDirty == true)
        : _session.IsDirty;
    private bool CanWrite => Workspace is { IsSaving: false }
        && (!IsPilotActive || !_pilotReadOnly)
        && _actorProvider is not null && AccessPolicy.IsAllowed(_actorProvider.Current, Capability.TimetableWrite);
    public bool CanMutate => CanWrite && !IsBusy;
    private bool CanOpenImportCenter => _navigation is not null && _actorProvider is not null
        && (_pilotSession is { IsPilotMode: true }
            ? PilotImportAccess.AllowsImport(_pilotSession.Bootstrap)
            : AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ImportWrite));
    public bool ShowImport => CanOpenImportCenter;
    public bool CanUndo => CanMutate && Workspace?.CanUndo == true;
    public bool CanRedo => CanMutate && Workspace?.CanRedo == true;
    public bool CanApplyBatch => _pendingAssignments.Count > 0 && CanMutate && (!SyncGrades || _gradeReviewValid);
    public bool CanResetSelections => Workspace is not null && _pendingAssignments.Count > 0 && !IsBusy;

    public override string DirtyMessageKey => "Timetable_UnsavedChanges";

    // Counters
    public int FilteredAssignmentsCount
    {
        get => _filteredAssignmentsCount;
        private set => SetProperty(ref _filteredAssignmentsCount, value);
    }

    public int ScheduledPeriodsCount
    {
        get => _scheduledPeriodsCount;
        private set => SetProperty(ref _scheduledPeriodsCount, value);
    }

    public int PendingChangesCount => _pendingAssignments.Count;

    // Filter Options
    public ObservableCollection<string> LevelOptions { get; } = [];
    public ObservableCollection<string> SubjectOptions { get; } = [];
    public ObservableCollection<string> TeacherOptions { get; } = [];

    public string SelectedLevel
    {
        get => _selectedLevel;
        set
        {
            if (_isUpdatingFilterOptions)
            {
                return;
            }

            string next = string.IsNullOrWhiteSpace(value) ? AllLevelsOption : value;
            if (SetProperty(ref _selectedLevel, next))
            {
                RefreshSubjectAndTeacherOptions();
                ApplyFilters();
            }
        }
    }

    public string SelectedSubject
    {
        get => _selectedSubject;
        set
        {
            if (_isUpdatingFilterOptions)
            {
                return;
            }

            string next = string.IsNullOrWhiteSpace(value) ? AllSubjectsOption : value;
            if (SetProperty(ref _selectedSubject, next))
            {
                RefreshTeacherOptions();
                ApplyFilters();
            }
        }
    }

    public string SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (_isUpdatingFilterOptions)
            {
                return;
            }

            string next = string.IsNullOrWhiteSpace(value) ? AllTeachersOption : value;
            if (SetProperty(ref _selectedTeacher, next))
            {
                ApplyFilters();
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplyFilters();
            }
        }
    }

    // Pagination
    public int CurrentPage
    {
        get => _currentPage;
        private set
        {
            if (SetProperty(ref _currentPage, value))
            {
                OnPropertyChanged(nameof(PageIndicator));
                UpdatePaginationCommands();
            }
        }
    }

    public int TotalPages
    {
        get => _totalPages;
        private set
        {
            if (SetProperty(ref _totalPages, value))
            {
                OnPropertyChanged(nameof(PageIndicator));
                UpdatePaginationCommands();
            }
        }
    }

    public string PageIndicator => $"صفحة {CurrentPage} من {Math.Max(1, TotalPages)}";

    public bool CanGoFirst => CurrentPage > 1;
    public bool CanGoPrevious => CurrentPage > 1;
    public bool CanGoNext => CurrentPage < TotalPages;
    public bool CanGoLast => CurrentPage < TotalPages;

    public ObservableCollection<TimetableRedistributionRowItemViewModel> PagedRows { get; } = [];

    // Validation Preview
    public bool HasValidationConflicts
    {
        get => _hasValidationConflicts;
        private set => SetProperty(ref _hasValidationConflicts, value);
    }

    public string? ValidationSummary
    {
        get => _validationSummary;
        private set => SetProperty(ref _validationSummary, value);
    }

    public ReadOnlyObservableCollection<string> ValidationErrors { get; }

    // Commands
    public IAsyncRelayCommand PrintCommand { get; }
    public IAsyncRelayCommand PdfPreviewCommand { get; }
    public IAsyncRelayCommand OpenImportCommand { get; }
    private readonly IDocumentOutputService? _documents;
    public IAsyncRelayCommand ExportXmlCommand { get; }
    public IAsyncRelayCommand ExportCsvCommand { get; }
    public IAsyncRelayCommand ExportJsonCommand { get; }
    public IAsyncRelayCommand ApplyBatchCommand { get; }
    public IRelayCommand ResetSelectionsCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }
    public IRelayCommand CancelChangesCommand { get; }
    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }

    public IRelayCommand FirstPageCommand { get; }
    public IRelayCommand PreviousPageCommand { get; }
    public IRelayCommand NextPageCommand { get; }
    public IRelayCommand LastPageCommand { get; }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_pageLifetime.IsCancellationRequested)
        {
            return;
        }

        using var activation = CancellationTokenSource.CreateLinkedTokenSource(ct, _pageLifetime);
        using IDisposable busy = BeginBusy();
        CancellationTokenSource? previousActivation = _activationCancellation;
        _activationCancellation = activation;
        CancellationToken token = activation.Token;
        try
        {
            previousActivation?.Cancel();
            InvalidateGradeReview();
            token.ThrowIfCancellationRequested();
            string? schoolYear = await _schoolYearProvider.GetActiveAsync(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            string? cycleCode = await _cycleProvider.GetActiveAsync(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode))
            {
                _pilotCandidateTeachers = [];
                _pilotReadOnly = false;
                _pilotReadOnlyReason = null;
                _pilotCanSyncGrades = false;
                SetWorkspace(null);
                OnPropertyChanged(nameof(CanSyncGrades));
                ValidationSummary = "اختر السنة الدراسية والسلك قبل إعادة التوزيع.";
                return;
            }

            if (IsPilotActive)
            {
                if (_subscribedWorkspace is not null
                    && string.Equals(_subscribedWorkspace.SchoolYear, schoolYear, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(_subscribedWorkspace.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase)
                    && _subscribedWorkspace.IsDirty)
                {
                    RefreshFromWorkspace();
                    NotifyStateChanged();
                    return;
                }

                PilotRedistributionWorkspaceSnapshot snapshot = await _pilotGateway!
                    .LoadWorkspaceAsync(schoolYear, cycleCode, token)
                    .ConfigureAwait(true);
                token.ThrowIfCancellationRequested();

                var pilotWorkspace = new TimetableWorkspace(_validator, snapshot.SchoolYear, snapshot.CycleCode);
                pilotWorkspace.Initialize(
                    snapshot.Document,
                    snapshot.Revision,
                    snapshot.GenerationId ?? string.Empty,
                    snapshot.Policy,
                    snapshot.OtherCycles);

                _pilotCandidateTeachers = snapshot.CandidateTeachers;
                _pilotReadOnly = snapshot.IsReadOnly;
                _pilotReadOnlyReason = snapshot.ReadOnlyReason;
                _pilotCanSyncGrades = snapshot.CanSyncGrades;
                SetWorkspace(pilotWorkspace);
                if (_pilotReadOnly && !string.IsNullOrWhiteSpace(_pilotReadOnlyReason))
                {
                    ValidationSummary = _pilotReadOnlyReason;
                }

                OnPropertyChanged(nameof(CanSyncGrades));
                return;
            }

            var workspace = await _session.GetOrLoadWorkspaceAsync(schoolYear, cycleCode, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(workspace, _session.CurrentWorkspace))
            {
                SetWorkspace(workspace);
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // An obsolete activation may finish even after its provider receives cancellation.
        }
        finally
        {
            if (ReferenceEquals(_activationCancellation, activation))
            {
                _activationCancellation = null;
            }
        }
    }

    private void SetWorkspace(ITimetableWorkspace? workspace)
    {
        if (!ReferenceEquals(_subscribedWorkspace, workspace))
        {
            if (_subscribedWorkspace is not null)
            {
                _subscribedWorkspace.DraftChanged -= OnWorkspaceDraftChanged;
            }

            _pendingAssignments.Clear();
            _subscribedWorkspace = workspace;
            if (workspace is not null)
            {
                workspace.DraftChanged += OnWorkspaceDraftChanged;
            }
        }

        RefreshFromWorkspace();
        NotifyStateChanged();
    }

    private void OnWorkspaceDraftChanged(object? sender, TimetableDraftChangedEventArgs e)
    {
        _uiDispatcher.Refresh(() =>
        {
            if (_pageLifetime.IsCancellationRequested || Workspace is not { } workspace || !ReferenceEquals(sender, workspace))
            {
                return;
            }

            InvalidateGradeReview();
            RefreshFromWorkspace();
            NotifyStateChanged();
        });
    }

    private void RefreshFromWorkspace()
    {
        OnPropertyChanged(nameof(SchoolYear));
        ITimetableWorkspace? workspace = Workspace;
        if (workspace is null)
        {
            _pendingAssignments.Clear();
            _allRowItems.Clear();
            PopulateFilterOptions();
            ApplyFilters();
            RefreshValidationPreview();
            return;
        }

        TimetableDocument draft = workspace.DraftDocument;
        IReadOnlyList<TimetableRedistributionRow> domainRows = TimetableRedistributionRow.BuildRows(draft);
        IReadOnlyList<RedistributionCandidateTeacher> masterCandidates = IsPilotActive
            ? _pilotCandidateTeachers
            : _candidateProvider.GetAllCandidateTeachers(workspace.SchoolYear, workspace.CycleCode, draft);

        var newItems = new List<TimetableRedistributionRowItemViewModel>(domainRows.Count);
        var staleRows = _pendingAssignments.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var row in domainRows)
        {
            IReadOnlyList<RedistributionCandidateTeacher> candidates =
                TimetableCandidateTeachersProvider.OrderCandidatesForSubject(
                    masterCandidates,
                    row.SubjectCode,
                    row.SubjectName);

            var item = new TimetableRedistributionRowItemViewModel(row, candidates, OnRowSelectionChanged);

            if (_pendingAssignments.TryGetValue(row.RowKey, out var pendingTeacher)
                && !row.IsAssignedTo(pendingTeacher))
            {
                var matched = candidates.FirstOrDefault(candidate =>
                    TimetableRedistributionRow.HasSameTeacherIdentity(
                        pendingTeacher.TeacherKey,
                        pendingTeacher.TeacherId,
                        candidate.TeacherKey,
                        candidate.TeacherId));
                if (matched is not null)
                {
                    item.SetSelectedWithoutNotify(matched);
                    _pendingAssignments[row.RowKey] = matched;
                    staleRows.Remove(row.RowKey);
                }
            }

            newItems.Add(item);
        }

        _allRowItems = newItems;

        if (staleRows.Count > 0)
        {
            foreach (string rowKey in staleRows)
            {
                _pendingAssignments.Remove(rowKey);
            }

            InvalidateGradeReview();
            OnPropertyChanged(nameof(PendingChangesCount));
            NotifyCommandsCanExecute();
        }

        PopulateFilterOptions();
        ApplyFilters();
        RefreshValidationPreview();
    }

    private void PopulateFilterOptions()
    {
        string prevLevel = SelectedLevel;
        string prevSubject = SelectedSubject;
        string prevTeacher = SelectedTeacher;

        _isUpdatingFilterOptions = true;
        try
        {
            LevelOptions.Clear();
            LevelOptions.Add(AllLevelsOption);
            IEnumerable<string> distinctLevels = _allRowItems
                .Select(r => r.Level)
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(l => l, ArabicComparer);
            foreach (string l in distinctLevels)
            {
                LevelOptions.Add(l);
            }

            _selectedLevel = RestoreFilterOption(LevelOptions, prevLevel, AllLevelsOption);

            RebuildSubjectOptionsCore(prevSubject);
            RebuildTeacherOptionsCore(prevTeacher);
        }
        finally
        {
            _isUpdatingFilterOptions = false;
        }

        OnPropertyChanged(nameof(SelectedLevel));
        OnPropertyChanged(nameof(SelectedSubject));
        OnPropertyChanged(nameof(SelectedTeacher));
    }

    private void RefreshSubjectAndTeacherOptions()
    {
        _isUpdatingFilterOptions = true;
        try
        {
            RebuildSubjectOptionsCore(_selectedSubject);
            RebuildTeacherOptionsCore(_selectedTeacher);
        }
        finally
        {
            _isUpdatingFilterOptions = false;
        }

        OnPropertyChanged(nameof(SelectedSubject));
        OnPropertyChanged(nameof(SelectedTeacher));
    }

    private void RefreshTeacherOptions()
    {
        _isUpdatingFilterOptions = true;
        try
        {
            RebuildTeacherOptionsCore(_selectedTeacher);
        }
        finally
        {
            _isUpdatingFilterOptions = false;
        }

        OnPropertyChanged(nameof(SelectedTeacher));
    }

    private void RebuildSubjectOptionsCore(string preferredSubject)
    {
        SubjectOptions.Clear();
        SubjectOptions.Add(AllSubjectsOption);
        IEnumerable<string> distinctSubjects = RowsInSelectedLevel()
            .Select(r => r.SubjectName)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, ArabicComparer);
        foreach (string s in distinctSubjects)
        {
            SubjectOptions.Add(s);
        }

        _selectedSubject = RestoreFilterOption(SubjectOptions, preferredSubject, AllSubjectsOption);
    }

    private void RebuildTeacherOptionsCore(string preferredTeacher)
    {
        TeacherOptions.Clear();
        TeacherOptions.Add(AllTeachersOption);
        IEnumerable<string> distinctTeachers = RowsInSelectedSubject()
            .SelectMany(r => r.OriginalTeacherNames)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, ArabicComparer);
        foreach (string t in distinctTeachers)
        {
            TeacherOptions.Add(t);
        }

        _selectedTeacher = RestoreFilterOption(TeacherOptions, preferredTeacher, AllTeachersOption);
    }

    private static string RestoreFilterOption(IEnumerable<string> options, string preferred, string allOption) =>
        options.FirstOrDefault(option => string.Equals(option, preferred, StringComparison.OrdinalIgnoreCase)) ?? allOption;

    private IEnumerable<TimetableRedistributionRowItemViewModel> RowsInSelectedLevel()
    {
        string level = SelectedLevel;
        return level == AllLevelsOption
            ? _allRowItems
            : _allRowItems.Where(row => string.Equals(row.Level, level, StringComparison.OrdinalIgnoreCase));
    }

    private IEnumerable<TimetableRedistributionRowItemViewModel> RowsInSelectedSubject()
    {
        var rows = RowsInSelectedLevel();
        string subject = SelectedSubject;
        return subject == AllSubjectsOption
            ? rows
            : rows.Where(row => string.Equals(row.SubjectName, subject, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyFilters()
    {
        var query = RowsInSelectedSubject();

        if (!string.IsNullOrWhiteSpace(SelectedTeacher) && SelectedTeacher != AllTeachersOption)
        {
            query = query.Where(r => r.OriginalTeacherNames.Any(n => string.Equals(n, SelectedTeacher, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            string search = SearchText.Trim();
            query = query.Where(r =>
                r.ClassName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(r.Subgroup) && r.Subgroup.Contains(search, StringComparison.OrdinalIgnoreCase))
                || r.SubjectName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || r.OriginalTeacherLabel.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        _filteredRowItems = query.ToList();

        FilteredAssignmentsCount = _filteredRowItems.Count;
        ScheduledPeriodsCount = _filteredRowItems.Sum(r => r.WeeklyPeriodsCount);

        TotalPages = Math.Max(1, (int)Math.Ceiling((double)_filteredRowItems.Count / PageSize));
        CurrentPage = Math.Clamp(CurrentPage, 1, TotalPages);

        RenderCurrentPage();
    }

    private void RenderCurrentPage()
    {
        PagedRows.Clear();
        int skip = (CurrentPage - 1) * PageSize;
        var pageItems = _filteredRowItems.Skip(skip).Take(PageSize);
        foreach (var item in pageItems)
        {
            PagedRows.Add(item);
        }

        UpdatePaginationCommands();
    }

    private void UpdatePaginationCommands()
    {
        OnPropertyChanged(nameof(CanGoFirst));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanGoLast));
        FirstPageCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        LastPageCommand.NotifyCanExecuteChanged();
    }

    public void GoToFirstPage() => SetPage(1);
    public void GoToPreviousPage() => SetPage(CurrentPage - 1);
    public void GoToNextPage() => SetPage(CurrentPage + 1);
    public void GoToLastPage() => SetPage(TotalPages);

    public void SetPage(int page)
    {
        int clamped = Math.Clamp(page, 1, TotalPages);
        if (clamped != CurrentPage)
        {
            CurrentPage = clamped;
            RenderCurrentPage();
        }
    }

    private void OnRowSelectionChanged(TimetableRedistributionRowItemViewModel item)
    {
        if (Workspace is null || !_allRowItems.Contains(item))
        {
            return;
        }

        InvalidateGradeReview();
        if (item.SelectedTargetTeacher is null
            || item.DomainRow.IsAssignedTo(item.SelectedTargetTeacher))
        {
            _pendingAssignments.Remove(item.RowKey);
        }
        else
        {
            _pendingAssignments[item.RowKey] = item.SelectedTargetTeacher;
        }

        OnPropertyChanged(nameof(PendingChangesCount));
        NotifyCommandsCanExecute();
        RefreshValidationPreview();
    }

    /// <summary>
    /// Pure candidate validation query against shared ITimetableValidator and OtherCycleOccupancy.
    /// </summary>
    public TimetableRedistributionBatchResult BuildPreviewBatch()
    {
        if (Workspace is not { } workspace)
        {
            return TimetableRedistributionBatchResult.Empty(new TimetableDocument(), TimetableValidationResult.Valid);
        }

        var domainRows = _allRowItems.Select(i => i.DomainRow).ToList();
        return TimetableRedistributionBatchBuilder.BuildBatch(new RedistributionBatchRequest(
            DraftDocument: workspace.DraftDocument,
            Rows: domainRows,
            Reassignments: _pendingAssignments,
            Validator: _validator,
            BaselineDocument: workspace.BaselineDocument,
            OtherCycles: workspace.OtherCycles,
            Policy: workspace.Policy));
    }

    public void ApplyValidationPreview(TimetableRedistributionBatchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _validationErrors.Clear();

        if (Workspace is not { } workspace)
        {
            HasValidationConflicts = false;
            ValidationSummary = null;
            return;
        }

        if (!result.Success)
        {
            HasValidationConflicts = true;
            ValidationSummary = $"يوجد {result.Conflicts.Count} تعارض في التوزيع المقترح";
            foreach (string conflict in result.Conflicts)
            {
                _validationErrors.Add(conflict);
            }
        }
        else
        {
            HasValidationConflicts = false;
            ValidationSummary = _pendingAssignments.Count > 0 ? "التوزيع المقترح صالح بدون تعارضات" : null;
        }

        AnnotatePendingAssignments(result, workspace.CycleCode);
    }

    private void RefreshValidationPreview() =>
        ApplyValidationPreview(BuildPreviewBatch());

    private void AnnotatePendingAssignments(TimetableRedistributionBatchResult result, string currentCycleCode)
    {
        TimetableViolation[] conflicts = result.Success ? [] : result.ValidationResult.BlockingViolations
            .Where(violation => !violation.IsBaseline || violation.IsWorsened).ToArray();
        var unambiguousTeacherKeys = _pendingAssignments.Values
            .GroupBy(teacher => teacher.TeacherKey, StringComparer.OrdinalIgnoreCase)
            .Where(rows => rows.Count() == 1)
            .Select(rows => rows.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string defaultStatus = result.Success ? "صالح" : "راجع تعارضات التوزيع";

        foreach (var item in _allRowItems)
        {
            if (!_pendingAssignments.TryGetValue(item.RowKey, out var targetTeacher))
            {
                item.HasConflict = false;
                item.ValidationMessage = null;
                continue;
            }

            string? fallbackTeacherKey = unambiguousTeacherKeys.Contains(targetTeacher.TeacherKey) ? targetTeacher.TeacherKey : null;
            TimetableViolation? conflict = conflicts.FirstOrDefault(violation =>
                MatchesRow(violation, item, fallbackTeacherKey, currentCycleCode));
            item.HasConflict = conflict is not null;
            item.ValidationMessage = conflict?.Message ?? (targetTeacher.IsAlternativeSpecialty ? targetTeacher.Warning : defaultStatus);
        }
    }

    private static bool MatchesRow(
        TimetableViolation violation,
        TimetableRedistributionRowItemViewModel row,
        string? fallbackTeacherKey,
        string currentCycleCode)
    {
        if (violation.ActivityId is not null || violation.ConflictingActivityId is not null)
        {
            return (violation.ActivityId is { } activityId && row.ActivityIds.Contains(activityId))
                || (violation.ConflictingActivityId is { } conflictingId
                    && (string.IsNullOrWhiteSpace(violation.CycleCode)
                        || string.Equals(violation.CycleCode, currentCycleCode, StringComparison.OrdinalIgnoreCase))
                    && row.ActivityIds.Contains(conflictingId));
        }

        return fallbackTeacherKey is not null
            && string.Equals(violation.TeacherKey, fallbackTeacherKey, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Applies candidate batch to the shared ITimetableWorkspace as ONE atomic Undo unit.
    /// </summary>
    public async Task<bool> ApplyBatchAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!CanWrite || Workspace is null || _pendingAssignments.Count == 0 || (SyncGrades && !_gradeReviewValid))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();

        TimetableRedistributionBatchResult preview = BuildPreviewBatch();
        ApplyValidationPreview(preview);
        if (!preview.Success || preview.ChangeSet is null)
        {
            return false;
        }

        var reviewedIntents = SyncGrades
            ? GradeReviewItems.Where(item => item.CanSync).Select(item => item.ToGradeSyncIntent()).ToArray()
            : [];
        var superseded = Workspace.GradeSyncIntents.Where(intent => _allRowItems.Any(row =>
            _pendingAssignments.ContainsKey(row.RowKey)
            && string.Equals(row.ClassName, intent.ClassName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(row.SubjectCode, intent.SubjectCode, StringComparison.OrdinalIgnoreCase))).ToArray();
        var change = preview.ChangeSet;
        var applyResult = Workspace.ApplyChangeSet(new TimetableChangeSet(change.Kind, change.ResourceLabel,
            change.Description, change.ActivitiesToAdd, change.ActivitiesToUpdate, change.ActivityIdsToRemove,
            reviewedIntents, superseded));
        if (!applyResult.Success)
        {
            RefreshValidationPreview();
            return false;
        }

        _pendingAssignments.Clear();
        InvalidateGradeReview();
        RefreshFromWorkspace();
        NotifyStateChanged();

        return true;
    }

    /// <summary>
    /// Clears unapplied dropdown selections without discarding applied draft changes.
    /// </summary>
    public void ResetSelections()
    {
        if (_pendingAssignments.Count == 0)
        {
            return;
        }

        _pendingAssignments.Clear();
        InvalidateGradeReview();

        foreach (var item in _allRowItems)
        {
            item.SetSelectedWithoutNotify(null);
            item.HasConflict = false;
            item.ValidationMessage = null;
        }

        OnPropertyChanged(nameof(PendingChangesCount));
        NotifyCommandsCanExecute();
        RefreshValidationPreview();
    }

    public async Task<bool> SaveChangesAsync(CancellationToken ct = default)
    {
        if (!CanWrite || Workspace is null)
        {
            return false;
        }

        if (!Workspace.IsDirty)
        {
            return true;
        }

        using IDisposable busy = BeginBusy();

        ITimetableSaveService effectiveSaveService = IsPilotActive ? _pilotSaveService! : _saveService;
        var result = await Workspace.SaveAsync(effectiveSaveService, operationSummary: "Redistribution save", ct: ct)
            .ConfigureAwait(true);

        if (!result.Success)
        {
            string errorText = result.ErrorMessage ?? "تعذر حفظ جدول الحصص.";
            if (result.FailureException is { } failureEx)
            {
                UserError described = DescribeError(failureEx);
                if (!string.IsNullOrEmpty(described.ReferenceSuffix))
                {
                    errorText += described.ReferenceSuffix;
                }
            }

            if (result.Status == TimetableSaveStatus.ValidationFailed && result.ValidationResult is not null)
            {
                _validationErrors.Clear();
                foreach (string conflict in result.ValidationResult.BlockingViolations
                    .Where(v => !v.IsBaseline || v.IsWorsened)
                    .Select(v => v.Message)
                    .Where(m => !string.IsNullOrWhiteSpace(m))
                    .Distinct(StringComparer.Ordinal))
                {
                    _validationErrors.Add(conflict);
                }

                HasValidationConflicts = _validationErrors.Count > 0;
            }

            ValidationSummary = errorText;
            _messages?.Toast(errorText, MessageSeverity.Error);
        }
        else
        {
            _validationErrors.Clear();
            HasValidationConflicts = false;
            ValidationSummary = "تم حفظ التعديلات بنجاح.";
        }

        NotifyStateChanged();
        return result.Success;
    }

    public void CancelChanges()
    {
        if (!CanMutate || Workspace is null)
        {
            return;
        }

        Workspace.CancelChanges();
        _pendingAssignments.Clear();
        InvalidateGradeReview();
        RefreshFromWorkspace();
        NotifyStateChanged();
    }

    public void Undo()
    {
        if (!CanUndo || Workspace is null)
        {
            return;
        }

        Workspace.Undo();
        RefreshFromWorkspace();
        NotifyStateChanged();
    }

    public void Redo()
    {
        if (!CanRedo || Workspace is null)
        {
            return;
        }

        Workspace.Redo();
        RefreshFromWorkspace();
        NotifyStateChanged();
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        if (Workspace is not { } workspace || _output is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        await _output.PrintPreparedAsync(
            () => CaptureRedistributionSnapshot(workspace),
            _identityStore,
            ct).ConfigureAwait(true);
    }

    private TimetablePdfSnapshot CaptureRedistributionSnapshot(ITimetableWorkspace workspace)
    {
        var rows = _filteredRowItems.Select(row => row.DomainRow with { TargetTeacher = row.SelectedTargetTeacher }).ToArray();
        string context = $"المستوى: {SelectedLevel} — المادة: {SelectedSubject} — الأستاذ: {SelectedTeacher} — البحث: {SearchText}";
        return TimetablePdfSnapshot.Capture(new TimetablePrintRequest(
            workspace.SchoolYear,
            workspace.CycleCode,
            workspace.IsDirty,
            TimetableOutputKind.Redistribution,
            TimetablePdfSnapshot.RedistributionTitle,
            workspace.DraftDocument,
            rows)
        {
            ShowSeal = false,
        }, _clock.GetLocalNow(), context);
    }

    private async Task ExportAsync(TimetableChangeReportFormat? format, CancellationToken ct)
    {
        if (Workspace is not { } workspace || _output is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        if (format is { } reportFormat)
        {
            await _output.ExportChangesAsync(workspace, reportFormat, ct).ConfigureAwait(true);
        }
        else
        {
            await _output.ExportTeachersXmlAsync(workspace, ct).ConfigureAwait(true);
        }
    }

    private async Task PreviewPdfAsync(CancellationToken ct)
    {
        if (Workspace is not { } workspace || _documents is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        PreviewAdmission result = _output is not null
            ? await _output.PreviewPdfAsync(
                () => CaptureRedistributionSnapshot(workspace),
                _documents,
                _identityStore,
                admission.Token).ConfigureAwait(true)
            : await TimetableOutputService.OpenPreparedPdfAsync(
                () => CaptureRedistributionSnapshot(workspace),
                _documents,
                _identityStore,
                admission.Token).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(result, _messages, message => ValidationSummary = message);
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(PendingChangesCount));
        NotifyCommandsCanExecute();
    }

    private void NotifyCommandsCanExecute()
    {
        OnPropertyChanged(nameof(CanMutate));
        OnPropertyChanged(nameof(CanApplyBatch));
        OnPropertyChanged(nameof(CanSyncGrades));
        ReviewGradesCommand.NotifyCanExecuteChanged();
        CancelChangesCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        PdfPreviewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowImport));
        OpenImportCommand.NotifyCanExecuteChanged();
        ExportXmlCommand.NotifyCanExecuteChanged();
        ExportCsvCommand.NotifyCanExecuteChanged();
        ExportJsonCommand.NotifyCanExecuteChanged();
        ApplyBatchCommand.NotifyCanExecuteChanged();
        ResetSelectionsCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy) && ReviewGradesCommand is not null)
        {
            NotifyStateChanged();
        }
    }

    private void RefreshImportVisibility()
    {
        OnPropertyChanged(nameof(ShowImport));
        OpenImportCommand.NotifyCanExecuteChanged();
    }

    private void InvalidateGradeReview()
    {
        CancellationTokenSource? previousReview = _gradeReviewCancellation;
        _gradeReviewCancellation = null;
        _gradeReviewValid = false;
        previousReview?.Cancel();
        GradeReviewItems.Clear();
        GradeReviewMessages.Clear();
        ReviewGradesCommand?.NotifyCanExecuteChanged();
        ApplyBatchCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyBatch));
    }

    private async Task ReviewGradesAsync(CancellationToken ct)
    {
        if (!CanWrite || !SyncGrades || Workspace is not { } workspace
            || _actorProvider is null || (!IsPilotActive && _gradeReviewService is null))
        {
            return;
        }

        InvalidateGradeReview();
        int[] semesters = new[] { SemesterOne ? 1 : 0, SemesterTwo ? 2 : 0 }.Where(s => s > 0).ToArray();
        if (semesters.Length == 0)
        {
            return;
        }

        using var reviewCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, _pageLifetime);
        _gradeReviewCancellation = reviewCancellation;
        CancellationToken token = reviewCancellation.Token;
        try
        {
            var pendingRows = _allRowItems.Where(row => _pendingAssignments.ContainsKey(row.RowKey)).ToArray();
            var reviews = new List<GradeSyncReviewItem>(pendingRows.Length);

            if (IsPilotActive)
            {
                if (pendingRows.Length > 0)
                {
                    GradeImpactCandidateDto[] candidates = pendingRows
                        .Select(row => BuildGradeImpactCandidate(workspace, row, semesters))
                        .ToArray();
                    IReadOnlyList<GradeSyncReviewItem> serverReviews = await _pilotGateway!
                        .EvaluateGradeImpactAsync(workspace.SchoolYear, workspace.CycleCode, candidates, token)
                        .ConfigureAwait(true);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(workspace, Workspace))
                    {
                        return;
                    }

                    for (int i = 0; i < Math.Min(pendingRows.Length, serverReviews.Count); i++)
                    {
                        GradeSyncReviewItem review = serverReviews[i];
                        reviews.Add(pendingRows[i].OriginalTeacherKeys.Count == 1
                            ? review
                            : review with { CanSync = false, Reason = "تعدد الأساتذة: لا يمكن إثبات إسناد النقط بدقة." });
                    }
                }
            }
            else
            {
                foreach (var row in pendingRows)
                {
                    token.ThrowIfCancellationRequested();
                    GradeSyncReviewItem review = await EvaluateGradeReviewRowAsync(workspace, row, semesters, token).ConfigureAwait(true);
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(workspace, Workspace))
                    {
                        return;
                    }

                    reviews.Add(review);
                }
            }

            foreach (var review in reviews)
            {
                GradeReviewItems.Add(review);
                GradeReviewMessages.Add($"{review.ClassName} — {review.SubjectName}: {review.OldTeacherName} ← {review.NewTeacherName}؛ {review.MatchedRecordsCount} سجل؛ {review.Reason ?? "جاهز للمزامنة عند الحفظ"}");
            }

            _gradeReviewValid = true;
            NotifyCommandsCanExecute();
        }
        catch (Exception) when (token.IsCancellationRequested || !ReferenceEquals(workspace, Workspace))
        {
            // Errors from obsolete grade queries no longer describe the selected assignments.
        }
        finally
        {
            if (ReferenceEquals(_gradeReviewCancellation, reviewCancellation))
            {
                _gradeReviewCancellation = null;
            }
        }
    }

    private GradeImpactCandidateDto BuildGradeImpactCandidate(
        ITimetableWorkspace workspace,
        TimetableRedistributionRowItemViewModel row,
        int[] semesters)
    {
        var target = _pendingAssignments[row.RowKey];
        TimetableActivity[] activities = workspace.DraftDocument.Activities.Where(a => row.ActivityIds.Contains(a.Id)).ToArray();
        var previous = workspace.GradeSyncIntents.FirstOrDefault(intent =>
            string.Equals(intent.ClassName, row.ClassName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(intent.SubjectCode, row.SubjectCode, StringComparison.OrdinalIgnoreCase));
        TeacherIdentity? source = previous is not null
            ? workspace.BaselineDocument.ResolveTeacher(previous.OldTeacherKey)
            : activities.FirstOrDefault()?.Teacher ?? (row.PrimaryTeacherKey is { } key ? workspace.DraftDocument.ResolveTeacher(key) : null);

        TimetableStudentGroupDto[] groups = activities
            .SelectMany(a => a.StudentGroups)
            .Distinct()
            .Select(g => new TimetableStudentGroupDto(g.ClassName, g.Subgroup, g.OriginalLabel))
            .ToArray();

        return new GradeImpactCandidateDto(
            ClassName: row.ClassName,
            SubjectCode: row.SubjectCode,
            SubjectName: row.SubjectName,
            OldTeacherKey: source?.TeacherKey ?? string.Empty,
            OldTeacherId: source?.TeacherId,
            OldTeacherName: source?.GetSafeDisplayName(),
            NewTeacherKey: target.TeacherKey,
            NewTeacherId: target.TeacherId,
            NewTeacherName: target.DisplayName,
            StudentGroups: groups,
            AttributableStudentCodes: null,
            SelectedSemesters: semesters);
    }

    private async Task<GradeSyncReviewItem> EvaluateGradeReviewRowAsync(
        ITimetableWorkspace workspace, TimetableRedistributionRowItemViewModel row, int[] semesters, CancellationToken ct)
    {
        var target = _pendingAssignments[row.RowKey];
        TimetableActivity[] activities = workspace.DraftDocument.Activities.Where(a => row.ActivityIds.Contains(a.Id)).ToArray();
        var previous = workspace.GradeSyncIntents.FirstOrDefault(intent =>
            string.Equals(intent.ClassName, row.ClassName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(intent.SubjectCode, row.SubjectCode, StringComparison.OrdinalIgnoreCase));
        TeacherIdentity? source = previous is not null
            ? workspace.BaselineDocument.ResolveTeacher(previous.OldTeacherKey)
            : activities.FirstOrDefault()?.Teacher ?? (row.PrimaryTeacherKey is { } key ? workspace.DraftDocument.ResolveTeacher(key) : null);

        GradeSyncReviewItem review = await _gradeReviewService!.EvaluateCandidateAsync(
            workspace.SchoolYear, workspace.CycleCode, row.ClassName, row.SubjectCode, row.SubjectName,
            source?.TeacherKey ?? "", source?.TeacherId, source?.GetSafeDisplayName(),
            target.TeacherKey, target.TeacherId, target.DisplayName,
            activities.SelectMany(a => a.StudentGroups).Distinct().ToArray(), semesters, _actorProvider!.Current, ct: ct).ConfigureAwait(true);
        return row.OriginalTeacherKeys.Count == 1
            ? review
            : review with { CanSync = false, Reason = "تعدد الأساتذة: لا يمكن إثبات إسناد النقط بدقة." };
    }

    public override void Dispose()
    {
        if (_subscribedWorkspace is not null)
        {
            _subscribedWorkspace.DraftChanged -= OnWorkspaceDraftChanged;
            _subscribedWorkspace = null;
        }
        base.Dispose();
    }
}
