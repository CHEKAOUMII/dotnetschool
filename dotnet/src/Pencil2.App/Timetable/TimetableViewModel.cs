using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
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
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.UI.Controls;

namespace Pencil2.App.Timetable;

public enum TimetableTab
{
    Teachers = 0,
    Students = 1,
    Rooms = 2
}

public sealed class TeacherLookupItem
{
    public string Key { get; }
    public string SafeDisplayName { get; }
    public string DisplayName { get; }
    public int? TeacherId { get; }
    public string AssignedSections { get; init; } = string.Empty;

    public TeacherLookupItem(string key, string safeDisplayName, string displayName, int? teacherId = null)
    {
        Key = key ?? string.Empty;
        SafeDisplayName = safeDisplayName ?? string.Empty;
        DisplayName = displayName ?? string.Empty;
        TeacherId = teacherId;
    }

    public override string ToString() => SafeDisplayName;
}

public sealed record RoomBookingSummaryItem(
    string ClassGroup,
    string Subject,
    string Teacher,
    int WeeklyHours);

public sealed class TimetableViewModel : PageViewModel, IPageActivation, INavigationTarget, IDirtyAware, IDisposable
{
    private readonly TimetableUiDispatcher _uiDispatcher = new();
    private readonly ITimetableWorkspaceSession? _session;
    private readonly ISchoolYearProvider? _schoolYearProvider;
    private readonly ICycleProvider? _cycleProvider;
    private readonly ITimetableSaveService? _saveService;
    private readonly ITimetableQuery? _query;
    private readonly IActorProvider? _actorProvider;
    private readonly ITimetableOutputService? _output;
    private readonly IDocumentOutputService? _documents;
    private readonly INavigationService? _navigation;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IMessageService? _messages;
    private readonly ITimetableReadSliceSource? _remoteSource;
    private readonly PilotTimetableDataStore? _pilotTimetableStore;
    private readonly PilotSessionState? _pilotSession;
    private ITimetableWorkspace? _subscribedWorkspace;

    // Opt-in read-only remote mode state (Phase 3 Pilot slice)
    private sealed record RemoteScopeSnapshot(
        string? ResolvedKey,
        TimetableDocument Document,
        IReadOnlyList<TimetableActivity> Activities)
    {
        public static readonly RemoteScopeSnapshot Empty = new(null, new TimetableDocument(), []);
    }

    private string _remoteSchoolYear = string.Empty;
    private string _remoteCycleCode = string.Empty;
    private readonly List<TimetableSectionOptionDto> _remoteSections = [];
    private readonly List<TimetableTeacherOptionDto> _remoteTeachers = [];
    private readonly List<TimetableRoomOptionDto> _remoteRooms = [];
    private readonly List<string> _remoteSubjects = [];
    private RemoteScopeSnapshot _remoteTeacherSnapshot = RemoteScopeSnapshot.Empty;
    private RemoteScopeSnapshot _remoteSectionSnapshot = RemoteScopeSnapshot.Empty;
    private RemoteScopeSnapshot _remoteRoomSnapshot = RemoteScopeSnapshot.Empty;
    private bool _remoteRoomCatalogLoaded;
    private bool _suppressRemoteReload;
    private long _remoteContextVersion;
    private long _remoteSelectionRequestId;
    private CancellationTokenSource? _remoteActivationCts;
    private CancellationTokenSource? _remoteSelectionCts;
    private Task? _pendingRemoteLoadTask;

    private TimetableTab _activeTab = TimetableTab.Teachers;
    private object? _navigationParameter;
    private sealed record TimetableSelection(TimetableTab Tab, string? TeacherKey, string ClassKey, string RoomKey);
    private TimetableTeacherTabViewModel? _teacherTab;
    private bool _isEditMode;

    // Backwards-compatible fields for legacy ITimetableQuery
    private readonly IAsyncRelayCommand? _loadCommand;
    private TimetableViewKind _viewKind = TimetableViewKind.Class;
    private string _selectedKey = string.Empty;
    private string _statusKey = "Timetable_EmptyState";

    // Teacher tab fields
    private string _teacherSubjectFilter = string.Empty;
    private string _teacherSearchText = string.Empty;
    private TeacherLookupItem? _selectedTeacher;
    private TimetableGridModel _teacherGridModel = TimetableGridModel.Empty;
    private string _teacherAssignedClassesText = string.Empty;
    private int _teacherWeeklyHours;
    private int _teacherTotalLessons;

    // Student tab fields
    private string _studentLevelFilter = string.Empty;
    private string _selectedClass = string.Empty;
    private TimetableGridModel _classGridModel = TimetableGridModel.Empty;
    private IReadOnlyList<IReadOnlyList<SubjectTeacherAssignment>> _classTeacherRosterRows = [];

    // Room tab fields
    private string _selectedRoom = string.Empty;
    private TimetableGridModel _roomGridModel = TimetableGridModel.Empty;
    private IReadOnlyList<RoomBookingSummaryItem> _roomBookingsSummary = [];

    // Issues & Validation presentation projection (Phase A)
    private TimetableIssueReport _issueReport = TimetableIssueReport.Empty;

    // Stats
    private int _totalTeacherCount;
    private int _totalSubjectCount;
    private int _totalClassCount;

    private int _classOccupiedPeriods;
    private int _classTotalLessons;
    private int _classTeacherCount;
    private int _classSubjectCount;

    private int _roomOccupiedPeriods;
    private int _roomTotalBookings;
    private double _roomUtilizationPercentage;
    private string _roomUtilizationText = "0 / 48 (0%)";
    private bool _roomHasConflicts;

    private bool _isEmpty = true;
    private string _statusMessage = string.Empty;

    public TimetableViewModel(
        ITimetableWorkspaceSession session,
        ISchoolYearProvider schoolYearProvider,
        ICycleProvider cycleProvider,
        ICommandErrorSink errors,
        ITimetableSaveService? saveService = null,
        IActorProvider? actorProvider = null,
        ITimetableOutputService? output = null,
        INavigationService? navigation = null,
        IDocumentOutputService? documentOutput = null,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null,
        ITimetableReadSliceSource? remoteSource = null,
        ITimetableDataStore? timetableDataStore = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _schoolYearProvider = schoolYearProvider ?? throw new ArgumentNullException(nameof(schoolYearProvider));
        _cycleProvider = cycleProvider ?? throw new ArgumentNullException(nameof(cycleProvider));
        _saveService = saveService;
        _actorProvider = actorProvider;
        _output = output;
        _documents = documentOutput;
        _navigation = navigation;
        _identityStore = identityStore;
        _messages = messages;
        _remoteSource = remoteSource;
        _pilotTimetableStore = timetableDataStore as PilotTimetableDataStore;
        _pilotSession = pilotSession;
        if (_schoolYearProvider is not null)
        {
            _schoolYearProvider.ActiveYearChanged += OnRemoteSchoolYearChanged;
        }

        SwitchTabCommand = GuardedSyncCommand<TimetableTab>(tab => ActiveTab = tab);
        ExecuteTeacherSearchCommand = GuardedSyncCommand(ExecuteTeacherSearch);

        ToggleEditModeCommand = GuardedSyncCommand(ToggleEditMode, () => CanMutate);
        UndoCommand = GuardedSyncCommand(() => Undo(), () => CanMutate && Workspace?.CanUndo == true);
        RedoCommand = GuardedSyncCommand(() => Redo(), () => CanMutate && Workspace?.CanRedo == true);
        SaveCommand = GuardedCommand(ct => SaveAsync(ct), () => CanMutate && Workspace?.IsDirty == true);
        CancelChangesCommand = GuardedSyncCommand(CancelChanges, () => CanMutate && Workspace?.IsDirty == true);
        ConfirmClearSelectedLessonsCommand = GuardedCommand(
            ConfirmAndClearSelectedLessonsAsync,
            () => !IsBusy && TeacherTab?.CanClearSelectedLessons == true);
        PrintCommand = GuardedCommand(PrintActiveTabAsync, () => !IsBusy && _output is not null && CanCaptureActiveTab);
        PdfPreviewCommand = GuardedCommand(PreviewPdfAsync, () => !IsBusy && _documents is not null && CanCaptureActiveTab);
        ExportXmlCommand = GuardedCommand(ExportXmlAsync, () => CanOutput);
        ExportCsvCommand = GuardedCommand(ct => ExportChangesAsync(TimetableChangeReportFormat.Csv, ct), () => CanOutput);
        ExportJsonCommand = GuardedCommand(ct => ExportChangesAsync(TimetableChangeReportFormat.Json, ct), () => CanOutput);
        ImportCommand = GuardedCommand(OpenImportAsync, () => !IsReadOnlyRemoteMode && !IsBusy && CanOpenImportCenter);
        PilotImportAccess.Observe(_pilotSession, RefreshImportVisibility, PageToken);
        EscapeCommand = GuardedSyncCommand(HandleEscape);
    }

    internal TimetableViewModel(ITimetableQuery query, ICommandErrorSink errors)
        : base(errors)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        LoadCommand = _loadCommand;

