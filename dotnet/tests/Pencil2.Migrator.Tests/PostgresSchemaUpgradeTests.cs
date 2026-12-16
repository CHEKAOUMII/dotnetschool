using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Migrator;
using Xunit;

namespace Pencil2.Migrator.Tests;

[Collection("Pencil2MigratorPostgres")]
public sealed class PostgresSchemaUpgradeTests
{
    [Fact]
    public async Task PublisherPreflightLeaves0011PendingUntilSeparateSchoolUpgrade()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        const string previous = "20261214140000_0010_TemporaryPasswordExpiry";
        const string binding = "20261215100000_0011_DirectorLicenseSessionBinding";
        string cs = database.ConnectionString;
        await MigratorPostgresSql.MigrateToAsync(cs, previous);
        await MigratorPostgresSql.ExecuteAsync(cs, """
            INSERT INTO users (name, full_name, role, password_hash, disabled, must_change_password, revision, created_at)
            VALUES ('publisher.probe', 'Publisher Probe', 'directeur', 'synthetic', FALSE, FALSE, 1, '2026-12-15T00:00:00Z');
            INSERT INTO server_sessions (token_hash, user_id, user_name, role, allowed_cycles_json, login_generation,
                created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc)
            SELECT 'publisher-session', id, name, role, '[]', 1, '0', '0', '0' FROM users WHERE name='publisher.probe';
            """);
        string readOnly = new NpgsqlConnectionStringBuilder(cs)
        {
            Options = "-c default_transaction_read_only=on",
        }.ConnectionString;
        SchemaApplyResult check = await PostgresSchemaApplicator.ApplyAsync(readOnly, dryRun: true);
        Assert.True(check.Succeeded, string.Join("; ", check.Errors));
        Assert.True(check.WasDryRun);
        Assert.Equal(0, check.MigrationsApplied);
        Assert.Equal(binding, check.PendingMigrationIds[0]);
        Assert.Equal(previous, (await MigratorPostgresSql.HistoryAsync(cs))[^1]);

