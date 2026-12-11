// Task 9 / D-RF8: App-level decorator around EF's unit of work. Infrastructure
// stays unaware of the gate; every unit runs on the shared side and nested
// units (same async flow) join without trying to take the reader slot again.
using Pencil2.Application.Data;

namespace Pencil2.App.Services;

public sealed class GatedUnitOfWork(IUnitOfWork inner, DatabaseLifecycle lifecycle)
    : IUnitOfWork, IDataTransactionObservation
{
    private readonly IUnitOfWork _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly DatabaseLifecycle _lifecycle = lifecycle ?? throw new ArgumentNullException(nameof(lifecycle));

    public bool LastDataTransactionRolledBack =>
        _inner is IDataTransactionObservation observed && observed.LastDataTransactionRolledBack;

    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _lifecycle.RunSharedAsync(token => _inner.ExecuteAsync(work, token), ct);
    }

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _lifecycle.RunSharedAsync(token => _inner.ExecuteAsync(work, token), ct);
    }

    public Task<T> ExecuteImmediateAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _lifecycle.RunSharedAsync(token => _inner.ExecuteImmediateAsync(work, token), ct);
    }
}
