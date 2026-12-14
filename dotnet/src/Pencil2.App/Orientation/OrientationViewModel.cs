using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Orientation.Documents;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;

namespace Pencil2.App.Orientation;

public sealed record OrientationFilterOption<T>(T Value, string Label);

public sealed class OrientationRowViewModel
{
    public OrientationRowViewModel(
        OrientationCaseDto source,
        IReadOnlyDictionary<string, string> streamLabels)
    {
        Source = source;
        Choice1Display = OrientationDocumentSnapshot.FormatChoice(source.Choice1, source.Choice1Institution, streamLabels);
        Choice2Display = OrientationDocumentSnapshot.FormatChoice(source.Choice2, source.Choice2Institution, streamLabels);
        Choice3Display = OrientationDocumentSnapshot.FormatChoice(source.Choice3, source.Choice3Institution, streamLabels);
        OriginStreamDisplay = OrientationDocumentSnapshot.FormatStream(source.OriginStream, streamLabels);
        AssignedStreamDisplay = OrientationDocumentSnapshot.FormatStream(source.AssignedStream, streamLabels);
        StatusLabel = OrientationDecisionStatusCodes.ToArabicLabel(source.DecisionStatus);
        CouncilBadge = string.IsNullOrWhiteSpace(source.CouncilDecisionLabel)
            ? "—"
            : source.CouncilDecisionLabel!;
    }

    public OrientationCaseDto Source { get; }
    public string StudentCode => Source.StudentCode;
    public string FullName => Source.FullName;
    public string Section => string.IsNullOrWhiteSpace(Source.Section) ? "—" : Source.Section!;
    public string OriginStreamDisplay { get; }
    public string Choice1Display { get; }
    public string Choice2Display { get; }
    public string Choice3Display { get; }
    public string AssignedStreamDisplay { get; }
    public string ReceivingInstitution => string.IsNullOrWhiteSpace(Source.ReceivingInstitution) ? "—" : Source.ReceivingInstitution!;
    public string StatusLabel { get; }
    public OrientationDecisionStatus DecisionStatus => Source.DecisionStatus;
    public bool DiffersFromChoices => Source.DiffersFromChoices;
    public bool IsTransferred => Source.IsTransferred;
    public string DeviationReason => string.IsNullOrWhiteSpace(Source.DeviationReason) ? "—" : Source.DeviationReason!;
    public string CouncilBadge { get; }
    public string TransferredLabel => Source.IsTransferred ? "نعم" : "لا";
    public string DiffersLabel => Source.DiffersFromChoices ? "يختلف عن الرغبة 1" : "مطابق";
}

public sealed class OrientationViewModel : PageViewModel, IPageActivation
{
    private readonly OrientationService _service;
    private readonly IOrientationExcelExporter _excelExporter;
    private readonly IDocumentOutputService _documentOutput;
    private readonly IOrientationPrintService _printService;
    private readonly ISchoolIdentityStore _identityStore;
    private readonly IActorProvider _actorProvider;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly IUserPrompts _prompts;
    private readonly IMessageService? _messages;
    private readonly TimeProvider _clock;
    private readonly PilotSessionState? _pilotSession;
    private readonly IPilotOrientationScreenGateway? _pilotGateway;

    private const string ServerReadOnlyBannerMessage =
        "وضع القراءة فقط عبر الخادم المركزي: عرض قرارات التوجيه وتصديرها متاح فقط، وتعديل الرغبات أو اعتماد القرارات غير مدعوم حالياً.";
    private const string ServerReadOnlyWriteMessage =
        "هذه العملية غير مدعومة في الوضع التجريبي للخادم المركزي، وتم منع الوصول إلى قاعدة البيانات المحلية.";

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _saveChoicesCommand;
    private readonly IAsyncRelayCommand _approveDecisionCommand;
    private readonly IAsyncRelayCommand _reopenDecisionCommand;
    private readonly IAsyncRelayCommand _pdfPreviewCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand _exportExcelCommand;

    private IReadOnlyList<OrientationCaseDto> _allCases = [];
    private IReadOnlyList<OrientationCaseDto> _filteredCases = [];
    private OrientationKpiSummary _summary = new(0, 0, 0, 0, 0, 0, [], []);
    private Dictionary<string, string> _streamLabels = new(StringComparer.OrdinalIgnoreCase);

    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string _cycleLabel = string.Empty;
    private string _currentSchoolName = string.Empty;

    private string _searchText = string.Empty;
    private string _selectedSection = string.Empty;
    private string _selectedFinalStream = string.Empty;
    private string _selectedReceivingInstitution = string.Empty;
    private OrientationDecisionStatus? _selectedStatus;
    private bool _transferredOnly;
    private OrientationExportGroupMode _exportGroupMode = OrientationExportGroupMode.FilteredList;
    private bool _showSeal = true;

    private bool _hasLoaded;
    private bool _hasError;
    private string _errorMessage = string.Empty;
    private bool _canEditChoices;
    private bool _canApproveDecision;
    private string _readOnlyBannerText = string.Empty;