        SchemaApplyResult upgrade = await PostgresSchemaApplicator.ApplyAsync(cs, dryRun: false);
        Assert.True(upgrade.Succeeded, string.Join("; ", upgrade.Errors));
        Assert.Equal(check.PendingMigrationIds, upgrade.AppliedThisRunMigrationIds);
        SchemaApplyResult ready = await PostgresSchemaApplicator.ApplyAsync(readOnly, dryRun: true);
        Assert.True(ready.Succeeded, string.Join("; ", ready.Errors));
        Assert.Empty(ready.PendingMigrationIds);
        Assert.True(await MigratorPostgresSql.ScalarAsync<bool>(cs, """
            SELECT count(*)=1 FROM users u JOIN server_sessions s ON s.user_id=u.id
            WHERE u.name='publisher.probe' AND u.role='directeur' AND NOT u.disabled AND u.revision=1
              AND NOT u.is_personally_managed_director AND u.director_account_id IS NULL
              AND s.token_hash='publisher-session' AND s.assignment_id IS NULL AND s.assignment_version IS NULL
              AND NOT EXISTS (SELECT 1 FROM office_binding_suspensions);
            """));
    }

    [Fact]
    public async Task EmptyDatabaseApplySchemaReachesHeadAndKeepsOperationalRow()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        await MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """
            CREATE TABLE server_config_state (id integer PRIMARY KEY, version bigint NOT NULL, updated_at_utc text NOT NULL);
            INSERT INTO server_config_state VALUES (1, 72, '2026-01-01T00:00:00.000Z');
            """);

        SchemaApplyResult applied = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(applied.Succeeded, string.Join("; ", applied.Errors));
        Assert.False(applied.WasDryRun);
        Assert.Empty(applied.PendingMigrationIds);
        Assert.Contains(applied.AppliedMigrationIds, id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        Assert.Contains(applied.AppliedMigrationIds, id => id.EndsWith("_0002_GradeRecordConcurrencyToken", StringComparison.Ordinal));
        Assert.Equal(applied.AppliedMigrationIds.Count, applied.MigrationsApplied);
        Assert.True(applied.ChangedObjectCount > 0);
        Assert.Equal(applied.ExpectedHeadMigrationId, applied.AppliedMigrationIds[^1]);
        Assert.Equal(72L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT version FROM server_config_state WHERE id = 1;"));

        string sequences = await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString);
        SchemaApplyResult repeat = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(repeat.Succeeded, string.Join("; ", repeat.Errors));
        Assert.Equal(0, repeat.MigrationsApplied);
        Assert.Empty(repeat.PendingMigrationIds);
        Assert.Empty(repeat.AppliedThisRunMigrationIds);
        Assert.Equal(sequences, await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString));
        Assert.Equal(72L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT version FROM server_config_state WHERE id = 1;"));
    }

    [Fact]
    public async Task PopulatedBaselineUpgradesWithoutChangingGradeUndoLinks()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchemaOperationSet known = DesignTimeMigrations.Load();
        string baselineId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        string concurrencyId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0002_GradeRecordConcurrencyToken", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        await AssertEveryModelTableExistsAsync(database.ConnectionString);
        await MigratorPostgresSql.SeedGradeUndoAsync(database.ConnectionString);
        string beforeData = await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString);
        string beforeSequences = await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString);

        SchemaApplyResult dryRun = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: true);
        Assert.True(dryRun.Succeeded, string.Join("; ", dryRun.Errors));
        Assert.True(dryRun.WasDryRun);
        Assert.Equal(0, dryRun.MigrationsApplied);
        Assert.Contains(concurrencyId, dryRun.PendingMigrationIds);
        Assert.Equal(baselineId, Assert.Single(await MigratorPostgresSql.HistoryAsync(database.ConnectionString)));
        Assert.Equal(beforeData, await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString));

        SchemaApplyResult upgraded = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(upgraded.Succeeded, string.Join("; ", upgraded.Errors));
        Assert.Equal(known.MigrationIds, upgraded.AppliedMigrationIds);
        Assert.Contains(concurrencyId, upgraded.AppliedThisRunMigrationIds);
        Assert.DoesNotContain(baselineId, upgraded.AppliedThisRunMigrationIds);
        Assert.Equal(beforeData, await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString));
        Assert.Equal(beforeSequences, await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString));
        Assert.Equal(72L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT version FROM server_config_state WHERE id = 1;"));
        if (upgraded.ExpectedHeadMigrationId == concurrencyId)
        {
            Assert.Equal([concurrencyId], upgraded.AppliedThisRunMigrationIds);
            Assert.Equal(0, upgraded.ChangedObjectCount);
        }

        SchemaApplyResult repeat = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(repeat.Succeeded, string.Join("; ", repeat.Errors));
        Assert.Equal(0, repeat.MigrationsApplied);
        Assert.Empty(repeat.PendingMigrationIds);
        Assert.Equal(beforeData, await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString));
        Assert.Equal(beforeSequences, await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString));
    }

    [Fact]
    public async Task InterruptedSchemaUpgradeRetriesWithoutChangingGradeUndoLinks()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchemaOperationSet known = DesignTimeMigrations.Load();
        string baselineId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        await MigratorPostgresSql.SeedGradeUndoAsync(database.ConnectionString);
        string beforeData = await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString);
        string beforeSequences = await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString);
        await MigratorPostgresSql.InstallHistoryInterruptAsync(database.ConnectionString, baselineId);

        SchemaApplyResult interrupted = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.False(interrupted.Succeeded);
        Assert.Equal(0, interrupted.MigrationsApplied);
        Assert.Equal(baselineId, Assert.Single(interrupted.AppliedMigrationIds));
        Assert.Equal(known.MigrationIds.Skip(1), interrupted.PendingMigrationIds);
        Assert.Equal(known.MigrationIds[^1], interrupted.ExpectedHeadMigrationId);
        Assert.Equal(baselineId, Assert.Single(await MigratorPostgresSql.HistoryAsync(database.ConnectionString)));
        Assert.Equal(beforeData, await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString));
        Assert.Equal(beforeSequences, await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString));

        await MigratorPostgresSql.RemoveHistoryInterruptAsync(database.ConnectionString);
        SchemaApplyResult retried = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(retried.Succeeded, string.Join("; ", retried.Errors));
        Assert.Equal(known.MigrationIds, retried.AppliedMigrationIds);
        Assert.Empty(retried.PendingMigrationIds);
        Assert.Equal(beforeData, await MigratorPostgresSql.GradeUndoFingerprintAsync(database.ConnectionString));
        Assert.Equal(beforeSequences, await MigratorPostgresSql.SequenceFingerprintAsync(database.ConnectionString));
    }

    [Fact]
    public async Task UnknownNewerMigrationHistoryIsRefused()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        string baselineId = Assert.Single(
            DesignTimeMigrations.Load().MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        await MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """
            INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('collegial', 'college', 1, TRUE, '2026-01-15T08:00:00.000Z', '2026-01-15T08:00:00.000Z');
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ('20990101000000_9999_NotInThisBuild', '10.0.15');
            """);
        long cyclesBefore = await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM cycles;");

        SchemaApplyResult refused = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.False(refused.Succeeded);
        Assert.Equal(0, refused.MigrationsApplied);
        Assert.Contains(refused.Errors, error => error.Contains("20990101000000_9999_NotInThisBuild", StringComparison.Ordinal));
        Assert.Contains("20990101000000_9999_NotInThisBuild", await MigratorPostgresSql.HistoryAsync(database.ConnectionString));
        Assert.DoesNotContain(
            await MigratorPostgresSql.HistoryAsync(database.ConnectionString),
            id => id.EndsWith("_0002_GradeRecordConcurrencyToken", StringComparison.Ordinal));
        Assert.Equal(cyclesBefore, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM cycles;"));
    }

    [Fact]
    public async Task PopulatedSchemaWithoutMigrationHistoryIsRefused()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        await using (Pencil2DbContext context = PostgresMigrationContext.Create(database.ConnectionString))
        {
            await context.Database.EnsureCreatedAsync();
        }

        await MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """
            INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('collegial', 'college', 1, TRUE, '2026-01-15T08:00:00.000Z', '2026-01-15T08:00:00.000Z');
            """);

        SchemaApplyResult refused = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: true);
        Assert.False(refused.Succeeded);
        Assert.True(refused.WasDryRun);
        Assert.Contains(refused.Errors, error => error.Contains("will not guess a version", StringComparison.Ordinal));
        Assert.False(await MigratorPostgresSql.HistoryTableExistsAsync(database.ConnectionString));
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM cycles;"));
    }

    [Fact]
    public async Task MissingRequiredIndexIsRefusedAsDrift()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        string baselineId = Assert.Single(
            DesignTimeMigrations.Load().MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        await MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """DROP INDEX public."IX_cycles_is_active_sort_order";""");

        SchemaApplyResult refused = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.False(refused.Succeeded);
        Assert.Equal(0, refused.MigrationsApplied);
        Assert.Contains(
            refused.Errors,
            error => error.Contains("IX_cycles_is_active_sort_order", StringComparison.Ordinal));
        Assert.Equal(baselineId, Assert.Single(await MigratorPostgresSql.HistoryAsync(database.ConnectionString)));
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*)
            FROM pg_indexes
            WHERE schemaname = 'public'
              AND indexname = 'IX_cycles_is_active_sort_order';
            """));
    }

    [Fact]
    public async Task AtHeadDetectsDisabledCodeTriggerAndMissingOperationalColumn()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchemaApplyResult installed = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(installed.Succeeded, string.Join("; ", installed.Errors));
        await MigratorPostgresSql.ExecuteAsync(database.ConnectionString, """
            ALTER TABLE public.grades DISABLE TRIGGER grade_code_revision;
            ALTER TABLE public.server_sessions DROP COLUMN email;
            """);

        SchemaApplyResult refused = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: true);
        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Errors, error => error.Contains("grade_code_revision", StringComparison.Ordinal));
        Assert.Contains(refused.Errors, error => error.Contains("server_sessions.email", StringComparison.Ordinal));
        Assert.Equal(0, refused.MigrationsApplied);
    }

    [Fact]
    public async Task ApplyMigrationsUpgradesSchemaWhenEveryTableAlreadyExists()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        string baselineId = Assert.Single(
            DesignTimeMigrations.Load().MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        await AssertEveryModelTableExistsAsync(database.ConnectionString);
        string sqlitePath = await MigratorPostgresSql.CreateSqliteSourceAsync();
        try
        {
            MigrationExecutionResult result = await new SqliteToPostgresMigrator().MigrateAsync(new MigrationOptions(
                SqlitePath: sqlitePath,
                SqlitePassphrase: null,
                PostgresConnectionString: database.ConnectionString,
                DryRun: false,
                TruncateTarget: false,
                BatchSize: 100,
                ApplyMigrations: true));

            Assert.True(result.Succeeded, string.Join("; ", result.Errors));
            Assert.False(result.WasDryRun);
            Assert.Contains(
                await MigratorPostgresSql.HistoryAsync(database.ConnectionString),
                id => id.EndsWith("_0002_GradeRecordConcurrencyToken", StringComparison.Ordinal));
            Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
                database.ConnectionString,
                "SELECT count(*) FROM cycles;"));
        }
        finally
        {
            MigratorPostgresSql.DeleteSqlite(sqlitePath);
        }
    }

    [Fact]
    public async Task DryRunTransferDoesNotApplyPendingMigrations()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        string baselineId = Assert.Single(
            DesignTimeMigrations.Load().MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, baselineId);
        string sqlitePath = await MigratorPostgresSql.CreateSqliteSourceAsync();
        try
        {
            MigrationExecutionResult result = await new SqliteToPostgresMigrator().MigrateAsync(new MigrationOptions(
                SqlitePath: sqlitePath,
                SqlitePassphrase: null,
                PostgresConnectionString: database.ConnectionString,
                DryRun: true,
                TruncateTarget: false,
                BatchSize: 100,
                ApplyMigrations: true));

            // A dry run cannot add the 0007 columns to the baseline target.
            // Report the mismatch rather than silently discarding account data.
            Assert.False(result.Succeeded);
            string error = Assert.Single(result.Errors);
            Assert.Contains("Schema mismatch in table 'users'", error);
            Assert.Contains("full_name", error);
            Assert.Contains("revision", error);
            Assert.True(result.WasDryRun);
            Assert.Equal(0, result.SequencesSynchronized);
            Assert.Equal(baselineId, Assert.Single(await MigratorPostgresSql.HistoryAsync(database.ConnectionString)));
            Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
                database.ConnectionString,
                "SELECT count(*) FROM cycles;"));
        }
        finally
        {
            MigratorPostgresSql.DeleteSqlite(sqlitePath);
        }
    }

    [Fact]
    public async Task FourRolesUpgradeFrom0006MapsEveryLegacyRoleAndInvalidatesSessions()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchemaOperationSet known = DesignTimeMigrations.Load();
        string operationalId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0006_ServerOperationalSchema", StringComparison.Ordinal));
        string fourRolesId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0007_FourSchoolRoles", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, operationalId);
        await MigratorPostgresSql.SeedFourRoleLegacyUsersAsync(database.ConnectionString);
        string usersBefore = await MigratorPostgresSql.UsersFingerprintAsync(database.ConnectionString);
        IReadOnlyList<string> historyBefore = await MigratorPostgresSql.HistoryAsync(database.ConnectionString);

        AccountPreflightResult preflight = await AccountPreflight.RunAsync(database.ConnectionString);
        Assert.True(preflight.Passed, string.Join("; ", preflight.Problems));
        Assert.Equal(13, preflight.TotalUsers);
        Assert.Equal(1, preflight.UsersByCurrentRole["staff"]);
        Assert.Equal(1, preflight.UsersByCurrentRole["internal-guardian"]);
        Assert.Equal(1, preflight.UsersByCurrentRole["teacher"]);
        Assert.Equal(4, preflight.ResultingActiveDirecteurs);
        Assert.Equal(3, preflight.RetiredPlaceholderUsers);
        Assert.Equal(1, preflight.ServerSessionRows);
        Assert.Equal(2, preflight.PageRoleAccessRows);
        Assert.Equal(usersBefore, await MigratorPostgresSql.UsersFingerprintAsync(database.ConnectionString));
        Assert.Equal(historyBefore, await MigratorPostgresSql.HistoryAsync(database.ConnectionString));

        SchemaApplyResult upgraded = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(upgraded.Succeeded, string.Join("; ", upgraded.Errors));
        Assert.Equal(known.MigrationIds.SkipWhile(id => id != fourRolesId), upgraded.AppliedThisRunMigrationIds);
        Assert.Equal(known.MigrationIds[^1], upgraded.ExpectedHeadMigrationId);
        Assert.True(upgraded.ChangedObjectCount > 0);

        static async Task AssertRoleAsync(string cs, long id, string role, bool disabled)
        {
            Assert.Equal(role, await MigratorPostgresSql.ScalarAsync<string>(cs, $"SELECT role FROM users WHERE id = {id};"));
            Assert.Equal(disabled, await MigratorPostgresSql.ScalarAsync<bool>(cs, $"SELECT disabled FROM users WHERE id = {id};"));
        }

        await AssertRoleAsync(database.ConnectionString, 101, "directeur", false);
        await AssertRoleAsync(database.ConnectionString, 102, "directeur", true);
        await AssertRoleAsync(database.ConnectionString, 103, "directeur", false);
        await AssertRoleAsync(database.ConnectionString, 104, "directeur", false);
        await AssertRoleAsync(database.ConnectionString, 105, "censeur", true);
        await AssertRoleAsync(database.ConnectionString, 106, "surveillant", false);
        await AssertRoleAsync(database.ConnectionString, 107, "surveillant", false);
        await AssertRoleAsync(database.ConnectionString, 108, "specialiste", false);
        await AssertRoleAsync(database.ConnectionString, 109, "specialiste", true);
        await AssertRoleAsync(database.ConnectionString, 110, "specialiste", true);
        await AssertRoleAsync(database.ConnectionString, 111, "specialiste", true);
        await AssertRoleAsync(database.ConnectionString, 112, "specialiste", true);
        await AssertRoleAsync(database.ConnectionString, 113, "directeur", false);

        Assert.Equal("spaced.admin", await MigratorPostgresSql.ScalarAsync<string>(
            database.ConnectionString, "SELECT name FROM users WHERE id = 113;"));
        Assert.Equal("spaced.admin", await MigratorPostgresSql.ScalarAsync<string>(
            database.ConnectionString, "SELECT full_name FROM users WHERE id = 113;"));
        Assert.Equal("Boss@Example.com", await MigratorPostgresSql.ScalarAsync<string>(
            database.ConnectionString, "SELECT email FROM users WHERE id = 101;"));
        Assert.True(await MigratorPostgresSql.ScalarAsync<bool>(
            database.ConnectionString, "SELECT email IS NULL FROM users WHERE id = 112;"));
        Assert.Equal("hash-101", await MigratorPostgresSql.ScalarAsync<string>(
            database.ConnectionString, "SELECT password_hash FROM users WHERE id = 101;"));
        Assert.True(await MigratorPostgresSql.ScalarAsync<bool>(
            database.ConnectionString, "SELECT must_change_password FROM users WHERE id = 101;"));
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT count(*) FROM users WHERE revision <> 0;"));
        Assert.Equal(2L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT count(*) FROM page_role_access;"));
        Assert.Equal(2L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT count(*) FROM user_cycle_access;"));

        // Cutover invalidated every pre-existing session through the generation bump.
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT count(*) FROM server_sessions;"));
        Assert.Equal(6L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT latest_generation FROM server_user_session_generations WHERE user_id = 101;"));
        Assert.Equal(7L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT min_valid_generation FROM server_user_session_generations WHERE user_id = 101;"));
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT latest_generation FROM server_user_session_generations WHERE user_id = 102;"));
        Assert.Equal(2L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString, "SELECT min_valid_generation FROM server_user_session_generations WHERE user_id = 102;"));

        await Assert.ThrowsAnyAsync<PostgresException>(() => MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """
            INSERT INTO users (name, full_name, email, role, password_hash, disabled, must_change_password, revision, created_at)
            VALUES ('legacy.insert', 'Legacy Insert', NULL, 'admin', 'hash', FALSE, FALSE, 0, '2026-01-15T08:00:00.000Z');
            """));

        SchemaApplyResult repeat = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.True(repeat.Succeeded, string.Join("; ", repeat.Errors));
        Assert.Equal(0, repeat.MigrationsApplied);
        Assert.Empty(repeat.PendingMigrationIds);
    }

    [Fact]
    public async Task FourRolesBlockedPreflightLeavesUsersAndHistoryUnchanged()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchemaOperationSet known = DesignTimeMigrations.Load();
        string operationalId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0006_ServerOperationalSchema", StringComparison.Ordinal));
        string fourRolesId = Assert.Single(
            known.MigrationIds,
            id => id.EndsWith("_0007_FourSchoolRoles", StringComparison.Ordinal));
        await MigratorPostgresSql.MigrateToAsync(database.ConnectionString, operationalId);
        await MigratorPostgresSql.ExecuteAsync(
            database.ConnectionString,
            """
            INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, last_login_at, created_at) VALUES
                (201, 'boss', NULL, 'admin', 'hash-201', FALSE, FALSE, NULL, '2026-01-15T08:00:00.000Z'),
                (202, 'hidden', NULL, 'developer', 'hash-202', FALSE, FALSE, NULL, '2026-01-15T08:00:00.000Z');
            """);
        string usersBefore = await MigratorPostgresSql.UsersFingerprintAsync(database.ConnectionString);
        IReadOnlyList<string> historyBefore = await MigratorPostgresSql.HistoryAsync(database.ConnectionString);

        AccountPreflightResult preflight = await AccountPreflight.RunAsync(database.ConnectionString);
        Assert.False(preflight.Passed);
        Assert.Equal(1, preflight.UnknownRoleUsers);
        Assert.Contains(preflight.Problems, p => p.Contains("unknown stored role", StringComparison.Ordinal));
        Assert.Equal(usersBefore, await MigratorPostgresSql.UsersFingerprintAsync(database.ConnectionString));
        Assert.Equal(historyBefore, await MigratorPostgresSql.HistoryAsync(database.ConnectionString));

        // The schema dry run alone does not validate user data; it must still write nothing.
        SchemaApplyResult dryRun = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: true);
        Assert.True(dryRun.Succeeded, string.Join("; ", dryRun.Errors));
        Assert.Contains(fourRolesId, dryRun.PendingMigrationIds);
        Assert.Equal(historyBefore, await MigratorPostgresSql.HistoryAsync(database.ConnectionString));

        SchemaApplyResult refused = await PostgresSchemaApplicator.ApplyAsync(database.ConnectionString, dryRun: false);
        Assert.False(refused.Succeeded);
        Assert.Equal(0, refused.MigrationsApplied);
        Assert.Contains(refused.Errors, e => e.Contains("Account preflight blocked", StringComparison.Ordinal));
        Assert.Contains(refused.Errors, e => e.Contains("unknown stored role", StringComparison.Ordinal));
        Assert.Equal(historyBefore, await MigratorPostgresSql.HistoryAsync(database.ConnectionString));
        Assert.Equal(usersBefore, await MigratorPostgresSql.UsersFingerprintAsync(database.ConnectionString));

        // The EF migration itself re-validates in its own transaction.
        await Assert.ThrowsAnyAsync<Exception>(
            () => MigratorPostgresSql.MigrateToAsync(database.ConnectionString, fourRolesId));
        Assert.Equal(historyBefore, await MigratorPostgresSql.HistoryAsync(database.ConnectionString));
        Assert.Equal(usersBefore, await MigratorPostgresSql.UsersFingerprintAsync(database.ConnectionString));
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'users' AND column_name = 'full_name';
            """));
    }

    private static async Task AssertEveryModelTableExistsAsync(string connectionString)
    {
        HashSet<string> existing = await MigratorPostgresSql.PublicTablesAsync(connectionString);
        foreach (TableSchemaDescriptor table in SchemaTopologicalOrder.BuildForPencil2Model())
        {
            Assert.Contains(table.TableName, existing);
        }
    }
}

