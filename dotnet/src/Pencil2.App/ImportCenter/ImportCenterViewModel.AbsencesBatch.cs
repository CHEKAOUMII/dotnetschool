using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed record AbsenceBatchGroupSummary(string TargetText, string FilesText);

public sealed partial class ImportCenterViewModel
{
    private IAsyncRelayCommand _commitAllAbsencesCommand = null!;
    private IAsyncRelayCommand _loadAbsencesBatchCommand = null!;
    private IRelayCommand _cancelAbsenceBatchCommand = null!;
    private IRelayCommand _clearAbsenceBatchCommand = null!;
    private IReadOnlyList<string>? _pendingAbsenceBatchPaths;

    private readonly IMassarAbsenceIdentityProbe? _absenceIdentityProbe;
    private string? _activeAbsenceGroupKey;

    public IReadOnlyList<string>? PendingAbsenceBatchPaths
    {
        get => _pendingAbsenceBatchPaths;
        set => _pendingAbsenceBatchPaths = value;
    }

    private CancellationTokenSource? _absenceBatchCts;
    private AbsenceBatchItem? _selectedAbsenceBatchFile;
    private bool _isAbsenceBatchRunning;
    private double _absenceBatchProgress;
    private string _absenceBatchProgressText = string.Empty;
    private string _absenceBatchSummary = string.Empty;
    private string _absenceBatchToast = string.Empty;

    public ObservableCollection<AbsenceBatchItem> AbsenceBatchFiles { get; } = new();
    public ObservableCollection<AbsenceBatchGroupSummary> OtherAbsenceBatchGroups { get; } = new();

    public IAsyncRelayCommand CommitAllAbsencesCommand => _commitAllAbsencesCommand;
    public IAsyncRelayCommand LoadAbsencesBatchCommand => _loadAbsencesBatchCommand;
    public IRelayCommand CancelAbsenceBatchCommand => _cancelAbsenceBatchCommand;
    public IRelayCommand ClearAbsenceBatchCommand => _clearAbsenceBatchCommand;

    public bool HasAbsenceBatch => AbsenceBatchFiles.Count > 0;

