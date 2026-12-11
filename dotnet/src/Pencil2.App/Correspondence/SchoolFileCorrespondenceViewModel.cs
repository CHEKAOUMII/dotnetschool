using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Correspondence.Documents;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Correspondence;

public sealed class RequestSchoolFileViewModel(
    ISchoolFileCorrespondence correspondence, AppSession session, SchoolFileLetterOutput documents,
    StudentMovementReports reports, INavigationService navigation, TimeProvider clock, ICommandErrorSink errors, ILocalizer? localizer = null)
    : SchoolFileCorrespondenceViewModel(MovementType.Arrival, correspondence, session, documents, reports, navigation, clock, errors, localizer);

public sealed class SendSchoolFileViewModel(
    ISchoolFileCorrespondence correspondence, AppSession session, SchoolFileLetterOutput documents,
    StudentMovementReports reports, INavigationService navigation, TimeProvider clock, ICommandErrorSink errors, ILocalizer? localizer = null)
    : SchoolFileCorrespondenceViewModel(MovementType.Departure, correspondence, session, documents, reports, navigation, clock, errors, localizer);

public abstract partial class SchoolFileCorrespondenceViewModel : PageViewModel, IPageActivation, INavigationTarget
{
    private readonly MovementType _direction;
    private readonly ISchoolFileCorrespondence _correspondence;
    private readonly AppSession _session;
    private readonly SchoolFileLetterOutput _documents;
    private readonly StudentMovementReports _reports;
    private readonly ILocalizer _localizer;
    private readonly TimeProvider _clock;
    private SchoolFileLetter? _correctionSource;
    private SchoolFileQueueRow[] _queue = [];
    private SchoolFileQueueRow[] _scopedQueue = [];
    private IReadOnlyList<SchoolFileLetter> _letters = [];
    private SchoolFileQueueRow[] _selected = [];
    private TransferInstitution? _requestedInstitution;
    private int? _historyTransferId;
    private bool _hasLoaded;
    private bool _updatingFilters;
    private bool _updatingSelection;

    [ObservableProperty] private string _schoolYear = "";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private QueueState _state;
    [ObservableProperty] private TransferInstitutionOption? _institutionFilter = TransferInstitutionOption.All;
    [ObservableProperty] private IReadOnlyList<TransferInstitutionOption> _institutions = [TransferInstitutionOption.All];
    [ObservableProperty] private int _activeTab;
    [ObservableProperty] private IReadOnlyList<SchoolFileQueueRow> _rows = [];
    [ObservableProperty] private SchoolFileQueueRow? _activeQueueRow;
    [ObservableProperty] private IReadOnlyList<SchoolFileLetter> _history = [];
    [ObservableProperty] private IReadOnlyList<SchoolFileHistoryRow> _historyRows = [];
    [ObservableProperty] private SchoolFileLetter? _historySelection;
    [ObservableProperty] private SchoolFileHistoryRow? _selectedHistoryRow;
    [ObservableProperty] private string _reference = "";
    [ObservableProperty] private DateTime? _letterDate;
    [ObservableProperty] private string _incomingReference = "";
    [ObservableProperty] private DateTime? _incomingDate;
    [ObservableProperty] private string _dispatchReference = "";
    [ObservableProperty] private DateTime? _dispatchDate;
    [ObservableProperty] private string _receiptReference = "";
    [ObservableProperty] private DateTime? _receiptDate;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private string _correctionReference = "";
    [ObservableProperty] private DateTime? _correctionDate;
    [ObservableProperty] private string _correctionIncomingReference = "";
    [ObservableProperty] private DateTime? _correctionIncomingDate;