[CollectionDefinition("Pencil2MigratorPostgres", DisableParallelization = true)]
public sealed class Pencil2MigratorPostgresDefinition;

internal static class MigratorPostgresSql
{
    private const string Stamp = "2026-01-15T08:00:00.000Z";
    private static readonly Regex MigrationIdPattern = new("^[0-9]{14}_[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    public static async Task MigrateToAsync(string connectionString, string targetMigrationId)
    {
        await using Pencil2DbContext context = PostgresMigrationContext.Create(connectionString);
        IMigrator migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(targetMigrationId);
    }

    public static async Task<IReadOnlyList<string>> HistoryAsync(string connectionString)
    {
        if (!await HistoryTableExistsAsync(connectionString))
        {
            return [];
        }

        List<string> ids = [];
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId";""";
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    public static async Task<bool> HistoryTableExistsAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """SELECT to_regclass('public."__EFMigrationsHistory"') IS NOT NULL;""";
        object? value = await command.ExecuteScalarAsync();
        return value is bool exists && exists;
    }

    public static async Task<HashSet<string>> PublicTablesAsync(string connectionString)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public' AND table_type = 'BASE TABLE';
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    public static async Task SeedGradeUndoAsync(string connectionString)
    {
        await ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('collegial', 'college', 1, TRUE, '{Stamp}', '{Stamp}');
            INSERT INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('MATH', 'math', 1, TRUE, '{Stamp}', '{Stamp}');
            INSERT INTO students (
                code, full_name, birth_place, level, school_name, school_year, status, registration_type,
                cycle_code, created_at, updated_at)
            VALUES (
                'S1', 'Student One', 'place', '1', 'school', '2025-2026', 'active', 'new',
                'collegial', '{Stamp}', '{Stamp}');
            INSERT INTO grade_import_batches (
                school_year, cycle_code, subject_code, file_name, created_at, inserted, updated)
            VALUES ('2025-2026', 'collegial', 'MATH', 'grades.xlsx', '{Stamp}', 1, 0);
            INSERT INTO grades (
                school_year, cycle_code, student_id, student_code, subject, grade, subject_code, assessment,
                import_batch_id, created_at, updated_at)
            VALUES (
                '2025-2026', 'collegial', 1, 'S1', 'MATH', 12, 'MATH', 'exam',
                1, '{Stamp}', '{Stamp}');
            INSERT INTO grade_import_changes (batch_id, grade_id, action, new_grade)
            VALUES (1, 1, 'insert', 12);
            CREATE TABLE server_config_state (id integer PRIMARY KEY, version bigint NOT NULL, updated_at_utc text NOT NULL);
            INSERT INTO server_config_state VALUES (1, 72, '2026-01-01T00:00:00.000Z');
            """);
    }

    public static async Task SeedFourRoleLegacyUsersAsync(string connectionString)
    {
        await ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('primary', 'primary', 1, TRUE, '{Stamp}', '{Stamp}');
            INSERT INTO users (id, name, email, role, password_hash, disabled, must_change_password, last_login_at, created_at) VALUES
                (101, 'boss.admin', ' Boss@Example.com ', 'admin', 'hash-101', FALSE, TRUE, '{Stamp}', '{Stamp}'),
                (102, ' Principal.User ', NULL, 'principal', 'hash-102', TRUE, FALSE, NULL, '{Stamp}'),
                (103, 'director.one', NULL, 'director', 'hash-103', FALSE, FALSE, NULL, '{Stamp}'),
                (104, 'staff.one', NULL, 'staff', 'hash-104', FALSE, FALSE, NULL, '{Stamp}'),
                (105, 'censeur.one', NULL, 'supervisor', 'hash-105', TRUE, FALSE, NULL, '{Stamp}'),
                (106, 'guardian.external', NULL, 'external-guardian', 'hash-106', FALSE, FALSE, NULL, '{Stamp}'),
                (107, 'guardian.internal', NULL, 'internal-guardian', 'hash-107', FALSE, FALSE, NULL, '{Stamp}'),
                (108, 'specialist.edu', NULL, 'educational-specialist', 'hash-108', FALSE, FALSE, NULL, '{Stamp}'),
                (109, 'specialist.social', NULL, 'social-specialist', 'hash-109', TRUE, FALSE, NULL, '{Stamp}'),
                (110, 'teacher.one', NULL, 'teacher', 'hash-110', FALSE, FALSE, NULL, '{Stamp}'),
                (111, 'assistant.one', NULL, 'admin-assistant', 'hash-111', FALSE, FALSE, NULL, '{Stamp}'),
                (112, 'viewer.one', '   ', 'viewer', 'hash-112', FALSE, FALSE, NULL, '{Stamp}'),
                (113, chr(9) || ' spaced.admin ' || chr(160), NULL, chr(9) || '  ADMIN ', 'hash-113', FALSE, FALSE, NULL, '{Stamp}');
            INSERT INTO user_cycle_access (user_id, cycle_code) VALUES (101, 'primary'), (106, 'primary');
            INSERT INTO page_role_access (page_key, role, allowed) VALUES
                ('index', 'teacher', TRUE), ('index', 'admin', FALSE);
            INSERT INTO server_user_session_generations (user_id, latest_generation, min_valid_generation, updated_at_utc)
            VALUES (101, 5, 0, '{Stamp}');
            INSERT INTO server_sessions
                (token_hash, user_id, user_name, email, role, allowed_cycles_json, login_generation, created_at_utc, absolute_expires_at_utc, sliding_expires_at_utc)
            VALUES
                ('seeded-token-hash', 101, 'boss.admin', NULL, 'admin', '["primary"]', 5, '{Stamp}', '2026-01-16T08:00:00.000Z', '2026-01-15T09:00:00.000Z');
            """);
    }

