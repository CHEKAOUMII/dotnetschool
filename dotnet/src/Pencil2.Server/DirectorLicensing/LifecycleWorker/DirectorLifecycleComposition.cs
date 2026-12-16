// Stages 14+15 integration: the trusted worker-only composition. This file
// is the ONLY place the privileged lifecycle connection
// (PENCIL2_LIFECYCLE_CS) is turned into data sources, and it is reachable
// solely from DirectorLifecycleCommand in the explicit worker process mode.
// Nothing here is registered in the web host: DirectorLicenseHost registers
// the Identity/Owner/Entitlements/Reports sources for HTTP, and this
// composition neither adds to nor reads that registration.
//
// Wiring of the real services:
// - Transfers (stage 14): DirectorTransferLifecycleService.RunDueAsync over
//   the lifecycle source, with school databases resolved per tenant by
//   DirectorLifecycleSchoolSourceResolver below.
// - Archives (stage 15): DirectorArchiveLifecycleService constructed with
//   PurgeExecutionEnabled=false, no purge executor and no external proof
//   verifier. Its SweepDueAsync tracks Sealed/PurgePending rows into
//   PurgeOverdue past purge_at; it never deletes anything.
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Composes the stage-14/15 services over the single lifecycle data source
/// for one worker run. Disposal closes every data source created here,
/// including per-tenant school sources cached by the resolver.
/// </summary>
internal sealed class DirectorLifecycleComposition : IAsyncDisposable
{
    private static readonly string[] RequiredTables =
    [
        "director.transfer_operations",
        "director.transfer_steps",
        "director.archives",
        "director.archive_holds",
        "director.archive_claims",
        "director.archive_events",
        "director.archive_purge_records",
        "director.archive_purge_items",
        "registry.routing",
    ];

    private readonly NpgsqlDataSource _lifecycleSource;
    private readonly DirectorLifecycleSchoolSourceResolver _schoolResolver;
    private readonly DirectorLifecycleOptions _options;

    private DirectorLifecycleComposition(
        NpgsqlDataSource lifecycleSource,
        DirectorLifecycleSchoolSourceResolver schoolResolver,
        DirectorLifecycleOptions options,
        DirectorLifecycleRunner runner,
        IReadOnlyList<string> dependencyWarnings)
    {
        _lifecycleSource = lifecycleSource;
        _schoolResolver = schoolResolver;
        _options = options;
        Runner = runner;
        DependencyWarnings = dependencyWarnings;
    }

    internal DirectorLifecycleRunner Runner { get; }

    /// <summary>Stable codes for dependencies that are missing but do not prevent the non-destructive legs (currently only the school credential resolver). Their presence downgrades any run/validate result to failure: missing dependencies are reported, never simulated as success.</summary>
    internal IReadOnlyList<string> DependencyWarnings { get; }

    internal bool SchoolCredentialResolverAvailable => _schoolResolver.HasCredentials;

