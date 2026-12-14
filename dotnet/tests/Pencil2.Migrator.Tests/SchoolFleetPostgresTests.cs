using Pencil2.Migrator.Schools.Fleet;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic PostgreSQL 19 fleet exercises (spec §3.3, O03, O09). Each test creates its own throwaway
/// databases through the same harness as <see cref="PostgresSchemaUpgradeTests"/> and returns silently
/// when no test PostgreSQL is configured; the orchestrator enables it with PENCIL2_TEST_POSTGRES_CS.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolFleetPostgresTests
{
    private static async Task StampAsync(MigratorPostgresDatabase database, Guid tenant)
    {
        await MigratorPostgresSql.ExecuteAsync(database.ConnectionString,
            $"INSERT INTO school_identity.identity (tenant_id) VALUES ('{tenant:D}')");
    }

    [Fact]
    public async Task O09TwoCompatibleSchemasServeAndFleetMigratesOldToHead()
    {
        await using MigratorPostgresDatabase? oldDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (oldDatabase is null)
        {
            return;
        }

        await using MigratorPostgresDatabase? newDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (newDatabase is null)
        {
            return;
        }

        IReadOnlyList<string> known = DesignTimeMigrations.Load().MigrationIds;
        string previousId = known[^2];
        string headId = known[^1];
        await MigratorPostgresSql.MigrateToAsync(oldDatabase.ConnectionString, previousId);
        await MigratorPostgresSql.MigrateToAsync(newDatabase.ConnectionString, headId);

        Guid oldTenant = Guid.NewGuid();
        Guid newTenant = Guid.NewGuid();
        await StampAsync(oldDatabase, oldTenant);
        await StampAsync(newDatabase, newTenant);
        var wrong = new SchoolFleetTarget(newTenant, "synthetic-cluster", oldDatabase.DatabaseName, oldDatabase.ConnectionString);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PostgresSchoolFleetMigrator().ApplyAsync(wrong));
        SchoolFleetTarget[] targets =
        [
            new SchoolFleetTarget(oldTenant, "synthetic-cluster", oldDatabase.DatabaseName, oldDatabase.ConnectionString),
            new SchoolFleetTarget(newTenant, "synthetic-cluster", newDatabase.DatabaseName, newDatabase.ConnectionString),
        ];
        SchoolFleetInMemoryProgressStore store = new();
        SchoolFleetRunOptions options = new(
            RunId: Guid.NewGuid(),
            Targets: targets,
            Compatibility: SchoolFleetCompatibilityFactory.ForCurrentBuild(previousId),
            BatchSize: 10,
            PilotFirst: false,
            RestorePointVerifier: new SchoolFleetSyntheticRestorePointVerifier(),
            ProgressStore: store,
            Migrator: new PostgresSchoolFleetMigrator());

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.True(run.Succeeded, DescribeFailures(run));
        SchoolFleetSchoolResult oldResult = Assert.Single(run.Schools, school => school.TenantId == oldTenant);
        SchoolFleetSchoolResult newResult = Assert.Single(run.Schools, school => school.TenantId == newTenant);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, oldResult.Outcome);
        Assert.Equal([headId], oldResult.AppliedThisRunMigrationIds);
        Assert.Equal(previousId, oldResult.ActualHeadBefore);
        Assert.Equal(headId, oldResult.ActualHeadAfter);
        Assert.Equal(SchoolFleetOutcomeKind.AlreadyCurrent, newResult.Outcome);
        Assert.Empty(newResult.AppliedThisRunMigrationIds);
        Assert.Equal(known, await MigratorPostgresSql.HistoryAsync(oldDatabase.ConnectionString));
        Assert.Equal(known, await MigratorPostgresSql.HistoryAsync(newDatabase.ConnectionString));

        // The old schema was probed before applying and the expanded schema after; probes roll back.
        Assert.Equal(2, store.Entries.Count(
            entry => entry.TenantId == oldTenant && entry.Step == SchoolFleetStep.Probing));
        Assert.Contains(
            store.Entries,
            entry => entry.TenantId == oldTenant
                && entry.Step == SchoolFleetStep.BackupVerified
                && entry.Detail is not null);
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            oldDatabase.ConnectionString,
            "SELECT count(*) FROM cycles WHERE code LIKE 'fleetprobe%';"));
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            newDatabase.ConnectionString,
            "SELECT count(*) FROM cycles WHERE code LIKE 'fleetprobe%';"));
    }

    [Fact]
    public async Task O03DriftBlocksFleetThenResumeAfterRepairCompletesOnlyMissingSteps()
    {
        await using MigratorPostgresDatabase? driftDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (driftDatabase is null)
        {
            return;
        }

        await using MigratorPostgresDatabase? healthyDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (healthyDatabase is null)
        {
            return;
        }

        IReadOnlyList<string> known = DesignTimeMigrations.Load().MigrationIds;
        string previousId = known[^2];
        string headId = known[^1];
        await MigratorPostgresSql.MigrateToAsync(driftDatabase.ConnectionString, previousId);
        await MigratorPostgresSql.MigrateToAsync(healthyDatabase.ConnectionString, previousId);
        await MigratorPostgresSql.ExecuteAsync(
            driftDatabase.ConnectionString,
            """DROP INDEX public."IX_cycles_is_active_sort_order";""");

        Guid driftTenant = Guid.NewGuid();
        Guid healthyTenant = Guid.NewGuid();
        await StampAsync(driftDatabase, driftTenant);
        await StampAsync(healthyDatabase, healthyTenant);
        SchoolFleetTarget[] targets =
        [
            new SchoolFleetTarget(driftTenant, "synthetic-cluster", driftDatabase.DatabaseName, driftDatabase.ConnectionString),
            new SchoolFleetTarget(healthyTenant, "synthetic-cluster", healthyDatabase.DatabaseName, healthyDatabase.ConnectionString),
        ];
        SchoolFleetInMemoryProgressStore store = new();
        Guid runId = Guid.NewGuid();
        SchoolFleetRunOptions options = new(
            RunId: runId,
            Targets: targets,
            Compatibility: SchoolFleetCompatibilityFactory.ForCurrentBuild(previousId),
            BatchSize: 10,
            PilotFirst: false,
            RestorePointVerifier: new SchoolFleetSyntheticRestorePointVerifier(),
            ProgressStore: store,
            Migrator: new PostgresSchoolFleetMigrator());

        // The drifted school comes first: it is blocked without any write, and the healthy school is not started.
        SchoolFleetRunResult first = await SchoolFleetMigrationRunner.RunAsync(options);
        Assert.False(first.Succeeded);
        SchoolFleetSchoolResult driftFirst = Assert.Single(first.Schools, school => school.TenantId == driftTenant);
        SchoolFleetSchoolResult healthyFirst = Assert.Single(first.Schools, school => school.TenantId == healthyTenant);
        Assert.Equal(SchoolFleetOutcomeKind.Blocked, driftFirst.Outcome);
        Assert.Equal(SchoolFleetFailureCodes.Drift, driftFirst.FailureCode);
        Assert.Equal(SchoolFleetOutcomeKind.Pending, healthyFirst.Outcome);
        Assert.Equal(driftFirst.FailureCode, first.StopReasonCode);
        Assert.Equal(previousId, (await MigratorPostgresSql.HistoryAsync(driftDatabase.ConnectionString))[^1]);
        Assert.Equal(previousId, (await MigratorPostgresSql.HistoryAsync(healthyDatabase.ConnectionString))[^1]);
        Assert.DoesNotContain(
            await MigratorPostgresSql.HistoryAsync(healthyDatabase.ConnectionString),
            id => string.Equals(id, headId, StringComparison.Ordinal));

        // Repair the drift and resume with the same run identity: both schools apply only the missing head.
        await MigratorPostgresSql.ExecuteAsync(
            driftDatabase.ConnectionString,
            """CREATE INDEX "IX_cycles_is_active_sort_order" ON public.cycles (is_active, sort_order);""");

        SchoolFleetRunResult resumed = await SchoolFleetMigrationRunner.ResumeAsync(options);
        Assert.True(resumed.Succeeded, DescribeFailures(resumed));
        SchoolFleetSchoolResult driftResumed = Assert.Single(resumed.Schools, school => school.TenantId == driftTenant);
        SchoolFleetSchoolResult healthyResumed = Assert.Single(resumed.Schools, school => school.TenantId == healthyTenant);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, driftResumed.Outcome);
        Assert.Equal([headId], driftResumed.AppliedThisRunMigrationIds);
        Assert.Equal(SchoolFleetOutcomeKind.Migrated, healthyResumed.Outcome);
        Assert.Equal([headId], healthyResumed.AppliedThisRunMigrationIds);
        Assert.Equal(known, await MigratorPostgresSql.HistoryAsync(driftDatabase.ConnectionString));
        Assert.Equal(known, await MigratorPostgresSql.HistoryAsync(healthyDatabase.ConnectionString));
        Assert.Contains(
            store.Entries,
            entry => entry.TenantId == driftTenant && entry.Step == SchoolFleetStep.Blocked
                && entry.FailureCode == SchoolFleetFailureCodes.Drift);
        Assert.Contains(
            store.Entries,
            entry => entry.TenantId == driftTenant && entry.Step == SchoolFleetStep.AppliedActual
                && entry.ActualHeadMigrationId == headId);
    }

    [Fact]
    public async Task UnknownNewerHistoryIsBlockedWithoutWrites()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        IReadOnlyList<string> known = DesignTimeMigrations.Load().MigrationIds;
        string baselineId = known[0];
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        await MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ('20990101000000_9999_NotInThisBuild', '10.0.15');
            """);
        long cyclesBefore = await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM cycles;");

        Guid tenant = Guid.NewGuid();
        SchoolFleetRunOptions options = new(
            RunId: Guid.NewGuid(),
            Targets: [new SchoolFleetTarget(tenant, "synthetic-cluster", database.DatabaseName, database.ConnectionString)],
            Compatibility: SchoolFleetCompatibilityFactory.ForCurrentBuild(),
            RestorePointVerifier: new SchoolFleetSyntheticRestorePointVerifier(),
            Migrator: new PostgresSchoolFleetMigrator());

        SchoolFleetRunResult run = await SchoolFleetMigrationRunner.RunAsync(options);

        Assert.False(run.Succeeded);
        SchoolFleetSchoolResult result = Assert.Single(run.Schools);
        Assert.Equal(SchoolFleetOutcomeKind.Blocked, result.Outcome);
        Assert.Equal(SchoolFleetFailureCodes.UnknownHistory, result.FailureCode);
        Assert.Empty(result.AppliedThisRunMigrationIds);
        IReadOnlyList<string> history = await MigratorPostgresSql.HistoryAsync(database.ConnectionString);
        Assert.Equal(2, history.Count);
        Assert.Contains("20990101000000_9999_NotInThisBuild", history);
        Assert.Equal(cyclesBefore, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM cycles;"));
    }

    private static string DescribeFailures(SchoolFleetRunResult run)
    {
        List<string> parts = [];
        foreach (SchoolFleetSchoolResult school in run.Schools)
        {
            if (school.Errors.Count > 0)
            {
                parts.Add(string.Join("; ", school.Errors));
            }
        }

        return parts.Count == 0 ? "Fleet run did not succeed." : string.Join(" | ", parts);
    }

    private sealed class SchoolFleetSyntheticRestorePointVerifier : ISchoolFleetRestorePointVerifier
    {
        public Task<SchoolFleetRestorePointResult> VerifyAsync(
            SchoolFleetTarget target,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new SchoolFleetRestorePointResult(
                true,
                "synthetic-restore-" + target.TenantId.ToString("N"),
                null));
        }
    }
}