    public static async Task<string> UsersFingerprintAsync(string connectionString)
    {
        return await ScalarAsync<string>(
            connectionString,
            """
            SELECT string_agg(
                       id::text || '|' || name || '|' || coalesce(email, '<null>') || '|' || role || '|'
                       || disabled::text || '|' || must_change_password::text || '|'
                       || coalesce(password_hash, '') || '|' || created_at,
                       ',' ORDER BY id)
            FROM users;
            """);
    }

    public static async Task<string> GradeUndoFingerprintAsync(string connectionString)
    {
        return await ScalarAsync<string>(
            connectionString,
            """
            SELECT concat_ws(
                '|',
                (SELECT count(*) FROM cycles),
                (SELECT count(*) FROM students),
                (SELECT count(*) FROM grades),
                (SELECT count(*) FROM grade_import_batches),
                (SELECT count(*) FROM grade_import_changes),
                (SELECT id::text FROM students ORDER BY id LIMIT 1),
                (SELECT id::text FROM grades ORDER BY id LIMIT 1),
                (SELECT student_code FROM grades ORDER BY id LIMIT 1),
                (SELECT import_batch_id::text FROM grades ORDER BY id LIMIT 1),
                (SELECT id::text FROM grade_import_changes ORDER BY id LIMIT 1),
                (SELECT batch_id::text FROM grade_import_changes ORDER BY id LIMIT 1),
                (SELECT grade_id::text FROM grade_import_changes ORDER BY id LIMIT 1),
                (SELECT action FROM grade_import_changes ORDER BY id LIMIT 1),
                (SELECT new_grade::text FROM grade_import_changes ORDER BY id LIMIT 1));
            """);
    }