        SwitchTabCommand = GuardedSyncCommand<TimetableTab>(tab => ActiveTab = tab);
        ExecuteTeacherSearchCommand = GuardedSyncCommand(ExecuteTeacherSearch);
        ToggleEditModeCommand = GuardedSyncCommand(ToggleEditMode, () => false);
        UndoCommand = GuardedSyncCommand(() => Undo(), () => false);
        RedoCommand = GuardedSyncCommand(() => Redo(), () => false);
        SaveCommand = GuardedCommand(_ => Task.CompletedTask, () => false);
        CancelChangesCommand = GuardedSyncCommand(CancelChanges, () => false);
        ConfirmClearSelectedLessonsCommand = GuardedCommand(_ => Task.CompletedTask, () => false);
        PrintCommand = GuardedCommand(PrintActiveTabAsync, () => false);
        PdfPreviewCommand = GuardedCommand(PreviewPdfAsync, () => false);
        ExportXmlCommand = GuardedCommand(ExportXmlAsync, () => false);
        ExportCsvCommand = GuardedCommand(ct => ExportChangesAsync(TimetableChangeReportFormat.Csv, ct), () => false);
        ExportJsonCommand = GuardedCommand(ct => ExportChangesAsync(TimetableChangeReportFormat.Json, ct), () => false);
        ImportCommand = GuardedCommand(OpenImportAsync, () => false);
        EscapeCommand = GuardedSyncCommand(HandleEscape);
    }

    public bool IsReadOnlyRemoteMode => _remoteSource?.IsRemote == true && _pilotTimetableStore?.SupportsWorkspace != true;
    public bool CanViewRooms => !IsReadOnlyRemoteMode || _remoteSource?.CanReadRoomScope == true;
    public ITimetableWorkspace? Workspace => IsReadOnlyRemoteMode ? null : _session?.CurrentWorkspace;
    public string SchoolYear => Workspace?.SchoolYear ?? _remoteSchoolYear;
    public bool CanWriteTimetable => !IsReadOnlyRemoteMode
        && _actorProvider is not null
        && AccessPolicy.IsAllowed(_actorProvider.Current, Capability.TimetableWrite);
    private bool CanOpenImportCenter => _navigation is not null && _actorProvider is not null
        && (_pilotSession is { IsPilotMode: true }
            ? PilotImportAccess.AllowsImport(_pilotSession.Bootstrap)
            : AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ImportWrite));
    public bool ShowImport => !IsReadOnlyRemoteMode && CanOpenImportCenter;
    public bool CanMutate => CanWriteTimetable && !IsBusy && Workspace?.IsSaving != true;
    public bool CanEditSchoolRules => CanMutate && _actorProvider is not null
        && AccessPolicy.IsAllowed(_actorProvider.Current, Capability.RuleEdit);
    public IReadOnlyList<int> DailyPeriodLimits { get; } = [1, 2, 3, 4, 5, 6, 7, 8];
    public int DailyPeriodLimit
    {
        get => Workspace?.Policy.MaxDailyPeriodsPerClass ?? 7;
        set
        {
            if (CanEditSchoolRules && Workspace is { } workspace && value is >= 1 and <= 8)
            {
                workspace.UpdateSchoolPolicy(workspace.Policy with { MaxDailyPeriodsPerClass = value });
            }
        }
    }
    public bool BlockInternalGaps
    {
        get => Workspace?.Policy.InternalGapSeverity == ViolationSeverity.Blocking;
        set
        {
            if (CanEditSchoolRules && Workspace is { } workspace)
            {
                workspace.UpdateSchoolPolicy(workspace.Policy with { InternalGapSeverity = value ? ViolationSeverity.Blocking : ViolationSeverity.Warning });
            }
        }
    }
    public IReadOnlyList<TimetableWorkspaceChangeReport> ChangeReports => Workspace?.GetChangeReport() ?? [];
    public IReadOnlyList<string> ClassAssignments => HasSelectedClass
        ? (Workspace is { } workspace
            ? workspace.GetClassLessons(SelectedClass).Select(a =>
                $"{a.Subject.SubjectName} — {a.StudentsLabel} — {(a.Teacher ?? workspace.DraftDocument.ResolveTeacher(a.TeacherKey)).GetSafeDisplayName()} — {a.Room.OriginalLabel}").Distinct().ToArray()
            : IsReadOnlyRemoteMode && string.Equals(_remoteSectionSnapshot.ResolvedKey, SelectedClass.Trim(), StringComparison.OrdinalIgnoreCase)
                ? _remoteSectionSnapshot.Activities.Select(a =>
                    $"{a.Subject.SubjectName} — {a.StudentsLabel} — {(a.Teacher ?? _remoteSectionSnapshot.Document.ResolveTeacher(a.TeacherKey)).GetSafeDisplayName()} — {a.Room.OriginalLabel}").Distinct().ToArray()
                : [])
        : [];
    public IReadOnlyList<string> ValidationMessages => Workspace is { } workspace
        ? workspace.ValidationResult.Violations.Select(v => v.Message)
            .Concat(workspace.ValidationResult.Diagnostics.Select(d => d.Message)).Distinct().ToArray()
        : [];
    public bool StrictRooms
    {
        get => Workspace?.Policy.StrictRooms == true;
        set
        {
            if (CanMutate && Workspace is { } workspace && workspace.Policy.StrictRooms != value)
            {
                workspace.UpdatePolicy(workspace.Policy with { StrictRooms = value });
                OnPropertyChanged(nameof(StrictRooms));
            }
        }
    }

    public new bool IsDirty => !IsReadOnlyRemoteMode && (_session?.IsDirty ?? base.IsDirty);

    public override string DirtyMessageKey => "Timetable_UnsavedChanges";

    public TimetableTeacherTabViewModel? TeacherTab
    {
        get
        {
            if (_teacherTab is null && Workspace is not null)
            {
                _teacherTab = new TimetableTeacherTabViewModel(Workspace, CanWriteTimetable, ErrorSink, _messages);
            }
            return _teacherTab;
        }
        private set
        {
            if (!ReferenceEquals(_teacherTab, value))
            {
                _teacherTab?.Dispose();
                SetProperty(ref _teacherTab, value);
            }
        }
    }

    public bool IsEditMode
    {
        get => TeacherTab?.IsEditMode ?? _isEditMode;
        set
        {
            if (value && !CanWriteTimetable)
            {
                return;
            }
            if (_isEditMode != value)
            {
                if (TeacherTab is not null)
                {
                    TeacherTab.IsEditMode = value;
                }
                SetProperty(ref _isEditMode, value);
                ToggleEditModeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public IRelayCommand ToggleEditModeCommand { get; }
    public IRelayCommand UndoCommand { get; }
    public IRelayCommand RedoCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }
    public IRelayCommand CancelChangesCommand { get; }
    public IAsyncRelayCommand ConfirmClearSelectedLessonsCommand { get; }
    public IRelayCommand PrintCommand { get; }
    public IRelayCommand PdfPreviewCommand { get; }
    public IRelayCommand EscapeCommand { get; }
    public IAsyncRelayCommand ExportXmlCommand { get; }
    public IAsyncRelayCommand ExportCsvCommand { get; }
    public IAsyncRelayCommand ExportJsonCommand { get; }
    public IAsyncRelayCommand ImportCommand { get; }

    private bool CanOutput => _output is not null && Workspace is not null && !IsBusy;

    private bool CanCaptureActiveTab => !string.IsNullOrWhiteSpace(ActiveResource)
        && (Workspace is not null || TryGetActiveRemoteSelectionTarget(out _, out string key, out string? loadedKey)
            && string.Equals(key, loadedKey, StringComparison.OrdinalIgnoreCase));
    public string ActiveResource => ActiveTab switch
    {
        TimetableTab.Teachers => SelectedTeacher?.Key ?? string.Empty,
        TimetableTab.Students => SelectedClass,
        TimetableTab.Rooms => SelectedRoom,
        _ => string.Empty,
    };

    // Phase A Issue & Clash presentation properties
    public TimetableIssueReport IssueReport
    {
        get => _issueReport;
        private set => SetProperty(ref _issueReport, value);
    }

    public int TotalClashCount => IssueReport.SchoolClashCount;
    public int ConflictCount => TotalClashCount;
    public bool HasConflicts => TotalClashCount > 0;
    public bool HasClashes => TotalClashCount > 0;
    public int TotalRuleFailureCount => IssueReport.SchoolRuleFailureCount;
    public int TotalNoticeCount => IssueReport.SchoolNoticeCount;
    public IReadOnlyList<TimetableIssueItem> SelectedResourceIssues => IssueReport.SelectedResourceIssues;
    public int SelectedResourceClashCount => IssueReport.SelectedResourceClashCount;
    public int SelectedResourceRuleFailureCount => IssueReport.SelectedResourceRuleFailureCount;
    public int SelectedResourceNoticeCount => IssueReport.SelectedResourceNoticeCount;
    public bool HasSelectedResourceIssues => IssueReport.HasSelectedResourceIssues;

    private void ToggleEditMode()
    {
        IsEditMode = !IsEditMode;
    }

    public bool Undo()
    {
        if (!CanMutate)
        {
            return false;
        }
        bool undone = Workspace?.Undo() ?? false;
        if (undone)
        {
            OnPropertyChanged(nameof(IsDirty));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            SaveCommand.NotifyCanExecuteChanged();
            CancelChangesCommand.NotifyCanExecuteChanged();
        }
        return undone;
    }

    public bool Redo()
    {
        if (!CanMutate)
        {
            return false;
        }
        bool redone = Workspace?.Redo() ?? false;
        if (redone)
        {
            OnPropertyChanged(nameof(IsDirty));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            SaveCommand.NotifyCanExecuteChanged();
            CancelChangesCommand.NotifyCanExecuteChanged();
        }
        return redone;
    }

    public void CancelChanges()
    {
        if (!CanMutate)
        {
            return;
        }
        Workspace?.CancelChanges();
        OnPropertyChanged(nameof(IsDirty));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        CancelChangesCommand.NotifyCanExecuteChanged();
        StatusMessage = "تم إلغاء التغييرات واستعادة الجدول المحفوظ.";
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (Workspace is null || _saveService is null || !CanWriteTimetable)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        var result = await Workspace.SaveAsync(_saveService, ct: ct).ConfigureAwait(true);
        if (result.Success)
        {
            StatusMessage = "تم حفظ جدول الحصص بنجاح.";
            OnPropertyChanged(nameof(IsDirty));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            SaveCommand.NotifyCanExecuteChanged();
            CancelChangesCommand.NotifyCanExecuteChanged();
        }
        else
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

            StatusMessage = $"فشل الحفظ: {errorText}";
            _messages?.Toast(errorText, MessageSeverity.Error);
        }
    }

    private async Task ConfirmAndClearSelectedLessonsAsync(CancellationToken ct)
    {
        if (TeacherTab is not { } tab || !tab.ClearSelectedLessonsCommand.CanExecute(null))
        {
            return;
        }

        if (_messages is not null)
        {
            ConfirmResult confirm = await _messages.ConfirmAsync(
                new ConfirmRequest(
                    Title: "مسح الحصص",
                    Message: "مسح الحصص المحددة بالكامل؟",
                    Type: ConfirmType.Danger,
                    ConfirmText: "مسح الحصص",
                    CancelText: "إلغاء"),
                ct).ConfigureAwait(true);
            if (!confirm.Confirmed)
            {
                return;
            }
        }
        else if (!ConfirmClearWithDialog())
        {
            return;
        }

        tab.ClearSelectedLessonsCommand.Execute(null);
    }

    private static bool ConfirmClearWithDialog()
    {
        Window? owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            ?? (System.Windows.Application.Current?.MainWindow is { IsVisible: true } main ? main : null);
        DialogWindow dialog = new()
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        dialog.Configure(
            title: "مسح الحصص",
            message: "مسح الحصص المحددة بالكامل؟",
            detail: null,
            severity: DialogSeverity.Danger,
            wide: false,
            buttons:
            [
                new DialogButton("مسح الحصص", Danger: true, IsDefault: true),
                new DialogButton("إلغاء", IsCancel: true),
            ]);
        dialog.ShowDialog();
        return dialog.SelectedButtonIndex == 0;
    }

    private async Task PrintActiveTabAsync(CancellationToken ct)
    {
        if (_output is null || !CanCaptureActiveTab)
        {
            return;
        }

        TimetablePdfSnapshot snapshot = CaptureActiveTabSnapshot();
        using IDisposable busy = BeginBusy();
        await _output.PrintPreparedAsync(
            () => snapshot,
            _identityStore,
            ct).ConfigureAwait(true);
    }

    private TimetablePdfSnapshot CaptureActiveTabSnapshot()
    {
        TimetableOutputKind kind = ActiveTab switch
        {
            TimetableTab.Students => TimetableOutputKind.Class,
            TimetableTab.Rooms => TimetableOutputKind.Room,
            _ => TimetableOutputKind.Teacher,
        };
        ITimetableWorkspace? workspace = Workspace;
        TimetableDocument document = workspace?.DraftDocument ?? (ActiveTab switch
        {
            TimetableTab.Students => _remoteSectionSnapshot.Document,
            TimetableTab.Rooms => _remoteRoomSnapshot.Document,
            _ => _remoteTeacherSnapshot.Document,
        });
        string context = $"بحث الأساتذة: {TeacherSearchText} — المادة: {TeacherSubjectFilter} — المستوى: {StudentLevelFilter}";
        return TimetablePdfSnapshot.Capture(new TimetablePrintRequest(
            workspace?.SchoolYear ?? _remoteSchoolYear,
            workspace?.CycleCode ?? _remoteCycleCode,
            workspace?.IsDirty == true,
            kind,
            ActiveResource,
            document,
            [])
        {
            Validation = workspace?.ValidationResult,
            ShowSeal = false,
        }, TimeProvider.System.GetLocalNow(), context);
    }

    private async Task ExportXmlAsync(CancellationToken ct)
    {
        if (Workspace is { } workspace && _output is not null)
        {
            using IDisposable busy = BeginBusy();
            await _output.ExportTeachersXmlAsync(workspace, ct).ConfigureAwait(true);
        }
    }

    private async Task PreviewPdfAsync(CancellationToken ct)
    {
        if (_documents is null || !CanCaptureActiveTab)
        {
            return;
        }

        TimetablePdfSnapshot snapshot = CaptureActiveTabSnapshot();
        using IDisposable busy = BeginBusy();
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        PreviewAdmission result = _output is not null
            ? await _output.PreviewPdfAsync(
                () => snapshot,
                _documents,
                _identityStore,
                admission.Token).ConfigureAwait(true)
            : await TimetableOutputService.OpenPreparedPdfAsync(
                () => snapshot,
                _documents,
                _identityStore,
                admission.Token).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(result, _messages, message => StatusMessage = message);
    }

    private async Task ExportChangesAsync(TimetableChangeReportFormat format, CancellationToken ct)
    {
        if (Workspace is { } workspace && _output is not null)
        {
            using IDisposable busy = BeginBusy();
            await _output.ExportChangesAsync(workspace, format, ct).ConfigureAwait(true);
        }
    }

    private async Task OpenImportAsync(CancellationToken ct)
    {
        if (_navigation is not null)
        {
            _navigationParameter = new TimetableSelection(ActiveTab, SelectedTeacher?.Key, SelectedClass, SelectedRoom);
            await _navigation.NavigateAsync("settings-imports", ImportKind.FetTimetable, ct).ConfigureAwait(true);
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy) || e.PropertyName is nameof(SelectedTeacher) or nameof(SelectedClass) or nameof(SelectedRoom) or nameof(ActiveTab))
        {
            SaveCommand?.NotifyCanExecuteChanged();
            CancelChangesCommand?.NotifyCanExecuteChanged();
            ConfirmClearSelectedLessonsCommand?.NotifyCanExecuteChanged();
            ToggleEditModeCommand?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanMutate));
            UndoCommand?.NotifyCanExecuteChanged();
            RedoCommand?.NotifyCanExecuteChanged();
            PrintCommand?.NotifyCanExecuteChanged();
            PdfPreviewCommand?.NotifyCanExecuteChanged();
            ExportXmlCommand?.NotifyCanExecuteChanged();
            ExportCsvCommand?.NotifyCanExecuteChanged();
            ExportJsonCommand?.NotifyCanExecuteChanged();
            ImportCommand?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ShowImport));
        }
    }

    private void RefreshImportVisibility()
    {
        OnPropertyChanged(nameof(ShowImport));
        ImportCommand?.NotifyCanExecuteChanged();
    }

    public void HandleEscape()
    {
        if (TeacherTab?.IsMoving == true)
        {
            TeacherTab.CancelMove();
        }
        else if (TeacherTab?.HasSelectedCells == true)
        {
            TeacherTab.ClearSelection();
        }
    }

    public bool HandleShortcutKey(System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers, bool isSourceTextBox)
    {
        if (isSourceTextBox)
        {
            if (key is System.Windows.Input.Key.Z or System.Windows.Input.Key.Y)
            {
                return false;
            }
        }

        if (modifiers == System.Windows.Input.ModifierKeys.Control)
        {
            if (key == System.Windows.Input.Key.E && ToggleEditModeCommand.CanExecute(null))
            {
                ToggleEditModeCommand.Execute(null);
                return true;
            }
            if (key == System.Windows.Input.Key.Z && UndoCommand.CanExecute(null))
            {
                UndoCommand.Execute(null);
                return true;
            }
            if (key == System.Windows.Input.Key.Y && RedoCommand.CanExecute(null))
            {
                RedoCommand.Execute(null);
                return true;
            }
            if (key == System.Windows.Input.Key.P && PrintCommand.CanExecute(null))
            {
                PrintCommand.Execute(null);
                return true;
            }
        }
        else if (key == System.Windows.Input.Key.Escape)
        {
            if (EscapeCommand.CanExecute(null))
            {
                EscapeCommand.Execute(null);
                return true;
            }
        }

        return false;
    }

    // Backwards-compatible legacy ITimetableQuery members
    public ObservableCollection<MergedBlock> Blocks { get; } = new();

    public TimetableViewKind ViewKind
    {
        get => _viewKind;
        set => SetProperty(ref _viewKind, value);
    }

    public string SelectedKey
    {
        get => _selectedKey;
        set => SetProperty(ref _selectedKey, value);
    }

    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    public ICommand? LoadCommand { get; }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (_query is null)
        {
            return;
        }
        using IDisposable busy = BeginBusy();
        var lessons = await _query
            .GetLessonsAsync(ViewKind, SelectedKey, ct)
            .ConfigureAwait(true);
        Blocks.Clear();
        foreach (var block in TimetableSlots.MergeConsecutive(lessons))
        {
            Blocks.Add(block);
        }

        OnPropertyChanged(nameof(IsEmpty));
        StatusKey = Blocks.Count == 0 ? "Timetable_EmptyState" : "Timetable_Loaded";
    }

    public static string SlotLabel(string key, DayPeriod period) => TimetableSlots.SlotLabel(key, period);

    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public TimetableTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (value == TimetableTab.Rooms && !CanViewRooms)
            {
                return;
            }

            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(ActiveTabIndex));
                OnPropertyChanged(nameof(IsTeacherTabActive));
                OnPropertyChanged(nameof(IsStudentTabActive));
                OnPropertyChanged(nameof(IsRoomTabActive));
                RefreshActiveTabGrid();
                RefreshIssues();
            }
        }
    }

    public int ActiveTabIndex
    {
        get => (int)ActiveTab;
        set
        {
            if (value >= 0 && value <= 2 && (int)ActiveTab != value)
            {
                ActiveTab = (TimetableTab)value;
            }
        }
    }

    public bool IsTeacherTabActive => ActiveTab == TimetableTab.Teachers;
    public bool IsStudentTabActive => ActiveTab == TimetableTab.Students;
    public bool IsRoomTabActive => ActiveTab == TimetableTab.Rooms;

    public ICommand SwitchTabCommand { get; }
    public ICommand ExecuteTeacherSearchCommand { get; }

    #region Teacher Tab

    public ObservableCollection<string> TeacherSubjectOptions { get; } = new();
    public ObservableCollection<TeacherLookupItem> TeacherOptions { get; } = new();

    public string TeacherSubjectFilter
    {
        get => _teacherSubjectFilter;
        set
        {
            if (SetProperty(ref _teacherSubjectFilter, value))
            {
                FilterTeacherOptions();
            }
        }
    }

    public string TeacherSearchText
    {
        get => _teacherSearchText;
        set
        {
            if (SetProperty(ref _teacherSearchText, value))
            {
                ExecuteTeacherSearch();
            }
        }
    }

    public TeacherLookupItem? SelectedTeacher
    {
        get => _selectedTeacher;
        set
        {
            if (SetProperty(ref _selectedTeacher, value))
            {
                if (TeacherTab is { } teacherTab && Workspace is { } workspace)
                {
                    teacherTab.SelectedTeacher = value is null ? null : workspace.DraftDocument.ResolveTeacher(value.Key);
                }
                RefreshTeacherGrid();
                RefreshIssues();
            }
        }
    }

    public TimetableGridModel TeacherGridModel
    {
        get => _teacherGridModel;
        private set => SetProperty(ref _teacherGridModel, value);
    }

    public string TeacherAssignedClassesText
    {
        get => _teacherAssignedClassesText;
        private set => SetProperty(ref _teacherAssignedClassesText, value);
    }

    public int TeacherWeeklyHours
    {
        get => _teacherWeeklyHours;
        private set => SetProperty(ref _teacherWeeklyHours, value);
    }

    public int TeacherTotalLessons
    {
        get => _teacherTotalLessons;
        private set => SetProperty(ref _teacherTotalLessons, value);
    }

    public int TotalTeacherCount
    {
        get => _totalTeacherCount;
        private set => SetProperty(ref _totalTeacherCount, value);
    }

    public int TotalSubjectCount
    {
        get => _totalSubjectCount;
        private set => SetProperty(ref _totalSubjectCount, value);
    }

    public int TotalClassCount
    {
        get => _totalClassCount;
        private set => SetProperty(ref _totalClassCount, value);
    }

    #endregion

    #region Student Tab

    public ObservableCollection<string> StudentLevelOptions { get; } = new();
    public ObservableCollection<string> ClassOptions { get; } = new();

    public string StudentLevelFilter
    {
        get => _studentLevelFilter;
        set
        {
            if (SetProperty(ref _studentLevelFilter, value))
            {
                SelectedClass = string.Empty;
                FilterClassOptions();
            }
        }
    }

    public string SelectedClass
    {
        get => _selectedClass;
        set
        {
            if (SetProperty(ref _selectedClass, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSelectedClass));
                RefreshClassGrid();
                RefreshIssues();
            }
        }
    }

    public bool HasSelectedClass => !string.IsNullOrWhiteSpace(SelectedClass);

    public TimetableGridModel ClassGridModel
    {
        get => _classGridModel;
        private set => SetProperty(ref _classGridModel, value);
    }

    public IReadOnlyList<IReadOnlyList<SubjectTeacherAssignment>> ClassTeacherRosterRows
    {
        get => _classTeacherRosterRows;
        private set => SetProperty(ref _classTeacherRosterRows, value);
    }

    public int ClassOccupiedPeriods
    {
        get => _classOccupiedPeriods;
        private set => SetProperty(ref _classOccupiedPeriods, value);
    }

    public int ClassTotalLessons
    {
        get => _classTotalLessons;
        private set => SetProperty(ref _classTotalLessons, value);
    }

    public int ClassTeacherCount
    {
        get => _classTeacherCount;
        private set => SetProperty(ref _classTeacherCount, value);
    }

    public int ClassSubjectCount
    {
        get => _classSubjectCount;
        private set => SetProperty(ref _classSubjectCount, value);
    }

    #endregion

    #region Room Tab

    public ObservableCollection<string> RoomOptions { get; } = new();

    public string SelectedRoom
    {
        get => _selectedRoom;
        set
        {
            if (SetProperty(ref _selectedRoom, value ?? string.Empty))
            {
                RefreshRoomGrid();
                RefreshIssues();
            }
        }
    }

    public TimetableGridModel RoomGridModel
    {
        get => _roomGridModel;
        private set => SetProperty(ref _roomGridModel, value);
    }

    public IReadOnlyList<RoomBookingSummaryItem> RoomBookingsSummary
    {
        get => _roomBookingsSummary;
        private set => SetProperty(ref _roomBookingsSummary, value);
    }

    public int RoomOccupiedPeriods
    {
        get => _roomOccupiedPeriods;
        private set => SetProperty(ref _roomOccupiedPeriods, value);
    }

    public int RoomTotalBookings
    {
        get => _roomTotalBookings;
        private set => SetProperty(ref _roomTotalBookings, value);
    }

    public double RoomUtilizationPercentage
    {
        get => _roomUtilizationPercentage;
        private set => SetProperty(ref _roomUtilizationPercentage, value);
    }

    public string RoomUtilizationText
    {
        get => _roomUtilizationText;
        private set => SetProperty(ref _roomUtilizationText, value);
    }

    public bool RoomHasConflicts
    {
        get => _roomHasConflicts;
        private set => SetProperty(ref _roomHasConflicts, value);
    }

    #endregion

    #region INavigationTarget

    public object? NavigationParameter => _navigationParameter;

    public void SetNavigationParameter(object? parameter)
    {
        _navigationParameter = parameter;
        if (parameter is null or TimetableSelection)
        {
            return;
        }

        if (parameter is TimetableTab tab)
        {
            if (tab == TimetableTab.Rooms && !CanViewRooms)
            {
                return;
            }
            if (tab == TimetableTab.Students)
            {
                SelectedClass = string.Empty;
            }
            ActiveTab = tab;
            return;
        }

        string s = parameter.ToString()?.Trim() ?? string.Empty;
        if (string.Equals(s, "teachers", StringComparison.OrdinalIgnoreCase))
        {
            ActiveTab = TimetableTab.Teachers;
        }
        else if (string.Equals(s, "students", StringComparison.OrdinalIgnoreCase)
              || string.Equals(s, "classes", StringComparison.OrdinalIgnoreCase))
        {
            SelectedClass = string.Empty;
            ActiveTab = TimetableTab.Students;
        }
        else if (string.Equals(s, "rooms", StringComparison.OrdinalIgnoreCase))
        {
            if (CanViewRooms)
            {
                ActiveTab = TimetableTab.Rooms;
            }
        }
        else if (Workspace is not null && Workspace.DraftDocument.Classes.Any(c => string.Equals(c, s, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveTab = TimetableTab.Students;
            SelectedClass = s;
        }
        else if (Workspace is not null && Workspace.DraftDocument.Activities.Any(a => string.Equals(a.TeacherKey, s, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveTab = TimetableTab.Teachers;
            var match = TeacherOptions.FirstOrDefault(t => string.Equals(t.Key, s, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                SelectedTeacher = match;
            }
        }
        else if (IsReadOnlyRemoteMode && _remoteSections.Any(sec => string.Equals(sec.Code, s, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveTab = TimetableTab.Students;
            SelectedClass = _remoteSections.First(sec => string.Equals(sec.Code, s, StringComparison.OrdinalIgnoreCase)).Code;
        }
        else if (IsReadOnlyRemoteMode && _remoteTeachers.Any(t => string.Equals(t.Key, s, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveTab = TimetableTab.Teachers;
            var match = TeacherOptions.FirstOrDefault(t => string.Equals(t.Key, s, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                SelectedTeacher = match;
            }
        }
        else if (IsReadOnlyRemoteMode && CanViewRooms && TryFindRemoteRoomOption(_remoteRooms, s, out TimetableRoomOptionDto? matchedRoom))
        {
            ActiveTab = TimetableTab.Rooms;
            SelectedRoom = matchedRoom.Label;
        }
    }

    #endregion

    #region Activation and Draft Management

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();

        if (IsReadOnlyRemoteMode)
        {
            await ActivateRemoteAsync(ct).ConfigureAwait(true);
            return;
        }

        if (_session is not null)
        {
            string? schoolYear = _schoolYearProvider is not null
                ? await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(true)
                : null;
            string? cycleCode = _cycleProvider is not null
                ? await _cycleProvider.GetActiveAsync(ct).ConfigureAwait(true)
                : null;

            if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode))
            {
                StatusMessage = "اختر السنة الدراسية والسلك قبل فتح جدول الحصص.";
                return;
            }

            var workspace = await _session.GetOrLoadWorkspaceAsync(schoolYear, cycleCode, ct).ConfigureAwait(true);
            if (!ReferenceEquals(_subscribedWorkspace, workspace))
            {
                if (_subscribedWorkspace is not null)
                {
                    _subscribedWorkspace.DraftChanged -= OnWorkspaceDraftChanged;
                }

                _subscribedWorkspace = workspace;
                workspace.DraftChanged += OnWorkspaceDraftChanged;
            }

            TeacherTab = new TimetableTeacherTabViewModel(workspace, CanWriteTimetable, ErrorSink, _messages)
            {
                IsEditMode = _isEditMode
            };
        }

        PopulateAllCatalogs();
        if (_navigationParameter is TimetableSelection selection)
        {
            ActiveTab = selection.Tab;
            SelectedTeacher = TeacherOptions.FirstOrDefault(teacher => teacher.Key == selection.TeacherKey) ?? SelectedTeacher;
            if (ClassOptions.Contains(selection.ClassKey))
            {
                SelectedClass = selection.ClassKey;
            }
            if (RoomOptions.Contains(selection.RoomKey))
            {
                SelectedRoom = selection.RoomKey;
            }
        }
        if (TeacherTab is { } teacherTab && SelectedTeacher is { } selectedTeacher && Workspace is { } currentWorkspace)
        {
            teacherTab.SelectedTeacher = currentWorkspace.DraftDocument.ResolveTeacher(selectedTeacher.Key);
        }
        RefreshActiveTabGrid();
        RefreshIssues();
        OnPropertyChanged(nameof(SchoolYear));
    }

    private void OnWorkspaceDraftChanged(object? sender, TimetableDraftChangedEventArgs e)
    {
        _uiDispatcher.Refresh(RefreshWorkspaceState);
    }

    private void RefreshWorkspaceState()
    {
        PopulateAllCatalogs();
        RefreshActiveTabGrid();
        RefreshIssues();
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanMutate));
        OnPropertyChanged(nameof(ChangeReports));
        OnPropertyChanged(nameof(ValidationMessages));
        OnPropertyChanged(nameof(StrictRooms));
        OnPropertyChanged(nameof(DailyPeriodLimit));
        OnPropertyChanged(nameof(BlockInternalGaps));
        OnPropertyChanged(nameof(CanEditSchoolRules));
        ToggleEditModeCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        CancelChangesCommand.NotifyCanExecuteChanged();
        ConfirmClearSelectedLessonsCommand.NotifyCanExecuteChanged();
    }

    private void RefreshIssues()
    {
        IssueReport = IsReadOnlyRemoteMode
            ? TimetableIssueReport.Empty
            : TimetableIssueReport.Build(Workspace?.ValidationResult, Workspace?.DraftDocument, ActiveTab, ActiveResource);

        OnPropertyChanged(nameof(TotalClashCount));
        OnPropertyChanged(nameof(ConflictCount));
        OnPropertyChanged(nameof(HasConflicts));
        OnPropertyChanged(nameof(HasClashes));
        OnPropertyChanged(nameof(TotalRuleFailureCount));
        OnPropertyChanged(nameof(TotalNoticeCount));
        OnPropertyChanged(nameof(SelectedResourceIssues));
        OnPropertyChanged(nameof(SelectedResourceClashCount));
        OnPropertyChanged(nameof(SelectedResourceRuleFailureCount));
        OnPropertyChanged(nameof(SelectedResourceNoticeCount));
        OnPropertyChanged(nameof(HasSelectedResourceIssues));
    }

    private void PopulateAllCatalogs()
    {
        if (Workspace is null)
        {
            IsEmpty = true;
            return;
        }

        var doc = Workspace.DraftDocument;
        IsEmpty = doc.Activities.Count == 0 && doc.Timetables.Count == 0;

        // Teacher Tab Catalogs
        string prevSubject = TeacherSubjectFilter;
        TeacherSubjectOptions.Clear();
        TeacherSubjectOptions.Add("جميع المواد");
        foreach (string sub in doc.Subjects.Order(StringComparer.Ordinal))
        {
            TeacherSubjectOptions.Add(sub);
        }
        TeacherSubjectFilter = TeacherSubjectOptions.Contains(prevSubject) ? prevSubject : "جميع المواد";

        FilterTeacherOptions();

        // Student Tab Catalogs
        string prevLevel = StudentLevelFilter;
        StudentLevelOptions.Clear();
        StudentLevelOptions.Add("جميع المستويات");
        var levels = GetSections(doc)
            .Select(ExtractLevel)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal);
        foreach (string lvl in levels)
        {
            StudentLevelOptions.Add(lvl);
        }
        StudentLevelFilter = StudentLevelOptions.Contains(prevLevel) ? prevLevel : "جميع المستويات";

        FilterClassOptions();

        // Room Tab Catalogs
        string prevRoom = SelectedRoom;
        RoomOptions.Clear();
        var rooms = doc.Activities
            .Where(a => !a.Room.IsEmpty)
            .Select(a => a.Room.OriginalLabel)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal);
        foreach (string r in rooms)
        {
            RoomOptions.Add(r);
        }
        if (!string.IsNullOrWhiteSpace(prevRoom) && RoomOptions.Contains(prevRoom))
        {
            SelectedRoom = prevRoom;
        }
        else if (RoomOptions.Count > 0)
        {
            SelectedRoom = RoomOptions[0];
        }

        // Global Stats
        TotalTeacherCount = doc.TeacherMetaByKey.Count > 0
            ? doc.TeacherMetaByKey.Count
            : doc.Activities.Select(a => a.TeacherKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        TotalSubjectCount = doc.Subjects.Count > 0
            ? doc.Subjects.Count
            : doc.Activities.Select(a => a.Subject.SubjectCode).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        TotalClassCount = doc.Classes.Count > 0
            ? doc.Classes.Count
            : doc.Activities.SelectMany(a => a.Classes).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    }

    private void FilterTeacherOptions()
    {
        if (IsReadOnlyRemoteMode)
        {
            FilterRemoteTeacherOptions();
            return;
        }

        if (Workspace is null)
        {
            TeacherOptions.Clear();
            return;
        }

        var doc = Workspace.DraftDocument;
        string? currentSelectedKey = SelectedTeacher?.Key;

        var teachersByKey = new Dictionary<string, TeacherIdentity>(StringComparer.OrdinalIgnoreCase);

        foreach (var meta in doc.Teachers)
        {
            teachersByKey[meta.Key] = doc.ResolveTeacher(meta.Key);
        }
        foreach (var kvp in doc.TeacherMetaByKey)
        {
            teachersByKey[kvp.Key] = doc.ResolveTeacher(kvp.Key);
        }
        foreach (var act in doc.Activities)
        {
            if (!teachersByKey.ContainsKey(act.TeacherKey))
            {
                teachersByKey[act.TeacherKey] = act.Teacher ?? doc.ResolveTeacher(act.TeacherKey);
            }
        }

        var candidates = teachersByKey.Values.ToList();

        if (!string.IsNullOrWhiteSpace(TeacherSubjectFilter) && TeacherSubjectFilter != "جميع المواد")
        {
            var matchingKeys = doc.Activities
                .Where(a => string.Equals(a.Subject.SubjectName, TeacherSubjectFilter, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(a.Subject.SubjectCode, TeacherSubjectFilter, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.TeacherKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            candidates = candidates.Where(t => matchingKeys.Contains(t.TeacherKey)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(TeacherSearchText))
        {
            string query = TeacherSearchText.Trim();
            candidates = candidates.Where(t =>
                t.GetSafeDisplayName().Contains(query, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(t.TeacherName) && t.TeacherName.Contains(query, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(t.DisplayName) && t.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        var activitiesByTeacher = doc.Activities.ToLookup(activity => activity.TeacherKey, StringComparer.OrdinalIgnoreCase);
        TeacherOptions.Clear();
        foreach (var t in candidates.OrderBy(t => t.GetSafeDisplayName(), StringComparer.Ordinal))
        {
            TeacherOptions.Add(new TeacherLookupItem(
                t.TeacherKey,
                t.GetSafeDisplayName(),
                t.DisplayName,
                t.TeacherId)
            {
                AssignedSections = TimetableAssignmentRoster.AssignedClasses(activitiesByTeacher[t.TeacherKey]),
            });
        }

        if (currentSelectedKey is not null)
        {
            SelectedTeacher = TeacherOptions.FirstOrDefault(t => string.Equals(t.Key, currentSelectedKey, StringComparison.OrdinalIgnoreCase))
                ?? (TeacherOptions.Count > 0 ? TeacherOptions[0] : null);
        }
        else if (TeacherOptions.Count > 0)
        {
            SelectedTeacher = TeacherOptions[0];
        }
        else
        {
            SelectedTeacher = null;
        }
    }

    private void ExecuteTeacherSearch()
    {
        if (IsReadOnlyRemoteMode)
        {
            ExecuteRemoteTeacherSearch();
            return;
        }

        if (Workspace is null || string.IsNullOrWhiteSpace(TeacherSearchText))
        {
            FilterTeacherOptions();
            return;
        }

        string query = TeacherSearchText.Trim();

        string? matchedClass = Workspace.DraftDocument.Classes.FirstOrDefault(c =>
            string.Equals(c, query, StringComparison.OrdinalIgnoreCase))
            ?? Workspace.DraftDocument.Activities.SelectMany(a => a.Classes).FirstOrDefault(c =>
                string.Equals(c, query, StringComparison.OrdinalIgnoreCase));

        if (matchedClass is not null)
        {
            ActiveTab = TimetableTab.Students;
            SelectedClass = matchedClass;
            StatusMessage = $"تم الانتقال إلى جدول القسم: {matchedClass}";
            return;
        }

        FilterTeacherOptions();
    }

    private void FilterClassOptions()
    {
        if (IsReadOnlyRemoteMode)
        {
            FilterRemoteClassOptions();
            return;
        }

        if (Workspace is null)
        {
            ClassOptions.Clear();
            return;
        }

        var doc = Workspace.DraftDocument;
        string prevClass = SelectedClass;

        var candidates = GetSections(doc);

        if (!string.IsNullOrWhiteSpace(StudentLevelFilter) && StudentLevelFilter != "جميع المستويات")
        {
            candidates = candidates.Where(c => string.Equals(ExtractLevel(c), StudentLevelFilter, StringComparison.OrdinalIgnoreCase));
        }

        ClassOptions.Clear();
        foreach (string c in candidates.Order(SectionCodeComparer))
        {
            ClassOptions.Add(c);
        }

        if (!string.IsNullOrWhiteSpace(prevClass) && ClassOptions.Contains(prevClass))
        {
            SelectedClass = prevClass;
        }
        else
        {
            SelectedClass = string.Empty;
        }
    }

    private static readonly StringComparer SectionCodeComparer = StringComparer.Create(
        CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    private static IEnumerable<string> GetSections(TimetableDocument document) =>
        document.Classes.Select(label => StudentGroupReference.Parse(label).ClassName)
            .Select(section => document.ResolveSectionCode(section) ?? section)
            .Concat(document.Activities.SelectMany(activity => activity.Classes))
            .Where(section => section.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private void RefreshActiveTabGrid()
    {
        switch (ActiveTab)
        {
            case TimetableTab.Teachers:
                RefreshTeacherGrid();
                break;
            case TimetableTab.Students:
                RefreshClassGrid();
                break;
            case TimetableTab.Rooms:
                RefreshRoomGrid();
                break;
        }
    }

    private void RefreshTeacherGrid()
    {
        if (IsReadOnlyRemoteMode)
        {
            RefreshRemoteTeacherGrid();
            return;
        }

        if (Workspace is null || SelectedTeacher is null)
        {
            TeacherGridModel = TimetableGridModel.Empty;
            TeacherAssignedClassesText = string.Empty;
            TeacherWeeklyHours = 0;
            TeacherTotalLessons = 0;
            return;
        }

        var lessons = Workspace.GetTeacherLessons(SelectedTeacher.Key);
        TeacherGridModel = TimetableGridModel.FromTeacher(lessons, Workspace.DraftDocument, Workspace.ValidationResult);
        TeacherTab?.SyncGridModelStates(TeacherGridModel);

        TeacherTotalLessons = lessons.Count;
        TeacherWeeklyHours = lessons.Sum(a => a.Span.Duration);

        TeacherAssignedClassesText = TimetableAssignmentRoster.AssignedClasses(lessons);
    }

    private void RefreshClassGrid()
    {
        OnPropertyChanged(nameof(ClassAssignments));
        if (IsReadOnlyRemoteMode)
        {
            RefreshRemoteClassGrid();
            return;
        }

        if (Workspace is null || string.IsNullOrWhiteSpace(SelectedClass))
        {
            ClassGridModel = TimetableGridModel.Empty;
            ClassTeacherRosterRows = [];
            ClassOccupiedPeriods = 0;
            ClassTotalLessons = 0;
            ClassTeacherCount = 0;
            ClassSubjectCount = 0;
            return;
        }

        var lessons = Workspace.GetClassLessons(SelectedClass);
        ClassGridModel = TimetableGridModel.FromClass(lessons, Workspace.DraftDocument, Workspace.ValidationResult);

        var stats = TimetableGridModel.CalculateStudentStats(lessons);
        ClassOccupiedPeriods = stats.UniqueOccupiedPeriods;
        ClassTotalLessons = stats.TotalLessons;
        ClassTeacherCount = stats.TeacherCount;
        ClassSubjectCount = stats.SubjectCount;

        ClassTeacherRosterRows = TimetableAssignmentRoster.ClassRows(lessons, Workspace.DraftDocument);
    }

    private void RefreshRoomGrid()
    {
        if (IsReadOnlyRemoteMode)
        {
            RefreshRemoteRoomGrid();
            return;
        }

        if (Workspace is null || string.IsNullOrWhiteSpace(SelectedRoom))
        {
            ClearRoomPresentation();
            return;
        }

        var lessons = Workspace.GetRoomLessons(SelectedRoom);
        ProjectRoomPresentation(lessons, Workspace.DraftDocument, Workspace.ValidationResult, SelectedRoom);
    }

    private void ProjectRoomPresentation(
        IReadOnlyList<TimetableActivity> lessons,
        TimetableDocument document,
        TimetableValidationResult? validationResult,
        string roomLabel)
    {
        RoomGridModel = TimetableGridModel.FromRoom(lessons, document, validationResult);

        var util = TimetableGridModel.CalculateRoomUtilization(lessons);
        RoomOccupiedPeriods = util.UniqueOccupiedPeriods;
        RoomTotalBookings = util.TotalBookings;
        RoomUtilizationPercentage = util.UtilizationPercentage;
        RoomUtilizationText = $"{util.UniqueOccupiedPeriods} / 48 ({util.UtilizationPercentage:F1}%)";

        // Derive room overlap status from overlapping occupancy / validation, not bookings > periods!
        RoomHasConflicts = TimetableIssueReport.HasRoomOverlapClash(validationResult, roomLabel, lessons);

        // Build room bookings summary for below the grid
        RoomBookingsSummary = lessons
            .GroupBy(a => (Class: a.StudentsLabel, Subject: a.Subject.SubjectName, TeacherKey: a.TeacherKey))
            .Select(g =>
            {
                var teacher = document.ResolveTeacher(g.Key.TeacherKey);
                return new RoomBookingSummaryItem(
                    g.Key.Class,
                    g.Key.Subject,
                    teacher.GetSafeDisplayName(),
                    g.Sum(a => a.Span.Duration));
            })
            .OrderBy(s => s.ClassGroup, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ClearRoomPresentation()
    {
        RoomGridModel = TimetableGridModel.Empty;
        RoomBookingsSummary = [];
        RoomOccupiedPeriods = 0;
        RoomTotalBookings = 0;
        RoomUtilizationPercentage = 0;
        RoomUtilizationText = "0 / 48 (0%)";
        RoomHasConflicts = false;
    }

    private static string ExtractLevel(string className)
    {
        if (string.IsNullOrWhiteSpace(className))
        {
            return string.Empty;
        }

        int dash = className.IndexOfAny(['-', ' ', '_', '/']);
        if (dash > 0)
        {
            return className[..dash].Trim();
        }

        return className.Trim();
    }

    public async Task RefreshRemoteSelectionAsync(CancellationToken ct = default)
    {
        if (!IsReadOnlyRemoteMode)
        {
            return;
        }

        ct.ThrowIfCancellationRequested();

        while (_pendingRemoteLoadTask is { IsCompleted: false } pending)
        {
            await pending.WaitAsync(ct).ConfigureAwait(true);
            if (ReferenceEquals(_pendingRemoteLoadTask, pending))
            {
                return;
            }
        }

        if (!TryGetActiveRemoteSelectionTarget(out string viewKind, out string key, out string? loadedKey))
        {
            return;
        }

        if (string.Equals(loadedKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        long requestId = BeginTrackedRemoteSelectionRequest(ct, out long contextVersion, out CancellationToken linkedCt);
        Task loadTask = LoadRemoteScopeSafeAsync(
            requestId,
            contextVersion,
            _remoteSchoolYear,
            _remoteCycleCode,
            viewKind,
            key,
            rethrowOnError: true,
            linkedCt);
        _pendingRemoteLoadTask = loadTask;
        await loadTask.WaitAsync(ct).ConfigureAwait(true);
    }

    private async Task ActivateRemoteAsync(CancellationToken ct)
    {
        CancelPendingRemoteSelection(invalidateContext: true);
        _remoteActivationCts?.Cancel();
        _remoteActivationCts?.Dispose();
        _remoteActivationCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken activationCt = _remoteActivationCts.Token;
        long activationVersion = Volatile.Read(ref _remoteContextVersion);

        string? schoolYear = _schoolYearProvider is not null
            ? await _schoolYearProvider.GetActiveAsync(activationCt).ConfigureAwait(true)
            : null;
        string? cycleCode = _cycleProvider is not null
            ? await _cycleProvider.GetActiveAsync(activationCt).ConfigureAwait(true)
            : null;

        if (activationCt.IsCancellationRequested || activationVersion != Volatile.Read(ref _remoteContextVersion))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(schoolYear) || string.IsNullOrWhiteSpace(cycleCode))
        {
            _remoteSchoolYear = string.Empty;
            _remoteCycleCode = string.Empty;
            ResetRemoteSnapshots();
            StatusMessage = "اختر السنة الدراسية والسلك قبل فتح جدول الحصص.";
            return;
        }

        _remoteSchoolYear = schoolYear.Trim();
        _remoteCycleCode = cycleCode.Trim();
        ResetRemoteSnapshots();
        IsEditMode = false;

        string? requestedKey = null;
        _suppressRemoteReload = true;
        try
        {
            if (!CanViewRooms)
            {
                if (ActiveTab == TimetableTab.Rooms)
                {
                    ActiveTab = TimetableTab.Teachers;
                }

                if (_navigationParameter is TimetableTab.Rooms or TimetableSelection { Tab: TimetableTab.Rooms }
                    || _navigationParameter is string tabName && string.Equals(tabName.Trim(), "rooms", StringComparison.OrdinalIgnoreCase))
                {
                    OnPropertyChanged(nameof(CanViewRooms));
                    StatusMessage = "عرض استعمال زمن القاعات غير متاح في هذه الجلسة.";
                    return;
                }
            }

            if (_navigationParameter is TimetableSelection selection)
            {
                ActiveTab = selection.Tab;
                requestedKey = selection.Tab switch
                {
                    TimetableTab.Teachers => selection.TeacherKey,
                    TimetableTab.Students => string.IsNullOrWhiteSpace(selection.ClassKey) ? null : selection.ClassKey,
                    TimetableTab.Rooms => string.IsNullOrWhiteSpace(selection.RoomKey) ? null : ResolveRemoteRoomKey(selection.RoomKey),
                    _ => null,
                };
            }
            else if (_navigationParameter is string paramText)
            {
                string trimmed = paramText.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed)
                    && !string.Equals(trimmed, "teachers", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(trimmed, "students", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(trimmed, "classes", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(trimmed, "rooms", StringComparison.OrdinalIgnoreCase))
                {
                    requestedKey = trimmed;
                }
            }
        }
        finally
        {
            _suppressRemoteReload = false;
        }

        string initialViewKind = ActiveTab switch
        {
            TimetableTab.Students => TimetableReadScopeKinds.Section,
            TimetableTab.Rooms when CanViewRooms => TimetableReadScopeKinds.Room,
            _ => TimetableReadScopeKinds.Teacher,
        };
        bool autoSelectDefault = (string.Equals(initialViewKind, TimetableReadScopeKinds.Teacher, StringComparison.Ordinal)
                || string.Equals(initialViewKind, TimetableReadScopeKinds.Room, StringComparison.Ordinal))
            && string.IsNullOrWhiteSpace(requestedKey);

        TimetableReadScreenResponse screen = await _remoteSource!
            .LoadScreenAsync(_remoteSchoolYear, _remoteCycleCode, initialViewKind, requestedKey, autoSelectDefault, activationCt)
            .ConfigureAwait(true);

        if (activationCt.IsCancellationRequested
            || activationVersion != Volatile.Read(ref _remoteContextVersion)
            || !IsMatchingRemoteScope(screen, _remoteSchoolYear, _remoteCycleCode, initialViewKind))
        {
            return;
        }

        if (_navigationParameter is string rawTarget
            && !string.IsNullOrWhiteSpace(requestedKey)
            && ActiveTab == TimetableTab.Teachers
            && screen.Activities.Count == 0)
        {
            string targetText = rawTarget.Trim();
            if (screen.AvailableSections.Any(sec => string.Equals(sec.Code, targetText, StringComparison.OrdinalIgnoreCase)))
            {
                SetActiveTabSuppressed(TimetableTab.Students);
                screen = await _remoteSource
                    .LoadScreenAsync(_remoteSchoolYear, _remoteCycleCode, TimetableReadScopeKinds.Section, targetText, autoSelectDefault: false, activationCt)
                    .ConfigureAwait(true);

                if (activationCt.IsCancellationRequested
                    || activationVersion != Volatile.Read(ref _remoteContextVersion)
                    || !IsMatchingRemoteScope(screen, _remoteSchoolYear, _remoteCycleCode, TimetableReadScopeKinds.Section))
                {
                    return;
                }
            }
        }

        ApplyRemoteScreenResponse(screen, updateCatalogs: true);
        RefreshIssues();
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(CanViewRooms));
        OnPropertyChanged(nameof(CanWriteTimetable));
        OnPropertyChanged(nameof(CanMutate));
        OnPropertyChanged(nameof(CanEditSchoolRules));
        OnPropertyChanged(nameof(IsDirty));
        ToggleEditModeCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
    }

    private void ApplyRemoteScreenResponse(TimetableReadScreenResponse screen, bool updateCatalogs)
    {
        if (updateCatalogs)
        {
            _suppressRemoteReload = true;
            try
            {
                _remoteSections.Clear();
                _remoteSections.AddRange(screen.AvailableSections);
                _remoteTeachers.Clear();
                _remoteTeachers.AddRange(screen.AvailableTeachers);
                _remoteSubjects.Clear();
                _remoteSubjects.AddRange(screen.AvailableSubjects);

                IsEmpty = !screen.HasTimetable;
                TotalTeacherCount = screen.TotalTeacherCount;
                TotalSubjectCount = screen.TotalSubjectCount;
                TotalClassCount = screen.TotalClassCount;

                string prevSubject = TeacherSubjectFilter;
                TeacherSubjectOptions.Clear();
                TeacherSubjectOptions.Add("جميع المواد");
                foreach (string subject in _remoteSubjects)
                {
                    TeacherSubjectOptions.Add(subject);
                }
                TeacherSubjectFilter = TeacherSubjectOptions.Contains(prevSubject) ? prevSubject : "جميع المواد";

                FilterRemoteTeacherOptions(preferredKey: screen.ViewKind == TimetableReadScopeKinds.Teacher ? screen.ResolvedKey : null);

                string prevLevel = StudentLevelFilter;
                StudentLevelOptions.Clear();
                StudentLevelOptions.Add("جميع المستويات");
                foreach (string lvl in _remoteSections
                    .Select(s => s.Level)
                    .Where(l => !string.IsNullOrWhiteSpace(l))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.Ordinal))
                {
                    StudentLevelOptions.Add(lvl);
                }
                StudentLevelFilter = StudentLevelOptions.Contains(prevLevel) ? prevLevel : "جميع المستويات";

                FilterRemoteClassOptions(preferredClass: screen.ViewKind == TimetableReadScopeKinds.Section ? screen.ResolvedKey : null);
            }
            finally
            {
                _suppressRemoteReload = false;
            }
        }

        (TimetableDocument doc, IReadOnlyList<TimetableActivity> activities) = TimetableReadSliceMapper.ToDomainActivities(screen.Activities);

        if (string.Equals(screen.ViewKind, TimetableReadScopeKinds.Teacher, StringComparison.Ordinal))
        {
            _remoteTeacherSnapshot = new RemoteScopeSnapshot(screen.ResolvedKey, doc, activities);
            if (ActiveTab == TimetableTab.Teachers)
            {
                ProjectRemoteTeacherGrid();
            }
        }
        else if (string.Equals(screen.ViewKind, TimetableReadScopeKinds.Section, StringComparison.Ordinal))
        {
            _remoteSectionSnapshot = new RemoteScopeSnapshot(screen.ResolvedKey, doc, activities);
            if (ActiveTab == TimetableTab.Students)
            {
                ProjectRemoteClassGrid();
            }
        }
        else if (string.Equals(screen.ViewKind, TimetableReadScopeKinds.Room, StringComparison.Ordinal))
        {
            ApplyRemoteRoomScreen(screen, doc, activities);
        }
    }

    private void ApplyRemoteRoomScreen(
        TimetableReadScreenResponse screen,
        TimetableDocument document,
        IReadOnlyList<TimetableActivity> activities)
    {
        if (!CanViewRooms)
        {
            ResetRemoteRoomCatalog();
            return;
        }

        _remoteRoomCatalogLoaded = true;
        _remoteRoomSnapshot = new RemoteScopeSnapshot(screen.ResolvedKey, document, activities);
        UpdateRemoteRoomOptions(screen.AvailableRooms, screen.ResolvedKey);
        if (ActiveTab == TimetableTab.Rooms)
        {
            if (string.IsNullOrEmpty(SelectedRoom))
            {
                ClearRoomPresentation();
            }
            else
            {
                ProjectRemoteRoomGrid();
            }
        }
    }

    private void FilterRemoteTeacherOptions(string? preferredKey = null)
    {
        string? currentSelectedKey = preferredKey ?? SelectedTeacher?.Key;
        IEnumerable<TimetableTeacherOptionDto> candidates = _remoteTeachers;

        if (!string.IsNullOrWhiteSpace(TeacherSubjectFilter) && TeacherSubjectFilter != "جميع المواد")
        {
            candidates = candidates.Where(t =>
                t.SubjectNames.Any(s => string.Equals(s, TeacherSubjectFilter, StringComparison.OrdinalIgnoreCase))
                || t.SubjectCodes.Any(s => string.Equals(s, TeacherSubjectFilter, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(TeacherSearchText))
        {
            string query = TeacherSearchText.Trim();
            candidates = candidates.Where(t =>
                t.SafeDisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || t.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || t.Key.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        TeacherOptions.Clear();
        foreach (TimetableTeacherOptionDto t in candidates.OrderBy(t => t.SafeDisplayName, StringComparer.Ordinal))
        {
            TeacherOptions.Add(new TeacherLookupItem(t.Key, t.SafeDisplayName, t.DisplayName, t.TeacherId)
            {
                AssignedSections = t.AssignedSections,
            });
        }

        if (currentSelectedKey is not null)
        {
            SelectedTeacher = TeacherOptions.FirstOrDefault(t => string.Equals(t.Key, currentSelectedKey, StringComparison.OrdinalIgnoreCase))
                ?? (TeacherOptions.Count > 0 ? TeacherOptions[0] : null);
        }
        else
        {
            SelectedTeacher = TeacherOptions.Count > 0 ? TeacherOptions[0] : null;
        }
    }

    private void ExecuteRemoteTeacherSearch()
    {
        if (string.IsNullOrWhiteSpace(TeacherSearchText))
        {
            FilterRemoteTeacherOptions();
            return;
        }

        string query = TeacherSearchText.Trim();
        TimetableSectionOptionDto? matchedSection = _remoteSections.FirstOrDefault(s =>
            string.Equals(s.Code, query, StringComparison.OrdinalIgnoreCase));
        if (matchedSection is not null)
        {
            ActiveTab = TimetableTab.Students;
            SelectedClass = matchedSection.Code;
            StatusMessage = $"تم الانتقال إلى جدول القسم: {matchedSection.Code}";
            return;
        }

        FilterRemoteTeacherOptions();
    }

    private void FilterRemoteClassOptions(string? preferredClass = null)
    {
        string prevClass = preferredClass ?? SelectedClass;
        IEnumerable<string> candidates = _remoteSections.Select(s => s.Code);
        if (!string.IsNullOrWhiteSpace(StudentLevelFilter) && StudentLevelFilter != "جميع المستويات")
        {
            candidates = _remoteSections
                .Where(s => string.Equals(s.Level, StudentLevelFilter, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Code);
        }

        ClassOptions.Clear();
        foreach (string c in candidates.Order(SectionCodeComparer))
        {
            ClassOptions.Add(c);
        }

        if (!string.IsNullOrWhiteSpace(prevClass) && ClassOptions.Contains(prevClass))
        {
            SelectedClass = prevClass;
        }
        else
        {
            SelectedClass = string.Empty;
        }
    }

    private void UpdateRemoteRoomOptions(IReadOnlyList<TimetableRoomOptionDto> rooms, string? resolvedKey)
    {
        bool wasSuppressed = _suppressRemoteReload;
        _suppressRemoteReload = true;
        try
        {
            if (!_remoteRooms.SequenceEqual(rooms))
            {
                _remoteRooms.Clear();
                _remoteRooms.AddRange(rooms);
                RoomOptions.Clear();
                foreach (TimetableRoomOptionDto room in rooms)
                {
                    RoomOptions.Add(room.Label);
                }
            }

            SelectedRoom = rooms.FirstOrDefault(room => room.Key == resolvedKey)?.Label ?? string.Empty;
        }
        finally
        {
            _suppressRemoteReload = wasSuppressed;
        }
    }

    private void RefreshRemoteTeacherGrid()
    {
        if (SelectedTeacher is null)
        {
            if (!_suppressRemoteReload)
            {
                CancelPendingRemoteSelection();
            }

            TeacherGridModel = TimetableGridModel.Empty;
            TeacherAssignedClassesText = string.Empty;
            TeacherWeeklyHours = 0;
            TeacherTotalLessons = 0;
            return;
        }

        if (string.Equals(_remoteTeacherSnapshot.ResolvedKey, SelectedTeacher.Key, StringComparison.OrdinalIgnoreCase))
        {
            if (!_suppressRemoteReload)
            {
                CancelPendingRemoteSelection();
            }

            ProjectRemoteTeacherGrid();
            return;
        }

        if (!_suppressRemoteReload && !string.IsNullOrWhiteSpace(_remoteSchoolYear) && !string.IsNullOrWhiteSpace(_remoteCycleCode))
        {
            BeginRemoteSelectionLoad(TimetableReadScopeKinds.Teacher, SelectedTeacher.Key);
        }
    }

    private void RefreshRemoteClassGrid()
    {
        if (string.IsNullOrWhiteSpace(SelectedClass))
        {
            if (!_suppressRemoteReload)
            {
                CancelPendingRemoteSelection();
            }

            ClassGridModel = TimetableGridModel.Empty;
            ClassTeacherRosterRows = [];
            ClassOccupiedPeriods = 0;
            ClassTotalLessons = 0;
            ClassTeacherCount = 0;
            ClassSubjectCount = 0;
            return;
        }

        if (string.Equals(_remoteSectionSnapshot.ResolvedKey, SelectedClass.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            if (!_suppressRemoteReload)
            {
                CancelPendingRemoteSelection();
            }

            ProjectRemoteClassGrid();
            return;
        }

        if (!_suppressRemoteReload && !string.IsNullOrWhiteSpace(_remoteSchoolYear) && !string.IsNullOrWhiteSpace(_remoteCycleCode))
        {
            BeginRemoteSelectionLoad(TimetableReadScopeKinds.Section, SelectedClass.Trim());
        }
    }

    private void RefreshRemoteRoomGrid()
    {
        if (!CanViewRooms || string.IsNullOrWhiteSpace(SelectedRoom))
        {
            if (!_suppressRemoteReload)
            {
                CancelPendingRemoteSelection();
            }

            ClearRoomPresentation();
            if (CanViewRooms && !_remoteRoomCatalogLoaded && !_suppressRemoteReload
                && !string.IsNullOrWhiteSpace(_remoteSchoolYear) && !string.IsNullOrWhiteSpace(_remoteCycleCode))
            {
                BeginRemoteSelectionLoad(TimetableReadScopeKinds.Room, string.Empty);
            }
            return;
        }

        string canonicalKey = ResolveRemoteRoomKey(SelectedRoom);
        if (string.Equals(_remoteRoomSnapshot.ResolvedKey, canonicalKey, StringComparison.OrdinalIgnoreCase))
        {
            if (!_suppressRemoteReload)
            {
                CancelPendingRemoteSelection();
            }

            ProjectRemoteRoomGrid();
            return;
        }

        if (!_suppressRemoteReload && !string.IsNullOrWhiteSpace(_remoteSchoolYear) && !string.IsNullOrWhiteSpace(_remoteCycleCode))
        {
            ClearRoomPresentation();
            BeginRemoteSelectionLoad(TimetableReadScopeKinds.Room, canonicalKey);
        }
    }

    private void ProjectRemoteTeacherGrid()
    {
        TeacherGridModel = TimetableGridModel.FromTeacher(_remoteTeacherSnapshot.Activities, _remoteTeacherSnapshot.Document);
        TeacherTotalLessons = _remoteTeacherSnapshot.Activities.Count;
        TeacherWeeklyHours = _remoteTeacherSnapshot.Activities.Sum(a => a.Span.Duration);
        TeacherAssignedClassesText = TimetableAssignmentRoster.AssignedClasses(_remoteTeacherSnapshot.Activities);
    }

    private void ProjectRemoteClassGrid()
    {
        ClassGridModel = TimetableGridModel.FromClass(_remoteSectionSnapshot.Activities, _remoteSectionSnapshot.Document);
        (int uniqueOccupiedPeriods, int totalLessons, int teacherCount, int subjectCount) =
            TimetableGridModel.CalculateStudentStats(_remoteSectionSnapshot.Activities);
        ClassOccupiedPeriods = uniqueOccupiedPeriods;
        ClassTotalLessons = totalLessons;
        ClassTeacherCount = teacherCount;
        ClassSubjectCount = subjectCount;
        ClassTeacherRosterRows = TimetableAssignmentRoster.ClassRows(_remoteSectionSnapshot.Activities, _remoteSectionSnapshot.Document);
        OnPropertyChanged(nameof(ClassAssignments));
    }

    private void ProjectRemoteRoomGrid()
    {
        string roomLabel = !string.IsNullOrWhiteSpace(SelectedRoom)
            ? SelectedRoom
            : (_remoteRoomSnapshot.ResolvedKey ?? string.Empty);
        ProjectRoomPresentation(_remoteRoomSnapshot.Activities, _remoteRoomSnapshot.Document, validationResult: null, roomLabel);
    }

    private void BeginRemoteSelectionLoad(string viewKind, string key)
    {
        long requestId = BeginTrackedRemoteSelectionRequest(CancellationToken.None, out long contextVersion, out CancellationToken token);
        _pendingRemoteLoadTask = LoadRemoteScopeSafeAsync(
            requestId,
            contextVersion,
            _remoteSchoolYear,
            _remoteCycleCode,
            viewKind,
            key,
            rethrowOnError: false,
            token);
    }

    private long BeginTrackedRemoteSelectionRequest(
        CancellationToken callerToken,
        out long contextVersion,
        out CancellationToken linkedToken)
    {
        _remoteSelectionCts?.Cancel();
        _remoteSelectionCts?.Dispose();
        _remoteSelectionCts = callerToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(PageToken, callerToken)
            : CancellationTokenSource.CreateLinkedTokenSource(PageToken);

        linkedToken = _remoteSelectionCts.Token;
        contextVersion = Volatile.Read(ref _remoteContextVersion);
        return Interlocked.Increment(ref _remoteSelectionRequestId);
    }

    private void CancelPendingRemoteSelection(bool invalidateContext = false)
    {
        if (invalidateContext)
        {
            Interlocked.Increment(ref _remoteContextVersion);
        }

        Interlocked.Increment(ref _remoteSelectionRequestId);
        _remoteSelectionCts?.Cancel();
        _remoteSelectionCts?.Dispose();
        _remoteSelectionCts = null;
    }

    private async Task LoadRemoteScopeSafeAsync(
        long requestId,
        long contextVersion,
        string schoolYear,
        string cycleCode,
        string viewKind,
        string key,
        bool rethrowOnError,
        CancellationToken ct)
    {
        try
        {
            await LoadRemoteScopeCoreAsync(requestId, contextVersion, schoolYear, cycleCode, viewKind, key, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || PageToken.IsCancellationRequested)
        {
            // Superseded by a newer selection, context change, or page navigation.
        }
        catch (Exception ex) when (ExceptionTriage.IsRecoverable(ex))
        {
            if (ActiveTab == TimetableTab.Rooms)
            {
                ClearRoomPresentation();
            }

            if (rethrowOnError)
            {
                throw;
            }

            ErrorSink.Report(ex);
            StatusMessage = DescribeError(ex).Message;
        }
    }

    private async Task LoadRemoteScopeCoreAsync(
        long requestId,
        long contextVersion,
        string schoolYear,
        string cycleCode,
        string viewKind,
        string key,
        CancellationToken ct)
    {
        if (!IsRemoteSelectionRequestCurrent(requestId, contextVersion, schoolYear, cycleCode, viewKind, key, ct))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        TimetableReadScreenResponse screen = await _remoteSource!
            .LoadScreenAsync(schoolYear, cycleCode, viewKind, key.Length == 0 ? null : key, autoSelectDefault: key.Length == 0, ct)
            .ConfigureAwait(true);

        if (!IsRemoteSelectionRequestCurrent(requestId, contextVersion, schoolYear, cycleCode, viewKind, key, ct)
            || !IsMatchingRemoteScope(screen, schoolYear, cycleCode, viewKind))
        {
            return;
        }

        ApplyRemoteScreenResponse(screen, updateCatalogs: false);
        RefreshIssues();
    }

    private bool IsRemoteSelectionRequestCurrent(
        long requestId,
        long contextVersion,
        string schoolYear,
        string cycleCode,
        string viewKind,
        string key,
        CancellationToken ct)
    {
        if (_remoteSource is null
            || ct.IsCancellationRequested
            || PageToken.IsCancellationRequested
            || requestId != Volatile.Read(ref _remoteSelectionRequestId)
            || contextVersion != Volatile.Read(ref _remoteContextVersion)
            || string.IsNullOrWhiteSpace(schoolYear)
            || string.IsNullOrWhiteSpace(cycleCode)
            || !string.Equals(schoolYear, _remoteSchoolYear, StringComparison.Ordinal)
            || !string.Equals(cycleCode, _remoteCycleCode, StringComparison.Ordinal))
        {
            return false;
        }

        return viewKind switch
        {
            TimetableReadScopeKinds.Teacher => ActiveTab == TimetableTab.Teachers
                && string.Equals(SelectedTeacher?.Key, key, StringComparison.OrdinalIgnoreCase),
            TimetableReadScopeKinds.Section => ActiveTab == TimetableTab.Students
                && string.Equals(SelectedClass.Trim(), key, StringComparison.OrdinalIgnoreCase),
            TimetableReadScopeKinds.Room => ActiveTab == TimetableTab.Rooms
                && CanViewRooms
                && string.Equals(ResolveRemoteRoomKey(SelectedRoom), key, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private bool TryGetActiveRemoteSelectionTarget(out string viewKind, out string key, out string? loadedKey)
    {
        switch (ActiveTab)
        {
            case TimetableTab.Teachers when SelectedTeacher is { } teacher && !string.IsNullOrWhiteSpace(teacher.Key):
                viewKind = TimetableReadScopeKinds.Teacher;
                key = teacher.Key;
                loadedKey = _remoteTeacherSnapshot.ResolvedKey;
                return true;

            case TimetableTab.Students when !string.IsNullOrWhiteSpace(SelectedClass):
                viewKind = TimetableReadScopeKinds.Section;
                key = SelectedClass.Trim();
                loadedKey = _remoteSectionSnapshot.ResolvedKey;
                return true;

            case TimetableTab.Rooms when CanViewRooms && (!_remoteRoomCatalogLoaded || !string.IsNullOrWhiteSpace(SelectedRoom)):
                viewKind = TimetableReadScopeKinds.Room;
                key = ResolveRemoteRoomKey(SelectedRoom);
                loadedKey = _remoteRoomSnapshot.ResolvedKey;
                return true;

            default:
                viewKind = string.Empty;
                key = string.Empty;
                loadedKey = null;
                return false;
        }
    }

    private static bool IsMatchingRemoteScope(
        TimetableReadScreenResponse screen,
        string schoolYear,
        string cycleCode,
        string expectedViewKind)
    {
        if (!string.IsNullOrWhiteSpace(screen.SchoolYear)
            && !string.Equals(screen.SchoolYear, schoolYear, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(screen.CycleCode)
            && !string.Equals(screen.CycleCode, cycleCode, StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(screen.ViewKind)
            && !string.Equals(screen.ViewKind, expectedViewKind, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private void ResetRemoteSnapshots()
    {
        _remoteTeacherSnapshot = RemoteScopeSnapshot.Empty;
        _remoteSectionSnapshot = RemoteScopeSnapshot.Empty;
        ResetRemoteRoomCatalog();
    }

    private void ResetRemoteRoomCatalog()
    {
        _remoteRoomCatalogLoaded = false;
        _remoteRoomSnapshot = RemoteScopeSnapshot.Empty;
        UpdateRemoteRoomOptions([], null);
        ClearRoomPresentation();
    }

    private void SetActiveTabSuppressed(TimetableTab tab)
    {
        _suppressRemoteReload = true;
        try
        {
            ActiveTab = tab;
        }
        finally
        {
            _suppressRemoteReload = false;
        }
    }

    private string ResolveRemoteRoomKey(string roomSelectionOrKey)
    {
        if (string.IsNullOrWhiteSpace(roomSelectionOrKey))
        {
            return string.Empty;
        }

        if (TryFindRemoteRoomOption(_remoteRooms, roomSelectionOrKey, out TimetableRoomOptionDto? matched))
        {
            return matched.Key;
        }

        return roomSelectionOrKey.Trim();
    }

    private static bool TryFindRemoteRoomOption(
        IReadOnlyList<TimetableRoomOptionDto> options,
        string? candidate,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TimetableRoomOptionDto? matched)
    {
        string key = RoomIdentity.NormalizeRoomKey(candidate);
        matched = options.FirstOrDefault(room => room.Key == key);
        return matched is not null;
    }

    private void OnRemoteSchoolYearChanged(string newYear)
    {
        if (!IsReadOnlyRemoteMode)
        {
            return;
        }

        string trimmed = newYear?.Trim() ?? string.Empty;
        if (!string.Equals(trimmed, _remoteSchoolYear, StringComparison.Ordinal))
        {
            CancelPendingRemoteSelection(invalidateContext: true);
        }
    }

    public override void Dispose()
    {
        if (_schoolYearProvider is not null)
        {
            _schoolYearProvider.ActiveYearChanged -= OnRemoteSchoolYearChanged;
        }

        CancelPendingRemoteSelection(invalidateContext: true);
        _remoteActivationCts?.Cancel();
        _remoteActivationCts?.Dispose();
        _remoteActivationCts = null;
        _teacherTab?.Dispose();
        if (_subscribedWorkspace is not null)
        {
            _subscribedWorkspace.DraftChanged -= OnWorkspaceDraftChanged;
            _subscribedWorkspace = null;
        }
        base.Dispose();
    }

    #endregion
}