    /// <summary>
    /// Builds the composition or refuses with a stable secret-free code.
    /// The archive service's web-shaped dependencies are satisfied inertly:
    /// every DirectorDatabase slot is the lifecycle source (the sweep API
    /// receives its source explicitly and never touches those slots) and
    /// the owner-session port always refuses, because scheduled work
    /// executes already-confirmed durable commands and must never mint or
    /// consume owner proofs.
    /// </summary>
    internal static bool TryCreate(
        DirectorLifecycleOptions options,
        IConfiguration configuration,
        TimeProvider clock,
        out DirectorLifecycleComposition? composition,
        out string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(clock);
        composition = null;
        errorCode = null;

        NpgsqlDataSource lifecycleSource;
        try
        {
            lifecycleSource = NpgsqlDataSource.Create(options.LifecycleConnectionString);
        }
        catch (Exception)
        {
            // Connection-string parser messages can embed supplied material.
            errorCode = DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
            return false;
        }

        var warnings = new List<string>();
        ITenantCredentialResolver? credentials = null;
        try
        {
            credentials = EnvironmentTenantCredentialResolver.Create(configuration, "MultiSchool");
        }
        catch (ArgumentException)
        {
            credentials = null;
        }

        if (credentials is null)
        {
            warnings.Add(DirectorLifecycleOptions.ErrorCodes.SchoolCredentialResolverMissing);
        }

        try
        {
            var database = new DirectorDatabase(lifecycleSource, lifecycleSource, lifecycleSource, lifecycleSource);
            IDirectorArchiveExternalProof? externalProof =
                !string.IsNullOrWhiteSpace(options.ExternalLedgerFile)
                && !string.IsNullOrWhiteSpace(options.LedgerPublicKeyFile)
                    ? new DirectorExternalLedgerArchiveProof(options.ExternalLedgerFile, options.LedgerPublicKeyFile)
                    : null;
            var archiveService = new DirectorArchiveLifecycleService(
                database,
                new DirectorLifecycleUnavailableOwnerSessions(),
                clock,
                new DirectorArchiveOptions(PurgeExecutionEnabled: false),
                externalProof: externalProof);
            var transferService = new DirectorTransferLifecycleService(clock);
            var schoolResolver = new DirectorLifecycleSchoolSourceResolver(lifecycleSource, credentials);
            var sealVerifier = new DirectorLifecycleSealVerifier(schoolResolver.ResolveAsync, options.StorageRoot);

            Func<CancellationToken, Task<int>>? syncExternalLedger =
                !string.IsNullOrWhiteSpace(options.ExternalLedgerFile)
                && !string.IsNullOrWhiteSpace(options.LedgerPublicKeyFile)
                && !string.IsNullOrWhiteSpace(options.LedgerSigningKeyFile)
                    ? ct => DirectorSignedExternalLedger.SyncFromRegistryAsync(
                        lifecycleSource,
                        options.ExternalLedgerFile!,
                        options.LedgerSigningKeyFile!,
                        options.LedgerPublicKeyFile!,
                        ct)
                    : null;

            Func<Guid, long, string?>? resolveCheckpointRef =
                !string.IsNullOrWhiteSpace(options.ExternalLedgerFile)
                && !string.IsNullOrWhiteSpace(options.LedgerPublicKeyFile)
                    ? (tenantId, archiveGen) =>
                    {
                        if (!DirectorSignedExternalLedger.TryLoadAndVerify(
                                options.ExternalLedgerFile!, options.LedgerPublicKeyFile!, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _))
                        {
                            return null;
                        }

                        DirectorSignedLedgerEntry? match = entries.LastOrDefault(e =>
                            e.TenantId == tenantId
                            && e.ArchiveGeneration == archiveGen
                            && e.Kind is DirectorSignedLedgerEventKind.Revocation
                                or DirectorSignedLedgerEventKind.OperationallyDeleted
                                or DirectorSignedLedgerEventKind.BackupExpiryVerified);
                        return match is null ? null : DirectorExternalLedgerArchiveProof.BuildCheckpointRef(match);
                    }
                    : null;

            Func<CancellationToken, Task<DirectorArchiveSealPassResult>>? sealPendingArchives = schoolResolver.HasCredentials
                ? async ct =>
                {
                    DirectorArchiveSealPassResult sealResult = await archiveService
                        .SealPendingAsync(lifecycleSource, sealVerifier, clock.GetUtcNow().AddDays(7), ct)
                        .ConfigureAwait(false);
                    if (sealResult.SealedTenantIds.Count > 0)
                    {
                        await MarkTenantsArchivedAsync(lifecycleSource, sealResult.SealedTenantIds, clock.GetUtcNow(), ct)
                            .ConfigureAwait(false);
                    }

                    return sealResult;
                }
                : null;

            Func<CancellationToken, Task<int>>? handoverExistingSchools = schoolResolver.HasCredentials
                ? ct => DirectorExistingSchoolHandover.RunAsync(
                    lifecycleSource,
                    schoolResolver.ResolveAsync,
                    archiveService,
                    externalProof,
                    resolveCheckpointRef,
                    clock,
                    ct)
                : null;

            Func<CancellationToken, Task<int>>? activateFirstSchools = schoolResolver.HasCredentials
                ? ct => DirectorFirstActivation.RunAsync(lifecycleSource, schoolResolver.ResolveAsync, clock, ct)
                : null;

            composition = new DirectorLifecycleComposition(
                lifecycleSource,
                schoolResolver,
                options,
                new DirectorLifecycleRunner(
                    ct => transferService.RunDueAsync(lifecycleSource, schoolResolver.ResolveAsync, ct, options.MaxTransfersPerRun),
                    ct => archiveService.SweepDueAsync(lifecycleSource, ct),
                    sealPendingArchives,
                    handoverExistingSchools,
                    activateFirstSchools,
                    syncExternalLedger),
                warnings);
            return true;
        }
        catch (Exception)
        {
            errorCode = DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
            return false;
        }
    }

