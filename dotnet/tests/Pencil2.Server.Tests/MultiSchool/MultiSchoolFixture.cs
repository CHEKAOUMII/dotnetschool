using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Provisions one isolated synthetic multi-school environment on a disposable
/// PostgreSQL 19 server: an EMPTY central registry database (schema migrated,
/// no tenants seeded), plus two independent school databases provisioned with the
/// real EF migrations, a single <c>school_identity.identity</c> row each, and a
/// limited runtime role per school. Usage:
/// <code>await using var db = await MultiSchoolFixture.CreateAsync();</code>
/// afterwards <see cref="SchoolA"/>/<see cref="SchoolB"/> hold the limited-role
/// connection strings, <see cref="AdminA"/>/<see cref="AdminB"/> the
/// administrator connection strings for the same databases,
/// <see cref="RegistryAdmin"/> the administrator connection string for the
/// registry database, <see cref="RegistryReader"/> the routing
/// (registry.routing SELECT only) connection string, and
/// <see cref="IdA"/>/<see cref="IdB"/> the tenant identities written into the
/// school databases. The host under test, synthetic school data inserts and
/// the operation inventory are intentionally NOT part of this fixture.
/// </summary>
/// <remarks>
/// Safety contract, mirroring the existing PostgreSQL test environments:
/// the configured server (PENCIL2_TEST_POSTGRES19_CS, falling back to
/// PENCIL2_TEST_POSTGRES_CS) must be PostgreSQL 19 on a loopback host;
/// every database and role created here carries a fresh GUID suffix and is
/// recorded at creation time; disposal drops ONLY those owned
/// resources and refuses any other name; no other database is touched and no
/// connection-string value is ever included in a message or log. When
/// PENCIL2_REQUIRE_POSTGRES_TESTS=1 (CI) a missing or unsuitable environment
/// fails explicitly instead of silently passing; otherwise the
/// <see cref="MultiSchoolPostgreSqlFactAttribute"/> tests skip.
/// </remarks>
public sealed class MultiSchoolFixture : IAsyncDisposable
{
    public const string Postgres19ConnectionStringVariable = "PENCIL2_TEST_POSTGRES19_CS";

    public const string PostgresConnectionStringVariable = "PENCIL2_TEST_POSTGRES_CS";

    public const string RequirePostgreSqlTestsVariable = "PENCIL2_REQUIRE_POSTGRES_TESTS";

    /// <summary>Cluster identifier to record for the synthetic tenants.</summary>
    public const string SyntheticClusterId = "pencil2-multischool-synthetic";

    public const int ExpectedPostgreSqlMajorVersion = 19;

    private const string RegistryDatabasePrefix = "pencil2_msreg_";
    private const string SchoolADatabasePrefix = "pencil2_msa_";
    private const string SchoolBDatabasePrefix = "pencil2_msb_";
    private const string RegistryRouterRolePrefix = "p2ms_regrouter_";
    private const string RegistryAppenderRolePrefix = "p2ms_regapp_";
    private const string RegistrySupportRolePrefix = "p2ms_regsup_";
    private const string SchoolARolePrefix = "p2ms_scha_";
    private const string SchoolBRolePrefix = "p2ms_schb_";

    private static readonly string[] DatabasePrefixes =
    [
        RegistryDatabasePrefix,
        SchoolADatabasePrefix,
        SchoolBDatabasePrefix,
    ];

    private static readonly string[] RolePrefixes =
    [
        RegistryRouterRolePrefix,
        RegistryAppenderRolePrefix,
        RegistrySupportRolePrefix,
        SchoolARolePrefix,
        SchoolBRolePrefix,
    ];

    private readonly string _maintenanceConnectionString;
    private readonly IReadOnlyList<string> _ownedDatabaseNames;
    private readonly IReadOnlyList<string> _ownedRoleNames;
    private readonly IReadOnlyList<string> _poolConnectionStrings;
    private int _disposed;

