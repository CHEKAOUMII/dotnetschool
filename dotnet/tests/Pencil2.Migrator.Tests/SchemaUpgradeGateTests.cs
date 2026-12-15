using Pencil2.Infrastructure.Data;
using Pencil2.Migrator;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class SchemaUpgradeGateTests
{
    private static readonly string[] Known =
    [
        "20261208200844_0001_PostgreSqlBaseline",
        "20261209214628_0002_GradeRecordConcurrencyToken",
    ];

    [Fact]
    public void EmptyHistoryWithMigrationTablesIsRefusedWithoutUsingATableCount()
    {
        SchemaHistoryDecision one = SchemaHistoryGate.Evaluate(Known, [], ["cycles"]);
        SchemaHistoryDecision many = SchemaHistoryGate.Evaluate(
            Known,
            [],
            ["cycles", "grades", "grade_import_changes", "students"]);

        Assert.Equal(SchemaHistoryRefusal.UnrecognizedPopulatedSchema, one.Refusal);
        Assert.Equal(SchemaHistoryRefusal.UnrecognizedPopulatedSchema, many.Refusal);
        Assert.Contains("cycles", one.Detail, StringComparison.Ordinal);
        Assert.Contains("will not guess a version", one.Detail, StringComparison.Ordinal);
        Assert.Contains("cycles", many.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("4", many.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyHistoryAndNoMigrationTablesIsAllowed()
    {
        SchemaHistoryDecision decision = SchemaHistoryGate.Evaluate(Known, [], []);

        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void AppliedPrefixIsAllowedAndAGapIsRefused()
    {
        SchemaHistoryDecision prefix = SchemaHistoryGate.Evaluate(Known, [Known[0]], []);
        SchemaHistoryDecision gap = SchemaHistoryGate.Evaluate(Known, [Known[1]], []);

        Assert.True(prefix.IsAllowed);
        Assert.Equal(SchemaHistoryRefusal.HistoryNotPrefix, gap.Refusal);
        Assert.Contains(Known[0], gap.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownNewerHistoryIsRefusedAndAnOlderUnknownIdIsUnrecognized()
    {
        SchemaHistoryDecision newer = SchemaHistoryGate.Evaluate(
            Known,
            [Known[0], "20990101000000_9999_NotInThisBuild"],
            []);
        SchemaHistoryDecision older = SchemaHistoryGate.Evaluate(
            Known,
            ["20000101000000_0000_NotInThisBuild"],
            []);

        Assert.Equal(SchemaHistoryRefusal.UnknownNewerHistory, newer.Refusal);
        Assert.Contains("20990101000000_9999_NotInThisBuild", newer.Detail, StringComparison.Ordinal);
        Assert.Equal(SchemaHistoryRefusal.UnrecognizedHistory, older.Refusal);
    }

    [Fact]
    public void ApplySchemaRejectsSourceDatabaseCopyAndTruncateOptions()
    {
        Assert.False(ApplySchemaArguments.TryParse(["--sqlite", "school.db"], out _, out string? sqliteError));
        Assert.Contains("does not accept", sqliteError, StringComparison.Ordinal);

        Assert.False(ApplySchemaArguments.TryParse(["--truncate-target"], out _, out string? truncateError));
        Assert.Contains("truncate", truncateError, StringComparison.OrdinalIgnoreCase);

        Assert.False(ApplySchemaArguments.TryParse(["--apply-migrations"], out _, out string? applyError));
        Assert.Contains("does not accept", applyError, StringComparison.Ordinal);

        Assert.False(ApplySchemaArguments.TryParse(["--dry-run", "true"], out _, out string? flagError));
        Assert.Contains("does not take a value", flagError, StringComparison.Ordinal);
    }

    [Fact]
    public void ApplySchemaAcceptsDryRunAndMigrationOwnerEnvironment()
    {
        Assert.True(ApplySchemaArguments.TryParse([], out ApplySchemaArguments? defaults, out string? error));
        Assert.Null(error);
        Assert.False(defaults.DryRun);
        Assert.Equal(ApplySchemaArguments.DefaultPostgresEnvironment, defaults.PostgresEnvironment);

        Assert.True(
            ApplySchemaArguments.TryParse(
                ["--dry-run", "--postgres-env", "PENCIL2_SCHEMA_CS", "--report-out", "schema.json"],
                out ApplySchemaArguments? parsed,
                out error));
        Assert.Null(error);
        Assert.True(parsed.DryRun);
        Assert.Equal("PENCIL2_SCHEMA_CS", parsed.PostgresEnvironment);
        Assert.Equal("schema.json", parsed.ReportOut);
    }

    [Fact]
    public void GradeRecordConcurrencyMigrationHasNoSchemaOperations()
    {
        SchemaOperationSet set = DesignTimeMigrations.Load();

        Assert.True(set.Unsupported is null, set.Unsupported);
        string concurrencyId = Assert.Single(
            set.MigrationIds,
            id => id.EndsWith("_0002_GradeRecordConcurrencyToken", StringComparison.Ordinal));
        Assert.Equal(0, set.UpOperationCounts[concurrencyId]);
        Assert.Empty(set.ObjectsByMigration[concurrencyId]);

        string baselineId = Assert.Single(
            set.MigrationIds,
            id => id.EndsWith("_0001_PostgreSqlBaseline", StringComparison.Ordinal));
        HashSet<SchemaObject> baseline = set.ObjectsByMigration[baselineId];
        Assert.Contains(baseline, obj => obj.Kind == SchemaObjectKind.Table && obj.Name == "grades");
        Assert.Contains(baseline, obj => obj.Kind == SchemaObjectKind.Table && obj.Name == "grade_import_changes");
        Assert.Contains(
            baseline,
            obj => obj.Kind == SchemaObjectKind.Index
                && obj.Table == "cycles"
                && obj.Name == "IX_cycles_is_active_sort_order");
        Assert.Contains(baseline, obj => obj.Kind == SchemaObjectKind.Collation && obj.Name == "pencil2_nocase");
        if (set.ObjectsByMigration.TryGetValue(SqlMigrationCatalog.OwnerMigration, out HashSet<SchemaObject>? owner))
        {
            Assert.Contains(owner, obj => obj.Kind == SchemaObjectKind.Constraint && obj.Name == "fk_grades_annual_owner" && obj.Table == "grades");
            Assert.Contains(owner, obj => obj.Kind == SchemaObjectKind.Trigger && obj.Name == "grade_code_revision" && obj.Table == "grades");
            Assert.Contains(owner, obj => obj.Kind == SchemaObjectKind.Function && obj.Name == "pencil2_grade_code_revision");
        }

        if (set.ObjectsByMigration.TryGetValue(SqlMigrationCatalog.OperationalMigration, out HashSet<SchemaObject>? operational))
        {
            Assert.Contains(operational, obj => obj.Kind == SchemaObjectKind.Table && obj.Name == "server_sessions");
            Assert.Contains(operational, obj => obj.Kind == SchemaObjectKind.Index && obj.Name == "ix_server_sessions_user_id");
        }
    }
}

internal static class DesignTimeMigrations
{
    public static SchemaOperationSet Load()
    {
        using Pencil2DbContext context = PostgresMigrationContext.Create(
            "Host=127.0.0.1;Port=1;Database=pencil2_schema_design;Username=pencil2;Password=unused");
        return SchemaOperationReader.Read(context);
    }
}
