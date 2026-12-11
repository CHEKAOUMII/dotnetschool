using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Councils.Documents;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;

namespace Pencil2.App.Councils;

public sealed record ClassCouncilLookupOption(string Code, string LabelAr, string? LabelFr, string Value)
{
    public override string ToString() => LabelAr;
}

public sealed class ClassCouncilRowViewModel : ObservableObject
{
    public ClassCouncilRowViewModel(ClassCouncilStudentRowDto dto)
    {
        Dto = dto;
    }

    public ClassCouncilStudentRowDto Dto { get; }

    public string StudentCode => Dto.StudentCode;
    public string StudentName => Dto.StudentName;
    public string SectionCode => Dto.SectionCode;
    public string? LevelCode => Dto.LevelCode;
    public string Term1Text => Dto.Term1Text;
    public string Term2Text => Dto.Term2Text;
    public string GeneralText => Dto.GeneralText;
    public string ClassRankText => ClassCouncilIndividualPdfDocument.FormatRank(Dto.ClassRank, Dto.ClassCohortSize, Dto.IsClassTie);
    public string LevelRankText => ClassCouncilIndividualPdfDocument.FormatRank(Dto.LevelRank, Dto.LevelCohortSize, Dto.IsLevelTie);
    public string ClassTieText => Dto.IsClassTie ? "تعادل" : "—";
    public string LevelTieText => Dto.IsLevelTie ? "تعادل" : "—";
    public bool IsTie => Dto.IsClassTie || Dto.IsLevelTie;
    public string TieBadgeText => IsTie ? "تعادل" : string.Empty;
    public string MentionText => Dto.Mention ?? "—";
    public string PassingText => Dto.PassingText ?? "—";
    public string DecisionLabelText => Dto.DecisionLabel ?? "—";
    public string StateLabel => ClassCouncilIndividualPdfDocument.StatusLabel(Dto.DecisionState);
    public string RevisionText => $"#{Dto.Revision}";
    public bool IsApproved => Dto.DecisionState == ClassCouncilDecisionStatus.Approved;
    public bool IsDraft => Dto.DecisionState == ClassCouncilDecisionStatus.Draft;
    public bool IsIncomplete => Dto.IsIncomplete;
    public bool HasStaleInputs => Dto.HasStaleInputs;
    public bool IsEligibleForOfficialDecision => Dto.IsEligibleForOfficialDecision;
    public string MissingSummaryText => Dto.MissingReasons.Count > 0 ? string.Join("؛ ", Dto.MissingReasons) : "مكتمل";
    public string HistorySummaryText => Dto.History.Count == 0
        ? "—"
        : string.Join(" | ", Dto.History.Select(h =>
            $"{h.SchoolYear}: {h.Level}{(h.DecisionLabel is { Length: > 0 } d ? $" ({d})" : string.Empty)}"));
}

public sealed class ClassCouncilViewModel : PageViewModel, IPageActivation
{
    public const string InstitutionalNoticeText =
        "تنبيه مؤسسي: قاموس قرارات مجلس القسم وسياسة فك التعادل (الترتيب التنافسي المعياري 1، 2، 2، 4) وشروط الأهلية السنوية لم تُثبّت مؤسسياً بعد؛ يُسجَّل القرار يدوياً مع إبراز حالات التعادل والنقص.";

    public const string PilotReadOnlyReasonText =
        "وضع القراءة فقط (الخادم التجريبي): معاينة قرارات مجلس القسم متاحة دون تعديل أو اعتماد.";

    private readonly ClassCouncilService _service;
    private readonly IClassCouncilPrintService? _printService;
    private readonly IActorProvider? _actorProvider;
    private readonly IAcademicWriteGuard? _guard;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly ISectionStore? _sectionStore;
    private readonly IStudentRepository? _students;
    private readonly TimeProvider _clock;
    private readonly IClassCouncilOverviewClient? _pilotOverviewClient;
    private readonly PilotSessionState? _pilotSession;
    private readonly bool _ownsPilotOverviewClient;

    private readonly List<ClassCouncilRowViewModel> _allRows = [];
    private ClassCouncilOverviewResponse? _pendingDefaultOverview;
    private IReadOnlyList<ClassCouncilStudentRowDto> _pilotPrintableRows = [];
    private bool? _pilotCanReview;
    private bool? _pilotCanApprove;
    private CancellationTokenSource? _loadCts;
    private int _loadGeneration;

    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string _selectedTermCode = ClassCouncilTermCodes.Term1;
    private string? _selectedSectionCode;
    private string? _referenceDateText;
    private string? _referenceDateLabel;
    private string _searchText = string.Empty;
    private string _selectedStatusFilter = "all";
    private string _selectedPassingFilter = "all";
    private string _selectedDecisionFilter = "all";
    private string? _statusMessage;
    private bool _hasWarning;
    private bool _isReadOnly;
    private string? _readOnlyReason;
    private ClassCouncilRowViewModel? _selectedRow;
    private bool _isReviewDrawerOpen;

    // Review / Override / Revision editor state
    private string _editorDecisionLabel = string.Empty;
    private string? _editorDecisionCode;
    private string? _editorOverrideReason;
    private string? _editorCouncilNote;
    private string? _editorRevisionReason;
    private bool _isRevisionMode;

    // Summary counters
    private int _totalStudents;
    private int _approvedCount;
    private int _draftCount;
    private int _pendingReviewCount;
    private int _incompleteCount;
    private int _tieCount;
    private string _categorySummaryText = "—";
    private string? _conflictBannerText;

    public ClassCouncilViewModel(
        ClassCouncilService service,
        ICommandErrorSink errorSink,
        IClassCouncilPrintService? printService = null,
        IActorProvider? actorProvider = null,
        IAcademicWriteGuard? guard = null,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        ISectionStore? sectionStore = null,
        IStudentRepository? students = null,
        TimeProvider? clock = null,
        IClassCouncilOverviewClient? pilotOverviewClient = null,
        PilotSessionState? pilotSession = null)
        : base(errorSink)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
        _printService = printService;
        _actorProvider = actorProvider;
        _guard = guard;
        _schoolYears = schoolYears;
        _cycles = cycles;
        _sectionStore = sectionStore;
        _students = students;
        _clock = clock ?? TimeProvider.System;
        _pilotSession = pilotSession;
        if (pilotOverviewClient is not null)
        {
            _pilotOverviewClient = pilotOverviewClient;
        }
        else if (pilotSession is { IsPilotMode: true })
        {
            _pilotOverviewClient = new ClassCouncilPilotOverviewClient(pilotSession);
            _ownsPilotOverviewClient = true;
        }