    protected SchoolFileCorrespondenceViewModel(
        MovementType direction, ISchoolFileCorrespondence correspondence, AppSession session,
        SchoolFileLetterOutput documents, StudentMovementReports reports, INavigationService navigation,
        TimeProvider clock, ICommandErrorSink errors, ILocalizer? localizer = null) : base(errors)
    {
        _direction = direction;
        _correspondence = correspondence;
        _session = session;
        _documents = documents;
        _reports = reports;
        _localizer = localizer ?? new ResxLocalizer();
        _clock = clock;
        _letterDate = clock.GetLocalNow().Date;
        ReloadCommand = GuardedCommand(LoadAsync, () => !IsBusy);
        TransfersCommand = GuardedCommand(ct => navigation.NavigateAsync(IsRequest ? "students-arrivals" : "students-departures", ct));
        SelectInstitutionFilesCommand = GuardedSyncCommand(SelectInstitutionFiles, CanSelectUnpreparedFiles);
        ResetFiltersCommand = GuardedSyncCommand(ResetFilters);
        ClearSelectionCommand = GuardedSyncCommand(ClearSelection, () => HasSelection || HasLetter);
        DismissMessageCommand = GuardedSyncCommand(() => Message = "");
        FilterStateCommand = GuardedSyncCommand<QueueState>(ToggleStateFilter);
        OpenTransferHistoryCommand = GuardedSyncCommand<SchoolFileQueueRow>(OpenTransferHistory, row => row?.LetterCount > 0);
        PrepareCommand = GuardedCommand(ct => PrepareAsync(false, ct), () => CanEdit && CanPrepare);
        RenewCommand = GuardedCommand(ct => PrepareAsync(true, ct), () => CanEdit && CanRenew);
        BeginCorrectionCommand = GuardedSyncCommand(BeginCorrection, () => CanEdit && CanBeginCorrection);
        SaveCorrectionCommand = GuardedCommand(SaveCorrectionAsync, () => CanEdit && IsCorrecting);
        AdoptVersionCommand = GuardedCommand(AdoptVersionAsync, () => CanEdit && CanAdoptVersion);
        CancelCorrectionCommand = GuardedSyncCommand(CancelCorrection, () => !IsBusy);
        SaveDispatchCommand = GuardedCommand(SaveDispatchAsync, () => CanEdit && CanDispatch);
        SaveReceiptCommand = GuardedCommand(SaveReceiptAsync, () => CanEdit && CanReceive);
        PreviewCommand = GuardedCommand(ct => LetterOutputAsync(false, ct), () => !IsBusy && CanOutput);
        PrintCommand = GuardedCommand(ct => LetterOutputAsync(true, ct), () => !IsBusy && CanOutput);
        RegisterCommand = GuardedCommand(RegisterAsync, () => !IsBusy && History.Count > 0);
    }

