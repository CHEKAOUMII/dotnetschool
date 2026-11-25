namespace Pencil2.Infrastructure.Migrations;

internal static class SchemaIntegrityMigrationHistory
{
    internal const string PreviousIndexMigration = "20261116223000_0025_SchemaDriftAndUniqueIndexes";
    private const string PreviousCompositeKeyMigration = "20261116223500_0026_CompositeAnnualForeignKeys";

    internal const string IndexMigration = "20261116223000_0025_SchemaDriftAndUniqueIndexesRevised";
    internal const string CompositeKeyMigration = "20261116223500_0026_CompositeAnnualForeignKeysRevised";

    internal static bool IsSuperseded(string migrationId) =>
        migrationId is PreviousIndexMigration or PreviousCompositeKeyMigration;

    // Also guard EF tools and generated upgrade scripts, which bypass app startup.
    internal const string RefuseSupersededMigrationsSql = $$"""
        CREATE TEMP TABLE "_pencil2_schema_integrity_history_guard" ("found" INTEGER NOT NULL);
        CREATE TEMP TRIGGER "_pencil2_schema_integrity_history_refusal"
        BEFORE INSERT ON temp."_pencil2_schema_integrity_history_guard"
        BEGIN
            SELECT RAISE(ABORT, 'PENCIL2_SUPERSEDED_SCHEMA_INTEGRITY: Restore a backup made before migration 0025 or use a separately validated forward repair.');
        END;
        INSERT INTO temp."_pencil2_schema_integrity_history_guard" ("found")
        SELECT 1 FROM main."__EFMigrationsHistory"
        WHERE "MigrationId" IN ('{{PreviousIndexMigration}}', '{{PreviousCompositeKeyMigration}}')
        LIMIT 1;
        DROP TABLE temp."_pencil2_schema_integrity_history_guard";
        """;
}
