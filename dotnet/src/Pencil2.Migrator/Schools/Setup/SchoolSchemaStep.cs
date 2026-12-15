using System.Globalization;
using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Default <see cref="ISchoolSchemaApplicator"/> over the existing
/// <c>PostgresSchemaApplicator</c> (single-school CLI engine): history gate,
/// drift gate and catalog verification stay owned there, unchanged.
/// </summary>
public sealed class PostgresSchoolSchemaApplicator : ISchoolSchemaApplicator
{
    /// <inheritdoc />
    public Task<SchemaApplyResult> ApplyAsync(
        string postgresConnectionString,
        bool dryRun,
        CancellationToken ct = default) =>
        PostgresSchemaApplicator.ApplyAsync(postgresConnectionString, dryRun, ct);
}

/// <summary>
/// Step 3 — apply the school and operational schema (spec §3.2 row 3).
///
/// Resume-safety contract: the live migration history is the compatibility
/// reference. Before anything is written this step (1) verifies that the
/// provisioning connection really landed on the plan's database, (2) refuses
/// when an already-written tenant identity belongs to another tenant, and
/// (3) runs the applicator dry-run, which applies the history gate (prefix
/// check, unknown/newer history refusal, populated-schema-without-history
/// refusal) and the missing-object drift check. Only then does the real
/// apply run; a second dry-run-equivalent gate inside the applicator
/// re-checks immediately before migrating, so a refusal can never be
/// reported as an applied migration.
/// </summary>
public static class SchoolSchemaStep
{
    /// <summary>
    /// Gates and applies the schema for <paramref name="plan"/> on its
    /// provisioning connection. Never echoes the connection string.
    /// </summary>
    public static async Task<SchoolSchemaStepResult> ApplyAsync(
        SchoolSetupPlan plan,
        ISchoolSchemaApplicator applicator,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(applicator);

        List<string> planErrors = [.. plan.Validate()];
        if (planErrors.Count > 0)
        {
            return Failed(
                gatePassed: false,
                databaseVerified: false,
                head: null,
                applied: [],
                errors: planErrors.Select(static error => $"{SchoolSetupErrorCodes.PlanInvalid}: {error}").ToList());
        }

        string connectionString = plan.ProvisioningConnectionString;
        bool databaseVerified = false;
        try
        {
            string? actualDatabase = await ReadCurrentDatabaseAsync(connectionString, ct).ConfigureAwait(false);
            SchoolOwnershipRules.Decision decision = SchoolOwnershipRules.Decide(
                actualDatabase,
                plan.ExpectedDatabaseName,
                existingTenantIds: [],
                expectedTenantId: plan.TenantId);
            if (decision == SchoolOwnershipRules.Decision.DatabaseMismatch)
            {
                return Failed(
                    gatePassed: false,
                    databaseVerified: false,
                    head: null,
                    applied: [],
                    errors: [$"{SchoolSetupErrorCodes.DatabaseMismatch}: The provisioning connection did not land on the planned database; refusing to apply any schema."]);
            }

            databaseVerified = true;

            List<Guid> existingIdentities = await ReadExistingIdentityIdsAsync(connectionString, ct).ConfigureAwait(false);
            if (existingIdentities.Count > 0
                && SchoolOwnershipRules.Decide(
                    actualDatabase,
                    plan.ExpectedDatabaseName,
                    existingIdentities,
                    plan.TenantId) == SchoolOwnershipRules.Decision.Conflict)
            {
                return Failed(
                    gatePassed: false,
                    databaseVerified: true,
                    head: null,
                    applied: [],
                    errors: [$"{SchoolSetupErrorCodes.OwnershipConflict}: The database already carries a different tenant identity; refusing to migrate another tenant's database."]);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return Failed(
                gatePassed: false,
                databaseVerified: false,
                head: null,
                applied: [],
                errors: [$"{SchoolSetupErrorCodes.ConnectionFailed}: {Sanitize(ex)}"]);
        }

        SchemaApplyResult gate = await applicator
            .ApplyAsync(connectionString, dryRun: true, ct)
            .ConfigureAwait(false);
        if (!gate.Succeeded)
        {
            return Failed(
                gatePassed: false,
                databaseVerified,
                gate.ExpectedHeadMigrationId,
                [],
                gate.Errors.Select(static error => $"{SchoolSetupErrorCodes.SchemaGateRefused}: {error}").ToList());
        }

        SchemaApplyResult applied = await applicator
            .ApplyAsync(connectionString, dryRun: false, ct)
            .ConfigureAwait(false);
        if (!applied.Succeeded)
        {
            return Failed(
                gatePassed: true,
                databaseVerified,
                applied.ExpectedHeadMigrationId ?? gate.ExpectedHeadMigrationId,
                applied.AppliedThisRunMigrationIds,
                applied.Errors.Select(static error => $"{SchoolSetupErrorCodes.SchemaApplyFailed}: {error}").ToList());
        }

        return new SchoolSchemaStepResult(
            Succeeded: true,
            DryRunGatePassed: true,
            DatabaseVerified: databaseVerified,
            ExpectedHeadMigrationId: applied.ExpectedHeadMigrationId ?? gate.ExpectedHeadMigrationId,
            AppliedThisRunMigrationIds: applied.AppliedThisRunMigrationIds,
            Errors: []);
    }

    private static SchoolSchemaStepResult Failed(
        bool gatePassed,
        bool databaseVerified,
        string? head,
        IReadOnlyList<string> applied,
        IReadOnlyList<string> errors) =>
        new(
            Succeeded: false,
            DryRunGatePassed: gatePassed,
            DatabaseVerified: databaseVerified,
            ExpectedHeadMigrationId: head,
            AppliedThisRunMigrationIds: applied,
            Errors: errors);

    private static async Task<string?> ReadCurrentDatabaseAsync(string connectionString, CancellationToken ct)
    {
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(connectionString);
        await using NpgsqlConnection connection = SchoolConnections.Create(normalized);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT current_database();";
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value as string;
    }

    /// <summary>
    /// Reads the fixed tenant identity when the identity table already
    /// exists (later migrations). An absent table yields an empty list: the
    /// pending migrations will create it and step 4 will fix ownership.
    /// </summary>
    private static async Task<List<Guid>> ReadExistingIdentityIdsAsync(string connectionString, CancellationToken ct)
    {
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(connectionString);
        await using NpgsqlConnection connection = SchoolConnections.Create(normalized);
        await connection.OpenAsync(ct).ConfigureAwait(false);

        await using NpgsqlCommand existsCommand = connection.CreateCommand();
        existsCommand.CommandText = "SELECT to_regclass('school_identity.identity') IS NOT NULL;";
        object? existsValue = await existsCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (existsValue is not true)
        {
            return [];
        }

        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT tenant_id FROM school_identity.identity LIMIT 2;";
        List<Guid> ids = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    private static string Sanitize(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL error {pg.SqlState} while verifying the target database.");
            }

            if (current is NpgsqlException npg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}) while verifying the target database.");
            }
        }

        return $"{ex.GetType().Name} while verifying the target database.";
    }
}
