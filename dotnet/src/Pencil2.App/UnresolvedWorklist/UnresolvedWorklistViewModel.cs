// Step 2b: unresolved worklist viewmodel (new-file UI slice; shell/navigation
// wiring is parent integration — no existing App file is touched). Exposes the
// visible unresolved count, the pending items, and accept/reject/re-resolve
// actions over UnresolvedWorklistService.
using System.Collections.ObjectModel;
using System.Windows.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Infrastructure.Importer.LookupResolve;

namespace Pencil2.App.UnresolvedWorklist;

public sealed class UnresolvedWorklistItemViewModel
{
    public required string EntityType { get; init; }
    public required long EntityRowId { get; init; }
    public required string ColumnName { get; init; }
    public required string RawText { get; init; }
    public string? SuggestedCanonical { get; init; }
    public double? Score { get; init; }

    /// <summary>Owner-row cycle context, filled by the reviewer for accept.</summary>
    public string ScopeCycle { get; set; } = string.Empty;
}

public sealed class UnresolvedWorklistViewModel : PageViewModel
{
    private readonly UnresolvedWorklistService _service;
    private long _pendingCount;
    private string _statusMessage = string.Empty;

    public UnresolvedWorklistViewModel(UnresolvedWorklistService service, ICommandErrorSink errors)
        : base(errors)
    {
        _service = service;
        RefreshCommand = GuardedCommand(_ => RefreshAsync());
        AcceptCommand = GuardedCommand<object?>(
            (parameter, _) => AcceptAsync(parameter as UnresolvedWorklistItemViewModel),
            parameter => parameter is UnresolvedWorklistItemViewModel);
        RejectCommand = GuardedCommand<object?>(
            (parameter, _) => RejectAsync(parameter as UnresolvedWorklistItemViewModel),
            parameter => parameter is UnresolvedWorklistItemViewModel);
        ReResolveCommand = GuardedCommand(_ => ReResolveAsync());
    }

    public ObservableCollection<UnresolvedWorklistItemViewModel> Items { get; } = [];

    /// <summary>Visible unresolved count (pending rows).</summary>
    public long PendingCount
    {
        get => _pendingCount;
        private set => SetProperty(ref _pendingCount, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public ICommand RefreshCommand { get; }
    public ICommand AcceptCommand { get; }
    public ICommand RejectCommand { get; }
    public ICommand ReResolveCommand { get; }

    public async Task RefreshAsync()
    {
        if (IsBusy)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        await RefreshCoreAsync().ConfigureAwait(true);
    }

    private async Task RefreshCoreAsync()
    {
        try
        {
            IReadOnlyList<UnresolvedWorklistItem> pending = await _service.PendingAsync(200).ConfigureAwait(true);
            Items.Clear();
            foreach (UnresolvedWorklistItem item in pending)
            {
                Items.Add(new UnresolvedWorklistItemViewModel
                {
                    EntityType = item.EntityType,
                    EntityRowId = item.EntityRowId,
                    ColumnName = item.ColumnName,
                    RawText = item.RawText,
                    SuggestedCanonical = item.SuggestedCanonical,
                    Score = item.Score,
                });
            }

            PendingCount = await _service.PendingCountAsync().ConfigureAwait(true);
            StatusMessage = $"Loaded {Items.Count} pending rows.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private async Task AcceptAsync(UnresolvedWorklistItemViewModel? item)
    {
        if (item is null || IsBusy)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            int reResolved = await _service.AcceptSuggestionAsync(
                item.EntityType, item.EntityRowId, item.ColumnName,
                Environment.UserName, scopeCycle: item.ScopeCycle).ConfigureAwait(true);
            StatusMessage = $"Accepted; re-resolved {reResolved}.";
            await RefreshCoreAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private async Task RejectAsync(UnresolvedWorklistItemViewModel? item)
    {
        if (item is null || IsBusy)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await _service.RejectAsync(
                item.EntityType, item.EntityRowId, item.ColumnName, Environment.UserName).ConfigureAwait(true);
            StatusMessage = "Rejected.";
            await RefreshCoreAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private async Task ReResolveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            int reResolved = await _service.ReResolveAsync().ConfigureAwait(true);
            StatusMessage = $"Re-resolved {reResolved}.";
            await RefreshCoreAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }
}
