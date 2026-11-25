using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Shares a database context across sequential operations in the current async flow.
/// Repositories lease the active read or transaction context, or create their own
/// short-lived context when no scope is active. The state lives in
/// an <see cref="AsyncLocal{T}"/> so it follows the flow without being tied to the
/// WPF UI thread.
/// </summary>
public sealed class AmbientDbScope
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly AsyncLocal<AmbientState?> _current = new();

    public AmbientDbScope(IDbContextFactory<Pencil2DbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>True while <see cref="EfUnitOfWork"/> is running work in this scope.</summary>
    public bool HasActiveUnit => _current.Value?.Transaction is not null;

    /// <summary>
    /// Borrows the ambient unit's context or creates a standalone context owned by
    /// the caller. Dispose the lease (async where possible) when the operation ends.
    /// </summary>
    public DbContextLease Lease()
    {
        AmbientState? state = _current.Value;
        return state is null
            ? new DbContextLease(_factory.CreateDbContext(), ownsContext: true)
            : new DbContextLease(state.Context, ownsContext: false);
    }

    /// <summary>Keeps one connection open for a group of sequential reads.</summary>
    public async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (_current.Value is not null)
        {
            return await read(ct).ConfigureAwait(false);
        }

        await using Pencil2DbContext context = CreateContext();
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using UnitScope scope = Enter(context, transaction: null);
        return await read(ct).ConfigureAwait(false);
    }

    internal Pencil2DbContext CreateContext() => _factory.CreateDbContext();

    /// <summary>
    /// Publishes the unit context for the remainder of the caller's async flow.
    /// Called by <see cref="EfUnitOfWork"/> after the transaction starts and before
    /// the work delegate runs, so repositories lease the same context.
    /// </summary>
    internal UnitScope Enter(Pencil2DbContext context, IDbContextTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(context);
        AmbientState? previous = _current.Value;
        var state = new AmbientState(context, transaction);
        _current.Value = state;
        return new UnitScope(this, state, previous);
    }

    internal sealed record AmbientState(Pencil2DbContext Context, IDbContextTransaction? Transaction);

    /// <summary>Restores the previous ambient state when the unit ends.</summary>
    internal sealed class UnitScope : IAsyncDisposable
    {
        private readonly AmbientDbScope _owner;
        private readonly AmbientState _state;
        private readonly AmbientState? _previous;
        private bool _disposed;

        internal UnitScope(AmbientDbScope owner, AmbientState state, AmbientState? previous)
        {
            _owner = owner;
            _state = state;
            _previous = previous;
        }

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                if (ReferenceEquals(_owner._current.Value, _state))
                {
                    _owner._current.Value = _previous;
                }

                _disposed = true;
            }

            return ValueTask.CompletedTask;
        }
    }
}
