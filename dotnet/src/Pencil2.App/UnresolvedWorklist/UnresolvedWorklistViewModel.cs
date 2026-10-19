// Step 2b: unresolved worklist viewmodel (new-file UI slice; shell/navigation
// wiring is parent integration — no existing App file is touched). Exposes the
// visible unresolved count, the pending items, and accept/reject/re-resolve
// actions over UnresolvedWorklistService.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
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

public sealed class UnresolvedWorklistViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private readonly UnresolvedWorklistService _service;
    private long _pendingCount;
    private string _statusMessage = string.Empty;
    private bool _isBusy;

    public UnresolvedWorklistViewModel(UnresolvedWorklistService service)
    {
        _service = service;
        RefreshCommand = new RelayCommand(async _ => await RefreshAsync().ConfigureAwait(false));
        AcceptCommand = new RelayCommand(
            async parameter => await AcceptAsync(parameter as UnresolvedWorklistItemViewModel).ConfigureAwait(false),
            parameter => parameter is UnresolvedWorklistItemViewModel);
        RejectCommand = new RelayCommand(
            async parameter => await RejectAsync(parameter as UnresolvedWorklistItemViewModel).ConfigureAwait(false),
            parameter => parameter is UnresolvedWorklistItemViewModel);
        ReResolveCommand = new RelayCommand(async _ => await ReResolveAsync().ConfigureAwait(false));
    }

    public ObservableCollection<UnresolvedWorklistItemViewModel> Items { get; } = [];

    /// <summary>Visible unresolved count (pending rows).</summary>
    public long PendingCount
    {
        get => _pendingCount;
        private set => SetField(ref _pendingCount, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetField(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetField(ref _isBusy, value);
    }

    public ICommand RefreshCommand { get; }
    public ICommand AcceptCommand { get; }
    public ICommand RejectCommand { get; }
    public ICommand ReResolveCommand { get; }

    public async Task RefreshAsync()
    {
        if (!BeginBusy())
        {
            return;
        }

        try
        {
            await RefreshCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RefreshCoreAsync()
    {
        try
        {
            IReadOnlyList<UnresolvedWorklistItem> pending = await _service.PendingAsync(200).ConfigureAwait(false);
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

            PendingCount = await _service.PendingCountAsync().ConfigureAwait(false);
            StatusMessage = $"Loaded {Items.Count} pending rows.";
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
    }

    private async Task AcceptAsync(UnresolvedWorklistItemViewModel? item)
    {
        if (item is null || !BeginBusy())
        {
            return;
        }

        try
        {
            int reResolved = await _service.AcceptSuggestionAsync(
                item.EntityType, item.EntityRowId, item.ColumnName,
                Environment.UserName, scopeCycle: item.ScopeCycle).ConfigureAwait(false);
            StatusMessage = $"Accepted; re-resolved {reResolved}.";
            await RefreshCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task RejectAsync(UnresolvedWorklistItemViewModel? item)
    {
        if (item is null || !BeginBusy())
        {
            return;
        }

        try
        {
            await _service.RejectAsync(
                item.EntityType, item.EntityRowId, item.ColumnName, Environment.UserName).ConfigureAwait(false);
            StatusMessage = "Rejected.";
            await RefreshCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    private async Task ReResolveAsync()
    {
        if (!BeginBusy())
        {
            return;
        }

        try
        {
            int reResolved = await _service.ReResolveAsync().ConfigureAwait(false);
            StatusMessage = $"Re-resolved {reResolved}.";
            await RefreshCoreAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            EndBusy();
        }
    }

    private bool BeginBusy()
    {
        if (_isBusy)
        {
            return false;
        }

        IsBusy = true;
        return true;
    }

    private void EndBusy() => IsBusy = false;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private sealed class RelayCommand : ICommand
    {
        private readonly Func<object?, Task> _execute;
        private readonly Predicate<object?>? _canExecute;

        public RelayCommand(Func<object?, Task> execute, Predicate<object?>? canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

        public async void Execute(object? parameter) => await _execute(parameter).ConfigureAwait(false);
    }
}
