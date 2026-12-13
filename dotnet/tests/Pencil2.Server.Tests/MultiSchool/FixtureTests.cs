using System.Diagnostics.CodeAnalysis;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Contract tests for <see cref="MultiSchoolFixture"/> itself (wave-2 batch 02):
/// fail-closed synthetic environment handling, empty registry, restricted
/// registry roles (spec T29), the single-row school identity, and the limited
/// school roles (migration-history SELECT + data DML in their own database
/// only). Read-only checks share a fixture and audit probes use unique keys. The host-level scenarios
/// (ConcurrentSchools, T23) live in HostTests, not here.
/// </summary>
public sealed class FixtureTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    private const string InsufficientPrivilegeSqlState = "42501";
    private const string UniqueViolationSqlState = "23505";

    // ------------------------------------------------------------------
    // Environment handling (no database required)
    // ------------------------------------------------------------------

    [Fact]
    public void LoopbackValidationAcceptsLoopbackHostsAndRejectsRemoteHosts()
    {
        string[] accepted =
        [
            "Host=localhost;Port=5432;Database=postgres;Username=postgres;Password=synthetic",
            "Host=LOCALHOST;Database=postgres",
            "Host=127.0.0.1;Database=postgres",
            "Host=::1;Database=postgres",
            "Host=localhost,127.0.0.1;Database=postgres",
        ];
        foreach (string connectionString in accepted)
        {
            Assert.True(
                MultiSchoolFixture.IsLoopbackConnectionString(connectionString),
                $"Expected loopback acceptance for a loopback-only connection string shape: {connectionString}");
        }

        string[] rejected =
        [
            "Host=192.168.1.10;Database=postgres",
            "Host=db.internal.test;Database=postgres",
            "Host=localhost,10.0.0.5;Database=postgres",
            "Database=postgres",
            "://not-a-connection-string",
        ];
        foreach (string connectionString in rejected)
        {
            Assert.False(
                MultiSchoolFixture.IsLoopbackConnectionString(connectionString),
                $"Expected rejection for a non-loopback connection string shape: {connectionString}");
        }

        Assert.False(MultiSchoolFixture.IsLoopbackConnectionString(null));
        Assert.False(MultiSchoolFixture.IsLoopbackConnectionString("   "));
    }

    [Fact]
    public void MissingEnvironmentReturnsNullInOptionalModeAndThrowsWhenRequired()
    {
        Assert.Null(MultiSchoolFixture.ResolveBaseConnectionString(null, null, required: false));
        Assert.Null(MultiSchoolFixture.ResolveBaseConnectionString("  ", "\t", required: false));
        Assert.Equal(
            "Host=localhost;Database=postgres",
            MultiSchoolFixture.ResolveBaseConnectionString(" Host=localhost;Database=postgres ", "Host=other", required: false));
        Assert.Equal(
            "Host=localhost;Database=postgres",
            MultiSchoolFixture.ResolveBaseConnectionString(null, "Host=localhost;Database=postgres", required: false));
        Assert.Throws<InvalidOperationException>(
            () => MultiSchoolFixture.ResolveBaseConnectionString(null, null, required: true));
        Assert.Throws<InvalidOperationException>(
            () => MultiSchoolFixture.ResolveBaseConnectionString(" ", null, required: true));
    }

    [Fact]
    public void RequiredModeFlagAcceptsOnlyOneOrTrue()
    {
        Assert.True(MultiSchoolFixture.IsRequiredFlag("1"));
        Assert.True(MultiSchoolFixture.IsRequiredFlag("true"));
        Assert.True(MultiSchoolFixture.IsRequiredFlag("TRUE"));
        Assert.True(MultiSchoolFixture.IsRequiredFlag(" 1 "));
        Assert.False(MultiSchoolFixture.IsRequiredFlag("0"));
        Assert.False(MultiSchoolFixture.IsRequiredFlag("yes"));
        Assert.False(MultiSchoolFixture.IsRequiredFlag("2"));
        Assert.False(MultiSchoolFixture.IsRequiredFlag(""));
        Assert.False(MultiSchoolFixture.IsRequiredFlag(null));
    }

    [Fact]
    public void PostgreSql19RequirementAcceptsOnlyVersion19Range()
    {
        MultiSchoolFixture.RequirePostgreSql19(190000);
        MultiSchoolFixture.RequirePostgreSql19(190001);
        MultiSchoolFixture.RequirePostgreSql19(199999);
        Assert.Throws<InvalidOperationException>(() => MultiSchoolFixture.RequirePostgreSql19(180000));
        Assert.Throws<InvalidOperationException>(() => MultiSchoolFixture.RequirePostgreSql19(200000));
        Assert.Throws<InvalidOperationException>(() => MultiSchoolFixture.RequirePostgreSql19(0));
    }

    [Fact]
    public void OwnedResourceNamesAreStrictlyValidated()
    {
        string suffix = Guid.NewGuid().ToString("N");
        Assert.True(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_msreg_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_msa_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_msb_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedRoleName("p2ms_regrouter_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedRoleName("p2ms_regapp_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedRoleName("p2ms_regsup_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedRoleName("p2ms_scha_" + suffix));
        Assert.True(MultiSchoolFixture.IsOwnedRoleName("p2ms_schb_" + suffix));

        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName("postgres"));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_phase2_" + suffix));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_msa_short"));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_msax_" + suffix));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName("pencil2_msa_" + suffix + "x"));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName(suffix));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName(""));
        Assert.False(MultiSchoolFixture.IsOwnedDatabaseName(null));
        Assert.False(MultiSchoolFixture.IsOwnedRoleName("postgres"));
        Assert.False(MultiSchoolFixture.IsOwnedRoleName("p2ms_scha_" + suffix + "-extra"));
        Assert.False(MultiSchoolFixture.IsOwnedRoleName(null));
    }

    // ------------------------------------------------------------------
    // Provisioned environment
    // ------------------------------------------------------------------

    [MultiSchoolPostgreSqlFact]
    public async Task CreateAsyncExposesDistinctLimitedAndAdminConnectionStrings()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        Assert.NotEqual(Guid.Empty, db.IdA);
        Assert.NotEqual(Guid.Empty, db.IdB);
        Assert.NotEqual(db.IdA, db.IdB);

        var all = new HashSet<string>(StringComparer.Ordinal)
        {
            db.RegistryAdmin,
            db.RegistryReader,
            db.SchoolA,
            db.SchoolB,
            db.AdminA,
            db.AdminB,
        };
        Assert.Equal(6, all.Count);

        Assert.True(MultiSchoolFixture.IsOwnedDatabaseName(db.RegistryDatabaseName));
        Assert.True(MultiSchoolFixture.IsOwnedDatabaseName(db.SchoolADatabaseName));
        Assert.True(MultiSchoolFixture.IsOwnedDatabaseName(db.SchoolBDatabaseName));
        Assert.NotEqual(db.RegistryDatabaseName, db.SchoolADatabaseName);
        Assert.NotEqual(db.SchoolADatabaseName, db.SchoolBDatabaseName);

        var registryAdmin = new NpgsqlConnectionStringBuilder(db.RegistryAdmin);
        var registryReader = new NpgsqlConnectionStringBuilder(db.RegistryReader);
        var schoolA = new NpgsqlConnectionStringBuilder(db.SchoolA);
        var adminA = new NpgsqlConnectionStringBuilder(db.AdminA);
        var schoolB = new NpgsqlConnectionStringBuilder(db.SchoolB);
        var adminB = new NpgsqlConnectionStringBuilder(db.AdminB);

        Assert.Equal(db.RegistryDatabaseName, registryAdmin.Database);
        Assert.Equal(db.RegistryDatabaseName, registryReader.Database);
        Assert.Equal(db.SchoolADatabaseName, schoolA.Database);
        Assert.Equal(db.SchoolADatabaseName, adminA.Database);
        Assert.Equal(db.SchoolBDatabaseName, schoolB.Database);
        Assert.Equal(db.SchoolBDatabaseName, adminB.Database);

        // Limited roles differ from the administrator identity and from each other.
        Assert.NotEqual(adminA.Username, schoolA.Username);
        Assert.NotEqual(adminB.Username, schoolB.Username);
        Assert.NotEqual(schoolA.Username, schoolB.Username);
        Assert.NotEqual(registryAdmin.Username, registryReader.Username);
        Assert.False(string.Equals(adminA.Password, schoolA.Password, StringComparison.Ordinal));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RegistryStartsEmptyAndRoutingViewIsReadableByRouter()
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();

        Assert.Equal(0, await ScalarLongAsync(db.RegistryAdmin, "SELECT count(*) FROM registry.tenants"));
        Assert.Equal(0, await ScalarLongAsync(db.RegistryAdmin, "SELECT count(*) FROM registry.routing"));
        Assert.Equal(0, await ScalarLongAsync(db.RegistryAdmin, "SELECT count(*) FROM registry.audit_events"));

        // The router role may read the routing view (and finds it empty).
        Assert.Equal(0, await ScalarLongAsync(db.RegistryReader, "SELECT count(*) FROM registry.routing"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task AuditAppenderInsertsAndSupportReadsWhileRouterCannotReadAudit()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid operationId = Guid.NewGuid();

        await InsertAuditEventAsync(db.RegistryAppender, operationId, db.IdA);

        Assert.Equal(
            db.IdA,
            await ScalarGuidAsync(
                db.RegistrySupport,
                "SELECT tenant_id FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));
        Assert.Equal(
            1,
            await ScalarLongAsync(
                db.RegistrySupport,
                """
                SELECT count(*) FROM registry.audit_events
                WHERE operation_id = $1 AND error_code IS NULL AND occurred_at_utc IS NOT NULL
                """,
                UuidParameter("operation_id", operationId)));

        await AssertDeniedAsync(() => ScalarLongAsync(
            db.RegistryReader,
            "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task T29ReviewerRecordsDeniedChangesThroughTheAppendOnlyRole()
    {
        var db = await cluster.GetAsync();
        Guid operationId = Guid.NewGuid();
        await InsertAuditEventAsync(db.RegistryAppender, operationId, db.IdA);
        foreach (var (actor, account) in new[] { ("router", db.RegistryReader), ("support", db.RegistrySupport) })
        {
            foreach (var (action, sql) in new[]
            {
                ("update", "UPDATE registry.audit_events SET outcome = 'changed' WHERE operation_id = $1"),
                ("delete", "DELETE FROM registry.audit_events WHERE operation_id = $1")
            })
            {
                var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                    ExecuteAsync(account, sql, UuidParameter("operation_id", operationId)));
                Assert.Equal(InsufficientPrivilegeSqlState, denied.SqlState);
                // The synthetic reviewer writes on a separate connection after the rejected statement.
                await ExecuteAsync(db.RegistryAppender, """
                    INSERT INTO registry.audit_events
                        (operation_id, tenant_id, actor, action, reason, outcome, error_code)
                    VALUES ($1, $2, $3, $4, 'T29', 'Denied', $5)
                    """, UuidParameter("operation_id", operationId), UuidParameter("tenant_id", db.IdA),
                    TextParameter("actor", actor), TextParameter("action", action),
                    TextParameter("error_code", denied.SqlState));
            }
        }
        Assert.Equal(4, await ScalarLongAsync(db.RegistrySupport, """
            SELECT count(DISTINCT (actor, action)) FROM registry.audit_events
            WHERE operation_id = $1 AND tenant_id = $2 AND reason = 'T29'
              AND outcome = 'Denied' AND error_code = '42501' AND occurred_at_utc IS NOT NULL
            """, UuidParameter("operation_id", operationId), UuidParameter("tenant_id", db.IdA)));
        Assert.Equal(1, await ScalarLongAsync(db.RegistrySupport, """
            SELECT count(*) FROM registry.audit_events WHERE operation_id = $1 AND outcome = 'probe-outcome'
            """, UuidParameter("operation_id", operationId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task T29SupportCannotUpdateDeleteOrTruncateAuditEvents()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid operationId = Guid.NewGuid();
        await InsertAuditEventAsync(db.RegistryAppender, operationId, db.IdA);

        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistrySupport,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistrySupport,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport, "TRUNCATE registry.audit_events"));
        await AssertDeniedAsync(() => ExecuteAsync(db.RegistrySupport, "SELECT credential_ref FROM registry.routing"));

        // The authorized audit trail is untouched by every denied attempt.
        Assert.Equal(
            "probe-outcome",
            await ScalarStringAsync(
                db.RegistrySupport,
                "SELECT outcome FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));
        Assert.Equal(
            1,
            await ScalarLongAsync(
                db.RegistrySupport,
                "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task T29AppenderCannotReadUpdateOrDeleteAuditEvents()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid operationId = Guid.NewGuid();
        await InsertAuditEventAsync(db.RegistryAppender, operationId, db.IdA);

        await AssertDeniedAsync(() => ScalarLongAsync(
            db.RegistryAppender, "SELECT count(*) FROM registry.audit_events"));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryAppender,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryAppender,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryAppender, "SELECT count(*) FROM registry.routing"));

        Assert.Equal(
            1,
            await ScalarLongAsync(
                db.RegistrySupport,
                "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task T29RouterCannotModifyAuditEventsOrTenants()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        Guid operationId = Guid.NewGuid();
        await InsertAuditEventAsync(db.RegistryAppender, operationId, db.IdA);

        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryReader,
            "UPDATE registry.audit_events SET outcome = 'tampered' WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryReader,
            "DELETE FROM registry.audit_events WHERE operation_id = $1",
            UuidParameter("operation_id", operationId)));
        await AssertDeniedAsync(() => ScalarLongAsync(
            db.RegistryReader, "SELECT count(*) FROM registry.tenants"));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryReader, "UPDATE registry.tenants SET status = 'Active' WHERE false"));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.RegistryReader, "DELETE FROM registry.tenants WHERE false"));

        Assert.Equal(
            1,
            await ScalarLongAsync(
                db.RegistrySupport,
                "SELECT count(*) FROM registry.audit_events WHERE operation_id = $1",
                UuidParameter("operation_id", operationId)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task T29SchoolRoleCannotConnectToRegistryDatabase()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        await AssertConnectDeniedAsync(WithDatabase(db.SchoolA, db.RegistryDatabaseName));
        await AssertConnectDeniedAsync(WithDatabase(db.SchoolB, db.RegistryDatabaseName));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolIdentityContainsExactlyOneRowMatchingFixtureTenant()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        Assert.Equal(1, await ScalarLongAsync(db.AdminA, "SELECT count(*) FROM school_identity.identity"));
        Assert.Equal(
            db.IdA,
            await ScalarGuidAsync(db.AdminA, "SELECT tenant_id FROM school_identity.identity"));
        Assert.Equal(
            db.IdA,
            await ScalarGuidAsync(db.SchoolA, "SELECT tenant_id FROM school_identity.identity"));
        Assert.Equal(
            0,
            await ScalarLongAsync(
                db.SchoolA,
                "SELECT count(*) FROM school_identity.identity WHERE tenant_id = $1",
                UuidParameter("tenant_id", db.IdB)));

        Assert.Equal(1, await ScalarLongAsync(db.AdminB, "SELECT count(*) FROM school_identity.identity"));
        Assert.Equal(
            db.IdB,
            await ScalarGuidAsync(db.SchoolB, "SELECT tenant_id FROM school_identity.identity"));

        // A second identity row is impossible even for the administrator.
        PostgresException duplicate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            db.AdminA,
            "INSERT INTO school_identity.identity (tenant_id) VALUES ($1)",
            UuidParameter("tenant_id", Guid.NewGuid())));
        Assert.Equal(UniqueViolationSqlState, duplicate.SqlState);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolRoleCanSelectIdentityButCannotModifyIt()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        Assert.Equal(
            db.IdA,
            await ScalarGuidAsync(db.SchoolA, "SELECT tenant_id FROM school_identity.identity"));

        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            "INSERT INTO school_identity.identity (tenant_id) VALUES ($1)",
            UuidParameter("tenant_id", Guid.NewGuid())));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            "UPDATE school_identity.identity SET tenant_id = $1 WHERE tenant_id = $2",
            UuidParameter("new_tenant_id", Guid.NewGuid()),
            UuidParameter("tenant_id", db.IdA)));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            "DELETE FROM school_identity.identity WHERE tenant_id = $1",
            UuidParameter("tenant_id", db.IdA)));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA, "TRUNCATE school_identity.identity"));

        Assert.Equal(
            db.IdA,
            await ScalarGuidAsync(db.SchoolA, "SELECT tenant_id FROM school_identity.identity"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolRoleCanSelectMigrationHistoryAndPerformDataDmlInOwnDatabase()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        List<string> migrationIds = await ScalarStringsAsync(
            db.SchoolA,
            "SELECT \"MigrationId\" FROM public.\"__EFMigrationsHistory\"");
        Assert.NotEmpty(migrationIds);
        Assert.Contains(migrationIds, id => id.EndsWith("0008_SchoolIdentity", StringComparison.Ordinal));

        string code = "MS" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(
            db.SchoolA,
            """
            INSERT INTO public.cycles (code, label_ar, label_fr, sort_order, is_active, source, seed_version, created_at, updated_at, deleted_at)
            VALUES ($1, $2, NULL, $3, $4, NULL, NULL, $5, $5, NULL)
            """,
            TextParameter("code", code),
            TextParameter("label_ar", "منشأة اختبار"),
            new NpgsqlParameter("sort_order", NpgsqlDbType.Integer) { Value = 987 },
            new NpgsqlParameter("is_active", NpgsqlDbType.Boolean) { Value = true },
            TextParameter("stamp", "2026-01-01T00:00:00.000Z"));

        await ExecuteAsync(
            db.SchoolA,
            "UPDATE public.cycles SET label_ar = $2 WHERE code = $1",
            TextParameter("code", code),
            TextParameter("label_ar", "منشأة محدثة"));
        Assert.Equal(
            "منشأة محدثة",
            await ScalarStringAsync(
                db.SchoolA, "SELECT label_ar FROM public.cycles WHERE code = $1", TextParameter("code", code)));

        await ExecuteAsync(
            db.SchoolA, "DELETE FROM public.cycles WHERE code = $1", TextParameter("code", code));
        Assert.Equal(
            0,
            await ScalarLongAsync(
                db.SchoolA, "SELECT count(*) FROM public.cycles WHERE code = $1", TextParameter("code", code)));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolRoleCannotPerformDdlOrModifyMigrationHistory()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            $"CREATE TABLE public.ms_probe_{Guid.NewGuid():N} (id integer)"));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            """
            INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ('99990101000000_BogusProbe', '0.0.0')
            """));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            "UPDATE public.\"__EFMigrationsHistory\" SET \"ProductVersion\" = '0.0.0' WHERE false"));
        await AssertDeniedAsync(() => ExecuteAsync(
            db.SchoolA,
            "DELETE FROM public.\"__EFMigrationsHistory\" WHERE false"));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchoolRoleCannotConnectToOtherSchoolDatabase()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        await AssertConnectDeniedAsync(WithDatabase(db.SchoolA, db.SchoolBDatabaseName));
        await AssertConnectDeniedAsync(WithDatabase(db.SchoolB, db.SchoolADatabaseName));
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SecondFixtureProvisionsDisjointResourcesAndDisposingItLeavesFirstIntact()
    {
        MultiSchoolFixture db = await cluster.GetAsync();

        await using (MultiSchoolFixture second = await MultiSchoolFixture.CreateAsync())
        {
            Assert.NotEqual(db.RegistryDatabaseName, second.RegistryDatabaseName);
            Assert.NotEqual(db.SchoolADatabaseName, second.SchoolADatabaseName);
            Assert.NotEqual(db.SchoolBDatabaseName, second.SchoolBDatabaseName);
            Assert.NotEqual(db.IdA, second.IdA);
            Assert.NotEqual(db.IdB, second.IdB);
            Assert.False(string.Equals(db.SchoolA, second.SchoolA, StringComparison.Ordinal));
            Assert.Equal(
                second.IdA,
                await ScalarGuidAsync(
                    second.SchoolA, "SELECT tenant_id FROM school_identity.identity"));
        }

        // Disposing the second fixture dropped only its own resources.
        Assert.Equal(
            db.IdA,
            await ScalarGuidAsync(db.SchoolA, "SELECT tenant_id FROM school_identity.identity"));
        Assert.Equal(
            0,
            await ScalarLongAsync(db.RegistryAdmin, "SELECT count(*) FROM registry.tenants"));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static NpgsqlParameter UuidParameter(string name, Guid value) =>
        new(name, NpgsqlDbType.Uuid) { Value = value };

    private static NpgsqlParameter TextParameter(string name, string value) =>
        new(name, NpgsqlDbType.Text) { Value = value };

    private static string WithDatabase(string connectionString, string databaseName)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = databaseName };
        return builder.ConnectionString;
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
            TextParameter("actor", "multischool-fixture-test"),
            TextParameter("action", "T29.probe"),
            TextParameter("reason", "synthetic restricted-role verification"),
            TextParameter("outcome", "probe-outcome"),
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
        Justification = "Test-only helper; every call site passes a fixed synthetic SQL string and values go through parameters.")]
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

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        object? scalar = await ExecuteScalarAsync(connectionString, sql, parameters);
        return Convert.ToInt64(scalar, System.Globalization.CultureInfo.InvariantCulture);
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

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only helper; the single call site passes a fixed synthetic SQL string.")]
    private static async Task<List<string>> ScalarStringsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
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
}
