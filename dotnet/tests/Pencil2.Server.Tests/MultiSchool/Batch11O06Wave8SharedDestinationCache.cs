using System.Collections.Concurrent;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-8 diagnostic prototype (test-only, NOT production code): a faithful
/// miniature of the proposed <see cref="TenantRouter"/> change — reuse one
/// verified <see cref="NpgsqlDataSource"/> per tenant route fingerprint
/// (cluster, database, credential ref/version, access generation) while
/// still re-reading <c>registry.routing</c> live on every resolve.
/// Ownership differs from today on purpose: destinations returned by this
/// cache SHARE the cached source and callers must NOT dispose it; the cache
/// fences and disposes the old source only when a later live read observes
/// a changed fingerprint (mirroring the router's existing rotation fence).
/// Production adoption would move this logic into TenantRouter (coordinator
/// patch documented in the wave-8 agent-2 report); the probe here checks
/// database name + singleton tenant identity exactly like the router and
/// reads the migrations array without comparing it (the compiled-set
/// comparison stays in TenantRouter.Matches in production).
/// </summary>
internal sealed class Batch11O06Wave8SharedDestinationCache : IAsyncDisposable
{
    private sealed record RoutingRow(
        Guid TenantId,
        string Status,
        string ClusterId,
        string DatabaseName,
        string CredentialRef,
        long CredentialVersion,
        long Revision,
        long AccessGeneration,
        string TenantKind);

    private sealed class Entry(
        string fingerprint,
        TenantDestination destination,
        int[] fenceState)
    {
        public string Fingerprint { get; } = fingerprint;
        public TenantDestination Destination { get; } = destination;

        // Shared with the source's physical-connection initializer, which is
        // built before the destination exists.
        public int[] FenceState { get; } = fenceState;

        public bool IsFenced => Volatile.Read(ref FenceState[0]) != 0;
    }

    private readonly NpgsqlDataSource _registry;
    private readonly ITenantCredentialResolver _credentials;
    private readonly int _maxPoolSize;
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private readonly Dictionary<Guid, Entry> _entries = new();

    private int _registryReads;
    private int _cacheHits;
    private int _cacheMisses;
    private int _sourcesBuilt;
    private int _disposed;

    internal Batch11O06Wave8SharedDestinationCache(
        NpgsqlDataSource registry,
        ITenantCredentialResolver credentials,
        int maxPoolSize = 8)
    {
        _registry = registry;
        _credentials = credentials;
        _maxPoolSize = maxPoolSize;
    }

    internal int RegistryReads => Volatile.Read(ref _registryReads);
    internal int CacheHits => Volatile.Read(ref _cacheHits);
    internal int CacheMisses => Volatile.Read(ref _cacheMisses);
    internal int SourcesBuilt => Volatile.Read(ref _sourcesBuilt);

    public async Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        string normalized = LoginCode.Normalize(loginCode);
        RoutingRow row = await ReadRowAsync(normalized, ct).ConfigureAwait(false);
        string fingerprint = string.Join(
            "|", row.ClusterId, row.DatabaseName, row.CredentialRef,
            row.CredentialVersion, row.AccessGeneration);

        SemaphoreSlim gate = _gates.GetOrAdd(row.TenantId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_entries.TryGetValue(row.TenantId, out Entry? current)
                && string.Equals(current.Fingerprint, fingerprint, StringComparison.Ordinal)
                && !current.IsFenced)
            {
                Interlocked.Increment(ref _cacheHits);
                return CloneForRow(current.Destination, row);
            }

            Interlocked.Increment(ref _cacheMisses);
            (TenantDestination built, int[] fenceState) = await BuildAndVerifyAsync(row, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _sourcesBuilt);
            var replacement = new Entry(fingerprint, built, fenceState);
            if (_entries.TryGetValue(row.TenantId, out Entry? superseded))
            {
                Volatile.Write(ref superseded.FenceState[0], 1);
                // Fire-and-forget, mirroring TenantRouter.FenceSupersededRoutes:
                // pools close now, leased connections close when returned.
                _ = DisposeQuietlyAsync(superseded.Destination.DataSource);
            }

