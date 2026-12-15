using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Shares a database context across sequential operations in the current async flow.
/// Repositories lease the active read or transaction context, or create their own
/// short-lived context when no scope is active. The state lives in
/// an <see cref="AsyncLocal{T}"/> so it follows the flow without being tied to the
/// WPF UI thread.
/// When a <see cref="TenantOperationScope"/> is injected, every ambient state is
/// stamped with the active operation id and destination, and every access
/// (<see cref="Enter"/>, <see cref="Lease"/>, <see cref="ReadAsync{T}"/> and
/// <see cref="HasActiveUnit"/>) first refuses a missing, disposed, stale or
/// conflicting tenant operation, and validates that any borrowed/created context
/// was stamped for that operation before a school connection can be used. Without
/// an injected tenant scope the legacy behavior is unchanged.
/// </summary>
public sealed class AmbientDbScope
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly TenantOperationScope? _tenantScope;
    private readonly AsyncLocal<AmbientState?> _current = new();

    public AmbientDbScope(IDbContextFactory<Pencil2DbContext> factory, TenantOperationScope? tenantScope = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
        _tenantScope = tenantScope;
    }

    /// <summary>True while <see cref="EfUnitOfWork"/> is running work in this scope.</summary>
    public bool HasActiveUnit
    {
        get
        {
            EnsureTenantAccess();
            return _current.Value?.Transaction is not null;
        }
    }

    /// <summary>
    /// Borrows the ambient unit's context or creates a standalone context owned by
    /// the caller. Dispose the lease (async where possible) when the operation ends.
    /// In tenant mode a missing/stale/conflicting operation throws before any
    /// context is created or borrowed, and a context not stamped for the current
    /// operation/destination is refused (and disposed when newly created).
    /// </summary>
    public DbContextLease Lease()
    {
        EnsureTenantAccess();
        AmbientState? state = _current.Value;
        return state is null
            ? new DbContextLease(CreateContext(), ownsContext: true)
            : new DbContextLease(state.Context, ownsContext: false);
    }

    /// <summary>Keeps one connection open for a group of sequential reads.</summary>
    public async Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(read);
        EnsureTenantAccess(ct);
        if (_current.Value is not null)
        {
            return await read(ct).ConfigureAwait(false);
        }

        await using Pencil2DbContext context = CreateContext();
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using UnitScope scope = Enter(context, transaction: null);
        return await read(ct).ConfigureAwait(false);
    }

    internal Pencil2DbContext CreateContext()
    {
        if (_tenantScope is null)
        {
            return _factory.CreateDbContext();
        }

        // Refuse before asking the factory for anything: a context created
        // outside a live tenant operation can never be validated or leased.
        _tenantScope.RequireEntry();
        Pencil2DbContext context = _factory.CreateDbContext();
        try
        {
            _tenantScope.Validate(context);
        }
        catch
        {
            context.Dispose();
            throw;
        }

        return context;
    }

    /// <summary>
    /// Tenant-mode gate used by this scope and by <see cref="EfUnitOfWork"/>:
    /// cancellation, a missing/revoked tenant entry, a revoked (disposed elsewhere
    /// but inherited here) ambient state, or an ambient state stamped for a
    /// different operation/destination all throw. No-op without a tenant scope.
    /// </summary>
    internal void EnsureTenantAccess(CancellationToken ct = default)
    {
        if (_tenantScope is null)
        {
            return;
        }

        ct.ThrowIfCancellationRequested();
        TenantOperationScope.Entry entry = _tenantScope.RequireEntry();
        AmbientState? state = _current.Value;
        if (state is null)
        {
            return;
        }

        if (state.Revoked)
        {
            throw new InvalidOperationException(
                "Ambient database scope is stale: this async flow inherited a unit that was already disposed.");
        }

        if (state.OperationId != entry.OperationId
            || !TenantOperationScope.DestinationMatches(state.Destination, entry.Destination))
        {
            throw new InvalidOperationException(
                "Ambient database scope belongs to a different tenant operation or destination; refusing school data access.");
        }
        _tenantScope.Validate(state.Context);
    }

    /// <summary>
    /// Publishes the unit context for the remainder of the caller's async flow.
    /// Called by <see cref="EfUnitOfWork"/> after the transaction starts and before
    /// the work delegate runs, so repositories lease the same context.
    /// In tenant mode the context must already be stamped for the active operation
    /// and the published state is stamped with that operation id and destination;
    /// a stale or conflicting previously published state is refused instead of
    /// being overwritten.
    /// </summary>
    internal UnitScope Enter(Pencil2DbContext context, IDbContextTransaction? transaction)
    {
        ArgumentNullException.ThrowIfNull(context);
        AmbientState? previous = _current.Value;
        Guid? operationId = null;
        TenantDestination? destination = null;
        if (_tenantScope is not null)
        {
            EnsureTenantAccess();
            _tenantScope.Validate(context);
            TenantOperationScope.Entry entry = _tenantScope.RequireEntry();
            operationId = entry.OperationId;
            destination = entry.Destination;
        }

        var state = new AmbientState(context, transaction, operationId, destination);
        _current.Value = state;
        return new UnitScope(this, state, previous);
    }

    internal sealed record AmbientState(
        Pencil2DbContext Context,
        IDbContextTransaction? Transaction,
        Guid? OperationId = null,
        TenantDestination? Destination = null)
    {
        /// <summary>
        /// Set when the owning <see cref="UnitScope"/> is disposed. Flows that
        /// inherited this state object through <see cref="AsyncLocal{T}"/> keep
        /// referencing it after disposal and must refuse further access.
        /// </summary>
        internal volatile bool Revoked;
    }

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
                // Revoke before restoring: inherited AsyncLocal copies in child
                // flows still reference this state and must fail closed.
                _state.Revoked = true;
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