    internal static async Task MarkTenantsArchivedAsync(
        NpgsqlDataSource registry,
        IReadOnlyList<Guid> tenantIds,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        const string savepoint = "archive_tenant";
        foreach (Guid tenantId in tenantIds)
        {
            await transaction.SaveAsync(savepoint, ct).ConfigureAwait(false);
            try
            {
                await using var cmd = new NpgsqlCommand(
                    """
                    UPDATE registry.tenants
                    SET status = 'Archived', updated_at_utc = @now
                    WHERE tenant_id = @tenant_id AND status = 'Archiving'
                    """, connection, transaction);
                cmd.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now.ToUniversalTime() });
                cmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation)
            {
                // Pre-migration registries keep status='Suspended'/'Archiving'.
                await transaction.RollbackAsync(savepoint, ct).ConfigureAwait(false);
            }

            await transaction.ReleaseAsync(savepoint, ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Non-mutating validation: the lifecycle source answers and every table
    /// the two services need exists. Returns null when valid, otherwise a
    /// stable secret-free error code.
    /// </summary>
    internal async Task<string?> ValidateAsync(CancellationToken ct)
    {
        try
        {
            await using NpgsqlConnection connection = await _lifecycleSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand command = new(
                """
                SELECT table_schema || '.' || table_name
                FROM information_schema.tables
                WHERE (table_schema = 'director' AND table_name IN
                       ('transfer_operations', 'transfer_steps', 'archives', 'archive_holds',
                        'archive_claims', 'archive_events', 'archive_purge_records', 'archive_purge_items'))
                   OR (table_schema = 'registry' AND table_name = 'routing')
                """, connection);
            var present = new HashSet<string>(StringComparer.Ordinal);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                present.Add(reader.GetString(0));
            }

            if (!RequiredTables.All(present.Contains))
            {
                return DirectorLifecycleOptions.ErrorCodes.RequiredTablesMissing;
            }

            if (!string.IsNullOrWhiteSpace(_options.ExternalLedgerFile))
            {
                if (string.IsNullOrWhiteSpace(_options.LedgerPublicKeyFile)
                    || !File.Exists(_options.LedgerPublicKeyFile))
                {
                    return DirectorLifecycleOptions.ErrorCodes.ExternalLedgerInvalid;
                }

                if (!string.IsNullOrWhiteSpace(_options.LedgerSigningKeyFile)
                    && !File.Exists(_options.LedgerSigningKeyFile))
                {
                    return DirectorLifecycleOptions.ErrorCodes.ExternalLedgerInvalid;
                }

                if (File.Exists(_options.ExternalLedgerFile)
                    && !DirectorSignedExternalLedger.TryLoadAndVerify(
                        _options.ExternalLedgerFile, _options.LedgerPublicKeyFile, out _, out _))
                {
                    return DirectorLifecycleOptions.ErrorCodes.ExternalLedgerInvalid;
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return DirectorLifecycleOptions.ErrorCodes.DependencyUnavailable;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _schoolResolver.DisposeAsync().ConfigureAwait(false);
        await _lifecycleSource.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Fail-closed owner-session port for worker composition. The web archive
/// and transfer slices consume one-time proofs inside HTTP transactions;
/// the scheduled worker never does. Authentication always returns null and
/// consumption always returns false, so any future code path that asked for
/// a proof here would fail closed instead of borrowing web authority.
/// </summary>
internal sealed class DirectorLifecycleUnavailableOwnerSessions : IOwnerSessions
{
    public Task<Guid?> AuthenticateAsync(HttpContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<Guid?>(null);
    }

    public Task<bool> ConsumeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid ownerId, string sessionToken, Guid challengeId, string proof,
        string resource, Guid resourceId, long revision, string action, string payload,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(false);
    }
}

/// <summary>
/// Resolves a source school database for stage-14 cutover steps. Unlike the
/// web TenantRouter (Active tenants only), this reads the routing row for a
/// tenant in ANY status: by the time the school steps run, registry closure
/// has already moved the source tenant out of Active. The credential triple
/// is resolved through the trusted secret-store resolver, the connection's
/// database name must match the routing row, and the physical database must
/// prove itself (current_database plus the singleton school identity) before
/// the source is handed over. Every failure returns null, which the transfer
/// pipeline records as a failed, retryable step; nothing is simulated.
///
/// Known boundary: this does not repeat TenantRouter's compiled-migration
/// equality check. The parent may replace this resolver with a fuller
/// verification when composing the worker for a specific deployment.
/// </summary>
internal sealed class DirectorLifecycleSchoolSourceResolver : IAsyncDisposable
{
    private readonly NpgsqlDataSource _registrySource;
    private readonly ITenantCredentialResolver? _credentials;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, CachedSource> _cache = [];

    internal DirectorLifecycleSchoolSourceResolver(
        NpgsqlDataSource registrySource,
        ITenantCredentialResolver? credentials)
    {
        _registrySource = registrySource ?? throw new ArgumentNullException(nameof(registrySource));
        _credentials = credentials;
    }

    internal bool HasCredentials => _credentials is not null;

    internal async Task<NpgsqlDataSource?> ResolveAsync(Guid tenantId, CancellationToken ct)
    {
        if (_credentials is null || tenantId == Guid.Empty)
        {
            return null;
        }

        ct.ThrowIfCancellationRequested();

        string? clusterId = null;
        string? credentialRef = null;
        long credentialVersion = 0;
        string? databaseName = null;
        try
        {
            await using NpgsqlConnection connection = await _registrySource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand command = new(
                """
                SELECT cluster_id, credential_ref, credential_version, database_name
                FROM registry.routing
                WHERE tenant_id = @tenant_id
                """, connection);
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            clusterId = reader.IsDBNull(0) ? null : reader.GetString(0);
            credentialRef = reader.IsDBNull(1) ? null : reader.GetString(1);
            credentialVersion = reader.IsDBNull(2) ? 0 : reader.GetInt64(2);
            databaseName = reader.IsDBNull(3) ? null : reader.GetString(3);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(clusterId) || string.IsNullOrWhiteSpace(credentialRef)
            || credentialVersion < 1 || string.IsNullOrWhiteSpace(databaseName))
        {
            return null;
        }

        string connectionString;
        try
        {
            connectionString = await _credentials.ResolveAsync(
                clusterId.Trim(), credentialRef.Trim(), credentialVersion, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }

        string? resolvedDatabase;
        try
        {
            resolvedDatabase = new NpgsqlConnectionStringBuilder(connectionString).Database;
        }
        catch (Exception)
        {
            return null;
        }

        if (!string.Equals(resolvedDatabase, databaseName.Trim(), StringComparison.Ordinal))
        {
            return null;
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(tenantId, out CachedSource? cached)
                && string.Equals(cached.ConnectionString, connectionString, StringComparison.Ordinal))
            {
                return cached.Source;
            }
        }

        NpgsqlDataSource candidate;
        try
        {
            candidate = NpgsqlDataSource.Create(connectionString);
        }
        catch (Exception)
        {
            return null;
        }

        try
        {
            if (!await VerifySchoolDatabaseAsync(candidate, tenantId, databaseName.Trim(), ct).ConfigureAwait(false))
            {
                await candidate.DisposeAsync().ConfigureAwait(false);
                return null;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await candidate.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception)
        {
            await candidate.DisposeAsync().ConfigureAwait(false);
            return null;
        }

        CachedSource? replaced = null;
        NpgsqlDataSource? duplicateToDispose = null;
        NpgsqlDataSource result;
        lock (_gate)
        {
            if (_cache.TryGetValue(tenantId, out CachedSource? existing)
                && string.Equals(existing.ConnectionString, connectionString, StringComparison.Ordinal))
            {
                // A concurrent/earlier resolve already cached this route.
                duplicateToDispose = candidate;
                result = existing.Source;
            }
            else
            {
                if (_cache.TryGetValue(tenantId, out CachedSource? previous))
                {
                    replaced = previous;
                }

                _cache[tenantId] = new CachedSource(connectionString, candidate);
                result = candidate;
            }
        }

        if (duplicateToDispose is not null)
        {
            await duplicateToDispose.DisposeAsync().ConfigureAwait(false);
        }
        else if (replaced is not null)
        {
            await replaced.Source.DisposeAsync().ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<bool> VerifySchoolDatabaseAsync(
        NpgsqlDataSource source, Guid tenantId, string databaseName, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);

        await using (NpgsqlCommand database = new("SELECT current_database()", connection))
        {
            object? scalar = await database.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (!string.Equals(scalar as string, databaseName, StringComparison.Ordinal))
            {
                return false;
            }
        }

        await using NpgsqlCommand identity = new(
            "SELECT tenant_id FROM school_identity.identity", connection);
        await using NpgsqlDataReader reader = await identity.ExecuteReaderAsync(ct).ConfigureAwait(false);
        int rows = 0;
        Guid? seen = null;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows++;
            seen = reader.GetFieldValue<Guid>(0);
        }

        return rows == 1 && seen == tenantId;
    }

    public async ValueTask DisposeAsync()
    {
        CachedSource[] cached;
        lock (_gate)
        {
            cached = [.. _cache.Values];
            _cache.Clear();
        }

        foreach (CachedSource entry in cached)
        {
            await entry.Source.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed record CachedSource(string ConnectionString, NpgsqlDataSource Source);
}