    public static async Task<string> SequenceFingerprintAsync(string connectionString)
    {
        List<string> lines = [];
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT sequencename || '=' || COALESCE(last_value::text, 'null')
            FROM pg_sequences
            WHERE schemaname = 'public'
            ORDER BY sequencename;
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        return string.Join('\n', lines);
    }

    public static async Task InstallHistoryInterruptAsync(string connectionString, string baselineMigrationId)
    {
        if (!MigrationIdPattern.IsMatch(baselineMigrationId))
        {
            throw new InvalidOperationException("Refusing to interpolate an unexpected migration id.");
        }

        await ExecuteAsync(
            connectionString,
            $"""
            CREATE OR REPLACE FUNCTION pencil2_test_block_history()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $func$
            BEGIN
                IF NEW."MigrationId" IS DISTINCT FROM '{baselineMigrationId}' THEN
                    RAISE EXCEPTION 'simulated schema upgrade interruption';
                END IF;
                RETURN NEW;
            END;
            $func$;
            CREATE TRIGGER pencil2_test_block_history
            BEFORE INSERT ON "__EFMigrationsHistory"
            FOR EACH ROW
            EXECUTE FUNCTION pencil2_test_block_history();
            """);
    }

    public static async Task RemoveHistoryInterruptAsync(string connectionString)
    {
        await ExecuteAsync(
            connectionString,
            """
            DROP TRIGGER IF EXISTS pencil2_test_block_history ON "__EFMigrationsHistory";
            DROP FUNCTION IF EXISTS pencil2_test_block_history();
            """);
    }

