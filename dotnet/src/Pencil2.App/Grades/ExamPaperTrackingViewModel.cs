using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Grades.Documents;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grades;

namespace Pencil2.App.Grades;

public sealed record TrackingLookupOption(
    string Code,
    string LabelAr,
    string? LabelFr,
    string Value)
{
    public string Label => LabelAr;
    public override string ToString() => LabelAr;
}

public sealed record TrackingTeacherOption(
    int TeacherId,
    string LabelAr,
    string Code)
{
    public override string ToString() => LabelAr;
}

public sealed record TrackingStatusFilterOption(
    ExamPaperStatusFilter Filter,
    string LabelAr)
{
    public override string ToString() => LabelAr;
}

public sealed class ExamPaperReceiptEventViewModel
{
    public ExamPaperReceiptEventViewModel(ExamPaperReceiptEvent evt)
    {
        ActionLabel = evt.Action == ExamPaperReceiptEventActions.Corrected ? "تصحيح" : "تسجيل تسلم";
        StatusChangeLabel = string.IsNullOrWhiteSpace(evt.PreviousStatus)
            ? FormatStatus(evt.NewStatus)
            : $"{FormatStatus(evt.PreviousStatus)} ← {FormatStatus(evt.NewStatus)}";
        ActorUserName = evt.ActorUserName;
        OccurredAtText = evt.OccurredAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        Reason = string.IsNullOrWhiteSpace(evt.Reason) ? "—" : evt.Reason;
    }

    public string ActionLabel { get; }
    public string StatusChangeLabel { get; }
    public string ActorUserName { get; }
    public string OccurredAtText { get; }
    public string Reason { get; }

    private static string FormatStatus(string status) =>
        status == ExamPaperReceiptStatus.Received
            ? ExamPaperTrackingService.StatusReceivedLabel
            : ExamPaperTrackingService.StatusPendingLabel;
}

public sealed class ExamPaperCellViewModel : ObservableObject
{
    private readonly ExamPaperCell _cell;

    public ExamPaperCellViewModel(ExamPaperTrackingRowViewModel row, ExamPaperCell cell)
    {
        Row = row;
        _cell = cell;
        History = cell.History.Select(h => new ExamPaperReceiptEventViewModel(h)).ToList();
    }

    public ExamPaperTrackingRowViewModel Row { get; }
    public ExamPaperCell Model => _cell;
    public int ExamNumber => _cell.ExamNumber;
    public ExamPaperCellStatus Status => _cell.Status;
    public string StatusText => _cell.StatusText;
    public int? ReceiptId => _cell.ReceiptId;
    public DateTime? UpdatedAt => _cell.UpdatedAt;
    public bool NeedsReview => _cell.NeedsReview;
    public string? ReviewReason => _cell.ReviewReason;
    public bool CanRecord => _cell.CanRecord;
    public bool CanCorrect => _cell.CanCorrect;
    public bool IsPersistedReceived => _cell.IsPersistedReceived;
    public bool IsReceived => Status == ExamPaperCellStatus.Received;
    public bool IsPending => Status == ExamPaperCellStatus.Pending;
    public bool IsNotRequired => Status == ExamPaperCellStatus.NotRequired;
    public bool IsMissingData => Status == ExamPaperCellStatus.MissingData;
    public bool IsInteractive => CanRecord || CanCorrect;
    public bool IsUnconfiguredSlot => IsMissingData && ReceiptId is null;

    public string DisplayLabel =>
        IsUnconfiguredSlot ? "—"
        : NeedsReview && IsReceived ? "متسلم (مراجعة)"
        : StatusText;

    public string CellLabel => $"الفرض {ExamNumber}، {Row.Section}، {Row.SubjectLabel}، {Row.TeacherName}، {DisplayLabel}";

    public string? ToolTipText
    {
        get
        {
            if (NeedsReview && !string.IsNullOrWhiteSpace(ReviewReason))
            {
                return ReviewReason;
            }

            if (IsReceived && _cell.ReceivedAt is DateTime dt)
            {
                string recorder = string.IsNullOrWhiteSpace(_cell.RecordedByUserName) ? "—" : _cell.RecordedByUserName;
                return $"تم التسلم بتاريخ {dt.ToLocalTime():dd/MM/yyyy HH:mm} — المستخدم: {recorder}";
            }

            if (IsPending && _cell.CorrectedAt is DateTime cdt)
            {
                return $"أُعيد إلى الانتظار بتاريخ {cdt.ToLocalTime():dd/MM/yyyy HH:mm} — السبب: {_cell.CorrectionReason}";
            }

            return StatusText;
        }
    }

    public string RecordedInfoText => _cell.ReceivedAt is DateTime dt
        ? $"{dt.ToLocalTime():dd/MM/yyyy HH:mm} — {_cell.RecordedByUserName}"
        : "لم يُسجل بعد";

