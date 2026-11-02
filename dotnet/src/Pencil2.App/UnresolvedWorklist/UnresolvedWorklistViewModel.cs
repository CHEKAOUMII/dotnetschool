// Step 2b: unresolved worklist viewmodel (new-file UI slice; shell/navigation
// wiring is parent integration — no existing App file is touched). Exposes the
// visible unresolved count, the pending items, and accept/reject/re-resolve
// actions over UnresolvedWorklistService.
using System.Collections.ObjectModel;
using System.Windows.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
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
    private readonly IActorProvider? _actor;
    private long _pendingCount;
    private string _statusMessage = string.Empty;

    private readonly CommunityToolkit.Mvvm.Input.IAsyncRelayCommand _refreshCommand;
    private readonly CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<object?> _acceptCommand;
    private readonly CommunityToolkit.Mvvm.Input.IAsyncRelayCommand<object?> _rejectCommand;
    private readonly CommunityToolkit.Mvvm.Input.IAsyncRelayCommand _reResolveCommand;

    public UnresolvedWorklistViewModel(
        UnresolvedWorklistService service,
        ICommandErrorSink errors,
        IActorProvider? actor = null)
        : base(errors)
    {
        _service = service;
        _actor = actor;
        _refreshCommand = GuardedCommand(_ => RefreshAsync(), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _acceptCommand = GuardedCommand<object?>(
            (parameter, _) => AcceptAsync(parameter as UnresolvedWorklistItemViewModel),
            parameter => !IsBusy && parameter is UnresolvedWorklistItemViewModel);
        AcceptCommand = _acceptCommand;
        _rejectCommand = GuardedCommand<object?>(
            (parameter, _) => RejectAsync(parameter as UnresolvedWorklistItemViewModel),
            parameter => !IsBusy && parameter is UnresolvedWorklistItemViewModel);
        RejectCommand = _rejectCommand;
        _reResolveCommand = GuardedCommand(_ => ReResolveAsync(), () => !IsBusy);
        ReResolveCommand = _reResolveCommand;
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy))
        {
            _refreshCommand.NotifyCanExecuteChanged();
            _acceptCommand.NotifyCanExecuteChanged();
            _rejectCommand.NotifyCanExecuteChanged();
            _reResolveCommand.NotifyCanExecuteChanged();
        }
    }

    public ObservableCollection<UnresolvedWorklistItemViewModel> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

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

            OnPropertyChanged(nameof(IsEmpty));
            PendingCount = await _service.PendingCountAsync().ConfigureAwait(true);
            StatusMessage = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"تم تحميل {Items.Count} من السجلات المعلقة.");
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

    private async Task AcceptAsync(UnresolvedWorklistItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            string actorName = !string.IsNullOrWhiteSpace(_actor?.Current.Username)
                ? _actor.Current.Username
                : Environment.UserName;
            int reResolved = await _service.AcceptSuggestionAsync(
                item.EntityType, item.EntityRowId, item.ColumnName,
                actorName, scopeCycle: item.ScopeCycle).ConfigureAwait(true);
            StatusMessage = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"تم القبول وإعادة المطابقة ({reResolved}).");
            await RefreshCoreAsync().ConfigureAwait(true);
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

    private async Task RejectAsync(UnresolvedWorklistItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            string actorName = !string.IsNullOrWhiteSpace(_actor?.Current.Username)
                ? _actor.Current.Username
                : Environment.UserName;
            await _service.RejectAsync(
                item.EntityType, item.EntityRowId, item.ColumnName, actorName).ConfigureAwait(true);
            StatusMessage = "تم الرفض.";
            await RefreshCoreAsync().ConfigureAwait(true);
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

    private async Task ReResolveAsync()
    {
        using IDisposable busy = BeginBusy();
        try
        {
            int reResolved = await _service.ReResolveAsync().ConfigureAwait(true);
            StatusMessage = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"تمت إعادة المطابقة ({reResolved}).");
            await RefreshCoreAsync().ConfigureAwait(true);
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
}
