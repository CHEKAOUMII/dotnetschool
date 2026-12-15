using Npgsql;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Steps 3-5 + 7 against a throwaway PostgreSQL database, gated exactly like
/// <see cref="PostgresSchemaUpgradeTests"/>: skipped unless
/// <c>PENCIL2_TEST_POSTGRES_CS</c> is set (and honored strictly when
/// <c>PENCIL2_REQUIRE_POSTGRES_TESTS=1</c>). The first-directeur insert below
/// stands in for step 6, which another component owns; identity conflict
/// and config-row behavior are asserted around it.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolSetupPostgresTests
{
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);

    [Fact]
    public async Task FullSetupPathReachesReadinessAfterFirstDirecteur()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenantId = Guid.NewGuid();
        string storageRoot = Path.Combine(
            Path.GetTempPath(), "pencil2-school-setup-pg-" + Guid.NewGuid().ToString("N"));
        string backupEvidenceDir = Path.Combine(
            Path.GetTempPath(), "pencil2-school-setup-pg-backup-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Explicit synthetic trial-backup evidence (same on-disk contract
            // backup.sh publishes) bound to this tenant and destination, at
            // the compiled schema head step 7 requires.
            string compiledHead = SchoolReadinessVerifier.CompiledMigrationIds
                .Order(StringComparer.Ordinal).Last();
            SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
                backupEvidenceDir, tenantId, database.DatabaseName, compiledHead,
                snapshotAtUtc: Clock.GetUtcNow().AddMinutes(-5));
            SchoolSetupPlan plan = new(
                TenantId: tenantId,
                ExpectedDatabaseName: database.DatabaseName,
                ProvisioningConnectionString: database.ConnectionString,
                SchoolName: "Demo School",
                StorageRoot: storageRoot,
                SchoolOfficialCode: "DEMO-001",
                SchoolYear: "2026/2027",
                TenantKind: "Production",
                BackupEvidencePath: backupEvidenceDir);
            SchoolSetupService service = new(clock: Clock);

            SchoolProvisioningReport provisioned = await service.RunStepsThroughReferencesAsync(plan);
            Assert.True(provisioned.Succeeded, string.Join("; ", provisioned.Errors));
            Assert.NotNull(provisioned.Schema);
            Assert.True(provisioned.Schema!.DatabaseVerified);
            Assert.True(provisioned.Schema.DryRunGatePassed);
            Assert.NotNull(provisioned.Ownership);
            Assert.Equal(SchoolTenantIdentityOutcome.Inserted, provisioned.Ownership!.Identity.Outcome);
            Assert.Equal(3, provisioned.Ownership.DirectoriesEnsured.Count);
            Assert.False(provisioned.Ownership.GrantsSupplied);
            Assert.NotNull(provisioned.References);
            Assert.True(provisioned.References!.YearCreated);
            Assert.True(provisioned.References.ConfigStateInserted == true);
            Assert.Equal(1L, provisioned.References.ConfigStateVersion!.Value);

            Assert.Equal(tenantId, await ReadTenantIdentityAsync(database.ConnectionString));

            // Step 7 before step 6: only the directeur check may fail.
            SchoolReadinessReport beforeDirecteur = await service.VerifyReadinessStepAsync(plan);
            Assert.False(beforeDirecteur.Passed);
            SchoolReadinessCheck directeurCheck = Assert.Single(
                beforeDirecteur.Checks, check => check.Name == SchoolReadinessCheckNames.FirstDirecteur);
            Assert.False(directeurCheck.Passed);
            Assert.All(
                beforeDirecteur.Checks.Where(check => check.Name != SchoolReadinessCheckNames.FirstDirecteur),
                check => Assert.True(check.Passed, $"{check.Name}: {check.Detail}"));

            // Stand-in for the step-6 first-directeur component.
            await ExecuteAsync(
                database.ConnectionString,
                """
                INSERT INTO public.users
                    (name, full_name, email, role, password_hash, disabled, must_change_password, revision, created_at)
                VALUES
                    ('directeur', 'Directeur', NULL, 'directeur', 'synthetic-hash', FALSE, TRUE, 0, '2026-09-15T00:00:00.000Z');
                """);

            SchoolReadinessReport ready = await service.VerifyReadinessStepAsync(plan);
            Assert.True(ready.Passed, string.Join("; ", ready.Errors));
            SchoolReadinessCheck backupCheck = Assert.Single(
                ready.Checks, check => check.Name == SchoolReadinessCheckNames.Backup);
            Assert.True(backupCheck.Passed);

            // Without configured evidence the backup check fails closed while
            // every database check still passes: activation stays blocked
            // until a trial backup of this tenant succeeds.
            SchoolReadinessReport withoutEvidence =
                await service.VerifyReadinessStepAsync(plan with { BackupEvidencePath = null });
            Assert.False(withoutEvidence.Passed);
            SchoolReadinessCheck missingBackup = Assert.Single(
                withoutEvidence.Checks, check => check.Name == SchoolReadinessCheckNames.Backup);
            Assert.False(missingBackup.Passed);
            Assert.All(
                withoutEvidence.Checks.Where(check => check.Name != SchoolReadinessCheckNames.Backup),
                check => Assert.True(check.Passed, $"{check.Name}: {check.Detail}"));

            // Evidence bound to another tenant is not this tenant's backup.
            string foreignEvidenceDir = Path.Combine(
                Path.GetTempPath(), "pencil2-school-setup-pg-foreign-" + Guid.NewGuid().ToString("N"));
            try
            {
                SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
                    foreignEvidenceDir, Guid.NewGuid(), database.DatabaseName, compiledHead,
                    snapshotAtUtc: Clock.GetUtcNow().AddMinutes(-5));
                SchoolReadinessReport foreign =
                    await service.VerifyReadinessStepAsync(plan with { BackupEvidencePath = foreignEvidenceDir });
                Assert.False(foreign.Passed);
                Assert.False(Assert.Single(
                    foreign.Checks, check => check.Name == SchoolReadinessCheckNames.Backup).Passed);
            }
            finally
            {
                if (Directory.Exists(foreignEvidenceDir))
                {
                    Directory.Delete(foreignEvidenceDir, recursive: true);
                }
            }

            // Resume: identity already present, config row preserved, schema at head.
            SchoolTenantIdentityResult resume = await SchoolTenantIdentity.EnsureAsync(
                database.ConnectionString, tenantId, database.DatabaseName);
            Assert.True(resume.Succeeded);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, resume.Outcome);

            SchoolConfigStateResult configAgain = await SchoolTenantIdentity.EnsureConfigStateAsync(
                database.ConnectionString, Clock);
            Assert.True(configAgain.Succeeded);
            Assert.False(configAgain.Inserted);
            Assert.Equal(1L, configAgain.Version);

            // Foreign ownership is refused and never overwritten.
            SchoolTenantIdentityResult conflict = await SchoolTenantIdentity.EnsureAsync(
                database.ConnectionString, Guid.NewGuid(), database.DatabaseName);
            Assert.False(conflict.Succeeded);
            Assert.Equal(SchoolTenantIdentityOutcome.Conflict, conflict.Outcome);
            Assert.Equal(tenantId, await ReadTenantIdentityAsync(database.ConnectionString));

            // A misdirected destination is refused before any identity read.
            SchoolTenantIdentityResult mismatch = await SchoolTenantIdentity.EnsureAsync(
                database.ConnectionString, tenantId, "pencil2_some_other_database");
            Assert.False(mismatch.Succeeded);
            Assert.Equal(SchoolTenantIdentityOutcome.DatabaseMismatch, mismatch.Outcome);
        }
        finally
        {
            if (Directory.Exists(storageRoot))
            {
                Directory.Delete(storageRoot, recursive: true);
            }

            if (Directory.Exists(backupEvidenceDir))
            {
                Directory.Delete(backupEvidenceDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SchemaStepIsResumableAndReportsAppliedMigrationsOnce()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        string storageRoot = Path.Combine(
            Path.GetTempPath(), "pencil2-school-setup-pg-" + Guid.NewGuid().ToString("N"));
        try
        {
            SchoolSetupPlan plan = new(
                TenantId: Guid.NewGuid(),
                ExpectedDatabaseName: database.DatabaseName,
                ProvisioningConnectionString: database.ConnectionString,
                SchoolName: "Demo School",
                StorageRoot: storageRoot,
                SchoolOfficialCode: "DEMO-001",
                SchoolYear: "2026/2027",
                TenantKind: "Production");
            SchoolSetupService service = new(clock: Clock);

            SchoolSchemaStepResult first = await service.ApplySchemaStepAsync(plan);
            Assert.True(first.Succeeded, string.Join("; ", first.Errors));
            Assert.True(first.DatabaseVerified);
            Assert.True(first.DryRunGatePassed);
            Assert.NotEmpty(first.AppliedThisRunMigrationIds);
            Assert.Equal(first.AppliedThisRunMigrationIds.Count, first.AppliedThisRunMigrationIds.Distinct().Count());

            SchoolSchemaStepResult second = await service.ApplySchemaStepAsync(plan);
            Assert.True(second.Succeeded, string.Join("; ", second.Errors));
            Assert.Empty(second.AppliedThisRunMigrationIds);
            Assert.Equal(first.ExpectedHeadMigrationId, second.ExpectedHeadMigrationId);

            // A plan pointing at a different physical database is refused
            // before the applicator is ever invoked.
            SchoolSetupPlan wrongDestination = plan with { ExpectedDatabaseName = "pencil2_wrong_destination" };
            SchoolSchemaStepResult refused = await service.ApplySchemaStepAsync(wrongDestination);
            Assert.False(refused.Succeeded);
            Assert.False(refused.DatabaseVerified);
            Assert.False(refused.DryRunGatePassed);
            Assert.Contains(
                refused.Errors,
                error => error.Contains(SchoolSetupErrorCodes.DatabaseMismatch, StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(storageRoot))
            {
                Directory.Delete(storageRoot, recursive: true);
            }
        }
    }

    private static async Task<Guid> ReadTenantIdentityAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT tenant_id FROM school_identity.identity;";
        object? value = await command.ExecuteScalarAsync();
        return (Guid)value!;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
