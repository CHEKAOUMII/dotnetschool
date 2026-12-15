using System.Security.Cryptography;
using Npgsql;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.Fleet;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolOperatorTests
{
    [Fact]
    public async Task ConcurrentProvisioningRejectsCrossSchoolConnectionsInBothDirections()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null) { return; }
        var a = SchoolCommandTests.Example() with { Code = "DEMO-A" };
        var b = SchoolCommandTests.Example() with { Code = "DEMO-B", SchoolCode = "CODE-B" };
        var root = Directory.CreateTempSubdirectory("p2-school-test-");
        var first = Settings(registry, root.FullName);
        var second = Settings(registry, root.FullName);
        WriteBackupEvidence(a, first);
        WriteBackupEvidence(b, second);
        try
        {
            string[] results = await Task.WhenAll(
                SchoolOperator.ExecuteAsync("provision", a, first, CancellationToken.None),
                SchoolOperator.ExecuteAsync("provision", b, second, CancellationToken.None));
            Assert.All(results, status => Assert.Equal("Active", status));
            await AssertDeniedAsync(a, first, b);
            await AssertDeniedAsync(b, second, a);
            var plan = await SchoolFleetOperator.PlanAsync(first, [a, b], CancellationToken.None);
            Assert.True(plan.Succeeded);
            Assert.True(plan.WasDryRun);
            Assert.Equal(2, plan.Schools.Count);
            Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(first.Registry,
                "SELECT count(*) FROM registry.fleet_progress"));
            var store = new SchoolFleetRegistryProgress(first.Registry);
            foreach (var entry in plan.Progress)
            {
                await store.RecordAsync(entry);
            }
            Assert.Equal(plan.Progress.Count, await MigratorPostgresSql.ScalarAsync<long>(first.Registry,
                "SELECT count(*) FROM registry.fleet_progress"));
            string before = await DirectorFingerprintAsync(a, first);
            var next = a with { OperationId = Guid.NewGuid() };
            await SchoolOperator.ExecuteAsync("reissue", next, first, CancellationToken.None);
            string after = await DirectorFingerprintAsync(a, first);
            Assert.NotEqual(before, after);
            await SchoolOperator.ExecuteAsync("reissue", next, first, CancellationToken.None);
            Assert.Equal(after, await DirectorFingerprintAsync(a, first));
            await Assert.ThrowsAsync<Schools.Director.SchoolDirectorProvisioningException>(() =>
                SchoolOperator.ExecuteAsync("reissue", a, first, CancellationToken.None));
            Assert.Equal(after, await DirectorFingerprintAsync(a, first));
        }
        finally
        {
            await CleanAsync(a, first);
            await CleanAsync(b, second);
            root.Delete(true);
        }
    }

    [Fact]
    public async Task MissingBackupEvidenceBlocksActivationThenResumeAfterRepairDoesNotReplaceDirector()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null) { return; }
        var request = SchoolCommandTests.Example() with { Code = "DEMO-A" };
        var root = Directory.CreateTempSubdirectory("p2-school-test-");
        // No backup evidence configured: step 7 (and therefore activation)
        // must fail closed even though every database-side step succeeded.
        var settings = WithBackupEvidence(Settings(registry, root.FullName), null);
        try
        {
            InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SchoolOperator.ExecuteAsync("provision", request, settings, CancellationToken.None));
            Assert.Contains(SchoolReadinessCheckNames.Backup, failure.Message, StringComparison.Ordinal);

            // The tenant stays Provisioning and the failed Verify attempt is
            // recorded; the first directeur from step 6 already exists.
            string tenantIdText = request.TenantId.ToString();
            Assert.Equal("Provisioning", await MigratorPostgresSql.ScalarAsync<string>(settings.Registry,
                $"SELECT status FROM registry.tenants WHERE tenant_id = '{tenantIdText}'"));
            Assert.True(await MigratorPostgresSql.ScalarAsync<long>(settings.Registry,
                $"SELECT count(*) FROM registry.provisioning_steps WHERE tenant_id = '{tenantIdText}' "
                + "AND step_key = 'Verify' AND state = 'Failed'") >= 1);
            string before = await DirectorFingerprintAsync(request, settings);

            // Repair the backup, then resume: activation succeeds and the
            // already-created first directeur is not replaced or duplicated.
            var repaired = WithBackupEvidence(settings, Path.Combine(root.FullName, "backup-evidence"));
            WriteBackupEvidence(request, repaired);
            Assert.Equal("Active", await SchoolOperator.ExecuteAsync(
                "resume", request, repaired, CancellationToken.None));
            Assert.Equal(before, await DirectorFingerprintAsync(request, repaired));
        }
        finally
        {
            await CleanAsync(request, settings);
            root.Delete(true);
        }
    }

    private static async Task AssertDeniedAsync(SchoolManifest source, SchoolEnvironment settings, SchoolManifest target)
    {
        var db = new NpgsqlConnectionStringBuilder(settings.Maintenance)
        {
            Database = target.DatabaseName, Username = source.RuntimeRole, Password = settings.RuntimePassword,
        };
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        var denial = await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denial.SqlState);
    }

    [Fact]
    public async Task O01ConcurrentResumeAfterEveryCheckpointDoesNotReplaceDirector()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null) { return; }
        var request = SchoolCommandTests.Example() with { Code = "DEMO-A" };
        var root = Directory.CreateTempSubdirectory("p2-school-test-");
        var settings = Settings(registry, root.FullName);
        WriteBackupEvidence(request, settings);
        try
        {
            foreach (SchoolProvisioningStep stop in SchoolProvisioningSteps.Ordered)
            {
                await Assert.ThrowsAsync<InterruptedException>(() => SchoolOperator.ExecuteAsync(
                    stop == SchoolProvisioningStep.Reserve ? "provision" : "resume",
                    request, settings, CancellationToken.None,
                    step => { if (step == stop) { throw new InterruptedException(); } }));
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => SchoolOperator.ExecuteAsync(
                "resume", request with { Director = "replacement" }, settings, CancellationToken.None));
            string before = await DirectorFingerprintAsync(request, settings);
            string[] results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
                SchoolOperator.ExecuteAsync("resume", request, settings, CancellationToken.None)));
            Assert.All(results, status => Assert.Equal("Active", status));
            Assert.True(before == await DirectorFingerprintAsync(request, settings));
            Assert.Equal("Suspended", await SchoolOperator.ExecuteAsync("suspend",
                request with { OperationId = Guid.NewGuid() }, settings, CancellationToken.None));
            Assert.Equal("Active", await SchoolOperator.ExecuteAsync("reactivate",
                request with { OperationId = Guid.NewGuid() }, settings, CancellationToken.None));
        }
        finally
        {
            await CleanAsync(request, settings);
            root.Delete(true);
        }
    }

    [Fact]
    public async Task O02UnrelatedDatabaseIsNotModified()
    {
        await using var registry = await MigratorPostgresDatabase.TryCreateAsync();
        if (registry is null) { return; }
        var request = SchoolCommandTests.Example() with { Code = "DEMO-B" };
        var root = Directory.CreateTempSubdirectory("p2-school-test-");
        var settings = Settings(registry, root.FullName);
        WriteBackupEvidence(request, settings);
        await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"CREATE DATABASE {request.DatabaseName}");
        try
        {
            var db = new NpgsqlConnectionStringBuilder(settings.Maintenance) { Database = request.DatabaseName };
            await MigratorPostgresSql.ExecuteAsync(db.ConnectionString, "CREATE TABLE unrelated (id integer)");
            await Assert.ThrowsAnyAsync<Exception>(() =>
                SchoolOperator.ExecuteAsync("provision", request, settings, CancellationToken.None));
            await using var check = new NpgsqlConnection(db.ConnectionString);
            await check.OpenAsync();
            await using var command = check.CreateCommand();
            command.CommandText = """
                SELECT to_regclass('public.unrelated') IS NOT NULL
                    AND to_regclass('public.users') IS NULL
                    AND datdba = (SELECT oid FROM pg_roles WHERE rolname=current_user)
                    AND datacl IS NULL FROM pg_database WHERE datname=current_database()
                """;
            Assert.Equal(true, await command.ExecuteScalarAsync());
        }
        finally
        {
            await CleanAsync(request, settings);
            root.Delete(true);
        }
    }

    private static SchoolEnvironment Settings(MigratorPostgresDatabase registry, string root) => new()
    {
        Registry = registry.ConnectionString,
        Maintenance = new NpgsqlConnectionStringBuilder(registry.ConnectionString) { Database = "postgres" }.ConnectionString,
        RuntimePassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
        Storage = root,
        BackupEvidencePath = Path.Combine(root, "backup-evidence"),
    };

    private static SchoolEnvironment WithBackupEvidence(SchoolEnvironment settings, string? path) => new()
    {
        Registry = settings.Registry,
        Maintenance = settings.Maintenance,
        RuntimePassword = settings.RuntimePassword,
        Storage = settings.Storage,
        BackupEvidencePath = path,
    };

    /// <summary>
    /// Writes the explicit synthetic trial-backup evidence for one manifest
    /// (real archive bytes + sidecar + files manifest, at the compiled schema
    /// head) into the settings' backup-evidence directory.
    /// </summary>
    private static void WriteBackupEvidence(SchoolManifest school, SchoolEnvironment settings)
    {
        string head = SchoolReadinessVerifier.CompiledMigrationIds
            .Order(StringComparer.Ordinal).Last();
        SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
            settings.BackupEvidencePath!, school.TenantId, school.DatabaseName, head);
    }

    private static async Task<string> DirectorFingerprintAsync(SchoolManifest school, SchoolEnvironment settings)
    {
        var db = new NpgsqlConnectionStringBuilder(settings.Maintenance)
        {
            Database = school.DatabaseName, Username = school.RuntimeRole, Password = settings.RuntimePassword,
        };
        await using var check = new NpgsqlConnection(db.ConnectionString);
        await check.OpenAsync();
        await using var command = check.CreateCommand();
        command.CommandText = """
            SELECT md5(to_jsonb(u)::text) FROM users u WHERE role='directeur'
                AND (SELECT count(*) FROM users)=1
                AND (SELECT tenant_id FROM school_identity.identity)=$1
            """;
        command.Parameters.AddWithValue(school.TenantId);
        return Assert.IsType<string>(await command.ExecuteScalarAsync());
    }

    private static async Task CleanAsync(SchoolManifest school, SchoolEnvironment settings)
    {
        // The three identifiers come exclusively from the test's freshly generated GUID.
        await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"DROP DATABASE IF EXISTS {school.DatabaseName}");
        await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"DROP ROLE IF EXISTS {school.RuntimeRole}");
        await MigratorPostgresSql.ExecuteAsync(settings.Maintenance, $"DROP ROLE IF EXISTS {school.OwnerRole}");
    }

    private sealed class InterruptedException : Exception;
}
