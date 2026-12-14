using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Tenancy.Routing;

/// <summary>
/// Live, fail-closed tenant routing. Every call re-reads the
/// <c>registry.routing</c> view (no caching, no grace period, no fallback to
/// another tenant or a configured database), requires the exact status
/// <c>Active</c>, resolves the credential through the trusted
/// <see cref="ITenantCredentialResolver"/>, then verifies the physical tenant
/// database before returning: exact <c>current_database()</c>, the singleton
/// <c>school_identity.identity.tenant_id</c>, and a
/// <c>__EFMigrationsHistory</c> exactly equal to the compiled
/// <c>Pencil2.Infrastructure.PostgreSql</c> migrations. The returned
/// <see cref="TenantDestination.DataSource"/> is created fresh per call and
/// is owned (and disposed) by the caller. The login code is a routing key
/// only; it never grants academic access by itself.
/// </summary>
/// <remarks>
/// Rotation fence (spec §3.5/O07): the registry trigger raises
/// <c>AccessGeneration</c> whenever the destination or credential changes.
/// When a later resolve of the same tenant observes a changed route
/// fingerprint (cluster, database, credential reference/version or access
/// generation), every previously issued destination for that tenant is
/// fenced at once — its physical-connection initializer refuses new
/// connections and disposal of its data source is initiated (pools close;
/// leased connections close when returned) — and all sessions stored in
/// the newly verified database are physically revoked in one transaction
/// before the new route is served. Disposing an already-fenced source a
/// second time, as the owning caller still does, is harmless.
/// </remarks>
public sealed partial class TenantRouter
{
    private const string ActiveStatus = "Active";
    private const string RegistryUnavailableMessage = "Tenant registry is unavailable.";
    private const string RegistryInconsistentMessage = "Tenant registry returned inconsistent routing data.";
    private const string DestinationUnverifiedMessage = "Tenant destination could not be verified.";

    private static readonly FrozenSet<string> ExpectedPostgreSqlMigrationIds = LoadExpectedPostgreSqlMigrationIds().ToFrozenSet(StringComparer.Ordinal);

    private static readonly Action<ILogger, Guid, string, Exception?> LogSubscriptionDenied =
        LoggerMessage.Define<Guid, string>(
            LogLevel.Warning,
            new EventId(1, "SubscriptionAdmissionDenied"),
            "Subscription admission denied for tenant {TenantId} reason {ReasonCode}");

    private readonly NpgsqlDataSource _registry;
    private readonly ITenantCredentialResolver _credentials;
    private readonly ConcurrentDictionary<Guid, TenantRouteState> _routeStates = new();

    private readonly ILogger<TenantRouter>? _logger;

    // Wave-7 feature-15 wiring: optional and DISABLED BY DEFAULT. When the
    // gate is off the store is never queried and routing behaviour is exactly
    // as before integration (operational Active only). When on, resolution
    // is read-shaped admission (isWrite: false): subscription denial here
    // blocks login/resolve; write paths must re-check with isWrite: true
    // (remaining integration item, see wave-7 final report S5).
    private readonly RegistrySubscriptionStore? _subscriptions;
    private readonly bool _subscriptionGateEnabled;
    private readonly TimeProvider _subscriptionClock;

    public TenantRouter(NpgsqlDataSource registry, ITenantCredentialResolver credentials,
        ILogger<TenantRouter>? logger = null,
        RegistrySubscriptionStore? subscriptions = null,
        bool subscriptionGateEnabled = false,
        TimeProvider? subscriptionClock = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(credentials);
        _registry = registry;
        _credentials = credentials;
        _logger = logger;
        _subscriptions = subscriptions;
        _subscriptionGateEnabled = subscriptionGateEnabled;
        _subscriptionClock = subscriptionClock ?? TimeProvider.System;
    }

