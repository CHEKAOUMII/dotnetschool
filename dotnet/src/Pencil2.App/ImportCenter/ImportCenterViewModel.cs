// M11 Import Center ViewModel.
// Implements Card-per-type UI, safe Preview-Review-Commit pipeline, Attadbir safeguards
// (stale-file check, departed students, order prerequisites), report export, and localized resx messages.
using System.Collections.ObjectModel;
using Pencil2.Domain.Importing;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Audit;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel : PageViewModel, IPageActivation, INavigationTarget
{
    private readonly INavigationService? _navigation;
    private readonly IAsyncRelayCommand _returnToSourceCommand;
    private ImportKind? _requestedKind;
    private readonly ImportPipeline _pipeline;
    private readonly IStudentRepository _studentRepo;
    private readonly IStudentYearClear _studentYearClear;
    private readonly ISchoolIdentityStore _schoolIdentityStore;
    private readonly IActorProvider _actorProvider;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly RecentImportHistoryLoader _recentHistory;
    private readonly IUserPrompts _prompts;
    private readonly ILocalizer _localizer;
    private readonly ICycleProvider? _cycleProvider;
    private readonly GradeService? _gradeService;
    private readonly IGradeImportUndo? _gradeUndo;
    private readonly ITeacherImportStore? _teacherImportStore;
    private readonly ITimetableDataStore? _timetableDataStore;
    private readonly FetTeacherMappingService? _fetTeacherMappingService;
    private readonly FetSubjectMappingService? _fetSubjectMappingService;
    private readonly FetSectionMappingService? _fetSectionMappingService;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly IImportLifecycleAuditSink? _importAuditSink;
    private readonly AbsenceService? _absenceService;
    private readonly DatabaseLifecycle? _databaseLifecycle;
    private readonly IMessageService? _messages;
    private readonly TimeProvider? _clock;
    private readonly CorrectionExecution? _corrections;
    private readonly IImportCenterPilotGateway? _pilotGateway;
    private readonly PilotSessionState? _pilotSession;
    private readonly HashSet<ImportKind> _serverAvailableKinds = new(
    [
        ImportKind.MassarStudents,
        ImportKind.PprTeachers,
        ImportKind.FetTimetable,
        ImportKind.Grades,
        ImportKind.Absences,
        ImportKind.StudentStatus,
        ImportKind.StudentArrivals,
        ImportKind.StudentDepartures,
    ]);
    private ImportCenterStateResponse? _lastServerState;
    private string? _pilotStageToken;
    private string? _pilotUploadId;
    private string? _pilotPreviewSourceSha256;
    private readonly PilotImportCommitCoordinator _pilotCommitCoordinator = new();

    private readonly IAsyncRelayCommand _previewCommand;
    private readonly IAsyncRelayCommand _commitCommand;
    private readonly IRelayCommand _pickFileCommand;
    private readonly IAsyncRelayCommand _clearCommand;
    private readonly IRelayCommand _exportReportCommand;
    private readonly IRelayCommand _copyReportCommand;
    private readonly IAsyncRelayCommand<object?> _selectCardCommand;
    private readonly IAsyncRelayCommand _applyDepartedStatusCommand;
    private readonly IRelayCommand _skipDepartedCommand;
    private readonly IAsyncRelayCommand<object?> _undoGradeImportCommand;
    private readonly IAsyncRelayCommand _loadRecentImportsCommand;


    private DestinationSwitch? _switchTarget;
    private bool _canSwitch;
    private string _switchTargetText = string.Empty;
    private string _switchStudentsNote = string.Empty;
    private string _switchNotAllowedText = string.Empty;

    private ImportTypeCardViewModel? _selectedCard;
    private ImportTypeCardViewModel? _recommendedCard;
    private string _filePath = string.Empty;
    private ImportReviewReport? _review;
    private string? _destinationConfirmation;
    private string? _pilotDestinationStatus;
    private bool _pilotDestinationSchoolNameProvisional;
    private SchoolNameSuggestionDto? _schoolNameSuggestion;
    private SchoolNameUpdateAction _selectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
    private string _manualSchoolNameInput = string.Empty;
    private ImportStageToken? _stageToken;
    private long _singlePreviewRevision;

    private string _statusKey = "Import_Idle";
    private string? _failureMessage;
    private bool _destinationContextFailed;
    private string _rejectFilter = string.Empty;
    private bool _isRecentImportsExpanded;
    private int _recentImportsRevision;
    private int _destinationRevision;
    private bool _committingSingle;

    private bool _isStaleFileWarningVisible;
    private bool _acknowledgeStaleFile;
    private string? _staleFileWarningMessage;

    public ImportCenterViewModel(
        ImportPipeline pipeline,
        IStudentRepository studentRepo,
        IStudentYearClear studentYearClear,
        ISchoolIdentityStore schoolIdentityStore,
        IActorProvider actorProvider,
        IAuditReader auditReader,
        IUserPrompts prompts,
        ILocalizer localizer,
        ISchoolYearProvider schoolYearProvider,
        ICommandErrorSink errors,
        ICycleProvider? cycleProvider = null,
        INotesCcIdentityProbe? identityProbe = null,
        GradeService? gradeService = null,
        IGradeImportUndo? gradeUndo = null,
        ITeacherImportStore? teacherImportStore = null,
        ITimetableDataStore? timetableDataStore = null,
        FetTeacherMappingService? fetTeacherMappingService = null,
        FetSubjectMappingService? fetSubjectMappingService = null,
        FetSectionMappingService? fetSectionMappingService = null,
        IUnitOfWork? unitOfWork = null,
        IImportLifecycleAuditSink? importAuditSink = null,
        AbsenceService? absenceService = null,
        DatabaseLifecycle? databaseLifecycle = null,
        IMessageService? messages = null,
        TimeProvider? clock = null,
        CorrectionExecution? corrections = null,
        ImportBatchHistoryService? attemptHistory = null,
        INavigationService? navigation = null,
        SchoolCalendarService? schoolCalendarService = null,
        ISchoolCalendar? schoolCalendar = null,
        IMassarAbsenceIdentityProbe? absenceIdentityProbe = null,
        IImportCenterPilotGateway? pilotGateway = null,
        PilotSessionState? pilotSession = null,
        IStudentAccessWorkbook? studentAccessWorkbook = null,
        StudentAccessCodesHandoffStore? studentAccessHandoffStore = null)
        : base(errors)
    {
        _pipeline = pipeline;
        _studentRepo = studentRepo;
        _studentYearClear = studentYearClear;
        _schoolIdentityStore = schoolIdentityStore;
        _actorProvider = actorProvider;
        _schoolYearProvider = schoolYearProvider;
        _recentHistory = new RecentImportHistoryLoader(
            auditReader, attemptHistory, gradeUndo, localizer, ErrorSink);
        _prompts = prompts;
        _localizer = localizer;
        _navigation = navigation;
        _returnToSourceCommand = GuardedCommand(ReturnToSourceAsync,
            () => !IsBusy && IsContextualImport && _navigation?.CanGoBack == true);
        _cycleProvider = cycleProvider;
        _identityProbe = identityProbe;
        _absenceIdentityProbe = absenceIdentityProbe;
        _gradeService = gradeService;
        _gradeUndo = gradeUndo;
        _teacherImportStore = teacherImportStore;
        _timetableDataStore = timetableDataStore;
        _fetTeacherMappingService = fetTeacherMappingService;
        _fetSubjectMappingService = fetSubjectMappingService;
        _fetSectionMappingService = fetSectionMappingService;
        _unitOfWork = unitOfWork;
        _importAuditSink = importAuditSink;
        _absenceService = absenceService;
        _databaseLifecycle = databaseLifecycle;
        _messages = messages;
        _clock = clock;
        _corrections = corrections;
        _schoolCalendarService = schoolCalendarService;
        _schoolCalendar = schoolCalendar;
        _pilotGateway = pilotGateway;
        _pilotSession = pilotSession;
        _studentAccessWorkbook = studentAccessWorkbook;
        if (studentAccessHandoffStore is not null)
        {
            _studentAccessHandoff.ReplaceStore(studentAccessHandoffStore);
        }
        ReopenSchoolYearCommand = GuardedCommand(ct => ChangeHistoricalYearStateAsync(reopen: true, ct));
        CloseSchoolYearCommand = GuardedCommand(ct => ChangeHistoricalYearStateAsync(reopen: false, ct));

        _previewCommand = GuardedCommand(
            ct => PreviewAsync(ct),
            () => !IsBusy && CanEditPilotQueueConfirmation && !IsStudentAccessCodesCard && (FilePath.Length > 0 || HasBatch || HasAbsenceBatch)
                && SelectedCard?.IsEnabled == true);
        PreviewCommand = _previewCommand;
        // H4: the view binds SelectCardCommand on every card; without it only the
        // initially selected card could ever be used.
        _selectCardCommand = GuardedCommand<object?>(
            (parameter, _) =>
            {
                if (parameter is ImportTypeCardViewModel { IsEnabled: true } card)
                {
                    SelectedCard = card;
                    IsImportDialogOpen = card.IsEnabled;
                }

                return Task.CompletedTask;
            },
            parameter => !IsBusy && parameter is ImportTypeCardViewModel { IsEnabled: true });
        SelectCardCommand = _selectCardCommand;
        OpenImportCommand = GuardedSyncCommand(
            () => IsImportDialogOpen = true, () => !IsBusy && SelectedCard?.IsEnabled == true);
        CloseImportCommand = GuardedSyncCommand(CloseImportDialog, () => !IsBusy || IsPilotQueuePreviewing);
        ResetImportCommand = GuardedSyncCommand(ResetImportFile, () => !IsBusy && CanEditPilotQueueConfirmation && !IsBatchRunning && !IsAbsenceBatchRunning);
        OpenStudentListCommand = GuardedCommand(OpenStudentListAsync, () => !IsBusy && !HasDepartedStudents);
        _commitCommand = GuardedCommand(ct => CommitAsync(ct), () => CanCommit);
        CommitCommand = _commitCommand;
        _pickFileCommand = GuardedSyncCommand(PickFile, () => !IsBusy && CanEditPilotQueueConfirmation && SelectedCard?.IsEnabled == true);
        PickFileCommand = _pickFileCommand;
        _clearCommand = GuardedCommand(
            ct => ClearDataAsync(ct),
            () => !IsBusy && CanClearSelectedCard);
        ClearCommand = _clearCommand;
        _exportReportCommand = GuardedSyncCommand(
            ExportReport, () => BuildCurrentReport()?.HasRejects == true);
        ExportReportCommand = _exportReportCommand;
        _copyReportCommand = GuardedSyncCommand(CopyReport, () => BuildCurrentReport() is not null);
        CopyReportCommand = _copyReportCommand;
        _applyDepartedStatusCommand = GuardedCommand(
            ct => ApplyDepartedStatusAsync(ct), () => !IsBusy && DepartedStudents.Count > 0);
        ApplyDepartedStatusCommand = _applyDepartedStatusCommand;
        _skipDepartedCommand = GuardedSyncCommand(SkipDeparted, () => DepartedStudents.Count > 0);
        SkipDepartedCommand = _skipDepartedCommand;
        _undoGradeImportCommand = GuardedCommand<object?>(
            (parameter, ct) => UndoGradeImportAsync(EligibleGradeBatchId(parameter), ct),
            parameter => !IsBusy && EligibleGradeBatchId(parameter).HasValue);
        UndoGradeImportCommand = _undoGradeImportCommand;
        _loadRecentImportsCommand = GuardedCommand(LoadRecentImportsOnDemandAsync);

        InitializeBatchCommands();
        InitializeAbsenceBatchCommands();
        InitializePilotQueueCommands();
        InitializeFetMappingCommands();
        InitializeCards();
        InitializeStudentAccessCodesCommands();
    }

    /// <summary>Called by the shell each time the page is shown.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        await RefreshStateAsync(ct).ConfigureAwait(true);
    }

    public object? NavigationParameter =>
        _isStudentAccessContextual && _studentAccessHandoff.CurrentId is Guid id
            ? new StudentAccessCodesNavigationRequest(id)
            : _requestedKind;
    public bool IsContextualImport => _requestedKind.HasValue || _isStudentAccessContextual;
    public string PageTitle => IsContextualImport && SelectedCard is { } card
        ? _localizer.GetString("Import_ContextTitle", card.Title)
        : _localizer.GetString("Nav.settings-imports");
    public ICommand ReturnToSourceCommand => _returnToSourceCommand;

    public void SetNavigationParameter(object? parameter)
    {
        if (parameter is StudentAccessCodesNavigationRequest request)
        {
            _requestedKind = null;
            _isStudentAccessContextual = true;
            _studentAccessHandoff.Adopt(request.HandoffId);
            FilePath = string.Empty;
            SelectedCard = StudentAccessCodesCard;
            IsImportDialogOpen = StudentAccessCodesCard is not null;
            OnPropertyChanged(nameof(IsContextualImport));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(IsClearVisible));
            _returnToSourceCommand.NotifyCanExecuteChanged();
            return;
        }

        ImportKind? kind = parameter is ImportKind requested ? requested : null;
        if (!_isStudentAccessContextual && _requestedKind == kind)
        {
            return;
        }

        ResetStudentAccessContext();
        var card = kind.HasValue ? Cards.FirstOrDefault(c => c.Kind == kind.Value) : null;
        _requestedKind = kind;
        FilePath = string.Empty;
        SelectedCard = kind.HasValue ? card : Cards.FirstOrDefault();
        IsImportDialogOpen = card?.IsEnabled == true;
        OnPropertyChanged(nameof(IsContextualImport));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(IsClearVisible));
        _returnToSourceCommand.NotifyCanExecuteChanged();
    }

    private async Task ReturnToSourceAsync(CancellationToken ct)
    {
        if (_navigation?.CurrentViewModel == this)
        {
            // Going back without viewing cancels a pending access-codes hand-off.
            ClearStudentAccessLoad();
            await _navigation.GoBackAsync(ct).ConfigureAwait(true);
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy) || string.IsNullOrEmpty(e.PropertyName))
        {
            OnPropertyChanged(nameof(ShowImportBusyOverlay));
            OnPropertyChanged(nameof(CanEditPilotQueueConfirmation));
            NotifyBusyDependentCommands();
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(SelectedCard):
                OpenImportCommand.NotifyCanExecuteChanged();
                _previewCommand.NotifyCanExecuteChanged();
                _pickFileCommand.NotifyCanExecuteChanged();
                _clearCommand.NotifyCanExecuteChanged();
                _loadFilesCommand.NotifyCanExecuteChanged();
                _chooseFolderCommand.NotifyCanExecuteChanged();
                NotifyStudentAccessCommands();
                break;
            case nameof(FilePath):
            case nameof(HasBatch):
            case nameof(HasAbsenceBatch):
                _previewCommand.NotifyCanExecuteChanged();
                NotifyImportCompletionChanged();
                break;
            case nameof(IsBatchRunning):
            case nameof(IsAbsenceBatchRunning):
                ResetImportCommand.NotifyCanExecuteChanged();
                NotifyImportCompletionChanged();
                break;
            case nameof(IsCommitOutcomeUncertain):
            case nameof(HasPilotQueue):
                OnPropertyChanged(nameof(CanEditPilotQueueConfirmation));
                OnPropertyChanged(nameof(CanCommit));
                _pickFileCommand.NotifyCanExecuteChanged();
                ResetImportCommand.NotifyCanExecuteChanged();
                goto case nameof(IsPilotQueueInProgress);
            case nameof(IsPilotQueueInProgress):
            case nameof(ActivePilotQueueItem):
                _skipPilotQueueFileCommand?.NotifyCanExecuteChanged();
                _cancelPilotQueueRemainingCommand?.NotifyCanExecuteChanged();
                _previewCommand.NotifyCanExecuteChanged();
                break;
            case nameof(BatchNotice):
            case nameof(BatchReadyCount):
            case nameof(BatchPendingCount):
            case nameof(BatchCommittedCount):
            case nameof(AbsenceBatchToast):
            case nameof(AbsenceBatchSummary):
            case nameof(HasStudentAccessResult):
            case nameof(StudentAccessResultText):
                NotifyImportCompletionChanged();
                break;
            case nameof(CanCommit):
                _commitCommand.NotifyCanExecuteChanged();
                break;
            case nameof(CanCommitBatch):
                _commitAllCommand.NotifyCanExecuteChanged();
                break;
            case nameof(Review):
                _exportReportCommand.NotifyCanExecuteChanged();
                _copyReportCommand.NotifyCanExecuteChanged();
                break;
            case nameof(HasDepartedStudents):
                OpenStudentListCommand.NotifyCanExecuteChanged();
                _applyDepartedStatusCommand.NotifyCanExecuteChanged();
                _skipDepartedCommand.NotifyCanExecuteChanged();
                break;
            case nameof(IsMappingPanelVisible):
            case nameof(MappingStep):
                NotifyFetMappingCommands();
                break;
        }
    }

    private void NotifyBusyDependentCommands()
    {
        _returnToSourceCommand.NotifyCanExecuteChanged();
        _previewCommand.NotifyCanExecuteChanged();
        _selectCardCommand.NotifyCanExecuteChanged();
        OpenImportCommand.NotifyCanExecuteChanged();
        CloseImportCommand.NotifyCanExecuteChanged();
        ResetImportCommand.NotifyCanExecuteChanged();
        OpenStudentListCommand.NotifyCanExecuteChanged();
        _commitCommand.NotifyCanExecuteChanged();
        _pickFileCommand.NotifyCanExecuteChanged();
        _clearCommand.NotifyCanExecuteChanged();
        _applyDepartedStatusCommand.NotifyCanExecuteChanged();
        _undoGradeImportCommand.NotifyCanExecuteChanged();
        _loadFilesCommand.NotifyCanExecuteChanged();
        _chooseFolderCommand.NotifyCanExecuteChanged();
        _commitAllCommand.NotifyCanExecuteChanged();
        _commitAllAbsencesCommand?.NotifyCanExecuteChanged();
        _loadAbsencesBatchCommand?.NotifyCanExecuteChanged();
        _clearAbsenceBatchCommand?.NotifyCanExecuteChanged();
        _skipPilotQueueFileCommand?.NotifyCanExecuteChanged();
        _cancelPilotQueueRemainingCommand?.NotifyCanExecuteChanged();
        NotifyFetMappingCommands();
        NotifyStudentAccessCommands();
    }

    public ObservableCollection<ImportTypeCardViewModel> Cards { get; } = new();
    public ObservableCollection<RowReject> Rejects { get; } = new();
    public ObservableCollection<RowReject> ReviewWarnings { get; } = new();
    public ObservableCollection<RowReject> FilteredRejects { get; } = new();
    public ObservableCollection<string> UnmappableCodes { get; } = new();
    public ObservableCollection<DepartedStudentItem> DepartedStudents { get; } = new();
    public ObservableCollection<RecentImportItem> RecentImports { get; } = new();
    internal Task? RecentImportsLoad => _loadRecentImportsCommand.ExecutionTask;

    public bool IsRecentImportsExpanded
    {
        get => _isRecentImportsExpanded;
        set
        {
            if (SetProperty(ref _isRecentImportsExpanded, value) && value)
            {
                _loadRecentImportsCommand.Execute(null);
            }
        }
    }

    public ImportTypeCardViewModel? SelectedCard
    {
        get => _selectedCard;
        set
        {
            if (SetProperty(ref _selectedCard, value))
            {
                IsImportDialogOpen = false;
                FilePath = string.Empty;
                RejectFilter = string.Empty;
                foreach (var c in Cards)
                {
                    c.IsSelected = (c == value);
                }
                DiscardSingleStage();
                ClearBatch();
                ClearAbsenceBatch();
                ClearPilotQueue();
                IsStaleFileWarningVisible = false;
                AcknowledgeStaleFile = false;
                ClearSwitchBanner();
                StatusKey = "Import_Idle";
                FailureMessage = null;
                OnPropertyChanged(nameof(IsGradesCard));
                OnPropertyChanged(nameof(CanBatchGrades));
                OnPropertyChanged(nameof(CanChooseBatchFolder));
                OnPropertyChanged(nameof(IsAbsencesCard));
                OnPropertyChanged(nameof(CanBatchAbsences));
                OnPropertyChanged(nameof(IsClearVisible));
                OnPropertyChanged(nameof(IsStudentAccessCodesCard));
                ClearStudentAccessResultOnly();
                NotifyStudentRosterScopeChanged();
            }
        }
    }

    public ImportTypeCardViewModel? RecommendedCard
    {
        get => _recommendedCard;
        private set => SetProperty(ref _recommendedCard, value);
    }

    private bool IsPilotMode => _pilotSession?.IsPilotMode == true || _pilotGateway is not null;

    public bool IsGradesCard => SelectedCard?.Kind == ImportKind.Grades;
    public bool IsAbsencesCard => SelectedCard?.Kind == ImportKind.Absences;
    public bool CanBatchAbsences => !IsPilotMode && IsAbsencesCard;

    public bool IsClearVisible => !IsPilotMode && !IsContextualImport
        && SelectedCard?.Kind is ImportKind.MassarStudents or ImportKind.FetTimetable;

    /// <summary>True when the Grades card can use the batch path (the probe is wired).</summary>
    public bool CanBatchGrades => !IsPilotMode && IsGradesCard && _identityProbe is not null;

    public bool CanChooseBatchFolder => !IsPilotMode && (CanBatchGrades || CanBatchAbsences);

    public string FilePath
    {
        get => _filePath;
        set
        {
            if (SetProperty(ref _filePath, value))
            {
                DiscardSingleStage();
                FailureMessage = null;
            }
        }
    }

    public ImportReviewReport? Review
    {
        get => _review;
        private set
        {
            if (SetProperty(ref _review, value))
            {
                if (value is null)
                {
                    _destinationConfirmation = null;
                    ImportResult = null;
                    _committedImportResult = null;
                }
                OnPropertyChanged(nameof(HasReview));
                // The single-file commit button binds to IsSingleReview, which derives from Review.
                OnPropertyChanged(nameof(IsSingleReview));
                OnPropertyChanged(nameof(HasDiff));
                OnPropertyChanged(nameof(Diff));
                OnPropertyChanged(nameof(HasPprSummary));
                OnPropertyChanged(nameof(PprSummaryText));
                OnPropertyChanged(nameof(ReviewWarningsCountText));
                OnPropertyChanged(nameof(RequiresChangeConfirmation));
                OnPropertyChanged(nameof(IsSingleConfirmationVisible));
                OnPropertyChanged(nameof(ConfirmationText));
                OnPropertyChanged(nameof(CanCommit));
                NotifyStudentRosterScopeChanged();
                _copyReportCommand.NotifyCanExecuteChanged();
                _exportReportCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasReview => _review is not null;

    public bool HasDiff => _review?.Diff is not null;

    public GradeDiff? Diff => _review?.Diff;

    public bool HasPprSummary => Review?.PprSummary is not null;

    public string PprSummaryText => Review?.PprSummary is { } summary
        ? _localizer.GetString("Import_Ppr_TeacherSummary", summary.New, summary.Changed, summary.Unchanged)
        : string.Empty;

    internal void SetPreviewForTesting(ImportReviewReport review, IReadOnlyList<ImportRow>? rows = null)
    {
        DiscardSingleStage();
        Review = review;
        _stageToken = rows is not null
            ? _pipeline.RegisterStageForTesting(review.Kind, review.FileName, rows, review, Context)
            : null;
        ChangesConfirmed = false;
        ClearSwitchBanner();
        OnPropertyChanged(nameof(CanCommit));
    }

    private void DiscardSingleStage()
    {
        _singlePreviewRevision++;
        bool hadPilotStage = !string.IsNullOrWhiteSpace(_pilotStageToken);
        _pilotStageToken = null;
        _pilotUploadId = null;
        _pilotPreviewSourceSha256 = null;
        ClearSchoolNameSuggestion();
        _pilotCommitCoordinator.ClearPending();
        IsCommitOutcomeUncertain = false;
        _committedImportResult = null;
        ImportStageToken? token = _stageToken;
        _stageToken = null;
        if (token is not null)
        {
            _pipeline.DiscardStage(token);
        }

        if (token is not null || hadPilotStage)
        {
            OnPropertyChanged(nameof(CanCommit));
            _commitCommand.NotifyCanExecuteChanged();
        }
    }

    internal ImportStageToken? StageTokenForTesting =>
        _stageToken ?? SelectedBatchFile?.Token ?? SelectedAbsenceBatchFile?.StageToken;

    private ImportContext _context = new(string.Empty, string.Empty, string.Empty, 0);
    public ImportContext Context
    {
        get => _context;
        set
        {
            bool hadDestination = HasImportDestination;
            bool sameDestinationIdentity = string.Equals(_context.SchoolYear, value.SchoolYear, StringComparison.Ordinal)
                && string.Equals(_context.InstitutionCode, value.InstitutionCode, StringComparison.Ordinal)
                && string.Equals(_context.CycleCode, value.CycleCode, StringComparison.Ordinal)
                && _context.ActorUserId == value.ActorUserId;
            if (SetProperty(ref _context, value))
            {
                if (!(_committingSingle && sameDestinationIdentity))
                {
                    // A queue bound to another year/cycle/account/session is
                    // cancelled and cleared so no late result can land on it.
                    if (HasPilotQueue)
                    {
                        ClearPilotQueue();
                        ClearActivePilotPreview();
                    }

                    if (hadDestination)
                    {
                        InvalidatePendingPreview();
                    }
                    else
                    {
                        DiscardSingleStage();
                    }
                }
                _recentImportsRevision++;
                RecentImports.Clear();
                ImportAttempts.Clear();
                AttemptHistoryMessage = null;
                _undoGradeImportCommand.NotifyCanExecuteChanged();
                RecommendedCard = null;
                OnPropertyChanged(nameof(HasImportDestination));
                OnPropertyChanged(nameof(DestinationCycleLabel));
                OnPropertyChanged(nameof(IsHistoricalYear));
                NotifyHistoricalYearState();
                OnPropertyChanged(nameof(IsFutureYear));
                OnPropertyChanged(nameof(CanCorrectMappings));
                OnPropertyChanged(nameof(SaveMappingsText));
                OnPropertyChanged(nameof(SaveSectionMappingsText));
                NotifyFetMappingCommands();
                NotifyStudentRosterScopeChanged();
            }
        }
    }

    public string StatusKey
    {
        get => _statusKey;
        private set
        {
            if (SetProperty(ref _statusKey, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => _localizer.GetString(StatusKey);

    public bool HasImportDestination =>
        !string.IsNullOrWhiteSpace(Context.SchoolYear) && !string.IsNullOrWhiteSpace(Context.CycleCode);

    public string DestinationCycleLabel => AppSession.GetCycleLabel(Context.CycleCode) ?? "غير محدد";

    public string RecommendedOrderText => _localizer.GetString("Import_RecommendedOrder");

    public string ClearButtonText => _localizer.GetString("Import_Btn_Clear");

    public string ImportKindHeaderText => _localizer.GetString("Import_History_ImportKind");

    public string ReviewWarningsCountText =>
        _localizer.GetString("Import_ReviewWarningsCount", Review?.Warnings.Count ?? 0);

    private bool CanClearSelectedCard =>
        !IsPilotMode && (SelectedCard?.Kind == ImportKind.MassarStudents && SelectedCard.RecordCount > 0
            || SelectedCard?.Kind == ImportKind.FetTimetable && IsFetTimetableLoaded);

    public string UndoButtonText => _localizer.GetString("Import_Undo_Button");

    public string? FailureMessage
    {
        get => _failureMessage;
        private set => SetProperty(ref _failureMessage, value);
    }

    public string RejectFilter
    {
        get => _rejectFilter;
        set
        {
            if (SetProperty(ref _rejectFilter, value))
            {
                ApplyRejectFilter();
            }
        }
    }

    public bool IsStaleFileWarningVisible
    {
        get => _isStaleFileWarningVisible;
        set
        {
            if (SetProperty(ref _isStaleFileWarningVisible, value))
            {
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public bool AcknowledgeStaleFile
    {
        get => _acknowledgeStaleFile;
        set
        {
            if (!CanEditPilotQueueConfirmation)
            {
                return;
            }

            if (SetProperty(ref _acknowledgeStaleFile, value))
            {
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public string? StaleFileWarningMessage
    {
        get => _staleFileWarningMessage;
        set => SetProperty(ref _staleFileWarningMessage, value);
    }

    /// <summary>True when the preview failed because the file targets another year/cycle.</summary>
    public bool IsSwitchBannerVisible => _switchTarget is not null;

    public string SwitchBannerTitle => _localizer.GetString("Import_Switch_Title");

    public string SwitchTargetText
    {
        get => _switchTargetText;
        private set => SetProperty(ref _switchTargetText, value);
    }

    /// <summary>Target student-count advisory (R4.6); empty when the target has students.</summary>
    public string SwitchStudentsNote
    {
        get => _switchStudentsNote;
        private set
        {
            if (SetProperty(ref _switchStudentsNote, value))
            {
                OnPropertyChanged(nameof(HasSwitchStudentsNote));
            }
        }
    }

    public bool HasSwitchStudentsNote => _switchStudentsNote.Length > 0;

    /// <summary>True only when the user is allowed the target cycle (R4.3).</summary>
    public bool CanSwitch
    {
        get => _canSwitch;
        private set
        {
            if (SetProperty(ref _canSwitch, value))
            {
                OnPropertyChanged(nameof(IsSwitchNotAllowed));
            }
        }
    }

    public string SwitchNotAllowedText
    {
        get => _switchNotAllowedText;
        private set
        {
            if (SetProperty(ref _switchNotAllowedText, value))
            {
                OnPropertyChanged(nameof(IsSwitchNotAllowed));
            }
        }
    }

    public string HeaderGuidanceText => _localizer.GetString("Import_Switch_HeaderGuidance");

    public bool IsSwitchNotAllowed =>
        IsSwitchBannerVisible && !CanSwitch && _switchNotAllowedText.Length > 0;

    public bool HasDepartedStudents => DepartedStudents.Count > 0;

    public bool CanWrite
    {
        get
        {
            try
            {
                return AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ImportWrite);
            }
            catch (AuthorizationException)
            {
                // No session yet: the page stays read-only instead of crashing on a getter.
                return false;
            }
        }
    }

    public bool CanCommit => !IsBusy && CanCommitCore;

    private bool CanCommitCore => !HasBatch && SelectedCard?.Kind is not null &&
                                  (!HasPilotQueue || (ActivePilotQueueItem is { Status: PilotQueueFileStatus.AwaitingReview or PilotQueueFileStatus.Uncertain }
                                      && IsCurrentPilotQueue())) &&
                                  (IsPilotMode ? !string.IsNullOrWhiteSpace(_pilotStageToken) : _stageToken is not null) &&
                                  CanWrite &&
                                  Review?.CanCommit == true &&
                                  (!HasSchoolNameSuggestion || SelectedSchoolNameAction != SchoolNameUpdateAction.EditManually
                                      || !string.IsNullOrEmpty(SchoolIdentity.NormalizeDocumentSchoolName(ManualSchoolNameInput))) &&
                                  (!RequiresChangeConfirmation || ChangesConfirmed) &&
                                  (!IsStaleFileWarningVisible || AcknowledgeStaleFile);

    public SchoolNameSuggestionDto? SchoolNameSuggestion => _schoolNameSuggestion;

    public bool HasSchoolNameSuggestion => _schoolNameSuggestion is not null;

    public SchoolNameUpdateAction SelectedSchoolNameAction
    {
        get => _selectedSchoolNameAction;
        set
        {
            if (SetProperty(ref _selectedSchoolNameAction, value))
            {
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                NotifySchoolNameChoiceChanged();
            }
        }
    }

    public bool IsKeepCurrentSchoolName
    {
        get => SelectedSchoolNameAction == SchoolNameUpdateAction.KeepCurrent;
        set
        {
            if (value)
            {
                SelectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
            }
        }
    }

    public bool IsAdoptExtractedSchoolName
    {
        get => SelectedSchoolNameAction == SchoolNameUpdateAction.AdoptExtracted;
        set
        {
            if (value)
            {
                SelectedSchoolNameAction = SchoolNameUpdateAction.AdoptExtracted;
            }
        }
    }

    public bool IsEditManualSchoolName
    {
        get => SelectedSchoolNameAction == SchoolNameUpdateAction.EditManually;
        set
        {
            if (value)
            {
                SelectedSchoolNameAction = SchoolNameUpdateAction.EditManually;
            }
        }
    }

    public bool IsManualSchoolNameInputVisible =>
        HasSchoolNameSuggestion && SelectedSchoolNameAction == SchoolNameUpdateAction.EditManually;

    public string ManualSchoolNameInput
    {
        get => _manualSchoolNameInput;
        set
        {
            if (SetProperty(ref _manualSchoolNameInput, value))
            {
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                OnPropertyChanged(nameof(CanCommit));
                _commitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SchoolNameSuggestionSummary
    {
        get
        {
            if (_schoolNameSuggestion is not { } suggestion)
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(suggestion.CurrentSchoolName) || _pilotDestinationSchoolNameProvisional)
            {
                return $"يحتوي هذا الملف ذو الرمز الرسمي المطابق على اسم مؤسسة متّسق: «{suggestion.ExtractedSchoolName}». اختر إجراء الاسم للوثائق قبل الاعتماد:";
            }

            return $"اسم المؤسسة الحالي للوثائق «{suggestion.CurrentSchoolName}» يختلف عن الاسم المستخرج من الملف المطابق «{suggestion.ExtractedSchoolName}». اختر الإجراء قبل الاعتماد:";
        }
    }

    public string KeepCurrentSchoolNameLabel
    {
        get
        {
            if (_schoolNameSuggestion is not { } suggestion || string.IsNullOrWhiteSpace(suggestion.CurrentSchoolName))
            {
                return "الإبقاء على الاسم الحالي (غير محدد)";
            }

            return _pilotDestinationSchoolNameProvisional
                ? $"الإبقاء على الاسم الحالي المؤقت ({suggestion.CurrentSchoolName})"
                : $"الإبقاء على الاسم الحالي ({suggestion.CurrentSchoolName})";
        }
    }

    public string AdoptExtractedSchoolNameLabel =>
        _schoolNameSuggestion is { } suggestion
            ? $"اعتماد الاسم المستخرج من الملف ({suggestion.ExtractedSchoolName})"
            : "اعتماد الاسم المستخرج من الملف";

    private void SetSchoolNameSuggestion(SchoolNameSuggestionDto? suggestion, bool isProvisional = false)
    {
        _schoolNameSuggestion = suggestion;
        _pilotDestinationSchoolNameProvisional = isProvisional;
        _selectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
        _manualSchoolNameInput = string.Empty;
        NotifySchoolNameSuggestionChanged();
    }

    private void ClearSchoolNameSuggestion()
    {
        _pilotDestinationStatus = null;
        _pilotDestinationSchoolNameProvisional = false;
        if (_schoolNameSuggestion is not null
            || _selectedSchoolNameAction != SchoolNameUpdateAction.KeepCurrent
            || _manualSchoolNameInput.Length > 0)
        {
            _schoolNameSuggestion = null;
            _selectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
            _manualSchoolNameInput = string.Empty;
            NotifySchoolNameSuggestionChanged();
        }
    }

    private void NotifySchoolNameSuggestionChanged()
    {
        OnPropertyChanged(nameof(SchoolNameSuggestion));
        OnPropertyChanged(nameof(HasSchoolNameSuggestion));
        OnPropertyChanged(nameof(SchoolNameSuggestionSummary));
        OnPropertyChanged(nameof(KeepCurrentSchoolNameLabel));
        OnPropertyChanged(nameof(AdoptExtractedSchoolNameLabel));
        OnPropertyChanged(nameof(ManualSchoolNameInput));
        NotifySchoolNameChoiceChanged();
    }

    private void NotifySchoolNameChoiceChanged()
    {
        OnPropertyChanged(nameof(SelectedSchoolNameAction));
        OnPropertyChanged(nameof(IsKeepCurrentSchoolName));
        OnPropertyChanged(nameof(IsAdoptExtractedSchoolName));
        OnPropertyChanged(nameof(IsEditManualSchoolName));
        OnPropertyChanged(nameof(IsManualSchoolNameInputVisible));
        OnPropertyChanged(nameof(CanCommit));
        _commitCommand.NotifyCanExecuteChanged();
    }

    private SchoolNameUpdateDecisionDto? BuildSchoolNameDecision()
    {
        if (!HasSchoolNameSuggestion)
        {
            return null;
        }

        return SelectedSchoolNameAction switch
        {
            SchoolNameUpdateAction.AdoptExtracted => new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.AdoptExtracted),
            SchoolNameUpdateAction.EditManually => new SchoolNameUpdateDecisionDto(
                SchoolNameUpdateAction.EditManually,
                SchoolIdentity.NormalizeDocumentSchoolName(ManualSchoolNameInput)),
            _ => new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.KeepCurrent),
        };
    }

    public ICommand PreviewCommand { get; }
    public IRelayCommand OpenImportCommand { get; }
    public IRelayCommand CloseImportCommand { get; }
    public IRelayCommand ResetImportCommand { get; }
    public IAsyncRelayCommand OpenStudentListCommand { get; }
    public ICommand SelectCardCommand { get; }
    public ICommand CommitCommand { get; }
    public ICommand PickFileCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ExportReportCommand { get; }
    public ICommand CopyReportCommand { get; }
    public ICommand ApplyDepartedStatusCommand { get; }
    public ICommand SkipDepartedCommand { get; }
    public ICommand UndoGradeImportCommand { get; }

    private void InitializeCards()
    {
        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.MassarStudents,
            order: 1,
            title: _localizer.GetString("Import_Card_Students_Title"),
            description: _localizer.GetString("Import_Card_Students_Desc"),
            iconKey: "School",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv;*.tsv)|*.xlsx;*.xls;*.csv;*.tsv",
            localizer: _localizer));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.PprTeachers,
            order: 2,
            title: _localizer.GetString("Import_Card_Teachers_Title"),
            description: _localizer.GetString("Import_Card_Teachers_Desc"),
            iconKey: "AccountTie",
            fileFilter: "XML files (*.xml)|*.xml",
            localizer: _localizer,
            recordCountLabel: _localizer.GetString("Import_Card_Teachers_CountUnit"),
            showStatus: true));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.FetTimetable,
            order: 3,
            title: _localizer.GetString("Import_Card_Fet_Title"),
            description: _localizer.GetString("Import_Card_Fet_Desc"),
            iconKey: "CalendarClock",
            fileFilter: "FET (*.fet;*_teachers.xml;*_activities.xml)|*.fet;*_teachers.xml;*_activities.xml|XML files (*.xml)|*.xml",
            localizer: _localizer,
            recordCountLabel: _localizer.GetString("Import_Card_Fet_NotLoaded"),
            showStatus: true,
            displayText: _localizer.GetString("Import_Card_Fet_NotLoaded")));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.Grades,
            order: 4,
            title: _localizer.GetString("Import_Card_Grades_Title"),
            description: _localizer.GetString("Import_Card_Grades_Desc"),
            iconKey: "Certificate",
            fileFilter: "Excel workbooks (*.xlsx)|*.xlsx",
            localizer: _localizer,
            recordCountLabel: _localizer.GetString("Import_Card_Grades_CountUnit"),
            showStatus: true));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.Absences,
            order: 5,
            title: _localizer.GetString("Import_Card_Absences_Title"),
            description: _localizer.GetString("Import_Card_Absences_Desc"),
            iconKey: "CalendarRemove",
            fileFilter: "Massar (*.xlsx)|*.xlsx",
            localizer: _localizer,
            recordCountLabel: _localizer.GetString("Import_Card_Absences_CountUnit"),
            showStatus: true));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.StudentStatus,
            order: 6,
            title: _localizer.GetString("Import_Card_StudentStatus_Title"),
            description: _localizer.GetString("Import_Card_StudentStatus_Desc"),
            iconKey: "AccountCheck",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv",
            localizer: _localizer));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.Orientation,
            order: 7,
            title: _localizer.GetString("Import_Card_Orientation_Title"),
            description: _localizer.GetString("Import_Card_Orientation_Desc"),
            iconKey: "CompassOutline",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv",
            localizer: _localizer)
        {
            IsEnabled = false,
            DisabledReason = _localizer.GetString("Import_Error_ORIENTATION_UNAVAILABLE")
        });

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.StudentArrivals,
            order: 8,
            title: _localizer.GetString("Import_Card_Arrivals_Title"),
            description: _localizer.GetString("Import_Card_Transfers_Desc"),
            iconKey: "School",
            fileFilter: "Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            localizer: _localizer));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.StudentDepartures,
            order: 9,
            title: _localizer.GetString("Import_Card_Departures_Title"),
            description: _localizer.GetString("Import_Card_Transfers_Desc"),
            iconKey: "School",
            fileFilter: "Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            localizer: _localizer));

        Cards.Add(new ImportTypeCardViewModel(
            kind: null,
            order: 10,
            title: LocalizeCardText("Import_Card_StudentAccessCodes_Title", "القنّ السري للتلاميذ"),
            description: LocalizeCardText("Import_Card_StudentAccessCodes_Desc",
                "تحميل ملفات مسار الخاصة بأقنان ولوج التلاميذ لعرض لوائحها وبطاقاتها"),
            iconKey: "AccountKey",
            fileFilter: "Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            localizer: _localizer,
            recordCountLabel: " تلميذ",
            isStudentAccessCodes: true));

        ApplyCommitterAvailability();
        RefreshStudentAccessCardState();
        SelectedCard = Cards.FirstOrDefault();
    }

    private bool HasCommitter(ImportKind kind) =>
        IsPilotMode
            ? _serverAvailableKinds.Contains(kind)
            : _pipeline.Committers.Any(c => c.Kind == kind);

    /// <summary>
    /// A card whose kind has no registered committer must not be selectable: previewing it would only end
    /// in IMPORT_UNAVAILABLE with no explanation.
    /// </summary>
    private void ApplyCommitterAvailability()
    {
        foreach (ImportTypeCardViewModel card in Cards)
        {
            if (card.IsStudentAccessCodes)
            {
                continue;
            }

            if (!HasCommitter(card.Kind!.Value))
            {
                card.IsEnabled = false;
                card.DisabledReason ??= _localizer.GetString("Import_Error_IMPORT_UNAVAILABLE");
            }
        }
    }

    public async Task RefreshStateAsync(CancellationToken ct = default)
    {
        int revision = ++_destinationRevision;
        using IDisposable busy = BeginBusy();
        ClearSwitchBanner();

        if (!await TryBuildDestinationContextAsync(revision, ct).ConfigureAwait(true)
            || revision != _destinationRevision)
        {
            if (revision == _destinationRevision && _studentAccessWorkbook is not null)
            {
                RefreshStudentAccessCardState();
            }
            return;
        }

        try
        {
            await RefreshCardsAndCountsAsync(revision, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            if (revision != _destinationRevision)
            {
                return;
            }
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            // The destination itself is valid; a repository/refresh failure must not
            // be reported as DESTINATION_CONTEXT_UNAVAILABLE.
            StatusKey = "Import_Failed";
            FailureMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : _localizer.GetString("Import_Error_IMPORT_UNAVAILABLE") + error.ReferenceSuffix;
        }
    }

    private void InvalidatePendingPreview()
    {
        _pipeline.InvalidatePendingStages();
        DiscardSingleStage();
        ClearStudentAccessResultOnly();
        ClearBatch();
        ClearAbsenceBatch();

        Review = null;
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();
        DepartedStudents.Clear();
        ChangesConfirmed = false;
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        FailureMessage = null;
        StatusKey = "Import_Idle";
        ClearSwitchBanner();
    }

    private async Task<bool> TryBuildDestinationContextAsync(int revision, CancellationToken ct)
    {
        try
        {
            SchoolIdentity? identity = null;
            if (!IsPilotMode)
            {
                identity = await Task.Run(() => _schoolIdentityStore.GetAsync(ct), ct).ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
            }

            ActorContext actor = _actorProvider.Current;
            string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (revision != _destinationRevision)
            {
                return false;
            }

            if (identity is not null)
            {
                Context = new ImportContext(activeYear ?? string.Empty, identity.SchoolCode,
                    actor.CycleCode, actor.UserId, InstitutionName: identity.SchoolName);
            }
            else if (!await TrySetPilotContextAsync(actor, activeYear, revision, ct).ConfigureAwait(true))
            {
                return false;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            if (revision != _destinationRevision)
            {
                return false;
            }

            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            Context = new ImportContext(string.Empty, string.Empty, string.Empty, 0);
            string message = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE") + error.ReferenceSuffix;
            return await RejectDestinationAsync(message, ct).ConfigureAwait(true);
        }

        OnPropertyChanged(nameof(CanWrite));
        NotifyHistoricalYearState();
        OnPropertyChanged(nameof(CanCommit));

        bool yearMissing = string.IsNullOrWhiteSpace(Context.SchoolYear);
        bool cycleMissing = string.IsNullOrWhiteSpace(Context.CycleCode);
        if (yearMissing || cycleMissing)
        {
            string message = cycleMissing && !yearMissing
                ? _localizer.GetString("Import_Error_NO_USABLE_CYCLE")
                : ImportPipeline.DestinationUnavailableDetails(Context, _localizer.GetString) is [var first, ..]
                    ? first : _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");
            return await RejectDestinationAsync(message, ct).ConfigureAwait(true);
        }

        if (_destinationContextFailed)
        {
            _destinationContextFailed = false;
            StatusKey = "Import_Idle";
            FailureMessage = null;
        }
        return true;
    }

    private async Task<bool> TrySetPilotContextAsync(ActorContext actor, string? activeYear, int revision, CancellationToken ct)
    {
        string? institutionCode = _pilotSession?.Bootstrap?.SchoolCode;
        string? institutionName = _pilotSession?.Bootstrap?.SchoolName;
        _lastServerState = null;

        string trimmedYear = activeYear?.Trim() ?? string.Empty;
        string trimmedCycle = actor.CycleCode?.Trim() ?? string.Empty;

        if (trimmedYear.Length > 0 && trimmedCycle.Length > 0)
        {
            if (_pilotGateway is null)
            {
                FailPilotUnavailable();
                return false;
            }

            ImportCenterStateResponse state = await _pilotGateway.GetStateAsync(trimmedYear, ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (revision != _destinationRevision)
            {
                return false;
            }

            ApplyServerState(state);
            institutionCode = state.InstitutionCode ?? institutionCode;
            institutionName = state.InstitutionName ?? institutionName;
            trimmedYear = state.SchoolYear;
            trimmedCycle = state.CycleCode;
        }

        Context = new ImportContext(
            SchoolYear: trimmedYear,
            InstitutionCode: institutionCode ?? string.Empty,
            CycleCode: trimmedCycle,
            ActorUserId: actor.UserId,
            InstitutionName: institutionName ?? string.Empty);
        return true;
    }

    private void ApplyServerState(ImportCenterStateResponse state)
    {
        _lastServerState = state;
        _serverYearState = state.SchoolYearState;
        _serverReopenUntilUtc = state.ReopenUntilUtc;
        _serverAvailableKinds.Clear();
        _serverAvailableKinds.UnionWith(state.AvailableKinds);
    }

    private async Task<bool> RejectDestinationAsync(string message, CancellationToken ct)
    {
        DisableImportCards(message);
        if (!IsPilotMode)
        {
            await RefreshRecentImportsIfVisibleAsync(allowUndo: false, ct).ConfigureAwait(true);
        }
        return false;
    }

    private void FailPilotUnavailable() =>
        DisableImportCards(PilotNotSupportedMessage("العمليات على الخادم المركزي لمركز الاستيراد غير متاحة حالياً."));

    private void DisableImportCards(string message)
    {
        _lastServerState = null;
        _serverYearState = null;
        _serverReopenUntilUtc = null;
        _destinationContextFailed = true;
        StatusKey = "Import_Failed";
        FailureMessage = message;
        foreach (var card in Cards)
        {
            card.IsEnabled = false;
            card.DisabledReason = FailureMessage;
        }
    }

    private static string PilotNotSupportedMessage(string detail) =>
        $"{detail} (PILOT_WRITE_NOT_SUPPORTED)";

    private async Task RefreshCardsAndCountsAsync(int revision, CancellationToken ct)
    {
        ImportContext context = Context;
        if (IsPilotMode)
        {
            await RefreshPilotCardsAndCountsAsync(revision, context, ct).ConfigureAwait(true);
            return;
        }
        ImportCounts counts = await Task.Run(() => ReadImportCountsAsync(context, ct), ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (revision != _destinationRevision || context != Context)
        {
            return;
        }
        await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (revision != _destinationRevision || context != Context)
        {
            return;
        }

        ApplyStudentCount(counts.Students);
        ApplyDependentCards(counts.Students, counts.Grades, counts.Absences);
        await RefreshRecentImportsIfVisibleAsync(allowUndo: true, ct).ConfigureAwait(true);
    }

    private void ApplyStudentCount(int students)
    {
        var studentCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.MassarStudents);
        if (studentCard is not null)
        {
            studentCard.RecordCount = students;
            studentCard.Status = students > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
            studentCard.IsEnabled = true;
            studentCard.DisabledReason = null;
        }
    }

    private void ApplyDependentCards(int students, int? grades, int? absences)
    {
        var gradesCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.Grades);
        if (gradesCard is not null && grades is int markCount)
        {
            gradesCard.RecordCount = markCount;
            gradesCard.Status = markCount > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
        }

        var absencesCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.Absences);
        if (absencesCard is not null && absences is int absenceCount)
        {
            absencesCard.RecordCount = absenceCount;
            absencesCard.Status = students > 0 && absenceCount > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
        }

        foreach (ImportKind dependent in new[] { ImportKind.Grades, ImportKind.Absences, ImportKind.StudentStatus })
        {
            var card = Cards.FirstOrDefault(c => c.Kind == dependent);
            if (card is not null)
            {
                card.IsEnabled = students > 0;
                card.DisabledReason = students == 0 ? _localizer.GetString("Import_Error_STUDENTS_REQUIRED") : null;
            }
        }

        ApplyCommitterAvailability();
        RefreshStudentAccessCardState();

        RecommendedCard = Cards.FirstOrDefault(card =>
            card.IsEnabled && card.Status == ImportCardStatus.NotImported
            && card.Kind is (ImportKind.MassarStudents or ImportKind.PprTeachers or ImportKind.FetTimetable
                or ImportKind.Grades or ImportKind.Absences));
    }

    private async Task RefreshPilotCardsAndCountsAsync(int revision, ImportContext context, CancellationToken ct)
    {
        if (_pilotGateway is null)
        {
            FailPilotUnavailable();
            return;
        }

        ImportCenterStateResponse state = _lastServerState is not null
            && string.Equals(_lastServerState.SchoolYear, context.SchoolYear, StringComparison.Ordinal)
            && string.Equals(_lastServerState.CycleCode, context.CycleCode, StringComparison.Ordinal)
            ? _lastServerState
            : await _pilotGateway.GetStateAsync(context.SchoolYear, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (revision != _destinationRevision || context != Context)
        {
            return;
        }

        ApplyServerState(state);
        NotifyHistoricalYearState();
        ApplyStudentCount(state.StudentsCount);

        var teachersCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.PprTeachers);
        if (teachersCard is not null)
        {
            teachersCard.RecordCount = state.MinistryTeachersCount;
            teachersCard.Status = state.MinistryTeachersCount > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
            teachersCard.RecordCountLabel = _localizer.GetString("Import_Card_Teachers_CountUnit");
            teachersCard.IsEnabled = true;
            teachersCard.DisabledReason = null;
        }

        var fetCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.FetTimetable);
        if (fetCard is not null)
        {
            IsFetTimetableLoaded = state.IsFetTimetableLoaded;
            FetPendingSummary? summary = state.IsFetTimetableLoaded
                ? new(state.FetTeacherCount ?? 0, state.FetUnresolvedTeacherCount,
                    state.FetUnresolvedSubjectCount, state.FetUnresolvedSectionCount)
                : null;
            if (summary is null)
            {
                SetFetCardNotLoaded(fetCard);
            }
            else
            {
                SetFetCardLoaded(fetCard, summary);
            }

            _fetPendingSummary = summary;
            _fetMappingsNeedRefresh = false;
            ClearFetMappings();
            IsMappingPanelVisible = false;
            NotifyBannerAndCounts();
            fetCard.IsEnabled = true;
            fetCard.DisabledReason = null;
        }

        ApplyDependentCards(state.StudentsCount, state.GradesCount, state.AbsencesCount);
        await RefreshRecentImportsIfVisibleAsync(allowUndo: true, ct).ConfigureAwait(true);
    }

    private async Task<ImportCounts> ReadImportCountsAsync(ImportContext context, CancellationToken ct)
    {
        int students = await _studentRepo.CountTotalAsync(context.SchoolYear, context.CycleCode, ct).ConfigureAwait(false);
        int? grades = _gradeService is null ? null : await _gradeService.CountAsync(context.SchoolYear, ct).ConfigureAwait(false);
        int? absences = _absenceService is null ? null : await _absenceService.CountAsync(context.SchoolYear, ct).ConfigureAwait(false);
        return new ImportCounts(students, grades, absences);
    }

    private sealed record ImportCounts(int Students, int? Grades, int? Absences);

    private Task RefreshRecentImportsIfVisibleAsync(bool allowUndo, CancellationToken ct) =>
        IsRecentImportsExpanded ? LoadRecentImportsAsync(allowUndo, ct) : Task.CompletedTask;

    private async Task LoadRecentImportsOnDemandAsync(CancellationToken ct)
    {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        try
        {
            await LoadRecentImportsAsync(!_destinationContextFailed, linked.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (linked.IsCancellationRequested && ex is not OperationCanceledException)
        {
            throw new OperationCanceledException("The history load was cancelled.", ex, linked.Token);
        }
    }

    /// <summary>
    /// Recent imports list Student, Grade, and import-run entries (design §9). Undo is offered only
    /// on the latest open batch of a destination, as decided by the undo service.
    /// </summary>
    private async Task LoadRecentImportsAsync(bool allowUndo, CancellationToken ct)
    {
        int revision = ++_recentImportsRevision;
        ImportContext context = Context;
        if (IsPilotMode)
        {
            await LoadPilotRecentImportsAsync(revision, context, allowUndo, ct).ConfigureAwait(true);
            return;
        }
        RecentImportSnapshot snapshot;
        try
        {
            snapshot = await Task.Run(
                () => _databaseLifecycle is null
                    ? _recentHistory.LoadAsync(context, allowUndo, ct)
                    : _databaseLifecycle.RunSharedAsync(
                        token => _recentHistory.LoadAsync(context, allowUndo, token), ct),
                ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && !ct.IsCancellationRequested && revision != _recentImportsRevision)
        {
            Log.Warning(ex, "Failed to load superseded Import Center history");
            return;
        }
        ct.ThrowIfCancellationRequested();
        if (revision != _recentImportsRevision || context != Context)
        {
            return;
        }

        ImportAttempts.Clear();
        foreach (ImportBatchSummary attempt in snapshot.Attempts)
        {
            ImportAttempts.Add(new ImportAttemptItem(attempt, LocalizeAttemptStatus(attempt.Status),
                attempt.ErrorCode is { } code ? LocalizeImportError(code) : null,
                attempt.GradeBatchId is int batchId && snapshot.Undoable.Contains(batchId)));
        }
        AttemptHistoryMessage = snapshot.AttemptHistoryMessage;
        RecentImports.Clear();
        foreach (AuditLogEntry log in snapshot.Logs)
        {
            int? batchId = string.Equals(log.EntityType, "Grade", StringComparison.Ordinal)
                && int.TryParse(log.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                    ? id
                    : null;
            RecentImports.Add(new RecentImportItem(
                log, batchId is int open && snapshot.Undoable.Contains(open)
                    && !snapshot.Attempts.Any(attempt => attempt.GradeBatchId == open), _localizer));
        }

        _undoGradeImportCommand.NotifyCanExecuteChanged();
    }

    private async Task LoadPilotRecentImportsAsync(
        int revision,
        ImportContext context,
        bool allowUndo,
        CancellationToken ct)
    {
        if (_pilotGateway is null || string.IsNullOrWhiteSpace(context.SchoolYear) || string.IsNullOrWhiteSpace(context.CycleCode))
        {
            ImportAttempts.Clear();
            RecentImports.Clear();
            AttemptHistoryMessage = _pilotGateway is null
                ? PilotNotSupportedMessage("سجل الاستيراد غير متاح حالياً.")
                : _localizer.GetString("Import_History_NoAttempts");
            _undoGradeImportCommand.NotifyCanExecuteChanged();
            return;
        }

        ImportCenterStateResponse state;
        try
        {
            state = _lastServerState is not null
                && string.Equals(_lastServerState.SchoolYear, context.SchoolYear, StringComparison.Ordinal)
                && string.Equals(_lastServerState.CycleCode, context.CycleCode, StringComparison.Ordinal)
                ? _lastServerState
                : await _pilotGateway.GetStateAsync(context.SchoolYear, ct).ConfigureAwait(true);
            _lastServerState = state;
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && !ct.IsCancellationRequested && revision != _recentImportsRevision)
        {
            Log.Warning(ex, "Failed to load superseded Pilot Import Center history");
            return;
        }

        ct.ThrowIfCancellationRequested();
        if (revision != _recentImportsRevision || context != Context)
        {
            return;
        }

        HashSet<int> undoable = allowUndo ? [.. state.UndoableGradeBatchIds] : [];
        ImportAttempts.Clear();
        foreach (ImportBatchSummary attempt in state.Attempts)
        {
            ImportAttempts.Add(new ImportAttemptItem(
                attempt,
                LocalizeAttemptStatus(attempt.Status),
                attempt.ErrorCode is { } code ? LocalizeImportError(code) : null,
                attempt.GradeBatchId is int batchId && undoable.Contains(batchId)));
        }

        AttemptHistoryMessage = state.Attempts.Count == 0
            ? _localizer.GetString("Import_History_NoAttempts")
            : null;

        RecentImports.Clear();
        foreach (ImportAuditEntryDto dto in state.AuditLogs)
        {
            AuditLogEntry log = new()
            {
                Id = dto.Id,
                UtcAt = dto.UtcAt,
                ActorUserId = dto.ActorUserId,
                Action = dto.Action,
                EntityType = dto.EntityType,
                EntityId = dto.EntityId,
                CycleCode = dto.CycleCode,
                AfterJson = dto.AfterJson,
                Reason = dto.Reason,
            };

            int? batchId = string.Equals(log.EntityType, "Grade", StringComparison.Ordinal)
                && int.TryParse(log.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                    ? id
                    : null;
            RecentImports.Add(new RecentImportItem(
                log,
                batchId is int open && undoable.Contains(open)
                    && !state.Attempts.Any(attempt => attempt.GradeBatchId == open),
                _localizer));
        }

        _undoGradeImportCommand.NotifyCanExecuteChanged();
    }

    private int? EligibleGradeBatchId(object? item) => item switch
    {
        RecentImportItem { CanUndo: true } legacy when RecentImports.Contains(legacy) => legacy.BatchId,
        ImportAttemptItem { CanUndo: true } attempt when ImportAttempts.Contains(attempt) => attempt.Attempt.GradeBatchId,
        _ => null,
    };

    private async Task UndoGradeImportAsync(int? eligibleId, CancellationToken ct)
    {
        if (eligibleId is not int batchId)
        {
            return;
        }

        if (IsPilotMode)
        {
            await UndoPilotGradeImportAsync(batchId, ct).ConfigureAwait(true);
            return;
        }

        if (_gradeUndo is null)
        {
            return;
        }

        ImportContext context = Context;
        GradeUndoResult result = await _gradeUndo
            .UndoLatestAsync(context.SchoolYear, batchId, ct)
            .ConfigureAwait(true);
        if (context != Context || ct.IsCancellationRequested)
        {
            return;
        }
        if (result.Undone)
        {
            // Reload history first (the row must stop offering undo), then report success.
            await RefreshStateAsync(ct).ConfigureAwait(true);
            if (context != Context)
            {
                return;
            }
            StatusKey = "Import_UndoDone";
            FailureMessage = null;
            _prompts.Toast(_localizer.GetString("Import_UndoDone"));
            return;
        }

        string code = result.ErrorCode ?? ImportErrorCodes.Unknown;
        string message = _localizer.GetString(ImportErrorCodes.MessageKey(code));
        if (result.Conflicts.Count > 0)
        {
            message = string.Concat(
                message,
                " ",
                _localizer.GetString(
                    "Import_Undo_Conflicts",
                    string.Join(", ", result.Conflicts)));
        }

        StatusKey = "Import_Failed";
        FailureMessage = message;
        _prompts.Toast(message, isError: true);
    }

    private async Task UndoPilotGradeImportAsync(int batchId, CancellationToken ct)
    {
        if (_pilotGateway is null)
        {
            FailUnsupportedPilotOperation("التراجع عن استيراد النقط غير متاح في هذه الجلسة.");
            return;
        }

        ImportContext context = Context;
        string operationId = Guid.NewGuid().ToString("N");
        GradeUndoResult result = await _pilotGateway
            .UndoGradeImportAsync(context.SchoolYear, batchId, operationId, ct)
            .ConfigureAwait(true);
        if (context != Context || ct.IsCancellationRequested)
        {
            return;
        }

        if (result.Undone)
        {
            _lastServerState = null;
            await RefreshStateAsync(ct).ConfigureAwait(true);
            if (context != Context)
            {
                return;
            }

            StatusKey = "Import_UndoDone";
            FailureMessage = null;
            _prompts.Toast(_localizer.GetString("Import_UndoDone"));
            return;
        }

        string code = result.ErrorCode ?? ImportErrorCodes.Unknown;
        string message = _localizer.GetString(ImportErrorCodes.MessageKey(code));
        if (result.Conflicts.Count > 0)
        {
            message = string.Concat(
                message,
                " ",
                _localizer.GetString(
                    "Import_Undo_Conflicts",
                    string.Join(", ", result.Conflicts)));
        }

        StatusKey = "Import_Failed";
        FailureMessage = message;
        _prompts.Toast(message, isError: true);
    }

    private void ClearSwitchBanner()
    {
        bool hadTarget = _switchTarget is not null;
        _switchTarget = null;
        SwitchTargetText = string.Empty;
        SwitchStudentsNote = string.Empty;
        SwitchNotAllowedText = string.Empty;
        CanSwitch = false;
        if (hadTarget)
        {
            OnPropertyChanged(nameof(IsSwitchBannerVisible));
            OnPropertyChanged(nameof(IsSwitchNotAllowed));
        }
    }

    private void ShowSwitchBanner(DestinationSwitch target)
    {
        _switchTarget = target;
        string year = string.IsNullOrWhiteSpace(target.TargetSchoolYear)
            ? Context.SchoolYear.Trim()
            : target.TargetSchoolYear.Trim();
        string label = target.TargetCycleLabelAr.Trim();
        SwitchTargetText = year.Length == 0
            ? label
            : label.Length == 0
                ? year
                : _localizer.GetString("Import_Switch_Target", year, label);
        OnPropertyChanged(nameof(IsSwitchBannerVisible));
        OnPropertyChanged(nameof(IsSwitchNotAllowed));
    }

    /// <summary>
    /// Checks whether the target cycle is in the user's allowed list (R4.3) and
    /// counts the target students for the advisory note (R4.6). Failures keep the
    /// switch available unless the cycle itself is refused.
    /// </summary>
    private async Task PrepareSwitchBannerAsync(
        DestinationSwitch target,
        CancellationToken ct,
        Func<bool>? isCurrent = null)
    {
        if (isCurrent?.Invoke() == false)
        {
            return;
        }

        ShowSwitchBanner(target);
        if (_cycleProvider is null)
        {
            SwitchNotAllowedText = _localizer.GetString("Import_Switch_CycleNotAllowed");
            return;
        }

        try
        {
            IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)> cycles =
                await _cycleProvider.ListAsync(ct).ConfigureAwait(true);
            if (isCurrent?.Invoke() == false)
            {
                return;
            }

            string targetCycle = string.IsNullOrWhiteSpace(target.TargetCycleCode)
                ? Context.CycleCode.Trim()
                : target.TargetCycleCode.Trim();
            bool allowed = targetCycle.Length > 0
                && cycles.Any(c => string.Equals(c.CycleCode, targetCycle, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                SwitchNotAllowedText = _localizer.GetString("Import_Switch_CycleNotAllowed");
                return;
            }

            CanSwitch = true;

            string targetYear = string.IsNullOrWhiteSpace(target.TargetSchoolYear)
                ? Context.SchoolYear.Trim()
                : target.TargetSchoolYear.Trim();
            if (targetYear.Length == 0 || IsPilotMode)
            {
                return;
            }

            try
            {
                int count = await _studentRepo.CountTotalAsync(targetYear, targetCycle, ct).ConfigureAwait(true);
                if (count == 0 && isCurrent?.Invoke() != false)
                {
                    SwitchStudentsNote = SelectedCard?.Kind == ImportKind.MassarStudents
                        ? string.Empty
                        : _localizer.GetString("Import_Switch_NoStudents", SwitchTargetText);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // The count is an advisory; the switch itself is still valid.
                Log.Warning(ex, "Failed to count students for switch target {SchoolYear} {CycleCode}", targetYear, targetCycle);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            if (isCurrent?.Invoke() != false)
            {
                CanSwitch = false;
                SwitchNotAllowedText = error.Kind is ErrorKind.Expected or ErrorKind.Known
                    ? error.Message
                    : _localizer.GetString("Import_Switch_CycleNotAllowed") + error.ReferenceSuffix;
            }
        }
    }

    private void PickFile()
    {
        if (IsStudentAccessCodesCard)
        {
            _pickStudentAccessFilesCommand.Execute(null);
            return;
        }

        bool pilotQueue = IsPilotQueueCard;
        bool batch = pilotQueue || (!IsPilotMode && (CanBatchGrades || IsAbsencesCard));
        var dlg = new OpenFileDialog
        {
            Filter = SelectedCard?.FileFilter ?? "All files (*.*)|*.*",
            Multiselect = batch
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        if (pilotQueue || CanBatchGrades)
        {
            _pendingPaths = dlg.FileNames;
            _loadFilesCommand.Execute(null);
            return;
        }

        if (IsAbsencesCard)
        {
            if (dlg.FileNames.Length > 1)
            {
                _pendingAbsenceBatchPaths = dlg.FileNames;

                _loadAbsencesBatchCommand.Execute(null);
                return;
            }
            if (dlg.FileNames.Length == 1)
            {
                FilePath = dlg.FileName;
                _previewCommand.Execute(null);
                return;
            }
            return;
        }

        FilePath = dlg.FileName;
        _previewCommand.Execute(null);
    }

    public void HandleFileDrop(string[] files)
    {
        if (files is null || files.Length == 0 || SelectedCard?.IsEnabled != true || IsBusy || !CanEditPilotQueueConfirmation)
        {
            return;
        }

        if (IsStudentAccessCodesCard)
        {
            HandleStudentAccessFileDrop(files);
            return;
        }

        if (IsPilotMode)
        {
            if (IsPilotQueueCard)
            {
                _pendingPaths = files;
                _loadFilesCommand.Execute(null);
                return;
            }

            if (files.Length > 1)
            {
                FailUnsupportedPilotOperation("استيراد الدفعات متعددة الملفات غير مدعوم في الوضع التجريبي للخادم المركزي؛ يرجى اختيار ملف واحد.");
                return;
            }

            FilePath = files[0];
            _previewCommand.Execute(null);
            return;
        }

        if (CanBatchGrades)
        {
            _pendingPaths = files;
            _loadFilesCommand.Execute(null);
            return;
        }

        if (IsAbsencesCard)
        {
            if (files.Length > 1)
            {
                _pendingAbsenceBatchPaths = files;

                _loadAbsencesBatchCommand.Execute(null);
                return;
            }
            if (files.Length == 1)
            {
                FilePath = files[0];
                _previewCommand.Execute(null);
                return;
            }
            return;
        }

        FilePath = files[0];
        _previewCommand.Execute(null);
    }

    internal Func<string, Stream>? OpenFileStream { get; set; }

    public async Task PreviewAsync(CancellationToken ct)
    {
        ImportTypeCardViewModel? selectedCard = SelectedCard;
        string filePath = FilePath;
        if (selectedCard is null)
        {
            return;
        }

        if (selectedCard.IsStudentAccessCodes)
        {
            await LoadStudentAccessFilesAsync(
                filePath.Length > 0 ? [filePath] : [], ct).ConfigureAwait(true);
            return;
        }

        if (IsPilotMode)
        {
            if (HasPilotQueue)
            {
                // Re-previewing stays inside the queue: only the active file
                // may be retried, and never over an uncertain commit outcome.
                PilotQueueFileItem? active = ActivePilotQueueItem;
                if (active is null || _committingSingle || IsCommitOutcomeUncertain || IsPilotQueuePreviewing)
                {
                    return;
                }

                await PreviewPilotQueueItemAsync(active, ct).ConfigureAwait(true);
                return;
            }

            await PreviewPilotAsync(selectedCard.Kind!.Value, filePath, ct).ConfigureAwait(true);
            return;
        }

        // Design §8.6: on the Grades card a single file is a batch of one, so it
        // takes the same probe/group/duplicate/review path as a full folder.
        if (CanBatchGrades && HasBatch && _batchPaths.Count > 0
            && (filePath.Length == 0 || _batchPaths.Contains(filePath, StringComparer.OrdinalIgnoreCase)))
        {
            await LoadBatchAsync(_batchPaths.ToArray(), ct).ConfigureAwait(true);
            return;
        }
        if (IsAbsencesCard && HasAbsenceBatch
            && (filePath.Length == 0 || AbsenceBatchFiles.Any(
                item => string.Equals(item.Path, filePath, StringComparison.OrdinalIgnoreCase))))
        {
            await LoadAbsencesBatchAsync(AbsenceBatchFiles.Select(item => item.Path).ToArray(), ct).ConfigureAwait(true);
            return;
        }
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }
        if (CanBatchGrades)
        {
            await LoadBatchAsync([filePath], ct).ConfigureAwait(true);
            return;
        }

        if (HasAbsenceBatch)
        {
            ClearAbsenceBatch();
        }

        ImportKind previewKind = selectedCard.Kind!.Value;
        ImportContext previewContext = Context;
        DiscardSingleStage();
        long previewRevision = _singlePreviewRevision;
        using IDisposable busy = BeginBusy();
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        ClearSwitchBanner();
        FailureMessage = null;
        ChangesConfirmed = false;

        ImportPreview? preview = null;
        try
        {
            preview = await _pipeline.PreviewAsync(previewKind, filePath, previewContext, ct)
                .ConfigureAwait(true);
            if (ct.IsCancellationRequested
                || !IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
            {
                _pipeline.DiscardStage(preview.Token);
                return;
            }

            var review = preview.Review;
            var failure = preview.Failure;

            if (review is not null && previewKind == ImportKind.FetTimetable)
            {
                await PrepareFetCycleSwitchAsync(
                    review,
                    ct,
                    () => IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
                    .ConfigureAwait(true);
            }
            else if (failure?.Switch is not null)
            {
                await PrepareSwitchBannerAsync(
                    failure.Switch,
                    ct,
                    () => IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
                    .ConfigureAwait(true);
            }

            if (ct.IsCancellationRequested
                || !IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
            {
                _pipeline.DiscardStage(preview.Token);
                return;
            }

            ImportStageToken? retainedToken = preview.Token;
            if (retainedToken is not null && (review is null || !review.CanCommit))
            {
                _pipeline.DiscardStage(retainedToken);
                retainedToken = null;
            }

            _stageToken = retainedToken;
            Review = review;
            Rejects.Clear();
            ReviewWarnings.Clear();
            FilteredRejects.Clear();
            UnmappableCodes.Clear();

            if (review is not null)
            {
                foreach (var r in review.Rejects)
                {
                    Rejects.Add(r);
                }

                foreach (var w in review.Warnings)
                {
                    ReviewWarnings.Add(w);
                    if (w.Code == "STALE_FILE")
                    {
                        IsStaleFileWarningVisible = true;
                        StaleFileWarningMessage = w.Detail ?? _localizer.GetString("Import_StaleFile_Warning");
                    }
                }

                foreach (string c in review.UnmappableCodes)
                {
                    UnmappableCodes.Add(c);
                }

                ApplyRejectFilter();
                StatusKey = review.CanCommit ? "Import_ReviewReady" : "Import_ReviewBlocked";
                FailureMessage = null;
            }
            else if (failure is not null)
            {
                StatusKey = "Import_Failed";
                FailureMessage = LocalizeFailure(failure);
            }
        }
        catch (Exception ex)
        {
            if (preview?.Token is { } token)
            {
                _pipeline.DiscardStage(token);
                if (_stageToken == token)
                {
                    _stageToken = null;
                }
            }

            if (IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
            {
                UserError error = DescribeError(ex);
                if (error.Kind != ErrorKind.Cancelled)
                {
                    StatusKey = "Import_Failed";
                    FailureMessage = error.Message;
                }
            }
        }
        finally
        {
            OnPropertyChanged(nameof(CanCommit));
        }
    }

    private async Task<PilotQueuePreviewResult> PreviewPilotAsync(ImportKind previewKind, string filePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return PilotQueuePreviewResult.Failed;
        }

        if (_pilotGateway is null)
        {
            FailUnsupportedPilotOperation("معاينة الملفات على الخادم غير متاحة في هذه الجلسة.");
            return PilotQueuePreviewResult.Failed;
        }

        ImportContext previewContext = Context;
        DiscardSingleStage();
        long previewRevision = _singlePreviewRevision;
        using IDisposable busy = BeginBusy();
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        ClearSwitchBanner();
        FailureMessage = null;
        ChangesConfirmed = false;

        try
        {
            await using Stream content = (OpenFileStream ?? DefaultOpenFileStream)(filePath);
            if (content.CanSeek && content.Length == 0)
            {
                StatusKey = "Import_Failed";
                FailureMessage = LocalizeImportError(ImportErrorCodes.EmptyFile);
                return PilotQueuePreviewResult.Failed;
            }

            ImportCenterPreviewOutcome outcome = await _pilotGateway.PreviewAsync(
                content,
                Path.GetFileName(filePath),
                previewKind,
                previewContext.SchoolYear,
                previewContext.InstitutionCode,
                previewContext.InstitutionName,
                ct).ConfigureAwait(true);

            if (ct.IsCancellationRequested
                || !IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
            {
                return PilotQueuePreviewResult.StaleOrCancelled;
            }

            ImportReviewReport? review = outcome.Preview?.Review;
            ImportFailure? failure = outcome.Failure;

            if (review is not null && previewKind == ImportKind.FetTimetable)
            {
                await PrepareFetCycleSwitchAsync(
                    review,
                    ct,
                    () => IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
                    .ConfigureAwait(true);
            }
            else if (failure?.Switch is not null)
            {
                await PrepareSwitchBannerAsync(
                    failure.Switch,
                    ct,
                    () => IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
                    .ConfigureAwait(true);
            }

            if (ct.IsCancellationRequested
                || !IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
            {
                return PilotQueuePreviewResult.StaleOrCancelled;
            }

            Rejects.Clear();
            ReviewWarnings.Clear();
            FilteredRejects.Clear();
            UnmappableCodes.Clear();

            if (outcome.Preview is { } preview && review is not null)
            {
                _pilotStageToken = review.CanCommit ? preview.StageToken : null;
                _pilotUploadId = review.CanCommit ? preview.UploadId : null;
                _pilotPreviewSourceSha256 = preview.SourceSha256;
                _pilotDestinationStatus = preview.DestinationStatus;
                bool isServerPermitted = string.Equals(preview.DestinationStatus, "Allowed", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(preview.DestinationStatus, "ConfirmationRequired", StringComparison.OrdinalIgnoreCase);
                _destinationConfirmation = preview.DestinationSchoolCode is not null || preview.DestinationSchoolName is not null
                    ? _localizer.GetString("Import_ConfirmDestination",
                        preview.DestinationSchoolName ?? "—", preview.DestinationSchoolCode ?? "—")
                    : null;
                if (_destinationConfirmation is not null
                    && !isServerPermitted
                    && review.Warnings.Any(w => w.Code == ImportErrorCodes.InstitutionCodeMismatch))
                {
                    review = review with { CanCommit = false };
                    _pilotStageToken = null;
                }
                SetSchoolNameSuggestion(
                    review.CanCommit ? preview.SchoolNameSuggestion : null,
                    preview.IsDestinationSchoolNameProvisional == true);
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                Review = review;

                foreach (RowReject r in review.Rejects)
                {
                    Rejects.Add(r);
                }

                foreach (RowReject w in review.Warnings)
                {
                    ReviewWarnings.Add(w);
                    if (w.Code == "STALE_FILE")
                    {
                        IsStaleFileWarningVisible = true;
                        StaleFileWarningMessage = w.Detail ?? _localizer.GetString("Import_StaleFile_Warning");
                    }
                }

                foreach (string c in review.UnmappableCodes)
                {
                    UnmappableCodes.Add(c);
                }

                ApplyRejectFilter();
                StatusKey = review.CanCommit ? "Import_ReviewReady" : "Import_ReviewBlocked";
                FailureMessage = null;
                return review.CanCommit ? PilotQueuePreviewResult.Ready : PilotQueuePreviewResult.Blocked;
            }
            else if (failure is not null)
            {
                _pilotStageToken = null;
                _pilotUploadId = null;
                _pilotPreviewSourceSha256 = null;
                ClearSchoolNameSuggestion();
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                Review = null;
                StatusKey = "Import_Failed";
                FailureMessage = LocalizeFailure(failure);
                return PilotQueuePreviewResult.Failed;
            }
            else
            {
                _pilotStageToken = null;
                _pilotUploadId = null;
                _pilotPreviewSourceSha256 = null;
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                Review = null;
                StatusKey = "Import_Failed";
                FailureMessage = LocalizeImportError(ImportErrorCodes.Unknown);
                return PilotQueuePreviewResult.Failed;
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentSinglePreview(previewRevision, previewKind, filePath, previewContext))
            {
                _pilotStageToken = null;
                _pilotUploadId = null;
                _pilotPreviewSourceSha256 = null;
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                if (ex is Pencil2ApiException apiEx)
                {
                    StatusKey = "Import_Failed";
                    FailureMessage = FormatPilotApiError(apiEx);
                }
                else
                {
                    UserError error = DescribeError(ex);
                    if (error.Kind != ErrorKind.Cancelled)
                    {
                        StatusKey = "Import_Failed";
                        FailureMessage = ex is IOException && error.Kind == ErrorKind.Unexpected
                            ? LocalizeImportError(ImportErrorCodes.FileReadError)
                            : error.Message;
                    }
                    else
                    {
                        return PilotQueuePreviewResult.StaleOrCancelled;
                    }
                }

                return PilotQueuePreviewResult.Failed;
            }

            return PilotQueuePreviewResult.StaleOrCancelled;
        }
        finally
        {
            OnPropertyChanged(nameof(CanCommit));
        }
    }

    private static FileStream DefaultOpenFileStream(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private string FormatPilotApiError(Pencil2ApiException apiEx)
    {
        if (apiEx.StatusCode == System.Net.HttpStatusCode.RequestEntityTooLarge
            || string.Equals(apiEx.ErrorCode, "STAGED_UPLOAD_TOO_LARGE", StringComparison.OrdinalIgnoreCase))
        {
            return "حجم الملف يتجاوز الحد الأقصى المسموح به للرفع على الخادم.";
        }

        if (!string.IsNullOrWhiteSpace(apiEx.ErrorCode))
        {
            string code = apiEx.ErrorCode.Trim();
            if (_localizer.TryGetString(ImportErrorCodes.MessageKey(code), out string localized)
                || _localizer.TryGetString($"Errors.{code}", out localized))
            {
                return localized;
            }
        }

        return DescribeError(apiEx).Message;
    }

    private bool IsCurrentSinglePreview(
        long revision,
        ImportKind kind,
        string filePath,
        ImportContext context) =>
        revision == _singlePreviewRevision
        && SelectedCard?.Kind == kind
        && string.Equals(FilePath, filePath, StringComparison.Ordinal)
        && string.Equals(Context.SchoolYear, context.SchoolYear, StringComparison.Ordinal)
        && string.Equals(Context.InstitutionCode, context.InstitutionCode, StringComparison.Ordinal)
        && string.Equals(Context.CycleCode, context.CycleCode, StringComparison.Ordinal)
        && Context.ActorUserId == context.ActorUserId
        && (!HasPilotQueue || IsCurrentPilotQueue());

    public async Task CommitAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            if (DiscardStalePilotQueue())
            {
                return;
            }

            PilotQueueFileItem? item = ActivePilotQueueItem;
            PilotQueueCommitResult disposition = await CommitPilotAsync(ct).ConfigureAwait(true);
            if (item is not null)
            {
                await AdvancePilotQueueAfterCommitAsync(item, disposition, ct).ConfigureAwait(true);
            }
            return;
        }

        if (_committingSingle || SelectedCard?.Kind is null || Review is null || _stageToken is null || !CanCommitCore)
        {
            return;
        }

        ImportKind committedKind = SelectedCard.Kind!.Value;
        ImportReviewReport committedReview = Review;
        ImportStageToken stageToken = _stageToken;
        string committedFilePath = FilePath;
        ImportContext committedContext = Context;
        long commitRevision = _singlePreviewRevision;
        bool IsCurrentCommit() =>
            IsCurrentSinglePreview(commitRevision, committedKind, committedFilePath, committedContext);
        bool returnToSource = false;
        _committingSingle = true;
        using IDisposable busy = BeginBusy();
        try
        {
            var (result, failure) = await _pipeline
                .CommitAsync(stageToken, ChangesConfirmed, ct)
                .ConfigureAwait(true);

            if (!IsCurrentCommit() || _stageToken != stageToken)
            {
                return;
            }

            if (result is not null)
            {
                _stageToken = null;
                if (Review is not null)
                {
                    Review = Review with { CanCommit = false };
                }

                ChangesConfirmed = false;
                StatusKey = "Import_Committed";
                FailureMessage = null;
                RecordCommittedResult(result);
                if (IsImportDialogOpen)
                {
                    ImportResult = result;
                }
                else
                {
                    _prompts.Toast(_localizer.GetString("Import_Committed"));
                }

                // The import is already saved: a failed count/mapping refresh must
                // never turn the success into a failure message.
                await RefreshAfterCommitAsync(committedReview, result, IsCurrentCommit, ct).ConfigureAwait(true);
                if (IsCurrentCommit())
                {
                    StatusKey = "Import_Committed";
                    FailureMessage = null;
                    returnToSource = IsContextualImport && !IsImportDialogOpen
                        && !ReviewHasStudentRosterExclusions(committedReview)
                        && result.SaveState == ImportSaveState.FullySaved
                        && result.Rejects.Count == 0
                        && committedReview.Warnings.Count == 0
                        && !HasDepartedStudents && !CanSwitch
                        && (committedKind != ImportKind.FetTimetable
                            || !IsMappingPanelVisible && TotalUnresolvedCount == 0);
                }
            }
            else if (failure is not null)
            {
                ImportBatchStatus? outcome = await ReadAttemptStatusAsync(failure, ct).ConfigureAwait(true);
                if (!IsCurrentCommit() || _stageToken != stageToken || ct.IsCancellationRequested)
                {
                    return;
                }
                RequireFreshPreview(stageToken);
                StatusKey = outcome is null ? "Import_Failed" : $"Import_Attempt_{outcome}";
                FailureMessage = DescribeCommitOutcome(failure, outcome);
                _prompts.Toast(FailureMessage, isError: outcome is not (
                    ImportBatchStatus.Succeeded or ImportBatchStatus.Partial or ImportBatchStatus.NoOp));
                await RefreshAttemptHistoryAfterFailureAsync(committedContext, ct).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentCommit() && _stageToken == stageToken)
            {
                RequireFreshPreview(stageToken);
                UserError error = DescribeError(ex);
                if (error.Kind != ErrorKind.Cancelled)
                {
                    StatusKey = "Import_Failed";
                    FailureMessage = error.Message;
                    _prompts.Toast(error.Message, isError: true);
                }
            }
        }
        finally
        {
            _committingSingle = false;
            if (!IsCurrentCommit())
            {
                // The pipeline may have released a failed claim after its preview was replaced.
                _pipeline.DiscardStage(stageToken);
            }
            OnPropertyChanged(nameof(CanCommit));
        }

        if (returnToSource && !ct.IsCancellationRequested)
        {
            await ReturnToSourceAsync(ct).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Request identity for a staged pilot commit. The coordinator reuses
    /// the pending operation id only while this fingerprint is unchanged, so
    /// changed input, a different confirmation, another destination, or
    /// another session scope always gets a fresh id.
    /// </summary>
    private string BuildPilotCommitFingerprint(
        string stageToken,
        string? uploadId,
        ImportKind kind,
        bool changesConfirmed,
        bool acknowledgeStaleFile,
        ImportContext context)
    {
        string sessionStamp = string.Empty;
        try
        {
            PilotSessionState.RequestScope? scope = _pilotSession?.CaptureScope();
            if (scope is not null)
            {
                sessionStamp = PilotImportCommitCoordinator.Fingerprint(
                    scope.Token, scope.CycleCode, scope.SchoolYear);
            }
        }
        catch (AuthorizationException)
        {
            // No pilot session scope: the actor/context parts still apply.
        }

        long actorId = 0;
        try
        {
            actorId = _actorProvider.Current.UserId;
        }
        catch (AuthorizationException)
        {
            // No session yet: the remaining parts still scope the identity.
        }

        SchoolNameUpdateDecisionDto? schoolNameDecision = BuildSchoolNameDecision();
        return PilotImportCommitCoordinator.Fingerprint(
            stageToken,
            uploadId,
            kind.ToString(),
            changesConfirmed ? "1" : "0",
            acknowledgeStaleFile ? "1" : "0",
            schoolNameDecision?.Action.ToString() ?? "none",
            schoolNameDecision?.ManualSchoolName ?? string.Empty,
            context.SchoolYear,
            context.CycleCode,
            context.InstitutionCode,
            actorId.ToString(CultureInfo.InvariantCulture),
            sessionStamp);
    }

    private async Task<PilotQueueCommitResult> CommitPilotAsync(CancellationToken ct)
    {
        if (_committingSingle || SelectedCard?.Kind is null || Review is null || string.IsNullOrWhiteSpace(_pilotStageToken) || !CanCommitCore)
        {
            return PilotQueueCommitResult.NotStartedOrStale;
        }

        if (_pilotGateway is null)
        {
            FailUnsupportedPilotOperation("اعتماد الاستيراد على الخادم غير متاح في هذه الجلسة.");
            return PilotQueueCommitResult.DefinitiveFailure;
        }

        ImportKind committedKind = SelectedCard.Kind!.Value;
        ImportReviewReport committedReview = Review;
        string stageToken = _pilotStageToken!;
        string? uploadId = _pilotUploadId;
        string committedFilePath = FilePath;
        ImportContext committedContext = Context;
        long commitRevision = _singlePreviewRevision;
        bool IsCurrentCommit() =>
            IsCurrentSinglePreview(commitRevision, committedKind, committedFilePath, committedContext);

        bool returnToSource = false;
        _committingSingle = true;
        OnPropertyChanged(nameof(CanEditPilotQueueConfirmation));
        using IDisposable busy = BeginBusy();
        SchoolNameUpdateDecisionDto? schoolNameDecision = BuildSchoolNameDecision();
        string operationId = _pilotCommitCoordinator.GetOrCreateOperationId(
            BuildPilotCommitFingerprint(stageToken, uploadId, committedKind, ChangesConfirmed, AcknowledgeStaleFile, committedContext));
        PilotQueueCommitResult commitResult = PilotQueueCommitResult.NotStartedOrStale;
        try
        {
            ImportCenterCommitOutcome outcome = await _pilotGateway.CommitAsync(
                new ImportCenterCommitRequest(
                    stageToken,
                    committedKind,
                    uploadId,
                    ChangesConfirmed,
                    SchoolYear: committedContext.SchoolYear,
                    CycleCode: committedContext.CycleCode,
                    SchoolNameDecision: schoolNameDecision),
                operationId,
                ct).ConfigureAwait(true);

            if (!IsCurrentCommit() || !string.Equals(_pilotStageToken, stageToken, StringComparison.Ordinal))
            {
                return PilotQueueCommitResult.NotStartedOrStale;
            }

            if (outcome.Commit is { } commitResponse)
            {
                ImportCommitResult result = commitResponse.Result;
                commitResult = PilotQueueCommitResult.Committed;
                _pilotCommitCoordinator.MarkDefinitiveOutcome();
                IsCommitOutcomeUncertain = false;
                _pilotStageToken = null;
                _pilotUploadId = null;
                ClearSchoolNameSuggestion();
                if (Review is not null)
                {
                    Review = Review with { CanCommit = false };
                }

                ChangesConfirmed = false;
                StatusKey = "Import_Committed";
                FailureMessage = null;
                RecordCommittedResult(result);
                if (IsImportDialogOpen)
                {
                    ImportResult = result;
                }
                else
                {
                    _prompts.Toast(_localizer.GetString("Import_Committed"));
                }

                _lastServerState = null;
                try
                {
                    await RefreshStateAsync(ct).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                    return commitResult;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Post-commit state refresh failed for {ImportKind}", committedKind);
                }

                if (IsCurrentCommit())
                {
                    if (committedKind == ImportKind.MassarStudents)
                    {
                        DepartedStudents.Clear();
                        foreach (ImportDepartedStudentDto departed in commitResponse.DepartedStudents)
                        {
                            DepartedStudents.Add(new DepartedStudentItem(
                                id: departed.Id,
                                code: departed.Code,
                                fullName: departed.FullName,
                                section: departed.Section ?? string.Empty));
                        }

                        OnPropertyChanged(nameof(HasDepartedStudents));
                    }

                    StatusKey = "Import_Committed";
                    FailureMessage = null;
                    returnToSource = IsContextualImport && !IsImportDialogOpen && !HasPilotQueuePendingItems
                        && !ReviewHasStudentRosterExclusions(committedReview)
                        && result.SaveState == ImportSaveState.FullySaved
                        && result.Rejects.Count == 0
                        && committedReview.Warnings.Count == 0
                        && !HasDepartedStudents && !CanSwitch
                        && (committedKind != ImportKind.FetTimetable
                            || !IsMappingPanelVisible && TotalUnresolvedCount == 0);
                }
            }
            else if (outcome.Failure is { } failure)
            {
                // An outcome the server could not decide keeps the operation
                // id, stage, and confirmation flags for a manual replay.
                PilotCommitFailureDisposition disposition =
                    _pilotCommitCoordinator.ApplyFailureOutcome(failure.OutcomeConfirmed);
                commitResult = disposition == PilotCommitFailureDisposition.RetainedUncertain
                    ? PilotQueueCommitResult.Uncertain
                    : PilotQueueCommitResult.DefinitiveFailure;
                IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
                if (disposition == PilotCommitFailureDisposition.ClearedDefinitive)
                {
                    _pilotStageToken = null;
                    _pilotUploadId = null;
                    if (Review is not null)
                    {
                        Review = Review with { CanCommit = false };
                    }

                    ChangesConfirmed = false;
                }

                ImportBatchStatus? batchStatus = await ReadAttemptStatusAsync(failure, ct).ConfigureAwait(true);
                if (!IsCurrentCommit() || ct.IsCancellationRequested)
                {
                    return commitResult;
                }

                StatusKey = batchStatus is null ? "Import_Failed" : $"Import_Attempt_{batchStatus}";
                FailureMessage = DescribeCommitOutcome(failure, batchStatus);
                _prompts.Toast(FailureMessage, isError: batchStatus is not (
                    ImportBatchStatus.Succeeded or ImportBatchStatus.Partial or ImportBatchStatus.NoOp));
                _lastServerState = null;
                await RefreshAttemptHistoryAfterFailureAsync(committedContext, ct).ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentCommit() && string.Equals(_pilotStageToken, stageToken, StringComparison.Ordinal))
            {
                if (ex is Pencil2ApiException apiEx)
                {
                    // Shared runner classification: retryable failures (5xx,
                    // 408, 409 OPERATION_IN_FLIGHT, DB_BUSY) retain the
                    // operation id, stage, and confirmations as uncertain;
                    // a payload mismatch clears only the id; a permanent
                    // failure clears the staged preview as before.
                    PilotCommitFailureDisposition disposition =
                        _pilotCommitCoordinator.ApplyException(apiEx);
                    commitResult = disposition == PilotCommitFailureDisposition.RetainedUncertain
                        ? PilotQueueCommitResult.Uncertain
                        : PilotQueueCommitResult.DefinitiveFailure;
                    IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
                    if (disposition == PilotCommitFailureDisposition.ClearedDefinitive)
                    {
                        _pilotStageToken = null;
                        _pilotUploadId = null;
                        if (Review is not null)
                        {
                            Review = Review with { CanCommit = false };
                        }

                        ChangesConfirmed = false;
                    }

                    StatusKey = "Import_Failed";
                    FailureMessage = FormatPilotApiError(apiEx);
                    _prompts.Toast(FailureMessage, isError: true);
                }
                else
                {
                    PilotCommitFailureDisposition disposition =
                        _pilotCommitCoordinator.ApplyException(ex);
                    commitResult = disposition == PilotCommitFailureDisposition.RetainedUncertain
                        ? PilotQueueCommitResult.Uncertain
                        : PilotQueueCommitResult.DefinitiveFailure;
                    IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
                    UserError error = DescribeError(ex);
                    if (error.Kind != ErrorKind.Cancelled)
                    {
                        StatusKey = "Import_Failed";
                        FailureMessage = error.Message;
                        _prompts.Toast(error.Message, isError: true);
                    }
                }
            }
        }
        finally
        {
            _committingSingle = false;
            OnPropertyChanged(nameof(CanEditPilotQueueConfirmation));
            OnPropertyChanged(nameof(CanCommit));
        }

        if (returnToSource && !ct.IsCancellationRequested)
        {
            await ReturnToSourceAsync(ct).ConfigureAwait(true);
        }

        return commitResult;
    }

    private void RequireFreshPreview(ImportStageToken stageToken)
    {
        _stageToken = null;
        _pipeline.DiscardStage(stageToken);
        if (Review is not null)
        {
            Review = Review with { CanCommit = false };
        }
        ChangesConfirmed = false;
    }

    private async Task RefreshAfterCommitAsync(
        ImportReviewReport committedReview,
        ImportCommitResult commitResult,
        Func<bool> isCurrent,
        CancellationToken ct)
    {
        ImportKind committedKind = committedReview.Kind;
        try
        {
            await RefreshStateAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // Best effort: the commit already succeeded.
            Log.Warning(ex, "Post-commit state refresh failed for {ImportKind}", committedKind);
        }

        if (!isCurrent())
        {
            return;
        }

        try
        {
            // Phase C.2: Check for departed students if MassarStudents was committed
            if (committedKind == ImportKind.MassarStudents)
            {
                await CheckDepartedStudentsAsync(
                    commitResult.StudentCoverage ?? committedReview.StudentCoverage,
                    isCurrent,
                    ct).ConfigureAwait(true);
            }
            else if (committedKind == ImportKind.FetTimetable)
            {
                await PrepareFetCycleSwitchAsync(committedReview, ct, isCurrent).ConfigureAwait(true);
                if (isCurrent())
                {
                    await RefreshFetMappingsAsync(openWhenUnresolved: true, ct).ConfigureAwait(true);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Same: post-commit hints are optional.
            Log.Warning(ex, "Post-commit follow-up refresh failed for {ImportKind}", committedKind);
        }
    }

    private async Task CheckDepartedStudentsAsync(
        StudentRosterCoverage? coverage, Func<bool> isCurrent, CancellationToken ct)
    {
        var existingActive = await _studentRepo.GetActiveCodesAsync(Context.SchoolYear, Context.CycleCode, ct)
            .ConfigureAwait(true);

        if (!isCurrent())
        {
            return;
        }

        DepartedStudents.Clear();
        foreach (var student in DepartedStudentsDetector.Find(coverage, existingActive))
        {
            DepartedStudents.Add(new DepartedStudentItem(
                id: student.Id,
                code: student.Code,
                fullName: student.FullName,
                section: student.Section));
        }

        OnPropertyChanged(nameof(HasDepartedStudents));
    }

    private async Task ApplyDepartedStatusAsync(CancellationToken ct)
    {
        if (!EnsureCanWrite())
        {
            return;
        }

        if (IsPilotMode)
        {
            await ApplyPilotDepartedStatusAsync(ct).ConfigureAwait(true);
            return;
        }

        var itemsToUpdate = DepartedStudents
            .Where(d => d.IsSelected)
            .Select(d => (StudentId: d.Id, Status: d.SelectedStatus))
            .ToList();

        if (itemsToUpdate.Count > 0)
        {
            using IDisposable busy = BeginBusy();
            int count = await _studentRepo.UpdateStatusBulkAsync(itemsToUpdate, Context.CycleCode, ct)
                .ConfigureAwait(true);
            _prompts.Toast($"تم تحديث وضعية {count} تلميذ بنجاح.");
            DepartedStudents.Clear();
            OnPropertyChanged(nameof(HasDepartedStudents));
            await RefreshStateAsync(ct).ConfigureAwait(true);
        }
    }

    private async Task ApplyPilotDepartedStatusAsync(CancellationToken ct)
    {
        if (_pilotGateway is null)
        {
            FailUnsupportedPilotOperation("تحيين وضعيات التلاميذ غير متاح في هذه الجلسة.");
            return;
        }

        List<ImportDepartedStatusItemDto> items = DepartedStudents
            .Where(d => d.IsSelected)
            .Select(d => new ImportDepartedStatusItemDto(d.Id, d.SelectedStatus))
            .ToList();

        if (items.Count == 0)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        ImportDepartedStatusResponse response = await _pilotGateway.UpdateDepartedStatusAsync(
            new ImportDepartedStatusRequest(Context.SchoolYear, items),
            Guid.NewGuid().ToString("N"),
            ct).ConfigureAwait(true);
        _prompts.Toast($"تم تحديث وضعية {response.UpdatedCount} تلميذ بنجاح.");
        DepartedStudents.Clear();
        OnPropertyChanged(nameof(HasDepartedStudents));
        _lastServerState = null;
        await RefreshStateAsync(ct).ConfigureAwait(true);
    }

    private void FailUnsupportedPilotOperation(string detail)
    {
        StatusKey = "Import_Failed";
        FailureMessage = PilotNotSupportedMessage(detail);
        _prompts.Toast(FailureMessage, isError: true);
    }

    private bool EnsureCanWrite()
    {
        if (CanWrite)
        {
            return true;
        }

        FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Forbidden));
        _prompts.Toast(FailureMessage, isError: true);
        return false;
    }

    private void SkipDeparted()
    {
        DepartedStudents.Clear();
        OnPropertyChanged(nameof(HasDepartedStudents));
    }

    private async Task ClearDataAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("مسح البيانات غير مدعوم في الوضع التجريبي للخادم المركزي.");
            return;
        }

        if (SelectedCard is null || !EnsureCanWrite())
        {
            return;
        }

        string title = _localizer.GetString("Import_Clear_ConfirmTitle");
        string message = _localizer.GetString("Import_Clear_ConfirmMessage", SelectedCard.Title);

        bool confirmed = _messages is not null
            ? (await _messages.ConfirmAsync(new ConfirmRequest(
                title,
                message,
                ConfirmType.Danger,
                ConfirmText: "مسح البيانات"), ct).ConfigureAwait(true)).Confirmed
            : await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        if (SelectedCard.Kind == ImportKind.MassarStudents)
        {
            int deleted = await _studentYearClear.DeleteByYearAsync(Context.SchoolYear, ct).ConfigureAwait(true);
            _prompts.Toast($"تم حذف بيانات {deleted} تلميذ بنجاح.");
        }
        else if (SelectedCard.Kind == ImportKind.FetTimetable)
        {
            await ClearFetTimetableAsync(ct).ConfigureAwait(true);
        }

        await RefreshStateAsync(ct).ConfigureAwait(true);
        DiscardSingleStage();
        Review = null;
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();
    }

    /// <summary>
    /// The one effective report for the current review: preview data before a
    /// commit, the authoritative commit result after one (a selected committed
    /// batch file contributes its own result). Dialog list, clipboard, CSV,
    /// and command availability all read this.
    /// </summary>
    private ImportReportData? BuildCurrentReport() =>
        ImportReportBuilder.From(Review, SelectedBatchFile?.Result ?? _committedImportResult);

    /// <summary>
    /// Records a successful commit outcome and switches the on-screen reject
    /// list to the actual rejects (including persistence-time rejects that
    /// followed a clean preview). Preview warnings stay in
    /// <see cref="ReviewWarnings"/> untouched.
    /// </summary>
    private void RecordCommittedResult(ImportCommitResult result)
    {
        _committedImportResult = result;
        RefreshReportRejectList();
    }

    private void RefreshReportRejectList()
    {
        Rejects.Clear();
        ImportReportData? report = BuildCurrentReport();
        if (report is not null)
        {
            foreach (RowReject reject in report.Rejects)
            {
                Rejects.Add(reject);
            }
        }

        ApplyRejectFilter();
        NotifyImportCompletionChanged();
    }

    private void ApplyRejectFilter()
    {
        FilteredRejects.Clear();
        string filter = RejectFilter.Trim();
        foreach (var r in Rejects.Concat(ReviewWarnings))
        {
            if (string.IsNullOrEmpty(filter) ||
                r.Code.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (r.Detail is not null && r.Detail.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                FilteredRejects.Add(r);
            }
        }
    }

    internal Func<string?>? SaveFilePicker { get; set; }

    private void ExportReport()
    {
        ImportReportData? report = BuildCurrentReport();
        if (report is null)
        {
            return;
        }

        string? fileName = SaveFilePicker is not null
            ? SaveFilePicker()
            : PromptSaveFilePath();

        if (!string.IsNullOrEmpty(fileName))
        {
            File.WriteAllText(fileName, report.ToCsv(_localizer.GetString), Encoding.UTF8);
            _prompts.Toast("تم حفظ التقرير بنجاح.");
        }
    }

    private static string? PromptSaveFilePath()
    {
        var sfd = new SaveFileDialog
        {
            FileName = string.Create(CultureInfo.InvariantCulture, $"تقرير_استيراد_{DateTime.Now:yyyyMMdd_HHmm}.csv"),
            Filter = "CSV files (*.csv)|*.csv"
        };
        return sfd.ShowDialog() == true ? sfd.FileName : null;
    }

    private void CopyReport()
    {
        ImportReportData? report = BuildCurrentReport();
        if (report is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(report.ToClipboardText(StudentRosterExclusionMessages));
            _prompts.Toast("تم نسخ ملخص التقرير للحافظة.");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard can be locked by another process; never crash the page.
            _prompts.Toast("تعذر النسخ إلى الحافظة. حاول مرة أخرى.", isError: true);
        }
    }
}
