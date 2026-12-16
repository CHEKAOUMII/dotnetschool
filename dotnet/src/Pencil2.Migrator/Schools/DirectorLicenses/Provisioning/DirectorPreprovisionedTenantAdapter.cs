using System.Globalization;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;

/// <summary>
/// Real stage-07 trusted tenant adapter for <see cref="DirectorSchoolProvisioner"/>.
/// It never creates a database, never guesses credentials, never runs DDL and
/// never activates the school. The tenant database is approved and
/// pre-provisioned outside this adapter (for example by the production
/// new-school flow built on <c>SchoolDatabaseProvisioner</c> plus schema,
/// identity stamp and reference seeding, leaving the registry tenant in
/// <c>Provisioning</c> or <c>AwaitingActivation</c>); this adapter only proves
/// it, twice (ensure, then verify) so the workflow issues an invitation only
/// after an independent identity re-check:
/// <list type="bullet">
/// <item>the live <c>registry.routing</c> row for the tenant must carry exactly
/// the context cluster, database name and credential reference, the expected
/// credential version when the operator pins one, a non-null matching official
/// school code for production tenants, and a pre-activation status;</item>
/// <item>the operator-named tenant connection material must target exactly that
/// database on a single host with username and password, with no fallback;</item>
/// <item><see cref="DirectorTenantIdentityVerifier"/> must prove on the opened
/// tenant connection that <c>current_database()</c> and the stamped
/// <c>school_identity.identity</c> tenant (and school code, when stamped) are
/// the context tenant.</item>
/// </list>
/// Every mismatch fails closed: <see cref="EnsureTenantDatabaseAsync"/> throws a
/// secret-free <see cref="DirectorProvisioningException"/> and
/// <see cref="VerifyTenantDatabaseIdentityAsync"/> returns <see langword="false"/>;
/// infrastructure errors while opening the tenant connection propagate so the
/// workflow records a failed, resumable step. Connection strings are never
/// logged, returned or embedded in exception messages.
/// </summary>
public sealed class DirectorPreprovisionedTenantAdapter : IDirectorTenantDatabaseProvisioner
{
    /// <summary>No live <c>registry.routing</c> row exists for the tenant.</summary>
    public const string RegistryRouteMissingCode = "provisioning-registry-route-missing";

    /// <summary>The registry route disagrees with the trusted context (the disagreement field is named, never valued).</summary>
    public const string RegistryRouteMismatchCode = "provisioning-registry-route-mismatch";

    /// <summary>The resolved tenant connection material does not prove the routed destination.</summary>
    public const string TenantConnectionMismatchCode = "provisioning-tenant-connection-mismatch";

    private static readonly HashSet<string> PreActivationStatuses = new(StringComparer.Ordinal)
    {
        "Provisioning",
        "AwaitingActivation",
    };

    private static readonly HashSet<string> ReservedDatabaseNames = new(StringComparer.Ordinal)
    {
        "postgres",
        "template0",
        "template1",
        "public",
    };

    private readonly NpgsqlDataSource _registry;
    private readonly Func<DirectorTenantProvisioningContext, string?> _tenantConnectionResolver;
    private readonly long? _expectedCredentialVersion;

