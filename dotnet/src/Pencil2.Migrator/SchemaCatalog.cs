using System.Globalization;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator;

internal enum SchemaObjectKind
{
    Table,
    Column,
    Index,
    Constraint,
    Collation,
    Trigger,
    Function,
}

internal readonly record struct SchemaObject(SchemaObjectKind Kind, string Name, string? Table)
{
    public string Display() => Table is null
        ? string.Create(CultureInfo.InvariantCulture, $"{Kind} '{Name}'")
        : string.Create(CultureInfo.InvariantCulture, $"{Kind} '{Table}.{Name}'");
}

internal sealed class SchemaOperationSet
{
    public required IReadOnlyList<string> MigrationIds { get; init; }

    public required IReadOnlyDictionary<string, int> UpOperationCounts { get; init; }

    public required IReadOnlyDictionary<string, HashSet<SchemaObject>> ObjectsByMigration { get; init; }

    public string? Unsupported { get; init; }

    public HashSet<SchemaObject> ObjectsFor(IEnumerable<string> migrationIds)
    {
        HashSet<SchemaObject> combined = [];
        foreach (string migrationId in migrationIds)
        {
            if (ObjectsByMigration.TryGetValue(migrationId, out HashSet<SchemaObject>? objects))
            {
                combined.UnionWith(objects);
            }
        }

        return combined;
    }
}

internal readonly record struct SchemaDiffResult(int ChangedObjectCount, IReadOnlyList<string> Problems);

/// <summary>
/// Reads EF migration operations and the public PostgreSQL catalog.
/// Required objects come from those operations, never from a table count.
/// </summary>
internal static class SchemaOperationReader
{
    private const string CollationPrefix = "Npgsql:CollationDefinition:";

    public static SchemaOperationSet Read(Pencil2DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        IMigrationsAssembly assembly = context.GetService<IMigrationsAssembly>();
        string provider = context.Database.ProviderName
            ?? throw new InvalidOperationException("EF provider name is unavailable.");
        List<string> ids = context.Database.GetMigrations().Order(StringComparer.Ordinal).ToList();
        Dictionary<string, int> counts = new(StringComparer.Ordinal);
        Dictionary<string, HashSet<SchemaObject>> objectsByMigration = new(StringComparer.Ordinal);
        string? unsupported = null;

        foreach (string id in ids)
        {
            if (!assembly.Migrations.TryGetValue(id, out TypeInfo? migrationType))
            {
                unsupported = $"Migration '{id}' is listed but has no migration class in this build.";
                counts[id] = 0;
                objectsByMigration[id] = [];
                continue;
            }

            Migration migration = assembly.CreateMigration(migrationType, provider);
            HashSet<SchemaObject> objects = [];
            counts[id] = migration.UpOperations.Count;
            foreach (MigrationOperation operation in migration.UpOperations)
            {
                if (!TryAddOperation(id, operation, objects, out string? operationError))
                {
                    unsupported ??= operationError;
                }
            }

            objectsByMigration[id] = objects;
        }

        return new SchemaOperationSet
        {
            MigrationIds = ids,
            UpOperationCounts = counts,
            ObjectsByMigration = objectsByMigration,
            Unsupported = unsupported,
        };
    }

    public static SchemaDiffResult Compare(
        HashSet<SchemaObject> before,
        HashSet<SchemaObject> after,
        HashSet<SchemaObject> expectedAdditions)
    {
        List<string> problems = [];
        int changed = 0;
        foreach (SchemaObject expected in expectedAdditions)
        {
            bool existed = before.Contains(expected);
            bool exists = after.Contains(expected);
            if (!existed)
            {
                changed++;
                if (!exists)
                {
                    problems.Add($"Upgrade did not create {expected.Display()}.");
                }
            }
            else if (!exists)
            {
                problems.Add($"Upgrade removed {expected.Display()}.");
            }
        }

        foreach (SchemaObject added in after)
        {
            if (before.Contains(added) || expectedAdditions.Contains(added) || IsInfrastructure(added))
            {
                continue;
            }

            problems.Add($"Upgrade created unexpected {added.Display()}.");
        }

        foreach (SchemaObject removed in before)
        {
            if (after.Contains(removed) || expectedAdditions.Contains(removed) || IsInfrastructure(removed))
            {
                continue;
            }

            problems.Add($"Upgrade removed {removed.Display()}.");
        }

        return new SchemaDiffResult(changed, Cap(problems));
    }

