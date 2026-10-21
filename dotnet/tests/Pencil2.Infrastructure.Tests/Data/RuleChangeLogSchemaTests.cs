// Task 3 schema tests: stage_rule_sets.seed_version + the append-only rule_change_log
// table (no FKs by design, action CHECK, changed_at UTC TEXT). Model assertions use a
// bare production context like FkMatrixTests.ProductionModel; runtime assertions use
// the encrypted temp-db factory like LookupPlumbingTests.

using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class RuleChangeLogSchemaTests
{
    private const string Year = "2025/2026";

    private static Pencil2DbContext ProductionContext() =>
        new(new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options);

    private static IEntityType RequireEntityType(IModel model, Type clrType)
    {
        IEntityType? entityType = model.FindEntityType(clrType);
        Assert.NotNull(entityType);
        return entityType;
    }

    [Fact]
    public void ProductionModelMapsRuleChangeLogAndSeedVersionColumn()
    {
        using Pencil2DbContext db = ProductionContext();

        // DbSet is registered (Set<T> throws when T is absent from the model).
        Assert.NotNull(db.RuleChangeLogs);

        // Relational metadata (table/column names, CHECKs, converters) lives only in
        // the design-time model; DbContext.Model is read-optimized in EF Core 10.
        IModel model = db.GetService<IDesignTimeModel>().Model;
        IEntityType logType = RequireEntityType(model, typeof(RuleChangeLog));
        Assert.Equal("rule_change_log", logType.GetTableName());

        // changed_at follows the DbContext UTC-TEXT conventions (no manual converter).
        IProperty changedAt = Assert.IsAssignableFrom<IProperty>(
            logType.FindProperty(nameof(RuleChangeLog.ChangedAt)));
        Assert.Equal("changed_at", changedAt.GetColumnName());
        Assert.Equal("TEXT", changedAt.GetColumnType());
        Assert.IsType<UtcTextValueConverter>(changedAt.GetValueConverter());

        IProperty entityKey = Assert.IsAssignableFrom<IProperty>(
            logType.FindProperty(nameof(RuleChangeLog.EntityKey)));
        Assert.False(entityKey.IsNullable);
        IProperty action = Assert.IsAssignableFrom<IProperty>(
            logType.FindProperty(nameof(RuleChangeLog.Action)));
        Assert.Equal("action", action.GetColumnName());

        ICheckConstraint actionCheck = Assert.Single(
            logType.GetCheckConstraints(), c => c.Name == "CK_rule_change_log_action");
        foreach (string allowed in RuleChangeActions.All)
        {
            Assert.Contains("'" + allowed + "'", actionCheck.Sql, StringComparison.Ordinal);
        }

        Assert.Contains(
            logType.GetIndexes(),
            index => index.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(RuleChangeLog.ChangedAt) }));
        Assert.Contains(
            logType.GetIndexes(),
            index => index.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(RuleChangeLog.TableName) }));
        Assert.Contains(
            logType.GetIndexes(),
            index => index.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(RuleChangeLog.RuleSetId) }));

        // stage_rule_sets gains a nullable INTEGER seed_version column; its existing
        // unique key/index survive the baseline regeneration.
        IEntityType ruleSetType = RequireEntityType(model, typeof(RuleSet));
        Assert.Equal("stage_rule_sets", ruleSetType.GetTableName());
        IProperty seedVersion = Assert.IsAssignableFrom<IProperty>(
            ruleSetType.FindProperty(nameof(RuleSet.SeedVersion)));
        Assert.Equal("seed_version", seedVersion.GetColumnName());
        Assert.Equal(typeof(int?), seedVersion.ClrType);
        Assert.True(seedVersion.IsNullable);
        Assert.Equal("INTEGER", seedVersion.GetColumnType());
        Assert.Contains(
            ruleSetType.GetIndexes(),
            index => index.IsUnique
                && index.Properties.Select(p => p.Name)
                    .SequenceEqual(new[] { nameof(RuleSet.SchoolYear), nameof(RuleSet.Revision) }));
    }

    [Fact]
    public void RuleChangeLogHasNoForeignKeys()
    {
        using Pencil2DbContext db = ProductionContext();
        IModel model = db.GetService<IDesignTimeModel>().Model;
        IEntityType logType = RequireEntityType(model, typeof(RuleChangeLog));

        // Append-only history: the log must never reference (or be referenced by) a
        // row, so deleting a rule set cannot remove or block its entries.
        Assert.Empty(logType.GetForeignKeys());
        Assert.Empty(logType.GetReferencingForeignKeys());
    }

    [Fact]
    public async Task RuleChangeLogRoundTripsAllFields()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            DateTime changedAt = new(2026, 3, 4, 5, 6, 7, 123, DateTimeKind.Utc);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.RuleChangeLogs.Add(new RuleChangeLog
                {
                    ChangedAt = changedAt,
                    ChangedBy = "principal",
                    TableName = "subject_coefficients",
                    RuleSetId = 7,
                    EntityKey = """{"cycle_code":"Q","level_code":"TC","stream_code":"*","subject_code":"MATH"}""",
                    Action = RuleChangeActions.UpsertCustom,
                    OldValue = """{"coefficient":2}""",
                    NewValue = """{"coefficient":4}""",
                    Reason = "local correction",
                    MemoRef = "memo-2026-17",
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleChangeLog row = await db.RuleChangeLogs.AsNoTracking().SingleAsync();
                Assert.Equal(changedAt, row.ChangedAt);
                Assert.Equal(DateTimeKind.Utc, row.ChangedAt.Kind);
                Assert.Equal("principal", row.ChangedBy);
                Assert.Equal("subject_coefficients", row.TableName);
                Assert.Equal(7, row.RuleSetId!.Value);
                Assert.Equal(
                    """{"cycle_code":"Q","level_code":"TC","stream_code":"*","subject_code":"MATH"}""",
                    row.EntityKey);
                Assert.Equal(RuleChangeActions.UpsertCustom, row.Action);
                Assert.Equal("""{"coefficient":2}""", row.OldValue);
                Assert.Equal("""{"coefficient":4}""", row.NewValue);
                Assert.Equal("local correction", row.Reason);
                Assert.Equal("memo-2026-17", row.MemoRef);

                // The column really is canonical UTC ISO-8601 TEXT.
                await db.Database.OpenConnectionAsync();
                await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = "SELECT changed_at FROM rule_change_log;";
                Assert.Equal("2026-03-04T05:06:07.123Z", await command.ExecuteScalarAsync() as string);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task RuleChangeLogActionCheckRejectsUnknownValue()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.EnsureCreatedAsync();
            RuleChangeLog row = NewLog(RuleChangeActions.UpsertCustom);
            row.Action = "bogus_action";
            db.RuleChangeLogs.Add(row);

            DbUpdateException ex = await Assert.ThrowsAsync<DbUpdateException>(
                () => db.SaveChangesAsync());
            Assert.Contains("CHECK", ex.InnerException?.Message ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task RuleChangeLogActionCheckAcceptsEveryKnownValue()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                foreach (string action in RuleChangeActions.All)
                {
                    db.RuleChangeLogs.Add(NewLog(action));
                }

                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                List<string> stored = await db.RuleChangeLogs
                    .AsNoTracking()
                    .Select(r => r.Action)
                    .ToListAsync();
                Assert.Equal(
                    RuleChangeActions.All.OrderBy(a => a, StringComparer.Ordinal),
                    stored.OrderBy(a => a, StringComparer.Ordinal));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ForeignKeyCheckIsEmptyWithActiveRuleSetAndLogRow()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.EnsureCreatedAsync();
            db.RuleSets.Add(new RuleSet
            {
                SchoolYear = Year, Revision = 1, Status = "active", Reason = "seeds", SeedVersion = 2,
            });
            await db.SaveChangesAsync();
            int ruleSetId = (await db.RuleSets.AsNoTracking().SingleAsync()).Id;
            RuleChangeLog row = NewLog(RuleChangeActions.SeedUpdate);
            row.RuleSetId = ruleSetId;
            db.RuleChangeLogs.Add(row);
            await db.SaveChangesAsync();

            await db.Database.OpenConnectionAsync();
            await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA foreign_key_check;";
            await using DbDataReader reader = await command.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task RuleSetSeedVersionPersistsAndDefaultsToNull()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                db.RuleSets.Add(new RuleSet { SchoolYear = Year, Revision = 1, Reason = "legacy" });
                db.RuleSets.Add(new RuleSet
                {
                    SchoolYear = Year, Revision = 2, Reason = "seeds", SeedVersion = 2,
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet legacy = await db.RuleSets.AsNoTracking().SingleAsync(r => r.Revision == 1);
                Assert.Null(legacy.SeedVersion);
                RuleSet provisioned = await db.RuleSets.AsNoTracking().SingleAsync(r => r.Revision == 2);
                Assert.Equal(2, provisioned.SeedVersion!.Value);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static RuleChangeLog NewLog(string action) => new()
    {
        ChangedAt = new DateTime(2026, 3, 4, 5, 6, 7, 0, DateTimeKind.Utc),
        ChangedBy = "system",
        TableName = "subject_coefficients",
        EntityKey = """{"cycle_code":"Q","level_code":"TC","stream_code":"*","subject_code":"MATH"}""",
        Action = action,
    };

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-rulex-" + Guid.NewGuid().ToString("N") + ".db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true), dbPath);
    }

    private static void DeleteDatabase(string dbPath)
    {
        // Scoped pool reset: ClearAllPools() would race parallel test classes that are
        // opening their own connections in the same process.
        using (SqliteConnection poolKey = new(SqliteConnectionFactory.BuildConnectionString(dbPath)))
        {
            SqliteConnection.ClearPool(poolKey);
        }

        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