    public static async Task<string> CreateSqliteSourceAsync()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-schema-src-{Guid.NewGuid():N}.db");
        SqliteSourceInspector.EnsureInitialized();
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        await using (Pencil2DbContext db = new(options, TimeProvider.System, SystemCurrentUser.Instance))
        {
            await db.Database.EnsureCreatedAsync();
            db.Cycles.Add(new Cycle
            {
                Code = "collegial",
                LabelAr = "college",
                SortOrder = 1,
                IsActive = true,
            });
            await db.SaveChangesAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return dbPath;
    }

    public static void DeleteSqlite(string dbPath)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        DeleteIfExists(dbPath);
        DeleteIfExists(dbPath + "-wal");
        DeleteIfExists(dbPath + "-shm");
        DeleteIfExists(dbPath + "-journal");
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Callers pass constant SQL, or a migration id matched by MigrationIdPattern before interpolation.")]
    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Callers pass constant SQL text.")]
    public static async Task<T> ScalarAsync<T>(string connectionString, string sql)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync();
        return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture)!;
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}

internal sealed class MigratorPostgresDatabase : IAsyncDisposable
{
    public const string ConnectionStringEnv = "PENCIL2_TEST_POSTGRES_CS";
    public const string RequireEnv = "PENCIL2_REQUIRE_POSTGRES_TESTS";