    public static async Task<HashSet<SchemaObject>> ReadCatalogAsync(
        NpgsqlConnection connection,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);
        HashSet<SchemaObject> objects = [];
        await AddRowsAsync(
            connection,
            """
            SELECT 'school_identity.identity'
            WHERE EXISTS (SELECT FROM information_schema.columns
                          WHERE table_schema = 'school_identity' AND table_name = 'identity'
                            AND column_name = 'tenant_id' AND data_type = 'uuid' AND is_nullable = 'NO')
              AND EXISTS (SELECT FROM pg_index i
                          WHERE indrelid = to_regclass('school_identity.identity')
                            AND indexrelid = to_regclass('school_identity.ux_school_identity_singleton')
                            AND indisunique AND indisvalid AND indpred IS NULL)
              AND 3 = (SELECT count(*) FROM pg_trigger
                       WHERE tgrelid = to_regclass('school_identity.identity')
                         AND tgname IN ('identity_no_delete', 'identity_no_update', 'identity_no_truncate')
                         AND tgenabled IN ('O','A'))
            UNION ALL
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public'
              AND table_type = 'BASE TABLE';
            """,
            static (objects, reader) => objects.Add(new SchemaObject(SchemaObjectKind.Table, reader.GetString(0), null)),
            objects,
            ct).ConfigureAwait(false);
        await AddRowsAsync(
            connection,
            """
            SELECT c.table_name, c.column_name
            FROM information_schema.columns c
            INNER JOIN information_schema.tables t
                ON t.table_schema = c.table_schema
               AND t.table_name = c.table_name
            WHERE c.table_schema = 'public'
              AND t.table_type = 'BASE TABLE';
            """,
            static (objects, reader) => objects.Add(new SchemaObject(
                SchemaObjectKind.Column,
                reader.GetString(1),
                reader.GetString(0))),
            objects,
            ct).ConfigureAwait(false);
        await AddRowsAsync(
            connection,
            """
            SELECT t.relname, idx.relname
            FROM pg_index i
            JOIN pg_class idx ON idx.oid = i.indexrelid
            JOIN pg_class t ON t.oid = i.indrelid
            WHERE t.relnamespace = 'public'::regnamespace AND i.indisvalid AND i.indisready
              AND (idx.relname <> 'ix_teacher_teaching_assignments_unique_scope'
                   OR (i.indisunique AND i.indnullsnotdistinct AND i.indpred IS NULL))
              AND (idx.relname <> 'ux_stage_rule_sets_active_year'
                   OR (i.indisunique AND i.indpred IS NOT NULL));
            """,
            static (objects, reader) => objects.Add(new SchemaObject(
                SchemaObjectKind.Index,
                reader.GetString(1),
                reader.GetString(0))),
            objects,
            ct).ConfigureAwait(false);
        await AddRowsAsync(
            connection,
            """
            SELECT t.relname, c.conname
            FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid
            WHERE t.relnamespace = 'public'::regnamespace AND c.contype <> 'n'
              AND c.convalidated AND c.conenforced
              AND (c.conname NOT IN ('fk_grades_annual_owner','fk_absences_annual_owner','fk_absence_days_annual_owner')
                   OR (c.confupdtype = 'c' AND c.confdeltype = 'r' AND c.confrelid = to_regclass('public.students')));
            """,
            static (objects, reader) => objects.Add(new SchemaObject(
                SchemaObjectKind.Constraint,
                reader.GetString(1),
                reader.GetString(0))),
            objects,
            ct).ConfigureAwait(false);
        await AddRowsAsync(
            connection,
            """
            SELECT t.relname, tr.tgname
            FROM pg_trigger tr
            JOIN pg_class t ON t.oid = tr.tgrelid
            WHERE t.relnamespace = 'public'::regnamespace AND NOT tr.tgisinternal
              AND tr.tgenabled IN ('O','A');
            """,
            static (objects, reader) => objects.Add(new SchemaObject(
                SchemaObjectKind.Trigger, reader.GetString(1), reader.GetString(0))),
            objects,
            ct).ConfigureAwait(false);
        await AddRowsAsync(
            connection,
            """
            SELECT c.collname
            FROM pg_collation c
            INNER JOIN pg_namespace n ON n.oid = c.collnamespace
            WHERE n.nspname = 'public';
            """,
            static (objects, reader) => objects.Add(new SchemaObject(SchemaObjectKind.Collation, reader.GetString(0), null)),
            objects,
            ct).ConfigureAwait(false);
        await AddRowsAsync(
            connection,
            """
            SELECT p.proname
            FROM pg_proc p
            INNER JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname = 'public';
            """,
            static (objects, reader) => objects.Add(new SchemaObject(SchemaObjectKind.Function, reader.GetString(0), null)),
            objects,
            ct).ConfigureAwait(false);
        return objects;
    }

    private static bool TryAddOperation(
        string migrationId,
        MigrationOperation operation,
        HashSet<SchemaObject> objects,
        out string? error)
    {
        error = null;
        switch (operation)
        {
            case SqlOperation when migrationId == SqlMigrationCatalog.OwnerMigration:
                SqlMigrationCatalog.AddOwnerObjects(objects);
                return true;
            case SqlOperation when migrationId == SqlMigrationCatalog.OperationalMigration:
                SqlMigrationCatalog.AddOperationalObjects(objects);
                return true;
            case SqlOperation when migrationId == SqlMigrationCatalog.FourSchoolRolesMigration:
                SqlMigrationCatalog.AddFourSchoolRolesObjects(objects);
                return true;
            case SqlOperation when migrationId == "20261214120000_0008_SchoolIdentity":
                objects.Add(new(SchemaObjectKind.Table, "school_identity.identity", null));
                return true;
            case SqlOperation when migrationId == "20261214130000_0009_TenantAuthSessions":
                SqlMigrationCatalog.AddTenantSessionObjects(objects);
                return true;
            case SqlOperation when migrationId == "20261214140000_0010_TemporaryPasswordExpiry":
                objects.Add(new(SchemaObjectKind.Column, "temporary_password_expires_at_utc", "users"));
                return true;
            case SqlOperation when migrationId == "20261215100000_0011_DirectorLicenseSessionBinding":
                SqlMigrationCatalog.AddDirectorLicenseSessionObjects(objects);
                return true;
            case CreateTableOperation create:
                return TryAddCreateTable(migrationId, create, objects, out error);
            case CreateIndexOperation index:
                return TryAddIndex(migrationId, index, objects, out error);
            case AddColumnOperation column:
                return TryAddNamed(migrationId, column.Schema, column.Table, column.Name, SchemaObjectKind.Column, objects, out error);
            case AddForeignKeyOperation foreignKey:
                return TryAddNamed(migrationId, foreignKey.Schema, foreignKey.Table, foreignKey.Name, SchemaObjectKind.Constraint, objects, out error);
            case AddPrimaryKeyOperation primaryKey:
                return TryAddKeyBackedByIndex(migrationId, primaryKey.Schema, primaryKey.Table, primaryKey.Name, objects, out error);
            case AddUniqueConstraintOperation unique:
                return TryAddKeyBackedByIndex(migrationId, unique.Schema, unique.Table, unique.Name, objects, out error);
            case AddCheckConstraintOperation check:
                return TryAddNamed(migrationId, check.Schema, check.Table, check.Name, SchemaObjectKind.Constraint, objects, out error);
            case AlterDatabaseOperation alter:
                AddCollations(alter, objects);
                error = null;
                return true;
            case EnsureSchemaOperation schema when IsPublicSchema(schema.Name):
                error = null;
                return true;
            default:
                error = $"Migration '{migrationId}' uses unsupported operation '{operation.GetType().Name}'.";
                return false;
        }
    }

    private static bool TryAddCreateTable(
        string migrationId,
        CreateTableOperation create,
        HashSet<SchemaObject> objects,
        out string? error)
    {
        if (!IsPublicSchema(create.Schema))
        {
            error = $"Migration '{migrationId}' creates table '{create.Name}' outside the public schema.";
            return false;
        }

        objects.Add(new SchemaObject(SchemaObjectKind.Table, create.Name, null));
        foreach (AddColumnOperation column in create.Columns)
        {
            if (string.IsNullOrEmpty(column.Name))
            {
                error = $"Migration '{migrationId}' creates table '{create.Name}' with an unnamed column.";
                return false;
            }

            objects.Add(new SchemaObject(SchemaObjectKind.Column, column.Name, create.Name));
        }

        if (create.PrimaryKey is not null
            && !TryAddKeyBackedByIndex(migrationId, create.Schema, create.Name, create.PrimaryKey.Name, objects, out error))
        {
            return false;
        }

        foreach (AddForeignKeyOperation foreignKey in create.ForeignKeys)
        {
            if (!TryAddNamed(migrationId, create.Schema, create.Name, foreignKey.Name, SchemaObjectKind.Constraint, objects, out error))
            {
                return false;
            }
        }

        foreach (AddUniqueConstraintOperation unique in create.UniqueConstraints)
        {
            if (!TryAddKeyBackedByIndex(migrationId, create.Schema, create.Name, unique.Name, objects, out error))
            {
                return false;
            }
        }

        foreach (AddCheckConstraintOperation check in create.CheckConstraints)
        {
            if (!TryAddNamed(migrationId, create.Schema, create.Name, check.Name, SchemaObjectKind.Constraint, objects, out error))
            {
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool TryAddIndex(
        string migrationId,
        CreateIndexOperation index,
        HashSet<SchemaObject> objects,
        out string? error)
    {
        if (!TryAddNamed(migrationId, index.Schema, index.Table, index.Name, SchemaObjectKind.Index, objects, out error))
        {
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryAddKeyBackedByIndex(
        string migrationId,
        string? schema,
        string? table,
        string? name,
        HashSet<SchemaObject> objects,
        out string? error)
    {
        if (!TryAddNamed(migrationId, schema, table, name, SchemaObjectKind.Constraint, objects, out error))
        {
            return false;
        }

        objects.Add(new SchemaObject(SchemaObjectKind.Index, name!, table));
        return true;
    }

    private static bool TryAddNamed(
        string migrationId,
        string? schema,
        string? table,
        string? name,
        SchemaObjectKind kind,
        HashSet<SchemaObject> objects,
        out string? error)
    {
        if (!IsPublicSchema(schema))
        {
            error = $"Migration '{migrationId}' places {kind} '{name}' outside the public schema.";
            return false;
        }

        if (string.IsNullOrEmpty(table) || string.IsNullOrEmpty(name))
        {
            error = $"Migration '{migrationId}' has an unnamed {kind}.";
            return false;
        }

        objects.Add(new SchemaObject(kind, name, table));
        error = null;
        return true;
    }

    private static void AddCollations(AlterDatabaseOperation alter, HashSet<SchemaObject> objects)
    {
        foreach (IAnnotation annotation in alter.GetAnnotations())
        {
            if (annotation.Name.StartsWith(CollationPrefix, StringComparison.Ordinal))
            {
                string name = annotation.Name[CollationPrefix.Length..];
                if (name.Length > 0)
                {
                    objects.Add(new SchemaObject(SchemaObjectKind.Collation, name, null));
                }
            }
        }
    }

    private static bool IsPublicSchema(string? schema) =>
        schema is null || string.Equals(schema, "public", StringComparison.Ordinal);

    private static bool IsInfrastructure(SchemaObject obj)
    {
        if (obj.Kind == SchemaObjectKind.Table)
        {
            return IsInfrastructureTable(obj.Name);
        }

        return obj.Table is not null && IsInfrastructureTable(obj.Table);
    }

    private static bool IsInfrastructureTable(string table) =>
        string.Equals(table, "__EFMigrationsHistory", StringComparison.Ordinal)
        || string.Equals(table, "__EFMigrationsLock", StringComparison.Ordinal);

    private static async Task AddRowsAsync(
        NpgsqlConnection connection,
        string sql,
        Action<HashSet<SchemaObject>, NpgsqlDataReader> add,
        HashSet<SchemaObject> objects,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            add(objects, reader);
        }
    }

    private static List<string> Cap(List<string> problems)
    {
        problems.Sort(StringComparer.Ordinal);
        if (problems.Count <= 8)
        {
            return problems;
        }

        int extra = problems.Count - 8;
        List<string> capped = problems.GetRange(0, 8);
        capped.Add(string.Create(CultureInfo.InvariantCulture, $"And {extra} more schema object mismatches."));
        return capped;
    }
}