        if (IsPilotWriteBlocked)
        {
            _isReadOnly = true;
            _readOnlyReason = PilotReadOnlyReasonText;
        }

        TermOptions.Add(new ClassCouncilLookupOption(ClassCouncilTermCodes.Term1, "الدورة الأولى", "Semestre 1", ClassCouncilTermCodes.Term1));
        TermOptions.Add(new ClassCouncilLookupOption(ClassCouncilTermCodes.Term2, "الدورة الثانية (السنوية)", "Semestre 2 (Annuel)", ClassCouncilTermCodes.Term2));

        StatusFilterOptions.Add(new ClassCouncilLookupOption("all", "كل الحالات", null, "all"));
        StatusFilterOptions.Add(new ClassCouncilLookupOption("pending", "في الانتظار", null, "pending"));
        StatusFilterOptions.Add(new ClassCouncilLookupOption(ClassCouncilDecisionStatus.Draft, "مسودة مراجعة", null, ClassCouncilDecisionStatus.Draft));
        StatusFilterOptions.Add(new ClassCouncilLookupOption(ClassCouncilDecisionStatus.Approved, "معتمد", null, ClassCouncilDecisionStatus.Approved));
        StatusFilterOptions.Add(new ClassCouncilLookupOption("incomplete", "بيانات ناقصة", null, "incomplete"));

        PassingFilterOptions.Add(new ClassCouncilLookupOption("all", "كل التقديرات", null, "all"));
        PassingFilterOptions.Add(new ClassCouncilLookupOption("passing", "ناجح حسابياً", null, "passing"));
        PassingFilterOptions.Add(new ClassCouncilLookupOption("failing", "غير ناجح حسابياً", null, "failing"));

        DecisionFilterOptions.Add(new ClassCouncilLookupOption("all", "كل القرارات", null, "all"));

