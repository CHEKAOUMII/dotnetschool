using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Short-lived, per-operation tenant scope (registered as a singleton; the flow
/// state lives in an <see cref="AsyncLocal{T}"/> and is bound to its owning host).
/// <see cref="Enter"/> pushes one immutable <see cref="TenantDestination"/> plus a
/// fresh operation id for the remainder of the caller's async flow. Nested entry —
/// including entry from a flow that merely inherited the entry through
/// <see cref="AsyncLocal{T}"/> after disposal — is refused. Disposing the handle
/// revokes the entry object itself, so child flows that inherited it observe a
/// stale scope and fail on every subsequent access instead of silently continuing
/// against a finished operation. The caller owns and disposes the destination's
/// data source; this scope never disposes it.
/// </summary>
public sealed class TenantOperationScope
{
    private static readonly AsyncLocal<Entry?> s_current = new();
    private static readonly ConditionalWeakTable<DbContext, ContextStamp> s_contextStamps = new();


    /// <summary>
    /// The operation id of the active tenant operation in this flow.
    /// Throws <see cref="InvalidOperationException"/> when no operation is active
    /// or the inherited entry was already disposed.
    /// </summary>
    public Guid OperationId => RequireEntry().OperationId;

    /// <summary>
    /// Pushes <paramref name="destination"/> as the current tenant operation for
    /// this async flow and returns the handle that ends it. Refuses a cancelled
    /// <paramref name="ct"/>, a null destination, and any pre-existing entry
    /// (live conflict or stale inherited entry). Dispose the handle (including on
    /// exception paths, e.g. via <c>using</c>) to revoke the operation everywhere.
    /// </summary>
    public IDisposable Enter(TenantDestination destination, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ct.ThrowIfCancellationRequested();

        RequireUnbound();
        var entry = new Entry(this, Guid.NewGuid(), destination, ct);
        s_current.Value = entry;
        return new ScopeHandle(entry);
    }

    public static void RequireUnbound()
    {
        Entry? current = s_current.Value;
        if (current is not null)
        {
            throw new InvalidOperationException(current.IsRevoked
                ? "Tenant operation scope is stale: this async flow inherited an entry that was already disposed."
                : "A tenant operation is already active in this async flow; nested tenant operations are not allowed.");
        }

    }

    /// <summary>Returns the active destination, or throws when missing/stale.</summary>
    public TenantDestination RequireCurrent() => RequireEntry().Destination;

    /// <summary>
    /// Factory contract: every school-context factory calls this immediately after
    /// creating a context, passing the active operation id (from
    /// <see cref="OperationId"/>) or <see cref="Guid.Empty"/> when no tenant
    /// operation is active (legacy/SQLite/design-time creation). With a live
    /// operation the context is bound to that operation's destination and, for
    /// PostgreSQL contexts, its connection target is verified against the
    /// destination's data source (database, host, port, user) before any
    /// connection is opened. With no active operation the context is recorded as
    /// unbound/legacy: it can never be adopted by a later operation in this flow.
    /// Re-stamping the same operation is a no-op; stamping with a different
    /// operation or for a revoked operation throws.
    /// </summary>
    public static void Stamp(DbContext context, Guid operationId)
    {
        ArgumentNullException.ThrowIfNull(context);

        ContextStamp stamp;
        if (operationId == Guid.Empty)
        {
            stamp = new ContextStamp(Guid.Empty, null);
        }
        else
        {
            Entry? entry = s_current.Value;
            if (entry is not null && entry.IsRevoked)
            {
                throw new InvalidOperationException(
                    "Cannot stamp a DbContext for a stale tenant operation: this async flow inherited a disposed entry.");
            }

            if (entry is null)
            {
                // Created outside any tenant operation: record the claimed id as
                // unbound so the context can never join a real operation later.
                stamp = new ContextStamp(operationId, null);
            }
            else
            {
                if (entry.OperationId != operationId)
                {
                    throw new InvalidOperationException(
                        "Cannot stamp a DbContext for a different tenant operation than the active one.");
                }

                VerifyConnectionTarget(context, entry.Destination);
                stamp = new ContextStamp(operationId, entry.Destination);
            }
        }

        if (s_contextStamps.TryGetValue(context, out ContextStamp? existing))
        {
            if (existing.OperationId != stamp.OperationId
                || !DestinationMatches(existing.Destination, stamp.Destination))
            {
                throw new InvalidOperationException(
                    "DbContext is already stamped for a different tenant operation or destination.");
            }

            return;
        }

        s_contextStamps.Add(context, stamp);
    }

    /// <summary>
    /// Borrower contract: throws unless <paramref name="context"/> was stamped for
    /// the currently active operation and destination and (for PostgreSQL) its
    /// connection still targets that destination's data source. Ambient leasing
    /// calls this on every borrow; raw-SQL borrowers call it before using a
    /// context or connection obtained elsewhere.
    /// </summary>
    public void Validate(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Entry entry = RequireEntry();

        if (!s_contextStamps.TryGetValue(context, out ContextStamp? stamp)
            || stamp.OperationId != entry.OperationId
            || !DestinationMatches(stamp.Destination, entry.Destination))
        {
            throw new InvalidOperationException(
                "DbContext is not stamped for the current tenant operation and destination; refusing school data access.");
        }

        VerifyConnectionTarget(context, entry.Destination);
    }


    internal Entry RequireEntry()
    {
        Entry? entry = s_current.Value;
        if (entry is null || !ReferenceEquals(entry.Owner, this))
        {
            throw new InvalidOperationException(
                "No active tenant operation in this async flow; school data access requires an entered TenantOperationScope.");
        }

        if (entry.IsRevoked)
        {
            throw new InvalidOperationException(
                "Tenant operation scope is stale: the operation was already disposed in this async flow's origin.");
        }

        entry.Cancellation.ThrowIfCancellationRequested();
        return entry;
    }

    internal static bool DestinationMatches(TenantDestination? left, TenantDestination? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return left.TenantId == right.TenantId
            && string.Equals(left.ClusterId, right.ClusterId, StringComparison.Ordinal)
            && string.Equals(left.DatabaseName, right.DatabaseName, StringComparison.Ordinal)
            && left.AccessGeneration == right.AccessGeneration
            && left.Revision == right.Revision
            && left.CredentialVersion == right.CredentialVersion
            && ReferenceEquals(left.DataSource, right.DataSource);
    }

    private static void VerifyConnectionTarget(DbContext context, TenantDestination destination)
    {
        if (!context.Database.IsNpgsql())
        {
            return;
        }

        string? contextConnectionString = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(contextConnectionString))
        {
            throw new InvalidOperationException(
                "PostgreSQL DbContext has no connection string; cannot verify it targets the tenant destination.");
        }

        NpgsqlConnectionStringBuilder contextSettings;
        NpgsqlConnectionStringBuilder destinationSettings;
        try
        {
            contextSettings = new NpgsqlConnectionStringBuilder(contextConnectionString);
            destinationSettings = new NpgsqlConnectionStringBuilder(destination.DataSource.ConnectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException(
                "Cannot verify the DbContext connection target against the tenant destination.");
        }

        bool matches = string.Equals(contextSettings.Database, destination.DatabaseName, StringComparison.Ordinal)
            && string.Equals(destinationSettings.Database, destination.DatabaseName, StringComparison.Ordinal)
            && string.Equals(contextSettings.Host, destinationSettings.Host, StringComparison.OrdinalIgnoreCase)
            && contextSettings.Port == destinationSettings.Port
            && string.Equals(contextSettings.Username, destinationSettings.Username, StringComparison.Ordinal);
        if (!matches)
        {
            throw new InvalidOperationException(
                "DbContext connection does not target the current tenant destination's data source; refusing school data access.");
        }
    }

    internal sealed class Entry
    {
        private int _revoked;

        internal Entry(TenantOperationScope owner, Guid operationId, TenantDestination destination, CancellationToken cancellation)
        {
            Owner = owner;
            Cancellation = cancellation;
            OperationId = operationId;
            Destination = destination;
        }

        internal TenantOperationScope Owner { get; }
        internal CancellationToken Cancellation { get; }
        internal Guid OperationId { get; }

        internal TenantDestination Destination { get; }
        internal Pencil2.Application.Calendar.ISchoolYearCalendarSnapshot? Calendar;

        internal bool IsRevoked => Volatile.Read(ref _revoked) != 0;

        internal void Revoke() => Interlocked.Exchange(ref _revoked, 1);
    }

    private sealed record ContextStamp(Guid OperationId, TenantDestination? Destination);

    private sealed class ScopeHandle : IDisposable
    {
        private readonly Entry _entry;
        private int _disposed;

        internal ScopeHandle(Entry entry) => _entry = entry;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            // Revoke first: flows that inherited this entry object (AsyncLocal
            // copies in child tasks) now observe a stale scope even though their
            // own AsyncLocal slot still references the entry.
            _entry.Revoke();
            if (ReferenceEquals(s_current.Value, _entry))
            {
                s_current.Value = null;
            }
        }
    }
}