    /// <param name="registry">
    /// Central registry data source (the same trusted provisioner identity the
    /// workflow uses for <c>director.*</c>); read-only use of
    /// <c>registry.routing</c> only.
    /// </param>
    /// <param name="tenantConnectionResolver">
    /// Resolves the pre-provisioned tenant connection string for one context
    /// from the operator's secret store (for example the environment variable
    /// named by <c>--tenant-postgres-env</c>). Returning null or blank is a
    /// fail-closed credential-missing refusal, never a guess or fallback.
    /// </param>
    /// <param name="expectedCredentialVersion">
    /// Optional operator-pinned credential version; when supplied it must equal
    /// the version on the live registry route.
    /// </param>
    public DirectorPreprovisionedTenantAdapter(
        NpgsqlDataSource registry,
        Func<DirectorTenantProvisioningContext, string?> tenantConnectionResolver,
        long? expectedCredentialVersion = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(tenantConnectionResolver);
        if (expectedCredentialVersion is long pinned && pinned < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedCredentialVersion),
                "The expected credential version must be positive when supplied.");
        }

        _registry = registry;
        _tenantConnectionResolver = tenantConnectionResolver;
        _expectedCredentialVersion = expectedCredentialVersion;
    }

    /// <inheritdoc/>
    public async Task EnsureTenantDatabaseAsync(DirectorTenantProvisioningContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ValidateContext(context);

        await RequireRouteAsync(context, ct).ConfigureAwait(false);
        string tenantConnectionString = ResolveTenantConnectionString(context);

        bool verified;
        await using (NpgsqlConnection tenantConnection = SchoolConnections.Create(tenantConnectionString))
        {
            await tenantConnection.OpenAsync(ct).ConfigureAwait(false);
            verified = await DirectorTenantIdentityVerifier.VerifyAsync(
                tenantConnection, context.TenantId, context.DatabaseName, context.SchoolCode, ct)
                .ConfigureAwait(false);
        }

        if (!verified)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.TenantIdentityMismatch,
                "The pre-provisioned tenant database identity does not match this tenant, database and school code; " +
                "no invitation is issued. Resume after correcting the destination.");
        }
    }

    /// <inheritdoc/>
    public async Task<bool> VerifyTenantDatabaseIdentityAsync(
        DirectorTenantProvisioningContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            ValidateContext(context);
        }
        catch (DirectorProvisioningException)
        {
            return false;
        }

        RegistryRoute? route = await LoadRouteAsync(context.TenantId, ct).ConfigureAwait(false);
        if (route is null || RouteMismatchField(route, context) is not null)
        {
            return false;
        }

        string? tenantConnectionString = TryResolveTenantConnectionString(context);
        if (tenantConnectionString is null)
        {
            return false;
        }

        await using NpgsqlConnection tenantConnection = SchoolConnections.Create(tenantConnectionString);
        await tenantConnection.OpenAsync(ct).ConfigureAwait(false);
        return await DirectorTenantIdentityVerifier.VerifyAsync(
            tenantConnection, context.TenantId, context.DatabaseName, context.SchoolCode, ct)
            .ConfigureAwait(false);
    }

    private sealed record RegistryRoute(
        string Status,
        string ClusterId,
        string DatabaseName,
        string CredentialRef,
        long CredentialVersion,
        string TenantKind,
        string? SchoolCodeNormalized);

    private async Task<RegistryRoute> RequireRouteAsync(DirectorTenantProvisioningContext context, CancellationToken ct)
    {
        RegistryRoute? route = await LoadRouteAsync(context.TenantId, ct).ConfigureAwait(false);
        if (route is null)
        {
            throw new DirectorProvisioningException(
                RegistryRouteMissingCode,
                "No registry tenant route exists for this tenant; the approved pre-provisioned destination is missing " +
                "and no database is created or guessed here.");
        }

        string? mismatchField = RouteMismatchField(route, context);
        if (mismatchField is not null)
        {
            throw new DirectorProvisioningException(
                RegistryRouteMismatchCode,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The registry tenant route does not match the trusted provisioning destination ({mismatchField}); no invitation is issued. Resume after correcting the route or the destination."));
        }

        return route;
    }

    private string? RouteMismatchField(RegistryRoute route, DirectorTenantProvisioningContext context)
    {
        if (!string.Equals(route.ClusterId, context.ClusterId, StringComparison.Ordinal))
        {
            return "cluster_id";
        }

        if (!string.Equals(route.DatabaseName, context.DatabaseName, StringComparison.Ordinal))
        {
            return "database_name";
        }

        if (!string.Equals(route.CredentialRef, context.CredentialRef, StringComparison.Ordinal))
        {
            return "credential_ref";
        }

        if (route.CredentialVersion < 1
            || (_expectedCredentialVersion is long expected && route.CredentialVersion != expected))
        {
            return "credential_version";
        }

        if (!PreActivationStatuses.Contains(route.Status))
        {
            return "status";
        }

        if (route.SchoolCodeNormalized is not null
            && !string.Equals(route.SchoolCodeNormalized.Trim(), context.SchoolCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return "school_code";
        }

        if (string.Equals(route.TenantKind, "Production", StringComparison.Ordinal)
            && string.IsNullOrWhiteSpace(route.SchoolCodeNormalized))
        {
            return "school_code";
        }

        return null;
    }

    private async Task<RegistryRoute?> LoadRouteAsync(Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("""
            SELECT status, cluster_id, database_name, credential_ref,
                   credential_version, tenant_kind, school_code_normalized
            FROM registry.routing
            WHERE tenant_id = @tenant_id
            """, connection);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });

        RegistryRoute? route = null;
        try
        {
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (route is not null)
                {
                    throw new DirectorProvisioningException(
                        RegistryRouteMismatchCode,
                        "More than one registry tenant route exists for this tenant; refusing to choose between them.");
                }

                route = new RegistryRoute(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetFieldValue<long>(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6));
            }
        }
        catch (PostgresException ex) when (string.Equals(ex.SqlState, "42P01", StringComparison.Ordinal))
        {
            // The routing view is absent: the destination is unready, which is
            // a fail-closed refusal, not an occasion to guess a route.
            return null;
        }

        return route;
    }

    private string ResolveTenantConnectionString(DirectorTenantProvisioningContext context)
    {
        string? resolved = TryResolveTenantConnectionString(context, out string? errorCode);
        if (resolved is not null)
        {
            return resolved;
        }

        throw new DirectorProvisioningException(
            errorCode ?? DirectorProvisioningErrorCodes.CredentialMissing,
            "The tenant credential reference does not resolve to connection material for the routed database; " +
            "no credential is guessed and no fallback database is used.");
    }

    private string? TryResolveTenantConnectionString(DirectorTenantProvisioningContext context) =>
        TryResolveTenantConnectionString(context, out _);

    private string? TryResolveTenantConnectionString(DirectorTenantProvisioningContext context, out string? errorCode)
    {
        errorCode = null;
        string? raw = _tenantConnectionResolver(context);
        if (string.IsNullOrWhiteSpace(raw))
        {
            errorCode = DirectorProvisioningErrorCodes.CredentialMissing;
            return null;
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(raw.Trim());
        }
        catch (ArgumentException)
        {
            // Parser messages may echo the supplied material; never chain them.
            errorCode = TenantConnectionMismatchCode;
            return null;
        }

        if (string.IsNullOrWhiteSpace(builder.Host)
            || builder.Host.Contains(',', StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(builder.Database)
            || !string.Equals(builder.Database, context.DatabaseName, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(builder.Username)
            || string.IsNullOrWhiteSpace(builder.Password))
        {
            errorCode = TenantConnectionMismatchCode;
            return null;
        }

        builder.PersistSecurityInfo = false;
        builder.IncludeErrorDetail = false;
        return builder.ConnectionString;
    }

    private static void ValidateContext(DirectorTenantProvisioningContext context)
    {
        if (context.TenantId == Guid.Empty
            || string.IsNullOrWhiteSpace(context.ClusterId)
            || string.IsNullOrWhiteSpace(context.SchoolCode)
            || string.IsNullOrWhiteSpace(context.CredentialRef)
            || !IsSafeDatabaseName(context.DatabaseName))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.InvalidRequest,
                "A tenant, cluster, safe database name, school code and credential reference are required " +
                "before the tenant destination can be verified.");
        }
    }

    private static bool IsSafeDatabaseName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 63 || ReservedDatabaseNames.Contains(value))
        {
            return false;
        }

        char first = value[0];
        if (first is not (>= 'a' and <= 'z' or '_'))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
            {
                return false;
            }
        }

        return true;
    }
}
