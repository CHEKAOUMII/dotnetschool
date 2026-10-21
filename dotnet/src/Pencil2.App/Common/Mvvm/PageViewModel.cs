// Shared MVVM seams for every page view-model. The toolkit owns
// INotifyPropertyChanged and ICommand plumbing; this base adds the app's busy,
// dirty and error-reporting policy in one place.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Navigation;

namespace Pencil2.App.Common.Mvvm;

/// <summary>
/// Base for navigable page view-models. A guarded command reports unexpected
/// exceptions to <see cref="ICommandErrorSink"/> and always releases the busy
/// state, so a failed command is executable again.
/// </summary>
public abstract class PageViewModel : ObservableObject, IDirtyAware
{
    private readonly ICommandErrorSink _errorSink;
    private int _busyCount;
    private bool _isDirty;

    protected PageViewModel(ICommandErrorSink errorSink) =>
        _errorSink = errorSink ?? throw new ArgumentNullException(nameof(errorSink));

    public bool IsBusy => _busyCount > 0;

    public bool IsDirty
    {
        get => _isDirty;
        protected set => SetProperty(ref _isDirty, value);
    }

    public virtual string DirtyMessageKey => "Nav.UnsavedMessage";

    protected void MarkDirty() => IsDirty = true;

    protected void MarkClean() => IsDirty = false;

    /// <summary>Marks the page busy until the returned scope is disposed.</summary>
    protected IDisposable BeginBusy()
    {
        if (_busyCount++ == 0)
        {
            OnPropertyChanged(nameof(IsBusy));
        }

        return new BusyScope(this);
    }

    protected IAsyncRelayCommand GuardedCommand(
        Func<CancellationToken, Task> execute,
        Func<bool>? canExecute = null,
        AsyncRelayCommandOptions options = AsyncRelayCommandOptions.None)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new AsyncRelayCommand(
            ct => RunGuardedAsync(execute, ct),
            canExecute ?? (() => true),
            options);
    }

    protected IAsyncRelayCommand<T> GuardedCommand<T>(
        Func<T, CancellationToken, Task> execute,
        Func<T, bool>? canExecute = null,
        AsyncRelayCommandOptions options = AsyncRelayCommandOptions.None)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new AsyncRelayCommand<T>(
            (parameter, ct) => RunGuardedAsync(execute, parameter, ct),
            parameter => parameter is not null && (canExecute?.Invoke(parameter) ?? true),
            options);
    }

    private async Task RunGuardedAsync(Func<CancellationToken, Task> execute, CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await execute(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A superseded/cancelled operation is not an error.
        }
        catch (Exception ex)
        {
            _errorSink.Report(ex);
        }
    }

    private async Task RunGuardedAsync<T>(
        Func<T, CancellationToken, Task> execute, T? parameter, CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await execute(parameter!, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A superseded/cancelled operation is not an error.
        }
        catch (Exception ex)
        {
            _errorSink.Report(ex);
        }
    }

    private sealed class BusyScope(PageViewModel owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (--owner._busyCount == 0)
            {
                owner.OnPropertyChanged(nameof(IsBusy));
            }
        }
    }
}