    private OrientationRowViewModel? _selectedRow;
    private bool _isEditorOpen;
    private bool _suppressEditorDirty;
    private string _editOriginStream = string.Empty;
    private string _editChoice1Stream = string.Empty;
    private string _editChoice1Institution = string.Empty;
    private string _editChoice2Stream = string.Empty;
    private string _editChoice2Institution = string.Empty;
    private string _editChoice3Stream = string.Empty;
    private string _editChoice3Institution = string.Empty;
    private string _editAssignedStream = string.Empty;
    private string _editReceivingInstitution = string.Empty;
    private string _editDeviationReason = string.Empty;
    private string _editNotes = string.Empty;
    private string _editReopenReason = string.Empty;
    private string _editorErrorMessage = string.Empty;

    public OrientationViewModel(
        OrientationService service,
        IOrientationExcelExporter excelExporter,
        IDocumentOutputService documentOutput,
        IOrientationPrintService printService,
        ISchoolIdentityStore identityStore,
        IActorProvider actorProvider,
        ISchoolYearProvider schoolYears,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        TimeProvider? clock = null,
        IMessageService? messages = null,
        PilotSessionState? pilotSession = null,
        IPilotOrientationScreenGateway? pilotGateway = null)
        : base(errors)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _excelExporter = excelExporter ?? throw new ArgumentNullException(nameof(excelExporter));
        _documentOutput = documentOutput ?? throw new ArgumentNullException(nameof(documentOutput));
        _printService = printService ?? throw new ArgumentNullException(nameof(printService));
        _identityStore = identityStore ?? throw new ArgumentNullException(nameof(identityStore));
        _actorProvider = actorProvider ?? throw new ArgumentNullException(nameof(actorProvider));
        _schoolYears = schoolYears ?? throw new ArgumentNullException(nameof(schoolYears));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _messages = messages;
        _clock = clock ?? TimeProvider.System;
        _pilotSession = pilotSession;
        _pilotGateway = pilotGateway;

        StatusFilterOptions =
        [
            new OrientationFilterOption<OrientationDecisionStatus?>(null, "كل الحالات"),
            new OrientationFilterOption<OrientationDecisionStatus?>(OrientationDecisionStatus.NoRequest, "بدون طلب"),
            new OrientationFilterOption<OrientationDecisionStatus?>(OrientationDecisionStatus.UnderReview, "طلب قيد المراجعة"),
            new OrientationFilterOption<OrientationDecisionStatus?>(OrientationDecisionStatus.Approved, "قرار معتمد"),
        ];

        GroupModeOptions =
        [
            new OrientationFilterOption<OrientationExportGroupMode>(OrientationExportGroupMode.FilteredList, "القائمة المصفاة"),
            new OrientationFilterOption<OrientationExportGroupMode>(OrientationExportGroupMode.ByClass, "حسب الأقسام"),
            new OrientationFilterOption<OrientationExportGroupMode>(OrientationExportGroupMode.ByStream, "حسب الشعب والمسالك"),
            new OrientationFilterOption<OrientationExportGroupMode>(OrientationExportGroupMode.ByReceivingInstitution, "حسب مؤسسات الاستقبال"),
        ];

