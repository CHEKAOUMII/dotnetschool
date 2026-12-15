using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Migrator;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Step-5 EF core against a throwaway SQLite school database (SQLite is the
/// automated-test provider per ADR-0003; the PostgreSQL-only identity and
/// config rows are covered by <see cref="SchoolSetupPostgresTests"/>).
/// </summary>
public sealed class SchoolSetupReferenceSeederTests
{
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);
    private const string Year = "2026/2027";

    private static SchoolSetupPlan Plan(string schoolName = "Demo School") =>
        new(
            TenantId: Guid.Parse("33333333-3333-3333-3333-333333333333"),
            ExpectedDatabaseName: "unused-sqlite",
            ProvisioningConnectionString: "unused-sqlite",
            SchoolName: schoolName,
            StorageRoot: Path.GetFullPath(Path.GetTempPath()),
            SchoolOfficialCode: "DEMO-001",
            SchoolYear: Year,
            TenantKind: "Production");

    [Fact]
    public async Task FreshDatabaseIsSeededWithReferencesYearIdentityAndOfficialRules()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToHeadAsync(path);

            SchoolReferenceStepResult result;
            await using (Pencil2DbContext db = CreateContext(path))
            {
                result = await SchoolReferenceSeeder.SeedAsync(db, Plan(), Clock);
            }

            Assert.True(result.Succeeded, string.Join("; ", result.Errors));
            Assert.Equal(Year, result.SchoolYear);
            Assert.True(result.YearCreated);
            Assert.Equal(3, result.IdentityValuesWritten);
            Assert.True(result.LookupInserted > 0, "lookup seed inserted nothing");
            Assert.True(result.RuleSetCreated);
            Assert.True(result.RulesInserted > 0, "official rules inserted nothing");
            Assert.True(result.RuleSetId > 0);

            await using Pencil2DbContext verify = CreateContext(path);
            Assert.Equal(
                LookupSeedData.Cycles.Count,
                await verify.Cycles.IgnoreQueryFilters().CountAsync(c => c.Code != "*"));
            Assert.True(
                await verify.EducationSubjects.IgnoreQueryFilters().CountAsync() >= LookupSeedData.Subjects.Count);

            SchoolYearRow yearRow = await verify.SchoolYears.AsNoTracking().SingleAsync();
            Assert.Equal(Year, yearRow.SchoolYear);
            Assert.Equal(new DateOnly(2026, 8, 1), yearRow.StartDate);
            Assert.Equal(new DateOnly(2027, 7, 31), yearRow.EndDate);
            Assert.Equal(SchoolYearState.Active, yearRow.State);

            Dictionary<string, string> identity = await verify.SchoolIdentity
                .AsNoTracking()
                .ToDictionaryAsync(row => row.Key, row => row.Value);
            Assert.Equal("Demo School", identity[SchoolIdentityKeys.SchoolName]);
            Assert.Equal("DEMO-001", identity[SchoolIdentityKeys.SchoolCode]);
            Assert.Equal(Year, identity[SchoolIdentityKeys.SchoolYear]);

            Assert.True(await verify.RuleSets.AsNoTracking()
                .AnyAsync(set => set.Id == result.RuleSetId && set.SchoolYear == Year && set.Status == "active"));
            Assert.True(await verify.CoefficientRules.AsNoTracking()
                .AnyAsync(rule => rule.RuleSetId == result.RuleSetId));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task SecondSeedOfTheSamePlanIsANoOp()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToHeadAsync(path);

            SchoolReferenceStepResult first;
            await using (Pencil2DbContext db = CreateContext(path))
            {
                first = await SchoolReferenceSeeder.SeedAsync(db, Plan(), Clock);
            }

            Assert.True(first.Succeeded, string.Join("; ", first.Errors));

            SchoolReferenceStepResult second;
            await using (Pencil2DbContext db = CreateContext(path))
            {
                second = await SchoolReferenceSeeder.SeedAsync(db, Plan(), Clock);
            }

            Assert.True(second.Succeeded, string.Join("; ", second.Errors));
            Assert.False(second.YearCreated);
            Assert.Equal(0, second.IdentityValuesWritten);
            Assert.Equal(0, second.LookupInserted);
            Assert.False(second.RuleSetCreated);
            Assert.Equal(0, second.RulesInserted);
            Assert.Equal(first.RuleSetId, second.RuleSetId);

            await using Pencil2DbContext verify = CreateContext(path);
            Assert.Equal(1, await verify.SchoolYears.AsNoTracking().CountAsync());
            Assert.Equal(1, await verify.RuleSets.AsNoTracking().CountAsync(set => set.Status == "active"));
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ExistingSchoolDataRefusesSeedingBeforeAnyWrite()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToHeadAsync(path);
            // Raw SQL on purpose: the foreign row simulates an adopted/live
            // school database, bypassing EF write guards exactly like a real
            // pre-existing database would present itself to the seeder.
            await ExecuteSqlAsync(
                path,
                """
                INSERT INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
                VALUES ('primary', 'الابتدائي', 1, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');
                INSERT INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, seed_version, created_at, updated_at)
                VALUES ('1AP', 'primary', 'الأول', 1, 1, 0, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');
                INSERT INTO sections
                    (section_code, raw_name, normalized_name, cycle_code, level_code, school_year, is_active, normalizer_version, created_at, updated_at)
                VALUES
                    ('1APIC-1', '1APIC-1', '1apic-1', 'primary', '1AP', '2026/2027', 1, 1, '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');
                """);

            SchoolReferenceStepResult result;
            await using (Pencil2DbContext db = CreateContext(path))
            {
                result = await SchoolReferenceSeeder.SeedAsync(db, Plan(), Clock);
            }

            Assert.False(result.Succeeded);
            Assert.Contains(
                result.Errors,
                error => error.Contains(SchoolSetupErrorCodes.ForeignDataPresent, StringComparison.Ordinal)
                    && error.Contains("sections", StringComparison.Ordinal));

            await using Pencil2DbContext verify = CreateContext(path);
            // Nothing was seeded: only the manually inserted cycle exists,
            // no calendar row and no document identity were written.
            Assert.Equal(1, await verify.Cycles.IgnoreQueryFilters().CountAsync());
            Assert.Equal(0, await verify.SchoolYears.AsNoTracking().CountAsync());
            Assert.Equal(0, await verify.SchoolIdentity.AsNoTracking().CountAsync());
            Assert.Equal(0, await verify.RuleSets.AsNoTracking().CountAsync());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ConflictingDocumentIdentityIsRefusedBeforeAnyWrite()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToHeadAsync(path);
            await ExecuteSqlAsync(
                path,
                "INSERT INTO school_identity (key, value) VALUES ('school_name', 'Another School');");

            SchoolReferenceStepResult result;
            await using (Pencil2DbContext db = CreateContext(path))
            {
                result = await SchoolReferenceSeeder.SeedAsync(db, Plan(), Clock);
            }

            Assert.False(result.Succeeded);
            Assert.Contains(
                result.Errors,
                error => error.Contains(SchoolSetupErrorCodes.IdentityValueConflict, StringComparison.Ordinal));

            await using Pencil2DbContext verify = CreateContext(path);
            Assert.Equal(0, await verify.Cycles.IgnoreQueryFilters().CountAsync());
            Assert.Equal(0, await verify.SchoolYears.AsNoTracking().CountAsync());
            Assert.Equal(
                "Another School",
                await verify.SchoolIdentity.AsNoTracking()
                    .Where(row => row.Key == SchoolIdentityKeys.SchoolName)
                    .Select(row => row.Value)
                    .SingleAsync());
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task ConflictingCalendarDatesAreRefusedBeforeAnyWrite()
    {
        string path = NewTempPath();
        try
        {
            await MigrateToHeadAsync(path);
            await ExecuteSqlAsync(
                path,
                """
                INSERT INTO school_years (school_year, state, start_date, end_date, created_at, updated_at)
                VALUES ('2026/2027', 'preparing', '2026-09-01', '2027-07-31', '2026-09-01T00:00:00.000Z', '2026-09-01T00:00:00.000Z');
                """);

            SchoolReferenceStepResult result;
            await using (Pencil2DbContext db = CreateContext(path))
            {
                result = await SchoolReferenceSeeder.SeedAsync(db, Plan(), Clock);
            }

            Assert.False(result.Succeeded);
            Assert.Contains(
                result.Errors,
                error => error.Contains(SchoolSetupErrorCodes.IdentityValueConflict, StringComparison.Ordinal));
            Assert.Equal(0, result.IdentityValuesWritten);

            await using Pencil2DbContext verify = CreateContext(path);
            Assert.Equal(0, await verify.Cycles.IgnoreQueryFilters().CountAsync());
            Assert.Equal(
                new DateOnly(2026, 9, 1),
                (await verify.SchoolYears.AsNoTracking().SingleAsync()).StartDate);
        }
        finally
        {
            DeleteDatabase(path);
        }
    }

    private static async Task ExecuteSqlAsync(string path, string sql)
    {
        SqliteSourceInspector.EnsureInitialized();
        await using SqliteConnection connection = new($"Data Source={path}");
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }

    private static string NewTempPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-school-setup-{Guid.NewGuid():N}.db");

    private static Pencil2DbContext CreateContext(string path)
    {
        SqliteSourceInspector.EnsureInitialized();
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite($"Data Source={path}")
            .Options;
        return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
    }

    private static async Task MigrateToHeadAsync(string path)
    {
        await using Pencil2DbContext db = CreateContext(path);
        await db.Database.MigrateAsync();
        SqliteConnection.ClearAllPools();
    }

    private static void DeleteDatabase(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (string candidate in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }
}