    public string CorrectedInfoText => _cell.CorrectedAt is DateTime dt
        ? $"{dt.ToLocalTime():dd/MM/yyyy HH:mm} — {_cell.CorrectedByUserName} ({_cell.CorrectionReason})"
        : "لا يوجد تصحيح";

    public string TargetCorrectionLabel =>
        IsPersistedReceived
            ? "تصحيح إلى: في الانتظار"
            : "تصحيح إلى: تم التسلم";

    public string TargetCorrectionStatus =>
        IsPersistedReceived
            ? ExamPaperReceiptStatus.RevertedToPending
            : ExamPaperReceiptStatus.Received;

    public IReadOnlyList<ExamPaperReceiptEventViewModel> History { get; }
}

public sealed class ExamPaperTrackingRowViewModel : ObservableObject
{
    public ExamPaperTrackingRowViewModel(ExamPaperTrackingRow model)
    {
        Model = model;
        Cells = model.Cells.Select(c => new ExamPaperCellViewModel(this, c)).ToList();
    }

    public ExamPaperTrackingRow Model { get; }
    public string RowKey => Model.RowKey;
    public int? AssignmentId => Model.AssignmentId;
    public int? TeacherId => Model.TeacherId;
    public string TeacherName => Model.TeacherName;
    public string SubjectCode => Model.SubjectCode;
    public string SubjectLabel => Model.SubjectLabel;
    public string Section => Model.Section;
    public string LevelLabel => Model.LevelLabel;
    public string ExpectedExamCountText => Model.ExpectedExamCount?.ToString(CultureInfo.InvariantCulture) ?? "—";
    public bool HasMissingData => Model.HasMissingData;
    public string? MissingDataReason => Model.MissingDataReason;
    public string? ReviewNote => MissingDataReason ?? Cells.FirstOrDefault(cell => cell.NeedsReview)?.ReviewReason;
    public bool NeedsReview => Model.NeedsReview;
    public int RowExpectedCount => Model.RowExpectedCount;
    public int RowReceivedCount => Model.RowReceivedCount;
    public int RowPendingCount => Model.RowPendingCount;
    public bool HasPending => Model.RowPendingCount > 0;
    public string ProgressText => Model.RowExpectedCount > 0
        ? $"{Model.RowReceivedCount}/{Model.RowExpectedCount}"
        : "—";

    public IReadOnlyList<ExamPaperCellViewModel> Cells { get; }

    public ExamPaperCellViewModel? Exam1 => CellAt(0);
    public ExamPaperCellViewModel? Exam2 => CellAt(1);
    public ExamPaperCellViewModel? Exam3 => CellAt(2);
    public ExamPaperCellViewModel? Exam4 => CellAt(3);
    public ExamPaperCellViewModel? Exam5 => CellAt(4);
    public ExamPaperCellViewModel? Exam6 => CellAt(5);
    public ExamPaperCellViewModel? Exam7 => CellAt(6);
    public ExamPaperCellViewModel? Exam8 => CellAt(7);
    public ExamPaperCellViewModel? Exam9 => CellAt(8);
    public ExamPaperCellViewModel? Exam10 => CellAt(9);
    public ExamPaperCellViewModel? Exam11 => CellAt(10);
    public ExamPaperCellViewModel? Exam12 => CellAt(11);

    private ExamPaperCellViewModel? CellAt(int index) =>
        index >= 0 && index < Cells.Count ? Cells[index] : null;
}

public sealed class ExamPaperTrackingViewModel : PageViewModel, IPageActivation
{
    private readonly ExamPaperTrackingService _service;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly INavigationService? _navigation;
    private readonly IDocumentOutputService? _documents;
    private readonly IExamPaperTrackingPrintService? _printer;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly IMessageService? _messages;
    private readonly IUserPrompts? _prompts;
    private readonly TimeProvider _clock;

    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;
    private bool _suppressAutoReload;
    private bool _disposed;
    private readonly IAsyncRelayCommand _reloadContextCommand;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string _selectedSemester = "1";
    private string? _selectedSection;
    private int? _selectedTeacherId;
    private string? _selectedSubjectCode;
    private ExamPaperTrackingFilter? _displayedFilter;
    private ExamPaperStatusFilter _selectedStatusFilter = ExamPaperStatusFilter.All;
    private int _maxExamColumns = ExamPaperTrackingService.MinDisplayExamColumns;
    private bool _hasActiveRuleSet = true;
    private bool _hasLoaded;
    private bool _isReadOnly;
    private string? _readOnlyReason;
    private string? _statusMessage;
    private string? _missingDataBannerMessage;
    private bool _hasMissingDataBanner;
    private int _totalRowsCount;
    private int _expectedCount;
    private int _receivedCount;
    private int _pendingCount;
    private int _missingDataRowsCount;
    private int _needsReviewCount;
    private string _completionRateText = "—";
    private bool _showSeal;
    private ExamPaperTrackingRowViewModel? _selectedRow;
    private ExamPaperCellViewModel? _selectedCellForCorrection;
    private string _correctionReason = string.Empty;