    public bool IsAbsenceBatchRunning
    {
        get => _isAbsenceBatchRunning;
        private set
        {
            if (SetProperty(ref _isAbsenceBatchRunning, value))
            {
                OnPropertyChanged(nameof(IsCancelAbsenceBatchVisible));
                _commitAllAbsencesCommand?.NotifyCanExecuteChanged();
                _cancelAbsenceBatchCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsCancelAbsenceBatchVisible => _isAbsenceBatchRunning;

    public double AbsenceBatchProgress
    {
        get => _absenceBatchProgress;
        private set => SetProperty(ref _absenceBatchProgress, value);
    }

    public string AbsenceBatchProgressText
    {
        get => _absenceBatchProgressText;
        private set => SetProperty(ref _absenceBatchProgressText, value);
    }

    public string AbsenceBatchSummary
    {
        get => _absenceBatchSummary;
        private set => SetProperty(ref _absenceBatchSummary, value);
    }

    public string AbsenceBatchToast
    {
        get => _absenceBatchToast;
        private set
        {
            if (SetProperty(ref _absenceBatchToast, value))
            {
                OnPropertyChanged(nameof(HasAbsenceBatchToast));
            }
        }
    }

    public bool HasAbsenceBatchToast => !string.IsNullOrEmpty(_absenceBatchToast);

    public AbsenceBatchItem? SelectedAbsenceBatchFile
    {
        get => _selectedAbsenceBatchFile;
        set
        {
            if (SetProperty(ref _selectedAbsenceBatchFile, value))
            {
                ShowAbsenceBatchFile(value);
            }
        }
    }

    private void InitializeAbsenceBatchCommands()
    {
        _commitAllAbsencesCommand = GuardedCommand(
            ct => CommitAllAbsencesAsync(ct),
            () => !IsBusy && !IsAbsenceBatchRunning && CanWrite
                && AbsenceBatchFiles.Any(f => f.CanCommit && IsAbsenceCommitEligible(f, _activeAbsenceGroupKey)));

        _loadAbsencesBatchCommand = GuardedCommand(
            async ct =>
            {
                if (_pendingAbsenceBatchPaths is { Count: > 0 } paths)
                {
                    await LoadAbsencesBatchAsync(paths, ct).ConfigureAwait(true);
                }
            },
            () => !IsBusy && !IsAbsenceBatchRunning);

        _cancelAbsenceBatchCommand = GuardedSyncCommand(
            CancelAbsenceBatch,
            () => IsAbsenceBatchRunning);

        _clearAbsenceBatchCommand = GuardedSyncCommand(
            ClearAbsenceBatch,
            () => !IsBusy && !IsAbsenceBatchRunning && HasAbsenceBatch);
    }

    private void CancelAbsenceBatch()
    {
        _absenceBatchCts?.Cancel();
    }

    public void ClearAbsenceBatch()
    {
        DiscardSingleStage();
        _absenceBatchCts?.Cancel();
        _absenceBatchCts?.Dispose();
        _absenceBatchCts = null;
        IsAbsenceBatchRunning = false;
        DiscardAbsenceBatchStages();
        _activeAbsenceGroupKey = null;

        AbsenceBatchFiles.Clear();
        OtherAbsenceBatchGroups.Clear();
        SelectedAbsenceBatchFile = null;
        AbsenceBatchSummary = string.Empty;
        AbsenceBatchToast = string.Empty;
        AbsenceBatchProgress = 0;
        AbsenceBatchProgressText = string.Empty;
        OnPropertyChanged(nameof(HasAbsenceBatch));
        OnPropertyChanged(nameof(IsSingleReview));
        _commitAllAbsencesCommand?.NotifyCanExecuteChanged();
        _clearAbsenceBatchCommand?.NotifyCanExecuteChanged();
    }

    private void DiscardAbsenceBatchStages()
    {
        foreach (AbsenceBatchItem existing in AbsenceBatchFiles)
        {
            if (existing.StageToken is not null)
            {
                _pipeline.DiscardStage(existing.StageToken);
                existing.StageToken = null;
            }
        }
    }

    private void ShowAbsenceBatchFile(AbsenceBatchItem? item)
    {
        if (item is null)
        {
            Review = null;
            Rejects.Clear();
            ReviewWarnings.Clear();
            FilteredRejects.Clear();
            UnmappableCodes.Clear();
            OnPropertyChanged(nameof(IsSingleReview));
            return;
        }

        FilePath = item.Path;
        Review = item.Review;
        FailureMessage = item.Failure is { } f
            ? item.Note ?? LocalizeFailure(f)
            : (item.Status is AbsenceBatchStatus.Blocked or AbsenceBatchStatus.Failed ? item.Note : null);

        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        UnmappableCodes.Clear();

        if (item.Review is not null)
        {
            foreach (RowReject reject in item.Review.Rejects)
            {
                Rejects.Add(reject);
            }

            foreach (RowReject warning in item.Review.Warnings)
            {
                ReviewWarnings.Add(warning);
            }

            foreach (string code in item.Review.UnmappableCodes)
            {
                UnmappableCodes.Add(code);
            }
        }

        ApplyRejectFilter();
        OnPropertyChanged(nameof(IsSingleReview));
    }

    public async Task LoadAbsencesBatchAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("استيراد دفعة الغياب غير مدعوم في الوضع التجريبي للخادم المركزي.");
            return;
        }

        if (paths is null || paths.Count == 0)
        {
            return;
        }

        var validPaths = paths
            .Where(p => !string.IsNullOrWhiteSpace(p)
                     && File.Exists(p)
                     && string.Equals(Path.GetExtension(p), ".xlsx", StringComparison.OrdinalIgnoreCase)
                     && !Path.GetFileName(p).StartsWith("~$", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (validPaths.Count == 0)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        IsAbsenceBatchRunning = true;
        AbsenceBatchToast = string.Empty;
        DiscardSingleStage();
        DiscardAbsenceBatchStages();
        _activeAbsenceGroupKey = null;

        AbsenceBatchFiles.Clear();
        OtherAbsenceBatchGroups.Clear();
        SelectedAbsenceBatchFile = null;
        OnPropertyChanged(nameof(HasAbsenceBatch));
        OnPropertyChanged(nameof(IsSingleReview));
        var batchItems = validPaths
            .Select(path => new AbsenceBatchItem(path, File.GetLastWriteTimeUtc(path), _localizer))
            .ToList();
        foreach (AbsenceBatchItem batchItem in batchItems)
        {
            AbsenceBatchFiles.Add(batchItem);
        }

        _absenceBatchCts?.Cancel();
        _absenceBatchCts?.Dispose();
        var batchCts = new CancellationTokenSource();
        _absenceBatchCts = batchCts;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken, batchCts.Token);
        CancellationToken linkedCt = linkedCts.Token;

        try
        {
            // With a probe, files are grouped by (data year, cycle) first and
            // only the active group is previewed/staged. Without one (probe not
            // wired yet) every file is previewed under the current destination,
            // exactly as before.
            bool capacityExceeded = _absenceIdentityProbe is not null
                ? await LoadAbsencesBatchWithProbeAsync(batchItems, linkedCt).ConfigureAwait(true)
                : await PreviewAbsenceBatchItemsAsync(batchItems, linkedCt).ConfigureAwait(true);

            ApplyAbsencesDeduplication();

            AbsenceBatchProgress = 1.0;
            AbsenceBatchProgressText = $"{AbsenceBatchFiles.Count} / {AbsenceBatchFiles.Count}";
            if (!capacityExceeded)
            {
                UpdateAbsenceBatchSummary();
            }

            SelectedAbsenceBatchFile = AbsenceBatchFiles.FirstOrDefault(f => f.IsReady)
                ?? AbsenceBatchFiles.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_absenceBatchCts, batchCts))
            {
                AbsenceBatchSummary = "تم إلغاء معاينة الدفعة.";
            }
        }
        finally
        {
            if (ReferenceEquals(_absenceBatchCts, batchCts))
            {
                IsAbsenceBatchRunning = false;
                _absenceBatchCts = null;
                _commitAllAbsencesCommand.NotifyCanExecuteChanged();
                _clearAbsenceBatchCommand.NotifyCanExecuteChanged();
            }

            batchCts.Dispose();
        }
    }

