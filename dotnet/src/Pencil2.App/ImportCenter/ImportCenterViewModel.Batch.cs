// Grades batch flow (design §8, R5): probe identities, group by (year, cycle),
// preview the active group file by file, then commit each ready file in its own
// transaction. The single-file flow stays available for every other card and for
// the view-model tests that preset a review.
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    private readonly INotesCcIdentityProbe? _identityProbe;
    private IAsyncRelayCommand _loadFilesCommand = null!;
    private IRelayCommand _chooseFolderCommand = null!;
    private IAsyncRelayCommand _commitAllCommand = null!;
    private IRelayCommand _cancelBatchCommand = null!;

    private IReadOnlyList<string> _pendingPaths = Array.Empty<string>();
    private IReadOnlyList<string> _batchPaths = Array.Empty<string>();
    private CancellationTokenSource? _batchCts;
    private BatchFileItem? _selectedBatchFile;
    private BatchGroupItem? _activeBatchGroup;
    private bool _isBatchRunning;
    private bool _includeSubfolders;
    private double _batchProgress;
    private string _batchProgressText = string.Empty;
    private string _batchNotice = string.Empty;
    private bool _changesConfirmed;

    public ObservableCollection<BatchFileItem> BatchFiles { get; } = new();

    /// <summary>Every (year, cycle) group except the active one (design §8.4).</summary>
    public ObservableCollection<BatchGroupItem> OtherBatchGroups { get; } = new();

    public ICommand LoadFilesCommand => _loadFilesCommand;
    public ICommand ChooseFolderCommand => _chooseFolderCommand;
    public ICommand CommitAllCommand => _commitAllCommand;
    public ICommand CancelBatchCommand => _cancelBatchCommand;

    public bool HasBatch => BatchFiles.Count > 0;

    public bool IsBatchRunning
    {
        get => _isBatchRunning;
        private set
        {
            if (SetProperty(ref _isBatchRunning, value))
            {
                OnPropertyChanged(nameof(IsCancelBatchVisible));
                _cancelBatchCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsCancelBatchVisible => _isBatchRunning;

    public bool IncludeSubfolders
    {
        get => _includeSubfolders;
        set => SetProperty(ref _includeSubfolders, value);
    }

    public double BatchProgress
    {
        get => _batchProgress;
        private set => SetProperty(ref _batchProgress, value);
    }

    public string BatchProgressText
    {
        get => _batchProgressText;
        private set => SetProperty(ref _batchProgressText, value);
    }

    public string BatchNotice
    {
        get => _batchNotice;
        private set
        {
            if (SetProperty(ref _batchNotice, value))
            {
                OnPropertyChanged(nameof(HasBatchNotice));
            }
        }
    }

    public bool HasBatchNotice => _batchNotice.Length > 0;

    public BatchFileItem? SelectedBatchFile
    {
        get => _selectedBatchFile;
        set
        {
            if (SetProperty(ref _selectedBatchFile, value))
            {
                ShowBatchFile(value);
            }
        }
    }

    public BatchGroupItem? ActiveBatchGroup
    {
        get => _activeBatchGroup;
        private set => SetProperty(ref _activeBatchGroup, value);
    }

    public bool ChangesConfirmed
    {
        get => _changesConfirmed;
        set
        {
            if (!CanEditPilotQueueConfirmation)
            {
                return;
            }

            if (SetProperty(ref _changesConfirmed, value))
            {
                // A changed confirmation is changed input: abandon any
                // pending pilot operation id instead of replaying it.
                _pilotCommitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                OnPropertyChanged(nameof(CanCommit));
                OnPropertyChanged(nameof(CanCommitBatch));
                _commitCommand.NotifyCanExecuteChanged();
                _commitAllCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsSingleReview => HasReview && !HasBatch && !HasAbsenceBatch;

    public bool IsSingleConfirmationVisible => IsSingleReview && RequiresChangeConfirmation;

    public bool IsBatchConfirmationVisible => HasBatch && RequiresChangeConfirmation;

    public bool RequiresChangeConfirmation =>
        (HasBatch ? BatchChangedCount : Review?.PprSummary?.Changed ?? Review?.Diff?.Changed ?? 0) > 0
        || (!HasBatch && (_destinationConfirmation is not null
            || string.Equals(_pilotDestinationStatus, "ConfirmationRequired", StringComparison.OrdinalIgnoreCase)
            || Review?.Warnings.Any(IsExplicitReviewAcknowledgement) == true));

    public string ConfirmationText
    {
        get
        {
            if (HasBatch)
            {
                return _localizer.GetString("Import_ConfirmChangesBatch", BatchChangedCount);
            }

            List<string> confirmations = [];
            if (Review?.Warnings.Any(warning => warning.Code == FetTimetableErrorCodes.ReplacesExisting) == true)
            {
                confirmations.Add(_localizer.GetString("Import_ConfirmFetReplacement"));
            }

            if (_destinationConfirmation is not null)
            {
                confirmations.Add(_destinationConfirmation);
            }
            else if (Review?.Warnings.Any(warning =>
                    string.Equals(warning.Code, ImportErrorCodes.InstitutionCodeMismatch, StringComparison.Ordinal)) == true)
            {
                confirmations.Add(_localizer.GetString("Import_ConfirmInstitutionMismatch"));
            }

            if (Review?.PprSummary is { Changed: > 0 } teachers)
            {
                confirmations.Add(_localizer.GetString("Import_ConfirmTeacherChanges", teachers.Changed));
            }

            return confirmations.Count > 0
                ? string.Join(" ", confirmations)
                : _localizer.GetString("Import_ConfirmChanges", Review?.Diff?.Changed ?? 0);
        }
    }

    private static bool IsExplicitReviewAcknowledgement(RowReject warning) =>
        warning.Code is FetTimetableErrorCodes.ReplacesExisting or ImportErrorCodes.InstitutionCodeMismatch;

    public int BatchReadyCount => BatchFiles.Count(file => file.Status == BatchFileStatus.Ready);
    public int BatchPendingCount => BatchFiles.Count(file => file.Status == BatchFileStatus.Pending);
    public int BatchDuplicateCount => BatchFiles.Count(file => file.Status == BatchFileStatus.Duplicate);
    public int BatchBlockedCount => BatchFiles.Count(file => file.Status is BatchFileStatus.Blocked or BatchFileStatus.Failed);
    public int BatchCommittedCount => BatchFiles.Count(file => file.Status == BatchFileStatus.Committed);

    public int BatchChangedCount => BatchFiles
        .Where(file => file.Status == BatchFileStatus.Ready)
        .Sum(file => file.Review?.Diff?.Changed ?? 0);

    public bool CanCommitBatch => !IsBusy && CanCommitBatchCore;

    private bool CanCommitBatchCore =>
        CanWrite &&
        ActiveBatchGroup?.Files.Any(file => file.CanCommit) == true &&
        (!RequiresChangeConfirmation || ChangesConfirmed) &&
        (!IsStaleFileWarningVisible || AcknowledgeStaleFile);

    public string BatchTitleText => _localizer.GetString("Import_Batch_Title");

    public string BatchIncludeSubfoldersText => _localizer.GetString("Import_Batch_IncludeSubfolders");

    public string BatchChooseFolderText => _localizer.GetString("Import_Btn_ChooseFolder");

    public string BatchCancelText => _localizer.GetString("Import_Batch_Cancel");

    public string BatchCommitAllText =>
        _localizer.GetString("Import_Batch_CommitAllCount", ActiveBatchGroup?.Files.Count(file => file.CanCommit) ?? 0);

    public string BatchSummary => BatchFiles.Count == 0
        ? string.Empty
        : _localizer.GetString(
            "Import_Batch_Summary",
            BatchFiles.Count,
            BatchReadyCount,
            BatchDuplicateCount,
            BatchBlockedCount,
            BatchPendingCount);

    /// <summary>
    /// The picker/drop/folder entry point. Grades uses the batch path when the
    /// identity probe is available; every other kind keeps the single-file path.
    /// </summary>
    internal async Task LoadFilesAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (SelectedCard?.IsEnabled != true || paths.Count == 0)
        {
            return;
        }

        if (IsPilotMode)
        {
            if (!CanEditPilotQueueConfirmation || _committingSingle)
            {
                return;
            }

            if (paths.Count > 1 && IsPilotQueueCard)
            {
                await LoadPilotQueueAsync(paths, ct).ConfigureAwait(true);
                return;
            }

            if (paths.Count > 1)
            {
                FailUnsupportedPilotOperation("استيراد الدفعات متعددة الملفات غير مدعوم في الوضع التجريبي للخادم المركزي.");
                return;
            }

            if (HasPilotQueue)
            {
                ClearPilotQueue();
                ClearActivePilotPreview();
            }

            FilePath = paths[0];
            await PreviewAsync(ct).ConfigureAwait(true);
            return;
        }

        if (SelectedCard.Kind == ImportKind.Grades && _identityProbe is not null)
        {
            await LoadBatchAsync(paths, ct).ConfigureAwait(true);
            return;
        }

        FilePath = paths[0];
        await PreviewAsync(ct).ConfigureAwait(true);
    }

    private async Task LoadPendingFilesAsync(CancellationToken ct)
    {
        IReadOnlyList<string> paths = _pendingPaths;
        _pendingPaths = Array.Empty<string>();
        await LoadFilesAsync(paths, ct).ConfigureAwait(true);
    }

    private void PickFolder()
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("استيراد المجلدات غير مدعوم في الوضع التجريبي للخادم المركزي.");
            return;
        }

        if (!CanChooseBatchFolder)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = _localizer.GetString("Import_Btn_ChooseFolder"),
            Multiselect = false,
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IReadOnlyList<string> paths = ImportBatchPlanner.CollectFolder(dialog.FolderName, IncludeSubfolders);
        if (paths.Count == 0)
        {
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString("Import_Batch_NoFiles");
            return;
        }

        if (IsAbsencesCard)
        {
            _pendingAbsenceBatchPaths = paths;
            _loadAbsencesBatchCommand.Execute(null);
        }
        else
        {
            _pendingPaths = paths;
            _loadFilesCommand.Execute(null);
        }
    }

    private void CancelBatch() => _batchCts?.Cancel();

    private void InitializeBatchCommands()
    {
        _loadFilesCommand = GuardedCommand(
            ct => LoadPendingFilesAsync(ct),
            () => !IsBusy && SelectedCard?.IsEnabled == true);
        _chooseFolderCommand = GuardedSyncCommand(
            PickFolder,
            () => !IsBusy && !IsAbsenceBatchRunning && CanChooseBatchFolder && SelectedCard?.IsEnabled == true);
        _commitAllCommand = GuardedCommand(
            ct => CommitAllAsync(ct),
            () => CanCommitBatch);
        _cancelBatchCommand = GuardedSyncCommand(CancelBatch, () => IsBatchRunning);

        BatchFiles.CollectionChanged += (_, _) => UpdateBatchState();
    }

    private async Task LoadBatchAsync(IReadOnlyList<string> paths, CancellationToken ct)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("استيراد دفعة النقط غير مدعوم في الوضع التجريبي للخادم المركزي.");
            return;
        }

        if (IsBatchRunning)
        {
            return;
        }

        IReadOnlyList<string> filtered = ImportBatchPlanner.FilterPaths(paths);
        if (filtered.Count == 0)
        {
            ClearBatch();
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString("Import_Batch_NoFiles");
            return;
        }

        using IDisposable busy = BeginBusy();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        _batchCts?.Dispose();
        _batchCts = cts;
        IsBatchRunning = true;
        ResetBatchState(filtered);
        try
        {
            await ProbeBatchAsync(cts.Token).ConfigureAwait(true);

            bool capacityExceeded = false;
            for (int pass = 0; pass < 2; pass++)
            {
                BatchGroupItem? active = await RouteBatchAsync(cts.Token).ConfigureAwait(true);

                (bool capacity, bool identityChanged) = active is null
                    ? (false, false)
                    : await PreviewBatchGroupAsync(active, canReroute: pass == 0, cts.Token).ConfigureAwait(true);
                capacityExceeded = capacity;

                // A workbook mutated between probe and preview invalidates the provisional
                // destination and duplicate decisions: recompute them once from the
                // re-probed identity and review whatever is still pending. A file that
                // changed before the preview and then stayed stable keeps its staged
                // preview, now bound to the verified fingerprint.
                if (!identityChanged || pass == 1)
                {
                    break;
                }
            }

            SelectBatchFileAfterPreview();
            StatusKey = BatchReadyCount > 0 ? "Import_ReviewReady" : "Import_ReviewBlocked";
            FailureMessage = BatchBlockedCount > 0 && BatchReadyCount == 0
                ? BatchFiles.FirstOrDefault(file => file.ErrorMessage is not null)?.ErrorMessage
                : null;
            if (!capacityExceeded)
            {
                BatchNotice = string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            BatchNotice = _localizer.GetString("Import_Batch_Cancelled");
            StatusKey = BatchReadyCount > 0 ? "Import_ReviewReady" : "Import_Idle";
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                BatchNotice = _localizer.GetString("Import_Batch_Cancelled");
                StatusKey = BatchReadyCount > 0 ? "Import_ReviewReady" : "Import_Idle";
            }
            else
            {
                StatusKey = "Import_Failed";
                FailureMessage = error.Message;
                BatchNotice = error.Message;
            }
        }
        finally
        {
            IsBatchRunning = false;
            BatchProgress = 0;
            BatchProgressText = string.Empty;
            if (ReferenceEquals(_batchCts, cts))
            {
                _batchCts = null;
            }

            cts.Dispose();
            UpdateBatchState();
        }
    }

    private void ResetBatchState(IReadOnlyList<string> paths)
    {
        DiscardSingleAndBatchStages();
        _batchPaths = paths;
        BatchFiles.Clear();
        OtherBatchGroups.Clear();
        SelectedBatchFile = null;
        ActiveBatchGroup = null;
        Review = null;
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();
        ClearSwitchBanner();
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        ChangesConfirmed = false;
        FailureMessage = null;
        BatchNotice = string.Empty;
        BatchProgress = 0;
        BatchProgressText = string.Empty;
        StatusKey = "Import_Idle";

        long sequence = 0;
        foreach (string path in paths)
        {
            BatchFiles.Add(new BatchFileItem(path, sequence++, _localizer));
        }

        FilePath = paths[0];
        UpdateBatchState();
    }

    private void ClearBatch()
    {
        DiscardSingleAndBatchStages();
        _batchCts?.Cancel();
        _batchPaths = Array.Empty<string>();
        BatchFiles.Clear();
        OtherBatchGroups.Clear();
        SelectedBatchFile = null;
        ActiveBatchGroup = null;
        Review = null;
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        ChangesConfirmed = false;
        BatchNotice = string.Empty;
        BatchProgress = 0;
        BatchProgressText = string.Empty;
        UpdateBatchState();
    }

    private void DiscardSingleAndBatchStages()
    {
        DiscardSingleStage();
        foreach (BatchFileItem existing in BatchFiles)
        {
            if (existing.Token is not null)
            {
                _pipeline.DiscardStage(existing.Token);
                existing.ClearStageToken();
            }
        }
    }

    private async Task ProbeBatchAsync(CancellationToken ct)
    {
        int total = BatchFiles.Count;
        for (int index = 0; index < total; index++)
        {
            ct.ThrowIfCancellationRequested();
            BatchFileItem item = BatchFiles[index];
            BatchProgressText = _localizer.GetString("Import_Batch_ProbeProgress", index + 1, total);
            BatchProgress = (double)index / total;

            await ProbeItemAsync(item, ct).ConfigureAwait(true);

            BatchProgress = (double)(index + 1) / total;
        }
    }

    /// <summary>
    /// Probes one file and stores the identity together with its workbook fingerprint.
    /// Returns null (and marks the item) when the probe fails.
    /// </summary>
    private async Task<NotesCcIdentityProbeResult?> ProbeItemAsync(BatchFileItem item, CancellationToken ct)
    {
        try
        {
            NotesCcIdentityProbeResult result = await _identityProbe!
                .ReadIdentityAsync(item.Path, ct)
                .ConfigureAwait(true);
            item.SetIdentity(result.Identity, result.SourceSha256);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ImportTemplateException)
        {
            item.ApplyProbeFailure(
                ImportErrorCodes.TemplateUnknown,
                _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.TemplateUnknown)));
        }
        catch (InvalidDataException)
        {
            item.ApplyProbeFailure(
                ImportErrorCodes.TemplateUnknown,
                _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.TemplateUnknown)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Failed to read batch file {FilePath} during identity probe", item.Path);
            item.ApplyProbeFailure(
                ImportErrorCodes.FileReadError,
                _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.FileReadError)));
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                throw new OperationCanceledException();
            }

            item.ApplyProbeFailure(
                ImportErrorCodes.FileReadError,
                error.Kind is ErrorKind.Expected or ErrorKind.Known
                    ? error.Message
                    : _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.FileReadError)) + error.ReferenceSuffix);
        }

        return null;
    }

    /// <summary>
    /// A fingerprinted probe requires the same source fingerprint at preview.
    /// </summary>
    private static bool IsProbeBoundToPreview(BatchFileItem item, ImportPreview preview) =>
        !string.IsNullOrWhiteSpace(item.SourceSha256)
        && string.Equals(item.SourceSha256, preview.SourceSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Re-probes a file whose workbook changed between the probe and the preview.
    /// True only when the fresh fingerprint matches the staged preview's source hash,
    /// so the accepted preview and the (updated) routing identity describe the same bytes.
    /// </summary>
    private async Task<bool> TryReprobeItemAsync(
        BatchFileItem item,
        ImportPreview preview,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(preview.SourceSha256))
        {
            return false;
        }

        NotesCcIdentityProbeResult? result = await ProbeItemAsync(item, ct).ConfigureAwait(true);
        return result is not null
            && string.Equals(result.SourceSha256, preview.SourceSha256, StringComparison.OrdinalIgnoreCase);
    }

    private async Task PrepareBatchGroupsAsync(
        IReadOnlyList<BatchGroupItem> groups,
        CancellationToken ct)
    {
        IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)> cycles =
            Array.Empty<(string, string, bool, string)>();
        bool cycleListAvailable = false;
        UserError? cycleListError = null;
        if (_cycleProvider is not null)
        {
            try
            {
                cycles = await _cycleProvider.ListAsync(ct).ConfigureAwait(true);
                cycleListAvailable = true;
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

                cycleListError = error;
                cycleListAvailable = false;
            }
        }

        foreach (BatchGroupItem group in groups)
        {
            if (!group.IsKnownCycle)
            {
                group.CanSwitch = false;
                group.NotAllowedText = _localizer.GetString("Import_Batch_CycleUnknown");
                continue;
            }

            (string CycleCode, string LabelAr, bool IsActive, string Capability) match = cycles
                .FirstOrDefault(cycle => string.Equals(
                    cycle.CycleCode, group.CycleCode, StringComparison.OrdinalIgnoreCase));
            if (match.CycleCode is not null && !string.IsNullOrWhiteSpace(match.LabelAr))
            {
                group.CycleLabelAr = match.LabelAr;
            }

            bool allowed = cycleListAvailable
                && match.CycleCode is not null;
            group.CanSwitch = allowed;
            group.NotAllowedText = allowed
                ? string.Empty
                : cycleListError is { Kind: ErrorKind.Expected or ErrorKind.Known }
                    ? cycleListError.Message
                    : _localizer.GetString("Import_Switch_CycleNotAllowed") + (cycleListError?.ReferenceSuffix ?? string.Empty);
            if (!allowed)
            {
                continue;
            }

            try
            {
                int count = await _studentRepo
                    .CountTotalAsync(group.SchoolYear, group.CycleCode, ct)
                    .ConfigureAwait(true);
                if (count == 0)
                {
                    group.StudentsNote = _localizer.GetString("Import_Switch_NoStudents", group.TargetText);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Advisory only: the switch itself is still offered.
                Log.Warning(ex, "Failed to count students for batch group {SchoolYear} {CycleCode}", group.SchoolYear, group.CycleCode);
            }
        }

    }

    /// <summary>
    /// Assigns destinations, marks duplicates, builds the (year, cycle) groups and picks
    /// the active one. Provisional decisions from an earlier pass are invalidated first,
    /// so a re-probed identity cannot reuse its earlier destination or duplicate mark.
    /// </summary>
    private async Task<BatchGroupItem?> RouteBatchAsync(CancellationToken ct)
    {
        var tokensBeforeReroute = new Dictionary<string, ImportStageToken>(StringComparer.OrdinalIgnoreCase);
        foreach (BatchFileItem item in BatchFiles)
        {
            bool provisional = item.Status == BatchFileStatus.Duplicate
                || (item.Status == BatchFileStatus.Blocked
                    && item.Detail == ImportErrorCodes.CycleMismatch);
            if (provisional && item.Identity is not null)
            {
                if (item.Token is not null)
                {
                    _pipeline.DiscardStage(item.Token);
                    item.ClearStageToken();
                }

                item.ResetToPending();
            }
            else if (item.Token is not null)
            {
                tokensBeforeReroute[item.Path] = item.Token;
            }
        }

        foreach (BatchFileItem item in BatchFiles.Where(file => file.Identity is not null))
        {
            ImportBatchPlanner.AssignDestination(item);
        }

        ImportBatchPlanner.MarkDuplicates(
            BatchFiles,
            (duplicate, newest) => _localizer.GetString("Import_Batch_DuplicateOf", newest.FileName));

        foreach (BatchFileItem item in BatchFiles.Where(file =>
                     file.Identity is not null &&
                     file.Status != BatchFileStatus.Duplicate &&
                     file.GroupCycleCode.Length == 0))
        {
            item.MarkBlocked(
                ImportErrorCodes.CycleMismatch,
                _localizer.GetString("Import_Batch_CycleUnknown"));
        }

        IReadOnlyList<BatchGroupItem> groups = ImportBatchPlanner.BuildGroups(BatchFiles, _localizer);
        await PrepareBatchGroupsAsync(groups, ct).ConfigureAwait(true);
        BatchGroupItem? active = ImportBatchCoordinator.ChooseActiveGroup(
            groups,
            group => group.SchoolYear,
            group => group.CycleCode,
            group => group.ImportableCount,
            Context.SchoolYear,
            Context.CycleCode);
        foreach (BatchFileItem item in BatchFiles)
        {
            if (!tokensBeforeReroute.TryGetValue(item.Path, out ImportStageToken? previousToken)
                || (item.CanCommit && active?.Files.Contains(item) == true))
            {
                continue;
            }

            _pipeline.DiscardStage(previousToken);
            if (item.CanCommit)
            {
                item.ResetToPending();
            }
        }

        ActiveBatchGroup = active;

        OtherBatchGroups.Clear();
        foreach (BatchGroupItem group in groups)
        {
            group.IsActive = ReferenceEquals(group, active);
            if (!group.IsActive && group.ImportableCount > 0)
            {
                OtherBatchGroups.Add(group);
            }
        }

        return active;
    }

    private async Task<(bool CapacityExceeded, bool IdentityChanged)> PreviewBatchGroupAsync(
        BatchGroupItem group,
        bool canReroute,
        CancellationToken ct)
    {
        List<BatchFileItem> files = group.Files
            .Where(file => file.Status == BatchFileStatus.Pending)
            .ToList();
        int total = files.Count;
        bool capacityExceeded = false;
        bool identityChanged = false;
        for (int index = 0; index < total; index++)
        {
            ct.ThrowIfCancellationRequested();
            BatchFileItem item = files[index];
            BatchProgressText = _localizer.GetString("Import_Batch_PreviewProgress", index + 1, total);
            BatchProgress = (double)index / Math.Max(total, 1);

            try
            {
                ImportPreview preview = await _pipeline
                    .PreviewAsync(ImportKind.Grades, item.Path, Context, ct)
                    .ConfigureAwait(true);
                if (ct.IsCancellationRequested)
                {
                    if (preview.Token is not null)
                    {
                        _pipeline.DiscardStage(preview.Token);
                    }
                    ct.ThrowIfCancellationRequested();
                }

                if ((preview.Review is not null || preview.SourceSha256 is not null)
                    && !IsProbeBoundToPreview(item, preview))
                {
                    _pipeline.DiscardStage(preview.Token);
                    if (canReroute && await TryReprobeItemAsync(item, preview, ct).ConfigureAwait(true))
                    {
                        ct.ThrowIfCancellationRequested();
                        item.ResetToPending();
                        identityChanged = true;
                    }
                    else if (item.Status != BatchFileStatus.Failed)
                    {
                        var failure = new ImportFailure(
                            ImportErrorCodes.SourceChanged, ImportSaveState.NoneSaved, item.FileName, []);
                        item.ApplyPreviewFailure(failure, LocalizeFailure(failure));
                    }
                }
                else if (preview.Failure is not null)
                {
                    if (preview.Token is not null)
                    {
                        _pipeline.DiscardStage(preview.Token);
                    }

                    string message = LocalizeFailure(preview.Failure);
                    item.ApplyPreviewFailure(preview.Failure, message);
                    if (preview.Failure.Code == ImportErrorCodes.StageCapacityExceeded)
                    {
                        BatchNotice = message;
                        capacityExceeded = true;
                        break;
                    }

                    if (preview.Failure.Switch is not null && !IsSwitchBannerVisible)
                    {
                        await PrepareSwitchBannerAsync(preview.Failure.Switch, ct).ConfigureAwait(true);
                    }
                }
                else if (preview.Review is not null)
                {
                    ImportStageToken? token = preview.Token;
                    if (!preview.Review.CanCommit)
                    {
                        _pipeline.DiscardStage(token);
                        token = null;
                    }

                    item.ApplyPreview(preview.Review, token);
                    if (preview.Review.Diff is not null)
                    {
                        item.Destination = preview.Review.Diff.Destination;
                    }

                    RowReject? stale = preview.Review.Warnings
                        .FirstOrDefault(warning => warning.Code == "STALE_FILE");
                    if (stale is not null)
                    {
                        IsStaleFileWarningVisible = true;
                        StaleFileWarningMessage = stale.Detail
                            ?? _localizer.GetString("Import_StaleFile_Warning");
                    }
                }
                else
                {
                    if (preview.Token is not null)
                    {
                        _pipeline.DiscardStage(preview.Token);
                    }

                    var failure = new ImportFailure(
                        ImportErrorCodes.Unknown,
                        ImportSaveState.NoneSaved,
                        item.FileName,
                        Array.Empty<string>());
                    item.ApplyPreviewFailure(
                        failure,
                        _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Unknown)));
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
                    throw new OperationCanceledException();
                }

                var failure = new ImportFailure(
                    ImportErrorCodes.FileReadError,
                    ImportSaveState.NoneSaved,
                    item.FileName,
                    Array.Empty<string>());
                item.ApplyPreviewFailure(failure, error.Message);
            }

            BatchProgress = (double)(index + 1) / Math.Max(total, 1);
        }

        return (capacityExceeded, identityChanged);
    }

    private void SelectBatchFileAfterPreview()
    {
        SelectedBatchFile =
            BatchFiles.FirstOrDefault(file => file.Status == BatchFileStatus.Ready)
            ?? BatchFiles.FirstOrDefault(file => file.Review is not null)
            ?? BatchFiles.FirstOrDefault();
    }

    private void ShowBatchFile(BatchFileItem? item)
    {
        if (item is null)
        {
            Review = null;
            Rejects.Clear();
            ReviewWarnings.Clear();
            FilteredRejects.Clear();
            UnmappableCodes.Clear();
            OnPropertyChanged(nameof(IsSingleReview));
            OnPropertyChanged(nameof(IsSingleConfirmationVisible));
            OnPropertyChanged(nameof(RequiresChangeConfirmation));
            OnPropertyChanged(nameof(ConfirmationText));
            return;
        }

        FilePath = item.Path;
        Review = item.Review;
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();
        if (item.Review is not null)
        {
            foreach (RowReject warning in item.Review.Warnings)
            {
                ReviewWarnings.Add(warning);
            }

            foreach (string code in item.Review.UnmappableCodes)
            {
                UnmappableCodes.Add(code);
            }
        }

        // For a committed file the shared report reads the item's actual
        // commit rejects; before commit it reads the preview rejects.
        RefreshReportRejectList();
        FailureMessage = item.Status is BatchFileStatus.Blocked or BatchFileStatus.Failed
            ? item.ErrorMessage
            : null;
        StatusKey = item.Status switch
        {
            BatchFileStatus.Ready => "Import_ReviewReady",
            BatchFileStatus.Committed => "Import_Committed",
            BatchFileStatus.Failed when item.CommitFailure is { OutcomeConfirmed: false } => "Import_Attempt_Started",
            BatchFileStatus.Blocked or BatchFileStatus.Failed => "Import_Failed",
            _ => "Import_Idle",
        };
        OnPropertyChanged(nameof(IsSingleReview));
        OnPropertyChanged(nameof(IsSingleConfirmationVisible));
        OnPropertyChanged(nameof(RequiresChangeConfirmation));
        OnPropertyChanged(nameof(ConfirmationText));
    }

    private async Task CommitAllAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("اعتماد دفعة النقط غير مدعوم في الوضع التجريبي للخادم المركزي.");
            return;
        }

        // The guarded command has already entered its busy scope; the public
        // CanCommitBatch includes !IsBusy for the button, so the method checks the
        // core rule instead.
        if (!CanCommitBatchCore)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        _batchCts?.Dispose();
        _batchCts = cts;
        IsBatchRunning = true;
        ImportContext context = Context;
        List<BatchFileItem> ready = ActiveBatchGroup!.Files.Where(file => file.CanCommit).ToList();
        int committed = 0;
        bool wasCancelled = false;
        bool isCurrentRun = true;
        try
        {
            for (int index = 0; index < ready.Count; index++)
            {
                if (cts.IsCancellationRequested)
                {
                    break;
                }

                BatchFileItem item = ready[index];
                BatchProgressText = _localizer.GetString(
                    "Import_Batch_CommitProgress", index + 1, ready.Count);
                BatchProgress = (double)index / Math.Max(ready.Count, 1);
                ImportStageToken token = item.Token!;
                try
                {
                    var (result, failure) = await _pipeline
                        .CommitAsync(token, ChangesConfirmed, cts.Token)
                        .ConfigureAwait(true);
                    if (!ReferenceEquals(_batchCts, cts) || context != Context || !BatchFiles.Contains(item))
                    {
                        return;
                    }
                    if (result is not null)
                    {
                        item.ApplyCommitResult(
                            result,
                            WithAttemptId(_localizer.GetString(
                                "Import_Batch_PerFileSaved",
                                result.CommittedRows,
                                result.SkippedRows), result.ImportBatchId));
                        if (ReferenceEquals(SelectedBatchFile, item))
                        {
                            RefreshReportRejectList();
                        }

                        committed++;
                    }
                    else if (failure is not null)
                    {
                        item.ClearStageToken();
                        item.ApplyCommitFailure(failure, LocalizeFailure(failure));
                    }
                    else
                    {
                        item.ClearStageToken();
                        item.ApplyCommitFailure(
                            null,
                            _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Unknown)));
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (context != Context || !BatchFiles.Contains(item))
                    {
                        return;
                    }
                    UserError error = DescribeError(ex);
                    if (error.Kind == ErrorKind.Cancelled)
                    {
                        throw new OperationCanceledException();
                    }

                    item.ClearStageToken();
                    item.ApplyCommitFailure(null, error.Message);
                }
                finally
                {
                    // A cleared item no longer owns a claim that was released after cancellation.
                    if (item.Token != token)
                    {
                        _pipeline.DiscardStage(token);
                    }
                }

                BatchProgress = (double)(index + 1) / Math.Max(ready.Count, 1);
                UpdateBatchState();
            }
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            if (ReferenceEquals(_batchCts, cts))
            {
                BatchNotice = _localizer.GetString("Import_Batch_Cancelled");
            }
        }
        finally
        {
            wasCancelled |= cts.IsCancellationRequested;
            isCurrentRun = ReferenceEquals(_batchCts, cts);
            if (isCurrentRun)
            {
                IsBatchRunning = false;
                BatchProgress = 0;
                BatchProgressText = string.Empty;
                _batchCts = null;
            }
            cts.Dispose();
        }

        if (!isCurrentRun || context != Context)
        {
            return;
        }
        ChangesConfirmed = false;
        if (committed > 0)
        {
            StatusKey = "Import_Committed";
            BatchNotice = _localizer.GetString("Import_Batch_CommitSummary", committed, ready.Count);
            FailureMessage = null;
            _prompts.Toast(BatchNotice);
            await RefreshStateAsync(ct).ConfigureAwait(true);
        }
        else if (wasCancelled)
        {
            BatchNotice = _localizer.GetString("Import_Batch_Cancelled");
            StatusKey = "Import_Idle";
        }
        else
        {
            StatusKey = "Import_Failed";
            FailureMessage = BatchFiles.FirstOrDefault(file => file.Status == BatchFileStatus.Failed)?.ErrorMessage;
            BatchNotice = _localizer.GetString("Import_Batch_CommitSummary", 0, ready.Count);
            await RefreshAttemptHistoryAfterFailureAsync(Context, ct).ConfigureAwait(true);
        }

        UpdateBatchState();
    }

    private string LocalizeFailure(ImportFailure failure)
    {
        string message = failure.OutcomeConfirmed
            ? LocalizeImportError(failure.Code)
            : _localizer.GetString("Import_Attempt_Started");
        if (failure.Details.Count > 0)
        {
            message += "\n" + string.Join("\n", failure.Details);
        }

        return WithAttemptId(message, failure.ImportBatchId);
    }

    private void UpdateBatchState()
    {
        OnPropertyChanged(nameof(HasBatch));
        OnPropertyChanged(nameof(IsSingleReview));
        OnPropertyChanged(nameof(BatchReadyCount));
        OnPropertyChanged(nameof(BatchPendingCount));
        OnPropertyChanged(nameof(BatchDuplicateCount));
        OnPropertyChanged(nameof(BatchBlockedCount));
        OnPropertyChanged(nameof(BatchCommittedCount));
        OnPropertyChanged(nameof(BatchChangedCount));
        OnPropertyChanged(nameof(RequiresChangeConfirmation));
        OnPropertyChanged(nameof(IsSingleConfirmationVisible));
        OnPropertyChanged(nameof(IsBatchConfirmationVisible));
        OnPropertyChanged(nameof(ConfirmationText));
        OnPropertyChanged(nameof(CanCommitBatch));
        OnPropertyChanged(nameof(BatchSummary));
        OnPropertyChanged(nameof(BatchCommitAllText));
        OnPropertyChanged(nameof(CanCommit));
        _commitAllCommand.NotifyCanExecuteChanged();
        _loadFilesCommand.NotifyCanExecuteChanged();
    }

    public override void Dispose()
    {
        ClearStudentAccessHandoffOnDispose();
        CancelPilotQueueOnDispose();
        InvalidatePendingPreview();
        _batchCts?.Cancel();
        _batchCts?.Dispose();
        _batchCts = null;
        _absenceBatchCts?.Cancel();
        _absenceBatchCts?.Dispose();
        _absenceBatchCts = null;
        base.Dispose();
    }
}
