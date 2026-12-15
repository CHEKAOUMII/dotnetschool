using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.PostgreSql;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Step 7 — readiness verification after the first directeur exists
/// (spec §3.2 row 7). Strictly read-only: every database check runs on its
/// own short connection inside a REPEATABLE READ READ ONLY transaction, so
/// a failed check never blocks or hides the others and nothing in this step
/// can mutate the school (no config-version row creation, no calendar
/// settlement, no identity repair).
///
/// Each check is reported independently with a static, value-free detail;
/// driver exceptions are sanitized to their PostgreSQL state so connection
/// data, row values and credentials never reach the report. The aggregate
/// passes only when every check passes, which is the gate the registry
/// component uses before flipping a tenant to <c>Active</c> (step 8).
/// </summary>
public static class SchoolReadinessVerifier
{
    private static readonly HashSet<string> ExpectedMigrationIds = LoadExpectedMigrationIds();

    /// <summary>
    /// Compiled PostgreSQL migration ids of this build — the same head the
    /// runtime router requires (see <c>TenantRouter</c> in Pencil2.Server).
    /// </summary>
    internal static IReadOnlyCollection<string> CompiledMigrationIds => ExpectedMigrationIds;

    /// <summary>Runs every step-7 check for <paramref name="plan"/> and returns the independent report.</summary>
    public static async Task<SchoolReadinessReport> VerifyAsync(
        SchoolSetupPlan plan,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        clock ??= TimeProvider.System;

        List<string> planErrors = [.. plan.Validate(clock)];
        if (planErrors.Count > 0)
        {
            SchoolReadinessCheck planCheck = new(
                SchoolReadinessCheckNames.Plan,
                Passed: false,
                Detail: string.Join(" ", planErrors));
            return new SchoolReadinessReport(
                Passed: false,
                Checks: [planCheck],
                Errors: [$"{SchoolReadinessCheckNames.Plan}: {planCheck.Detail}"]);
        }

        string year;
        try
        {
            year = plan.ResolveSchoolYear(clock);
        }
        catch (ArgumentException ex)
        {
            SchoolReadinessCheck planCheck = new(
                SchoolReadinessCheckNames.Plan,
                Passed: false,
                Detail: ex.Message);
            return new SchoolReadinessReport(
                Passed: false,
                Checks: [planCheck],
                Errors: [$"{SchoolReadinessCheckNames.Plan}: {planCheck.Detail}"]);
        }

        string connectionString = !string.IsNullOrWhiteSpace(plan.RuntimeConnectionString)
            ? plan.RuntimeConnectionString
            : plan.ProvisioningConnectionString;
        bool runtimeSupplied = !string.IsNullOrWhiteSpace(plan.RuntimeConnectionString);

        List<SchoolReadinessCheck> checks = [];

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.RuntimeConnection,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                string? actual = await ScalarStringAsync(
                    connection, transaction, "SELECT current_database();", checkCt).ConfigureAwait(false);
                bool matches = string.Equals(actual?.Trim(), plan.ExpectedDatabaseName.Trim(), StringComparison.Ordinal);
                return (
                    matches,
                    matches
                        ? runtimeSupplied
                            ? "Runtime-role connection reached the planned database."
                            : "Provisioning connection reached the planned database (no runtime connection was supplied)."
                        : $"{SchoolSetupErrorCodes.DatabaseMismatch}: The connection did not land on the planned database.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.SchemaAtHead,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                List<string> applied = [];
                await using NpgsqlCommand command = new(
                    """SELECT "MigrationId" FROM public."__EFMigrationsHistory";""",
                    connection,
                    transaction);
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(checkCt).ConfigureAwait(false);
                while (await reader.ReadAsync(checkCt).ConfigureAwait(false))
                {
                    applied.Add(reader.GetString(0));
                }

                bool atHead = SchoolReadinessRules.IsSchemaAtHead(ExpectedMigrationIds, applied);
                return (
                    atHead,
                    atHead
                        ? "Migration history equals the compiled head."
                        : string.Create(
                            CultureInfo.InvariantCulture,
                            $"Migration history does not equal the compiled head ({applied.Count} applied, {ExpectedMigrationIds.Count} expected)."));
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.TenantIdentity,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                List<Guid> ids = await SchoolTenantIdentity
                    .ReadIdentityIdsAsync(connection, transaction, checkCt)
                    .ConfigureAwait(false);
                bool matches = ids.Count == 1 && ids[0] == plan.TenantId;
                return (
                    matches,
                    matches
                        ? "In-database tenant identity matches the plan."
                        : $"{SchoolSetupErrorCodes.OwnershipConflict}: In-database tenant identity does not match the plan; the destination must stay quarantined.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.FirstDirecteur,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                long count = await ScalarLongAsync(
                    connection,
                    transaction,
                    """
                    SELECT count(*) FROM public.users
                    WHERE role = 'directeur' AND NOT disabled
                      AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                    """,
                    checkCt).ConfigureAwait(false);
                return (
                    count >= 1,
                    count >= 1
                        ? "An active first directeur with a password credential exists."
                        : "No active directeur with a password credential exists; step 6 has not completed.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.SchoolYearCalendar,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                SchoolYearCalendar calendar = SchoolYearCalendar.CreateDefault(year);
                await using NpgsqlCommand command = new(
                    """
                    SELECT start_date::text, end_date::text, state
                    FROM public.school_years
                    WHERE school_year = @school_year AND deleted_at IS NULL;
                    """,
                    connection,
                    transaction);
                command.Parameters.Add(new NpgsqlParameter("school_year", NpgsqlDbType.Text) { Value = year });
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(checkCt).ConfigureAwait(false);
                if (!await reader.ReadAsync(checkCt).ConfigureAwait(false))
                {
                    return (false, "The planned school year has no calendar row.");
                }

                string start = reader.GetString(0);
                string end = reader.GetString(1);
                string state = reader.GetString(2);
                bool datesMatch =
                    string.Equals(start, calendar.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal)
                    && string.Equals(end, calendar.EndDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal);
                bool usableState = state is "preparing" or "active";
                bool passed = datesMatch && usableState;
                return (
                    passed,
                    passed
                        ? "School year calendar row exists with the standard dates and a usable state."
                        : "School year calendar row exists but its dates or state do not match a fresh provisioning.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.ReferenceCatalogs,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                (long cycles, long levels, long subjects, long streams) = await ReadCatalogCountsAsync(
                    connection, transaction, checkCt).ConfigureAwait(false);
                bool passed =
                    cycles >= LookupSeedData.Cycles.Count
                    && levels >= LookupSeedData.Levels.Count
                    && subjects >= LookupSeedData.Subjects.Count
                    && streams >= LookupSeedData.Streams.Count;
                return (
                    passed,
                    passed
                        ? "Official lookup catalogs are seeded."
                        : "Official lookup catalogs are incomplete; step 5 has not completed.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.OfficialRuleSet,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                long sets = await ScalarLongAsync(
                    connection,
                    transaction,
                    """
                    SELECT count(*) FROM public.stage_rule_sets
                    WHERE school_year = @school_year AND status = 'active'
                      AND deleted_at IS NULL AND seed_version IS NOT NULL;
                    """,
                    checkCt,
                    ("school_year", year)).ConfigureAwait(false);
                long rules = await ScalarLongAsync(
                    connection,
                    transaction,
                    """
                    SELECT count(*) FROM public.subject_coefficients c
                    JOIN public.stage_rule_sets s ON s.id = c.rule_set_id
                    WHERE s.school_year = @school_year AND s.status = 'active' AND c.deleted_at IS NULL;
                    """,
                    checkCt,
                    ("school_year", year)).ConfigureAwait(false);
                bool passed = sets >= 1 && rules > 0;
                return (
                    passed,
                    passed
                        ? "An active official rule set with seeded rules exists for the school year."
                        : "No active official rule set (or no seeded rules) exists for the school year.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.SchoolIdentityValues,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                Dictionary<string, string> expected = new(StringComparer.Ordinal)
                {
                    ["school_code"] = (plan.SchoolOfficialCode ?? string.Empty).Trim(),
                    ["school_year"] = year,
                };
                if (!plan.DeferDocumentName)
                {
                    expected["school_name"] = plan.SchoolName.Trim();
                }
                await using NpgsqlCommand command = new(
                    "SELECT key, value FROM public.school_identity WHERE key = ANY(@keys);",
                    connection,
                    transaction);
                command.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = expected.Keys.ToArray(),
                });
                Dictionary<string, string> actual = new(StringComparer.Ordinal);
                await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(checkCt).ConfigureAwait(false);
                while (await reader.ReadAsync(checkCt).ConfigureAwait(false))
                {
                    actual[reader.GetString(0)] = reader.GetString(1);
                }

                bool passed = expected.All(pair =>
                    actual.TryGetValue(pair.Key, out string? value)
                    && string.Equals(value, pair.Value, StringComparison.Ordinal));
                return (
                    passed,
                    passed
                        ? "Document identity (name, code, year) matches the plan."
                        : "Document identity values do not match the plan.");
            },
            ct).ConfigureAwait(false));

        checks.Add(await RunDatabaseCheckAsync(
            SchoolReadinessCheckNames.ConfigState,
            connectionString,
            async (connection, transaction, checkCt) =>
            {
                long? version = null;
                await using NpgsqlCommand command = new(
                    "SELECT version FROM public.server_config_state WHERE id = 1;",
                    connection,
                    transaction);
                object? value = await command.ExecuteScalarAsync(checkCt).ConfigureAwait(false);
                if (value is not null)
                {
                    version = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                }

                bool passed = version is >= 1;
                return (
                    passed,
                    passed
                        ? "Config version singleton row is present."
                        : "Config version singleton row is missing; step 5 has not completed.");
            },
            ct).ConfigureAwait(false));

        // Filesystem check (no database): the step-4 roots must still exist
        // on this host. Creation stays step 4's job; step 7 only observes.
        bool directoriesExist;
        try
        {
            directoriesExist = new SchoolFileLayout(plan.StorageRoot).TenantDirectoriesExist(plan.TenantId);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            directoriesExist = false;
        }

        checks.Add(new SchoolReadinessCheck(
            SchoolReadinessCheckNames.TenantDirectories,
            Passed: directoriesExist,
            Detail: directoriesExist
                ? "Tenant file directories exist under the operator storage root."
                : "Tenant file directories are missing under the operator storage root; step 4 has not completed on this host."));

        // Backup check (spec step 7): an independent, destination-bound result
        // of an actual trial backup. A school whose backup tooling cannot
        // produce verified evidence for this tenant and database must never
        // reach Active; resuming after the backup is repaired re-runs only
        // this (and the other uncompleted) checks, never step 6.
        string expectedSchemaHead = ExpectedMigrationIds.Count == 0
            ? string.Empty
            : ExpectedMigrationIds.Order(StringComparer.Ordinal).Last();
        SchoolBackupEvidence.Result backup = await SchoolBackupEvidence.VerifyAsync(
            plan.BackupEvidencePath,
            plan.TenantId,
            plan.ExpectedDatabaseName,
            expectedSchemaHead,
            clock.GetUtcNow(),
            ct).ConfigureAwait(false);
        checks.Add(new SchoolReadinessCheck(
            SchoolReadinessCheckNames.Backup,
            Passed: backup.Passed,
            Detail: backup.Detail));

        List<string> errors = checks
            .Where(static check => !check.Passed)
            .Select(static check => $"{check.Name}: {check.Detail}")
            .ToList();
        return new SchoolReadinessReport(
            Passed: errors.Count == 0,
            Checks: checks,
            Errors: errors);
    }

    private delegate Task<(bool Passed, string Detail)> ReadOnlyProbe(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct);

    /// <summary>
    /// Runs one probe on a fresh connection inside a read-only repeatable-read
    /// transaction. Connection/SQL failures fail only this check, with a
    /// sanitized detail; cancellation always propagates.
    /// </summary>
    private static async Task<SchoolReadinessCheck> RunDatabaseCheckAsync(
        string name,
        string connectionString,
        ReadOnlyProbe probe,
        CancellationToken ct)
    {
        string normalized;
        try
        {
            normalized = PostgresConnectionStringHelper.BuildConnectionString(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return new SchoolReadinessCheck(name, Passed: false, Detail: $"{SchoolSetupErrorCodes.ConnectionFailed}: The connection string is not usable ({ex.GetType().Name}).");
        }

        NpgsqlConnection? connection = null;
        NpgsqlTransaction? transaction = null;
        try
        {
            connection = SchoolConnections.Create(normalized);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            transaction = await connection
                .BeginTransactionAsync(ct)
                .ConfigureAwait(false);
            await using NpgsqlCommand begin = new(
                "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;",
                connection,
                transaction);
            await begin.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

            (bool passed, string detail) = await probe(connection, transaction, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new SchoolReadinessCheck(name, passed, detail);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PostgresException pg)
        {
            return new SchoolReadinessCheck(
                name,
                Passed: false,
                Detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SchoolSetupErrorCodes.DatabaseFailed}: PostgreSQL error {pg.SqlState} during readiness check '{name}'."));
        }
        catch (NpgsqlException npg)
        {
            return new SchoolReadinessCheck(
                name,
                Passed: false,
                Detail: string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SchoolSetupErrorCodes.ConnectionFailed}: PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}) during readiness check '{name}'."));
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or ArgumentException)
        {
            return new SchoolReadinessCheck(
                name,
                Passed: false,
                Detail: $"{SchoolSetupErrorCodes.ConnectionFailed}: {ex.GetType().Name} during readiness check '{name}'.");
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<(long Cycles, long Levels, long Subjects, long Streams)> ReadCatalogCountsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT
                (SELECT count(*) FROM public.cycles),
                (SELECT count(*) FROM public.education_levels),
                (SELECT count(*) FROM public.education_subjects),
                (SELECT count(*) FROM public.stream_master);
            """,
            connection,
            transaction);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return (
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetInt64(3));
    }

    private static async Task<string?> ScalarStringAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value as string;
    }

    private static async Task<long> ScalarLongAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct,
        params (string Name, string Value)[] textParameters)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);
        foreach ((string paramName, string paramValue) in textParameters)
        {
            command.Parameters.Add(new NpgsqlParameter(paramName, NpgsqlDbType.Text) { Value = paramValue });
        }

        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static HashSet<string> LoadExpectedMigrationIds()
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (Type type in typeof(PostgreSqlMigrationMarker).Assembly.GetTypes())
        {
            MigrationAttribute? attribute = type.GetCustomAttribute<MigrationAttribute>(inherit: false);
            if (attribute is not null && !string.IsNullOrEmpty(attribute.Id))
            {
                ids.Add(attribute.Id);
            }
        }

        return ids;
    }
}