    private MultiSchoolFixture(
        string registryAdmin,
        string registryReader,
        string registryAppender,
        string registrySupport,
        string schoolA,
        string schoolB,
        string adminA,
        string adminB,
        Guid idA,
        Guid idB,
        string registryDatabaseName,
        string schoolADatabaseName,
        string schoolBDatabaseName,
        string maintenanceConnectionString,
        IReadOnlyList<string> ownedDatabaseNames,
        IReadOnlyList<string> ownedRoleNames,
        IReadOnlyList<string> poolConnectionStrings)
    {
        RegistryAdmin = registryAdmin;
        RegistryReader = registryReader;
        RegistryAppender = registryAppender;
        RegistrySupport = registrySupport;
        SchoolA = schoolA;
        SchoolB = schoolB;
        AdminA = adminA;
        AdminB = adminB;
        IdA = idA;
        IdB = idB;
        RegistryDatabaseName = registryDatabaseName;
        SchoolADatabaseName = schoolADatabaseName;
        SchoolBDatabaseName = schoolBDatabaseName;
        _maintenanceConnectionString = maintenanceConnectionString;
        _ownedDatabaseNames = ownedDatabaseNames;
        _ownedRoleNames = ownedRoleNames;
        _poolConnectionStrings = poolConnectionStrings;
    }

    /// <summary>Administrator connection string for the owned registry database.</summary>
    public string RegistryAdmin { get; }

    /// <summary>
    /// Router-role connection string for the registry database: may read
    /// <c>registry.routing</c> only (see <see cref="RegistrySchema.GrantAsync"/>).
    /// </summary>
    public string RegistryReader { get; }

    /// <summary>Limited-role connection string for school A (its own database only).</summary>
    public string SchoolA { get; }

    /// <summary>Limited-role connection string for school B (its own database only).</summary>
    public string SchoolB { get; }

    /// <summary>Administrator connection string for school A's database.</summary>
    public string AdminA { get; }

    /// <summary>Administrator connection string for school B's database.</summary>
    public string AdminB { get; }

    /// <summary>Tenant identity written into school A's <c>school_identity.identity</c>.</summary>
    public Guid IdA { get; }

    /// <summary>Tenant identity written into school B's <c>school_identity.identity</c>.</summary>
    public Guid IdB { get; }

    public string RegistryDatabaseName { get; }

    public string SchoolADatabaseName { get; }

    public string SchoolBDatabaseName { get; }

    /// <summary>Append-only audit role connection string (registry INSERT on audit_events only).</summary>
    internal string RegistryAppender { get; }

    /// <summary>Read-only support role connection string (registry routing + audit SELECT).</summary>
    internal string RegistrySupport { get; }

    public static bool IsRequiredMode =>
        IsRequiredFlag(Environment.GetEnvironmentVariable(RequirePostgreSqlTestsVariable));

    public static bool IsRequiredFlag(string? raw)
    {
        string? trimmed = raw?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Picks PENCIL2_TEST_POSTGRES19_CS first, then PENCIL2_TEST_POSTGRES_CS.
    /// Returns <c>null</c> when neither is set (optional mode), throws when
    /// required mode is on. The values themselves are never echoed.
    /// </summary>
    public static string? ResolveBaseConnectionString(string? postgres19Raw, string? postgresRaw, bool required)
    {
        string? selected = !string.IsNullOrWhiteSpace(postgres19Raw)
            ? postgres19Raw.Trim()
            : string.IsNullOrWhiteSpace(postgresRaw) ? null : postgresRaw.Trim();
        if (selected is null && required)
        {
            throw new InvalidOperationException(
                $"Multi-school PostgreSQL tests are required ({RequirePostgreSqlTestsVariable}=1), but neither "
                + $"{Postgres19ConnectionStringVariable} nor {PostgresConnectionStringVariable} is set. "
                + "Point one of them at a disposable synthetic PostgreSQL 19 server on a loopback host "
                + $"(for example the CI postgres:19.0-alpine container), or unset {RequirePostgreSqlTestsVariable} "
                + "to run without live PostgreSQL tests.");
        }

        return selected;
    }

    public static string? GetConfiguredBaseConnectionString() =>
        ResolveBaseConnectionString(
            Environment.GetEnvironmentVariable(Postgres19ConnectionStringVariable),
            Environment.GetEnvironmentVariable(PostgresConnectionStringVariable),
            required: false);

    /// <summary>True only when every host in the connection string is a loopback host.</summary>
    public static bool IsLoopbackConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            _ = new NpgsqlConnectionStringBuilder(connectionString.Trim());
        }
        catch (ArgumentException)
        {
            return false;
        }

        // Validate the raw Host/Server segments directly (fail-closed when
        // absent), so a multi-host string cannot hide a remote host behind a
        // loopback first entry regardless of builder host-joining behavior.
        var hostLists = new List<string>();

