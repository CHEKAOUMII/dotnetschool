using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Director personal license, unit 02 infrastructure proof on synthetic
/// PostgreSQL 19 databases (<see cref="MultiSchoolFixture"/>): the
/// incremental registry widening to <c>Archiving</c> with monotonic
/// <c>access_generation</c>, backward-compatible routing shape, the
/// separately-executed feature-migration interface (marker table, checksum
/// conflict, least-privilege convergence over the feature-owned
/// <c>director</c> schema), and the school-side migration carrying session
/// assignment binding, personally-managed-director indicators and the
/// distinct office-suspension ledger. No business tables of the feature
/// are created here beyond synthetic probes owned by these tests.
/// </summary>
public sealed class DirectorLicenseSchemaTests(DisposableCluster cluster) : IClassFixture<DisposableCluster>
{
    [PostgreSql19Fact]
    public async Task RegistryMigrationIsRepeatableAndArchiveEntryBumpsAccessGenerationMonotonically()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);

        await RegistrySchema.MigrateAsync(connection);
        await RegistrySchema.MigrateAsync(connection);
        await DirectorLicenseRegistrySchema.MigrateAsync(connection);
        await DirectorLicenseRegistrySchema.MigrateAsync(connection);

        Guid tenantId = Guid.NewGuid();
        await InsertTenantAsync(connection, tenantId);

        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        // Entering Active does not raise the generation (unchanged legacy rule).
        await ExecuteAsync(connection,
            "UPDATE registry.tenants SET status = 'Active' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        // Entering Archiving now raises it, exactly once per entry.
        await ExecuteAsync(connection,
            "UPDATE registry.tenants SET status = 'Archiving' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(2L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        // A non-transition update while Archiving does not bump again.
        await ExecuteAsync(connection,
            "UPDATE registry.tenants SET display_name = 'Renamed' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(2L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        await ExecuteAsync(connection,
            "UPDATE registry.tenants SET status = 'Archived' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(3L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        await ExecuteAsync(connection,
            "UPDATE registry.tenants SET status = 'Suspended' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId));
        Assert.Equal(4L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));

        // The generation can never decrease, and unknown statuses stay rejected.
        PostgresException regression = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection,
            "UPDATE registry.tenants SET access_generation = 1 WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, regression.SqlState);

        PostgresException invalidStatus = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection,
            "UPDATE registry.tenants SET status = 'Vanished' WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidStatus.SqlState);

        // Backward compatibility: the routing view shape is unchanged.
        string routingColumns = await ScalarStringAsync(connection, """
            SELECT string_agg(column_name, ',' ORDER BY ordinal_position)
            FROM information_schema.columns
            WHERE table_schema = 'registry' AND table_name = 'routing'
            """);
        Assert.Equal(
            "tenant_id,login_code_normalized,status,cluster_id,database_name,credential_ref,credential_version,revision,access_generation,tenant_kind,school_code_normalized",
            routingColumns);

        Assert.Equal(1L, await ScalarLongAsync(connection, """
            SELECT count(*) FROM information_schema.tables
            WHERE table_schema = 'registry' AND table_name = 'director_license_migrations'
            """));

        // Re-running both entry points keeps the converged generation.
        await RegistrySchema.MigrateAsync(connection);
        Assert.Equal(4L, await ScalarLongAsync(connection,
            "SELECT access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            command => command.Parameters.AddWithValue("tenant_id", tenantId)));
    }

    [PostgreSql19Fact]
    public async Task FeatureMigrationAppliesOnceInOrderAndConflictsOnChangedSql()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string stepName = "license.probe." + suffix;
        string probeTable = "director.license_probe_" + suffix;
        var step = new DirectorLicenseFeatureMigration(stepName, $"""
            CREATE SCHEMA IF NOT EXISTS director;
            CREATE TABLE IF NOT EXISTS {probeTable} (id uuid NOT NULL, PRIMARY KEY (id));
            """);

        await DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(connection, step);
        await DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(connection, step);

        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM registry.director_license_migrations WHERE name = @name",
            command => command.Parameters.AddWithValue("name", stepName)));
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'director' AND table_name = @table_name",
            command => command.Parameters.AddWithValue("table_name", "license_probe_" + suffix)));

        await ExecuteAsync(connection,
            $"INSERT INTO {probeTable} (id) VALUES (@id)",
            command => command.Parameters.AddWithValue("id", Guid.NewGuid()));

        // Same name, altered SQL: conflict, and the recorded row is untouched.
        var changed = new DirectorLicenseFeatureMigration(stepName, step.Sql + "\n-- changed");
        InvalidOperationException conflict = await Assert.ThrowsAsync<InvalidOperationException>(
            () => DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(connection, changed));
        Assert.Contains(stepName, conflict.Message, StringComparison.Ordinal);
        Assert.Equal(1L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM registry.director_license_migrations WHERE name = @name",
            command => command.Parameters.AddWithValue("name", stepName)));

        // An ordered batch applies each step separately, in order.
        var first = new DirectorLicenseFeatureMigration("license.batch-a." + suffix, $"""
            CREATE TABLE IF NOT EXISTS director.license_batch_a_{suffix} (id uuid NOT NULL, PRIMARY KEY (id));
            """);
        var second = new DirectorLicenseFeatureMigration("license.batch-b." + suffix, $"""
            CREATE TABLE IF NOT EXISTS director.license_batch_b_{suffix} (id uuid NOT NULL, PRIMARY KEY (id));
            """);
        await DirectorLicenseRegistrySchema.MigrateAsync(connection, [first, second]);
        Assert.Equal(2L, await ScalarLongAsync(connection,
            "SELECT count(*) FROM registry.director_license_migrations WHERE name IN (@first, @second)",
            command =>
            {
                command.Parameters.AddWithValue("first", first.Name);
                command.Parameters.AddWithValue("second", second.Name);
            }));

        // Duplicate names in one batch are rejected before anything applies.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            DirectorLicenseRegistrySchema.MigrateAsync(connection, [first, first]));
    }

    [PostgreSql19Fact]
    public async Task GrantConvergenceRevokesDirectorSchemaAndMarkerFromRuntimeRoles()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.RegistryAdmin);
        await RegistrySchema.MigrateAsync(connection);

        string suffix = Guid.NewGuid().ToString("N");
        string shortSuffix = suffix[..8];
        string router = "reg_router_" + suffix;
        string appender = "reg_appender_" + suffix;
        string support = "reg_support_" + suffix;
        string probeTable = "director.grant_probe_" + shortSuffix;

        try
        {
            await ExecuteAsync(connection, "CREATE ROLE \"" + router + "\" NOLOGIN");
            await ExecuteAsync(connection, "CREATE ROLE \"" + appender + "\" NOLOGIN");
            await ExecuteAsync(connection, "CREATE ROLE \"" + support + "\" NOLOGIN");

            // Simulate a feature unit's separately-owned director schema,
            // deliberately overexposed to PUBLIC before convergence.
            await DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(connection,
                new DirectorLicenseFeatureMigration("license.grant-probe." + shortSuffix, $"""
                    CREATE SCHEMA IF NOT EXISTS director;
                    CREATE TABLE IF NOT EXISTS {probeTable} (id uuid NOT NULL, PRIMARY KEY (id));
                    """));
            await ExecuteAsync(connection, $"GRANT USAGE ON SCHEMA director TO PUBLIC; GRANT SELECT ON {probeTable} TO PUBLIC");

            await RegistrySchema.GrantAsync(connection, router, appender, support);
            await RegistrySchema.GrantAsync(connection, router, appender, support);

            foreach (string role in new[] { router, appender, support })
            {
                Assert.False(await SucceedsAsRoleAsync(db.RegistryAdmin, role, $"SELECT count(*) FROM {probeTable}"));
                Assert.False(await SucceedsAsRoleAsync(
                    db.RegistryAdmin, role, "SELECT count(*) FROM registry.director_license_migrations"));
            }

            // Control: the router still reads routing, and only routing.
            Assert.True(await SucceedsAsRoleAsync(db.RegistryAdmin, router, "SELECT count(*) FROM registry.routing"));
            Assert.False(await SucceedsAsRoleAsync(db.RegistryAdmin, router, "SELECT count(*) FROM registry.tenants"));
        }
        finally
        {
            await DropRoleIfExistsAsync(connection, router);
            await DropRoleIfExistsAsync(connection, appender);
            await DropRoleIfExistsAsync(connection, support);
        }
    }

    [PostgreSql19Fact]
    public async Task SchoolMigrationCarriesSessionAssignmentBindingAndPersonallyManagedDirectorIndicators()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.AdminA);

        string sessionColumns = await ScalarStringAsync(connection, """
            SELECT string_agg(column_name || ':' || data_type || ':' || is_nullable, ',' ORDER BY ordinal_position)
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'server_sessions'
              AND column_name IN ('assignment_id', 'assignment_version')
            """);
        Assert.Equal("assignment_id:uuid:YES,assignment_version:bigint:YES", sessionColumns);

        Assert.Equal(1L, await ScalarLongAsync(connection, """
            SELECT count(*) FROM "__EFMigrationsHistory"
            WHERE "MigrationId" = '20261215100000_0011_DirectorLicenseSessionBinding'
            """));

        // Legacy rows keep the unbound shape; bound rows carry the pair.
        await InsertSessionAsync(connection, "legacy-" + Guid.NewGuid().ToString("N")[..12], null, null);
        Guid assignmentId = Guid.NewGuid();
        string boundToken = "bound-" + Guid.NewGuid().ToString("N")[..12];
        await InsertSessionAsync(connection, boundToken, assignmentId, 3);
        Assert.Equal(assignmentId, await ScalarGuidAsync(connection,
            "SELECT assignment_id FROM public.server_sessions WHERE token_hash = @token_hash",
            command => command.Parameters.AddWithValue("token_hash", boundToken)));

        // Half-bound, zero-version and empty-id bindings are rejected by the database.
        PostgresException halfBound = await Assert.ThrowsAsync<PostgresException>(
            () => InsertSessionAsync(connection, "half-" + Guid.NewGuid().ToString("N")[..12], Guid.NewGuid(), null));
        Assert.Equal(PostgresErrorCodes.CheckViolation, halfBound.SqlState);

        PostgresException halfBoundVersionOnly = await Assert.ThrowsAsync<PostgresException>(
            () => InsertSessionAsync(connection, "halfv-" + Guid.NewGuid().ToString("N")[..12], null, 1));
        Assert.Equal(PostgresErrorCodes.CheckViolation, halfBoundVersionOnly.SqlState);

        PostgresException zeroVersion = await Assert.ThrowsAsync<PostgresException>(
            () => InsertSessionAsync(connection, "zero-" + Guid.NewGuid().ToString("N")[..12], Guid.NewGuid(), 0));
        Assert.Equal(PostgresErrorCodes.CheckViolation, zeroVersion.SqlState);

        PostgresException emptyAssignment = await Assert.ThrowsAsync<PostgresException>(
            () => InsertSessionAsync(connection, "empty-" + Guid.NewGuid().ToString("N")[..12], Guid.Empty, 1));
        Assert.Equal(PostgresErrorCodes.CheckViolation, emptyAssignment.SqlState);

        // The EF model and the PostgreSQL snapshot agree (no pending changes).
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(db.AdminA);
        await using (Pencil2DbContext parity = factory.CreateDbContext())
        {
            Assert.False(parity.Database.HasPendingModelChanges());
        }

        // Personally managed directeur: linked permanent identity round-trips.
        Guid directorAccountId = Guid.NewGuid();
        string directorName = "dl-dir-" + Guid.NewGuid().ToString("N")[..10];
        await using (Pencil2DbContext ctx = factory.CreateDbContext())
        {
            ctx.Users.Add(new UserAccount
            {
                Name = directorName,
                FullName = "Synthetic Director",
                Role = "directeur",
                DirectorAccountId = directorAccountId,
                IsPersonallyManagedDirector = true,
                CreatedAt = DateTime.UtcNow,
            });
            await ctx.SaveChangesAsync();
        }

        Assert.Equal(directorAccountId, await ScalarGuidAsync(connection,
            "SELECT director_account_id FROM public.users WHERE name = @name",
            command => command.Parameters.AddWithValue("name", directorName)));
        Assert.True(await ScalarBoolAsync(connection,
            "SELECT is_personally_managed_director FROM public.users WHERE name = @name",
            command => command.Parameters.AddWithValue("name", directorName)));

        // A locally managed account keeps the historical defaults.
        string legacyName = "dl-legacy-" + Guid.NewGuid().ToString("N")[..10];
        await using (Pencil2DbContext ctx = factory.CreateDbContext())
        {
            ctx.Users.Add(new UserAccount
            {
                Name = legacyName,
                FullName = "Synthetic Local",
                Role = "directeur",
                CreatedAt = DateTime.UtcNow,
            });
            await ctx.SaveChangesAsync();
        }

        Assert.True(await ScalarIsNullAsync(connection,
            "SELECT director_account_id FROM public.users WHERE name = @name",
            command => command.Parameters.AddWithValue("name", legacyName)));
        Assert.False(await ScalarBoolAsync(connection,
            "SELECT is_personally_managed_director FROM public.users WHERE name = @name",
            command => command.Parameters.AddWithValue("name", legacyName)));

        // The database refuses a personally managed non-director and a
        // personally managed directeur without the permanent identity.
        DbUpdateException wrongRole = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using Pencil2DbContext ctx = factory.CreateDbContext();
            ctx.Users.Add(new UserAccount
            {
                Name = "dl-cens-" + Guid.NewGuid().ToString("N")[..10],
                FullName = "Synthetic Censeur",
                Role = "censeur",
                DirectorAccountId = Guid.NewGuid(),
                IsPersonallyManagedDirector = true,
                CreatedAt = DateTime.UtcNow,
            });
            await ctx.SaveChangesAsync();
        });
        Assert.IsType<PostgresException>(wrongRole.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation,
            ((PostgresException)wrongRole.InnerException!).SqlState);

        DbUpdateException unlinked = await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using Pencil2DbContext ctx = factory.CreateDbContext();
            ctx.Users.Add(new UserAccount
            {
                Name = "dl-unlinked-" + Guid.NewGuid().ToString("N")[..10],
                FullName = "Synthetic Unlinked",
                Role = "directeur",
                IsPersonallyManagedDirector = true,
                CreatedAt = DateTime.UtcNow,
            });
            await ctx.SaveChangesAsync();
        });
        Assert.Equal(PostgresErrorCodes.CheckViolation,
            ((PostgresException)unlinked.InnerException!).SqlState);
    }

    [PostgreSql19Fact]
    public async Task OfficeSuspensionLedgerKeepsPreviousStatusDistinctAndReapprovalCoherent()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await using NpgsqlConnection connection = await OpenConnectionAsync(db.AdminA);

        Guid bindingId = Guid.NewGuid();
        Guid assignmentId = Guid.NewGuid();
        await ExecuteAsync(connection, """
            INSERT INTO public.office_binding_suspensions
                (binding_id, assignment_id, assignment_version, previous_status)
            VALUES (@binding_id, @assignment_id, 2, 'Active')
            """, command =>
            {
                command.Parameters.AddWithValue("binding_id", bindingId);
                command.Parameters.AddWithValue("assignment_id", assignmentId);
            });

        // One suspension record per (binding, assignment): duplicates rejected.
        PostgresException duplicate = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, """
            INSERT INTO public.office_binding_suspensions
                (binding_id, assignment_id, assignment_version, previous_status)
            VALUES (@binding_id, @assignment_id, 2, 'Revoked')
            """, command =>
            {
                command.Parameters.AddWithValue("binding_id", bindingId);
                command.Parameters.AddWithValue("assignment_id", assignmentId);
            }));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);

        // The pre-suspension status is only ever what the office was before:
        // Active or Revoked (an earlier disablement stays visible as Revoked).
        PostgresException bogusPrevious = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, """
            INSERT INTO public.office_binding_suspensions
                (binding_id, assignment_id, assignment_version, previous_status)
            VALUES (@binding_id, @assignment_id, 1, 'Suspended')
            """, command =>
            {
                command.Parameters.AddWithValue("binding_id", bindingId);
                command.Parameters.AddWithValue("assignment_id", Guid.NewGuid());
            }));
        Assert.Equal(PostgresErrorCodes.CheckViolation, bogusPrevious.SqlState);

        // Partial re-approval facts are incoherent and rejected.
        PostgresException partialReapproval = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connection, """
            UPDATE public.office_binding_suspensions
            SET reapproved_at_utc = now()
            WHERE binding_id = @binding_id AND assignment_id = @assignment_id
            """, command =>
            {
                command.Parameters.AddWithValue("binding_id", bindingId);
                command.Parameters.AddWithValue("assignment_id", assignmentId);
            }));
        Assert.Equal(PostgresErrorCodes.CheckViolation, partialReapproval.SqlState);

        long reapprovedBy = 42;
        Guid newAssignmentId = Guid.NewGuid();
        int updated = await ExecuteAsync(connection, """
            UPDATE public.office_binding_suspensions
            SET reapproved_at_utc = now(), reapproved_by_user_id = @by_user_id,
                reapproved_assignment_id = @new_assignment_id
            WHERE binding_id = @binding_id AND assignment_id = @assignment_id
            """, command =>
            {
                command.Parameters.AddWithValue("binding_id", bindingId);
                command.Parameters.AddWithValue("assignment_id", assignmentId);
                command.Parameters.AddWithValue("by_user_id", reapprovedBy);
                command.Parameters.AddWithValue("new_assignment_id", newAssignmentId);
            });
        Assert.Equal(1, updated);
        Assert.Equal(newAssignmentId, await ScalarGuidAsync(connection, """
            SELECT reapproved_assignment_id FROM public.office_binding_suspensions
            WHERE binding_id = @binding_id AND assignment_id = @assignment_id
            """, command =>
            {
                command.Parameters.AddWithValue("binding_id", bindingId);
                command.Parameters.AddWithValue("assignment_id", assignmentId);
            }));
    }

    [PostgreSql19Fact]
    public async Task UpgradeFromPreAssignmentSchemaPreservesLegacySessionRowsUnbound()
    {
        // School B is migrated to 0008, seeded with a legacy session row,
        // then migrated to head: the row must survive with null assignment
        // binding (no assumed backfill), ready for an explicit conversion.
        await using MultiSchoolFixture upgraded = await MultiSchoolFixture.CreateAsync(upgradeSecondSchool: true);
        await using NpgsqlConnection connection = await OpenConnectionAsync(upgraded.AdminB);

        Assert.True(await ScalarBoolAsync(connection, """
            SELECT assignment_id IS NULL AND assignment_version IS NULL
            FROM public.server_sessions WHERE token_hash = 'legacy-probe'
            """));
        Assert.Equal(2L, await ScalarLongAsync(connection, """
            SELECT count(*) FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'users'
              AND column_name IN ('director_account_id', 'is_personally_managed_director')
            """));
        Assert.Equal(1L, await ScalarLongAsync(connection, """
            SELECT count(*) FROM "__EFMigrationsHistory"
            WHERE "MigrationId" = '20261215100000_0011_DirectorLicenseSessionBinding'
            """));

        Guid assignmentId = Guid.NewGuid();
        int converted = await ExecuteAsync(connection, """
            UPDATE public.server_sessions
            SET assignment_id = @assignment_id, assignment_version = 1
            WHERE token_hash = 'legacy-probe'
            """, command => command.Parameters.AddWithValue("assignment_id", assignmentId));
        Assert.Equal(1, converted);
    }

    [Fact]
    public async Task FeatureMigrationValidationRejectsBadStepsBeforeTouchingTheConnection()
    {
        using NpgsqlConnection closed = new(
            "Host=localhost;Port=1;Database=synthetic;Username=synthetic;Password=synthetic");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(closed,
                new DirectorLicenseFeatureMigration("bad name", "SELECT 1")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(closed,
                new DirectorLicenseFeatureMigration("", "SELECT 1")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(closed,
                new DirectorLicenseFeatureMigration("valid.name", "  ")));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            DirectorLicenseRegistrySchema.MigrateAsync(closed,
            [
                new DirectorLicenseFeatureMigration("dup.name", "SELECT 1"),
                new DirectorLicenseFeatureMigration("dup.name", "SELECT 2"),
            ]));

        // A valid step on a closed connection fails closed instead of running.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DirectorLicenseRegistrySchema.ApplyFeatureMigrationAsync(closed,
                new DirectorLicenseFeatureMigration("valid.name", "SELECT 1")));
    }

    private static async Task InsertTenantAsync(NpgsqlConnection connection, Guid tenantId)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(connection, """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic', 'pencil2-multischool-synthetic', @database_name, 'vault://synthetic')
            """, command =>
            {
                command.Parameters.AddWithValue("tenant_id", tenantId);
                command.Parameters.AddWithValue("login_code", "DL-" + suffix);
                command.Parameters.AddWithValue("database_name", "school_dl_" + suffix.ToLowerInvariant());
            });
    }

    private static async Task InsertSessionAsync(
        NpgsqlConnection connection, string tokenHash, Guid? assignmentId, long? assignmentVersion)
    {
        await ExecuteAsync(connection, """
            INSERT INTO public.server_sessions
                (token_hash, user_id, user_name, role, allowed_cycles_json, login_generation,
                 created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc, assignment_id, assignment_version)
            VALUES (@token_hash, 1, 'synthetic', 'directeur', '[]', 1, '0', '0', '0', @assignment_id, @assignment_version)
            """, command =>
            {
                command.Parameters.AddWithValue("token_hash", tokenHash);
                command.Parameters.AddWithValue("assignment_id", (object?)assignmentId ?? DBNull.Value);
                command.Parameters.AddWithValue("assignment_version", (object?)assignmentVersion ?? DBNull.Value);
            });
    }

    private static async Task<NpgsqlConnection> OpenConnectionAsync(string connectionString)
    {
        NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return connection;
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
        bool exists = await ScalarBoolAsync(connection,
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
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarStringAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<string>(scalar);
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<long>(scalar);
    }

    private static async Task<Guid> ScalarGuidAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<Guid>(scalar);
    }

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return Assert.IsType<bool>(scalar);
    }

    private static async Task<bool> ScalarIsNullAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        object? scalar = await ExecuteScalarAsync(connection, sql, configure);
        return scalar is null || scalar is DBNull;
    }

    private static async Task<object?> ExecuteScalarAsync(
        NpgsqlConnection connection, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using NpgsqlCommand command = new(sql, connection);
        configure?.Invoke(command);
        return await command.ExecuteScalarAsync();
    }
}
