// M11 Import Center ViewModel.
// Implements Card-per-type UI, safe Preview-Review-Commit pipeline, Attadbir safeguards
// (stale-file check, departed students, order prerequisites), report export, and localized resx messages.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel : PageViewModel, IPageActivation
{
    private readonly ImportPipeline _pipeline;
    private readonly IStudentRepository _studentRepo;
    private readonly IStudentYearClear _studentYearClear;
    private readonly ISchoolIdentityStore _schoolIdentityStore;
    private readonly IActorProvider _actorProvider;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly IAuditReader _auditReader;
    private readonly IUserPrompts _prompts;
    private readonly ILocalizer _localizer;
    private readonly ImportResumeSlot? _resumeSlot;
    private readonly ICycleProvider? _cycleProvider;
    private readonly IDestinationSwitcher? _destinationSwitcher;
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

    private readonly IAsyncRelayCommand _previewCommand;
    private readonly IAsyncRelayCommand _commitCommand;
    private readonly IRelayCommand _pickFileCommand;
    private readonly IAsyncRelayCommand _clearCommand;
    private readonly IRelayCommand _exportReportCommand;
    private readonly IRelayCommand _copyReportCommand;
    private readonly IAsyncRelayCommand<object?> _selectCardCommand;
    private readonly IAsyncRelayCommand _applyDepartedStatusCommand;
    private readonly IRelayCommand _skipDepartedCommand;
    private readonly IAsyncRelayCommand _switchDestinationCommand;
    private readonly IAsyncRelayCommand<object?> _undoGradeImportCommand;
    private readonly IAsyncRelayCommand _loadRecentImportsCommand;

    private static readonly TimeSpan ResumeMaxAge = TimeSpan.FromMinutes(5);

    private DestinationSwitch? _switchTarget;
    private bool _canSwitch;
    private string _switchTargetText = string.Empty;
    private string _switchStudentsNote = string.Empty;
    private string _switchNotAllowedText = string.Empty;

    private ImportTypeCardViewModel? _selectedCard;
    private ImportTypeCardViewModel? _recommendedCard;
    private string _filePath = string.Empty;
    private ImportReviewReport? _review;
    private ImportStageToken? _stageToken;
    private long _singlePreviewRevision;

    private string _statusKey = "Import_Idle";
    private string? _failureMessage;
    private bool _destinationContextFailed;
    private string _rejectFilter = string.Empty;
    private bool _isRecentImportsExpanded;
    private int _recentImportsRevision;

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
        ImportResumeSlot? resumeSlot = null,
        ICycleProvider? cycleProvider = null,
        IDestinationSwitcher? destinationSwitcher = null,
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
        CorrectionExecution? corrections = null)
        : base(errors)
    {
        _pipeline = pipeline;
        _studentRepo = studentRepo;
        _studentYearClear = studentYearClear;
        _schoolIdentityStore = schoolIdentityStore;
        _actorProvider = actorProvider;
        _schoolYearProvider = schoolYearProvider;
        _auditReader = auditReader;
        _prompts = prompts;
        _localizer = localizer;
        _resumeSlot = resumeSlot;
        _cycleProvider = cycleProvider;
        _destinationSwitcher = destinationSwitcher;
        _identityProbe = identityProbe;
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

        _previewCommand = GuardedCommand(
            ct => PreviewAsync(ct),
            () => !IsBusy && FilePath.Length > 0 && SelectedCard?.IsEnabled == true);
        PreviewCommand = _previewCommand;
        // H4: the view binds SelectCardCommand on every card; without it only the
        // initially selected card could ever be used.
        _selectCardCommand = GuardedCommand<object?>(
            (parameter, _) =>
            {
                if (parameter is ImportTypeCardViewModel { IsEnabled: true } card)
                {
                    SelectedCard = card;
                }

                return Task.CompletedTask;
            },
            parameter => !IsBusy && parameter is ImportTypeCardViewModel { IsEnabled: true });
        SelectCardCommand = _selectCardCommand;
        _commitCommand = GuardedCommand(ct => CommitAsync(ct), () => CanCommit);
        CommitCommand = _commitCommand;
        _pickFileCommand = GuardedSyncCommand(PickFile, () => !IsBusy && SelectedCard?.IsEnabled == true);
        PickFileCommand = _pickFileCommand;
        _clearCommand = GuardedCommand(
            ct => ClearDataAsync(ct),
            () => !IsBusy && CanClearSelectedCard);
        ClearCommand = _clearCommand;
        _exportReportCommand = GuardedSyncCommand(
            ExportReport, () => Review is not null && Review.Rejects.Count > 0);
        ExportReportCommand = _exportReportCommand;
        _copyReportCommand = GuardedSyncCommand(CopyReport, () => Review is not null);
        CopyReportCommand = _copyReportCommand;
        _applyDepartedStatusCommand = GuardedCommand(
            ct => ApplyDepartedStatusAsync(ct), () => !IsBusy && DepartedStudents.Count > 0);
        ApplyDepartedStatusCommand = _applyDepartedStatusCommand;
        _skipDepartedCommand = GuardedSyncCommand(SkipDeparted, () => DepartedStudents.Count > 0);
        SkipDepartedCommand = _skipDepartedCommand;
        _switchDestinationCommand = GuardedCommand(
            ct => SwitchDestinationAsync(ct),
            () => false);
        SwitchDestinationCommand = _switchDestinationCommand;
        _undoGradeImportCommand = GuardedCommand<object?>(
            (parameter, ct) => UndoGradeImportAsync(parameter as RecentImportItem, ct),
            parameter => !IsBusy && parameter is RecentImportItem { CanUndo: true });
        UndoGradeImportCommand = _undoGradeImportCommand;
        _loadRecentImportsCommand = GuardedCommand(LoadRecentImportsOnDemandAsync);

        InitializeBatchCommands();
        InitializeAbsenceBatchCommands();
        InitializeFetMappingCommands();
        InitializeCards();
    }

    /// <summary>Called by the shell each time the page is shown.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        _resumeSlot?.Clear();
        await RefreshStateAsync(ct).ConfigureAwait(true);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy) || string.IsNullOrEmpty(e.PropertyName))
        {
            NotifyBusyDependentCommands();
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(SelectedCard):
                _previewCommand.NotifyCanExecuteChanged();
                _pickFileCommand.NotifyCanExecuteChanged();
                _clearCommand.NotifyCanExecuteChanged();
                _loadFilesCommand.NotifyCanExecuteChanged();
                _chooseFolderCommand.NotifyCanExecuteChanged();
                break;
            case nameof(FilePath):
                _previewCommand.NotifyCanExecuteChanged();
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
        _previewCommand.NotifyCanExecuteChanged();
        _selectCardCommand.NotifyCanExecuteChanged();
        _commitCommand.NotifyCanExecuteChanged();
        _pickFileCommand.NotifyCanExecuteChanged();
        _clearCommand.NotifyCanExecuteChanged();
        _applyDepartedStatusCommand.NotifyCanExecuteChanged();
        _switchDestinationCommand.NotifyCanExecuteChanged();
        _undoGradeImportCommand.NotifyCanExecuteChanged();
        _loadFilesCommand.NotifyCanExecuteChanged();
        _chooseFolderCommand.NotifyCanExecuteChanged();
        _commitAllCommand.NotifyCanExecuteChanged();
        _switchToGroupCommand.NotifyCanExecuteChanged();
        _commitAllAbsencesCommand?.NotifyCanExecuteChanged();
        _loadAbsencesBatchCommand?.NotifyCanExecuteChanged();
        _clearAbsenceBatchCommand?.NotifyCanExecuteChanged();
        NotifyFetMappingCommands();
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
                foreach (var c in Cards)
                {
                    c.IsSelected = (c == value);
                }
                DiscardSingleStage();
                ClearBatch();
                ClearAbsenceBatch();
                IsStaleFileWarningVisible = false;
                AcknowledgeStaleFile = false;
                ClearSwitchBanner();
                StatusKey = "Import_Idle";
                FailureMessage = null;
                OnPropertyChanged(nameof(IsGradesCard));
                OnPropertyChanged(nameof(CanBatchGrades));
                OnPropertyChanged(nameof(IsAbsencesCard));
                OnPropertyChanged(nameof(CanBatchAbsences));
                OnPropertyChanged(nameof(IsClearVisible));
            }
        }
    }

    public ImportTypeCardViewModel? RecommendedCard
    {
        get => _recommendedCard;
        private set => SetProperty(ref _recommendedCard, value);
    }

    /// <summary>The folder/multi-file controls only apply to the Grades card.</summary>
    public bool IsGradesCard => SelectedCard?.Kind == ImportKind.Grades;
    public bool IsAbsencesCard => SelectedCard?.Kind == ImportKind.Absences;
    public bool CanBatchAbsences => IsAbsencesCard;

    public bool IsClearVisible => SelectedCard?.Kind is ImportKind.MassarStudents or ImportKind.FetTimetable;

    /// <summary>True when the Grades card can use the batch path (the probe is wired).</summary>
    public bool CanBatchGrades => IsGradesCard && _identityProbe is not null;

    public string FilePath
    {
        get => _filePath;
        set
        {
            if (SetProperty(ref _filePath, value))
            {
                DiscardSingleStage();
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
                OnPropertyChanged(nameof(HasReview));
                // The single-file commit button binds to IsSingleReview, which derives from Review.
                OnPropertyChanged(nameof(IsSingleReview));
                OnPropertyChanged(nameof(HasDiff));
                OnPropertyChanged(nameof(Diff));
                OnPropertyChanged(nameof(ReviewWarningsCountText));
                OnPropertyChanged(nameof(RequiresChangeConfirmation));
                OnPropertyChanged(nameof(IsSingleConfirmationVisible));
                OnPropertyChanged(nameof(ConfirmationText));
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public bool HasReview => _review is not null;

    public bool HasDiff => _review?.Diff is not null;

    public GradeDiff? Diff => _review?.Diff;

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
        ImportStageToken? token = _stageToken;
        _stageToken = null;
        if (token is not null)
        {
            _pipeline.DiscardStage(token);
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
            if (SetProperty(ref _context, value))
            {
                DiscardSingleStage();
                RecommendedCard = null;
                OnPropertyChanged(nameof(HasImportDestination));
                OnPropertyChanged(nameof(DestinationCycleLabel));
                OnPropertyChanged(nameof(IsHistoricalYear));
                OnPropertyChanged(nameof(IsFutureYear));
                OnPropertyChanged(nameof(CanCorrectMappings));
                OnPropertyChanged(nameof(SaveMappingsText));
                OnPropertyChanged(nameof(SaveSectionMappingsText));
                NotifyFetMappingCommands();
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
        SelectedCard?.Kind == ImportKind.MassarStudents && SelectedCard.RecordCount > 0
        || SelectedCard?.Kind == ImportKind.FetTimetable && IsFetTimetableLoaded;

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
        private set
        {
            if (SetProperty(ref _switchTargetText, value))
            {
                OnPropertyChanged(nameof(SwitchButtonText));
            }
        }
    }

    public string SwitchButtonText =>
        _localizer.GetString("Import_Switch_Button", SwitchTargetText);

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
                OnPropertyChanged(nameof(IsSwitchButtonVisible));
                OnPropertyChanged(nameof(IsSwitchNotAllowed));
                _switchDestinationCommand.NotifyCanExecuteChanged();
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

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "WPF binding target")]
    public bool IsSwitchButtonVisible => false;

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

    private bool CanCommitCore => !HasBatch &&
                                  _stageToken is not null &&
                                  CanWrite &&
                                  Review?.CanCommit == true &&
                                  (!RequiresChangeConfirmation || ChangesConfirmed) &&
                                  (!IsStaleFileWarningVisible || AcknowledgeStaleFile);

    public ICommand PreviewCommand { get; }
    public ICommand SelectCardCommand { get; }
    public ICommand CommitCommand { get; }
    public ICommand PickFileCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ExportReportCommand { get; }
    public ICommand CopyReportCommand { get; }
    public ICommand ApplyDepartedStatusCommand { get; }
    public ICommand SkipDepartedCommand { get; }
    public ICommand SwitchDestinationCommand { get; }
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

        ApplyCommitterAvailability();
        SelectedCard = Cards.FirstOrDefault();
    }

    private bool HasCommitter(ImportKind kind) => _pipeline.Committers.Any(c => c.Kind == kind);

    /// <summary>
    /// A card whose kind has no registered committer must not be selectable: previewing it would only end
    /// in IMPORT_UNAVAILABLE with no explanation.
    /// </summary>
    private void ApplyCommitterAvailability()
    {
        foreach (ImportTypeCardViewModel card in Cards)
        {
            if (!HasCommitter(card.Kind))
            {
                card.IsEnabled = false;
                card.DisabledReason ??= _localizer.GetString("Import_Error_IMPORT_UNAVAILABLE");
            }
        }
    }

    public async Task RefreshStateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        ClearSwitchBanner();
        string previousYear = Context.SchoolYear;
        string previousCycle = Context.CycleCode;
        long previousActor = Context.ActorUserId;

        if (!await TryBuildDestinationContextAsync(ct).ConfigureAwait(true))
        {
            return;
        }

        bool contextChanged = (!string.IsNullOrEmpty(previousYear) && !string.Equals(previousYear, Context.SchoolYear, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrEmpty(previousCycle) && !string.Equals(previousCycle, Context.CycleCode, StringComparison.OrdinalIgnoreCase))
            || (previousActor != 0 && previousActor != Context.ActorUserId);

        if (contextChanged)
        {
            InvalidatePendingPreview();
        }

        try
        {
            await RefreshCardsAndCountsAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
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

    private async Task<bool> TryBuildDestinationContextAsync(CancellationToken ct)
    {
        try
        {
            SchoolIdentity identity = await Task.Run(() => _schoolIdentityStore.GetAsync(ct), ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            ActorContext actor = _actorProvider.Current;
            string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();

            Context = new ImportContext(
                SchoolYear: activeYear ?? string.Empty,
                InstitutionCode: identity.SchoolCode,
                CycleCode: actor.CycleCode,
                ActorUserId: actor.UserId,
                InstitutionName: identity.SchoolName);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            // Fail closed: preview/commit report DESTINATION_CONTEXT_UNAVAILABLE.
            Context = new ImportContext(string.Empty, string.Empty, string.Empty, 0);
            _destinationContextFailed = true;
            StatusKey = "Import_Failed";
            FailureMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE") + error.ReferenceSuffix;
            foreach (var card in Cards)
            {
                card.IsEnabled = false;
                card.DisabledReason = FailureMessage;
            }

            await RefreshRecentImportsIfVisibleAsync(allowUndo: false, ct).ConfigureAwait(true);
            return false;
        }

        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(CanCommit));

        bool yearMissing = string.IsNullOrWhiteSpace(Context.SchoolYear);
        bool cycleMissing = string.IsNullOrWhiteSpace(Context.CycleCode);
        if (yearMissing || cycleMissing)
        {
            _destinationContextFailed = true;
            StatusKey = "Import_Failed";
            if (cycleMissing && !yearMissing)
            {
                FailureMessage = _localizer.GetString("Import_Error_NO_USABLE_CYCLE");
            }
            else
            {
                var details = ImportPipeline.DestinationUnavailableDetails(Context, _localizer.GetString);
                FailureMessage = details.Count > 0
                    ? details[0]
                    : _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");
            }

            foreach (var card in Cards)
            {
                card.IsEnabled = false;
                card.DisabledReason = FailureMessage;
            }

            // Load recent audit entries for imports even if destination is unavailable
            await RefreshRecentImportsIfVisibleAsync(allowUndo: false, ct).ConfigureAwait(true);
            return false;
        }

        if (_destinationContextFailed)
        {
            _destinationContextFailed = false;
            StatusKey = "Import_Idle";
            FailureMessage = null;
        }

        return true;
    }

    private async Task RefreshCardsAndCountsAsync(CancellationToken ct)
    {
        ImportContext context = Context;
        ImportCounts counts = await Task.Run(() => ReadImportCountsAsync(context, ct), ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        var studentCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.MassarStudents);
        if (studentCard is not null)
        {
            studentCard.RecordCount = counts.Students;
            studentCard.Status = counts.Students > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
            studentCard.IsEnabled = true;
            studentCard.DisabledReason = null;
        }

        // R11.3: the Grades card shows the marks stored for the active year/cycle.
        var gradesCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.Grades);
        if (gradesCard is not null && counts.Grades is int markCount)
        {
            gradesCard.RecordCount = markCount;
            gradesCard.Status = markCount > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
        }

        var absencesCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.Absences);
        if (absencesCard is not null && counts.Absences is int absenceCount)
        {
            absencesCard.RecordCount = absenceCount;
            absencesCard.Status = counts.Students > 0 && absenceCount > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
        }

        // Prerequisites update
        foreach (ImportKind dependent in new[] { ImportKind.Grades, ImportKind.Absences, ImportKind.StudentStatus })
        {
            var card = Cards.FirstOrDefault(c => c.Kind == dependent);
            if (card is not null)
            {
                card.IsEnabled = counts.Students > 0;
                card.DisabledReason = counts.Students == 0 ? _localizer.GetString("Import_Error_STUDENTS_REQUIRED") : null;
            }
        }

        ApplyCommitterAvailability();

        RecommendedCard = Cards.FirstOrDefault(card =>
            card.IsEnabled && card.Status == ImportCardStatus.NotImported
            && card.Kind is (ImportKind.MassarStudents or ImportKind.PprTeachers or ImportKind.FetTimetable
                or ImportKind.Grades or ImportKind.Absences));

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
        RecentImportSnapshot snapshot;
        try
        {
            snapshot = await Task.Run(
                () => _databaseLifecycle is null
                    ? ReadRecentImportsAsync(context, allowUndo, ct)
                    : _databaseLifecycle.RunSharedAsync(
                        token => ReadRecentImportsAsync(context, allowUndo, token), ct),
                ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && !ct.IsCancellationRequested && revision != _recentImportsRevision)
        {
            Log.Warning(ex, "Failed to load superseded Import Center history");
            return;
        }
        ct.ThrowIfCancellationRequested();
        if (revision != _recentImportsRevision)
        {
            return;
        }

        RecentImports.Clear();
        foreach (AuditLogEntry log in snapshot.Logs)
        {
            int? batchId = string.Equals(log.EntityType, "Grade", StringComparison.Ordinal)
                && int.TryParse(log.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)
                    ? id
                    : null;
            RecentImports.Add(new RecentImportItem(
                log, batchId is int open && snapshot.Undoable.Contains(open), _localizer));
        }

        _undoGradeImportCommand.NotifyCanExecuteChanged();
    }

    private async Task<RecentImportSnapshot> ReadRecentImportsAsync(
        ImportContext context, bool allowUndo, CancellationToken ct)
    {
        IReadOnlyList<AuditLogEntry> logs = await _auditReader.ListAsync(
                ["Student", "Grade", "Absence", "ImportRun"], pageSize: 15, cancellationToken: ct)
            .ConfigureAwait(false);

        var gradeBatchIds = new List<int>();
        foreach (AuditLogEntry log in logs)
        {
            if (string.Equals(log.EntityType, "Grade", StringComparison.Ordinal)
                && int.TryParse(log.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int batchId))
            {
                gradeBatchIds.Add(batchId);
            }
        }

        HashSet<int> undoable = [];
        if (allowUndo
            && _gradeUndo is not null
            && gradeBatchIds.Count > 0
            && context.SchoolYear.Length > 0
            && context.CycleCode.Length > 0)
        {
            try
            {
                undoable = [.. await _gradeUndo
                    .ListUndoableAsync(context.SchoolYear, gradeBatchIds, ct)
                    .ConfigureAwait(false)];
            }
            catch (AuthorizationException)
            {
                // Read-only users can still see history; they just get no undo button.
            }
        }

        return new RecentImportSnapshot(logs, undoable);
    }

    private sealed record RecentImportSnapshot(IReadOnlyList<AuditLogEntry> Logs, HashSet<int> Undoable);

    private async Task UndoGradeImportAsync(RecentImportItem? item, CancellationToken ct)
    {
        if (item?.BatchId is not int batchId || _gradeUndo is null)
        {
            return;
        }

        GradeUndoResult result = await _gradeUndo
            .UndoLatestAsync(Context.SchoolYear, batchId, ct)
            .ConfigureAwait(true);
        if (result.Undone)
        {
            // Reload history first (the row must stop offering undo), then report success.
            await RefreshStateAsync(ct).ConfigureAwait(true);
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

    /// <summary>
    /// Consumes the one-shot hand-off left by the import center before a destination
    /// switch (design §7.2): select the matching card, restore the file path and run
    /// the same preview the user saw before switching.
    /// </summary>
    private async Task ResumePendingImportAsync(CancellationToken ct)
    {
        if (_resumeSlot is null)
        {
            return;
        }

        (ImportKind Kind, IReadOnlyList<string> Paths)? pending = _resumeSlot.Take(ResumeMaxAge);
        if (pending is null)
        {
            return;
        }

        ImportTypeCardViewModel? card = Cards.FirstOrDefault(c => c.Kind == pending.Value.Kind);
        if (card is null)
        {
            return;
        }

        SelectedCard = card;
        if (pending.Value.Paths.Count == 0)
        {
            return;
        }

        FilePath = pending.Value.Paths[0];
        if (card.IsEnabled)
        {
            // Grades resumes the whole batch so the new destination re-groups every
            // file; every other kind keeps the single-file flow (design §8.4).
            await LoadFilesAsync(pending.Value.Paths, ct).ConfigureAwait(true);
        }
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
            OnPropertyChanged(nameof(IsSwitchButtonVisible));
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
        OnPropertyChanged(nameof(IsSwitchButtonVisible));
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
            if (targetYear.Length == 0)
            {
                return;
            }

            try
            {
                int count = await _studentRepo.CountTotalAsync(targetYear, targetCycle, ct).ConfigureAwait(true);
                if (count == 0 && isCurrent?.Invoke() != false)
                {
                    SwitchStudentsNote = _localizer.GetString("Import_Switch_NoStudents", SwitchTargetText);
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

    private async Task SwitchDestinationAsync(CancellationToken ct)
    {
        DestinationSwitch? target = _switchTarget;
        if (target is null || !CanSwitch || SelectedCard is null)
        {
            return;
        }

        IReadOnlyList<string> paths = HasBatch
            ? BatchFiles.Select(file => file.Path).ToList()
            : string.IsNullOrWhiteSpace(FilePath)
                ? Array.Empty<string>()
                : [FilePath];
        if (paths.Count == 0)
        {
            return;
        }

        string? targetYear = string.IsNullOrWhiteSpace(target.TargetSchoolYear)
            ? Context.SchoolYear
            : target.TargetSchoolYear.Trim();
        string? targetCycle = string.IsNullOrWhiteSpace(target.TargetCycleCode)
            ? Context.CycleCode
            : target.TargetCycleCode.Trim();

        _resumeSlot?.Put(SelectedCard.Kind, paths);
        if (_destinationSwitcher is null)
        {
            _resumeSlot?.Clear();
            return;
        }

        bool switched = false;
        try
        {
            switched = await _destinationSwitcher.SwitchAsync(targetYear, targetCycle, ct).ConfigureAwait(true);
        }
        finally
        {
            // R4.5: a cancelled or failed switch must not leave files pending.
            if (!switched)
            {
                _resumeSlot?.Clear();
            }
        }
    }

    private void PickFile()
    {
        bool batch = CanBatchGrades || IsAbsencesCard;
        var dlg = new OpenFileDialog
        {
            Filter = SelectedCard?.FileFilter ?? "All files (*.*)|*.*",
            Multiselect = batch
        };

        if (dlg.ShowDialog() != true)
        {
            return;
        }

        if (CanBatchGrades)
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
        if (files is null || files.Length == 0 || SelectedCard?.IsEnabled != true)
        {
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

    public async Task PreviewAsync(CancellationToken ct)
    {
        ImportTypeCardViewModel? selectedCard = SelectedCard;
        string filePath = FilePath;
        if (selectedCard is null || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        // Design §8.6: on the Grades card a single file is a batch of one, so it
        // takes the same probe/group/duplicate/review path as a full folder.
        if (CanBatchGrades)
        {
            await LoadBatchAsync([filePath], ct).ConfigureAwait(true);
            return;
        }

        if (HasAbsenceBatch)
        {
            ClearAbsenceBatch();
        }

        ImportKind previewKind = selectedCard.Kind;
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
                FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(failure.Code));
                if (failure.Details.Count > 0)
                {
                    FailureMessage += "\n" + string.Join("\n", failure.Details);
                }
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

    private bool IsCurrentSinglePreview(
        long revision,
        ImportKind kind,
        string filePath,
        ImportContext context) =>
        revision == _singlePreviewRevision
        && SelectedCard?.Kind == kind
        && string.Equals(FilePath, filePath, StringComparison.Ordinal)
        && Context == context;

    public async Task CommitAsync(CancellationToken ct)
    {
        if (SelectedCard is null || Review is null || _stageToken is null || !CanCommitCore)
        {
            return;
        }

        ImportKind committedKind = SelectedCard.Kind;
        ImportReviewReport committedReview = Review;
        ImportStageToken stageToken = _stageToken;
        string committedFilePath = FilePath;
        ImportContext committedContext = Context;
        long commitRevision = _singlePreviewRevision;
        bool IsCurrentCommit() =>
            IsCurrentSinglePreview(commitRevision, committedKind, committedFilePath, committedContext);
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
                _prompts.Toast(_localizer.GetString("Import_Committed"));

                // The import is already saved: a failed count/mapping refresh must
                // never turn the success into a failure message.
                await RefreshAfterCommitAsync(committedReview, result, IsCurrentCommit, ct).ConfigureAwait(true);
                if (IsCurrentCommit())
                {
                    StatusKey = "Import_Committed";
                    FailureMessage = null;
                }
            }
            else if (failure is not null)
            {
                StatusKey = "Import_Failed";
                FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(failure.Code));
                if (failure.Details.Count > 0)
                {
                    FailureMessage += "\n" + string.Join("\n", failure.Details);
                }

                _prompts.Toast(FailureMessage, isError: true);
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentCommit())
            {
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
            if (!IsCurrentCommit())
            {
                // The pipeline may have released a failed claim after its preview was replaced.
                _pipeline.DiscardStage(stageToken);
            }
            OnPropertyChanged(nameof(CanCommit));
        }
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
        if (Review is null)
        {
            return;
        }

        string? fileName = SaveFilePicker is not null
            ? SaveFilePicker()
            : PromptSaveFilePath();

        if (!string.IsNullOrEmpty(fileName))
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(
                ",",
                CsvField(_localizer.GetString("Import_Report_Header_Row")),
                CsvField(_localizer.GetString("Import_Report_Header_Assessment")),
                CsvField(_localizer.GetString("Import_Report_Header_Code")),
                CsvField(_localizer.GetString("Import_Report_Header_Detail"))));
            foreach (var r in Review.Rejects.Concat(Review.Warnings))
            {
                sb.AppendLine(string.Join(
                    ",",
                    r.RowNumber.ToString(CultureInfo.InvariantCulture),
                    CsvField(AssessmentLabel(r)),
                    CsvField(r.Code),
                    CsvField(r.Detail)));
            }
            File.WriteAllText(fileName, sb.ToString(), Encoding.UTF8);
            _prompts.Toast("تم حفظ التقرير بنجاح.");
        }
    }

    /// <summary>
    /// Excel row numbers are already carried by <see cref="RowReject.RowNumber"/>;
    /// the assessment column names the cell's assessment for grade rejects (R8.5).
    /// </summary>
    private static string AssessmentLabel(RowReject reject)
    {
        string field = (reject.Field ?? string.Empty).Trim();
        if (field.Length == 0)
        {
            return string.Empty;
        }

        return NotesCcAssessments.ResolveCode(field)?.HeaderAr ?? field;
    }

    private static string CsvField(string? value) =>
        $"\"{(value ?? string.Empty).Replace("\"", "\"\"")}\"";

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
        if (Review is null)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"ملف الاستيراد: {Review.FileName}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"إجمالي الصفوف: {Review.TotalRows}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف الصالحة: {Review.ValidRows}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف المرفوضة: {Review.Rejects.Count}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"التنبيهات: {Review.Warnings.Count}");
        sb.AppendLine();
        sb.AppendLine("الأخطاء والصفوف المرفوضة:");
        foreach (var r in Review.Rejects)
        {
            string assessment = AssessmentLabel(r);
            string tag = assessment.Length > 0 ? $" [{assessment}]" : string.Empty;
            sb.AppendLine(CultureInfo.InvariantCulture, $"الصف {r.RowNumber}{tag}: [{r.Code}] {r.Detail}");
        }

        sb.AppendLine();
        sb.AppendLine("التنبيهات:");
        foreach (var warning in Review.Warnings)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[{warning.Code}] {warning.Detail}");
        }

        try
        {
            Clipboard.SetText(sb.ToString());
            _prompts.Toast("تم نسخ ملخص التقرير للحافظة.");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard can be locked by another process; never crash the page.
            _prompts.Toast("تعذر النسخ إلى الحافظة. حاول مرة أخرى.", isError: true);
        }
    }
}
