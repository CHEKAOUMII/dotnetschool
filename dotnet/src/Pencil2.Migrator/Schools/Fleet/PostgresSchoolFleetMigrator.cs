using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Fleet;

/// <summary>
/// Builds the compatibility policy for the migrations compiled into this build, without opening a connection.
/// The server requires the compiled head. An earlier minimum must be explicitly tested and supplied.
/// </summary>
public static class SchoolFleetCompatibilityFactory
{
    /// <summary>Creates a policy from this build's ordered PostgreSQL migration list.</summary>
    /// <param name="minimumServingMigrationId">
    /// Oldest schema this build is tested to serve. Null selects the compiled head.
    /// </param>
    public static SchoolFleetCompatibilityPolicy ForCurrentBuild(string? minimumServingMigrationId = null)
    {
        // Design-time only: reading EF metadata opens no connection.
        using Pencil2DbContext context = PostgresMigrationContext.Create(
            "Host=127.0.0.1;Port=1;Database=pencil2_fleet_design");
        IReadOnlyList<string> known = SchemaOperationReader.Read(context).MigrationIds;
        if (known.Count == 0)
        {
            throw new InvalidOperationException("This build has no PostgreSQL EF migrations.");
        }

        string minimum = minimumServingMigrationId ?? known[^1];
        return new SchoolFleetCompatibilityPolicy(known.ToArray(), minimum);
    }
}

