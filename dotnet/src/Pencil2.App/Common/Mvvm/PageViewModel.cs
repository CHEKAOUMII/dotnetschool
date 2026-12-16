// Shared MVVM seams for every page view-model. The toolkit owns
// INotifyPropertyChanged and ICommand plumbing; this base adds the app's busy,
// dirty and error-reporting policy in one place.

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Navigation;

namespace Pencil2.App.Common.Mvvm;

/// <summary>
/// Base for navigable page view-models. A guarded command reports unexpected
/// exceptions to <see cref="ICommandErrorSink"/> and always releases the busy
/// state, so a failed command is executable again.
/// </summary>
public abstract class PageViewModel : ObservableObject, IDirtyAware, IDisposable
{
    private readonly ICommandErrorSink _errorSink;
    private readonly CancellationTokenSource _pageCts = new();
    private int _busyCount;
    private bool _isDirty;
    private bool _disposed;

    protected PageViewModel(ICommandErrorSink errorSink) =>
        _errorSink = errorSink ?? throw new ArgumentNullException(nameof(errorSink));

    /// <summary>Cancelled when the shell discards this page; long-running page work can observe it.</summary>
    protected CancellationToken PageToken => _pageCts.Token;

    protected bool PageDisposed => _disposed;

    public bool IsBusy => _busyCount > 0;

    /// <summary>Cancels <see cref="PageToken"/> and releases it. Safe to call more than once.</summary>
    public virtual void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pageCts.Cancel();
        _pageCts.Dispose();
        GC.SuppressFinalize(this);
    }

    public virtual bool IsDirty
    {
        get => _isDirty;
        protected set => SetProperty(ref _isDirty, value);
    }

    public virtual string DirtyMessageKey => "Nav.UnsavedMessage";

    protected internal void MarkDirty() => IsDirty = true;

    protected internal void MarkClean() => IsDirty = false;

    protected internal void ClearDirty() => MarkClean();

    protected void ReportError(Exception exception) => _errorSink.Report(exception);

    /// <summary>
    /// The page-owned error sink, so page view-models can hand it to the
    /// dialog editor view-models they create (they inherit the guarded
    /// command factory from <see cref="PageViewModel"/> themselves, D-EH6).
    /// </summary>
    protected ICommandErrorSink ErrorSink => _errorSink;

    protected UserError DescribeError(Exception exception) => _errorSink.Describe(exception);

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
        return CreateGuardedAsyncCommand(
            errorSink: null,
            ct => RunGuardedAsync(execute, ct),
            canExecute,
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

    /// <summary>
    /// Creates a synchronous guarded command. Handled exceptions are reported to the error sink;
    /// cancellations are ignored. Does not set busy state.
    /// </summary>
    protected IRelayCommand GuardedSyncCommand(Action execute, Func<bool>? canExecute = null) =>
        CreateGuardedSyncCommand(_errorSink, execute, canExecute);

    /// <summary>
    /// Creates a generic synchronous guarded command. Handled exceptions are reported to the error sink;
    /// cancellations are ignored. Does not set busy state.
    /// </summary>
    protected IRelayCommand<T> GuardedSyncCommand<T>(Action<T?> execute, Predicate<T?>? canExecute = null) =>
        CreateGuardedSyncCommand(_errorSink, execute, canExecute);

    /// <summary>
    /// Shared guarded async command factory for child sub-ViewModels owned by a <see cref="PageViewModel"/>.
    /// When <paramref name="errorSink"/> is provided, exceptions route through the unified error policy;
    /// if omitted in standalone unit tests, non-cancellation exceptions propagate normally.
    /// </summary>
    public static IAsyncRelayCommand CreateGuardedAsyncCommand(
        ICommandErrorSink? errorSink,
        Func<CancellationToken, Task> execute,
        Func<bool>? canExecute = null,
        AsyncRelayCommandOptions options = AsyncRelayCommandOptions.None)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new AsyncRelayCommand(
            async ct =>
            {
                try
                {
                    await execute(ct).ConfigureAwait(true);
                }
                catch (OperationCanceledException ex) when (ErrorClassifier.IsCancellation(ex))
                {
                    // A superseded/cancelled operation is not an error.
                }
                catch (Exception ex) when (errorSink is not null)
                {
                    errorSink.Report(ex);
                }
            },
            canExecute ?? (() => true),
            options);
    }

    /// <summary>
    /// Shared guarded sync command factory for child sub-ViewModels owned by a <see cref="PageViewModel"/>.
    /// When <paramref name="errorSink"/> is provided, exceptions route through the unified error policy;
    /// if omitted in standalone unit tests, non-cancellation exceptions propagate normally.
    /// </summary>
    public static IRelayCommand CreateGuardedSyncCommand(
        ICommandErrorSink? errorSink,
        Action execute,
        Func<bool>? canExecute = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new RelayCommand(
            () =>
            {
                try
                {
                    execute();
                }
                catch (OperationCanceledException ex) when (ErrorClassifier.IsCancellation(ex))
                {
                }
                catch (Exception ex) when (errorSink is not null)
                {
                    errorSink.Report(ex);
                }
            },
            canExecute ?? (() => true));
    }

    /// <summary>
    /// Shared generic guarded sync command factory for child sub-ViewModels owned by a <see cref="PageViewModel"/>.
    /// </summary>
    public static IRelayCommand<T> CreateGuardedSyncCommand<T>(
        ICommandErrorSink? errorSink,
        Action<T?> execute,
        Predicate<T?>? canExecute = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        return new RelayCommand<T>(
            param =>
            {
                try
                {
                    execute(param);
                }
                catch (OperationCanceledException ex) when (ErrorClassifier.IsCancellation(ex))
                {
                }
                catch (Exception ex) when (errorSink is not null)
                {
                    errorSink.Report(ex);
                }
            },
            canExecute ?? (_ => true));
    }

    private async Task RunGuardedAsync(Func<CancellationToken, Task> execute, CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await execute(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException ex) when (ErrorClassifier.IsCancellation(ex))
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
        catch (OperationCanceledException ex) when (ErrorClassifier.IsCancellation(ex))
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