    /// <summary>
    /// Resolves a login code (normalized via <see cref="LoginCode.Normalize"/>
    /// before any database is touched) to a verified tenant destination.
    /// </summary>
    public async Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default)
    {
        string normalized = LoginCode.Normalize(loginCode);
        RoutingRow row = await ReadRoutingRowAsync(normalized, tenantId: null, ct).ConfigureAwait(false);
        return await ResolveVerifiedDestinationAsync(row, ct).ConfigureAwait(false);
    }

    /// <summary>Resolves a trusted tenant id (for example a background job's) to a verified destination.</summary>
    public async Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        RoutingRow row = await ReadRoutingRowAsync(normalizedLoginCode: null, tenantId, ct).ConfigureAwait(false);
        return await ResolveVerifiedDestinationAsync(row, ct).ConfigureAwait(false);
    }

    private async Task<RoutingRow> ReadRoutingRowAsync(
        string? normalizedLoginCode,
        Guid? tenantId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        TenantOperationScope.RequireUnbound();
        RoutingRow? row = null;
        try
        {
            await using NpgsqlConnection connection = _registry.CreateConnection();
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand command = connection.CreateCommand();
            if (normalizedLoginCode is not null)
            {
                command.CommandText = """
                    SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
                           credential_ref, credential_version, revision, access_generation, tenant_kind
                    FROM registry.routing
                    WHERE login_code_normalized = @login_code_normalized
                    """;
                command.Parameters.Add(new NpgsqlParameter("login_code_normalized", NpgsqlDbType.Text)
                {
                    Value = normalizedLoginCode,
                });
            }
            else
            {
                command.CommandText = """
                    SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
                           credential_ref, credential_version, revision, access_generation, tenant_kind
                    FROM registry.routing
                    WHERE tenant_id = @tenant_id
                    """;
                command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid)
                {
                    Value = tenantId!.Value,
                });
            }

            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (row is not null)
                {
                    throw new TenantRegistryUnavailableException(RegistryInconsistentMessage);
                }

                row = new RoutingRow(
                    TenantId: reader.GetGuid(0),
                    LoginCodeNormalized: reader.GetString(1),
                    Status: reader.GetString(2),
                    ClusterId: reader.GetString(3),
                    DatabaseName: reader.GetString(4),
                    CredentialRef: reader.GetString(5),
                    CredentialVersion: reader.GetInt64(6),
                    Revision: reader.GetInt64(7),
                    AccessGeneration: reader.GetInt64(8),
                    TenantKind: reader.GetString(9));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsDatabaseReadFailure(ex))
        {
            throw new TenantRegistryUnavailableException(RegistryUnavailableMessage);
        }

        if (row is null)
        {
            throw new TenantNotFoundException("Tenant was not found.", tenantId, normalizedLoginCode);
        }

        ValidateRoutingRow(row, normalizedLoginCode, tenantId);
        await EnforceSubscriptionAdmissionAsync(row, ct).ConfigureAwait(false);
        return row;
    }

    /// <summary>
    /// Feature-15 admission check, evaluated only when the gate is enabled:
    /// after the operational Active check above (operational state always
    /// wins), load the tenant's own subscription live (no caching) and deny
    /// uniformly on any non-allow outcome. Gate off returns immediately
    /// without touching the store, preserving today's routing exactly.
    /// </summary>
    private async Task EnforceSubscriptionAdmissionAsync(RoutingRow row, CancellationToken ct)
    {
        if (!_subscriptionGateEnabled)
        {
            return;
        }

        RegistrySubscriptionRecord? subscription;
        try
        {
            subscription = _subscriptions is null
                ? null
                : await _subscriptions.GetAsync(row.TenantId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsDatabaseReadFailure(ex))
        {
            throw new TenantRegistryUnavailableException(RegistryUnavailableMessage, ex);
        }

        SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active,
            subscription,
            row.TenantId,
            _subscriptionClock.GetUtcNow(),
            isWrite: false,
            gateEnabled: true);
        if (!decision.Allowed)
        {
            // Secret-free uniform denial; the precise reason code stays in
            // operator-side diagnostics, never in a client-visible message.
            if (_logger is not null)
            {
                LogSubscriptionDenied(_logger, row.TenantId, decision.ReasonCode, null);
            }
            throw new TenantNotActiveException("Tenant is not active.", row.TenantId, decision.ReasonCode);
        }
    }

    private static void ValidateRoutingRow(RoutingRow row, string? normalizedLoginCode, Guid? tenantId)
    {
        if (row.TenantId == Guid.Empty
            || (tenantId.HasValue && row.TenantId != tenantId.Value)
            || (normalizedLoginCode is not null
                && !string.Equals(row.LoginCodeNormalized, normalizedLoginCode, StringComparison.Ordinal)))
        {
            throw new TenantRegistryUnavailableException(RegistryInconsistentMessage);
        }

        string canonicalLoginCode;
        try
        {
            canonicalLoginCode = LoginCode.Normalize(row.LoginCodeNormalized);
        }
        catch (ArgumentException ex)
        {
            throw new TenantRegistryUnavailableException(RegistryInconsistentMessage, ex);
        }

        if (!string.Equals(canonicalLoginCode, row.LoginCodeNormalized, StringComparison.Ordinal))
        {
            throw new TenantRegistryUnavailableException(RegistryInconsistentMessage);
        }

        if (!string.Equals(row.Status, ActiveStatus, StringComparison.Ordinal))
        {
            throw new TenantNotActiveException("Tenant is not active.", row.TenantId, row.Status);
        }

        if (row.TenantKind is not ("Production" or "Trial" or "Training" or "Demo")
            || string.IsNullOrWhiteSpace(row.ClusterId)
            || string.IsNullOrWhiteSpace(row.DatabaseName)
            || string.IsNullOrWhiteSpace(row.CredentialRef)
            || row.CredentialVersion < 1
            || row.Revision < 1
            || row.AccessGeneration < 1)
        {
            throw new TenantRegistryUnavailableException(RegistryInconsistentMessage);
        }
    }

    private async Task<TenantDestination> ResolveVerifiedDestinationAsync(RoutingRow row, CancellationToken ct)
    {
        string connectionString;
        try
        {
            connectionString = await _credentials.ResolveAsync(
                row.ClusterId, row.CredentialRef, row.CredentialVersion, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Resolver exceptions can contain credentials, even on cancellation.
            throw new OperationCanceledException(ct);
        }
        catch (Exception)
        {
            throw new TenantCredentialResolutionException(
                "Tenant credentials are unavailable.", row.TenantId, innerException: null);
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new TenantCredentialResolutionException(
                "Tenant credentials are unavailable.", row.TenantId, innerException: null);
        }

        RouteFence fence = new RouteFence();
        NpgsqlDataSource tenantSource;
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString);
            if (string.IsNullOrWhiteSpace(settings.Host) || settings.Host.Contains(',')
                || string.IsNullOrWhiteSpace(settings.Username) || string.IsNullOrWhiteSpace(settings.Database))
            {
                throw new InvalidOperationException();
            }

            settings.SearchPath = "public";
            settings.PersistSecurityInfo = false;
            settings.IncludeErrorDetail = false;
            settings.MinPoolSize = 0;
            settings.MaxPoolSize = Math.Min(4, settings.MaxPoolSize);
            // A later physical connection must pass the same checks as the initial probe.
            tenantSource = new NpgsqlDataSourceBuilder(settings.ConnectionString)
                .UsePhysicalConnectionInitializer(
                    connection => VerifyConnection(connection, row, fence),
                    connection => VerifyConnectionAsync(connection, row, fence, ct))
                .Build();
        }
        catch (Exception)
        {
            throw new TenantCredentialResolutionException(
                "Tenant credentials are unavailable.", row.TenantId, innerException: null);
        }

        try
        {
            await using var probe = await tenantSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            TenantDestination destination = new TenantDestination(
                TenantId: row.TenantId,
                ClusterId: row.ClusterId,
                DatabaseName: row.DatabaseName,
                AccessGeneration: row.AccessGeneration,
                Revision: row.Revision,
                CredentialVersion: row.CredentialVersion,
                DataSource: tenantSource) { TenantKind = row.TenantKind };
            await RegisterVerifiedRouteAsync(row, destination, fence, ct).ConfigureAwait(false);
            return destination;
        }
        catch (Exception ex)
        {
            await DisposeDataSourceAsync(tenantSource).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (ex is TenantDestinationVerificationException)
            {
                throw;
            }
            // Driver exceptions may include credentials or physical database names.
            ReportFailure(row.TenantId, "connection");
            throw new TenantDestinationVerificationException(DestinationUnverifiedMessage, row.TenantId);
        }
    }

    private static NpgsqlCommand IdentityProbe(NpgsqlConnection connection) => new("""
        SELECT current_database(), ARRAY(SELECT tenant_id FROM school_identity.identity LIMIT 2),
               ARRAY(SELECT "MigrationId" FROM public."__EFMigrationsHistory")
        """, connection);

    private void VerifyConnection(NpgsqlConnection connection, RoutingRow row, RouteFence fence)
    {
        if (fence.IsRevoked)
        {
            ReportFailure(row.TenantId, "superseded");
            throw new TenantDestinationVerificationException(DestinationUnverifiedMessage, row.TenantId);
        }

        using var command = IdentityProbe(connection);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || !Matches(reader, row, fence))
        {
            throw new TenantDestinationVerificationException(DestinationUnverifiedMessage, row.TenantId);
        }
    }

    private async Task VerifyConnectionAsync(NpgsqlConnection connection, RoutingRow row, RouteFence fence, CancellationToken ct)
    {
        if (fence.IsRevoked)
        {
            ReportFailure(row.TenantId, "superseded");
            throw new TenantDestinationVerificationException(DestinationUnverifiedMessage, row.TenantId);
        }

        await using var command = IdentityProbe(connection);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false) || !Matches(reader, row, fence))
        {
            throw new TenantDestinationVerificationException(DestinationUnverifiedMessage, row.TenantId);
        }
    }

    [LoggerMessage(18, LogLevel.Warning, "Tenant destination check failed for {TenantId} ({Reason})")]
    private static partial void DestinationFailed(ILogger logger, Guid tenantId, string reason);

    private void ReportFailure(Guid tenantId, string reason)
    {
        if (_logger is not null)
        {
            DestinationFailed(_logger, tenantId, reason);
        }
    }

    private bool Matches(NpgsqlDataReader reader, RoutingRow row, RouteFence fence)
    {
        if (fence.IsRevoked)
        {
            ReportFailure(row.TenantId, "superseded");
            return false;
        }

        Guid[] identities = reader.GetFieldValue<Guid[]>(1);
        string[] migrations = reader.GetFieldValue<string[]>(2);
        if (!string.Equals(reader.GetString(0), row.DatabaseName, StringComparison.Ordinal)
            || identities.Length != 1 || identities[0] != row.TenantId)
        {
            ReportFailure(row.TenantId, "identity");
            return false;
        }
        if (migrations.Length == 0 || migrations.Length != ExpectedPostgreSqlMigrationIds.Count
            || !ExpectedPostgreSqlMigrationIds.SetEquals(migrations))
        {
            ReportFailure(row.TenantId, "schema");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Records a verified route for its tenant. The first route observed by
    /// this router instance only seeds the tracked fingerprint; when a later
    /// route's fingerprint differs, every previously issued route is fenced
    /// and the tenant's stored sessions are physically revoked in the newly
    /// verified database before the new route is returned. A failed
    /// revocation leaves the tracked fingerprint untouched (the next resolve
    /// retries) and the caller disposes the unregistered new source.
    /// </summary>
    private async Task RegisterVerifiedRouteAsync(
        RoutingRow row,
        TenantDestination destination,
        RouteFence fence,
        CancellationToken ct)
    {
        TenantRouteState state = _routeStates.GetOrAdd(row.TenantId, static _ => new TenantRouteState());
        await state.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RoutingFingerprint fingerprint = new RoutingFingerprint(
                row.ClusterId, row.DatabaseName, row.CredentialRef, row.CredentialVersion, row.AccessGeneration);
            if (state.Latest is not null && state.Latest != fingerprint)
            {
                FenceSupersededRoutes(state);
                await RevokeAllSessionsAsync(destination.DataSource, ct).ConfigureAwait(false);
                ReportSuperseded(row.TenantId);
            }

            state.Latest = fingerprint;
            PruneIssuedRoutes(state);
            state.IssuedSources.Add(new WeakReference<NpgsqlDataSource>(destination.DataSource));
            state.IssuedFences.Add(new WeakReference<RouteFence>(fence));
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private static void FenceSupersededRoutes(TenantRouteState state)
    {
        foreach (WeakReference<RouteFence> reference in state.IssuedFences)
        {
            if (reference.TryGetTarget(out RouteFence? fence))
            {
                fence.Revoke();
            }
        }

        foreach (WeakReference<NpgsqlDataSource> reference in state.IssuedSources)
        {
            if (reference.TryGetTarget(out NpgsqlDataSource? source))
            {
                // Initiate disposal now without blocking the rotation behind
                // in-flight work: pools close immediately and leased
                // connections are closed when their borrowers return them.
                _ = DisposeDataSourceAsync(source);
            }
        }

        state.IssuedFences.Clear();
        state.IssuedSources.Clear();
    }

    private static void PruneIssuedRoutes(TenantRouteState state)
    {
        state.IssuedFences.RemoveAll(reference => !reference.TryGetTarget(out _));
        state.IssuedSources.RemoveAll(reference => !reference.TryGetTarget(out _));
    }

    /// <summary>
    /// Physically revokes every session of the routed tenant inside its own
    /// database: all stored session rows are deleted and every per-user
    /// minimum-valid generation is raised past every issued login generation
    /// (mirroring <c>DbOpaqueSessionStore</c>'s bulk-revocation arithmetic),
    /// so no pre-rotation session can validate again even if a stale route
    /// snapshot were replayed against this database.
    /// </summary>
    private static async Task RevokeAllSessionsAsync(NpgsqlDataSource source, CancellationToken ct)
    {
        string nowText = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var deleteSessions = new NpgsqlCommand("DELETE FROM server_sessions;", connection, transaction))
        {
            await deleteSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var bumpGenerations = new NpgsqlCommand("""
            UPDATE server_user_session_generations
            SET latest_generation = latest_generation + 1,
                min_valid_generation = GREATEST(min_valid_generation, latest_generation + 2),
                updated_at_utc = @updated_at_utc;
            """, connection, transaction);
        bumpGenerations.Parameters.Add(new NpgsqlParameter("updated_at_utc", NpgsqlDbType.Text)
        {
            Value = nowText,
        });
        await bumpGenerations.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    [LoggerMessage(19, LogLevel.Warning, "Tenant route superseded for {TenantId}; previously issued destinations fenced and sessions revoked")]
    private static partial void RouteSuperseded(ILogger logger, Guid tenantId);

    private void ReportSuperseded(Guid tenantId)
    {
        if (_logger is not null)
        {
            RouteSuperseded(_logger, tenantId);
        }
    }

    private static async Task DisposeDataSourceAsync(NpgsqlDataSource source)
    {
        try
        {
            await source.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal on a failure path must never mask the routing failure.
        }
    }

    private static HashSet<string> LoadExpectedPostgreSqlMigrationIds()
    {
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Type type in typeof(PostgreSqlMigrationMarker).Assembly.GetTypes())
        {
            MigrationAttribute? attribute = type.GetCustomAttribute<MigrationAttribute>(inherit: false);
            if (attribute is not null && !string.IsNullOrEmpty(attribute.Id))
            {
                ids.Add(attribute.Id);
            }
        }

        return ids;
    }

    private static bool IsDatabaseReadFailure(Exception exception) =>
        exception is NpgsqlException
            or TimeoutException
            or InvalidOperationException
            or InvalidCastException
            or OverflowException
            or FormatException;

    private sealed record RoutingRow(
        Guid TenantId,
        string LoginCodeNormalized,
        string Status,
        string ClusterId,
        string DatabaseName,
        string CredentialRef,
        long CredentialVersion,
        long Revision,
        long AccessGeneration,
        string TenantKind);

    /// <summary>
    /// Route identity whose change means rotation: destination, credential
    /// and access generation. Revision is deliberately excluded — it also
    /// advances on unrelated registry updates that must not fence routes or
    /// revoke sessions.
    /// </summary>
    private sealed record RoutingFingerprint(
        string ClusterId,
        string DatabaseName,
        string CredentialRef,
        long CredentialVersion,
        long AccessGeneration);

    /// <summary>One-way fence shared by an issued route and its physical-connection initializer.</summary>
    private sealed class RouteFence
    {
        private int _revoked;

        public bool IsRevoked => Volatile.Read(ref _revoked) != 0;

        public void Revoke() => Interlocked.Exchange(ref _revoked, 1);
    }

    /// <summary>
    /// Per-tenant route-tracking state of this router instance. Issued routes
    /// are held weakly: the caller owns each destination, so an abandoned
    /// route stays collectable and is pruned on the next registration.
    /// </summary>
    private sealed class TenantRouteState
    {
        public SemaphoreSlim Gate { get; } = new SemaphoreSlim(1, 1);

        public RoutingFingerprint? Latest { get; set; }

        public List<WeakReference<RouteFence>> IssuedFences { get; } = [];

        public List<WeakReference<NpgsqlDataSource>> IssuedSources { get; } = [];
    }
}