/// <summary>
/// PostgreSQL implementation of <see cref="ISchoolFleetMigrator"/> for one school database.
/// Inspection mirrors <see cref="PostgresSchemaApplicator"/>: actual history, the history gate, and the
/// catalog objects the applied migrations require. Application delegates to the same applicator, inheriting
/// its account-preflight gate and post-apply catalog comparison. Creating databases is provisioning (§3.2),
/// not fleet migration, so a missing database inspects as blocked rather than being created here.
/// </summary>
public sealed class PostgresSchoolFleetMigrator : ISchoolFleetMigrator
{
    private static async Task VerifyTargetAsync(NpgsqlConnection connection, SchoolFleetTarget target, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT current_database() = $1 AND (SELECT tenant_id FROM school_identity.identity) = $2
            """;
        command.Parameters.AddWithValue(target.DatabaseName);
        command.Parameters.AddWithValue(target.TenantId);
        if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
        {
            throw new InvalidOperationException("Fleet destination does not match its registered identity.");
        }
    }

    /// <inheritdoc />
    public async Task<SchoolFleetSchoolState> InspectAsync(
        SchoolFleetTarget target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.ConnectionString);

        await using Pencil2DbContext context = PostgresMigrationContext.Create(target.ConnectionString);
        IRelationalDatabaseCreator creator = context.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(ct).ConfigureAwait(false))
        {
            return new SchoolFleetSchoolState(
                target.TenantId,
                [],
                null,
                0,
                ["Target PostgreSQL database does not exist."]);
        }

        SchemaOperationSet operations = SchemaOperationReader.Read(context);
        List<string> drift = [];
        if (operations.Unsupported is not null)
        {
            drift.Add(operations.Unsupported);
        }

        List<string> applied = (await context.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false))
            .Order(StringComparer.Ordinal)
            .ToList();

        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        HashSet<SchemaObject> catalog = await SchemaOperationReader
            .ReadCatalogAsync((NpgsqlConnection)context.Database.GetDbConnection(), ct)
            .ConfigureAwait(false);
        await context.Database.CloseConnectionAsync().ConfigureAwait(false);

        // initdb can create just the operational tables before the first EF run; migration 0006
        // adopts them, so they do not count as an unrecognized populated schema (same rule as the applicator).
        HashSet<string> bootstrap = [];
        if (operations.ObjectsByMigration.TryGetValue(
                SqlMigrationCatalog.OperationalMigration,
                out HashSet<SchemaObject>? operationalObjects))
        {
            foreach (SchemaObject obj in operationalObjects)
            {
                if (obj.Kind == SchemaObjectKind.Table)
                {
                    bootstrap.Add(obj.Name);
                }
            }
        }

        List<string> presentMigrationTables = catalog
            .Where(obj => obj.Kind == SchemaObjectKind.Table
                && obj.Name != "__EFMigrationsHistory"
                && !bootstrap.Contains(obj.Name))
            .Select(obj => obj.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        SchemaHistoryDecision history = SchemaHistoryGate.Evaluate(
            operations.MigrationIds,
            applied,
            presentMigrationTables);
        string? historyRefusalCode = null;
        if (!history.IsAllowed)
        {
            drift.Add(history.Detail!);
            historyRefusalCode = history.Refusal switch
            {
                SchemaHistoryRefusal.UnknownNewerHistory => SchoolFleetFailureCodes.UnknownHistory,
                SchemaHistoryRefusal.UnrecognizedHistory => SchoolFleetFailureCodes.UnknownHistory,
                SchemaHistoryRefusal.HistoryNotPrefix => SchoolFleetFailureCodes.HistoryNotPrefix,
                SchemaHistoryRefusal.UnrecognizedPopulatedSchema => SchoolFleetFailureCodes.Drift,
                _ => SchoolFleetFailureCodes.Drift,
            };
        }

        drift.AddRange(MissingRequiredObjects(operations, applied, catalog));
        if (history.IsAllowed && drift.Count == 0)
        {
            await using var destination = SchoolConnections.Create(target.ConnectionString);
            await destination.OpenAsync(ct).ConfigureAwait(false);
            await VerifyTargetAsync(destination, target, ct).ConfigureAwait(false);
        }

        string? head = applied.Count == 0 ? null : applied[^1];
        return new SchoolFleetSchoolState(
            target.TenantId,
            applied,
            head,
            presentMigrationTables.Count,
            drift)
        {
            HistoryRefusalCode = historyRefusalCode,
        };
    }

    /// <inheritdoc />
    public async Task<SchoolFleetApplyOutcome> ApplyAsync(
        SchoolFleetTarget target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.ConnectionString);

        await using var destination = SchoolConnections.Create(target.ConnectionString);
        await destination.OpenAsync(ct).ConfigureAwait(false);
        await VerifyTargetAsync(destination, target, ct).ConfigureAwait(false);
        SchemaApplyResult result = await PostgresSchemaApplicator
            .ApplyAsync(target.ConnectionString, dryRun: false, ct)
            .ConfigureAwait(false);
        return new SchoolFleetApplyOutcome(
            result.Succeeded,
            result.AppliedThisRunMigrationIds,
            result.Errors);
    }

    /// <inheritdoc />
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Command texts are constants; every value is supplied through Npgsql parameters.")]
    public async Task<SchoolFleetProbeResult> ProbeReadWriteAsync(
        SchoolFleetTarget target,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.ConnectionString);

        // cycles exists with these columns in every schema from the baseline onward, which is what makes
        // the same probe valid on the previous schema and on the expanded schema during Expand–Contract.
        string probeCode = "fleetprobe" + Guid.NewGuid().ToString("N")[..12];
        string probeLabel = "fleet probe";
        string stamp = DateTimeOffset.UtcNow.ToString(
            "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            CultureInfo.InvariantCulture);

        try
        {
            await using NpgsqlConnection connection = SchoolConnections.Create(target.ConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await VerifyTargetAsync(connection, target, ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction =
                await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (NpgsqlCommand insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO public.cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                    VALUES (@code, @label, 0, TRUE, @stamp, @stamp);
                    """;
                insert.Parameters.AddWithValue("code", probeCode);
                insert.Parameters.AddWithValue("label", probeLabel);
                insert.Parameters.AddWithValue("stamp", stamp);
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (NpgsqlCommand update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    "UPDATE public.cycles SET sort_order = sort_order + 1 WHERE code = @code;";
                update.Parameters.AddWithValue("code", probeCode);
                int updated = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (updated != 1)
                {
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return new SchoolFleetProbeResult(false, ["Probe update did not affect its row."]);
                }
            }

            await using (NpgsqlCommand select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText =
                    "SELECT label_ar, sort_order FROM public.cycles WHERE code = @code;";
                select.Parameters.AddWithValue("code", probeCode);
                await using NpgsqlDataReader reader =
                    await select.ExecuteReaderAsync(ct).ConfigureAwait(false);
                bool matches = await reader.ReadAsync(ct).ConfigureAwait(false)
                    && string.Equals(reader.GetString(0), probeLabel, StringComparison.Ordinal)
                    && reader.GetInt32(1) == 1;
                if (!matches)
                {
                    await reader.CloseAsync().ConfigureAwait(false);
                    await transaction.RollbackAsync(ct).ConfigureAwait(false);
                    return new SchoolFleetProbeResult(false, ["Probe read-back did not match the written row."]);
                }
            }

            // The probe proves read/write capability; it must leave no residue in either schema.
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return new SchoolFleetProbeResult(true, []);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SchoolFleetProbeResult(false, [SchoolFleetMigrationRunner.Sanitize(ex)]);
        }
    }

    private static List<string> MissingRequiredObjects(
        SchemaOperationSet operations,
        List<string> applied,
        HashSet<SchemaObject> catalog)
    {
        List<string> missing = [];
        foreach (string migrationId in applied)
        {
            if (!operations.ObjectsByMigration.TryGetValue(migrationId, out HashSet<SchemaObject>? required))
            {
                continue;
            }

            foreach (SchemaObject obj in required.OrderBy(static item => item.Display(), StringComparer.Ordinal))
            {
                if (catalog.Contains(obj))
                {
                    continue;
                }

                missing.Add($"Required {obj.Display()} from applied migration '{migrationId}' is missing.");
                if (missing.Count == 8)
                {
                    return missing;
                }
            }
        }

        return missing;
    }
}
