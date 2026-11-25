using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Tracks the unit-of-work context for the current async flow. Repositories lease
/// their context here: inside a unit every repository shares the unit's context and
/// transaction; outside they get their own short-lived context. The state lives in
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
    public bool HasActiveUnit => _current.Value is not null;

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

    internal Pencil2DbContext CreateContext() => _factory.CreateDbContext();

    /// <summary>
    /// Publishes the unit context for the remainder of the caller's async flow.
    /// Called by <see cref="EfUnitOfWork"/> after the transaction starts and before
    /// the work delegate runs, so repositories lease the same context.
    /// </summary>
    internal UnitScope Enter(Pencil2DbContext context, IDbContextTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(transaction);
        var state = new AmbientState(context, transaction);
        _current.Value = state;
        return new UnitScope(this, state);
    }

    internal sealed record AmbientState(Pencil2DbContext Context, IDbContextTransaction Transaction);

    /// <summary>Restores the previous ambient state when the unit ends.</summary>
    internal sealed class UnitScope : IAsyncDisposable
    {
        private readonly AmbientDbScope _owner;
        private readonly AmbientState _state;
        private bool _disposed;

        internal UnitScope(AmbientDbScope owner, AmbientState state)
        {
            _owner = owner;
            _state = state;
        }

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                if (ReferenceEquals(_owner._current.Value, _state))
                {
                    _owner._current.Value = null;
                }

                _disposed = true;
            }

            return ValueTask.CompletedTask;
        }
    }
}
