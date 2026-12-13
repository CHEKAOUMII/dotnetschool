// Pilot (PostgreSQL server) multi-file import queue for Grades and Absences.
// Bounded, in-memory and strictly sequential: one file is previewed on the
// server at a time, the user reviews and confirms that single preview, and
// the queue advances only after a confirmed commit or an explicit skip.
// An uncertain commit outcome stops the queue until a manual replay with
// the same operation id resolves it. Nothing is persisted locally, so the
// queue never resumes across a restart; files must never be routed to the
// local batch pipelines in pilot mode.
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    /// <summary>Upper bound of one pilot queue selection; larger selections are refused whole.</summary>
    public const int PilotQueueMaxFiles = OfficeTelemetry.MaxImportFiles;

    private IAsyncRelayCommand _skipPilotQueueFileCommand = null!;
    private IRelayCommand _cancelPilotQueueRemainingCommand = null!;

    private CancellationTokenSource? _pilotQueueCts;
    private long _pilotQueueGeneration;
    private PilotQueueSnapshot? _pilotQueueSnapshot;
    private readonly HashSet<string> _pilotQueueCommittedSourceHashes = new(StringComparer.OrdinalIgnoreCase);
    private PilotQueueFileItem? _activePilotQueueItem;
    private string _pilotQueueNotice = string.Empty;

    private sealed record PilotQueueSnapshot(
        long Generation,
        ImportKind Kind,
        ImportContext Destination,
        PilotSessionState.RequestScope? Scope);

    public ObservableCollection<PilotQueueFileItem> PilotQueueFiles { get; } = new();

    public ICommand SkipPilotQueueFileCommand => _skipPilotQueueFileCommand;
    public ICommand CancelPilotQueueRemainingCommand => _cancelPilotQueueRemainingCommand;

    public bool HasPilotQueue => PilotQueueFiles.Count > 0;

    // Keep the queue's cancel action reachable while the gateway is reading a file.
    private bool IsPilotQueuePreviewing => ActivePilotQueueItem?.Status == PilotQueueFileStatus.Previewing;
    public bool ShowImportBusyOverlay => IsBusy && !IsPilotQueuePreviewing;

    public bool CanEditPilotQueueConfirmation =>
        !HasPilotQueue || _pilotStageToken is null || (!_committingSingle && !IsCommitOutcomeUncertain);

    /// <summary>True while the active file still awaits a decision or files remain pending.</summary>
    public bool IsPilotQueueInProgress =>
        HasPilotQueue
        && (ActivePilotQueueItem is not null
            || PilotQueueFiles.Any(file => file.Status == PilotQueueFileStatus.Pending));

    public PilotQueueFileItem? ActivePilotQueueItem
    {
        get => _activePilotQueueItem;
        private set
        {
            if (SetProperty(ref _activePilotQueueItem, value))
            {
                foreach (PilotQueueFileItem file in PilotQueueFiles)
                {
                    file.IsActive = ReferenceEquals(file, value);
                }

                NotifyPilotQueueState();
            }
        }
    }

    public string PilotQueueNotice
    {
        get => _pilotQueueNotice;
        private set
        {
            if (SetProperty(ref _pilotQueueNotice, value))
            {
                OnPropertyChanged(nameof(HasPilotQueueNotice));
            }
        }
    }

    public bool HasPilotQueueNotice => _pilotQueueNotice.Length > 0;

    public int PilotQueueCommittedCount =>
        PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Committed);

    public int PilotQueueSkippedCount =>
        PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Skipped);

    public int PilotQueueBlockedCount =>
        PilotQueueFiles.Count(file => file.Status is PilotQueueFileStatus.Blocked or PilotQueueFileStatus.Failed or PilotQueueFileStatus.Duplicate);

    public int PilotQueuePendingCount =>
        PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Pending);

    public int PilotQueueCancelledCount =>
        PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Cancelled);

    public double PilotQueueProgress => PilotQueueFiles.Count == 0
        ? 0
        : (double)(PilotQueueCommittedCount + PilotQueueSkippedCount + PilotQueueCancelledCount)
            / PilotQueueFiles.Count;

    public string PilotQueueSummary => PilotQueueFiles.Count == 0
        ? string.Empty
        : $"الملفات: {PilotQueueFiles.Count} · محفوظة: {PilotQueueCommittedCount} · متخطاة: {PilotQueueSkippedCount} · محجوبة/فاشلة: {PilotQueueBlockedCount} · في الانتظار: {PilotQueuePendingCount} · ملغاة: {PilotQueueCancelledCount}";

    public string PilotQueueProgressText => ActivePilotQueueItem is { } active
        ? $"الملف {active.Index} من {PilotQueueFiles.Count}: {active.FileName}"
        : HasPilotQueue
            ? $"توقف الطابور أو اكتمل: {PilotQueueCommittedCount + PilotQueueSkippedCount + PilotQueueCancelledCount} من {PilotQueueFiles.Count} ملفًا"
            : string.Empty;

    /// <summary>True only for Grades/Absences in pilot mode; every other kind keeps the single-file path.</summary>
    private bool IsPilotQueueCard =>
        IsPilotMode && SelectedCard?.Kind is ImportKind.Grades or ImportKind.Absences;

    private bool HasPilotQueuePendingItems =>
        PilotQueueFiles.Any(file => file.Status is PilotQueueFileStatus.Pending or PilotQueueFileStatus.Previewing);

    private void InitializePilotQueueCommands()
    {
        _skipPilotQueueFileCommand = GuardedCommand(
            ct => SkipActivePilotQueueItemAsync(ct),
            CanSkipActivePilotQueueItem);
        _cancelPilotQueueRemainingCommand = GuardedSyncCommand(
            CancelPilotQueueRemaining,
            CanCancelPilotQueueRemaining);

        PilotQueueFiles.CollectionChanged += (_, _) => NotifyPilotQueueState();
    }

    /// <summary>
    /// Publishes the latest queue counts to office telemetry (replacing, never
    /// accumulating) or clears the snapshot when no queue remains. Counts only;
    /// queue files and their content never leave the office through telemetry.
    /// </summary>
    internal OfficeImportQueueCounts? BuildPilotQueueCounts() =>
        !HasPilotQueue
            ? null
            : new OfficeImportQueueCounts(
                Pending: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Pending),
                Previewing: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Previewing),
                AwaitingReview: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.AwaitingReview),
                Blocked: PilotQueueFiles.Count(file => file.Status is PilotQueueFileStatus.Blocked or PilotQueueFileStatus.Duplicate),
                Uncertain: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Uncertain),
                Failed: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Failed),
                Committed: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Committed),
                Cancelled: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Cancelled),
                Skipped: PilotQueueFiles.Count(file => file.Status == PilotQueueFileStatus.Skipped));

    private void ReportPilotQueueCounts() =>
        _pilotSession?.Measurements?.RecordImportQueue(BuildPilotQueueCounts());

    private void NotifyPilotQueueState()
    {
        ReportPilotQueueCounts();
        OnPropertyChanged(nameof(ShowImportBusyOverlay));
        CloseImportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasPilotQueue));
        OnPropertyChanged(nameof(IsPilotQueueInProgress));
        OnPropertyChanged(nameof(PilotQueueSummary));
        OnPropertyChanged(nameof(PilotQueueProgressText));
        OnPropertyChanged(nameof(PilotQueueProgress));
        OnPropertyChanged(nameof(PilotQueueCommittedCount));
        OnPropertyChanged(nameof(PilotQueueSkippedCount));
        OnPropertyChanged(nameof(PilotQueueBlockedCount));
        OnPropertyChanged(nameof(PilotQueuePendingCount));
        OnPropertyChanged(nameof(PilotQueueCancelledCount));
        NotifyImportCompletionChanged();
        _skipPilotQueueFileCommand?.NotifyCanExecuteChanged();
        _cancelPilotQueueRemainingCommand?.NotifyCanExecuteChanged();
        _previewCommand?.NotifyCanExecuteChanged();
    }

    private bool CanSkipActivePilotQueueItem() =>
        HasPilotQueue
        && ActivePilotQueueItem is
        {
            Status: PilotQueueFileStatus.AwaitingReview or PilotQueueFileStatus.Blocked
                or PilotQueueFileStatus.Failed or PilotQueueFileStatus.Duplicate
        }
        && !IsCommitOutcomeUncertain
        && !_committingSingle
        && !IsBusy;

    private bool CanCancelPilotQueueRemaining() =>
        HasPilotQueue
        && !IsCommitOutcomeUncertain
        && (PilotQueueFiles.Any(file => file.Status == PilotQueueFileStatus.Pending)
            || ActivePilotQueueItem?.Status == PilotQueueFileStatus.Previewing);

    private async Task LoadPilotQueueAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        if (!IsPilotMode || !IsPilotQueueCard)
        {
            return;
        }

        if (_pilotGateway is null)
        {
            // Never enqueue against a missing gateway: that would be a fake queue.
            FailUnsupportedPilotOperation("معاينة ملفات الطابور على الخادم غير متاحة في هذه الجلسة.");
            return;
        }

        IReadOnlyList<string> filtered = ImportBatchPlanner.FilterPaths(paths);
        if (filtered.Count == 0)
        {
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString("Import_Batch_NoFiles");
            return;
        }

        if (filtered.Count > PilotQueueMaxFiles)
        {
            StatusKey = "Import_Failed";
            FailureMessage = $"يتجاوز الاختيار {filtered.Count} ملفًا الحد الأقصى للطابور ({PilotQueueMaxFiles} ملفات). قلّص الاختيار وحاول مجددًا.";
            _prompts.Toast(FailureMessage, isError: true);
            return;
        }

        if (!HasImportDestination)
        {
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");
            return;
        }

        PilotSessionState.RequestScope? scope;
        try
        {
            scope = _pilotSession?.CaptureScope();
        }
        catch (AuthorizationException)
        {
            DiscardStalePilotQueue();
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Forbidden));
            return;
        }

        // An explicit new selection replaces any previous queue and stops its waiting.
        ClearPilotQueue();
        ClearActivePilotPreview();
        _pilotQueueCts = CancellationTokenSource.CreateLinkedTokenSource(PageToken);
        _pilotQueueSnapshot = new(_pilotQueueGeneration, SelectedCard!.Kind!.Value, Context, scope);

        int index = 1;
        foreach (string path in filtered)
        {
            PilotQueueFiles.Add(new PilotQueueFileItem(path, index++));
        }

        PilotQueueNotice = string.Empty;
        FailureMessage = null;
        NotifyPilotQueueState();

        await PreviewNextPilotQueueItemAsync(ct).ConfigureAwait(true);
    }

    /// <summary>
    /// The queue snapshot must still describe the live context: same data
    /// school year, education cycle, account and pilot session, same card.
    /// </summary>
    private bool IsCurrentPilotQueue()
    {
        PilotQueueSnapshot? snapshot = _pilotQueueSnapshot;
        if (snapshot is null || snapshot.Generation != _pilotQueueGeneration)
        {
            return false;
        }

        if (Context != snapshot.Destination || SelectedCard?.Kind != snapshot.Kind || Context.ActorUserId <= 0)
        {
            return false;
        }

        try
        {
            return _actorProvider.Current.UserId == Context.ActorUserId
                && (_pilotSession is null || (snapshot.Scope is { } scope
                    && scope.CycleCode == Context.CycleCode && scope.SchoolYear == Context.SchoolYear
                    && _pilotSession.IsCurrentDraftScope(scope, Context.ActorUserId)));
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }

    private bool DiscardStalePilotQueue()
    {
        if (!HasPilotQueue || IsCurrentPilotQueue())
        {
            return false;
        }

        ClearPilotQueue();
        ClearActivePilotPreview();
        FilePath = string.Empty;
        StatusKey = "Import_Failed";
        FailureMessage = _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");
        return true;
    }

    private async Task PreviewNextPilotQueueItemAsync(CancellationToken ct)
    {
        if (DiscardStalePilotQueue() || !HasPilotQueue)
        {
            return;
        }

        if (!CanWrite)
        {
            PilotQueueNotice = "توقف الطابور: لا توجد صلاحية اعتماد الاستيراد للمستخدم الحالي.";
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Forbidden));
            NotifyPilotQueueState();
            return;
        }

        PilotQueueFileItem? next = PilotQueueFiles.FirstOrDefault(
            file => file.Status == PilotQueueFileStatus.Pending);
        if (next is null)
        {
            ActivePilotQueueItem = null;
            NotifyPilotQueueState();
            return;
        }

        await PreviewPilotQueueItemAsync(next, ct).ConfigureAwait(true);
    }

    private async Task PreviewPilotQueueItemAsync(PilotQueueFileItem item, CancellationToken ct)
    {
        if (DiscardStalePilotQueue() || !HasPilotQueue || IsCommitOutcomeUncertain)
        {
            return;
        }

        PilotQueueSnapshot snapshot = _pilotQueueSnapshot!;
        long generation = snapshot.Generation;

        ActivePilotQueueItem = item;
        item.Status = PilotQueueFileStatus.Previewing;
        item.Note = null;
        NotifyPilotQueueState();

        using CancellationTokenSource linked = _pilotQueueCts is null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken)
            : CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken, _pilotQueueCts.Token);

        ClearActivePilotPreview();
        FilePath = item.Path;

        PilotQueuePreviewResult result;
        try
        {
            result = await PreviewPilotAsync(snapshot.Kind, item.Path, linked.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            result = PilotQueuePreviewResult.StaleOrCancelled;
        }

        // A superseded queue (context/account/session change, cancel, reset,
        // dispose) must never apply the late result to the new situation.
        if (generation != _pilotQueueGeneration || DiscardStalePilotQueue() || !ReferenceEquals(ActivePilotQueueItem, item))
        {
            return;
        }

        if (result == PilotQueuePreviewResult.StaleOrCancelled)
        {
            item.Status = PilotQueueFileStatus.Cancelled;
            item.Note = "أُلغيت معاينة هذا الملف.";
            ActivePilotQueueItem = null;
            CancelPilotQueueRemaining();
            ClearActivePilotPreview();
            FailureMessage = null;
            PilotQueueNotice = "تم إلغاء انتظار الطابور.";
            NotifyPilotQueueState();
            return;
        }

        item.SourceSha256 = _pilotPreviewSourceSha256;

        switch (result)
        {
            case PilotQueuePreviewResult.Ready:
                if (!string.IsNullOrWhiteSpace(item.SourceSha256)
                    && _pilotQueueCommittedSourceHashes.Contains(item.SourceSha256))
                {
                    // Same content already saved in this queue: never stage a second commit.
                    ClearActivePilotPreview();
                    item.Status = PilotQueueFileStatus.Duplicate;
                    item.Note = "محتوى هذا الملف حُفظ سابقًا في هذا الطابور.";
                    FailureMessage = item.Note;
                    StatusKey = "Import_Failed";
                }
                else
                {
                    item.Status = PilotQueueFileStatus.AwaitingReview;
                    item.Note = null;
                }

                break;
            case PilotQueuePreviewResult.Blocked:
                item.Status = PilotQueueFileStatus.Blocked;
                item.Note = Review is { Rejects.Count: > 0 } blockedReview
                    ? blockedReview.Rejects[0].Detail
                    : FailureMessage ?? _localizer.GetString("Import_ReviewBlocked");
                break;
            default:
                item.Status = PilotQueueFileStatus.Blocked;
                item.Note = FailureMessage;
                break;
        }

        NotifyPilotQueueState();
    }

    private async Task AdvancePilotQueueAfterCommitAsync(PilotQueueFileItem item, PilotQueueCommitResult disposition, CancellationToken ct)
    {
        if (!ReferenceEquals(ActivePilotQueueItem, item) || DiscardStalePilotQueue())
        {
            return;
        }

        switch (disposition)
        {
            case PilotQueueCommitResult.Committed:
                item.Status = PilotQueueFileStatus.Committed;
                item.Note = ImportResult is { } result
                    ? _localizer.GetString("Import_Batch_PerFileSaved", result.CommittedRows, result.SkippedRows)
                    : "تم الاعتماد";
                if (!string.IsNullOrWhiteSpace(item.SourceSha256))
                {
                    _pilotQueueCommittedSourceHashes.Add(item.SourceSha256);
                }

                ActivePilotQueueItem = null;
                NotifyPilotQueueState();
                if (ct.IsCancellationRequested)
                {
                    CancelPilotQueueRemaining();
                    return;
                }
                await PreviewNextPilotQueueItemAsync(ct).ConfigureAwait(true);
                break;
            case PilotQueueCommitResult.DefinitiveFailure:
                item.Status = PilotQueueFileStatus.Failed;
                item.Note = FailureMessage;
                NotifyPilotQueueState();
                break;
            case PilotQueueCommitResult.Uncertain:
                item.Status = PilotQueueFileStatus.Uncertain;
                item.Note = UncertainCommitMessage;
                NotifyPilotQueueState();
                break;
            default:
                // Not started or superseded: keep the item awaiting its manual decision.
                break;
        }
    }

    private async Task SkipActivePilotQueueItemAsync(CancellationToken ct)
    {
        PilotQueueFileItem? item = ActivePilotQueueItem;
        if (item is null || DiscardStalePilotQueue() || IsCommitOutcomeUncertain)
        {
            return;
        }

        if (item.Status is not (PilotQueueFileStatus.AwaitingReview or PilotQueueFileStatus.Blocked
                or PilotQueueFileStatus.Failed or PilotQueueFileStatus.Duplicate))
        {
            return;
        }

        item.Status = PilotQueueFileStatus.Skipped;
        item.Note = "تخطي صريح من المستخدم دون اعتماد.";
        ActivePilotQueueItem = null;
        ClearActivePilotPreview();
        FailureMessage = null;
        StatusKey = "Import_Idle";
        NotifyPilotQueueState();

        await PreviewNextPilotQueueItemAsync(ct).ConfigureAwait(true);
    }

    private void CancelPilotQueueRemaining()
    {
        if (!HasPilotQueue || IsCommitOutcomeUncertain)
        {
            return;
        }

        bool previewInFlight = ActivePilotQueueItem?.Status == PilotQueueFileStatus.Previewing;
        foreach (PilotQueueFileItem file in PilotQueueFiles.Where(
                     file => file.Status == PilotQueueFileStatus.Pending))
        {
            file.Status = PilotQueueFileStatus.Cancelled;
            file.Note = "أُلغي ضمن إلغاء المتبقي.";
        }

        PilotQueueNotice = "تم إلغاء المتبقي من الطابور.";

        if (previewInFlight)
        {
            PilotQueueFileItem item = ActivePilotQueueItem!;
            _pilotQueueGeneration++;
            _pilotQueueCts?.Cancel();
            item.Status = PilotQueueFileStatus.Cancelled;
            item.Note = "أُلغيت أثناء المعاينة.";
            ActivePilotQueueItem = null;
            ClearActivePilotPreview();
            FailureMessage = null;
        }

        NotifyPilotQueueState();
    }

    /// <summary>Closing the screen cancels only the waiting (pending/previewing) work.</summary>
    private void CancelPilotQueueWaitingOnClose()
    {
        if (!HasPilotQueue || IsCommitOutcomeUncertain)
        {
            return;
        }

        bool previewInFlight = ActivePilotQueueItem?.Status == PilotQueueFileStatus.Previewing;
        bool anyPending = PilotQueueFiles.Any(file => file.Status == PilotQueueFileStatus.Pending);
        if (!previewInFlight && !anyPending)
        {
            return;
        }

        foreach (PilotQueueFileItem file in PilotQueueFiles.Where(
                     file => file.Status == PilotQueueFileStatus.Pending))
        {
            file.Status = PilotQueueFileStatus.Cancelled;
            file.Note = "أُلغي عند إغلاق الشاشة.";
        }

        PilotQueueNotice = "أُلغي انتظار بقية ملفات الطابور عند إغلاق الشاشة.";

        if (previewInFlight)
        {
            PilotQueueFileItem item = ActivePilotQueueItem!;
            _pilotQueueGeneration++;
            _pilotQueueCts?.Cancel();
            item.Status = PilotQueueFileStatus.Cancelled;
            item.Note = "أُلغيت أثناء المعاينة عند إغلاق الشاشة.";
            ActivePilotQueueItem = null;
            ClearActivePilotPreview();
            FailureMessage = null;
        }

        NotifyPilotQueueState();
    }

    private void ClearPilotQueue()
    {
        _pilotQueueGeneration++;
        _pilotQueueCts?.Cancel();
        _pilotQueueCts?.Dispose();
        _pilotQueueCts = null;
        _pilotQueueSnapshot = null;
        _pilotQueueCommittedSourceHashes.Clear();
        foreach (PilotQueueFileItem file in PilotQueueFiles)
        {
            file.IsActive = false;
        }

        PilotQueueFiles.Clear();
        _activePilotQueueItem = null;
        OnPropertyChanged(nameof(ActivePilotQueueItem));
        PilotQueueNotice = string.Empty;
        NotifyPilotQueueState();
    }

    private void CancelPilotQueueOnDispose()
    {
        _pilotSession?.Measurements?.ClearImportQueue();
        _pilotQueueGeneration++;
        _pilotQueueCts?.Cancel();
        _pilotQueueCts?.Dispose();
        _pilotQueueCts = null;
        _pilotQueueSnapshot = null;
    }

    private void ClearActivePilotPreview()
    {
        DiscardSingleStage();
        ImportResult = null;
        Review = null;
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        ChangesConfirmed = false;
        ClearSwitchBanner();
    }
}