    /// <summary>
    /// Probe-first load: identity each file, dedupe identity-aware, then stage
    /// only the active (data year, cycle) group. Other groups become blocked
    /// with destination guidance; files whose identity evidence is insufficient
    /// still reach an explicit preview when their group is the chosen fallback.
    /// Returns true when staging stopped on a stage-capacity refusal.
    /// </summary>
    private async Task<bool> LoadAbsencesBatchWithProbeAsync(
        List<AbsenceBatchItem> items,
        CancellationToken ct)
    {
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            AbsenceBatchItem item = items[i];
            AbsenceBatchProgress = (double)i / Math.Max(items.Count, 1);
            AbsenceBatchProgressText = $"{i + 1} / {items.Count}: {item.FileName}";
            await ProbeAbsenceItemAsync(item, ct).ConfigureAwait(true);
        }

        ApplyAbsencesDeduplication();

        var groups = items
            .Where(item => item.Identity is not null && item.Status == AbsenceBatchStatus.Pending)
            .Select(item => AbsenceBatchPlanner.ResolveDestination(item.Identity!))
            .GroupBy(destination => destination.GroupKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => (Destination: group.First(), ImportableCount: group.Count()))
            .ToList();

        AbsenceBatchDestination? activeDestination = AbsenceBatchPlanner.ChooseActiveDestination(
            groups, Context.SchoolYear, Context.CycleCode);
        _activeAbsenceGroupKey = activeDestination?.GroupKey;

        foreach (var (destination, count) in groups.Where(group => group.Destination.IsKnownCycle
                     && !string.Equals(group.Destination.GroupKey, _activeAbsenceGroupKey, StringComparison.OrdinalIgnoreCase)))
        {
            OtherAbsenceBatchGroups.Add(new AbsenceBatchGroupSummary(
                BuildAbsenceTargetGuidance(destination.SchoolYear, destination.CycleLabelAr),
                _localizer.GetString("Import_Batch_GroupFiles", count)));
        }

        foreach (AbsenceBatchItem item in items)
        {
            if (item.Identity is null || item.Status != AbsenceBatchStatus.Pending)
            {
                continue;
            }

            bool isActive = activeDestination is not null
                && string.Equals(item.GroupKey, activeDestination.GroupKey, StringComparison.OrdinalIgnoreCase);
            item.IsInActiveGroup = isActive;
            if (!isActive)
            {
                MarkAbsenceItemNonActive(item);
            }
        }