        foreach (string segment in connectionString.Trim().Split(';'))
        {
            int equalsIndex = segment.IndexOf('=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            string key = segment[..equalsIndex].Trim();
            if (string.Equals(key, "Host", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "Server", StringComparison.OrdinalIgnoreCase))
            {
                string value = segment[(equalsIndex + 1)..].Trim().Trim('"', '\'');
                if (value.Length > 0)
                {
                    hostLists.Add(value);
                }
            }
        }

        if (hostLists.Count == 0)
        {
            return false;
        }

        foreach (string hostList in hostLists)
        {
            foreach (string part in hostList.Split(','))
            {
                string candidate = part.Trim();
                if (candidate.StartsWith('[')
                    && candidate.EndsWith(']'))
                {
                    candidate = candidate[1..^1];
                }

                if (IPAddress.TryParse(candidate, out IPAddress? address))
                {
                    if (!IPAddress.IsLoopback(address))
                    {
                        return false;
                    }
                }
                else if (!string.Equals(candidate, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static void RequirePostgreSql19(int serverVersionNum)
    {
        int majorVersion = serverVersionNum / 10000;
        if (majorVersion != ExpectedPostgreSqlMajorVersion)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Multi-school tests require PostgreSQL {ExpectedPostgreSqlMajorVersion} (server_version_num 190000-199999), but the server reported server_version_num={serverVersionNum} (major {majorVersion}). Use a disposable loopback postgres:19 server for the test connection string."));
        }
    }

    public static bool IsOwnedDatabaseName(string? name) =>
        HasOwnedName(name, DatabasePrefixes);

    public static bool IsOwnedRoleName(string? name) =>
        HasOwnedName(name, RolePrefixes);

    /// <summary>
    /// Creates the registry and both school databases with their roles and
    /// grants described on the class. On any provisioning failure, every
    /// resource created so far by this call is cleaned up before rethrowing.
    /// </summary>
    public static async Task<MultiSchoolFixture> CreateAsync(bool upgradeSecondSchool = false, CancellationToken ct = default)
    {
        bool required = IsRequiredMode;
        string? baseConnectionString = ResolveBaseConnectionString(
            Environment.GetEnvironmentVariable(Postgres19ConnectionStringVariable),
            Environment.GetEnvironmentVariable(PostgresConnectionStringVariable),
            required);
        if (baseConnectionString is null)
        {
            throw new InvalidOperationException(
                $"Multi-school PostgreSQL tests are not configured: set {Postgres19ConnectionStringVariable} "
                + $"to a disposable synthetic PostgreSQL 19 server on a loopback host, or set "
                + $"{RequirePostgreSqlTestsVariable}=1 in CI so a missing environment fails explicitly.");
        }

        if (!IsLoopbackConnectionString(baseConnectionString))
        {
            throw new InvalidOperationException(
                "Multi-school tests refuse non-loopback PostgreSQL hosts: point the test connection "
                + "string at a disposable synthetic PostgreSQL 19 server reachable only via a loopback host.");
        }

        var baseBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        if (string.IsNullOrWhiteSpace(baseBuilder.Username))
        {
            throw new InvalidOperationException(
                "The multi-school test connection string must name an administrator user for the disposable cluster.");
        }

        string maintenanceDatabase = string.IsNullOrWhiteSpace(baseBuilder.Database)
            ? "postgres"
            : baseBuilder.Database;
        if (IsOwnedDatabaseName(maintenanceDatabase))
        {
            throw new InvalidOperationException(
                "Refusing to use an owned multi-school database as the maintenance database.");
        }

        string maintenanceConnectionString = BuildConnectionString(
            baseConnectionString, maintenanceDatabase, username: null, password: null);

        string suffix = Guid.NewGuid().ToString("N");
        string registryDatabaseName = RegistryDatabasePrefix + suffix;
        string schoolADatabaseName = SchoolADatabasePrefix + suffix;
        string schoolBDatabaseName = SchoolBDatabasePrefix + suffix;
        string routerRole = RegistryRouterRolePrefix + suffix;
        string appenderRole = RegistryAppenderRolePrefix + suffix;
        string supportRole = RegistrySupportRolePrefix + suffix;
        string schoolARole = SchoolARolePrefix + suffix;
        string schoolBRole = SchoolBRolePrefix + suffix;
        Guid idA = Guid.NewGuid();
        Guid idB = Guid.NewGuid();

        (string Name, string Password)[] roleSpecs =
        [
            (routerRole, NewSyntheticPassword()),
            (appenderRole, NewSyntheticPassword()),
            (supportRole, NewSyntheticPassword()),
            (schoolARole, NewSyntheticPassword()),
            (schoolBRole, NewSyntheticPassword()),
        ];
        string[] allRoles = [routerRole, appenderRole, supportRole, schoolARole, schoolBRole];

        string registryAdmin = BuildConnectionString(baseConnectionString, registryDatabaseName, null, null);
        string adminA = BuildConnectionString(baseConnectionString, schoolADatabaseName, null, null);
        string adminB = BuildConnectionString(baseConnectionString, schoolBDatabaseName, null, null);
        string registryReader = BuildConnectionString(baseConnectionString, registryDatabaseName, routerRole, roleSpecs[0].Password);
        string registryAppender = BuildConnectionString(baseConnectionString, registryDatabaseName, appenderRole, roleSpecs[1].Password);
        string registrySupport = BuildConnectionString(baseConnectionString, registryDatabaseName, supportRole, roleSpecs[2].Password);
        string schoolA = BuildConnectionString(baseConnectionString, schoolADatabaseName, schoolARole, roleSpecs[3].Password);
        string schoolB = BuildConnectionString(baseConnectionString, schoolBDatabaseName, schoolBRole, roleSpecs[4].Password);

        string[] poolConnectionStrings =
        [
            registryAdmin, registryReader, registryAppender, registrySupport, schoolA, schoolB, adminA, adminB,
        ];
        var createdDatabases = new List<string>();
        var createdRoles = new List<string>();

        try
        {
            await RequirePostgreSql19ServerAsync(maintenanceConnectionString, ct).ConfigureAwait(false);

            foreach ((string name, string password) in roleSpecs)
            {
                await CreateRoleAsync(maintenanceConnectionString, name, password, ct).ConfigureAwait(false);
                createdRoles.Add(name);
            }

            foreach (string databaseName in new[] { registryDatabaseName, schoolADatabaseName, schoolBDatabaseName })
            {
                await CreateDatabaseAsync(maintenanceConnectionString, databaseName, ct).ConfigureAwait(false);
                createdDatabases.Add(databaseName);
            }

            await GrantDatabaseConnectAsync(
                maintenanceConnectionString, registryDatabaseName,
                [routerRole, appenderRole, supportRole], allRoles, ct).ConfigureAwait(false);
            await GrantDatabaseConnectAsync(
                maintenanceConnectionString, schoolADatabaseName, [schoolARole], allRoles, ct).ConfigureAwait(false);
            await GrantDatabaseConnectAsync(
                maintenanceConnectionString, schoolBDatabaseName, [schoolBRole], allRoles, ct).ConfigureAwait(false);

            // Registry: migrate then grant on one open administrator connection.
            // The registry is deliberately left EMPTY (no tenant rows): the host
            // under test registers its own synthetic tenants against it.
            await using (var registryConnection = new NpgsqlConnection(registryAdmin))
            {
                await registryConnection.OpenAsync(ct).ConfigureAwait(false);
                await RegistrySchema.MigrateAsync(registryConnection, ct).ConfigureAwait(false);
                await RegistrySchema.GrantAsync(
                    registryConnection, routerRole, appenderRole, supportRole, subscriptions: null, ct: ct).ConfigureAwait(false);
            }

            await ProvisionSchoolAsync(adminA, schoolARole, idA, false, ct).ConfigureAwait(false);
            await ProvisionSchoolAsync(adminB, schoolBRole, idB, upgradeSecondSchool, ct).ConfigureAwait(false);

            await RequireDeterministicCollationAsync(registryAdmin, ct).ConfigureAwait(false);
            await RequireDeterministicCollationAsync(adminA, ct).ConfigureAwait(false);
            await RequireDeterministicCollationAsync(adminB, ct).ConfigureAwait(false);

            return new MultiSchoolFixture(
                registryAdmin,
                registryReader,
                registryAppender,
                registrySupport,
                schoolA,
                schoolB,
                adminA,
                adminB,
                idA,
                idB,
                registryDatabaseName,
                schoolADatabaseName,
                schoolBDatabaseName,
                maintenanceConnectionString,
                createdDatabases,
                createdRoles,
                poolConnectionStrings);
        }
        catch
        {
            try
            {
                await CleanupAsync(
                    maintenanceConnectionString, createdDatabases, createdRoles, poolConnectionStrings, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original provisioning failure; cleanup is best-effort here.
            }

            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await CleanupAsync(
            _maintenanceConnectionString,
            _ownedDatabaseNames,
            _ownedRoleNames,
            _poolConnectionStrings,
            CancellationToken.None).ConfigureAwait(false);
    }

    private static bool HasOwnedName(string? name, string[] prefixes)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (string prefix in prefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _);
            }
        }

        return false;
    }

    private static string NewSyntheticPassword() =>
        "Synthetic-" + Guid.NewGuid().ToString("N") + "!9a";

    private static string BuildConnectionString(
        string baseConnectionString, string database, string? username, string? password)
    {
        var builder = new NpgsqlConnectionStringBuilder(baseConnectionString)
        {
            Database = database,
            Pooling = false,
            CommandTimeout = username is null ? 120 : 30,
        };
        if (username is not null)
        {
            builder.Username = username;
        }

        if (password is not null)
        {
            builder.Password = password;
        }

        return builder.ConnectionString;
    }

    private static async Task ProvisionSchoolAsync(
        string adminConnectionString, string limitedRole, Guid tenantId, bool upgrade, CancellationToken ct)
    {
        // Real school EF migrations (including 0008 school_identity) as administrator.
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(adminConnectionString);
        await using (Pencil2DbContext context = factory.CreateDbContext())
        {
            if (upgrade)
            {
                await context.Database.MigrateAsync("20261214120000_0008_SchoolIdentity", ct);
                await context.Database.ExecuteSqlRawAsync("""
                    INSERT INTO server_sessions(token_hash, user_id, user_name, role, allowed_cycles_json,
                        login_generation, created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc)
                    VALUES ('legacy-probe', 1, 'synthetic', 'directeur', '[]', 1, '0', '0', '0')
                    """, ct);
            }
            await context.Database.MigrateAsync(ct).ConfigureAwait(false);
        }

        await using var connection = new NpgsqlConnection(adminConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id)";
            insert.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await GrantSchoolPrivilegesAsync(connection, limitedRole, ct).ConfigureAwait(false);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Role is a fixture-generated identifier validated by QuoteIdentifier; no external input reaches the SQL.")]
    private static async Task GrantSchoolPrivilegesAsync(
        NpgsqlConnection connection, string limitedRole, CancellationToken ct)
    {
        string role = QuoteIdentifier(limitedRole);
        string sql = $"""
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
            REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;

            GRANT USAGE ON SCHEMA public TO {role};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {role};
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {role};
            REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory" FROM {role};
            GRANT SELECT ON public."__EFMigrationsHistory" TO {role};

            REVOKE ALL ON SCHEMA school_identity FROM PUBLIC;
            GRANT USAGE ON SCHEMA school_identity TO {role};
            REVOKE ALL ON school_identity.identity FROM PUBLIC;
            GRANT SELECT ON school_identity.identity TO {role};
            """;

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database and role names are fixture-generated identifiers validated by QuoteIdentifier and the owned-name checks.")]
    private static async Task CreateRoleAsync(
        string maintenanceConnectionString, string roleName, string password, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(maintenanceConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"CREATE ROLE {QuoteIdentifier(roleName)} LOGIN PASSWORD {QuoteLiteral(password)}";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is a fixture-generated identifier validated by QuoteIdentifier and the owned-name check.")]
    private static async Task CreateDatabaseAsync(
        string maintenanceConnectionString, string databaseName, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(maintenanceConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"CREATE DATABASE {QuoteIdentifier(databaseName)} WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database and role names are fixture-generated identifiers validated by QuoteIdentifier.")]
    private static async Task GrantDatabaseConnectAsync(
        string maintenanceConnectionString,
        string databaseName,
        IReadOnlyList<string> grantedRoles,
        IReadOnlyList<string> allRoles,
        CancellationToken ct)
    {
        var sql = new StringBuilder();
        string database = QuoteIdentifier(databaseName);
        sql.Append(CultureInfo.InvariantCulture, $"REVOKE ALL ON DATABASE {database} FROM PUBLIC");
        foreach (string role in allRoles)
        {
            if (!grantedRoles.Contains(role, StringComparer.Ordinal))
            {
                sql.Append(CultureInfo.InvariantCulture, $", {QuoteIdentifier(role)}");
            }
        }

        sql.Append(';');
        sql.Append(CultureInfo.InvariantCulture, $" GRANT CONNECT ON DATABASE {database} TO ");
        sql.Append(string.Join(", ", grantedRoles.Select(QuoteIdentifier)));
        sql.Append(';');

        await using var connection = new NpgsqlConnection(maintenanceConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql.ToString();
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task RequirePostgreSql19ServerAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_setting('server_version_num')::integer";
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        int serverVersionNum = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        RequirePostgreSql19(serverVersionNum);
    }

    private static async Task RequireDeterministicCollationAsync(string connectionString, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT datcollate || '/' || datctype FROM pg_database WHERE datname = current_database()";
        object? collation = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (!string.Equals(collation as string, "C/C", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"The disposable database requires LC_COLLATE/LC_CTYPE C/C. Got '{collation}'."));
        }
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Only names already recorded as created by this fixture run, each re-validated by IsOwnedDatabaseName/IsOwnedRoleName, are interpolated as quoted identifiers.")]
    private static async Task CleanupAsync(
        string maintenanceConnectionString,
        IReadOnlyList<string> databaseNames,
        IReadOnlyList<string> roleNames,
        IReadOnlyList<string> poolConnectionStrings,
        CancellationToken ct)
    {
        var errors = new List<Exception>();

        foreach (string connectionString in poolConnectionStrings)
        {
            try
            {
                using var pooled = new NpgsqlConnection(connectionString);
                NpgsqlConnection.ClearPool(pooled);
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        }

        try
        {
            await using var connection = new NpgsqlConnection(maintenanceConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            for (int i = databaseNames.Count - 1; i >= 0; i--)
            {
                string databaseName = databaseNames[i];
                if (!IsOwnedDatabaseName(databaseName))
                {
                    errors.Add(new InvalidOperationException(
                        $"Refusing to drop database '{databaseName}': it is not an owned multi-school fixture database."));
                    continue;
                }

                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"DROP DATABASE IF EXISTS {QuoteIdentifier(databaseName)} WITH (FORCE)";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }

            for (int i = roleNames.Count - 1; i >= 0; i--)
            {
                string roleName = roleNames[i];
                if (!IsOwnedRoleName(roleName))
                {
                    errors.Add(new InvalidOperationException(
                        $"Refusing to drop role '{roleName}': it is not an owned multi-school fixture role."));
                    continue;
                }

                try
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"DROP ROLE IF EXISTS {QuoteIdentifier(roleName)}";
                    await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex);
        }

        if (errors.Count > 0)
        {
            throw new AggregateException(
                "MultiSchoolFixture cleanup failed for one or more owned resources.", errors);
        }
    }

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string QuoteLiteral(string literal) =>
        "'" + literal.Replace("'", "''", StringComparison.Ordinal) + "'";
}

/// <summary>
/// <see cref="FactAttribute"/> for live multi-school PostgreSQL tests: skipped
/// only when no loopback synthetic environment is configured and required mode
/// is off; in required mode (CI) the fixture fails explicitly instead.
/// </summary>
public sealed class MultiSchoolPostgreSqlFactAttribute : FactAttribute
{
    public MultiSchoolPostgreSqlFactAttribute()
    {
        if (!MultiSchoolFixture.IsRequiredMode
            && !MultiSchoolFixture.IsLoopbackConnectionString(
                MultiSchoolFixture.GetConfiguredBaseConnectionString()))
        {
            Skip = "Set PENCIL2_TEST_POSTGRES19_CS to a disposable loopback PostgreSQL 19 server (synthetic data only).";
        }
    }
}

public sealed class DisposableCluster : IAsyncLifetime
{
    private readonly Lazy<Task<MultiSchoolFixture>> _fixture = new(() => MultiSchoolFixture.CreateAsync());
    internal Task<MultiSchoolFixture> GetAsync() => _fixture.Value;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_fixture.IsValueCreated && _fixture.Value.IsCompletedSuccessfully)
        {
            await (await _fixture.Value).DisposeAsync();
        }
    }
}
