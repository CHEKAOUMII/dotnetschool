// Coalescing delay for search boxes and other type-ahead inputs. Exceptions are
// always observed; a cancelled delay is not reported.

namespace Pencil2.App.Common.Mvvm;

public sealed class Debouncer : IDisposable
{
    private readonly TimeSpan _delay;
    private readonly Action<Exception> _onError;
    private readonly TimeProvider _timeProvider;
    private CancellationTokenSource? _cts;
    private Task _pending = Task.CompletedTask;
    private bool _disposed;

    public Debouncer(TimeSpan delay, Action<Exception>? onError = null, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        _delay = delay;
        _onError = onError ?? (_ => { });
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The most recent debounced operation (observable for tests/shutdown).</summary>
    public Task Pending => _pending;

    /// <summary>Drops the pending action, if any. The pending task still completes.</summary>
    public void Cancel()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    /// <summary>Restarts the delay; only the last action in the window runs.</summary>
    public void Debounce(Func<CancellationToken, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _pending = RunAsync(action, cts);
    }

    private async Task RunAsync(Func<CancellationToken, Task> action, CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(_delay, _timeProvider, cts.Token).ConfigureAwait(true);
            await action(cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // A newer keystroke superseded this run.
        }
        catch (Exception ex)
        {
            _onError(ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }
}
