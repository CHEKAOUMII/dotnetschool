using System.Collections.Frozen;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;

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
public sealed partial class TenantRouter
{
    private const string ActiveStatus = "Active";
    private const string RegistryUnavailableMessage = "Tenant registry is unavailable.";
    private const string RegistryInconsistentMessage = "Tenant registry returned inconsistent routing data.";
    private const string DestinationUnverifiedMessage = "Tenant destination could not be verified.";

    private static readonly FrozenSet<string> ExpectedPostgreSqlMigrationIds = LoadExpectedPostgreSqlMigrationIds().ToFrozenSet(StringComparer.Ordinal);

    private readonly NpgsqlDataSource _registry;
    private readonly ITenantCredentialResolver _credentials;

    private readonly ILogger<TenantRouter>? _logger;

    public TenantRouter(NpgsqlDataSource registry, ITenantCredentialResolver credentials,
        ILogger<TenantRouter>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(credentials);
        _registry = registry;
        _credentials = credentials;
        _logger = logger;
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
        return row;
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
                    connection => VerifyConnection(connection, row),
                    connection => VerifyConnectionAsync(connection, row, ct))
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
            return new TenantDestination(
                TenantId: row.TenantId,
                ClusterId: row.ClusterId,
                DatabaseName: row.DatabaseName,
                AccessGeneration: row.AccessGeneration,
                Revision: row.Revision,
                CredentialVersion: row.CredentialVersion,
                DataSource: tenantSource) { TenantKind = row.TenantKind };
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

    private void VerifyConnection(NpgsqlConnection connection, RoutingRow row)
    {
        using var command = IdentityProbe(connection);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || !Matches(reader, row))
        {
            throw new TenantDestinationVerificationException(DestinationUnverifiedMessage, row.TenantId);
        }
    }

    private async Task VerifyConnectionAsync(NpgsqlConnection connection, RoutingRow row, CancellationToken ct)
    {
        await using var command = IdentityProbe(connection);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false) || !Matches(reader, row))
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

    private bool Matches(NpgsqlDataReader reader, RoutingRow row)
    {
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
}
