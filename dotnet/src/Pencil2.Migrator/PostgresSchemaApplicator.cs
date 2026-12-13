using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;

namespace Pencil2.Migrator;

/// <summary>
/// Opens the PostgreSQL EF context the same way as <c>Pencil2.StagingVerify apply-schema</c>:
/// <see cref="PostgresConnectionStringHelper"/> plus <see cref="PostgreSqlMigrationExtensions.AddPostgreSqlMigrationsAssembly"/>.
/// </summary>
internal static class PostgresMigrationContext
{
    public static Pencil2DbContext Create(string connectionString, int commandTimeoutSeconds = 120)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(
            connectionString,
            commandTimeoutSeconds: commandTimeoutSeconds);
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseNpgsql(normalized, npgsql => npgsql.AddPostgreSqlMigrationsAssembly())
            .Options;
        return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
    }
}

/// <summary>
/// Applies pending PostgreSQL EF migrations and checks history plus the objects those migrations create.
/// This path does not copy rows, truncate, reset sequences, or clear operational tables.
/// </summary>
public static class PostgresSchemaApplicator
{
    public static async Task<SchemaApplyResult> ApplyAsync(
        string postgresConnectionString,
        bool dryRun,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postgresConnectionString);
        try
        {
            await using Pencil2DbContext context = PostgresMigrationContext.Create(postgresConnectionString);
            return await ApplyAsync(context, dryRun, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(dryRun, null, [], [], [Sanitize(ex)]);
        }
    }

    private static async Task<SchemaApplyResult> ApplyAsync(
        Pencil2DbContext context,
        bool dryRun,
        CancellationToken ct)
    {
        IRelationalDatabaseCreator creator = context.GetService<IRelationalDatabaseCreator>();
        if (!await creator.ExistsAsync(ct).ConfigureAwait(false))
        {
            return Failed(
                dryRun,
                null,
                [],
                [],
                ["Target PostgreSQL database does not exist. Create it with LC_COLLATE=C before apply-schema."]);
        }

        SchemaOperationSet operations = SchemaOperationReader.Read(context);
        string? head = operations.MigrationIds.Count == 0 ? null : operations.MigrationIds[^1];
        if (operations.Unsupported is not null)
        {
            return Failed(dryRun, head, [], [], [operations.Unsupported]);
        }

        List<string> applied = (await context.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false))
            .Order(StringComparer.Ordinal)
            .ToList();
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        HashSet<SchemaObject> catalog = await SchemaOperationReader
            .ReadCatalogAsync((NpgsqlConnection)context.Database.GetDbConnection(), ct)
            .ConfigureAwait(false);
        await context.Database.CloseConnectionAsync().ConfigureAwait(false);