    public ExamPaperTrackingViewModel(
        ExamPaperTrackingService service,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        INavigationService? navigation = null,
        IDocumentOutputService? documents = null,
        IExamPaperTrackingPrintService? printer = null,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null,
        IUserPrompts? prompts = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _schoolYears = schoolYears;
        _cycles = cycles;
        _navigation = navigation;
        _documents = documents;
        _printer = printer;
        _identityStore = identityStore;
        _messages = messages;
        _prompts = prompts;
        _clock = clock ?? TimeProvider.System;

        SemesterOptions.Add(new TrackingLookupOption("1", "الدورة الأولى", "Semestre 1", "1"));
        SemesterOptions.Add(new TrackingLookupOption("2", "الدورة الثانية", "Semestre 2", "2"));

        StatusFilterOptions.Add(new TrackingStatusFilterOption(ExamPaperStatusFilter.All, "كل الحالات"));
        StatusFilterOptions.Add(new TrackingStatusFilterOption(ExamPaperStatusFilter.PendingOnly, "في الانتظار"));
        StatusFilterOptions.Add(new TrackingStatusFilterOption(ExamPaperStatusFilter.ReceivedOnly, "اكتمل التسلم"));
        StatusFilterOptions.Add(new TrackingStatusFilterOption(ExamPaperStatusFilter.MissingDataOnly, "تحتاج مراجعة"));

        LoadCommand = GuardedCommand(
            ct => LoadAsync(ct),
            () => CanLoad,
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        ClearFiltersCommand = GuardedCommand(ClearFiltersAsync, () => CanLoad && HasFilters);
        CellActionCommand = GuardedCommand<ExamPaperCellViewModel>(OnCellActionAsync, CanActOnCell);
        SubmitCorrectionCommand = GuardedCommand(SubmitCorrectionAsync, () => CanSubmitCorrection);
        CancelCorrectionCommand = GuardedSyncCommand(CancelCorrection);
        OpenExamCountSettingsCommand = GuardedCommand(OpenExamCountSettingsAsync, () => _navigation is not null && !IsBusy);
        PrintFilteredCommand = GuardedCommand(ct => PrintAsync(ExamPaperTrackingReportMode.FilteredAll, ct), () => CanPrint);
        PrintPendingCommand = GuardedCommand(ct => PrintAsync(ExamPaperTrackingReportMode.PendingOnly, ct), () => CanPrintPending);
        PreviewPdfFilteredCommand = GuardedCommand(ct => PreviewPdfAsync(ExamPaperTrackingReportMode.FilteredAll, ct), () => CanPreviewPdf);
        PreviewPdfPendingCommand = GuardedCommand(ct => PreviewPdfAsync(ExamPaperTrackingReportMode.PendingOnly, ct), () => CanPreviewPdfPending);
        _reloadContextCommand = GuardedCommand(
            ct => ReloadContextAsync(ct),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);

        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                RaiseAllCommands();
            }
        };

        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged += OnActiveYearChanged;
        }

        if (_cycles is AppSession appSession)
        {
            appSession.ContextChanged += OnSessionContextChanged;
        }
    }

    public ObservableCollection<ExamPaperTrackingRowViewModel> Rows { get; } = [];
    public ObservableCollection<TrackingLookupOption> SemesterOptions { get; } = [];
    public ObservableCollection<TrackingLookupOption> SectionOptions { get; } = [];
    public ObservableCollection<TrackingTeacherOption> TeacherOptions { get; } = [];
    public ObservableCollection<TrackingLookupOption> SubjectOptions { get; } = [];
    public ObservableCollection<TrackingStatusFilterOption> StatusFilterOptions { get; } = [];

    public IAsyncRelayCommand LoadCommand { get; }
    public IAsyncRelayCommand ClearFiltersCommand { get; }
    public IAsyncRelayCommand<ExamPaperCellViewModel> CellActionCommand { get; }
    public IAsyncRelayCommand SubmitCorrectionCommand { get; }
    public IRelayCommand CancelCorrectionCommand { get; }
    public IAsyncRelayCommand OpenExamCountSettingsCommand { get; }
    public IAsyncRelayCommand PrintFilteredCommand { get; }
    public IAsyncRelayCommand PrintPendingCommand { get; }
    public IAsyncRelayCommand PreviewPdfFilteredCommand { get; }
    public IAsyncRelayCommand PreviewPdfPendingCommand { get; }

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnPropertyChanged(nameof(SchoolYearLabel));
                OnPropertyChanged(nameof(CanLoad));
                UpdateWriteState();
            }
        }
    }

    public string CycleCode
    {
        get => _cycleCode;
        set
        {
            if (SetProperty(ref _cycleCode, value))
            {
                OnPropertyChanged(nameof(CycleLabel));
                OnPropertyChanged(nameof(CanLoad));
            }
        }
    }

    public string SchoolYearLabel => string.IsNullOrWhiteSpace(SchoolYear)
        ? string.Empty
        : $"سنة البيانات {SchoolYear}";

    public string CycleLabel => AppSession.GetCycleLabel(CycleCode) ?? "غير محدد";

    public string SelectedSemester
    {
        get => _selectedSemester;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "1" : value.Trim();
            if (SetProperty(ref _selectedSemester, normalized) && !_suppressAutoReload && _hasLoaded)
            {
                ReloadSilentlyAfterFilterChange();
            }
        }
    }

    public string? SelectedSection
    {
        get => _selectedSection;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (SetProperty(ref _selectedSection, normalized) && !_suppressAutoReload && _hasLoaded)
            {
                ReloadSilentlyAfterFilterChange();
            }
        }
    }

    public int? SelectedTeacherId
    {
        get => _selectedTeacherId;
        set
        {
            if (SetProperty(ref _selectedTeacherId, value is > 0 ? value : null) && !_suppressAutoReload && _hasLoaded)
            {
                ReloadSilentlyAfterFilterChange();
            }
        }
    }

    public string? SelectedSubjectCode
    {
        get => _selectedSubjectCode;
        set
        {
            string? normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (SetProperty(ref _selectedSubjectCode, normalized) && !_suppressAutoReload && _hasLoaded)
            {
                ReloadSilentlyAfterFilterChange();
            }
        }
    }

    public ExamPaperStatusFilter SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            if (SetProperty(ref _selectedStatusFilter, value) && !_suppressAutoReload && _hasLoaded)
            {
                ReloadSilentlyAfterFilterChange();
            }
        }
    }

    public int MaxExamColumns
    {
        get => _maxExamColumns;
        private set => SetProperty(ref _maxExamColumns, value);
    }

    public bool HasActiveRuleSet
    {
        get => _hasActiveRuleSet;
        private set => SetProperty(ref _hasActiveRuleSet, value);
    }

    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    public bool IsEmpty => !HasCurrentResult || Rows.Count == 0;

    public bool HasCurrentResult => _displayedFilter == BuildFilter();

    public bool ShowExamColumns => HasCurrentResult &&
        (ExpectedCount > 0 || Rows.Any(row => row.Cells.Any(cell => cell.ReceiptId.HasValue)));

    public string EmptyTitle => !HasCurrentResult ? "الكشف غير جاهز"
        : HasFilters ? "لا توجد نتائج مطابقة للتصفية" : "لا توجد بيانات للتتبع";

    public string EmptyDescription => !HasCurrentResult
        ? "حدّد السنة الدراسية والسلك، ثم حدّث الكشف."
        : HasFilters
            ? "عدّل خيارات التصفية أو امسحها لعرض جميع النتائج في هذه الدورة."
            : "راجع إسنادات التدريس وعدد الفروض المعتمد لهذه السنة.";

    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set
        {
            if (SetProperty(ref _isReadOnly, value))
            {
                OnPropertyChanged(nameof(CanWrite));
                OnPropertyChanged(nameof(CanSubmitCorrection));
                SubmitCorrectionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool CanWrite => !IsReadOnly;

    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set => SetProperty(ref _readOnlyReason, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasMissingDataBanner
    {
        get => _hasMissingDataBanner;
        private set => SetProperty(ref _hasMissingDataBanner, value);
    }

    public string? MissingDataBannerMessage
    {
        get => _missingDataBannerMessage;
        private set => SetProperty(ref _missingDataBannerMessage, value);
    }

    public int TotalRowsCount
    {
        get => _totalRowsCount;
        private set => SetProperty(ref _totalRowsCount, value);
    }

    public int ExpectedCount
    {
        get => _expectedCount;
        private set => SetProperty(ref _expectedCount, value);
    }

    public int ReceivedCount
    {
        get => _receivedCount;
        private set => SetProperty(ref _receivedCount, value);
    }

    public int PendingCount
    {
        get => _pendingCount;
        private set => SetProperty(ref _pendingCount, value);
    }

    public int MissingDataRowsCount
    {
        get => _missingDataRowsCount;
        private set => SetProperty(ref _missingDataRowsCount, value);
    }

    public int NeedsReviewCount
    {
        get => _needsReviewCount;
        private set => SetProperty(ref _needsReviewCount, value);
    }

    public string CompletionRateText
    {
        get => _completionRateText;
        private set => SetProperty(ref _completionRateText, value);
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    public ExamPaperTrackingRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    public ExamPaperCellViewModel? SelectedCellForCorrection
    {
        get => _selectedCellForCorrection;
        private set
        {
            if (SetProperty(ref _selectedCellForCorrection, value))
            {
                OnPropertyChanged(nameof(HasSelectedCellForCorrection));
                OnPropertyChanged(nameof(CanSubmitCorrection));
                SubmitCorrectionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasSelectedCellForCorrection => SelectedCellForCorrection is not null;

    public string CorrectionReason
    {
        get => _correctionReason;
        set
        {
            if (SetProperty(ref _correctionReason, value))
            {
                OnPropertyChanged(nameof(CanSubmitCorrection));
                SubmitCorrectionCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private bool HasContext => !string.IsNullOrWhiteSpace(SchoolYear)
        && !string.IsNullOrWhiteSpace(CycleCode);

    private bool HasFilters => SelectedSection is not null || SelectedTeacherId.HasValue
        || SelectedSubjectCode is not null || SelectedStatusFilter != ExamPaperStatusFilter.All;

    private bool CanUseRows => !IsBusy && HasCurrentResult;

    public bool CanLoad => !IsBusy && HasContext;

    public bool CanSubmitCorrection => !IsBusy && CanCorrectSelection;

    private bool CanCorrectSelection => HasCurrentResult
        && !IsReadOnly
        && SelectedCellForCorrection is { CanCorrect: true, ReceiptId: not null, UpdatedAt: not null }
        && !string.IsNullOrWhiteSpace(CorrectionReason);

    public bool CanPrint => CanUseRows && _printer is not null && Rows.Count > 0;
    public bool CanPrintPending => CanUseRows && _printer is not null && PendingCount > 0;
    public bool CanPreviewPdf => CanUseRows && _documents is not null && Rows.Count > 0;
    public bool CanPreviewPdfPending => CanUseRows && _documents is not null && PendingCount > 0;

    private bool CanActOnCell(ExamPaperCellViewModel? cell) =>
        !IsBusy && cell is not null && CanOpenCell(cell);

    private bool CanOpenCell(ExamPaperCellViewModel cell) =>
        HasCurrentResult
        && (cell.ReceiptId.HasValue && cell.CanCorrect || !IsReadOnly && cell.CanRecord);

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string year = _schoolYears is null
            ? SchoolYear
            : await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        string cycle = _cycles is null
            ? CycleCode
            : await _cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        ct.ThrowIfCancellationRequested();
        SchoolYear = year;
        CycleCode = cycle;

        UpdateWriteState();
        await LoadAsync(ct).ConfigureAwait(true);
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (!HasContext)
        {
            SetDisplayedFilter(null);
            Rows.Clear();
            StatusMessage = "يرجى تحديد السنة الدراسية والسلك قبل التحميل.";
            return;
        }

        int generation = ++_loadGeneration;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = _loadCts.Token;

        UpdateWriteState();

        using IDisposable busy = BeginBusy();
        CancelCorrection();
        SetDisplayedFilter(null);
        try
        {
            var filter = BuildFilter();
            ExamPaperTrackingViewResult result = await _service.LoadAsync(filter, loadToken).ConfigureAwait(true);
            if (generation != _loadGeneration || loadToken.IsCancellationRequested || filter != BuildFilter())
            {
                return;
            }

            UpdateFilterOptions(result, filter);
            if (BuildFilter() != filter)
            {
                await LoadAsync(ct).ConfigureAwait(true);
                return;
            }

            ApplyResult(result);
            SetDisplayedFilter(filter);
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer load or navigation.
        }
    }

    public async Task RecordCellAsync(ExamPaperCellViewModel cell, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cell);
        if (IsReadOnly)
        {
            StatusMessage = ReadOnlyReason ?? "لا تملك صلاحية تسجيل التسلم في هذا النطاق.";
            return;
        }

        if (!HasCurrentResult || !Rows.Contains(cell.Row) || !cell.CanRecord || cell.Row.AssignmentId is not int assignmentId)
        {
            StatusMessage = cell.ReviewReason ?? cell.StatusText;
            return;
        }

        using IDisposable busy = BeginBusy();
        ExamPaperReceiptMutationResult outcome = await _service.RecordReceiptAsync(
            new RecordExamPaperReceiptRequest(
                SchoolYear: SchoolYear,
                Semester: SelectedSemester,
                Section: cell.Row.Section,
                SubjectCode: cell.Row.SubjectCode,
                AssignmentId: assignmentId,
                ExamNumber: cell.ExamNumber,
                ExpectedUpdatedAt: cell.UpdatedAt),
            ct).ConfigureAwait(true);

        if (!outcome.Ok)
        {
            StatusMessage = outcome.ErrorMessage ?? "تعذر تسجيل التسلم؛ أعد تحميل الجدول.";
            NotifyToast(StatusMessage, outcome.IsConflict ? MessageSeverity.Warning : MessageSeverity.Error);
            if (outcome.IsConflict)
            {
                await LoadAsync(ct).ConfigureAwait(true);
            }
            return;
        }

        CancelCorrection();
        StatusMessage = $"تم تسجيل تسلم الفرض {cell.ExamNumber} لمادة {cell.Row.SubjectLabel} ({cell.Row.Section}).";
        NotifyToast(StatusMessage, MessageSeverity.Success);
        await LoadAsync(ct).ConfigureAwait(true);
    }

    public async Task SubmitCorrectionAsync(CancellationToken ct = default)
    {
        if (!CanCorrectSelection)
        {
            return;
        }

        if (SelectedCellForCorrection is not { ReceiptId: int receiptId, UpdatedAt: DateTime expectedUpdatedAt } cell
            || !Rows.Contains(cell.Row) || cell.Row.AssignmentId is not int assignmentId)
        {
            return;
        }

        string reason = CorrectionReason.Trim();
        using IDisposable busy = BeginBusy();
        ExamPaperReceiptMutationResult outcome = await _service.CorrectReceiptAsync(
            new CorrectExamPaperReceiptRequest(
                ReceiptId: receiptId,
                SchoolYear: SchoolYear,
                Semester: SelectedSemester,
                Section: cell.Row.Section,
                SubjectCode: cell.Row.SubjectCode,
                AssignmentId: assignmentId,
                TargetStatus: cell.TargetCorrectionStatus,
                Reason: reason,
                ExpectedUpdatedAt: expectedUpdatedAt),
            ct).ConfigureAwait(true);

        if (!outcome.Ok)
        {
            StatusMessage = outcome.ErrorMessage ?? "تعذر تصحيح السجل؛ أعد التحميل.";
            NotifyToast(StatusMessage, outcome.IsConflict ? MessageSeverity.Warning : MessageSeverity.Error);
            if (outcome.IsConflict)
            {
                CancelCorrection();
                await LoadAsync(ct).ConfigureAwait(true);
            }
            return;
        }

        CancelCorrection();
        StatusMessage = $"تم تصحيح حالة الفرض {cell.ExamNumber} لمادة {cell.Row.SubjectLabel} ({cell.Row.Section}).";
        NotifyToast(StatusMessage, MessageSeverity.Success);
        await LoadAsync(ct).ConfigureAwait(true);
    }

    private async Task OnCellActionAsync(ExamPaperCellViewModel? cell, CancellationToken ct)
    {
        if (cell is null || !CanOpenCell(cell) || !Rows.Contains(cell.Row))
        {
            return;
        }

        if (cell.ReceiptId is null)
        {
            await RecordCellAsync(cell, ct).ConfigureAwait(true);
            return;
        }

        SelectedCellForCorrection = cell;
        CorrectionReason = string.Empty;
    }

    private void CancelCorrection()
    {
        SelectedCellForCorrection = null;
        CorrectionReason = string.Empty;
    }

    private async Task ClearFiltersAsync(CancellationToken ct)
    {
        _suppressAutoReload = true;
        try
        {
            SelectedSection = null;
            SelectedTeacherId = null;
            SelectedSubjectCode = null;
            SelectedStatusFilter = ExamPaperStatusFilter.All;
        }
        finally
        {
            _suppressAutoReload = false;
        }

        await LoadAsync(ct).ConfigureAwait(true);
    }

    private async Task OpenExamCountSettingsAsync(CancellationToken ct)
    {
        if (_navigation is null)
        {
            return;
        }

        await _navigation.NavigateAsync("settings-defaults", ct).ConfigureAwait(true);
    }

    private async Task PrintAsync(ExamPaperTrackingReportMode mode, CancellationToken ct)
    {
        if (_printer is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        ExamPaperTrackingFilter filter = BuildFilter();
        ExamPaperTrackingDocumentSnapshot? snapshot = await PrepareSnapshotAsync(
            DocumentOutputTarget.Print, mode, filter, ct).ConfigureAwait(true);
        if (snapshot is not null && filter == BuildFilter())
        {
            await _printer.PrintAsync(snapshot, ct).ConfigureAwait(true);
        }
    }

    private async Task PreviewPdfAsync(ExamPaperTrackingReportMode mode, CancellationToken ct)
    {
        if (_documents is null)
        {
            return;
        }

        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        using IDisposable busy = BeginBusy();
        ExamPaperTrackingFilter filter = BuildFilter();
        ExamPaperTrackingDocumentSnapshot? snapshot = await PrepareSnapshotAsync(
            DocumentOutputTarget.Pdf, mode, filter, admission.Token).ConfigureAwait(true);
        if (snapshot is null || filter != BuildFilter())
        {
            return;
        }

        ExamPaperTrackingPdfDocument document = snapshot.ToPdfDocument();
        PreviewAdmission result = await _documents.TryOpenPreviewAsync(
            new(document.Metadata, document, document.InputSize),
            admission.Token).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);
    }

    private Task<ExamPaperTrackingDocumentSnapshot?> PrepareSnapshotAsync(
        DocumentOutputTarget target,
        ExamPaperTrackingReportMode mode,
        ExamPaperTrackingFilter filter,
        CancellationToken ct)
    {
        bool showSeal = ShowSeal;
        ExamPaperTrackingDocumentSelection? selection = null;
        return DocumentSnapshotFactory.PrepareAsync(target, new DocumentSnapshotPreparation<ExamPaperTrackingDocumentSnapshot>
        {
            ResolveSelectionAsync = async token =>
            {
                ExamPaperTrackingViewResult fresh = await _service.LoadAsync(filter, token).ConfigureAwait(true);
                selection = new ExamPaperTrackingDocumentSelection
                {
                    DocumentSchoolYear = fresh.SchoolYear,
                    CycleCode = fresh.CycleCode,
                    CycleLabel = AppSession.GetCycleLabel(fresh.CycleCode) ?? fresh.CycleCode,
                    Semester = fresh.Semester,
                    FilterContext = BuildFilterSummary(fresh, filter),
                    ReportMode = mode,
                    MaxExamColumns = fresh.MaxExamColumns,
                    Kpis = fresh.Kpis,
                    Rows = fresh.FilteredRows,
                };
            },
            CaptureSelection = () => ExamPaperTrackingDocumentSnapshot.Capture(
                selection!,
                _clock.GetUtcNow(),
                showSeal),
            IdentityStore = _identityStore,
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
            OnEmpty = () => NotifyToast(
                mode == ExamPaperTrackingReportMode.PendingOnly
                    ? "لا توجد فروض منتظرة ضمن نطاق التصفية الحالي."
                    : "لا توجد بيانات للطباعة أو المعاينة.",
                MessageSeverity.Warning),
        }, ct);
    }

    private ExamPaperTrackingFilter BuildFilter() => new(
        SchoolYear: SchoolYear,
        CycleCode: CycleCode,
        Semester: SelectedSemester,
        Section: SelectedSection,
        TeacherId: SelectedTeacherId,
        SubjectCode: SelectedSubjectCode,
        StatusFilter: SelectedStatusFilter);

    private void UpdateFilterOptions(ExamPaperTrackingViewResult result, ExamPaperTrackingFilter filter)
    {
        _suppressAutoReload = true;
        try
        {
            UpdateOptions(SectionOptions, result.SectionOptions.Select(option =>
                new TrackingLookupOption(string.Empty, option.LabelAr, option.SecondaryText, option.Code)).ToList());
            UpdateOptions(TeacherOptions, result.TeacherOptions.Select(option =>
                new TrackingTeacherOption(option.TeacherId, option.FullName, string.Empty)).ToList());
            UpdateOptions(SubjectOptions, result.SubjectOptions.Select(option =>
                new TrackingLookupOption(string.Empty, option.LabelAr, option.SecondaryText, option.Code)).ToList());

            SelectedSection = SectionOptions.Any(option => string.Equals(option.Value, filter.Section, StringComparison.OrdinalIgnoreCase))
                ? filter.Section : null;
            SelectedTeacherId = TeacherOptions.Any(option => option.TeacherId == filter.TeacherId) ? filter.TeacherId : null;
            SelectedSubjectCode = SubjectOptions.Any(option => string.Equals(option.Value, filter.SubjectCode, StringComparison.OrdinalIgnoreCase))
                ? filter.SubjectCode : null;
        }
        finally
        {
            _suppressAutoReload = false;
        }
    }

    private static void UpdateOptions<T>(ObservableCollection<T> options, IReadOnlyList<T> updated)
    {
        if (options.SequenceEqual(updated))
        {
            return;
        }

        options.Clear();
        foreach (T option in updated)
        {
            options.Add(option);
        }
    }

    private void ApplyResult(ExamPaperTrackingViewResult result)
    {
        Rows.Clear();
        foreach (ExamPaperTrackingRow row in result.FilteredRows)
        {
            Rows.Add(new ExamPaperTrackingRowViewModel(row));
        }

        MaxExamColumns = result.MaxExamColumns;
        HasActiveRuleSet = result.HasActiveRuleSet;
        TotalRowsCount = result.Kpis.TotalRows;
        ExpectedCount = result.Kpis.ExpectedCount;
        ReceivedCount = result.Kpis.ReceivedCount;
        PendingCount = result.Kpis.PendingCount;
        MissingDataRowsCount = result.Kpis.MissingDataRowsCount;
        NeedsReviewCount = result.Kpis.NeedsReviewCount;
        CompletionRateText = ExpectedCount == 0
            ? "—"
            : $"{result.Kpis.CompletionPercent.ToString("0.#", CultureInfo.InvariantCulture)}%";
        HasLoaded = true;

        if (!result.HasActiveRuleSet)
        {
            HasMissingDataBanner = true;
            MissingDataBannerMessage = "راجع إعداد عدد الفروض لتفعيل قواعد هذه السنة.";
        }
        else if (result.Kpis.NeedsReviewCount > 0 || result.Kpis.MissingDataRowsCount > 0)
        {
            HasMissingDataBanner = true;
            MissingDataBannerMessage = "راجع ملاحظات الصف لتحديد الإسناد أو قاعدة عدد الفروض التي تحتاج إلى مراجعة.";
        }
        else
        {
            HasMissingDataBanner = false;
            MissingDataBannerMessage = null;
        }

        StatusMessage = null;
    }

    private string BuildFilterSummary(ExamPaperTrackingViewResult result, ExamPaperTrackingFilter filter)
    {
        List<string> parts = [];
        parts.Add(filter.Section is null ? "القسم: الكل" : $"القسم: {filter.Section}");

        if (filter.TeacherId is int teacherId)
        {
            string? teacherName = result.TeacherOptions.FirstOrDefault(t => t.TeacherId == teacherId)?.FullName;
            parts.Add($"الأستاذ: {teacherName ?? teacherId.ToString(CultureInfo.InvariantCulture)}");
        }
        else
        {
            parts.Add("الأستاذ: الكل");
        }

        if (filter.SubjectCode is not null)
        {
            string? subjectLabel = result.SubjectOptions.FirstOrDefault(s => string.Equals(s.Code, filter.SubjectCode, StringComparison.OrdinalIgnoreCase))?.LabelAr;
            parts.Add($"المادة: {subjectLabel ?? filter.SubjectCode}");
        }
        else
        {
            parts.Add("المادة: الكل");
        }

        string statusText = StatusFilterOptions.FirstOrDefault(s => s.Filter == filter.StatusFilter)?.LabelAr ?? "كل الحالات";
        parts.Add($"الحالة: {statusText}");

        return string.Join(" — ", parts);
    }

    private void UpdateWriteState()
    {
        AcademicWriteDecision decision = _service.EvaluateWriteAccess(SchoolYear);
        IsReadOnly = decision.IsRefused;
        ReadOnlyReason = decision.IsRefused ? decision.Reason : null;
    }

    private void ReloadSilentlyAfterFilterChange()
    {
        if (HasContext)
        {
            LoadCommand.Execute(null);
        }
    }

    private void SetDisplayedFilter(ExamPaperTrackingFilter? filter)
    {
        _displayedFilter = filter;
        OnPropertyChanged(nameof(HasCurrentResult));
        OnPropertyChanged(nameof(ShowExamColumns));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
        RaiseAllCommands();
    }

    private void RaiseAllCommands()
    {
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(CanSubmitCorrection));
        LoadCommand.NotifyCanExecuteChanged();
        ClearFiltersCommand.NotifyCanExecuteChanged();
        CellActionCommand.NotifyCanExecuteChanged();
        SubmitCorrectionCommand.NotifyCanExecuteChanged();
        OpenExamCountSettingsCommand.NotifyCanExecuteChanged();
        PrintFilteredCommand.NotifyCanExecuteChanged();
        PrintPendingCommand.NotifyCanExecuteChanged();
        PreviewPdfFilteredCommand.NotifyCanExecuteChanged();
        PreviewPdfPendingCommand.NotifyCanExecuteChanged();
    }

    private void NotifyToast(string message, MessageSeverity severity)
    {
        if (_messages is not null)
        {
            _messages.Toast(message, severity);
        }
        else
        {
            _prompts?.Toast(message, isError: severity == MessageSeverity.Error);
        }
    }

    private void OnActiveYearChanged(string _) => TriggerContextReload();

    private void OnSessionContextChanged() => TriggerContextReload();

    private void TriggerContextReload()
    {
        if (_disposed)
        {
            return;
        }

        CancelCorrection();
        _reloadContextCommand.Execute(null);
    }

    public Task WaitForContextReloadAsync() => _reloadContextCommand.ExecutionTask ?? Task.CompletedTask;

    private async Task ReloadContextAsync(CancellationToken ct)
    {
        CancelCorrection();
        await ActivateAsync(ct).ConfigureAwait(true);
    }

    public override void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged -= OnActiveYearChanged;
        }

        if (_cycles is AppSession appSession)
        {
            appSession.ContextChanged -= OnSessionContextChanged;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        base.Dispose();
    }
}
