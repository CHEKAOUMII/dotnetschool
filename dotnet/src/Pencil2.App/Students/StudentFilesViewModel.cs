// M1 Students — files viewmodel (students-files page).
// Per-student document checklist: docs map + present-count, single-cell toggle,
// bulk save. Unknown codes fail loudly; foreign-cycle rows are reported + skipped.
// Task 29: Historical single-cell student file correction support.

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.App.Students;

public sealed record StudentFileItemViewModel(string DocKey, bool IsPresent, string StatusText);

public sealed partial class StudentFilesViewModel : PageViewModel, IPageActivation, IDisposable
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService? _commands;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;

    private IStudentFileCorrectionStore? _correctionStore;
    private ICorrectionSession? _correctionSession;
    private ICorrectionSessionEvents? _correctionSessionEvents;
    private CorrectionExecution? _corrections;
    private IMessageService? _messages;
    private TimeProvider _clock = TimeProvider.System;

    private StudentFileCorrectionEditorViewModel? _correctionEditor;
    private CancellationTokenSource? _correctionCancellation;
    private int _correctionGeneration;
    private bool _correctionDisposed;

    public StudentFilesViewModel(
        StudentQueryService queries,
        StudentCommandService? commands,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        IStudentFileCorrectionStore? correctionStore = null,
        ICorrectionSession? correctionSession = null,
        CorrectionExecution? corrections = null,
        IMessageService? messages = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _prompts = prompts;
        _schoolYears = schoolYears;
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        CancelCorrectionCommand = GuardedSyncCommand(CancelCorrection);

        InitializeCorrection(correctionStore, correctionSession, corrections, messages, clock);
    }

    public void InitializeCorrection(
        IStudentFileCorrectionStore? correctionStore,
        ICorrectionSession? correctionSession,
        CorrectionExecution? corrections,
        IMessageService? messages,
        TimeProvider? clock)
    {
        _correctionStore = correctionStore;
        _correctionSession = correctionSession;
        _corrections = corrections;
        _messages = messages;
        _clock = clock ?? TimeProvider.System;

        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
        }

        _correctionSessionEvents = correctionSession as ICorrectionSessionEvents;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged += OnCorrectionContextChanged;
        }

        BeginHistoricalCorrectionCommand = GuardedCommand(
            ct => BeginHistoricalCorrectionAsync(ct),
            () => CanCorrectHistoricalFile && !IsBusy);
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await LoadAsync(ct).ConfigureAwait(true);
    }

    public ICommand LoadCommand { get; }
    public IAsyncRelayCommand BeginHistoricalCorrectionCommand { get; private set; } = null!;
    public ICommand CancelCorrectionCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnCorrectionContextChanged();
            }
        }
    }

    private IReadOnlyList<StudentFileRow> _rows = Array.Empty<StudentFileRow>();
    public IReadOnlyList<StudentFileRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(KnownDocKeys));
                UpdateSelectedStudentDocs();
            }
        }
    }

    public bool IsEmpty => Rows.Count == 0;

    public IReadOnlyList<string> KnownDocKeys =>
        Rows.SelectMany(r => r.Docs.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

    private StudentFileRow? _selectedStudentRow;
    public StudentFileRow? SelectedStudentRow
    {
        get => _selectedStudentRow;
        set
        {
            if (SetProperty(ref _selectedStudentRow, value))
            {
                UpdateSelectedStudentDocs();
                OnPropertyChanged(nameof(HasSelectedStudent));
                CancelCorrection();
                RaiseCorrectionState();
            }
        }
    }

    public bool HasSelectedStudent => SelectedStudentRow is not null;

    private IReadOnlyList<StudentFileItemViewModel> _selectedStudentDocs = Array.Empty<StudentFileItemViewModel>();
    public IReadOnlyList<StudentFileItemViewModel> SelectedStudentDocs
    {
        get => _selectedStudentDocs;
        private set => SetProperty(ref _selectedStudentDocs, value);
    }

    private string? _selectedDocKey;
    public string? SelectedDocKey
    {
        get => _selectedDocKey;
        set
        {
            if (SetProperty(ref _selectedDocKey, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _newDocKeyInput = null;
                    OnPropertyChanged(nameof(NewDocKeyInput));
                }
                CancelCorrection();
                OnPropertyChanged(nameof(EffectiveDocKey));
                OnPropertyChanged(nameof(SelectedDocStatusText));
                RaiseCorrectionState();
            }
        }
    }

    private string? _newDocKeyInput;
    public string? NewDocKeyInput
    {
        get => _newDocKeyInput;
        set
        {
            if (SetProperty(ref _newDocKeyInput, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _selectedDocKey = null;
                    OnPropertyChanged(nameof(SelectedDocKey));
                }
                CancelCorrection();
                OnPropertyChanged(nameof(EffectiveDocKey));
                OnPropertyChanged(nameof(SelectedDocStatusText));
                RaiseCorrectionState();
            }
        }
    }

    public string? EffectiveDocKey
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(NewDocKeyInput))
            {
                return NewDocKeyInput.Trim();
            }
            if (!string.IsNullOrWhiteSpace(SelectedDocKey))
            {
                return SelectedDocKey.Trim();
            }
            return null;
        }
    }

    public string SelectedDocStatusText
    {
        get
        {
            if (SelectedStudentRow is null || string.IsNullOrWhiteSpace(EffectiveDocKey))
            {
                return "—";
            }
            if (SelectedStudentRow.Docs.TryGetValue(EffectiveDocKey, out bool isPresent))
            {
                return isPresent ? "مسلمة (حاضرة)" : "غير مسلمة (غائبة)";
            }
            return "غير مسجلة (خلية جديدة)";
        }
    }

    private string? _statusMessage;
    public string? StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public StudentFileCorrectionEditorViewModel? CorrectionEditor
    {
        get => _correctionEditor;
        private set
        {
            if (SetProperty(ref _correctionEditor, value))
            {
                OnPropertyChanged(nameof(HasCorrectionEditor));
            }
        }
    }

    public bool HasCorrectionEditor => _correctionEditor is not null;

    public bool CanCorrectHistoricalFile
    {
        get
        {
            if (_correctionDisposed || _corrections is null || _correctionSession is null
                || _messages is null || (_commands is null && _correctionStore is null)
                || SelectedStudentRow is null || SelectedStudentRow.Student.Id <= 0 || SelectedStudentRow.Student.Id > int.MaxValue
                || string.IsNullOrWhiteSpace(EffectiveDocKey))
            {
                return false;
            }

            try
            {
                ActorContext actor = _correctionSession.Current;
                string year = SchoolYearCalendar.ValidateSchoolYear(SchoolYear);
                return string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(_clock)) < 0
                    && actor.CycleCode == SelectedStudentRow.Student.CycleCode
                    && _correctionSession.CorrectionStamp.SelectedYear == year
                    && AccessPolicy.IsAllowed(actor, Capability.YearReopen)
                    && AccessPolicy.IsAllowed(actor, Capability.StudentFilesWrite);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    private void UpdateSelectedStudentDocs()
    {
        if (SelectedStudentRow is null)
        {
            SelectedStudentDocs = Array.Empty<StudentFileItemViewModel>();
            return;
        }

        var items = new List<StudentFileItemViewModel>();
        foreach (var pair in SelectedStudentRow.Docs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            string status = pair.Value ? "مسلمة (حاضرة)" : "غير مسلمة (غائبة)";
            items.Add(new StudentFileItemViewModel(pair.Key, pair.Value, status));
        }
        SelectedStudentDocs = items;
    }

    public void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(CanCorrectHistoricalFile));
        OnPropertyChanged(nameof(HasCorrectionEditor));
        BeginHistoricalCorrectionCommand?.NotifyCanExecuteChanged();
    }

    private void OnCorrectionContextChanged()
    {
        CancelCorrection();
        RaiseCorrectionState();
    }

    public void CancelCorrection()
    {
        Interlocked.Increment(ref _correctionGeneration);
        _correctionCancellation?.Cancel();
        _correctionCancellation?.Dispose();
        _correctionCancellation = null;
        CorrectionEditor = null;
        RaiseCorrectionState();
    }

    private sealed record CorrectionContext(
        long StudentId,
        string StudentCode,
        string StudentName,
        string SchoolYear,
        string Cycle,
        string DocKey,
        long ActorId,
        HashSet<string> Roles,
        CorrectionSessionStamp Stamp,
        int Generation);

    private bool IsCorrectionCurrent(CorrectionContext captured)
    {
        if (!CanCorrectHistoricalFile || _correctionGeneration != captured.Generation)
        {
            return false;
        }

        if (SelectedStudentRow?.Student.Id != captured.StudentId
            || SelectedStudentRow?.Student.Code != captured.StudentCode
            || SchoolYear != captured.SchoolYear
            || SelectedStudentRow?.Student.CycleCode != captured.Cycle
            || EffectiveDocKey != captured.DocKey)
        {
            return false;
        }

        ActorContext actor = _correctionSession!.Current;
        return actor.UserId == captured.ActorId
            && captured.Roles.SetEquals(actor.Roles)
            && _correctionSession.CorrectionStamp == captured.Stamp;
    }

    public async Task BeginHistoricalCorrectionAsync(CancellationToken ct = default)
    {
        if (!CanCorrectHistoricalFile || SelectedStudentRow is not { } row || EffectiveDocKey is not { } docKey || row.Student.Id <= 0 || row.Student.Id > int.MaxValue)
        {
            return;
        }

        CancelCorrection();
        ActorContext actor = _correctionSession!.Current;
        var captured = new CorrectionContext(
            row.Student.Id,
            row.Student.Code,
            row.Student.FullName,
            SchoolYear,
            row.Student.CycleCode,
            docKey,
            actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            _correctionSession.CorrectionStamp,
            _correctionGeneration);

        _correctionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _correctionCancellation.Token;
        using IDisposable busy = BeginBusy();

        StudentFileCorrectionSnapshot? snapshot = _correctionStore != null
            ? await _correctionStore.ReadSnapshotAsync(
                captured.StudentCode, captured.SchoolYear, captured.Cycle, captured.DocKey, token).ConfigureAwait(true)
            : null;

        if (!IsCorrectionCurrent(captured)
            || token.IsCancellationRequested
            || snapshot is null
            || snapshot.StudentId != captured.StudentId
            || snapshot.SchoolYear != captured.SchoolYear
            || snapshot.CycleCode != captured.Cycle
            || snapshot.StudentCode != captured.StudentCode
            || snapshot.DocKey != captured.DocKey
            || SelectedStudentRow?.Student.Id != captured.StudentId)
        {
            CancelCorrection();
            StatusMessage = "تغيرت البيانات أو وجهة التصحيح؛ يرجى إعادة التحميل.";
            return;
        }

        CorrectionEditor = new StudentFileCorrectionEditorViewModel(
            ErrorSink,
            snapshot,
            () => ConfirmHistoricalFileCorrectionAsync(captured, token),
            CancelCorrection);
        RaiseCorrectionState();
    }

    private async Task ConfirmHistoricalFileCorrectionAsync(CorrectionContext captured, CancellationToken ct)
    {
        StudentFileCorrectionEditorViewModel? editor = CorrectionEditor;
        if (editor is null || !IsCorrectionCurrent(captured) || ct.IsCancellationRequested
            || editor.Snapshot.StudentId != captured.StudentId
            || SelectedStudentRow?.Student.Id != captured.StudentId)
        {
            CancelCorrection();
            return;
        }

        try
        {
            StudentFileCorrectionSnapshot snapshot = editor.Snapshot;
            if (snapshot.Exists && snapshot.IsPresent == editor.ProposedIsPresent)
            {
                StatusMessage = "لا توجد تغييرات لتصحيحها.";
                return;
            }

            var request = new StudentFileCorrectionRequest(
                snapshot.StudentId,
                snapshot.StudentCode,
                snapshot.SchoolYear,
                snapshot.CycleCode,
                snapshot.DocKey,
                editor.ProposedIsPresent,
                snapshot.UpdatedAt,
                snapshot.StateHash,
                string.Empty);

            StudentFileCorrection.Validate(request);

            using PendingCorrection pending = _corrections!.Prepare(StudentFileCorrection.For(request, captured.Cycle));

            var confirmRequest = new ConfirmRequest(
                "تأكيد تصحيح وثيقة ملف تلميذ",
                $"تصحيح حالة الوثيقة [{snapshot.DocKey}] للتلميذ {snapshot.StudentName} ({snapshot.StudentCode})\nسنة البيانات: {snapshot.SchoolYear} | السلك: {captured.Cycle}\nالحالة الحالية: {editor.OldStatusText}",
                ConfirmType.Warning,
                Detail: $"التغيير المقترح:\n{editor.DescribeChanges()}\n\nالآثار النظامية:\n• يقتصر هذا التعديل الاستثنائي على هذه الخلية فقط في سنة البيانات {snapshot.SchoolYear}.\n• تبقى بقية ملفات وسجلات التلاميذ مصانة دون أي تغيير.\n• يتطلب التصحيح توثيق سبب معتمد وصلاحية إعادة فتح السنة.",
                ConfirmText: "تأكيد التصحيح",
                RequireInput: true,
                InputPlaceholder: "سبب التصحيح مطلوب (إلزامي)");

            ConfirmResult answer = await _messages!.ConfirmAsync(confirmRequest, ct).ConfigureAwait(true);
            if (!answer.Confirmed)
            {
                CancelCorrection();
                return;
            }

            if (string.IsNullOrWhiteSpace(answer.Input))
            {
                StatusMessage = "سبب التصحيح مطلوب.";
                return;
            }

            if (!IsCorrectionCurrent(captured)
                || ct.IsCancellationRequested
                || !ReferenceEquals(editor, CorrectionEditor)
                || editor.Snapshot.StudentId != captured.StudentId
                || SelectedStudentRow?.Student.Id != captured.StudentId
                || editor.ProposedIsPresent != request.ProposedIsPresent)
            {
                CancelCorrection();
                StatusMessage = "تغير سياق التصحيح أو قيمه أثناء التأكيد؛ يرجى إعادة المحاولة.";
                return;
            }

            using IDisposable busy = BeginBusy();
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());

            StudentFileCorrectionRequest finalRequest = request with { Reason = answer.Input.Trim() };
            if (_commands is not null)
            {
                await confirmed.ExecuteAsync(token => _commands.CorrectHistoricalStudentFileAsync(
                    finalRequest, token), ct).ConfigureAwait(true);
            }
            else if (_correctionStore is not null)
            {
                await confirmed.ExecuteAsync(token => _correctionStore.CorrectAsync(
                    finalRequest, token), ct).ConfigureAwait(true);
            }
            else
            {
                throw new InvalidOperationException("Correction execution service is not configured.");
            }

            if (IsCorrectionCurrent(captured) && SelectedStudentRow?.Student.Id == captured.StudentId)
            {
                await LoadAsync(CancellationToken.None).ConfigureAwait(true);
                CancelCorrection();
                StatusMessage = "تم تصحيح وثيقة ملف التلميذ وحفظ سبب التصحيح.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "أُلغي التصحيح بسبب تغيير وجهة العمل أو إلغاء العملية.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessRuleException ex) when (ex.Code == "CONCURRENT_CHANGE")
        {
            StatusMessage = "تم تعديل هذا السجل في جلسة أخرى؛ يرجى إعادة التحميل.";
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = error.Message;
            }
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            Rows = await _queries.ListFilesByYearAsync(SchoolYear, ct);
            if (SelectedStudentRow != null)
            {
                SelectedStudentRow = Rows.FirstOrDefault(r => r.Student.Id == SelectedStudentRow.Student.Id);
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task ToggleDocumentAsync(string studentCode, string docKey, bool isPresent,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            if (_commands is not null)
            {
                await _commands.SetDocumentStatusAsync(
                    studentCode, SchoolYear, docKey, isPresent, ct);
            }
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task SaveBulkAsync(IReadOnlyList<FileUpsertItem> items, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            if (_commands is not null)
            {
                var result = await _commands.UpsertFilesBulkAsync(items, ct);
                _prompts.Toast(result.SkippedOtherCycle > 0
                    ? $"تم حفظ {result.Applied} — تم تخطي {result.SkippedOtherCycle} من سلك آخر"
                    : $"تم حفظ {result.Applied}");
            }
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public override void Dispose()
    {
        _correctionDisposed = true;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
        }
        CancelCorrection();
        base.Dispose();
    }
}