        var activeItems = items
            .Where(item => item.Status == AbsenceBatchStatus.Pending && item.IsInActiveGroup)
            .ToList();
        return await PreviewAbsenceBatchItemsAsync(activeItems, ct).ConfigureAwait(true);
    }

    private async Task ProbeAbsenceItemAsync(AbsenceBatchItem item, CancellationToken ct)
    {
        try
        {
            MassarAbsenceIdentityProbeResult result = await _absenceIdentityProbe!
                .ReadIdentityAsync(item.Path, ct)
                .ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(result.SourceSha256))
            {
                BlockChangedAbsenceSource(item);
                return;
            }

            ApplyProbeIdentity(item, result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ImportReadException ex) when (ex.Code == ImportErrorCodes.AbsenceSummaryNotImportable)
        {
            // L4 establishment summaries stay refused, as in the full reader.
            item.Layout = "L4";
            item.Status = AbsenceBatchStatus.Blocked;
            item.Note = DescribeError(ex).Message;
        }
        catch (ImportTemplateException)
        {
            item.Status = AbsenceBatchStatus.Blocked;
            item.Note = _localizer.GetString(
                ImportErrorCodes.MessageKey(ImportErrorCodes.TemplateUnknown));
        }
        catch (InvalidDataException)
        {
            item.Status = AbsenceBatchStatus.Blocked;
            item.Note = _localizer.GetString(
                ImportErrorCodes.MessageKey(ImportErrorCodes.TemplateUnknown));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Failed to read absence batch file {FilePath} during identity probe", item.Path);
            item.Status = AbsenceBatchStatus.Failed;
            item.Note = _localizer.GetString(
                ImportErrorCodes.MessageKey(ImportErrorCodes.FileReadError));
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                throw new OperationCanceledException();
            }

            item.Status = AbsenceBatchStatus.Failed;
            item.Note = error.Message;
        }
    }

    /// <summary>Re-probes without marking the item; null when the fresh read fails.</summary>
    private async Task<MassarAbsenceIdentityProbeResult?> ProbeAbsenceItemCoreAsync(
        AbsenceBatchItem item,
        CancellationToken ct)
    {
        try
        {
            MassarAbsenceIdentityProbeResult result = await _absenceIdentityProbe!
                .ReadIdentityAsync(item.Path, ct)
                .ConfigureAwait(true);
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to re-probe absence batch file {FilePath} after source change", item.Path);
            return null;
        }
    }

    private static void ApplyProbeIdentity(AbsenceBatchItem item, MassarAbsenceIdentityProbeResult result)
    {
        item.SetIdentity(result.Identity, result.SourceSha256);
        AbsenceBatchDestination destination = AbsenceBatchPlanner.ResolveDestination(result.Identity);
        item.SetGroup(
            destination.GroupKey,
            destination.SchoolYear,
            destination.CycleCode,
            destination.CycleLabelAr);
        item.Layout = result.Identity.Layout;
        item.ClassName = destination.Section;
        item.Month = result.Identity.Month.Trim().Length > 0
            ? result.Identity.Month.Trim()
            : string.Equals(result.Identity.Layout, "L3", StringComparison.OrdinalIgnoreCase)
                ? "سنوي"
                : string.Empty;
        item.SwitchTarget = null;
    }

    private void MarkAbsenceItemNonActive(AbsenceBatchItem item)
    {
        item.IsInActiveGroup = false;
        item.Status = AbsenceBatchStatus.Blocked;
        if (string.IsNullOrWhiteSpace(item.GroupCycleCode))
        {
            item.SwitchTarget = null;
            item.Note = _localizer.GetString("Import_Batch_CycleUnknown");
            return;
        }

        item.SwitchTarget = new DestinationSwitch(
            string.IsNullOrWhiteSpace(item.GroupYear) ? null : item.GroupYear,
            item.GroupCycleCode,
            item.GroupCycleLabel);
        item.Note = BuildAbsenceTargetGuidance(item.GroupYear, item.GroupCycleLabel);
    }

    private string BuildAbsenceTargetGuidance(string? schoolYear, string? cycleLabelAr)
    {
        string year = schoolYear?.Trim() ?? string.Empty;
        string label = cycleLabelAr?.Trim() ?? string.Empty;
        if (year.Length == 0 && label.Length == 0)
        {
            return _localizer.GetString("Import_Batch_CycleUnknown");
        }

        if (year.Length == 0)
        {
            return label;
        }

        if (label.Length == 0)
        {
            return year;
        }

        return _localizer.GetString("Import_Switch_Target", year, label);
    }

    private string BuildSwitchGuidance(DestinationSwitch target) =>
        BuildAbsenceTargetGuidance(target.TargetSchoolYear, target.TargetCycleLabelAr);

    private async Task<bool> PreviewAbsenceBatchItemsAsync(
        List<AbsenceBatchItem> items,
        CancellationToken ct)
    {
        bool capacityExceeded = false;
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            AbsenceBatchItem item = items[i];
            AbsenceBatchProgress = (double)i / Math.Max(items.Count, 1);
            AbsenceBatchProgressText = $"{i + 1} / {items.Count}: {item.FileName}";

            if (await PreviewAbsenceBatchItemAsync(item, ct).ConfigureAwait(true))
            {
                capacityExceeded = true;
                break;
            }

            if (item.Failure?.Code == ImportErrorCodes.SourceChanged)
            {
                var replaced = AbsenceBatchFiles.Where(file => ReferenceEquals(file.DuplicateOf, item)).ToList();
                if (replaced.Count == 0)
                {
                    continue;
                }

                foreach (AbsenceBatchItem duplicate in replaced)
                {
                    duplicate.DuplicateOf = null;
                    duplicate.Status = AbsenceBatchStatus.Pending;
                    duplicate.Note = null;
                    duplicate.IsInActiveGroup = true;
                }

                ApplyAbsencesDeduplication();
                items.AddRange(replaced.Where(file => file.Status == AbsenceBatchStatus.Pending));
            }
        }

        return capacityExceeded;
    }

    /// <summary>
    /// Previews one file and applies the result. Returns true when staging
    /// stopped because the stage store hit its capacity.
    /// </summary>
    private async Task<bool> PreviewAbsenceBatchItemAsync(AbsenceBatchItem item, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            ImportPreview preview;
            try
            {
                preview = await _pipeline.PreviewAsync(
                    ImportKind.Absences, item.Path, Context, ct).ConfigureAwait(true);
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

                item.Status = AbsenceBatchStatus.Failed;
                item.Note = error.Message;
                return false;
            }

            if (ct.IsCancellationRequested)
            {
                if (preview.Token is not null)
                {
                    _pipeline.DiscardStage(preview.Token);
                }

                ct.ThrowIfCancellationRequested();
            }

            // Probe -> preview binding: the staged preview must describe the
            // exact bytes the routing identity was read from. A mismatch means
            // the workbook changed after probing; re-probe once and accept only
            // when the fresh identity binds to the previewed bytes (and the
            // refreshed destination is still the active group).
            if (item.Identity is not null
                && (preview.Review is not null || preview.SourceSha256 is not null)
                && (string.IsNullOrWhiteSpace(item.SourceSha256)
                    || !string.Equals(item.SourceSha256, preview.SourceSha256, StringComparison.OrdinalIgnoreCase)))
            {
                if (preview.Token is not null)
                {
                    _pipeline.DiscardStage(preview.Token);
                }

                if (attempt == 0 && await TryReprobeMatchesAsync(item, preview, ct).ConfigureAwait(true))
                {
                    continue;
                }

                BlockChangedAbsenceSource(item);
                return false;
            }

            if (preview.Failure is not null)
            {
                if (preview.Token is not null)
                {
                    _pipeline.DiscardStage(preview.Token);
                }

                item.Failure = preview.Failure;
                item.Status = AbsenceBatchStatus.Blocked;
                item.Note = preview.Failure.Details.Count > 0
                    ? preview.Failure.Details[0]
                    : _localizer.GetString(ImportErrorCodes.MessageKey(preview.Failure.Code));
                ApplyAbsenceMetadata(preview, item);
                if (preview.Failure.Switch is { } switchTarget)
                {
                    item.SwitchTarget = switchTarget;
                    item.Note = BuildSwitchGuidance(switchTarget);
                }

                if (preview.Failure.Code == ImportErrorCodes.StageCapacityExceeded)
                {
                    AbsenceBatchSummary = LocalizeFailure(preview.Failure);
                    return true;
                }

                return false;
            }

            if (preview.Review is not null)
            {
                RowReject? acknowledgement = preview.Review.Warnings.FirstOrDefault(IsExplicitReviewAcknowledgement);
                bool batchCanCommit = preview.Review.CanCommit && acknowledgement is null;
                ImportStageToken? token = preview.Token;
                if (!batchCanCommit && token is not null)
                {
                    _pipeline.DiscardStage(token);
                    token = null;
                }

                item.Review = preview.Review;
                item.StageToken = token;
                ApplyAbsenceMetadata(preview, item);
                item.ValidCount = preview.Review.ValidRows;
                item.RejectedCount = preview.Review.Rejects.Count;
                if (batchCanCommit)
                {
                    item.Status = AbsenceBatchStatus.Ready;
                }
                else
                {
                    item.Status = AbsenceBatchStatus.Blocked;
                    item.Note = acknowledgement is not null
                        ? _localizer.GetString("Import_AbsenceBatch_ConfirmIndividually")
                        : preview.Review.Rejects.Count > 0 ? preview.Review.Rejects[0].Detail : null;
                }

                return false;
            }

            if (preview.Token is not null)
            {
                _pipeline.DiscardStage(preview.Token);
            }

            var failure = new ImportFailure(
                ImportErrorCodes.Unknown,
                ImportSaveState.NoneSaved,
                item.FileName,
                Array.Empty<string>());
            item.Failure = failure;
            item.Status = AbsenceBatchStatus.Blocked;
            item.Note = LocalizeFailure(failure);
            return false;
        }

        return false;
    }

    private async Task<bool> TryReprobeMatchesAsync(
        AbsenceBatchItem item,
        ImportPreview preview,
        CancellationToken ct)
    {
        if (_absenceIdentityProbe is null || string.IsNullOrWhiteSpace(preview.SourceSha256))
        {
            return false;
        }

        MassarAbsenceIdentityProbeResult? result =
            await ProbeAbsenceItemCoreAsync(item, ct).ConfigureAwait(true);
        if (result is null || result.Identity != item.Identity
            || !string.Equals(result.SourceSha256, preview.SourceSha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        item.SetIdentity(result.Identity, result.SourceSha256);
        return true;
    }

    private void BlockChangedAbsenceSource(AbsenceBatchItem item)
    {
        var failure = new ImportFailure(
            ImportErrorCodes.SourceChanged, ImportSaveState.NoneSaved, item.FileName, []);
        item.Failure = failure;
        item.IsInActiveGroup = false;
        item.Status = AbsenceBatchStatus.Blocked;
        item.Note = LocalizeFailure(failure);
    }

    private static void ApplyAbsenceMetadata(ImportPreview preview, AbsenceBatchItem item)
    {
        AbsenceDiff? diff = preview.Review?.AbsenceDiff;
        if (diff is not null)
        {
            if (!string.IsNullOrWhiteSpace(diff.Section))
            {
                item.ClassName = diff.Section.Trim();
            }

            if (!string.IsNullOrWhiteSpace(diff.Month))
            {
                item.Month = diff.Month.Trim();
            }

            if (!string.IsNullOrWhiteSpace(diff.Layout))
            {
                item.Layout = diff.Layout.Trim();
            }
        }

        if (preview.Failure?.Code == ImportErrorCodes.AbsenceSummaryNotImportable)
        {
            item.Layout = "L4";
        }
    }

    private void ApplyAbsencesDeduplication()
    {
        foreach ((AbsenceBatchItem newest, IReadOnlyList<AbsenceBatchItem> duplicates) in
                 AbsenceBatchPlanner.FindDuplicateGroups(AbsenceBatchFiles))
        {
            foreach (AbsenceBatchItem older in duplicates)
            {
                if (older.StageToken is not null)
                {
                    _pipeline.DiscardStage(older.StageToken);
                }

                older.Status = AbsenceBatchStatus.Skipped;
                older.DuplicateOf = newest;
                older.Note = _localizer?.GetString("Import_Warning_DUPLICATE_OLDER_FILE") ?? "ملف قديم تم استبداله بالملف الأحدث";
                older.StageToken = null;
            }
        }
    }

    private void UpdateAbsenceBatchSummary()
    {
        int total = AbsenceBatchFiles.Count;
        int ready = AbsenceBatchFiles.Count(f => f.IsReady);
        int blocked = AbsenceBatchFiles.Count(f => f.Status == AbsenceBatchStatus.Blocked);
        int duplicates = AbsenceBatchFiles.Count(f => f.Status == AbsenceBatchStatus.Skipped || f.Status == AbsenceBatchStatus.Duplicate);

        AbsenceBatchSummary = $"{total} ملفات: {ready} جاهزة للاعتماد، {blocked} تتطلب مراجعة، {duplicates} مستبدلة/مكررة.";
    }

    public async Task CommitAllAbsencesAsync(CancellationToken ct = default)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("اعتماد دفعة الغياب غير مدعوم في الوضع التجريبي للخادم المركزي.");
            return;
        }

        ImportContext commitContext = Context;
        string? activeGroupKey = _activeAbsenceGroupKey;
        var readyItems = AbsenceBatchFiles
            .Where(f => f.CanCommit && IsAbsenceCommitEligible(f, activeGroupKey))
            .ToList();
        if (readyItems.Count == 0)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        IsAbsenceBatchRunning = true;
        AbsenceBatchToast = string.Empty;

        _absenceBatchCts?.Cancel();
        _absenceBatchCts?.Dispose();
        var batchCts = new CancellationTokenSource();
        _absenceBatchCts = batchCts;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken, batchCts.Token);
        CancellationToken linkedCt = linkedCts.Token;

        int totalApplied = 0;
        int totalSkipped = 0;
        int totalFailed = 0;

        try
        {
            for (int i = 0; i < readyItems.Count; i++)
            {
                linkedCt.ThrowIfCancellationRequested();
                var item = readyItems[i];
                AbsenceBatchProgress = (double)i / readyItems.Count;
                AbsenceBatchProgressText = $"{i + 1} / {readyItems.Count}: {item.FileName}";
                ImportStageToken token = item.StageToken!;

                try
                {
                    var (result, failure) = await _pipeline.CommitAsync(
                        token, changesConfirmed: false, linkedCt).ConfigureAwait(true);
                    if (!ReferenceEquals(_absenceBatchCts, batchCts) || commitContext != Context)
                    {
                        return;
                    }

                    if (result is not null)
                    {
                        item.StageToken = null;
                        item.Status = AbsenceBatchStatus.Committed;
                        item.CommitResult = result;
                        if (result.ImportBatchId is long attemptId)
                        {
                            item.Note = _localizer.GetString("Import_Attempt_Reference", attemptId);
                        }
                        totalApplied += result.CommittedRows;
                        totalSkipped += result.SkippedRows;
                    }
                    else
                    {
                        item.StageToken = null;
                        item.Failure = failure;
                        item.Status = AbsenceBatchStatus.Failed;
                        item.Note = failure is not null
                            ? LocalizeFailure(failure)
                            : _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Unknown));
                        totalFailed++;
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

                    item.StageToken = null;
                    item.Status = AbsenceBatchStatus.Failed;
                    item.Note = error.Message;
                    totalFailed++;
                }
                finally
                {
                    if (item.StageToken != token)
                    {
                        _pipeline.DiscardStage(token);
                    }
                }
            }

            if (!ReferenceEquals(_absenceBatchCts, batchCts))
            {
                return;
            }

            string summaryMsg = $"تم استيراد {totalApplied} سجل بنجاح، وتجاهل {totalSkipped} سجل.";
            if (totalFailed > 0)
            {
                summaryMsg += $" فشل {totalFailed} ملف.";
            }
            AbsenceBatchToast = summaryMsg;
            StatusKey = totalApplied > 0 ? "Import_Committed" : "Import_Failed";

            try
            {
                await RefreshCardsAndCountsAsync(_destinationRevision, linkedCt).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Post-commit card refresh failed after absence batch commit");
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_absenceBatchCts, batchCts))
            {
                AbsenceBatchToast = "تم إلغاء عملية الاستيراد.";
            }
        }
        finally
        {
            if (ReferenceEquals(_absenceBatchCts, batchCts))
            {
                IsAbsenceBatchRunning = false;
                AbsenceBatchProgress = 1.0;
                UpdateAbsenceBatchSummary();
                _commitAllAbsencesCommand.NotifyCanExecuteChanged();
                _absenceBatchCts = null;
            }

            batchCts.Dispose();
        }
    }

    /// <summary>
    /// Only files staged for the active group may commit. Items without a
    /// probed group (legacy/manual flow) keep the historical eligibility.
    /// </summary>
    private static bool IsAbsenceCommitEligible(AbsenceBatchItem item, string? activeGroupKey) =>
        string.IsNullOrWhiteSpace(item.GroupKey)
        || activeGroupKey is null
        || string.Equals(item.GroupKey, activeGroupKey, StringComparison.OrdinalIgnoreCase);
}