    public IAsyncRelayCommand ReloadCommand { get; }
    public IAsyncRelayCommand TransfersCommand { get; }
    public IRelayCommand SelectInstitutionFilesCommand { get; }
    public IRelayCommand ResetFiltersCommand { get; }
    public IRelayCommand ClearSelectionCommand { get; }
    public IRelayCommand DismissMessageCommand { get; }
    public IRelayCommand<QueueState> FilterStateCommand { get; }
    public IRelayCommand<SchoolFileQueueRow> OpenTransferHistoryCommand { get; }
    public IAsyncRelayCommand PrepareCommand { get; }
    public IAsyncRelayCommand RenewCommand { get; }
    public IRelayCommand BeginCorrectionCommand { get; }
    public IAsyncRelayCommand SaveCorrectionCommand { get; }
    public IAsyncRelayCommand AdoptVersionCommand { get; }
    public bool CanAdoptVersion => ActiveTab == 1 && HistorySelection is { } selected &&
        !_letters.Any(letter => letter.TransferId == selected.TransferId && letter.IsAuthoritative);
    public string AdoptVersionLabel => string.Format(CultureInfo.CurrentCulture, _localizer.GetString("SchoolFileVersion_Adopt"), HistorySelection?.Reference);
    public IRelayCommand CancelCorrectionCommand { get; }
    public IAsyncRelayCommand SaveDispatchCommand { get; }
    public IAsyncRelayCommand SaveReceiptCommand { get; }
    public IAsyncRelayCommand PreviewCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }
    public IAsyncRelayCommand RegisterCommand { get; }

    public bool IsRequest => _direction == MovementType.Arrival;
    public bool IsSend => !IsRequest;
    public bool IsEmpty => Rows.Count == 0;
    public bool IsHistoryEmpty => HistoryRows.Count == 0;
    public bool CanEdit => !IsBusy && _correspondence.CanWrite(SchoolYear);
    public bool HasSelection => ActiveTab == 0 && _selected.Length > 0;
    public int SelectedCount => _selected.Length;
    public bool InQueue => ActiveTab == 0;
    public bool ShowComposer => CanPrepare || CanRenew;
    public bool ShowIncomingRequestFields => IsSend && ShowComposer;
    public string FirstIssueLabel => _localizer.GetString("SchoolFileVersion_FirstIssue");
    public string OpenTransferHistoryLabel => _localizer.GetString("SchoolFileVersion_OpenHistory");
    public bool IsCorrecting => _correctionSource is not null;
    public bool CanBeginCorrection => !IsCorrecting && SelectedLetter is { IsAuthoritative: true }
        && (ActiveTab == 1 || _selected.Length <= 1);
    public string CorrectionActionLabel => _localizer.GetString(SelectedLetter?.DispatchedOn is null
        ? "SchoolFileVersion_CorrectBeforeDispatch" : "SchoolFileVersion_CorrectAfterDispatch");
    public string CorrectionTitle => _localizer.GetString(_correctionSource?.DispatchedOn is null
        ? "SchoolFileVersion_CorrectBeforeDispatch" : "SchoolFileVersion_CorrectAfterDispatch");
    public string CorrectionSaveLabel => _localizer.GetString("SchoolFileVersion_SaveCorrection");
    public string CorrectionCancelLabel => _localizer.GetString("SchoolFileVersion_CancelCorrection");
    public string CorrectionReferenceLabel => _localizer.GetString("SchoolFileVersion_CorrectionReference");
    public string CorrectionDateLabel => _localizer.GetString("SchoolFileVersion_CorrectionDate");
    public bool CanDispatch => SelectedLetter is { IsAuthoritative: true } letter
        && _letters.All(other => other.BatchId != letter.BatchId || other.IsAuthoritative);
    private bool CanOutput => SelectedLetter is { IsAuthoritative: true };
    public bool HasLetter => SelectedLetter is not null;
    public object? NavigationParameter => InstitutionFilter?.Institution ?? _requestedInstitution;
    public IReadOnlyList<SchoolFileQueueRow> SelectedRows => _selected;
    public string Title => IsRequest ? "طلب ملف مدرسي" : "إرسال ملف مدرسي";
    public string Subtitle => IsRequest ? "طلب ملفات التلاميذ الوافدين وتتبع التوصل بها." : "إعداد مراسلات إرسال ملفات التلاميذ المغادرين وتسجيل إرسالها.";
    public string RecipientLabel => IsRequest ? "المؤسسة الأصلية" : "مؤسسة الاستقبال";
    public string TransfersLabel => IsRequest ? "لائحة الوافدين" : "لائحة المغادرين";
    public string SelectionLabel => $"عدد الملفات المحددة للمراسلة: {_selected.Length}";
    public string ShortSelectionLabel => _selected.Length switch
    {
        1 => "ملف واحد محدد",
        2 => "ملفان محددان",
        >= 3 and <= 10 => $"{_selected.Length} ملفات محددة",
        _ => $"{_selected.Length} ملفاً محدداً",
    };
    public int ShownCount => Rows.Count;
    public int TotalCount => _queue.Length;
    public int UnpreparedCount => _scopedQueue.Count(row => row.Status == QueueState.Unprepared);
    public int PreparedCount => _scopedQueue.Count(row => row.Status == QueueState.Prepared);
    public int SentCount => _scopedQueue.Count(row => row.Status == QueueState.Sent);
    public int ReceivedCount => _scopedQueue.Count(row => row.Status == QueueState.Received);
    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(Search)
        || State != QueueState.All
        || InstitutionFilter?.Institution is not null;

    public bool AreAllRowsSelected
    {
        get => Rows.Count > 0 && Rows.All(row => row.IsSelected);
        set
        {
            if (Rows.Count == 0)
            {
                return;
            }
            SetSelection(value ? Rows : []);
        }
    }

    public string QueueEmptyText => InstitutionFilter?.Institution is not null && State == QueueState.Unprepared && Search.Length == 0
        ? "لا توجد لهذه المؤسسة ملفات دون مراسلة. اعرض كل الحالات لمراجعة الملفات."
        : "غيّر المؤسسة أو البحث أو حالة الملف، أو راجع لائحة التحويلات.";

    public string Summary => $"الملفات: {_queue.Length}   |   دون مراسلة: {_queue.Count(row => row.Status == QueueState.Unprepared)}   |   الإرسال مسجل: {_queue.Count(row => row.Authoritative?.DispatchedOn is not null)}"
        + (IsRequest ? $"   |   متوصل بها: {_queue.Count(row => row.Authoritative?.ReceivedOn is not null)}" : "");

    public string TrackingLabel => SelectedLetter is { } letter
        ? $"{letter.Reference}  ·  {letter.StudentName}  ·  {letter.RecipientSchool}{BatchTrackingHint(letter.BatchId)}" : "";

    public IReadOnlyList<StateOption> StateOptions => IsRequest
        ? [new(QueueState.All, "كل الحالات"), new(QueueState.Unprepared, "دون مراسلة"), new(QueueState.Prepared, "جاهزة للإرسال"),
           new(QueueState.Sent, "الإرسال مسجل"), new(QueueState.Received, "متوصل به"), new(QueueState.Ambiguous, AmbiguousVersionLabel)]
        : [new(QueueState.All, "كل الحالات"), new(QueueState.Unprepared, "دون مراسلة"), new(QueueState.Prepared, "جاهزة للإرسال"),
           new(QueueState.Sent, "الإرسال مسجل"), new(QueueState.Ambiguous, AmbiguousVersionLabel)];

    private string AmbiguousVersionLabel => _localizer.GetString("SchoolFileVersion_Ambiguous");

    public bool CanPrepare => HasSelection && _selected.All(row => row.LetterCount == 0);
    public bool CanRenew => HasSelection && IsRequest && _selected.All(row =>
        row.Authoritative is { DispatchedOn: not null, ReceivedOn: null });
    private SchoolFileLetter? SelectedLetter
    {
        get
        {
            if (ActiveTab == 1)
            {
                return HistorySelection;
            }
            if (_selected.Length == 0)
            {
                return ActiveQueueRow?.Authoritative;
            }
            if (_selected.Length == 1)
            {
                return _selected[0].Authoritative;
            }
            if (_selected.All(row => row.Authoritative is not null))
            {
                Guid batchId = _selected[0].Authoritative!.BatchId;
                if (_selected.All(row => row.Authoritative!.BatchId == batchId))
                {
                    return _selected[0].Authoritative;
                }
            }
            return null;
        }
    }
    public bool CanReceive => IsRequest
        && (ActiveTab == 1 || _selected.Length <= 1)
        && SelectedLetter is { IsAuthoritative: true, DispatchedOn: not null };

    private bool CanSelectUnpreparedFiles() => !IsBusy
        && (InstitutionFilter?.Institution is not null
            || _scopedQueue.Any(row => row.Status == QueueState.Unprepared));

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        using var busy = BeginBusy();
        string year = _session.ActiveSchoolYear ?? "";
        if (SchoolYear != year)
        {
            _historyTransferId = null;
        }
        SchoolYear = year;
        await LoadAsync(ct);
    }

    public void SetNavigationParameter(object? parameter)
    {
        var institution = parameter as TransferInstitution;
        if (_hasLoaded)
        {
            InstitutionFilter = FindInstitution(institution);
        }
        else
        {
            _requestedInstitution = institution;
        }
    }

    public void SetSelection(IEnumerable<SchoolFileQueueRow> rows)
    {
        SchoolFileQueueRow[] selection = rows.Distinct().ToArray();
        HashSet<SchoolFileQueueRow> set = [.. selection];
        _updatingSelection = true;
        try
        {
            foreach (SchoolFileQueueRow row in _queue)
            {
                row.SetSelectedSilently(set.Contains(row));
            }
        }
        finally
        {
            _updatingSelection = false;
        }

        ApplySelection(selection);
    }

    private void OnRowSelectionChanged(SchoolFileQueueRow row, bool isSelected)
    {
        if (_updatingSelection)
        {
            return;
        }
        SchoolFileQueueRow[] selection = Rows.Where(item => item.IsSelected).ToArray();
        ApplySelection(selection);
    }

    private void ApplySelection(SchoolFileQueueRow[] selection)
    {
        _selected = selection;
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedCount));
        NotifyComposer();
        OnPropertyChanged(nameof(SelectionLabel));
        OnPropertyChanged(nameof(ShortSelectionLabel));
        OnPropertyChanged(nameof(AreAllRowsSelected));
        if (ActiveTab == 0)
        {
            ReadTracking();
        }
        NotifyCommands();
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (SchoolYear.Length == 0)
        {
            return;
        }
        int? savedSelection = HistorySelection?.Id;
        var register = await _correspondence.ListAsync(SchoolYear, _direction, ct);
        _letters = register.Letters;
        var byTransfer = _letters.ToLookup(letter => letter.TransferId);
        _queue = register.Transfers.Select(row => new SchoolFileQueueRow(
            row, byTransfer[row.Transfer.Id].SingleOrDefault(letter => letter.IsAuthoritative),
            byTransfer[row.Transfer.Id].Count(), OnRowSelectionChanged) { AmbiguousVersionLabel = AmbiguousVersionLabel }).ToArray();
        var requested = _requestedInstitution;
        var current = requested ?? InstitutionFilter?.Institution;
        var institutions = TransferInstitutionOption.From(register.Transfers);
        _requestedInstitution = null;
        _hasLoaded = true;
        _updatingFilters = true;
        if (!Institutions.SequenceEqual(institutions))
        {
            Institutions = institutions;
        }
        InstitutionFilter = FindInstitution(current);
        _updatingFilters = false;
        if (requested is not null && InstitutionFilter?.Institution is not null)
        {
            SelectInstitutionFiles();
        }
        else
        {
            Refresh();
        }
        SelectHistoryLetter(savedSelection);
    }

    private TransferInstitutionOption FindInstitution(TransferInstitution? institution) =>
        Institutions.FirstOrDefault(option => option.Institution == institution) ?? TransferInstitutionOption.All;

    private void SelectInstitutionFiles()
    {
        ActiveTab = 0;
        _updatingFilters = true;
        Search = "";
        State = QueueState.Unprepared;
        _updatingFilters = false;
        Refresh();
        SetSelection(Rows);
    }

    private void ResetFilters()
    {
        _updatingFilters = true;
        _historyTransferId = null;
        Search = "";
        State = QueueState.All;
        InstitutionFilter = TransferInstitutionOption.All;
        _updatingFilters = false;
        Refresh();
    }

    private void ClearSelection()
    {
        CancelCorrection();
        SetSelection([]);
        ActiveQueueRow = null;
        SelectedHistoryRow = null;
        HistorySelection = null;
    }

    private void ToggleStateFilter(QueueState target)
    {
        State = State == target ? QueueState.All : target;
    }

    private void OpenTransferHistory(SchoolFileQueueRow? row)
    {
        if (row is null)
        {
            return;
        }

        _updatingFilters = true;
        Search = row.Candidate.Transfer.StudentCode;
        _updatingFilters = false;
        _historyTransferId = row.Candidate.Transfer.Id;
        Refresh();
        ActiveTab = 1;
        SelectHistoryLetter(row.Authoritative?.Id ?? (History.Count > 0 ? History[0].Id : null));
    }

    private void BeginCorrection()
    {
        if (!CanBeginCorrection || SelectedLetter is not { } predecessor)
        {
            return;
        }

        _correctionSource = predecessor;
        CorrectionReference = "";
        CorrectionDate = _clock.GetLocalNow().Date;
        CorrectionIncomingReference = predecessor.IncomingRequestReference ?? "";
        CorrectionIncomingDate = predecessor.IncomingRequestDate?.ToDateTime(TimeOnly.MinValue);
        NotifyCorrection();
    }

    private void CancelCorrection()
    {
        if (_correctionSource is not null)
        {
            _correctionSource = null;
            NotifyCorrection();
        }
    }

    private async Task SaveCorrectionAsync(CancellationToken ct)
    {
        if (_correctionSource is not { } source)
        {
            return;
        }

        var request = new SchoolFileCorrectionRequest(SchoolYear, _direction, source.Id, source.UpdatedAt,
            CorrectionReference, ReadDate(CorrectionDate, "أدخل تاريخ المراسلة."), CorrectionIncomingReference,
            CorrectionIncomingDate is { } incoming ? DateOnly.FromDateTime(incoming) : null);
        SchoolFileCorrectionResult saved = await _correspondence.CorrectAsync(request, ct);
        Message = saved.Message;
        if (saved.Status == SchoolFileCorrectionStatus.Saved && saved.LetterId is int letterId)
        {
            CancelCorrection();
            _historyTransferId = source.TransferId;
            await ReloadLetterAsync(letterId, ct);
        }
    }

    private void NotifyCorrection()
    {
        OnPropertyChanged(nameof(IsCorrecting));
        OnPropertyChanged(nameof(CanBeginCorrection));
        OnPropertyChanged(nameof(CanAdoptVersion));
        OnPropertyChanged(nameof(AdoptVersionLabel));
        AdoptVersionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CorrectionTitle));
        OnPropertyChanged(nameof(CorrectionActionLabel));
        BeginCorrectionCommand.NotifyCanExecuteChanged();
        SaveCorrectionCommand.NotifyCanExecuteChanged();
        CancelCorrectionCommand.NotifyCanExecuteChanged();
    }

    private async Task AdoptVersionAsync(CancellationToken ct)
    {
        if (!CanAdoptVersion || HistorySelection is not { } selected)
        {
            return;
        }
        bool adopted = await _correspondence.AdoptUnresolvedAsync(SchoolYear, _direction, selected.Id, selected.UpdatedAt, ct);
        await ReloadLetterAsync(selected.Id, ct);
        Message = _localizer.GetString(adopted ? "SchoolFileVersion_Adopted" : "SchoolFileVersion_AdoptConflict");
    }

    private async Task PrepareAsync(bool renewal, CancellationToken ct)
    {
        int[] ids = _selected.Select(row => row.Candidate.Transfer.Id).ToArray();
        var request = new SchoolFileLetterRequest(SchoolYear, _direction, ids, Reference,
            ReadDate(LetterDate, "أدخل تاريخ المراسلة."), renewal, IncomingReference,
            IncomingDate is DateTime incoming ? DateOnly.FromDateTime(incoming) : null);
        Guid batch = await _correspondence.PrepareAsync(request, ct);
        Reference = "";
        IncomingReference = "";
        IncomingDate = null;
        Message = ids.Length > 1 ? $"حُفظت مراسلة جماعية تشمل {ids.Length} ملفات." : "حُفظت المراسلة.";
        Search = "";
        State = QueueState.All;
        await LoadAsync(ct);
        ActiveTab = 1;
        SelectHistoryBatch(batch);
    }

    private async Task SaveDispatchAsync(CancellationToken ct)
    {
        if (!CanDispatch || SelectedLetter is not { } letter)
        {
            return;
        }
        await _correspondence.RecordDispatchAsync(SchoolYear, _direction, letter.BatchId, DispatchReference,
            ReadDate(DispatchDate, "أدخل تاريخ الإرسال."), ct);
        Message = "تم تسجيل رقم الإرسال وتاريخه.";
        await ReloadLetterAsync(letter.Id, ct);
    }

    private async Task SaveReceiptAsync(CancellationToken ct)
    {
        if (!CanReceive || SelectedLetter is not { } letter)
        {
            return;
        }
        await _correspondence.RecordReceiptAsync(SchoolYear, letter.Id, ReceiptReference,
            ReadDate(ReceiptDate, "أدخل تاريخ التوصل بالملف."), ct);
        Message = "تم تسجيل التوصل بالملف.";
        await ReloadLetterAsync(letter.Id, ct);
    }

    private async Task ReloadLetterAsync(int id, CancellationToken ct)
    {
        State = QueueState.All;
        await LoadAsync(ct);
        ActiveTab = 1;
        SelectHistoryLetter(id);
    }

    private void SelectHistoryLetter(int? id)
    {
        SelectedHistoryRow = id is null ? null : HistoryRows.FirstOrDefault(item => item.Letter.Id == id);
        HistorySelection = SelectedHistoryRow?.Letter;
    }

    private void SelectHistoryBatch(Guid batchId)
    {
        SelectedHistoryRow = HistoryRows.FirstOrDefault(item => item.Letter.BatchId == batchId);
        HistorySelection = SelectedHistoryRow?.Letter;
    }

    private Task LetterOutputAsync(bool print, CancellationToken ct) => SelectedLetter is { IsAuthoritative: true } letter
        ? _documents.OutputAsync(SchoolYear, _direction,
            _letters.Where(item => item.BatchId == letter.BatchId && item.IsAuthoritative).ToArray(), print, ct)
        : Task.CompletedTask;

    private Task RegisterAsync(CancellationToken ct) =>
        _reports.OutputAsync($"سجل {Title}", SchoolYear,
            ["رقم المراسلة", "التاريخ", "رمز مسار", "التلميذ", RecipientLabel, "رقم الإرسال", "تاريخ الإرسال", "تاريخ التوصل"],
            History.Select(letter => new[]
            {
                letter.Reference, FormatDate(letter.LetterDate), letter.StudentCode, letter.StudentName, letter.RecipientSchool,
                letter.DispatchReference ?? "", FormatDate(letter.DispatchedOn), FormatDate(letter.ReceivedOn),
            }).ToArray(), false, ct);

    private void Refresh()
    {
        if (_updatingFilters)
        {
            return;
        }
        int? selectedLetterId = HistorySelection?.Id;
        string key = ImportNormalizer.FoldArabic(Search);
        var institution = InstitutionFilter?.Institution;
        ActiveQueueRow = null;
        SetSelection([]);
        _scopedQueue = _queue.Where(row => (institution is null || row.Candidate.OtherInstitution == institution)
            && (Matches(row.Candidate.FullName, key) || Matches(row.Candidate.Transfer.StudentCode, key)
                || Matches(row.Candidate.OtherSchool, key) || Matches(row.Authoritative?.Reference, key)
                || Matches(row.Authoritative?.DispatchReference, key) || Matches(row.Authoritative?.ReceiptReference, key))).ToArray();
        Rows = _scopedQueue.Where(row => State == QueueState.All || State == row.Status).ToArray();

        Dictionary<Guid, int> batchSizes = _letters
            .GroupBy(letter => letter.BatchId)
            .ToDictionary(group => group.Key, group => group.Count());

        History = _historyTransferId is int transferId
            ? _letters.Where(letter => letter.TransferId == transferId).ToArray()
            : _letters.Where(letter => Matches(letter.StudentName, key) || Matches(letter.StudentCode, key)
                || Matches(letter.RecipientSchool, key) || Matches(letter.Reference, key) || Matches(letter.DispatchReference, key)
                || Matches(letter.ReceiptReference, key)).ToArray();
        var authoritativeTransfers = _letters.Where(letter => letter.IsAuthoritative).Select(letter => letter.TransferId).ToHashSet();
        var referencesById = _letters.ToDictionary(letter => letter.Id, letter => letter.Reference);
        HistoryRows = History.Select(letter => new SchoolFileHistoryRow(letter, batchSizes[letter.BatchId])
        {
            VersionLabel = VersionLabel(letter, authoritativeTransfers.Contains(letter.TransferId)),
            PredecessorLabel = letter.SupersedesLetterId is int predecessorId && referencesById.TryGetValue(predecessorId, out string? reference)
                ? _localizer.GetString("SchoolFileVersion_Predecessor", reference) : "",
        }).ToArray();
        SelectHistoryLetter(selectedLetterId);

        OnPropertyChanged(nameof(ShownCount));
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(UnpreparedCount));
        OnPropertyChanged(nameof(PreparedCount));
        OnPropertyChanged(nameof(SentCount));
        OnPropertyChanged(nameof(ReceivedCount));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(AreAllRowsSelected));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(QueueEmptyText));
        OnPropertyChanged(nameof(IsHistoryEmpty));
        OnPropertyChanged(nameof(Summary));
        NotifyCommands();
    }

    private static bool Matches(string? text, string key) =>
        key.Length == 0 || ImportNormalizer.FoldArabic(text).Contains(key, StringComparison.OrdinalIgnoreCase);

    private string VersionLabel(SchoolFileLetter letter, bool hasAuthority)
    {
        string kind = _localizer.GetString(letter.IssuanceKind switch
        {
            SchoolFileLetterIssuanceKind.Renewal => "SchoolFileVersion_Renewal",
            SchoolFileLetterIssuanceKind.Correction => "SchoolFileVersion_Correction",
            _ => "SchoolFileVersion_Initial",
        });
        string authority = letter.IsAuthoritative ? _localizer.GetString("SchoolFileVersion_Authoritative")
            : hasAuthority ? _localizer.GetString("SchoolFileVersion_Superseded") : AmbiguousVersionLabel;
        return $"{kind} · {authority}";
    }

    private string BatchTrackingHint(Guid batchId)
    {
        int count = _letters.Count(letter => letter.BatchId == batchId);
        return count > 1 ? $"  ·  تسجيل الإرسال يشمل ملفات المراسلة ({count})." : "";
    }

    private static string FormatDate(DateOnly? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";
    private static DateOnly ReadDate(DateTime? date, string error) => date is DateTime value
        ? DateOnly.FromDateTime(value) : throw new StudentValidationException(error);

    partial void OnSearchChanged(string value)
    {
        _historyTransferId = null;
        Refresh();
    }
    partial void OnStateChanged(QueueState value) => Refresh();
    partial void OnInstitutionFilterChanged(TransferInstitutionOption? value)
    {
        if (_updatingFilters)
        {
            return;
        }
        if (value?.Institution is not null)
        {
            SelectInstitutionFiles();
        }
        else
        {
            Refresh();
        }
    }

    partial void OnActiveQueueRowChanged(SchoolFileQueueRow? value)
    {
        if (ActiveTab == 0 && _selected.Length == 0)
        {
            ReadTracking();
            NotifyCommands();
        }
    }

    partial void OnActiveTabChanged(int value)
    {
        OnPropertyChanged(nameof(InQueue));
        OnPropertyChanged(nameof(HasSelection));
        NotifyComposer();
        ReadTracking();
        NotifyCommands();
    }

    partial void OnSelectedHistoryRowChanged(SchoolFileHistoryRow? value)
    {
        HistorySelection = value?.Letter;
    }

    partial void OnHistorySelectionChanged(SchoolFileLetter? value)
    {
        if (ActiveTab == 1)
        {
            ReadTracking();
            NotifyCommands();
        }
    }

    private void ReadTracking()
    {
        var letter = SelectedLetter;
        if (_correctionSource is { } source && source.Id != letter?.Id)
        {
            CancelCorrection();
        }
        DispatchReference = letter?.DispatchReference ?? "";
        DispatchDate = letter?.DispatchedOn?.ToDateTime(TimeOnly.MinValue);
        ReceiptReference = letter?.ReceiptReference ?? "";
        ReceiptDate = letter?.ReceivedOn?.ToDateTime(TimeOnly.MinValue);
        OnPropertyChanged(nameof(HasLetter));
        OnPropertyChanged(nameof(TrackingLabel));
        OnPropertyChanged(nameof(CanDispatch));
        OnPropertyChanged(nameof(CanReceive));
        NotifyCorrection();
    }

    private void NotifyComposer()
    {
        OnPropertyChanged(nameof(ShowComposer));
        OnPropertyChanged(nameof(ShowIncomingRequestFields));
        OnPropertyChanged(nameof(CanPrepare));
        OnPropertyChanged(nameof(CanRenew));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(SchoolYear))
        {
            OnPropertyChanged(nameof(CanEdit));
            NotifyCommands();
            NotifyCorrection();
        }
    }

    private void NotifyCommands()
    {
        ReloadCommand.NotifyCanExecuteChanged();
        SelectInstitutionFilesCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        PrepareCommand.NotifyCanExecuteChanged();
        RenewCommand.NotifyCanExecuteChanged();
        SaveDispatchCommand.NotifyCanExecuteChanged();
        SaveReceiptCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        RegisterCommand.NotifyCanExecuteChanged();
    }

    public enum QueueState { All, Unprepared, Prepared, Sent, Received, Ambiguous }
    public sealed record StateOption(QueueState Value, string Label);

    public sealed class SchoolFileQueueRow : ObservableObject
    {
        private readonly Action<SchoolFileQueueRow, bool>? _onSelectionChanged;
        private bool _isSelected;

        public SchoolFileQueueRow(
            StudentTransferRow candidate, SchoolFileLetter? authoritative, int letterCount,
            Action<SchoolFileQueueRow, bool>? onSelectionChanged = null)
        {
            Candidate = candidate;
            Authoritative = authoritative;
            LetterCount = letterCount;
            _onSelectionChanged = onSelectionChanged;
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value))
                {
                    _onSelectionChanged?.Invoke(this, value);
                }
            }
        }

        public StudentTransferRow Candidate { get; }
        public SchoolFileLetter? Authoritative { get; }
        public int LetterCount { get; }
        public bool HasAuthoritative => Authoritative is not null;
        public bool HasMultipleLetters => LetterCount > 1;
        public bool HasHistory => LetterCount > 0;
        public string AmbiguousVersionLabel { get; init; } = "";
        public string AuthoritativeDateText => Authoritative is { } letter ? FormatDate(letter.LetterDate) : "";

        public QueueState Status => Authoritative switch
        {
            null => HasHistory ? QueueState.Ambiguous : QueueState.Unprepared,
            { ReceivedOn: not null } => QueueState.Received,
            { DispatchedOn: not null } => QueueState.Sent,
            _ => QueueState.Prepared,
        };

        public string StatusLabel => Status switch
        {
            QueueState.Unprepared => "دون مراسلة",
            QueueState.Ambiguous => AmbiguousVersionLabel,
            QueueState.Sent => "الإرسال مسجل",
            QueueState.Received => "متوصل به",
            _ => "جاهزة للإرسال",
        };

        public string TrackingTooltip => Authoritative is not { } letter
            ? ""
            : string.Join(" · ", new[]
            {
                $"مرجع: {letter.Reference}",
                string.IsNullOrWhiteSpace(letter.DispatchReference) ? "" : $"إرسال: {letter.DispatchReference}",
                letter.DispatchedOn is { } sent ? $"أُرسل: {FormatDate(sent)}" : "",
                letter.ReceivedOn is { } rec ? $"توصّل: {FormatDate(rec)}" : "",
            }.Where(part => part.Length > 0));

        internal void SetSelectedSilently(bool selected) => SetProperty(ref _isSelected, selected, nameof(IsSelected));
    }

    public sealed record SchoolFileHistoryRow(SchoolFileLetter Letter, int BatchFileCount)
    {
        public string VersionLabel { get; init; } = "";
        public string PredecessorLabel { get; init; } = "";
        public QueueState Status => Letter switch
        {
            { ReceivedOn: not null } => QueueState.Received,
            { DispatchedOn: not null } => QueueState.Sent,
            _ => QueueState.Prepared,
        };

        public string StatusLabel => Status switch
        {
            QueueState.Sent => "الإرسال مسجل",
            QueueState.Received => "متوصل به",
            _ => "جاهزة للإرسال",
        };

        public string LetterDateText => FormatDate(Letter.LetterDate);

        public string DispatchDateText => Letter.DispatchedOn is { } sent ? $"أُرسل: {FormatDate(sent)}" : "";
        public string ReceiptDateText => Letter.ReceivedOn is { } received ? $"توصّل: {FormatDate(received)}" : "";

        public string ReferenceDetail => !string.IsNullOrWhiteSpace(Letter.DispatchReference)
            ? $"إرسال: {Letter.DispatchReference}"
            : !string.IsNullOrWhiteSpace(Letter.IncomingRequestReference)
                ? $"طلب: {Letter.IncomingRequestReference}"
                : "";

        public string StudentSummary => $"{Letter.StudentName} · {Letter.StudentCode}";
    }
}