        GeneratePreviewCommand = GuardedCommand(LoadPreviewAsync, () => CanLoadPreview);
        OpenReviewCommand = GuardedSyncCommand<ClassCouncilRowViewModel?>(OpenReviewDrawer);
        CloseReviewCommand = GuardedSyncCommand(CloseReviewDrawer);
        SaveReviewCommand = GuardedCommand(SaveDraftReviewAsync, () => CanSaveReview);
        ApproveSelectedCommand = GuardedCommand(ApproveSelectedAsync, () => CanApproveSelected);
        ApproveSectionCommand = GuardedCommand(ApproveSectionAsync, () => CanApproveSection);
        BeginRevisionCommand = GuardedSyncCommand(BeginRevisionMode, () => CanBeginRevision);
        ConfirmRevisionCommand = GuardedCommand(ConfirmRevisionAsync, () => CanConfirmRevision);
        PreviewCollectivePdfCommand = GuardedCommand(PreviewCollectivePdfAsync, () => FilteredRows.Count > 0 && _printService is not null);
        PrintCollectiveCommand = GuardedCommand(PrintCollectiveAsync, () => FilteredRows.Count > 0 && _printService is not null);
        PreviewIndividualPdfCommand = GuardedCommand(PreviewIndividualPdfAsync, () => SelectedRow is not null && _printService is not null);
        PrintIndividualCommand = GuardedCommand(PrintIndividualAsync, () => SelectedRow is not null && _printService is not null);

        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged += OnActiveContextChanged;
        }

        if (_cycles is AppSession appSession)
        {
            appSession.ContextChanged += OnSessionContextChanged;
        }
    }

    public ObservableCollection<ClassCouncilLookupOption> TermOptions { get; } = [];
    public ObservableCollection<ClassCouncilLookupOption> SectionOptions { get; } = [];
    public ObservableCollection<ClassCouncilLookupOption> StatusFilterOptions { get; } = [];
    public ObservableCollection<ClassCouncilLookupOption> PassingFilterOptions { get; } = [];
    public ObservableCollection<ClassCouncilLookupOption> DecisionFilterOptions { get; } = [];
    public ObservableCollection<ClassCouncilRowViewModel> FilteredRows { get; } = [];
    public ObservableCollection<ClassCouncilHistoryEntry> SelectedStudentHistory { get; } = [];
    public ObservableCollection<ClassCouncilInputDiffItem> SelectedStudentDiffs { get; } = [];
    public ObservableCollection<ClassCouncilRevisionDto> SelectedStudentRevisions { get; } = [];

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(SchoolYearBadge));
                OnPropertyChanged(nameof(CanLoadPreview));
                RaiseCommands();
            }
        }
    }

    public string CycleCode
    {
        get => _cycleCode;
        set
        {
            if (SetProperty(ref _cycleCode, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CycleLabel));
                OnPropertyChanged(nameof(CanLoadPreview));
                RaiseCommands();
            }
        }
    }

    public string SchoolYearBadge => string.IsNullOrWhiteSpace(SchoolYear) ? string.Empty : $"سنة البيانات: {SchoolYear}";
    public string CycleLabel => AppSession.GetCycleLabel(CycleCode) ?? "غير محدد";
    public string InstitutionalNotice => _institutionalNotice;
    private readonly string _institutionalNotice = InstitutionalNoticeText;

    public string SelectedTermCode
    {
        get => _selectedTermCode;
        set
        {
            if (SetProperty(ref _selectedTermCode, value))
            {
                OnPropertyChanged(nameof(IsTerm2View));
                OnPropertyChanged(nameof(CanLoadPreview));
                RaiseCommands();
            }
        }
    }

    public bool IsTerm2View => SelectedTermCode == ClassCouncilTermCodes.Term2;

    public string? SelectedSectionCode
    {
        get => _selectedSectionCode;
        set
        {
            if (SetProperty(ref _selectedSectionCode, value))
            {
                OnPropertyChanged(nameof(CanLoadPreview));
                RaiseCommands();
            }
        }
    }

    public string? ReferenceDateText
    {
        get => _referenceDateText;
        set => SetProperty(ref _referenceDateText, value);
    }

    public string? ReferenceDateLabel
    {
        get => _referenceDateLabel;
        private set => SetProperty(ref _referenceDateLabel, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyClientFilters();
            }
        }
    }

    public string SelectedStatusFilter
    {
        get => _selectedStatusFilter;
        set
        {
            if (SetProperty(ref _selectedStatusFilter, value ?? "all"))
            {
                ApplyClientFilters();
            }
        }
    }

    public string SelectedPassingFilter
    {
        get => _selectedPassingFilter;
        set
        {
            if (SetProperty(ref _selectedPassingFilter, value ?? "all"))
            {
                ApplyClientFilters();
            }
        }
    }

    public string SelectedDecisionFilter
    {
        get => _selectedDecisionFilter;
        set
        {
            if (SetProperty(ref _selectedDecisionFilter, value ?? "all"))
            {
                ApplyClientFilters();
            }
        }
    }

    public bool IsEmpty => FilteredRows.Count == 0;

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasWarning
    {
        get => _hasWarning;
        private set => SetProperty(ref _hasWarning, value);
    }

    public string? ConflictBannerText
    {
        get => _conflictBannerText;
        private set => SetProperty(ref _conflictBannerText, value);
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set
        {
            if (SetProperty(ref _isReadOnly, value))
            {
                RaiseCommands();
            }
        }
    }

    public string? ReadOnlyReason
    {
        get => _readOnlyReason;
        private set => SetProperty(ref _readOnlyReason, value);
    }

    public ClassCouncilRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                SyncSelectedRowCollections();
                RaiseCommands();
            }
        }
    }

    public bool IsReviewDrawerOpen
    {
        get => _isReviewDrawerOpen;
        set => SetProperty(ref _isReviewDrawerOpen, value);
    }

    public string EditorDecisionLabel
    {
        get => _editorDecisionLabel;
        set
        {
            if (SetProperty(ref _editorDecisionLabel, value ?? string.Empty))
            {
                RaiseCommands();
            }
        }
    }

    public string? EditorDecisionCode
    {
        get => _editorDecisionCode;
        set => SetProperty(ref _editorDecisionCode, value);
    }

    public string? EditorOverrideReason
    {
        get => _editorOverrideReason;
        set => SetProperty(ref _editorOverrideReason, value);
    }

    public string? EditorCouncilNote
    {
        get => _editorCouncilNote;
        set => SetProperty(ref _editorCouncilNote, value);
    }

    public string? EditorRevisionReason
    {
        get => _editorRevisionReason;
        set
        {
            if (SetProperty(ref _editorRevisionReason, value))
            {
                RaiseCommands();
            }
        }
    }

    public bool IsRevisionMode
    {
        get => _isRevisionMode;
        private set
        {
            if (SetProperty(ref _isRevisionMode, value))
            {
                RaiseCommands();
            }
        }
    }

    public int TotalStudents
    {
        get => _totalStudents;
        private set => SetProperty(ref _totalStudents, value);
    }

    public int ApprovedCount
    {
        get => _approvedCount;
        private set => SetProperty(ref _approvedCount, value);
    }

    public int DraftCount
    {
        get => _draftCount;
        private set => SetProperty(ref _draftCount, value);
    }

    public int PendingReviewCount
    {
        get => _pendingReviewCount;
        private set => SetProperty(ref _pendingReviewCount, value);
    }

    public int IncompleteCount
    {
        get => _incompleteCount;
        private set => SetProperty(ref _incompleteCount, value);
    }

    public int TieCount
    {
        get => _tieCount;
        private set => SetProperty(ref _tieCount, value);
    }

    public string CategorySummaryText
    {
        get => _categorySummaryText;
        private set => SetProperty(ref _categorySummaryText, value);
    }

    public bool IsPilotMode => _pilotOverviewClient is not null || _pilotSession is { IsPilotMode: true };

    private bool IsPilotWriteBlocked => IsPilotMode && _pilotOverviewClient?.SupportsWrites != true;

    public bool CanReviewCapability => IsPilotMode
        ? (_pilotCanReview ?? CheckCapability(() => _actorProvider is null || AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ClassCouncilReview)))
        : CheckCapability(() => _actorProvider is null || AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ClassCouncilReview));

    public bool CanApproveCapability => IsPilotMode
        ? (_pilotCanApprove ?? CheckCapability(() => _actorProvider is null || AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ClassCouncilApprove)))
        : CheckCapability(() => _actorProvider is null || AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ClassCouncilApprove));

    public bool CanLoadPreview =>
        !IsBusy
        && !string.IsNullOrWhiteSpace(SchoolYear)
        && !string.IsNullOrWhiteSpace(CycleCode)
        && ClassCouncilTermCodes.IsValid(SelectedTermCode)
        && !string.IsNullOrWhiteSpace(SelectedSectionCode);

    public bool CanSaveReview =>
        !IsBusy
        && !IsPilotWriteBlocked
        && !IsReadOnly
        && CanReviewCapability
        && SelectedRow is not null
        && !SelectedRow.IsApproved
        && !string.IsNullOrWhiteSpace(EditorDecisionLabel);

    public bool CanApproveSelected =>
        !IsBusy
        && !IsPilotWriteBlocked
        && !IsReadOnly
        && CanApproveCapability
        && SelectedRow is not null
        && !SelectedRow.IsApproved
        && SelectedRow.IsEligibleForOfficialDecision
        && (!string.IsNullOrWhiteSpace(EditorDecisionLabel) || !string.IsNullOrWhiteSpace(SelectedRow.Dto.DecisionLabel));

    public bool CanApproveSection =>
        !IsBusy
        && !IsPilotWriteBlocked
        && !IsReadOnly
        && CanApproveCapability
        && _allRows.Any(r => !r.IsApproved && r.IsEligibleForOfficialDecision && !string.IsNullOrWhiteSpace(r.Dto.DecisionLabel));

    public bool CanBeginRevision =>
        !IsBusy
        && !IsPilotWriteBlocked
        && !IsReadOnly
        && CanApproveCapability
        && SelectedRow is not null
        && SelectedRow.IsApproved
        && !IsRevisionMode;

    public bool CanConfirmRevision =>
        !IsBusy
        && !IsPilotWriteBlocked
        && !IsReadOnly
        && CanApproveCapability
        && SelectedRow is not null
        && SelectedRow.IsApproved
        && IsRevisionMode
        && !string.IsNullOrWhiteSpace(EditorDecisionLabel)
        && !string.IsNullOrWhiteSpace(EditorRevisionReason);

    public IAsyncRelayCommand GeneratePreviewCommand { get; }
    public IRelayCommand<ClassCouncilRowViewModel?> OpenReviewCommand { get; }
    public IRelayCommand CloseReviewCommand { get; }
    public IAsyncRelayCommand SaveReviewCommand { get; }
    public IAsyncRelayCommand ApproveSelectedCommand { get; }
    public IAsyncRelayCommand ApproveSectionCommand { get; }
    public IRelayCommand BeginRevisionCommand { get; }
    public IAsyncRelayCommand ConfirmRevisionCommand { get; }
    public IAsyncRelayCommand PreviewCollectivePdfCommand { get; }
    public IAsyncRelayCommand PrintCollectiveCommand { get; }
    public IAsyncRelayCommand PreviewIndividualPdfCommand { get; }
    public IAsyncRelayCommand PrintIndividualCommand { get; }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (_cycles is not null)
        {
            CycleCode = await _cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await RefreshSectionOptionsAsync(ct).ConfigureAwait(true);
        EvaluateWriteAccess();
        if (CanLoadPreview)
        {
            await LoadPreviewAsync(ct).ConfigureAwait(true);
        }
    }

    public async Task RefreshSectionOptionsAsync(CancellationToken ct = default)
    {
        if (IsPilotMode)
        {
            _pendingDefaultOverview = null;
            SectionOptions.Clear();

            if (!string.IsNullOrWhiteSpace(SchoolYear) && !string.IsNullOrWhiteSpace(CycleCode) && _pilotOverviewClient is not null)
            {
                ClassCouncilOverviewScopeResponse scope = await _pilotOverviewClient
                    .GetScopeAsync(SchoolYear, ct)
                    .ConfigureAwait(true);

                EnsurePilotScopeMatches(scope.CycleCode, scope.SchoolYear);
                _pilotCanReview = scope.CanReview;
                _pilotCanApprove = scope.CanApprove;
                OnPropertyChanged(nameof(CanReviewCapability));
                OnPropertyChanged(nameof(CanApproveCapability));

                foreach (ClassCouncilSectionOptionDto option in scope.Sections)
                {
                    SectionOptions.Add(new ClassCouncilLookupOption(option.Code, option.LabelAr, option.LabelFr, option.Code));
                }

                if (!string.IsNullOrWhiteSpace(SelectedSectionCode)
                    && !SectionOptions.Any(o => string.Equals(o.Value, SelectedSectionCode, StringComparison.OrdinalIgnoreCase)))
                {
                    SelectedSectionCode = null;
                }

                if (string.IsNullOrWhiteSpace(SelectedSectionCode) && SectionOptions.Count > 0)
                {
                    SelectedSectionCode = SectionOptions[0].Value;
                }

                _pendingDefaultOverview = scope.DefaultOverview;
            }

            EvaluateWriteAccess();
            RaiseCommands();
            return;
        }

        var sections = new Dictionary<string, ClassCouncilLookupOption>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(SchoolYear) && !string.IsNullOrWhiteSpace(CycleCode))
        {
            if (_sectionStore is not null)
            {
                var rows = await _sectionStore.ListActiveByYearAndCycleAsync(SchoolYear, CycleCode, ct).ConfigureAwait(true);
                foreach (var row in rows)
                {
                    string code = row.SectionCode.Trim();
                    if (code.Length == 0)
                    {
                        continue;
                    }

                    string label = string.IsNullOrWhiteSpace(row.RawName) ? code : row.RawName.Trim();
                    sections[code] = new ClassCouncilLookupOption(code, label, label, code);
                }
            }

            if (_students is not null)
            {
                var studentRows = await _students.ListByYearAsync(SchoolYear, CycleCode, ct).ConfigureAwait(true);
                foreach (var s in studentRows)
                {
                    string code = s.Section?.Trim() ?? string.Empty;
                    if (code.Length > 0)
                    {
                        sections.TryAdd(code, new ClassCouncilLookupOption(code, code, null, code));
                    }
                }
            }
        }

        SectionOptions.Clear();
        foreach (ClassCouncilLookupOption option in sections.Values
                     .OrderBy(o => o.LabelAr, StringComparer.OrdinalIgnoreCase))
        {
            SectionOptions.Add(option);
        }

        if (string.IsNullOrWhiteSpace(SelectedSectionCode) && SectionOptions.Count > 0)
        {
            SelectedSectionCode = SectionOptions[0].Value;
        }
    }

    public Task LoadPreviewAsync(CancellationToken ct = default) => LoadPreviewCoreAsync(ct);

    private async Task<bool> LoadPreviewCoreAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(SchoolYear)
            || string.IsNullOrWhiteSpace(CycleCode)
            || !ClassCouncilTermCodes.IsValid(SelectedTermCode)
            || string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            StatusMessage = "يرجى اختيار السنة والسلك والدورة والقسم قبل تحميل مجلس القسم.";
            HasWarning = true;
            return false;
        }

        int generation = ++_loadGeneration;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = _loadCts.Token;

        using IDisposable busy = BeginBusy();
        try
        {
            EvaluateWriteAccess();
            ConflictBannerText = null;

            ClassCouncilLoadResult result;
            IReadOnlyList<ClassCouncilStudentRowDto> pilotPrintable = [];
            if (IsPilotMode)
            {
                if (_pilotOverviewClient is null)
                {
                    throw new InvalidOperationException("Pilot class council overview client is not configured.");
                }

                ClassCouncilOverviewResponse overview;
                if (TryConsumePendingDefaultOverview(out ClassCouncilOverviewResponse? cached))
                {
                    overview = cached!;
                }
                else
                {
                    overview = await _pilotOverviewClient.GetOverviewAsync(
                        SchoolYear,
                        SelectedTermCode,
                        SelectedSectionCode!,
                        ReferenceDateText,
                        loadToken).ConfigureAwait(true);
                }

                if (generation != _loadGeneration)
                {
                    return false;
                }

                EnsurePilotScopeMatches(overview.CycleCode, overview.SchoolYear);
                _pilotCanReview = overview.CanReview;
                _pilotCanApprove = overview.CanApprove;
                OnPropertyChanged(nameof(CanReviewCapability));
                OnPropertyChanged(nameof(CanApproveCapability));

                result = overview.Result;
                pilotPrintable = overview.PrintableRows;
            }
            else
            {
                DateOnly? parsedRefDate = CalculationReferenceDate.TryParseDate(ReferenceDateText);
                result = await _service.LoadSectionCouncilAsync(
                    SchoolYear,
                    SelectedTermCode,
                    SelectedSectionCode,
                    parsedRefDate,
                    ReferenceDateText,
                    loadToken).ConfigureAwait(true);
            }

            if (generation != _loadGeneration)
            {
                return false;
            }

            _pilotPrintableRows = pilotPrintable;

            if (result.IsInvalidReferenceDate)
            {
                _allRows.Clear();
                FilteredRows.Clear();
                ReferenceDateLabel = "تاريخ غير صالح";
                StatusMessage = "تاريخ الحساب المرجعي غير صالح؛ أدخل تاريخاً صحيحاً أو اتركه فارغاً.";
                HasWarning = true;
                UpdateSummary(null);
                OnPropertyChanged(nameof(IsEmpty));
                return false;
            }

            ReferenceDateLabel = result.ReferenceDateLabel;
            _allRows.Clear();
            foreach (ClassCouncilStudentRowDto dto in result.Rows)
            {
                _allRows.Add(new ClassCouncilRowViewModel(dto));
            }

            RebuildDecisionFilterOptions();
            ApplyClientFilters();
            UpdateSummary(result.Summary);

            int staleCount = _allRows.Count(r => r.HasStaleInputs);
            if (staleCount > 0)
            {
                ConflictBannerText = $"تنبيه: تغيرت مدخلات الحساب أو الترتيب (النقط أو الترتيب أو القواعد أو تاريخ المرجعية) لـ {staleCount} تلميذ(ة) منذ المعاينة/المراجعة السابقة. راجع الفروق قبل الاعتماد.";
            }

            if (result.Rows.Count == 0)
            {
                StatusMessage = "لا يوجد تلاميذ مسجلون في هذا القسم لهذه السنة الدراسية.";
                HasWarning = true;
            }
            else if (!result.RulesAvailable || !result.PolicyAvailable || result.IsHistoricalDefault)
            {
                StatusMessage = result.IsHistoricalDefault
                    ? $"تم تحميل {result.Rows.Count} تلميذ(ة) (معاينة تاريخية — الاعتماد الرسمي يتطلب تحديد تاريخ حساب صريح)."
                    : $"تم تحميل {result.Rows.Count} تلميذ(ة) — قواعد الحساب غير متوفرة.";
                HasWarning = true;
            }
            else
            {
                StatusMessage = $"تم تحميل {result.Rows.Count} تلميذ(ة) في قسم {SelectedSectionCode}.";
                HasWarning = result.Summary.IncompleteCount > 0 || staleCount > 0;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            RaiseCommands();
        }
    }

    private void OpenReviewDrawer(ClassCouncilRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        SelectedRow = row;
        IsRevisionMode = false;
        EditorDecisionLabel = row.Dto.DecisionLabel ?? string.Empty;
        EditorDecisionCode = row.Dto.DecisionCode;
        EditorOverrideReason = row.Dto.OverrideReason;
        EditorCouncilNote = row.Dto.CouncilNote;
        EditorRevisionReason = null;
        IsReviewDrawerOpen = true;
    }

    private void CloseReviewDrawer()
    {
        IsReviewDrawerOpen = false;
        IsRevisionMode = false;
    }

    private void BeginRevisionMode()
    {
        if (IsPilotWriteBlocked || IsReadOnly || SelectedRow is null || !SelectedRow.IsApproved)
        {
            return;
        }

        IsRevisionMode = true;
        EditorDecisionLabel = SelectedRow.Dto.DecisionLabel ?? string.Empty;
        EditorDecisionCode = SelectedRow.Dto.DecisionCode;
        EditorOverrideReason = SelectedRow.Dto.OverrideReason;
        EditorCouncilNote = SelectedRow.Dto.CouncilNote;
        EditorRevisionReason = string.Empty;
    }

    private async Task SaveDraftReviewAsync(CancellationToken ct)
    {
        if (IsPilotWriteBlocked)
        {
            DenyPilotWrite();
            return;
        }

        if (SelectedRow is null || string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            SaveClassCouncilReviewRequest request = new(
                SchoolYear,
                SelectedTermCode,
                SelectedSectionCode,
                SelectedRow.StudentCode,
                EditorDecisionCode,
                EditorDecisionLabel,
                EditorOverrideReason,
                EditorCouncilNote,
                CalculationReferenceDate.TryParseDate(ReferenceDateText),
                ReferenceDateText);

            if (IsPilotMode && _pilotOverviewClient is not null)
            {
                await _pilotOverviewClient.SaveDraftReviewAsync(request, ct).ConfigureAwait(true);
            }
            else
            {
                await _service.SaveDraftReviewAsync(request, ct).ConfigureAwait(true);
            }

            StatusMessage = $"تم حفظ مراجعة قرار مجلس القسم للتلميذ(ة) {SelectedRow.StudentName}.";
            HasWarning = false;
            IsReviewDrawerOpen = false;
            await LoadPreviewAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = DescribeError(ex).Message;
            HasWarning = true;
        }
        finally
        {
            RaiseCommands();
        }
    }

    private async Task ApproveSelectedAsync(CancellationToken ct)
    {
        if (SelectedRow is null || string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            return;
        }

        string? label = !string.IsNullOrWhiteSpace(EditorDecisionLabel)
            ? EditorDecisionLabel.Trim()
            : SelectedRow.Dto.DecisionLabel;

        await ApproveInputsAsync(
        [
            new ApproveClassCouncilStudentInput(
                SelectedRow.StudentCode,
                SelectedRow.Dto.LiveInputSnapshotHash,
                EditorDecisionCode ?? SelectedRow.Dto.DecisionCode,
                label,
                EditorOverrideReason ?? SelectedRow.Dto.OverrideReason,
                EditorCouncilNote ?? SelectedRow.Dto.CouncilNote),
        ], ct).ConfigureAwait(true);
    }

    private async Task ApproveSectionAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            return;
        }

        List<ApproveClassCouncilStudentInput> inputs = _allRows
            .Where(r => !r.IsApproved && r.IsEligibleForOfficialDecision && !string.IsNullOrWhiteSpace(r.Dto.DecisionLabel))
            .Select(r => new ApproveClassCouncilStudentInput(
                r.StudentCode,
                r.Dto.LiveInputSnapshotHash,
                r.Dto.DecisionCode,
                r.Dto.DecisionLabel,
                r.Dto.OverrideReason,
                r.Dto.CouncilNote))
            .ToList();

        if (inputs.Count == 0)
        {
            StatusMessage = "لا توجد قرارات مراجَعة مكتملة وجاهزة للاعتماد في هذا القسم.";
            HasWarning = true;
            return;
        }

        await ApproveInputsAsync(inputs, ct).ConfigureAwait(true);
    }

    private async Task ApproveInputsAsync(
        IReadOnlyList<ApproveClassCouncilStudentInput> inputs,
        CancellationToken ct)
    {
        if (IsPilotWriteBlocked)
        {
            DenyPilotWrite();
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            ApproveClassCouncilRequest request = new(
                SchoolYear,
                SelectedTermCode,
                SelectedSectionCode,
                inputs,
                CalculationReferenceDate.TryParseDate(ReferenceDateText),
                ReferenceDateText);
            ApproveClassCouncilResult result = IsPilotMode && _pilotOverviewClient is not null
                ? await _pilotOverviewClient.ApproveDecisionsAsync(request, ct).ConfigureAwait(true)
                : await _service.ApproveDecisionsAsync(request, ct).ConfigureAwait(true);

            if (!result.Succeeded)
            {
                if (result.Conflicts.Count > 0)
                {
                    ClassCouncilApprovalConflict first = result.Conflicts[0];
                    string diffDetail = string.Join("، ", first.Diffs.Select(d => $"{d.FieldLabel}: ({d.SavedValue} ← {d.CurrentValue})"));
                    string conflictMessage = $"تعارض نتائج لـ {result.Conflicts.Count} تلميذ(ة) — مثال ({first.StudentName}): {diffDetail}. تم تحديث المعاينة؛ راجع الفروق قبل إعادة الاعتماد.";
                    if (await LoadPreviewCoreAsync(ct).ConfigureAwait(true))
                    {
                        ConflictBannerText = conflictMessage;
                        StatusMessage = conflictMessage;
                        HasWarning = true;
                    }
                    return;
                }

                StatusMessage = string.Join("؛ ", result.BlockedReasons);
                HasWarning = true;
                return;
            }

            StatusMessage = $"تم اعتماد {result.ApprovedCount} قرار(ات) بشكل غير قابل للتغيير.";
            HasWarning = false;
            IsReviewDrawerOpen = false;
            await LoadPreviewAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = DescribeError(ex).Message;
            HasWarning = true;
        }
        finally
        {
            RaiseCommands();
        }
    }

    private async Task ConfirmRevisionAsync(CancellationToken ct)
    {
        if (IsPilotWriteBlocked)
        {
            DenyPilotWrite();
            return;
        }

        if (SelectedRow is null || string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            ReviseClassCouncilDecisionRequest request = new(
                SchoolYear,
                SelectedTermCode,
                SelectedSectionCode,
                SelectedRow.StudentCode,
                EditorDecisionCode,
                EditorDecisionLabel,
                EditorOverrideReason,
                EditorCouncilNote,
                EditorRevisionReason ?? string.Empty,
                SelectedRow.Dto.LiveInputSnapshotHash,
                CalculationReferenceDate.TryParseDate(ReferenceDateText),
                ReferenceDateText);
            ClassCouncilDecision revised = IsPilotMode && _pilotOverviewClient is not null
                ? await _pilotOverviewClient.CreateRevisionAsync(request, ct).ConfigureAwait(true)
                : await _service.CreateRevisionAsync(request, ct).ConfigureAwait(true);

            StatusMessage = $"تم إنشاء مراجعة موثقة (#{revised.Revision}) لقرار التلميذ(ة) {SelectedRow.StudentName}.";
            HasWarning = false;
            IsRevisionMode = false;
            IsReviewDrawerOpen = false;
            await LoadPreviewAsync(ct).ConfigureAwait(true);
        }
        catch (BusinessRuleException ex) when (string.Equals(
            ex.Code,
            ClassCouncilService.RevisionStaleInputsErrorCode,
            StringComparison.Ordinal))
        {
            string conflictMessage = DescribeError(ex).Message;
            if (await LoadPreviewCoreAsync(ct).ConfigureAwait(true))
            {
                ConflictBannerText = conflictMessage;
                StatusMessage = conflictMessage;
                HasWarning = true;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = DescribeError(ex).Message;
            HasWarning = true;
        }
        finally
        {
            RaiseCommands();
        }
    }

    private async Task PreviewCollectivePdfAsync(CancellationToken ct)
    {
        if (_printService is null || FilteredRows.Count == 0)
        {
            return;
        }

        ClassCouncilCollectivePrintRequest req = await BuildCollectivePrintRequestAsync(ct).ConfigureAwait(true);
        await _printService.PreviewCollectivePdfAsync(req, ct).ConfigureAwait(true);
    }

    private async Task PrintCollectiveAsync(CancellationToken ct)
    {
        if (_printService is null || FilteredRows.Count == 0)
        {
            return;
        }

        ClassCouncilCollectivePrintRequest req = await BuildCollectivePrintRequestAsync(ct).ConfigureAwait(true);
        await _printService.PrintCollectiveAsync(req, ct).ConfigureAwait(true);
    }

    private async Task PreviewIndividualPdfAsync(CancellationToken ct)
    {
        if (_printService is null || SelectedRow is null)
        {
            return;
        }

        ClassCouncilIndividualPrintRequest req = await BuildIndividualPrintRequestAsync(SelectedRow, ct).ConfigureAwait(true);
        await _printService.PreviewIndividualPdfAsync(req, ct).ConfigureAwait(true);
    }

    private async Task PrintIndividualAsync(CancellationToken ct)
    {
        if (_printService is null || SelectedRow is null)
        {
            return;
        }

        ClassCouncilIndividualPrintRequest req = await BuildIndividualPrintRequestAsync(SelectedRow, ct).ConfigureAwait(true);
        await _printService.PrintIndividualAsync(req, ct).ConfigureAwait(true);
    }

    private async Task<ClassCouncilCollectivePrintRequest> BuildCollectivePrintRequestAsync(CancellationToken ct)
    {
        IReadOnlyList<ClassCouncilStudentRowDto> printable;
        if (IsPilotMode)
        {
            Dictionary<string, ClassCouncilStudentRowDto> byCode = _pilotPrintableRows
                .ToDictionary(r => r.StudentCode, StringComparer.OrdinalIgnoreCase);
            printable = FilteredRows
                .Select(r => byCode.TryGetValue(r.StudentCode, out ClassCouncilStudentRowDto? snap) ? snap : r.Dto)
                .ToList();
        }
        else
        {
            printable = await _service.GetPrintableRowsAsync(
                SchoolYear,
                SelectedTermCode,
                SelectedSectionCode,
                FilteredRows.Select(r => r.Dto).ToList(),
                ct).ConfigureAwait(true);
        }

        bool anyDraft = printable.Any(r => r.DecisionState != ClassCouncilDecisionStatus.Approved);
        List<ClassCouncilDecisionCategoryCount> counts = printable
            .Where(r => !string.IsNullOrWhiteSpace(r.DecisionLabel))
            .GroupBy(r => r.DecisionLabel!, StringComparer.Ordinal)
            .Select(g => new ClassCouncilDecisionCategoryCount(g.Key, g.Count()))
            .OrderByDescending(c => c.Count)
            .ToList();

        return new ClassCouncilCollectivePrintRequest(
            SchoolYear,
            CycleLabel,
            SelectedTermCode,
            SelectedSectionCode ?? string.Empty,
            printable,
            counts,
            _clock.GetUtcNow(),
            IsDraft: anyDraft);
    }

    private async Task<ClassCouncilIndividualPrintRequest> BuildIndividualPrintRequestAsync(
        ClassCouncilRowViewModel row,
        CancellationToken ct)
    {
        ClassCouncilStudentRowDto target;
        if (IsPilotMode)
        {
            target = _pilotPrintableRows.FirstOrDefault(r =>
                string.Equals(r.StudentCode, row.StudentCode, StringComparison.OrdinalIgnoreCase)) ?? row.Dto;
        }
        else
        {
            IReadOnlyList<ClassCouncilStudentRowDto> printable = await _service.GetPrintableRowsAsync(
                SchoolYear,
                SelectedTermCode,
                SelectedSectionCode,
                [row.Dto],
                ct).ConfigureAwait(true);
            target = printable[0];
        }

        return new ClassCouncilIndividualPrintRequest(
            SchoolYear,
            CycleLabel,
            SelectedTermCode,
            target,
            _clock.GetUtcNow(),
            IsDraft: target.DecisionState != ClassCouncilDecisionStatus.Approved);
    }

    private void ApplyClientFilters()
    {
        string search = SearchText.Trim();
        string selectedCode = SelectedRow?.StudentCode ?? string.Empty;

        FilteredRows.Clear();
        foreach (ClassCouncilRowViewModel row in _allRows)
        {
            if (search.Length > 0
                && !row.StudentCode.Contains(search, StringComparison.OrdinalIgnoreCase)
                && !row.StudentName.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (SelectedStatusFilter != "all")
            {
                bool matchesStatus = SelectedStatusFilter switch
                {
                    "incomplete" => row.IsIncomplete,
                    _ => string.Equals(row.Dto.DecisionState, SelectedStatusFilter, StringComparison.OrdinalIgnoreCase),
                };
                if (!matchesStatus)
                {
                    continue;
                }
            }

            if (SelectedPassingFilter != "all")
            {
                bool matchesPassing = SelectedPassingFilter switch
                {
                    "passing" => string.Equals(row.Dto.PassingText, "ناجح", StringComparison.Ordinal),
                    "failing" => string.Equals(row.Dto.PassingText, "غير ناجح", StringComparison.Ordinal),
                    _ => true,
                };
                if (!matchesPassing)
                {
                    continue;
                }
            }

            if (SelectedDecisionFilter != "all"
                && !string.Equals(row.Dto.DecisionLabel ?? string.Empty, SelectedDecisionFilter, StringComparison.Ordinal))
            {
                continue;
            }

            FilteredRows.Add(row);
        }

        if (selectedCode.Length > 0)
        {
            SelectedRow = FilteredRows.FirstOrDefault(r =>
                string.Equals(r.StudentCode, selectedCode, StringComparison.OrdinalIgnoreCase));
        }

        OnPropertyChanged(nameof(IsEmpty));
        RaiseCommands();
    }

    private void RebuildDecisionFilterOptions()
    {
        string previous = SelectedDecisionFilter;
        DecisionFilterOptions.Clear();
        DecisionFilterOptions.Add(new ClassCouncilLookupOption("all", "كل القرارات", null, "all"));

        foreach (string label in _allRows
            .Select(r => r.Dto.DecisionLabel)
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(l => l, StringComparer.Ordinal)!)
        {
            DecisionFilterOptions.Add(new ClassCouncilLookupOption(label!, label!, null, label!));
        }

        SelectedDecisionFilter = DecisionFilterOptions.Any(o => o.Value == previous) ? previous : "all";
    }

    private void UpdateSummary(ClassCouncilSectionSummaryDto? summary)
    {
        if (summary is null)
        {
            TotalStudents = 0;
            ApprovedCount = 0;
            DraftCount = 0;
            PendingReviewCount = 0;
            IncompleteCount = 0;
            TieCount = 0;
            CategorySummaryText = "—";
            return;
        }

        TotalStudents = summary.TotalStudents;
        ApprovedCount = summary.ApprovedCount;
        DraftCount = summary.DraftCount;
        PendingReviewCount = summary.PendingReviewCount;
        IncompleteCount = summary.IncompleteCount;
        TieCount = Math.Max(summary.ClassTieCount, summary.LevelTieCount);
        CategorySummaryText = summary.CategoryCounts.Count == 0
            ? "لا توجد قرارات مسجلة بعد"
            : string.Join("  |  ", summary.CategoryCounts.Select(c => $"{c.DecisionLabel}: {c.Count}"));
    }

    private void SyncSelectedRowCollections()
    {
        SelectedStudentHistory.Clear();
        SelectedStudentDiffs.Clear();
        SelectedStudentRevisions.Clear();

        if (SelectedRow is null)
        {
            return;
        }

        foreach (ClassCouncilHistoryEntry h in SelectedRow.Dto.History)
        {
            SelectedStudentHistory.Add(h);
        }

        foreach (ClassCouncilInputDiffItem d in SelectedRow.Dto.InputDiffs)
        {
            SelectedStudentDiffs.Add(d);
        }

        foreach (ClassCouncilRevisionDto r in SelectedRow.Dto.RevisionHistory)
        {
            SelectedStudentRevisions.Add(r);
        }
    }

    private void EvaluateWriteAccess()
    {
        if (IsPilotWriteBlocked)
        {
            IsReadOnly = true;
            ReadOnlyReason = PilotReadOnlyReasonText;
            return;
        }

        if (_guard is null || string.IsNullOrWhiteSpace(SchoolYear))
        {
            IsReadOnly = false;
            ReadOnlyReason = null;
            return;
        }

        AcademicWriteDecision decision = _guard.Evaluate(new AcademicWriteIntent(
            Capability.ClassCouncilReview,
            SchoolYear,
            Section: SelectedSectionCode,
            TermCode: SelectedTermCode));

        IsReadOnly = decision.IsRefused;
        ReadOnlyReason = decision.Reason;
    }

    private static bool CheckCapability(Func<bool> predicate)
    {
        try
        {
            return predicate();
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }

    private void RaiseCommands()
    {
        OnPropertyChanged(nameof(CanLoadPreview));
        OnPropertyChanged(nameof(CanSaveReview));
        OnPropertyChanged(nameof(CanApproveSelected));
        OnPropertyChanged(nameof(CanApproveSection));
        OnPropertyChanged(nameof(CanBeginRevision));
        OnPropertyChanged(nameof(CanConfirmRevision));
        GeneratePreviewCommand.NotifyCanExecuteChanged();
        SaveReviewCommand.NotifyCanExecuteChanged();
        ApproveSelectedCommand.NotifyCanExecuteChanged();
        ApproveSectionCommand.NotifyCanExecuteChanged();
        BeginRevisionCommand.NotifyCanExecuteChanged();
        ConfirmRevisionCommand.NotifyCanExecuteChanged();
        PreviewCollectivePdfCommand.NotifyCanExecuteChanged();
        PrintCollectiveCommand.NotifyCanExecuteChanged();
        PreviewIndividualPdfCommand.NotifyCanExecuteChanged();
        PrintIndividualCommand.NotifyCanExecuteChanged();
    }

    private void OnSessionContextChanged() => OnActiveContextChanged(string.Empty);

    private void OnActiveContextChanged(string _)
    {
        _loadGeneration++;
        _loadCts?.Cancel();
        _pendingDefaultOverview = null;
        _pilotPrintableRows = [];
        _pilotCanReview = null;
        _pilotCanApprove = null;
        _allRows.Clear();
        FilteredRows.Clear();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private bool TryConsumePendingDefaultOverview(out ClassCouncilOverviewResponse? overview)
    {
        ClassCouncilOverviewResponse? candidate = _pendingDefaultOverview;
        _pendingDefaultOverview = null;
        if (candidate is null
            || !string.IsNullOrWhiteSpace(ReferenceDateText)
            || !string.Equals(candidate.SchoolYear, SchoolYear.Trim(), StringComparison.Ordinal)
            || !string.Equals(candidate.CycleCode, CycleCode.Trim(), StringComparison.Ordinal)
            || !string.Equals(candidate.TermCode, SelectedTermCode, StringComparison.Ordinal)
            || !string.Equals(candidate.SectionCode, SelectedSectionCode?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            overview = null;
            return false;
        }

        overview = candidate;
        return true;
    }

    private void EnsurePilotScopeMatches(string responseCycleCode, string responseSchoolYear)
    {
        if (!string.Equals(responseCycleCode, CycleCode.Trim(), StringComparison.Ordinal)
            || !string.Equals(responseSchoolYear, SchoolYear.Trim(), StringComparison.Ordinal))
        {
            throw new BusinessRuleException("نطاق السلك التعليمي أو سنة الجلسة المستلم من الخادم لا يطابق السياق النشط.");
        }
    }

    private void DenyPilotWrite()
    {
        StatusMessage = DescribeError(new BusinessRuleException(
            "هذه العملية غير مدعومة في الوضع التجريبي للخادم المركزي، وتم منع الكتابة المحلية لحماية اتساق البيانات.",
            "PILOT_WRITE_NOT_SUPPORTED")).Message;
        HasWarning = true;
        RaiseCommands();
    }

    public override void Dispose()
    {
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged -= OnActiveContextChanged;
        }

        if (_cycles is AppSession appSession)
        {
            appSession.ContextChanged -= OnSessionContextChanged;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        if (_ownsPilotOverviewClient && _pilotOverviewClient is IDisposable disposableClient)
        {
            disposableClient.Dispose();
        }

        base.Dispose();
    }
}
