using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.Application.ImportCenter;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    private IAsyncRelayCommand _commitAllAbsencesCommand = null!;
    private IAsyncRelayCommand _loadAbsencesBatchCommand = null!;
    private IRelayCommand _cancelAbsenceBatchCommand = null!;
    private IRelayCommand _clearAbsenceBatchCommand = null!;
    private IReadOnlyList<string>? _pendingAbsenceBatchPaths;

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
            () => !IsBusy && !IsAbsenceBatchRunning && AbsenceBatchFiles.Any(f => f.CanCommit));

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

        AbsenceBatchFiles.Clear();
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
            ? (f.Details.Count > 0 ? f.Details[0] : _localizer.GetString(ImportErrorCodes.MessageKey(f.Code)))
            : (item.Status == AbsenceBatchStatus.Blocked ? item.Note : null);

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

        AbsenceBatchFiles.Clear();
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
            bool capacityExceeded = false;
            for (int i = 0; i < validPaths.Count; i++)
            {
                linkedCt.ThrowIfCancellationRequested();
                string path = validPaths[i];
                AbsenceBatchItem item = batchItems[i];

                AbsenceBatchProgress = (double)i / validPaths.Count;
                AbsenceBatchProgressText = $"{i + 1} / {validPaths.Count}: {item.FileName}";

                try
                {
                    ImportPreview preview = await _pipeline.PreviewAsync(
                        ImportKind.Absences, path, Context, linkedCt).ConfigureAwait(true);
                    if (linkedCt.IsCancellationRequested)
                    {
                        if (preview.Token is not null)
                        {
                            _pipeline.DiscardStage(preview.Token);
                        }
                        linkedCt.ThrowIfCancellationRequested();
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
                        if (preview.Failure.Code == ImportErrorCodes.StageCapacityExceeded)
                        {
                            AbsenceBatchSummary = LocalizeFailure(preview.Failure);
                            capacityExceeded = true;
                            break;
                        }
                    }
                    else if (preview.Review is not null)
                    {
                        ImportStageToken? token = preview.Token;
                        if (!preview.Review.CanCommit && token is not null)
                        {
                            _pipeline.DiscardStage(token);
                            token = null;
                        }

                        item.Review = preview.Review;
                        item.StageToken = token;
                        ApplyAbsenceMetadata(preview, item);
                        item.ValidCount = preview.Review.ValidRows;
                        item.RejectedCount = preview.Review.Rejects.Count;
                        if (preview.Review.CanCommit)
                        {
                            item.Status = AbsenceBatchStatus.Ready;
                        }
                        else
                        {
                            item.Status = AbsenceBatchStatus.Blocked;
                            item.Note = preview.Review.Rejects.Count > 0 ? preview.Review.Rejects[0].Detail : null;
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
                        item.Failure = failure;
                        item.Status = AbsenceBatchStatus.Blocked;
                        item.Note = LocalizeFailure(failure);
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

                    item.Status = AbsenceBatchStatus.Failed;
                    item.Note = error.Message;
                }
            }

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
        var groups = AbsenceBatchFiles
            .Where(f => !string.IsNullOrWhiteSpace(f.ClassName) && !string.IsNullOrWhiteSpace(f.Month))
            .GroupBy(f => (f.ClassName.Trim(), f.Month.Trim()));

        foreach (var group in groups)
        {
            var ordered = group.OrderByDescending(f => f.ModifiedTimeUtc).ThenBy(f => f.Path).ToList();
            if (ordered.Count > 1)
            {
                foreach (var older in ordered.Skip(1))
                {
                    if (older.StageToken is not null)
                    {
                        _pipeline.DiscardStage(older.StageToken);
                    }

                    older.Status = AbsenceBatchStatus.Skipped;
                    older.Note = _localizer?.GetString("Import_Warning_DUPLICATE_OLDER_FILE") ?? "ملف قديم تم استبداله بالملف الأحدث";
                    older.StageToken = null;
                }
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
        var readyItems = AbsenceBatchFiles.Where(f => f.CanCommit).ToList();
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

                    if (result is not null)
                    {
                        item.StageToken = null;
                        item.Status = AbsenceBatchStatus.Committed;
                        item.CommitResult = result;
                        totalApplied += result.CommittedRows;
                        totalSkipped += result.SkippedRows;
                    }
                    else
                    {
                        item.StageToken = null;
                        item.Failure = failure;
                        item.Status = AbsenceBatchStatus.Failed;
                        item.Note = failure is not null
                            ? (failure.Details.Count > 0
                                ? failure.Details[0]
                                : _localizer.GetString(ImportErrorCodes.MessageKey(failure.Code)))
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
                await RefreshCardsAndCountsAsync(linkedCt).ConfigureAwait(true);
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
}
