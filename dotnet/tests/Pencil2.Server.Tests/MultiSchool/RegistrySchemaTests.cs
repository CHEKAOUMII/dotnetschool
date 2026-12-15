using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 03 registry schema proof on a live synthetic PostgreSQL 19 registry
/// database provided by <see cref="MultiSchoolFixture"/>: repeatable migration,
/// tenant/routing constraints and conflicts, revision and generation
/// protection, append-only audit rows, separated runtime privileges, and the
/// school-side singleton identity migration (outside <c>public</c>).
/// </summary>
public sealed class RegistrySchemaTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    [PostgreSql19Fact]
    public async Task MigrateAsyncIsRepeatableAndCreatesTenantsRoutingAndAuditWithSpecColumns()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);

        // The fixture database is already migrated; migrating again (twice)
        // must be a harmless no-op rather than an error.
        await RegistrySchema.MigrateAsync(connection);
        await RegistrySchema.MigrateAsync(connection);

        string tenantColumns = await ScalarStringAsync(connection, """
            SELECT string_agg(column_name || ':' || data_type, ',' ORDER BY ordinal_position)
            FROM information_schema.columns
            WHERE table_schema = 'registry' AND table_name = 'tenants'
            """);
        Assert.Contains("tenant_id:uuid", tenantColumns);
        Assert.Contains("login_code_normalized:text", tenantColumns);
        Assert.Contains("tenant_kind:text", tenantColumns);
        Assert.Contains("school_code_normalized:text", tenantColumns);
        Assert.Contains("display_name:text", tenantColumns);
        Assert.Contains("status:text", tenantColumns);
        Assert.Contains("cluster_id:text", tenantColumns);
        Assert.Contains("database_name:text", tenantColumns);
        Assert.Contains("credential_ref:text", tenantColumns);
        Assert.Contains("credential_version:bigint", tenantColumns);
        Assert.Contains("schema_version:text", tenantColumns);
        Assert.Contains("verified_at:timestamp with time zone", tenantColumns);
        Assert.Contains("access_generation:bigint", tenantColumns);
        Assert.Contains("revision:bigint", tenantColumns);
        Assert.Contains("updated_at_utc:timestamp with time zone", tenantColumns);

        string routingColumns = await ScalarStringAsync(connection, """
            SELECT string_agg(column_name, ',' ORDER BY ordinal_position)
            FROM information_schema.columns
            WHERE table_schema = 'registry' AND table_name = 'routing'
            """);
        Assert.Equal(
            "tenant_id,login_code_normalized,status,cluster_id,database_name,credential_ref,credential_version,revision,access_generation,tenant_kind,school_code_normalized",
            routingColumns);

        string auditColumns = await ScalarStringAsync(connection, """
            SELECT string_agg(column_name || ':' || data_type || ':' || is_nullable, ',' ORDER BY ordinal_position)
            FROM information_schema.columns
            WHERE table_schema = 'registry' AND table_name = 'audit_events'
            """);
        Assert.Equal(
            "operation_id:uuid:NO,tenant_id:uuid:NO,actor:text:NO,action:text:NO,reason:text:NO,outcome:text:NO,error_code:text:YES,occurred_at_utc:timestamp with time zone:NO",
            auditColumns);

        string occurredDefault = await ScalarStringAsync(connection, """
            SELECT column_default
            FROM information_schema.columns
            WHERE table_schema = 'registry' AND table_name = 'audit_events'
              AND column_name = 'occurred_at_utc'
            """);
        Assert.Contains("now()", occurredDefault);
    }

    [PostgreSql19Fact]
    public async Task TenantInsertAppliesDefaultsAndRejectsConflictsAndInvalidValues()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);
        await RegistrySchema.MigrateAsync(connection);

        Guid tenantId = Guid.NewGuid();
        await InsertTenantAsync(connection, tenantId, "DEMO-A");

        Assert.Equal("Provisioning", await ScalarStringAsync(
            connection,
            "SELECT status FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(1L, await ScalarLongAsync(
            connection,
            "SELECT revision FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(1L, await ScalarLongAsync(
            connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(1L, await ScalarLongAsync(
            connection,
            "SELECT credential_version FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        // Same normalized login code, different tenant and destination.
        PostgresException duplicateLogin = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTenantAsync(connection, Guid.NewGuid(), "DEMO-A", databaseName: "school_other"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateLogin.SqlState);

        // Same (cluster, database) destination, different login code.
        PostgresException duplicateDestination = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTenantAsync(connection, Guid.NewGuid(), "DEMO-B", databaseName: "school_a"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateDestination.SqlState);

        // Production tenants must carry the verified official school code.
        PostgresException productionWithoutSchoolCode = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTenantAsync(
                connection,
                Guid.NewGuid(),
                "DEMO-PROD",
                tenantKind: "Production",
                schoolCode: null,
                clusterId: "cluster-b",
                databaseName: "school_b"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, productionWithoutSchoolCode.SqlState);

        var unverified = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, """
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,school_code_normalized,
                display_name,cluster_id,database_name,credential_ref)
            VALUES (gen_random_uuid(),'UNVERIFIED','Production','SCH-001','Synthetic','test','unused','ref')
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, unverified.SqlState);

        await InsertTenantAsync(
            connection,
            Guid.NewGuid(),
            "DEMO-PROD",
            tenantKind: "Production",
            schoolCode: "SCH-001",
            clusterId: "cluster-b",
            databaseName: "school_b");

        // The official school code is unique among production tenants.
        PostgresException duplicateSchoolCode = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTenantAsync(
                connection,
                Guid.NewGuid(),
                "DEMO-PROD-2",
                tenantKind: "Production",
                schoolCode: "SCH-001",
                clusterId: "cluster-c",
                databaseName: "school_c"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateSchoolCode.SqlState);

        // Status and kind are stored as PascalCase text; anything else is rejected.
        PostgresException invalidKind = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTenantAsync(
                connection,
                Guid.NewGuid(),
                "DEMO-KIND",
                tenantKind: "production",
                clusterId: "cluster-d",
                databaseName: "school_d"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidKind.SqlState);

        PostgresException invalidStatus = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "UPDATE registry.tenants SET status = 'bogus' WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidStatus.SqlState);

        // Only the normalized login-code form may be stored.
        PostgresException nonNormalizedLogin = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTenantAsync(
                connection,
                Guid.NewGuid(),
                "demo-a",
                clusterId: "cluster-e",
                databaseName: "school_e"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, nonNormalizedLogin.SqlState);

        PostgresException invalidCredentialVersion = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                """
                INSERT INTO registry.tenants
                    (tenant_id, login_code_normalized, tenant_kind, display_name, cluster_id, database_name, credential_ref, credential_version)
                VALUES (@tenant_id, 'DEMO-CRED', 'Trial', 'School C', 'cluster-f', 'school_f', 'vault://school-f', 0)
                """,
                command => command.Parameters.AddWithValue("tenant_id", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidCredentialVersion.SqlState);
    }

    [PostgreSql19Fact]
    public async Task RevisionProtectionStaleWriterLosesAndGuardedColumnsCannotRegressOrChange()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);
        await RegistrySchema.MigrateAsync(connection);

        Guid tenantId = Guid.NewGuid();
        await InsertTenantAsync(connection, tenantId, "REVISION", databaseName: "school_revision");

        int firstUpdate = await ExecuteAsync(
            connection,
            """
            UPDATE registry.tenants
            SET status = 'Active'
            WHERE tenant_id = @tenant_id AND revision = 1
            """,
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(1, firstUpdate);
        Assert.Equal(2L, await ScalarLongAsync(
            connection,
            "SELECT revision FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        // Replaying the stale expected revision affects no row.
        int staleUpdate = await ExecuteAsync(
            connection,
            """
            UPDATE registry.tenants
            SET status = 'Suspended'
            WHERE tenant_id = @tenant_id AND revision = 1
            """,
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(0, staleUpdate);
        Assert.Equal("Active", await ScalarStringAsync(
            connection,
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        int credentialBump = await ExecuteAsync(
            connection,
            "UPDATE registry.tenants SET credential_version = 5 WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(1, credentialBump);

        PostgresException credentialRegression = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "UPDATE registry.tenants SET credential_version = 4 WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, credentialRegression.SqlState);

        int generationBump = await ExecuteAsync(
            connection,
            "UPDATE registry.tenants SET access_generation = 3 WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(1, generationBump);

        PostgresException generationRegression = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "UPDATE registry.tenants SET access_generation = 2 WHERE tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, generationRegression.SqlState);

        PostgresException tenantChange = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "UPDATE registry.tenants SET tenant_id = @other_id WHERE tenant_id = @tenant_id",
                command =>
                {
                    command.Parameters.AddWithValue("tenant_id", tenantId);
                    command.Parameters.AddWithValue("other_id", Guid.NewGuid());
                }));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, tenantChange.SqlState);

        Assert.Equal(4L, await ScalarLongAsync(
            connection,
            "SELECT revision FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(5L, await ScalarLongAsync(
            connection,
            "SELECT credential_version FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(3L, await ScalarLongAsync(
            connection,
            "SELECT access_generation FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.True(await ScalarBoolAsync(
            connection,
            "SELECT updated_at_utc >= created_at_utc FROM registry.tenants WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        await ExecuteAsync(connection, "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(4L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
    }

    [PostgreSql19Fact]
    public async Task AuditEventsAreInsertOnlyWithNullableErrorCodeAndDefaultTimestamp()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);
        await RegistrySchema.MigrateAsync(connection);

        Guid tenantId = Guid.NewGuid();
        await InsertTenantAsync(connection, tenantId, "AUDIT", databaseName: "school_AUDIT");
        Guid operationId = Guid.NewGuid();
        await InsertAuditAsync(connection, operationId, tenantId);

        Assert.True(await ScalarBoolAsync(
            connection,
            "SELECT occurred_at_utc IS NOT NULL AND occurred_at_utc <= clock_timestamp() FROM registry.audit_events WHERE operation_id = @operation_id",
            command => command.Parameters.AddWithValue("operation_id", operationId)));
        Assert.True(await ScalarIsNullAsync(
            connection,
            "SELECT error_code FROM registry.audit_events WHERE operation_id = @operation_id",
            command => command.Parameters.AddWithValue("operation_id", operationId)));

        PostgresException update = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "UPDATE registry.audit_events SET outcome = 'Failed' WHERE operation_id = @operation_id",
                command => command.Parameters.AddWithValue("operation_id", operationId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, update.SqlState);

        PostgresException delete = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "DELETE FROM registry.audit_events WHERE operation_id = @operation_id",
                command => command.Parameters.AddWithValue("operation_id", operationId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, delete.SqlState);

        PostgresException truncate = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(connection, "TRUNCATE registry.audit_events"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, truncate.SqlState);

        Assert.Equal(1L, await ScalarLongAsync(
            connection,
            "SELECT count(*) FROM registry.audit_events WHERE operation_id = @operation_id",
            command => command.Parameters.AddWithValue("operation_id", operationId)));
    }

    [PostgreSql19Fact]
    public async Task GrantAsyncGivesRouterAppenderAndSupportOnlyTheirSeparatedPrivileges()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);
        await RegistrySchema.MigrateAsync(connection);

        string suffix = Guid.NewGuid().ToString("N");
        string router = "reg_router_" + suffix;
        string appender = "reg_appender_" + suffix;
        string support = "reg_support_" + suffix;

        try
        {
            await ExecuteAsync(connection, "CREATE ROLE \"" + router + "\" NOLOGIN");
            await ExecuteAsync(connection, "CREATE ROLE \"" + appender + "\" NOLOGIN");
            await ExecuteAsync(connection, "CREATE ROLE \"" + support + "\" NOLOGIN");

            await RegistrySchema.GrantAsync(connection, router, appender, support);
            // Re-granting converges to the same minimal privileges.
            await RegistrySchema.GrantAsync(connection, router, appender, support);

            Guid tenantId = Guid.NewGuid();
            await InsertTenantAsync(connection, tenantId, "GRANTS", databaseName: "school_grants");
            await InsertAuditAsync(connection, Guid.NewGuid(), tenantId);

            // Router: routing view only.
            Assert.True(await SucceedsAsRoleAsync(
                db.RegistryAdmin, router, "SELECT count(*) FROM registry.routing"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin, router, "SELECT count(*) FROM registry.tenants"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin,
                router,
                "INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome) "
                    + "VALUES (gen_random_uuid(), '" + tenantId + "', 'router', 'probe', 'probe', 'Failed')"));

            // Appender: audit insert only, no reads.
            Assert.True(await SucceedsAsRoleAsync(
                db.RegistryAdmin,
                appender,
                "INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome) "
                    + "VALUES (gen_random_uuid(), '" + tenantId + "', 'appender', 'provision', 'probe', 'Succeeded')"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin, appender, "SELECT count(*) FROM registry.audit_events"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin, appender, "SELECT count(*) FROM registry.routing"));

            // Support: read-only diagnosis, no writes anywhere in the registry.
            Assert.True(await SucceedsAsRoleAsync(
                db.RegistryAdmin, support, "SELECT count(*) FROM registry.routing"));
            Assert.True(await SucceedsAsRoleAsync(
                db.RegistryAdmin, support, "SELECT count(*) FROM registry.audit_events"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin, support, "SELECT count(*) FROM registry.tenants"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin,
                support,
                "INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome) "
                    + "VALUES (gen_random_uuid(), '" + tenantId + "', 'support', 'probe', 'probe', 'Failed')"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin,
                support,
                "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = '" + tenantId + "'"));
            Assert.False(await SucceedsAsRoleAsync(
                db.RegistryAdmin, support, "DELETE FROM registry.audit_events"));
        }
        finally
        {
            await DropRoleIfExistsAsync(connection, router);
            await DropRoleIfExistsAsync(connection, appender);
            await DropRoleIfExistsAsync(connection, support);
        }
    }

    [PostgreSql19Fact]
    public async Task GrantAsyncRejectsBlankOrDuplicateRolesAndMigrateAsyncRejectsAClosedConnection()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);

        await Assert.ThrowsAsync<ArgumentException>(
            () => RegistrySchema.GrantAsync(connection, " ", "appender", "support"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => RegistrySchema.GrantAsync(connection, "same_role", "same_role", "support"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => RegistrySchema.GrantAsync(connection, "router", "appender", "appender"));

        using NpgsqlConnection closed = new(db.RegistryAdmin);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => RegistrySchema.MigrateAsync(closed));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => RegistrySchema.GrantAsync(closed, "router", "appender", "support"));
    }

    [PostgreSql19Fact]
    public async Task SchoolIdentityMigrationCreatesSingletonIdentityOutsidePublicAndIsImmutable()
    {
        // The fixture migrates both synthetic school databases through the EF
        // migrations (including 0008) and stamps school A's fixed identity;
        // verify the live singleton through its admin connection.
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.AdminA);

        Assert.Equal(1L, await ScalarLongAsync(
            connection,
            """
            SELECT count(*) FROM information_schema.tables
            WHERE table_schema = 'school_identity' AND table_name = 'identity'
            """));
        Assert.Equal(db.IdA, await ScalarGuidAsync(
            connection,
            "SELECT tenant_id FROM school_identity.identity"));

        PostgresException secondRow = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id)",
                command => command.Parameters.AddWithValue("tenant_id", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, secondRow.SqlState);

        PostgresException update = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(
                connection,
                "UPDATE school_identity.identity SET tenant_id = @tenant_id",
                command => command.Parameters.AddWithValue("tenant_id", Guid.NewGuid())));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, update.SqlState);

        PostgresException delete = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(connection, "DELETE FROM school_identity.identity"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, delete.SqlState);

        PostgresException truncate = await Assert.ThrowsAsync<PostgresException>(
            () => ExecuteAsync(connection, "TRUNCATE school_identity.identity"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, truncate.SqlState);

        Assert.Equal(db.IdA, await ScalarGuidAsync(
            connection,
            "SELECT tenant_id FROM school_identity.identity"));
    }

    private static async Task<NpgsqlConnection> OpenConnectionAsync(string connectionString)
    {
        NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task InsertTenantAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        string loginCode,
        string tenantKind = "Trial",
        string? schoolCode = null,
        string clusterId = "cluster-a",
        string databaseName = "school_a",
        string credentialRef = "vault://school-a",
        string displayName = "School A")
    {
        await ExecuteAsync(
            connection,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, school_code_normalized, display_name, cluster_id,
                 database_name, credential_ref, school_code_verified_at)
            VALUES
                (@tenant_id, @login_code, @tenant_kind, @school_code, @display_name, @cluster_id, @database_name,
                 @credential_ref, CASE WHEN @tenant_kind = 'Production' THEN now() END)
            """,
            command =>
            {
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("login_code", loginCode);
                command.Parameters.AddWithValue("tenant_kind", tenantKind);
                command.Parameters.AddWithValue("school_code", (object?)schoolCode ?? DBNull.Value);
                command.Parameters.AddWithValue("display_name", displayName);
                command.Parameters.AddWithValue("cluster_id", clusterId);
                command.Parameters.AddWithValue("database_name", databaseName);
                command.Parameters.AddWithValue("credential_ref", credentialRef);
            });
    }

    private static async Task InsertAuditAsync(
        NpgsqlConnection connection,
        Guid operationId,
        Guid tenantId)
    {
        await ExecuteAsync(
            connection,
            """
            INSERT INTO registry.audit_events
                (operation_id, tenant_id, actor, action, reason, outcome, error_code)
            VALUES
                (@operation_id, @tenant_id, 'operator', 'provision', 'synthetic registry schema test', 'Succeeded', NULL)
            """,
            command =>
            {
                command.Parameters.AddWithValue("operation_id", operationId);
                command.Parameters.AddWithValue("tenant_id", tenantId);
            });
    }

    private static async Task<bool> SucceedsAsRoleAsync(string connectionString, string role, string sql)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await using (NpgsqlCommand setRole = new("SET LOCAL ROLE \"" + role + "\"", connection, transaction))
        {
            await setRole.ExecuteNonQueryAsync();
        }

        try
        {
            await using NpgsqlCommand command = new(sql, connection, transaction);
            _ = await command.ExecuteScalarAsync();
            await transaction.RollbackAsync();
            return true;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            await transaction.RollbackAsync();
            return false;
        }
    }

    private static async Task DropRoleIfExistsAsync(NpgsqlConnection connection, string role)
    {
        bool exists = await ScalarBoolAsync(
            connection,
            "SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @role)",
            command => command.Parameters.AddWithValue("role", role));
        if (!exists)
        {
            return;
        }

        await ExecuteAsync(connection, "DROP OWNED BY \"" + role + "\"");
        await ExecuteAsync(connection, "DROP ROLE \"" + role + "\"");
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarStringAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<string>(scalar);
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<long>(scalar);
    }

    private static async Task<Guid> ScalarGuidAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<Guid>(scalar);
    }

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<bool>(scalar);
    }

    private static async Task<bool> ScalarIsNullAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return scalar is null || scalar is DBNull;
    }

    private static async Task<object?> ExecuteScalarAsync(
        NpgsqlConnection connection,
        string sql,
        Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteScalarAsync();
    }
}
