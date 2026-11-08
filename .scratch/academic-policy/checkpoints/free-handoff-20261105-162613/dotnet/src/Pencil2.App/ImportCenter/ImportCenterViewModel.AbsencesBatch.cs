using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.Application.ImportCenter;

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

    private void ShowAbsenceBatchFile(AbsenceBatchItem? item)
    {
        if (item is null)
        {
            Review = null;
            Rejects.Clear();
            ReviewWarnings.Clear();
            FilteredRejects.Clear();
            UnmappableCodes.Clear();
            _keptRows = Array.Empty<ImportRow>();
            _stageToken = null;
            OnPropertyChanged(nameof(IsSingleReview));
            return;
        }

        FilePath = item.Path;
        Review = item.Review;
        _keptRows = item.Rows;
        _stageToken = item.StageToken;
        FailureMessage = (item.Failure?.Details is { Count: > 0 } d ? d[0] : null) ?? item.Failure?.Code
            ?? (item.Status == AbsenceBatchStatus.Blocked ? item.Note : null);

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
        AbsenceBatchFiles.Clear();
        SelectedAbsenceBatchFile = null;
        OnPropertyChanged(nameof(HasAbsenceBatch));
        OnPropertyChanged(nameof(IsSingleReview));

        _absenceBatchCts?.Dispose();
        _absenceBatchCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _absenceBatchCts.Token);
        CancellationToken linkedCt = linkedCts.Token;

        try
        {
            for (int i = 0; i < validPaths.Count; i++)
            {
                linkedCt.ThrowIfCancellationRequested();
                string path = validPaths[i];
                DateTime mtime = File.GetLastWriteTimeUtc(path);
                var item = new AbsenceBatchItem(path, mtime, _localizer);
                AbsenceBatchFiles.Add(item);

                AbsenceBatchProgress = (double)i / validPaths.Count;
                AbsenceBatchProgressText = $"{i + 1} / {validPaths.Count}: {item.FileName}";

                try
                {
                    ImportPreview preview = await _pipeline.PreviewWithRowsAsync(
                        ImportKind.Absences, path, Context, linkedCt).ConfigureAwait(true);
                    if (linkedCt.IsCancellationRequested)
                    {
                        if (preview.Token is not null)
                        {
                            _pipeline.DiscardStage(preview.Token);
                        }
                        break;
                    }

                    item.Review = preview.Review;
                    item.Rows = preview.Rows;
                    item.StageToken = preview.Token;
                    item.Failure = preview.Failure;

                    ExtractAbsenceMetadata(preview, item);

                    if (preview.Review is not null)
                    {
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
                    else if (preview.Failure is not null)
                    {
                        item.Status = AbsenceBatchStatus.Blocked;
                        item.Note = (preview.Failure.Details.Count > 0 ? preview.Failure.Details[0] : null) ?? preview.Failure.Code;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    item.Status = AbsenceBatchStatus.Failed;
                    item.Note = DescribeError(ex).Message;
                }
            }

            ApplyAbsencesDeduplication();

            AbsenceBatchProgress = 1.0;
            AbsenceBatchProgressText = $"{AbsenceBatchFiles.Count} / {AbsenceBatchFiles.Count}";
            UpdateAbsenceBatchSummary();

            SelectedAbsenceBatchFile = AbsenceBatchFiles.FirstOrDefault(f => f.IsReady)
                ?? AbsenceBatchFiles.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            AbsenceBatchSummary = "تم إلغاء معاينة الدفعة.";
        }
        finally
        {
            IsAbsenceBatchRunning = false;
            _commitAllAbsencesCommand.NotifyCanExecuteChanged();
            _clearAbsenceBatchCommand.NotifyCanExecuteChanged();
        }
    }

    private static void ExtractAbsenceMetadata(ImportPreview preview, AbsenceBatchItem item)
    {
        if (preview.Rows.Count > 0)
        {
            foreach (ImportRow row in preview.Rows)
            {
                if (string.IsNullOrEmpty(item.ClassName) && row.Values.TryGetValue("section", out string? section) && !string.IsNullOrWhiteSpace(section))
                {
                    item.ClassName = section.Trim();
                }
                if (string.IsNullOrEmpty(item.Month) && row.Values.TryGetValue("month", out string? month) && !string.IsNullOrWhiteSpace(month))
                {
                    item.Month = month.Trim();
                }
                if (!string.IsNullOrEmpty(item.ClassName) && !string.IsNullOrEmpty(item.Month))
                {
                    break;
                }
            }
        }

        if (string.IsNullOrEmpty(item.Layout))
        {
            string fileName = item.FileName;
            if (fileName.Contains("_classe_", StringComparison.OrdinalIgnoreCase))
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(fileName, @"_mois_\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    item.Layout = "L2";
                }
                else
                {
                    item.Layout = "L3";
                    if (string.IsNullOrEmpty(item.Month))
                    {
                        item.Month = "سنوي";
                    }
                }
            }
            else if (fileName.Contains("_etab_", StringComparison.OrdinalIgnoreCase))
            {
                item.Layout = "L4";
            }
            else if (fileName.StartsWith("export_abs_mois_", StringComparison.OrdinalIgnoreCase))
            {
                item.Layout = "L1";
            }
            else
            {
                item.Layout = "Massar";
            }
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

        _absenceBatchCts?.Dispose();
        _absenceBatchCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _absenceBatchCts.Token);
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

                try
                {
                    var (result, failure) = await _pipeline.CommitAsync(
                        item.StageToken!, changesConfirmed: false, linkedCt).ConfigureAwait(true);

                    if (result is not null)
                    {
                        item.Status = AbsenceBatchStatus.Committed;
                        item.CommitResult = result;
                        totalApplied += result.CommittedRows;
                        totalSkipped += result.SkippedRows;
                    }
                    else
                    {
                        item.Status = AbsenceBatchStatus.Failed;
                        item.Note = (failure?.Details is { Count: > 0 } fd ? fd[0] : null) ?? failure?.Code;
                        totalFailed++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    item.Status = AbsenceBatchStatus.Failed;
                    item.Note = DescribeError(ex).Message;
                    totalFailed++;
                }
            }

            await RefreshCardsAndCountsAsync(linkedCt).ConfigureAwait(true);

            string summaryMsg = $"تم استيراد {totalApplied} سجل بنجاح، وتجاهل {totalSkipped} سجل.";
            if (totalFailed > 0)
            {
                summaryMsg += $" فشل {totalFailed} ملف.";
            }
            AbsenceBatchToast = summaryMsg;
            StatusKey = "Import_Committed";
        }
        catch (OperationCanceledException)
        {
            AbsenceBatchToast = "تم إلغاء عملية الاستيراد.";
        }
        finally
        {
            IsAbsenceBatchRunning = false;
            AbsenceBatchProgress = 1.0;
            UpdateAbsenceBatchSummary();
            _commitAllAbsencesCommand.NotifyCanExecuteChanged();
        }
    }
}