    private readonly string _adminConnectionString;
    private bool _disposed;

    private MigratorPostgresDatabase(string adminConnectionString, string connectionString, string databaseName)
    {
        _adminConnectionString = adminConnectionString;
        ConnectionString = connectionString;
        DatabaseName = databaseName;
    }

    public string ConnectionString { get; }

    public string DatabaseName { get; }

    public static async Task<MigratorPostgresDatabase?> TryCreateAsync()
    {
        string? raw = Environment.GetEnvironmentVariable(ConnectionStringEnv);
        bool required = IsRequired(Environment.GetEnvironmentVariable(RequireEnv));
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (required)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL tests are required ({RequireEnv}=1), but {ConnectionStringEnv} is not set.");
            }

            return null;
        }

        string databaseName = "pencil2_schema_" + Guid.NewGuid().ToString("N");
        NpgsqlConnectionStringBuilder baseBuilder = new(raw.Trim());
        NpgsqlConnectionStringBuilder adminBuilder = new(raw.Trim())
        {
            Database = string.IsNullOrWhiteSpace(baseBuilder.Database) ? "postgres" : baseBuilder.Database,
            Pooling = false,
        };
        NpgsqlConnectionStringBuilder testBuilder = new(raw.Trim())
        {
            Database = databaseName,
            Pooling = false,
        };

        if (required)
        {
            await RequirePostgreSql19Async(adminBuilder.ConnectionString);
        }

        await CreateDatabaseAsync(adminBuilder.ConnectionString, databaseName);
        return new MigratorPostgresDatabase(
            adminBuilder.ConnectionString,
            testBuilder.ConnectionString,
            databaseName);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NpgsqlConnection.ClearAllPools();
        await DropDatabaseAsync(_adminConnectionString, DatabaseName);
    }

    private static bool IsRequired(string? raw)
    {
        string? trimmed = raw?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task RequirePostgreSql19Async(string adminConnectionString)
    {
        await using NpgsqlConnection connection = new(adminConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT current_setting('server_version_num')::integer";
        object? scalar = await command.ExecuteScalarAsync();
        int serverVersionNum = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
        if (serverVersionNum / 10000 != 19)
        {
            throw new InvalidOperationException(
                $"Schema upgrade tests expect PostgreSQL 19, but the server reported server_version_num={serverVersionNum}.");
        }
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is generated solely from Guid.NewGuid().ToString(\"N\").")]
    private static async Task CreateDatabaseAsync(string adminConnectionString, string databaseName)
    {
        await using NpgsqlConnection connection = new(adminConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            $"CREATE DATABASE \"{databaseName}\" WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0;";
        await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is generated solely from Guid.NewGuid().ToString(\"N\").")]
    private static async Task DropDatabaseAsync(string adminConnectionString, string databaseName)
    {
        await using NpgsqlConnection connection = new(adminConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE);";
        await command.ExecuteNonQueryAsync();
    }
}
