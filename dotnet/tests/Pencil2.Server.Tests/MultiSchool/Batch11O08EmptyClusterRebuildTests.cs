using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 11 / O08 (spec 3.1, 3.5): an empty cluster is rebuilt with separated
/// roles and grants, every database starts closed, routing stays shut until
/// inspection completes, and grant parity is verified in the catalogs.
/// Runs against the live synthetic PostgreSQL 19 fixture
/// (<see cref="MultiSchoolFixture"/>): each limited role connects only to its
/// own database and is refused with 42501 in the others (both directions),
/// PUBLIC holds no CONNECT or table privileges, the registry audit log is
/// append-only for every separated role, the school identity matches the
/// registry (and a mismatch is detectable), and <see cref="TenantRouter"/>
/// refuses a Provisioning/Maintenance tenant before any credential is
/// resolved or any school database is opened.
/// </summary>
public sealed class Batch11O08EmptyClusterRebuildTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string InsufficientPrivilegeSqlState = "42501";

    [MultiSchoolPostgreSqlFact]
    public async Task EveryLimitedRoleConnectsToItsOwnDatabaseAndIsDenied42501InEveryOther()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        (string ConnectionString, string DatabaseName)[] limitedRoles =
        [
            (db.SchoolA, db.SchoolADatabaseName),
            (db.SchoolB, db.SchoolBDatabaseName),
            (db.RegistryReader, db.RegistryDatabaseName),
            (db.RegistryAppender, db.RegistryDatabaseName),
            (db.RegistrySupport, db.RegistryDatabaseName),
        ];
        string[] allDatabases =
        [
            db.RegistryDatabaseName,
            db.SchoolADatabaseName,
            db.SchoolBDatabaseName,
        ];

        foreach ((string connectionString, string ownDatabase) in limitedRoles)
        {
            Assert.Equal(ownDatabase, await ScalarStringAsync(connectionString, "SELECT current_database()"));

            foreach (string otherDatabase in allDatabases)
            {
                if (!string.Equals(otherDatabase, ownDatabase, StringComparison.Ordinal))
                {
                    await AssertConnectDeniedAsync(WithDatabase(connectionString, otherDatabase));
                }
            }
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task PublicHasNoConnectOrTablePrivilegesOnRegistryOrSchoolDatabases()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        const string publicDatabaseAclSql = """
            SELECT count(*) FROM pg_database d, aclexplode(d.datacl) a
            WHERE d.datname = current_database() AND a.grantee = 0
            """;
        Assert.Equal(0, await ScalarLongAsync(db.RegistryAdmin, publicDatabaseAclSql));
        Assert.Equal(0, await ScalarLongAsync(db.AdminA, publicDatabaseAclSql));
        Assert.Equal(0, await ScalarLongAsync(db.AdminB, publicDatabaseAclSql));

        Assert.False(await ScalarBoolAsync(
            db.AdminA, "SELECT has_database_privilege('public', current_database(), 'CONNECT')"));

        Assert.Equal(0, await ScalarLongAsync(db.RegistryAdmin, PublicTableAclSql("registry.tenants")));
        Assert.Equal(0, await ScalarLongAsync(db.RegistryAdmin, PublicTableAclSql("registry.audit_events")));
        Assert.Equal(0, await ScalarLongAsync(db.AdminA, PublicTableAclSql("school_identity.identity")));
        Assert.Equal(0, await ScalarLongAsync(db.AdminA, PublicTableAclSql("public.audit_log")));
        Assert.Equal(0, await ScalarLongAsync(db.AdminB, PublicTableAclSql("school_identity.identity")));
        Assert.Equal(0, await ScalarLongAsync(db.AdminB, PublicTableAclSql("public.audit_log")));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolRuntimeHasSelectOnlyOnTenantIdentityAndMigrationHistory()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        // Catalog parity, read as the runtime role itself.
        Assert.True(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'school_identity.identity', 'SELECT')"));
        Assert.False(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'school_identity.identity', 'INSERT')"));
        Assert.False(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'school_identity.identity', 'UPDATE')"));
        Assert.False(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'school_identity.identity', 'DELETE')"));
        Assert.True(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'public.\"__EFMigrationsHistory\"', 'SELECT')"));
        Assert.False(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'public.\"__EFMigrationsHistory\"', 'UPDATE')"));
        Assert.False(await ScalarBoolAsync(db.SchoolA,
            "SELECT has_table_privilege(current_user::text, 'public.\"__EFMigrationsHistory\"', 'DELETE')"));

        await AssertDeniedAsync(() => ExecuteAsync(db.SchoolA,
            "UPDATE school_identity.identity SET tenant_id = $1 WHERE tenant_id = $2",
            UuidParameter("new_tenant_id", Guid.NewGuid()),
            UuidParameter("tenant_id", db.IdA)));
        await AssertDeniedAsync(() => ExecuteAsync(db.SchoolA,
            "DELETE FROM school_identity.identity WHERE tenant_id = $1",
            UuidParameter("tenant_id", db.IdA)));
        await AssertDeniedAsync(() => ExecuteAsync(db.SchoolA,
            "UPDATE public.\"__EFMigrationsHistory\" SET \"ProductVersion\" = '0.0.0' WHERE false"));
        await AssertDeniedAsync(() => ExecuteAsync(db.SchoolA,
            "DELETE FROM public.\"__EFMigrationsHistory\" WHERE false"));

        Assert.Equal(db.IdA, await ScalarGuidAsync(db.SchoolA, "SELECT tenant_id FROM school_identity.identity"));

        // Positive control: ordinary public-table DML in its own database works.
        string code = "O08" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(
            db.SchoolA,
            """
            INSERT INTO public.cycles (code, label_ar, label_fr, sort_order, is_active, source, seed_version, created_at, updated_at, deleted_at)
            VALUES ($1, $2, NULL, $3, $4, NULL, NULL, $5, $5, NULL)
            """,
            TextParameter("code", code),
            TextParameter("label_ar", "منشأة اختبار إعادة البناء"),
            new NpgsqlParameter("sort_order", NpgsqlDbType.Integer) { Value = 986 },
            new NpgsqlParameter("is_active", NpgsqlDbType.Boolean) { Value = true },
            TextParameter("stamp", "2026-01-01T00:00:00.000Z"));
        await ExecuteAsync(db.SchoolA, "DELETE FROM public.cycles WHERE code = $1", TextParameter("code", code));
        Assert.Equal(0, await ScalarLongAsync(
            db.SchoolA, "SELECT count(*) FROM public.cycles WHERE code = $1", TextParameter("code", code)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolAuditLogLosesUpdateAndDeleteWhenTheO08CarveOutIsApplied()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        // The fixture's legacy broad public grant still hands the runtime role
        // UPDATE/DELETE on public.audit_log. The O08 rebuild (harden script,
        // initdb, rebuild-empty-cluster.ps1) revokes exactly those two
        // privileges; apply the same revocation here, verify, then restore.
        string runtimeRole = await ScalarStringAsync(db.SchoolA, "SELECT current_user::text");
        Assert.Matches("^[a-z][a-z0-9_]*$", runtimeRole);
        string quotedRole = QuoteIdentifier(runtimeRole);

        await ExecuteAsync(db.AdminA, $"REVOKE UPDATE, DELETE ON public.audit_log FROM {quotedRole}");
        try
        {
            Assert.False(await ScalarBoolAsync(db.SchoolA,
                "SELECT has_table_privilege(current_user::text, 'public.audit_log', 'UPDATE')"));
            Assert.False(await ScalarBoolAsync(db.SchoolA,
                "SELECT has_table_privilege(current_user::text, 'public.audit_log', 'DELETE')"));
            Assert.True(await ScalarBoolAsync(db.SchoolA,
                "SELECT has_table_privilege(current_user::text, 'public.audit_log', 'INSERT')"));
            Assert.True(await ScalarBoolAsync(db.SchoolA,
                "SELECT has_table_privilege(current_user::text, 'public.audit_log', 'SELECT')"));

            await AssertDeniedAsync(() => ExecuteAsync(db.SchoolA,
                "UPDATE public.audit_log SET action = 'tampered' WHERE false"));
            await AssertDeniedAsync(() => ExecuteAsync(db.SchoolA,
                "DELETE FROM public.audit_log WHERE false"));
        }
        finally
        {
            await ExecuteAsync(db.AdminA, $"GRANT UPDATE, DELETE ON public.audit_log TO {quotedRole}");
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RegistryAuditLogIsAppendOnlyForAppenderSupportRouterAndAdministrator()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid operationId = Guid.NewGuid();
        await InsertAuditEventAsync(db.RegistryAppender, operationId, db.IdA);

        // Appender: INSERT only, no read, no modify.
        await AssertDeniedAsync(() => ScalarLongAsync(
            db.RegistryAppender, "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAppender,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAppender,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));

        // Support: read-only diagnosis, separated from append and administration.
        Assert.Equal("o08-probe-outcome", await ScalarStringAsync(
            db.RegistrySupport,
            "SELECT outcome FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport,
            "TRUNCATE registry.audit_events"));

        // Router: routing view only, never the audit channel.
        await AssertDeniedAsync(() => ScalarLongAsync(
            db.RegistryReader, "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryReader,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryReader,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));

        // Even the administrator cannot rewrite history: the append-only
        // trigger raises 42501 regardless of privilege.
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAdmin,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistryAdmin,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));

        Assert.Equal(1, await ScalarLongAsync(
            db.RegistrySupport,
            "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1 AND outcome = 'o08-probe-outcome'",
            UuidParameter("operation_id", operationId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolIdentityMatchesRegistryRowAndAMismatchedDestinationIsDetected()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid mismatchTenantId = Guid.NewGuid();
        try
        {
            await InsertTenantAsync(
                db.RegistryAdmin, db.IdA, "O08-MATCH-A",
                MultiSchoolFixture.SyntheticClusterId, db.SchoolADatabaseName, "o08-cred-a");

            Guid registryTenantId = await ScalarGuidAsync(
                db.RegistryReader,
                "SELECT tenant_id FROM registry.routing WHERE login_code_normalized = 'O08-MATCH-A'");
            Assert.Equal(db.SchoolADatabaseName, await ScalarStringAsync(
                db.RegistryReader,
                "SELECT database_name FROM registry.routing WHERE login_code_normalized = 'O08-MATCH-A'"));

            Guid schoolIdentity = await ScalarGuidAsync(
                db.SchoolA, "SELECT tenant_id FROM school_identity.identity");
            Assert.Equal(db.IdA, schoolIdentity);
            Assert.Equal(registryTenantId, schoolIdentity);

            // A registry row pointing at school A's database under a foreign
            // identity must not compare equal: the mismatch is detectable
            // before any routing decision is taken from it.
            await InsertTenantAsync(
                db.RegistryAdmin, mismatchTenantId, "O08-MISMATCH",
                "pencil2-o08-mismatch-cluster", db.SchoolADatabaseName, "o08-cred-mismatch");
            Guid mismatchedRegistryId = await ScalarGuidAsync(
                db.RegistryReader,
                "SELECT tenant_id FROM registry.routing WHERE login_code_normalized = 'O08-MISMATCH'");
            Assert.Equal(mismatchTenantId, mismatchedRegistryId);
            Assert.NotEqual(mismatchedRegistryId, schoolIdentity);
        }
        finally
        {
            await DeleteTenantsAsync(db.RegistryAdmin, db.IdA, mismatchTenantId);
        }
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RoutingStaysClosedUntilInspectionCompletesAndOnlyVerifiedActiveTenantResolves()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        var resolver = new FixedCredentialResolver(db.SchoolA);
        NpgsqlDataSource registrySource = NpgsqlDataSource.Create(db.RegistryReader);
        try
        {
            await InsertTenantAsync(
                db.RegistryAdmin, db.IdA, "O08-ROUTING",
                MultiSchoolFixture.SyntheticClusterId, db.SchoolADatabaseName, "o08-cred-routing",
                status: "Provisioning");

            var router = new TenantRouter(registrySource, resolver);

            // Closed while Provisioning: refused before credential resolution,
            // so no school connection can be opened for an uninspected rebuild.
            TenantNotActiveException provisioning = await Assert.ThrowsAsync<TenantNotActiveException>(
                () => router.ResolveAsync("O08-ROUTING"));
            Assert.Equal("Provisioning", provisioning.Status);
            Assert.Equal(db.IdA, provisioning.TenantId);
            Assert.Empty(resolver.Calls);

            // Inspection completes: the administrator marks the tenant Active.
            await ExecuteAsync(
                db.RegistryAdmin,
                "UPDATE registry.tenants SET status = 'Active' WHERE tenant_id = $1",
                UuidParameter("tenant_id", db.IdA));

            TenantDestination destination = await router.ResolveAsync("O08-ROUTING");
            await using (NpgsqlDataSource schoolSource = destination.DataSource)
            {
                Assert.Equal(db.IdA, destination.TenantId);
                Assert.Equal(MultiSchoolFixture.SyntheticClusterId, destination.ClusterId);
                Assert.Equal(db.SchoolADatabaseName, destination.DatabaseName);
                await using NpgsqlConnection connection = schoolSource.CreateConnection();
                await connection.OpenAsync();
                Assert.Equal(db.SchoolADatabaseName, connection.Database);
                Assert.Equal(db.IdA, await ScalarGuidOnOpenConnectionAsync(
                    connection, "SELECT tenant_id FROM school_identity.identity"));
            }
            Assert.Single(resolver.Calls);
            Assert.Equal("o08-cred-routing", resolver.Calls[0].CredentialRef);

            // Back to Maintenance: routing closes again immediately.
            await ExecuteAsync(
                db.RegistryAdmin,
                "UPDATE registry.tenants SET status = 'Maintenance' WHERE tenant_id = $1",
                UuidParameter("tenant_id", db.IdA));
            TenantNotActiveException maintenance = await Assert.ThrowsAsync<TenantNotActiveException>(
                () => router.ResolveAsync("O08-ROUTING"));
            Assert.Equal("Maintenance", maintenance.Status);
            Assert.Single(resolver.Calls);
        }
        finally
        {
            await DeleteTenantsAsync(db.RegistryAdmin, db.IdA);
            await registrySource.DisposeAsync();
        }
    }

    // ----------------------------------------------------------------------
    // Helpers (same style as FixtureTests)
    // ----------------------------------------------------------------------

    private static string PublicTableAclSql(string table) =>
        "SELECT count(*) FROM pg_class c, aclexplode(c.relacl) a "
        + $"WHERE c.oid = '{table}'::regclass AND a.grantee = 0";

    private static NpgsqlParameter UuidParameter(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };

    private static NpgsqlParameter TextParameter(string name, string value) =>
        new(name, NpgsqlDbType.Text) { Value = value };

    private static string WithDatabase(string connectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        return builder.ConnectionString;
    }

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static async Task InsertTenantAsync(
        string connectionString,
        Guid tenantId,
        string loginCode,
        string clusterId,
        string databaseName,
        string credentialRef,
        string status = "Provisioning")
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status, cluster_id, database_name, credential_ref)
            VALUES ($1, $2, 'Training', 'Synthetic O08 school', $3, $4, $5, $6)
            """,
            UuidParameter("tenant_id", tenantId),
            TextParameter("login_code", loginCode),
            TextParameter("status", status),
            TextParameter("cluster_id", clusterId),
            TextParameter("database_name", databaseName),
            TextParameter("credential_ref", credentialRef));
    }

    private static async Task DeleteTenantsAsync(string connectionString, params Guid[] tenantIds)
    {
        foreach (Guid tenantId in tenantIds)
        {
            await ExecuteAsync(
                connectionString,
                "DELETE FROM registry.tenants WHERE tenant_id = $1",
                UuidParameter("tenant_id", tenantId));
        }
    }

    private static async Task InsertAuditEventAsync(string connectionString, Guid operationId, Guid tenantId)
    {
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.audit_events
                (operation_id, tenant_id, actor, action, reason, outcome, error_code)
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            """,
            UuidParameter("operation_id", operationId),
            UuidParameter("tenant_id", tenantId),
            TextParameter("actor", "batch11-o08-test"),
            TextParameter("action", "o08.probe"),
            TextParameter("reason", "synthetic empty-cluster rebuild verification"),
            TextParameter("outcome", "o08-probe-outcome"),
            new NpgsqlParameter("error_code", NpgsqlDbType.Text) { Value = DBNull.Value });
    }

    private static async Task AssertDeniedAsync(Func<Task> action)
    {
        PostgresException exception = await Assert.ThrowsAsync<PostgresException>(action);
        Assert.Equal(InsufficientPrivilegeSqlState, exception.SqlState);
    }

    private static async Task AssertConnectDeniedAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        PostgresException exception = await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync());
        Assert.Equal(InsufficientPrivilegeSqlState, exception.SqlState);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; call sites pass fixed synthetic SQL (the one dynamic identifier is regex-validated and quoted) and values go through parameters.")]
    private static async Task ExecuteAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            parameter.ParameterName = string.Empty;
            command.Parameters.Add(parameter);
        }
        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; the single call site passes a fixed synthetic SQL string.")]
    private static async Task<Guid> ScalarGuidOnOpenConnectionAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<Guid>(scalar);
    }

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        object? scalar = await ExecuteScalarAsync(connectionString, sql, parameters);
        return Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }

    private static async Task<Guid> ScalarGuidAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        object? scalar = await ExecuteScalarAsync(connectionString, sql, parameters);
        return Assert.IsType<Guid>(scalar);
    }

    private static async Task<string> ScalarStringAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        object? scalar = await ExecuteScalarAsync(connectionString, sql, parameters);
        return Assert.IsType<string>(scalar);
    }

    private static async Task<bool> ScalarBoolAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        object? scalar = await ExecuteScalarAsync(connectionString, sql, parameters);
        return Assert.IsType<bool>(scalar);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; every call site passes a fixed synthetic SQL string and values go through parameters.")]
    private static async Task<object?> ExecuteScalarAsync(
        string connectionString, string sql, NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (NpgsqlParameter parameter in parameters)
        {
            parameter.ParameterName = string.Empty;
            command.Parameters.Add(parameter);
        }
        return await command.ExecuteScalarAsync();
    }

    private sealed class FixedCredentialResolver(string connectionString) : ITenantCredentialResolver
    {
        public List<(string ClusterId, string CredentialRef, long CredentialVersion)> Calls { get; } = [];

        public Task<string> ResolveAsync(
            string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((clusterId, credentialRef, credentialVersion));
            return Task.FromResult(connectionString);
        }
    }
}