            _entries[row.TenantId] = replacement;
            return CloneForRow(built, row);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<RoutingRow> ReadRowAsync(string normalizedLoginCode, CancellationToken ct)
    {
        Interlocked.Increment(ref _registryReads);
        await using NpgsqlConnection connection = _registry.CreateConnection();
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT tenant_id, status, cluster_id, database_name, credential_ref,
                   credential_version, revision, access_generation, tenant_kind
            FROM registry.routing
            WHERE login_code_normalized = @login_code_normalized
            """;
        command.Parameters.Add(new NpgsqlParameter("login_code_normalized", NpgsqlDbType.Text)
        {
            Value = normalizedLoginCode,
        });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Tenant was not found (prototype).");
        }

        var row = new RoutingRow(
            TenantId: reader.GetGuid(0),
            Status: reader.GetString(1),
            ClusterId: reader.GetString(2),
            DatabaseName: reader.GetString(3),
            CredentialRef: reader.GetString(4),
            CredentialVersion: reader.GetInt64(5),
            Revision: reader.GetInt64(6),
            AccessGeneration: reader.GetInt64(7),
            TenantKind: reader.GetString(8));
        if (!string.Equals(row.Status, "Active", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Tenant is not active (prototype).");
        }

        return row;
    }

    private async Task<(TenantDestination Destination, int[] FenceState)> BuildAndVerifyAsync(RoutingRow row, CancellationToken ct)
    {
        string connectionString = await _credentials.ResolveAsync(
            row.ClusterId, row.CredentialRef, row.CredentialVersion, ct).ConfigureAwait(false);
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.SearchPath = "public";
        settings.PersistSecurityInfo = false;
        settings.IncludeErrorDetail = false;
        // The production patch point: pooling must be on for a shared source
        // to reuse physical connections (today's router inherits the
        // credential string's Pooling value and disposes the pool anyway).
        settings.Pooling = true;
        settings.MinPoolSize = 0;
        settings.MaxPoolSize = _maxPoolSize;

        int[] fenceState = [0];
        var source = new NpgsqlDataSourceBuilder(settings.ConnectionString)
            .UsePhysicalConnectionInitializer(
                connection => Verify(connection, row, () => Volatile.Read(ref fenceState[0]) != 0),
                connection => VerifyAsync(connection, row, () => Volatile.Read(ref fenceState[0]) != 0, ct))
            .Build();
        try
        {
            await using var probe = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
            _ = probe;
            return (new TenantDestination(
                TenantId: row.TenantId,
                ClusterId: row.ClusterId,
                DatabaseName: row.DatabaseName,
                AccessGeneration: row.AccessGeneration,
                Revision: row.Revision,
                CredentialVersion: row.CredentialVersion,
                DataSource: source) { TenantKind = row.TenantKind }, fenceState);
        }
        catch
        {
            await DisposeQuietlyAsync(source).ConfigureAwait(false);
            throw;
        }
    }

    private static void Verify(NpgsqlConnection connection, RoutingRow row, Func<bool> isFenced)
    {
        if (isFenced())
        {
            throw new InvalidOperationException("Route fenced (prototype).");
        }

        using var command = IdentityProbe(connection);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || !Matches(reader, row))
        {
            throw new InvalidOperationException("Destination unverified (prototype).");
        }
    }

    private static async Task VerifyAsync(
        NpgsqlConnection connection, RoutingRow row, Func<bool> isFenced, CancellationToken ct)
    {
        if (isFenced())
        {
            throw new InvalidOperationException("Route fenced (prototype).");
        }

        await using var command = IdentityProbe(connection);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false) || !Matches(reader, row))
        {
            throw new InvalidOperationException("Destination unverified (prototype).");
        }
    }

    private static NpgsqlCommand IdentityProbe(NpgsqlConnection connection) => new("""
        SELECT current_database(), ARRAY(SELECT tenant_id FROM school_identity.identity LIMIT 2),
               ARRAY(SELECT "MigrationId" FROM public."__EFMigrationsHistory")
        """, connection);

    private static bool Matches(NpgsqlDataReader reader, RoutingRow row)
    {
        Guid[] identities = reader.GetFieldValue<Guid[]>(1);
        return string.Equals(reader.GetString(0), row.DatabaseName, StringComparison.Ordinal)
            && identities.Length == 1
            && identities[0] == row.TenantId;
    }

    private static TenantDestination CloneForRow(TenantDestination template, RoutingRow row) => new(
        TenantId: row.TenantId,
        ClusterId: row.ClusterId,
        DatabaseName: row.DatabaseName,
        AccessGeneration: row.AccessGeneration,
        Revision: row.Revision,
        CredentialVersion: row.CredentialVersion,
        DataSource: template.DataSource) { TenantKind = row.TenantKind };

    private static async Task DisposeQuietlyAsync(NpgsqlDataSource source)
    {
        try
        {
            await source.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal on a fence/failure path must never mask the outcome.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (Entry entry in _entries.Values)
        {
            Volatile.Write(ref entry.FenceState[0], 1);
            await DisposeQuietlyAsync(entry.Destination.DataSource).ConfigureAwait(false);
        }
    }
}