        // initdb can create just the operational tables before the first EF run.
        // Migration 0006 validates them in its transaction before adopting them.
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
                && obj.Name != "__EFMigrationsHistory" && !bootstrap.Contains(obj.Name))
            .Select(obj => obj.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        SchemaHistoryDecision history = SchemaHistoryGate.Evaluate(
            operations.MigrationIds,
            applied,
            presentMigrationTables);
        if (!history.IsAllowed)
        {
            return Failed(dryRun, head, applied, Pending(operations.MigrationIds, applied), [history.Detail!]);
        }

        List<string> drift = MissingRequiredObjects(operations, applied, catalog);
        if (drift.Count > 0)
        {
            return Failed(dryRun, head, applied, Pending(operations.MigrationIds, applied), drift);
        }

        List<string> pending = Pending(operations.MigrationIds, applied);

        // A non-dry-run upgrade that includes the four-roles migration first repeats
        // the read-only account preflight against the populated users table, so a
        // blocked mapping stops before any migration is attempted. The dry run
        // deliberately does not validate user data (see account-preflight), and a
        // fresh database without a users table yet migrates empty. Migration 0007
        // re-validates inside its own transaction regardless.
        if (!dryRun
            && pending.Contains(SqlMigrationCatalog.FourSchoolRolesMigration)
            && catalog.Any(static obj => obj.Kind == SchemaObjectKind.Table && obj.Name == "users"))
        {
            AccountPreflightResult preflight;
            try
            {
                await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
                try
                {
                    preflight = await AccountPreflight
                        .RunAsync((NpgsqlConnection)context.Database.GetDbConnection(), ct)
                        .ConfigureAwait(false);
                }
                finally
                {
                    await context.Database.CloseConnectionAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Failed(
                    dryRun,
                    head,
                    applied,
                    pending,
                    ["Account preflight could not be read before applying the four-school-roles upgrade: " + Sanitize(ex)]);
            }

            if (!preflight.Passed)
            {
                return Failed(
                    dryRun,
                    head,
                    applied,
                    pending,
                    preflight.Problems
                        .Select(static problem => "Account preflight blocked the four-school-roles upgrade: " + problem)
                        .ToArray());
            }
        }

        if (dryRun || pending.Count == 0)
        {
            return new SchemaApplyResult(
                Succeeded: true,
                WasDryRun: dryRun,
                ExpectedHeadMigrationId: head,
                AppliedMigrationIds: applied,
                PendingMigrationIds: pending,
                AppliedThisRunMigrationIds: [],
                MigrationsApplied: 0,
                ChangedObjectCount: 0,
                Errors: []);
        }

        string? migrationFailure = null;
        try
        {
            await context.Database.MigrateAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Report the actual history after rollback, including any earlier
            // committed steps. Never echo server detail or row values.
            migrationFailure = Sanitize(ex);
        }

        List<string> appliedAfter = (await context.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (migrationFailure is not null)
        {
            string[] completed = pending.Intersect(appliedAfter, StringComparer.Ordinal).ToArray();
            return Failed(dryRun, head, appliedAfter, Pending(operations.MigrationIds, appliedAfter), [migrationFailure])
                with { AppliedThisRunMigrationIds = completed, MigrationsApplied = completed.Length };
        }

        if (!appliedAfter.SequenceEqual(operations.MigrationIds, StringComparer.Ordinal))
        {
            string actualHead = appliedAfter.Count == 0 ? "(empty)" : appliedAfter[^1];
            return Failed(
                dryRun,
                head,
                appliedAfter,
                Pending(operations.MigrationIds, appliedAfter),
                [
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Expected migration head '{head}' but history ends at '{actualHead}' ({appliedAfter.Count} applied)."),
                ]);
        }

        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        HashSet<SchemaObject> catalogAfter = await SchemaOperationReader
            .ReadCatalogAsync((NpgsqlConnection)context.Database.GetDbConnection(), ct)
            .ConfigureAwait(false);
        await context.Database.CloseConnectionAsync().ConfigureAwait(false);

        SchemaDiffResult diff = SchemaOperationReader.Compare(
            catalog,
            catalogAfter,
            operations.ObjectsFor(pending));
        if (diff.Problems.Count > 0)
        {
            return Failed(dryRun, head, appliedAfter, [], diff.Problems) with
            {
                AppliedThisRunMigrationIds = pending,
                MigrationsApplied = pending.Count,
                ChangedObjectCount = diff.ChangedObjectCount,
            };
        }

        return new SchemaApplyResult(
            Succeeded: true,
            WasDryRun: false,
            ExpectedHeadMigrationId: head,
            AppliedMigrationIds: appliedAfter,
            PendingMigrationIds: [],
            AppliedThisRunMigrationIds: pending,
            MigrationsApplied: pending.Count,
            ChangedObjectCount: diff.ChangedObjectCount,
            Errors: []);
    }

    private static List<string> Pending(IReadOnlyList<string> known, List<string> applied) =>
        known.Except(applied, StringComparer.Ordinal).ToList();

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

    private static SchemaApplyResult Failed(
        bool dryRun,
        string? head,
        IReadOnlyList<string> applied,
        IReadOnlyList<string> pending,
        IReadOnlyList<string> errors) =>
        new(
            Succeeded: false,
            WasDryRun: dryRun,
            ExpectedHeadMigrationId: head,
            AppliedMigrationIds: applied,
            PendingMigrationIds: pending,
            AppliedThisRunMigrationIds: [],
            MigrationsApplied: 0,
            ChangedObjectCount: 0,
            Errors: errors);

    private static string Sanitize(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL error {pg.SqlState} while applying schema migrations.");
            }

            if (current is NpgsqlException npg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}) while applying schema migrations.");
            }
        }

        return $"{ex.GetType().Name} while applying schema migrations.";
    }
}