        _refreshCommand = GuardedCommand(ct => LoadAsync(ct));
        ClearFiltersCommand = GuardedSyncCommand(ClearFilters);
        OpenEditorCommand = GuardedSyncCommand<OrientationRowViewModel>(OpenEditor, row => row is not null);
        CloseEditorCommand = GuardedSyncCommand(CloseEditor);
        _saveChoicesCommand = GuardedCommand(ct => SaveChoicesAsync(ct), CanExecuteSaveChoices);
        _approveDecisionCommand = GuardedCommand(ct => ApproveDecisionAsync(ct), CanExecuteApproveDecision);
        _reopenDecisionCommand = GuardedCommand(ct => ReopenDecisionAsync(ct), CanExecuteReopenDecision);
        _pdfPreviewCommand = GuardedCommand(ct => PreviewPdfAsync(ct), () => Rows.Count > 0 && !IsBusy);
        _printCommand = GuardedCommand(ct => PrintAsync(ct), () => Rows.Count > 0 && !IsBusy);
        _exportExcelCommand = GuardedCommand(ct => ExportExcelAsync(ct), () => Rows.Count > 0 && !IsBusy);
    }

    internal Func<string, string?>? SaveExcelPathPicker { get; set; }

    public ICommand RefreshCommand => _refreshCommand;
    public ICommand ClearFiltersCommand { get; }
    public ICommand OpenEditorCommand { get; }
    public ICommand CloseEditorCommand { get; }
    public ICommand SaveChoicesCommand => _saveChoicesCommand;
    public ICommand ApproveDecisionCommand => _approveDecisionCommand;
    public ICommand ReopenDecisionCommand => _reopenDecisionCommand;
    public ICommand PdfPreviewCommand => _pdfPreviewCommand;
    public ICommand PrintCommand => _printCommand;
    public ICommand ExportExcelCommand => _exportExcelCommand;

    public IReadOnlyList<OrientationFilterOption<OrientationDecisionStatus?>> StatusFilterOptions { get; }
    public IReadOnlyList<OrientationFilterOption<OrientationExportGroupMode>> GroupModeOptions { get; }

    public ObservableCollection<OrientationRowViewModel> Rows { get; } = [];
    public ObservableCollection<string> SectionOptions { get; } = [];
    public ObservableCollection<OrientationFilterOption<string>> StreamFilterOptions { get; } = [];
    public ObservableCollection<string> InstitutionFilterOptions { get; } = [];
    public ObservableCollection<OrientationStreamOption> StreamCatalog { get; } = [];
    public ObservableCollection<string> InstitutionCatalog { get; } = [];
    public ObservableCollection<OrientationStreamStat> StreamStats { get; } = [];
    public ObservableCollection<OrientationInstitutionStat> InstitutionStats { get; } = [];

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public string CycleCode
    {
        get => _cycleCode;
        private set => SetProperty(ref _cycleCode, value);
    }

    public string CycleLabel
    {
        get => _cycleLabel;
        private set => SetProperty(ref _cycleLabel, value);
    }

    public string CurrentSchoolName
    {
        get => _currentSchoolName;
        private set => SetProperty(ref _currentSchoolName, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                ApplyActiveFilter();
            }
        }
    }

    public string SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (SetProperty(ref _selectedSection, value ?? string.Empty))
            {
                ApplyActiveFilter();
            }
        }
    }

    public string SelectedFinalStream
    {
        get => _selectedFinalStream;
        set
        {
            if (SetProperty(ref _selectedFinalStream, value ?? string.Empty))
            {
                ApplyActiveFilter();
            }
        }
    }

    public string SelectedReceivingInstitution
    {
        get => _selectedReceivingInstitution;
        set
        {
            if (SetProperty(ref _selectedReceivingInstitution, value ?? string.Empty))
            {
                ApplyActiveFilter();
            }
        }
    }

    public OrientationDecisionStatus? SelectedStatus
    {
        get => _selectedStatus;
        set
        {
            if (SetProperty(ref _selectedStatus, value))
            {
                ApplyActiveFilter();
            }
        }
    }

    public bool TransferredOnly
    {
        get => _transferredOnly;
        set
        {
            if (SetProperty(ref _transferredOnly, value))
            {
                ApplyActiveFilter();
            }
        }
    }

    public OrientationExportGroupMode ExportGroupMode
    {
        get => _exportGroupMode;
        set => SetProperty(ref _exportGroupMode, value);
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    public int TotalStudents => _summary.TotalStudents;
    public int NoRequestCount => _summary.NoRequestCount;
    public int UnderReviewCount => _summary.UnderReviewCount;
    public int ApprovedCount => _summary.ApprovedCount;
    public int TransferredCount => _summary.TransferredCount;
    public int DeviatedCount => _summary.DeviatedCount;

    public bool HasLoaded
    {
        get => _hasLoaded;
        private set
        {
            if (SetProperty(ref _hasLoaded, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => HasLoaded && Rows.Count == 0 && !HasError;

    public bool HasError
    {
        get => _hasError;
        private set
        {
            if (SetProperty(ref _hasError, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public bool CanEditChoices
    {
        get => _canEditChoices;
        private set
        {
            if (SetProperty(ref _canEditChoices, value))
            {
                OnPropertyChanged(nameof(IsChoicesEditorEditable));
                RefreshEditorCommandStates();
            }
        }
    }

    public bool CanApproveDecision
    {
        get => _canApproveDecision;
        private set
        {
            if (SetProperty(ref _canApproveDecision, value))
            {
                OnPropertyChanged(nameof(IsDecisionEditorEditable));
                RefreshEditorCommandStates();
            }
        }
    }

    public bool IsServerReadOnly => _pilotSession is { IsPilotMode: true } && _pilotGateway?.SupportsWrites != true;

    public bool IsReadOnlyMode => IsServerReadOnly || (!CanEditChoices && !CanApproveDecision);

    public string ReadOnlyBannerText
    {
        get => _readOnlyBannerText;
        private set => SetProperty(ref _readOnlyBannerText, value);
    }

    public OrientationRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedRow));
                OnPropertyChanged(nameof(IsSelectedApproved));
                OnPropertyChanged(nameof(IsChoicesEditorEditable));
                OnPropertyChanged(nameof(IsDecisionEditorEditable));
                OnPropertyChanged(nameof(SelectedOriginalChoicesSummary));
                OnPropertyChanged(nameof(SelectedCouncilSummary));
                OnPropertyChanged(nameof(SelectedApprovalProvenance));
                RefreshEditorCommandStates();
            }
        }
    }

    public bool HasSelectedRow => SelectedRow is not null;

    // Public setter required by DetailDrawer TwoWay IsOpen binding.
    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        set
        {
            if (SetProperty(ref _isEditorOpen, value) && !value)
            {
                ClearDirty();
                EditorErrorMessage = string.Empty;
            }
        }
    }

    public bool IsSelectedApproved => SelectedRow?.DecisionStatus == OrientationDecisionStatus.Approved;

    public bool IsChoicesEditorEditable => !IsServerReadOnly && CanEditChoices && !IsSelectedApproved;

    public bool IsDecisionEditorEditable => !IsServerReadOnly && CanApproveDecision && !IsSelectedApproved;

    public string SelectedOriginalChoicesSummary
    {
        get
        {
            OrientationCaseDto? c = SelectedRow?.Source;
            if (c is null || c.RankedChoices.Count == 0)
            {
                return "لا توجد رغبات مسجلة بعد لهذا التلميذ.";
            }

            return string.Join(
                "   |   ",
                c.RankedChoices.Select(ch =>
                    $"{ch.Rank}. {OrientationDocumentSnapshot.FormatChoice(ch.StreamCode, ch.TargetInstitution, _streamLabels)}"));
        }
    }

    public string SelectedCouncilSummary
    {
        get
        {
            OrientationCaseDto? c = SelectedRow?.Source;
            if (c is null || string.IsNullOrWhiteSpace(c.CouncilDecisionLabel))
            {
                return "قرار مجلس القسم: غير مسجل / غير متوفر.";
            }

            return $"قرار مجلس القسم المعتمد: {c.CouncilDecisionLabel}";
        }
    }

    public string SelectedApprovalProvenance
    {
        get
        {
            OrientationCaseDto? c = SelectedRow?.Source;
            if (c is null || c.DecisionStatus != OrientationDecisionStatus.Approved)
            {
                return string.Empty;
            }

            string who = string.IsNullOrWhiteSpace(c.ApprovedByName) ? "المستخدم المخول" : c.ApprovedByName!;
            string when = c.ApprovedAtUtc.HasValue
                ? c.ApprovedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : string.Empty;
            return when.Length > 0 ? $"معتمد من طرف {who} بتاريخ {when}" : $"معتمد من طرف {who}";
        }
    }

    public string EditOriginStream
    {
        get => _editOriginStream;
        set => SetEditorField(ref _editOriginStream, value ?? string.Empty);
    }

    public string EditChoice1Stream
    {
        get => _editChoice1Stream;
        set
        {
            if (SetEditorField(ref _editChoice1Stream, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(EditDiffersFromChoice1));
            }
        }
    }

    public string EditChoice1Institution
    {
        get => _editChoice1Institution;
        set
        {
            if (SetEditorField(ref _editChoice1Institution, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(EditDiffersFromChoice1));
            }
        }
    }

    public string EditChoice2Stream
    {
        get => _editChoice2Stream;
        set => SetEditorField(ref _editChoice2Stream, value ?? string.Empty);
    }

    public string EditChoice2Institution
    {
        get => _editChoice2Institution;
        set => SetEditorField(ref _editChoice2Institution, value ?? string.Empty);
    }

    public string EditChoice3Stream
    {
        get => _editChoice3Stream;
        set => SetEditorField(ref _editChoice3Stream, value ?? string.Empty);
    }

    public string EditChoice3Institution
    {
        get => _editChoice3Institution;
        set => SetEditorField(ref _editChoice3Institution, value ?? string.Empty);
    }

    public string EditAssignedStream
    {
        get => _editAssignedStream;
        set
        {
            if (SetEditorField(ref _editAssignedStream, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(EditDiffersFromChoice1));
            }
        }
    }

    public string EditReceivingInstitution
    {
        get => _editReceivingInstitution;
        set
        {
            if (SetEditorField(ref _editReceivingInstitution, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(EditDiffersFromChoice1));
            }
        }
    }

    public string EditDeviationReason
    {
        get => _editDeviationReason;
        set => SetEditorField(ref _editDeviationReason, value ?? string.Empty);
    }

    public string EditNotes
    {
        get => _editNotes;
        set => SetEditorField(ref _editNotes, value ?? string.Empty);
    }

    public string EditReopenReason
    {
        get => _editReopenReason;
        set => SetProperty(ref _editReopenReason, value ?? string.Empty);
    }

    public string EditorErrorMessage
    {
        get => _editorErrorMessage;
        private set
        {
            if (SetProperty(ref _editorErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasEditorError));
            }
        }
    }

    public bool HasEditorError => !string.IsNullOrWhiteSpace(EditorErrorMessage);

    public bool EditDiffersFromChoice1 => StudentOrientation.DiffersFromChoice1(
        EditChoice1Stream,
        EditChoice1Institution,
        EditAssignedStream,
        EditReceivingInstitution);

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        IsEditorOpen = false;
        ClearDirty();
        await LoadAsync(ct).ConfigureAwait(true);
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        HasError = false;
        ErrorMessage = string.Empty;

        try
        {
            string? activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(activeYear))
            {
                SchoolYear = string.Empty;
                CycleCode = string.Empty;
                CycleLabel = "غير محدد";
                ApplyEmptyState("لا توجد سنة دراسية نشطة محددة.");
                return;
            }

            ActorContext actor = _actorProvider.Current;
            SchoolYear = activeYear.Trim();
            CycleCode = actor.CycleCode;
            CycleLabel = AppSession.GetCycleLabel(actor.CycleCode) ?? actor.CycleCode;

            if (IsServerReadOnly)
            {
                CanEditChoices = false;
                CanApproveDecision = false;
                ReadOnlyBannerText = ServerReadOnlyBannerMessage;
            }
            else
            {
                AcademicWriteDecision choicesAccess = _service.EvaluateChoicesWriteAccess(SchoolYear);
                AcademicWriteDecision approveAccess = _service.EvaluateDecisionApprovalAccess(SchoolYear);
                CanEditChoices = choicesAccess.IsAllowed;
                CanApproveDecision = approveAccess.IsAllowed;

                if (!choicesAccess.IsAllowed && !approveAccess.IsAllowed)
                {
                    ReadOnlyBannerText = choicesAccess.Reason ?? "الوضع الحالي للقراءة فقط.";
                }
                else if (!approveAccess.IsAllowed)
                {
                    ReadOnlyBannerText = "يمكنك إدخال وتعديل الرغبات فقط؛ اعتماد القرار النهائي مقتصر على الإدارة.";
                }
                else
                {
                    ReadOnlyBannerText = string.Empty;
                }
            }

            OnPropertyChanged(nameof(IsServerReadOnly));
            OnPropertyChanged(nameof(IsReadOnlyMode));

            OrientationWorkspaceSnapshot snapshot =
                await _service.LoadWorkspaceAsync(SchoolYear, filter: null, ct).ConfigureAwait(true);

            CurrentSchoolName = snapshot.CurrentSchoolName;
            _allCases = snapshot.AllCasesUnfiltered;
            _streamLabels = snapshot.StreamOptions.ToDictionary(
                s => s.Code,
                s => s.LabelAr,
                StringComparer.OrdinalIgnoreCase);

            SyncCatalogCollections(snapshot);
            ApplyActiveFilter();
            HasLoaded = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ApplyEmptyState(IsServerReadOnly ? ServerReadOnlyBannerMessage : string.Empty);
            HasLoaded = true;
            HasError = true;
            ErrorMessage = DescribeError(ex).Message;
            ReportError(ex);
        }
        finally
        {
            RefreshExportCommandStates();
        }
    }

    private void SyncCatalogCollections(OrientationWorkspaceSnapshot snapshot)
    {
        StreamCatalog.Clear();
        foreach (OrientationStreamOption s in snapshot.StreamOptions)
        {
            StreamCatalog.Add(s);
        }

        InstitutionCatalog.Clear();
        foreach (string inst in snapshot.InstitutionOptions)
        {
            InstitutionCatalog.Add(inst);
        }

        SectionOptions.Clear();
        SectionOptions.Add(string.Empty);
        foreach (string sec in snapshot.SectionOptions)
        {
            SectionOptions.Add(sec);
        }

        StreamFilterOptions.Clear();
        StreamFilterOptions.Add(new OrientationFilterOption<string>(string.Empty, "كل المسالك"));
        foreach (string code in snapshot.AllCasesUnfiltered
            .Select(c => c.AssignedStream)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            StreamFilterOptions.Add(new OrientationFilterOption<string>(
                code,
                OrientationDocumentSnapshot.FormatStream(code, _streamLabels)));
        }

        InstitutionFilterOptions.Clear();
        InstitutionFilterOptions.Add(string.Empty);
        foreach (string inst in snapshot.AllCasesUnfiltered
            .Select(c => c.ReceivingInstitution)
            .Where(i => !string.IsNullOrWhiteSpace(i))
            .Select(i => i!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(i => i, StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true)))
        {
            InstitutionFilterOptions.Add(inst);
        }
    }

    private void ApplyActiveFilter()
    {
        OrientationCaseFilter filter = BuildCurrentFilter();
        _filteredCases = OrientationService.ApplyFilter(_allCases, filter);
        _summary = OrientationService.ComputeSummary(_filteredCases, CurrentSchoolName, _streamLabels);

        string? selectedCode = SelectedRow?.StudentCode;
        Rows.Clear();
        OrientationRowViewModel? reselect = null;

        foreach (OrientationCaseDto item in _filteredCases)
        {
            var vm = new OrientationRowViewModel(item, _streamLabels);
            Rows.Add(vm);
            if (selectedCode is not null && string.Equals(vm.StudentCode, selectedCode, StringComparison.OrdinalIgnoreCase))
            {
                reselect = vm;
            }
        }

        SelectedRow = reselect;

        StreamStats.Clear();
        foreach (OrientationStreamStat s in _summary.StreamStats)
        {
            StreamStats.Add(s);
        }

        InstitutionStats.Clear();
        foreach (OrientationInstitutionStat inst in _summary.InstitutionStats)
        {
            InstitutionStats.Add(inst);
        }

        OnPropertyChanged(nameof(TotalStudents));
        OnPropertyChanged(nameof(NoRequestCount));
        OnPropertyChanged(nameof(UnderReviewCount));
        OnPropertyChanged(nameof(ApprovedCount));
        OnPropertyChanged(nameof(TransferredCount));
        OnPropertyChanged(nameof(DeviatedCount));
        OnPropertyChanged(nameof(IsEmpty));
        RefreshExportCommandStates();
    }

    private OrientationCaseFilter BuildCurrentFilter() => new(
        SearchText,
        SelectedSection,
        SelectedFinalStream,
        SelectedReceivingInstitution,
        TransferredOnly,
        SelectedStatus);

    private void ClearFilters()
    {
        _searchText = string.Empty;
        _selectedSection = string.Empty;
        _selectedFinalStream = string.Empty;
        _selectedReceivingInstitution = string.Empty;
        _selectedStatus = null;
        _transferredOnly = false;

        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(SelectedSection));
        OnPropertyChanged(nameof(SelectedFinalStream));
        OnPropertyChanged(nameof(SelectedReceivingInstitution));
        OnPropertyChanged(nameof(SelectedStatus));
        OnPropertyChanged(nameof(TransferredOnly));

        ApplyActiveFilter();
    }

    private void OpenEditor(OrientationRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        SelectedRow = row;
        PopulateEditorFromCase(row.Source);
        EditorErrorMessage = string.Empty;
        IsEditorOpen = true;
    }

    private void CloseEditor()
    {
        IsEditorOpen = false;
        ClearDirty();
    }

    private void PopulateEditorFromCase(OrientationCaseDto c)
    {
        _suppressEditorDirty = true;
        try
        {
            EditOriginStream = c.OriginStream;
            EditChoice1Stream = c.Choice1 ?? string.Empty;
            EditChoice1Institution = c.Choice1Institution ?? string.Empty;
            EditChoice2Stream = c.Choice2 ?? string.Empty;
            EditChoice2Institution = c.Choice2Institution ?? string.Empty;
            EditChoice3Stream = c.Choice3 ?? string.Empty;
            EditChoice3Institution = c.Choice3Institution ?? string.Empty;
            EditAssignedStream = c.AssignedStream ?? c.Choice1 ?? string.Empty;
            EditReceivingInstitution = c.ReceivingInstitution
                ?? c.Choice1Institution
                ?? CurrentSchoolName;
            EditDeviationReason = c.DeviationReason ?? string.Empty;
            EditNotes = c.Notes ?? string.Empty;
            EditReopenReason = string.Empty;
        }
        finally
        {
            _suppressEditorDirty = false;
        }

        ClearDirty();
        OnPropertyChanged(nameof(EditDiffersFromChoice1));
        RefreshEditorCommandStates();
    }

    private async Task SaveChoicesAsync(CancellationToken ct)
    {
        if (IsServerReadOnly)
        {
            EditorErrorMessage = ServerReadOnlyWriteMessage;
            throw new BusinessRuleException(ServerReadOnlyWriteMessage, "PILOT_WRITE_NOT_SUPPORTED");
        }

        if (SelectedRow is null)
        {
            return;
        }

        EditorErrorMessage = string.Empty;
        List<OrientationChoiceEntry> choices = [];
        AddChoiceIfSet(choices, 1, EditChoice1Stream, EditChoice1Institution);
        AddChoiceIfSet(choices, 2, EditChoice2Stream, EditChoice2Institution);
        AddChoiceIfSet(choices, 3, EditChoice3Stream, EditChoice3Institution);

        using IDisposable busy = BeginBusy();
        OrientationOperationOutcome outcome = await _service.SaveChoicesAsync(
            new SaveOrientationChoicesRequest(
                SelectedRow.StudentCode,
                SchoolYear,
                EditOriginStream,
                choices,
                SelectedRow.Source.Average,
                SelectedRow.Source.RankNum,
                EditNotes,
                SelectedRow.Source.UpdatedAt),
            ct).ConfigureAwait(true);

        if (!outcome.Ok)
        {
            EditorErrorMessage = outcome.Message ?? "تعذر حفظ الرغبات.";
            _prompts.Toast(EditorErrorMessage, isError: true);
            return;
        }

        ClearDirty();
        _prompts.Toast(outcome.Message ?? "تم حفظ رغبات التوجيه.");
        await LoadAsync(ct).ConfigureAwait(true);
        if (SelectedRow is not null)
        {
            PopulateEditorFromCase(SelectedRow.Source);
        }
    }

    private async Task ApproveDecisionAsync(CancellationToken ct)
    {
        if (IsServerReadOnly)
        {
            EditorErrorMessage = ServerReadOnlyWriteMessage;
            throw new BusinessRuleException(ServerReadOnlyWriteMessage, "PILOT_WRITE_NOT_SUPPORTED");
        }

        if (SelectedRow is null)
        {
            return;
        }

        EditorErrorMessage = string.Empty;

        using IDisposable busy = BeginBusy();
        OrientationOperationOutcome outcome = await _service.ApproveDecisionAsync(
            new ApproveOrientationDecisionRequest(
                SelectedRow.StudentCode,
                SchoolYear,
                EditAssignedStream,
                EditReceivingInstitution,
                EditDeviationReason,
                EditNotes,
                SelectedRow.Source.UpdatedAt),
            ct).ConfigureAwait(true);

        if (!outcome.Ok)
        {
            EditorErrorMessage = outcome.Message ?? "تعذر اعتماد القرار.";
            _prompts.Toast(EditorErrorMessage, isError: true);
            return;
        }

        ClearDirty();
        _prompts.Toast(outcome.Message ?? "تم اعتماد قرار التوجيه.");
        await LoadAsync(ct).ConfigureAwait(true);
        if (SelectedRow is not null)
        {
            PopulateEditorFromCase(SelectedRow.Source);
        }
    }

    private async Task ReopenDecisionAsync(CancellationToken ct)
    {
        if (IsServerReadOnly)
        {
            EditorErrorMessage = ServerReadOnlyWriteMessage;
            throw new BusinessRuleException(ServerReadOnlyWriteMessage, "PILOT_WRITE_NOT_SUPPORTED");
        }

        if (SelectedRow is null)
        {
            return;
        }

        EditorErrorMessage = string.Empty;
        if (string.IsNullOrWhiteSpace(EditReopenReason))
        {
            EditorErrorMessage = "يرجى إدخال سبب إعادة فتح قرار التوجيه للمراجعة.";
            _prompts.Toast(EditorErrorMessage, isError: true);
            return;
        }

        bool confirmed = await _prompts.ConfirmAsync(
            "إعادة فتح قرار التوجيه",
            $"هل تريد إعادة فتح قرار التوجيه للتلميذ «{SelectedRow.FullName}» للمراجعة؟",
            ct).ConfigureAwait(true);

        if (!confirmed)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        OrientationOperationOutcome outcome = await _service.ReopenDecisionAsync(
            new ReopenOrientationDecisionRequest(
                SelectedRow.StudentCode,
                SchoolYear,
                EditReopenReason,
                SelectedRow.Source.UpdatedAt),
            ct).ConfigureAwait(true);

        if (!outcome.Ok)
        {
            EditorErrorMessage = outcome.Message ?? "تعذر إعادة فتح القرار.";
            _prompts.Toast(EditorErrorMessage, isError: true);
            return;
        }

        ClearDirty();
        _prompts.Toast(outcome.Message ?? "تمت إعادة فتح القرار للمراجعة.");
        await LoadAsync(ct).ConfigureAwait(true);
        if (SelectedRow is not null)
        {
            PopulateEditorFromCase(SelectedRow.Source);
        }
    }

    private async Task PreviewPdfAsync(CancellationToken ct)
    {
        OrientationDocumentSnapshot? snapshot = await PrepareSnapshotAsync(DocumentOutputTarget.Pdf, ct).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }

        var doc = new OrientationPdfDocument(snapshot);
        PreviewAdmission admission = await _documentOutput.TryOpenPreviewAsync(
            new PdfPreviewRequest(doc.Metadata, doc, doc.InputSize),
            ct).ConfigureAwait(true);
        DocumentPreviewFeedback.NotifyIfClosing(admission, _messages, prompts: _prompts);
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        OrientationDocumentSnapshot? snapshot = await PrepareSnapshotAsync(DocumentOutputTarget.Print, ct).ConfigureAwait(true);
        if (snapshot is null)
        {
            return;
        }

        await _printService.PrintAsync(snapshot, ct).ConfigureAwait(true);
    }

    private async Task ExportExcelAsync(CancellationToken ct)
    {
        if (_filteredCases.Count == 0)
        {
            _prompts.Toast("لا توجد بيانات مطابقة للتصدير.", isError: true);
            return;
        }

        string defaultName = $"orientation_{SchoolYear.Replace('/', '-')}.xlsx";
        string? path = SaveExcelPathPicker is not null
            ? SaveExcelPathPicker(defaultName)
            : PickExcelPath(defaultName);

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        await _excelExporter.ExportAsync(
            new OrientationExportRequest(
                SchoolYear,
                CycleCode,
                CycleLabel,
                CurrentSchoolName,
                ExportGroupMode,
                BuildCurrentFilter(),
                _filteredCases,
                _summary,
                _streamLabels,
                _clock.GetUtcNow().UtcDateTime,
                path),
            ct).ConfigureAwait(true);

        _prompts.Toast("تم تصدير لائحة التوجيه والإحصائيات بصيغة Excel.");
    }

    private async Task<OrientationDocumentSnapshot?> PrepareSnapshotAsync(
        DocumentOutputTarget target,
        CancellationToken ct)
    {
        OrientationDocumentSnapshot? snapshot = await DocumentSnapshotFactory.PrepareAsync(
            target,
            new DocumentSnapshotPreparation<OrientationDocumentSnapshot>
            {
                CaptureSelection = () => OrientationDocumentSnapshot.Capture(
                    SchoolYear,
                    CycleCode,
                    CycleLabel,
                    CurrentSchoolName,
                    ExportGroupMode,
                    BuildFilterContextText(),
                    _filteredCases,
                    _summary,
                    _streamLabels,
                    _clock.GetUtcNow(),
                    ShowSeal),
                IdentityStore = _identityStore,
                // Tenant pin (wave-3 batch 08): refuse a preparation that
                // straddles a school switch instead of mixing letterheads.
                CurrentSchool = () => _pilotSession?.School,
                AttachBranding = (snap, branding) => snap with { Branding = branding },
                OnEmpty = () => _prompts.Toast("لا توجد بيانات مطابقة للطباعة.", isError: true),
            },
            ct).ConfigureAwait(true);

        return snapshot;
    }

    private string BuildFilterContextText()
    {
        List<string> parts = [];
        if (!string.IsNullOrWhiteSpace(SelectedSection))
        {
            parts.Add($"القسم: {SelectedSection}");
        }

        if (!string.IsNullOrWhiteSpace(SelectedFinalStream))
        {
            parts.Add($"المسلك: {OrientationDocumentSnapshot.FormatStream(SelectedFinalStream, _streamLabels)}");
        }

        if (!string.IsNullOrWhiteSpace(SelectedReceivingInstitution))
        {
            parts.Add($"مؤسسة الاستقبال: {SelectedReceivingInstitution}");
        }

        if (TransferredOnly)
        {
            parts.Add("المنتقلين فقط");
        }

        if (SelectedStatus.HasValue)
        {
            parts.Add($"الحالة: {OrientationDecisionStatusCodes.ToArabicLabel(SelectedStatus.Value)}");
        }

        return parts.Count == 0 ? "جميع التلاميذ" : string.Join(" — ", parts);
    }

    private void ApplyEmptyState(string message)
    {
        _allCases = [];
        _filteredCases = [];
        _summary = new(0, 0, 0, 0, 0, 0, [], []);
        Rows.Clear();
        StreamStats.Clear();
        InstitutionStats.Clear();
        SectionOptions.Clear();
        StreamFilterOptions.Clear();
        InstitutionFilterOptions.Clear();
        SelectedRow = null;
        HasLoaded = true;
        ReadOnlyBannerText = message;
        OnPropertyChanged(nameof(TotalStudents));
        OnPropertyChanged(nameof(NoRequestCount));
        OnPropertyChanged(nameof(UnderReviewCount));
        OnPropertyChanged(nameof(ApprovedCount));
        OnPropertyChanged(nameof(TransferredCount));
        OnPropertyChanged(nameof(DeviatedCount));
        OnPropertyChanged(nameof(IsEmpty));
        RefreshExportCommandStates();
    }

    private bool SetEditorField(ref string field, string value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value, propertyName))
        {
            return false;
        }

        if (!_suppressEditorDirty)
        {
            MarkDirty();
        }

        return true;
    }

    private bool CanExecuteSaveChoices() =>
        !IsServerReadOnly && SelectedRow is not null && CanEditChoices && !IsSelectedApproved && !IsBusy;

    private bool CanExecuteApproveDecision() =>
        !IsServerReadOnly && SelectedRow is not null && CanApproveDecision && !IsSelectedApproved && !IsBusy;

    private bool CanExecuteReopenDecision() =>
        !IsServerReadOnly && SelectedRow is not null && CanApproveDecision && IsSelectedApproved && !IsBusy;

    private void RefreshEditorCommandStates()
    {
        _saveChoicesCommand.NotifyCanExecuteChanged();
        _approveDecisionCommand.NotifyCanExecuteChanged();
        _reopenDecisionCommand.NotifyCanExecuteChanged();
    }

    private void RefreshExportCommandStates()
    {
        _pdfPreviewCommand.NotifyCanExecuteChanged();
        _printCommand.NotifyCanExecuteChanged();
        _exportExcelCommand.NotifyCanExecuteChanged();
    }

    private static void AddChoiceIfSet(
        List<OrientationChoiceEntry> list,
        int rank,
        string? stream,
        string? institution)
    {
        if (!string.IsNullOrWhiteSpace(stream) || !string.IsNullOrWhiteSpace(institution))
        {
            list.Add(new OrientationChoiceEntry(rank, stream, institution));
        }
    }

    private static string? PickExcelPath(string defaultFileName)
    {
        var dialog = new SaveFileDialog
        {
            FileName = defaultFileName,
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            AddExtension = true,
            OverwritePrompt = true,
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
