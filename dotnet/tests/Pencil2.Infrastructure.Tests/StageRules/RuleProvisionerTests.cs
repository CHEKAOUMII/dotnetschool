// Task 4 tests: the provisioner creates one active official rule set for a school
// year, is idempotent, syncs only official rows on a seed-version bump (custom rows
// and other years stay untouched), treats a blank year as a no-op, and rolls the
// whole transaction back when a write fails mid-provision. Temp encrypted SQLite via
// Pencil2DbContextFactory, like LookupPlumbingTests; the rollback test uses a bare
// options builder so it can register the failing command interceptor.

using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class RuleProvisionerTests
{
    private const string Year = "2025/2026";
    private const string PreviousYear = "2024/2025";
    private const int ExpectedCoefficientCount = 245;
    private const int ExpectedExamCountRows = 132;
    private const int ExpectedWeightCount = 135;

    [Fact]
    public async Task FreshYearIsProvisionedWithEveryOfficialRow()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            Assert.True(result.CreatedSet);
            Assert.Equal(3, result.SeedVersion);
            Assert.Equal(
                ExpectedCoefficientCount + ExpectedExamCountRows + ExpectedWeightCount,
                result.Inserted);
            Assert.Equal(0, result.Updated);
            Assert.Equal(0, result.Deleted);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet set = await db.RuleSets.AsNoTracking().SingleAsync();
                Assert.Equal(Year, set.SchoolYear);
                Assert.Equal(1, set.Revision);
                Assert.Equal(RuleSetStatuses.Active, set.Status);
                Assert.Equal("system", set.CreatedBy);
                Assert.Equal("بذور رسمية v3", set.Reason);
                Assert.Equal(3, set.SeedVersion ?? 0);

                Assert.Equal(
                    ExpectedCoefficientCount,
                    await db.CoefficientRules.CountAsync(
                        row => row.RuleSetId == set.Id && row.Source == RuleSource.Official));
                Assert.Equal(
                    ExpectedExamCountRows,
                    await db.ExamCountRules.CountAsync(
                        row => row.RuleSetId == set.Id && row.Source == RuleSource.Official));
                Assert.Equal(
                    ExpectedWeightCount,
                    await db.SubjectWeightRules.CountAsync(
                        row => row.RuleSetId == set.Id && row.Source == RuleSource.Official));
                Assert.Equal(0, await db.CoefficientRules.CountAsync(row => row.Source == RuleSource.Custom));

                RuleChangeLog log = await db.RuleChangeLogs.AsNoTracking().SingleAsync();
                Assert.Equal(RuleChangeActions.SeedUpdate, log.Action);
                Assert.Equal("stage_rule_sets", log.TableName);
                Assert.Equal(set.Id, log.RuleSetId ?? 0);
                Assert.Equal("system", log.ChangedBy);
                Assert.Equal("بذور رسمية v3", log.Reason);

                using JsonDocument key = JsonDocument.Parse(log.EntityKey);
                Assert.Equal(Year, key.RootElement.GetProperty("school_year").GetString());
                Assert.Equal(1, key.RootElement.GetProperty("revision").GetInt32());

                Assert.NotNull(log.NewValue);
                using JsonDocument value = JsonDocument.Parse(log.NewValue);
                Assert.Equal(ExpectedCoefficientCount, value.RootElement.GetProperty("coefficients").GetInt32());
                Assert.Equal(ExpectedExamCountRows, value.RootElement.GetProperty("exam_counts").GetInt32());
                Assert.Equal(ExpectedWeightCount, value.RootElement.GetProperty("weights").GetInt32());
                Assert.Equal(3, value.RootElement.GetProperty("seed_version").GetInt32());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SecondProvisionOfTheSameYearIsANoOp()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            RuleProvisionResult first;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                first = await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            DateTime provisionedAt;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                provisionedAt = (await db.RuleSets.AsNoTracking().SingleAsync()).UpdatedAt;
            }

            RuleProvisionResult second;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                second = await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            Assert.False(second.CreatedSet);
            Assert.Equal(first.RuleSetId, second.RuleSetId);
            Assert.Equal(0, second.Inserted);
            Assert.Equal(0, second.Updated);
            Assert.Equal(0, second.Deleted);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Equal(1, await db.RuleSets.CountAsync());
                Assert.Equal(1, await db.RuleChangeLogs.CountAsync());
                Assert.Equal(
                    ExpectedCoefficientCount + ExpectedExamCountRows + ExpectedWeightCount,
                    await db.CoefficientRules.CountAsync()
                        + await db.ExamCountRules.CountAsync()
                        + await db.SubjectWeightRules.CountAsync());
                Assert.Equal(provisionedAt, (await db.RuleSets.AsNoTracking().SingleAsync()).UpdatedAt);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task VersionBumpUpdatesOfficialRowsAndKeepsCustomRows()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            // A local correction for a DIFFERENT natural key: the bump must not touch it.
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet previous = await db.RuleSets.SingleAsync();
                RuleSet set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, "principal", "custom", default);
                db.CoefficientRules.Add(new CoefficientRule
                {
                    RuleSetId = set.Id,
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "TC",
                    StreamCode = "TCLSH",
                    SubjectCode = "MATH",
                    Coefficient = 9,
                    Source = RuleSource.Custom,
                    UpdatedBy = "principal",
                    Reason = "custom",
                });
                await RuleRevisionPublisher.PublishAsync(db, set, previous, default);
            }

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, Year, BumpedSnapshot(5, 4));
            }

            Assert.False(result.CreatedSet);
            Assert.Equal(0, result.Inserted);
            Assert.Equal(1, result.Updated);
            Assert.Equal(0, result.Deleted);
            Assert.Equal(4, result.SeedVersion);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet set = await db.RuleSets.AsNoTracking().SingleAsync(row => row.Status == RuleSetStatuses.Active);
                Assert.Equal(4, set.SeedVersion ?? 0);
                Assert.Equal("بذور رسمية v4", set.Reason);
                RuleSet previous = await db.RuleSets.AsNoTracking().SingleAsync(row => row.Revision == set.Revision - 1);
                Assert.Equal(RuleSetStatuses.Closed, previous.Status);
                Assert.Equal(4, await db.CoefficientRules.Where(row => row.RuleSetId == previous.Id
                    && row.StreamCode == "TCS" && row.SubjectCode == "MATH" && row.Source == RuleSource.Official)
                    .Select(row => row.Coefficient).SingleAsync());

                CoefficientRule official = await db.CoefficientRules.SingleAsync(row =>
                    row.RuleSetId == set.Id && row.Source == RuleSource.Official
                    && row.CycleCode == CycleCodes.Qualifiant
                    && row.LevelCode == "TC"
                    && row.StreamCode == "TCS"
                    && row.SubjectCode == "MATH");
                Assert.Equal(5, official.Coefficient);
                Assert.Equal("system", official.UpdatedBy);
                Assert.Equal("بذور رسمية", official.Reason);

                CoefficientRule custom = await db.CoefficientRules.SingleAsync(
                    row => row.RuleSetId == set.Id && row.Source == RuleSource.Custom);
                Assert.Equal(9, custom.Coefficient);
                Assert.Equal("principal", custom.UpdatedBy);
                Assert.Equal("custom", custom.Reason);

                List<RuleChangeLog> logs = await db.RuleChangeLogs.AsNoTracking()
                    .Where(row => row.TableName == "subject_coefficients")
                    .ToListAsync();
                RuleChangeLog update = Assert.Single(logs);
                Assert.Equal(RuleChangeActions.SeedUpdate, update.Action);
                Assert.Equal("تحديث البذور v3→v4", update.Reason);
                Assert.Equal(set.Id, update.RuleSetId ?? 0);

                using JsonDocument key = JsonDocument.Parse(update.EntityKey);
                Assert.Equal("TCS", key.RootElement.GetProperty("stream_code").GetString());
                Assert.Equal("MATH", key.RootElement.GetProperty("subject_code").GetString());
                Assert.Equal("TC", key.RootElement.GetProperty("level_code").GetString());

                Assert.NotNull(update.OldValue);
                using JsonDocument oldValue = JsonDocument.Parse(update.OldValue);
                Assert.Equal(4, oldValue.RootElement.GetProperty("coefficient").GetInt32());

                Assert.NotNull(update.NewValue);
                using JsonDocument newValue = JsonDocument.Parse(update.NewValue);
                Assert.Equal(5, newValue.RootElement.GetProperty("coefficient").GetInt32());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task PreviousYearSetIsNeverTouchedByTheCurrentYearBump()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, PreviousYear);
            }

            int previousSetId;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                previousSetId = (await db.RuleSets.AsNoTracking().SingleAsync()).Id;
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, Year, BumpedSnapshot(5, 4));
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet previous = await db.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.SchoolYear == PreviousYear);
                Assert.Equal(previousSetId, previous.Id);
                Assert.Equal(3, previous.SeedVersion ?? 0);

                CoefficientRule previousMath = await db.CoefficientRules.AsNoTracking().SingleAsync(row =>
                    row.RuleSetId == previous.Id
                    && row.Source == RuleSource.Official
                    && row.CycleCode == CycleCodes.Qualifiant
                    && row.LevelCode == "TC"
                    && row.StreamCode == "TCS"
                    && row.SubjectCode == "MATH");
                Assert.Equal(4, previousMath.Coefficient);
                Assert.Equal(1, await db.RuleChangeLogs.CountAsync(row => row.RuleSetId == previous.Id));

                RuleSet current = await db.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.SchoolYear == Year);
                Assert.Equal(4, current.SeedVersion ?? 0);
                Assert.Equal(1, await db.RuleSets.CountAsync(row => row.SchoolYear == PreviousYear));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task VersionBumpInsertsNewKeysAndSoftDeletesRetiredOnes()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            RuleProvisionResult bump;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                bump = await RuleProvisioner.EnsureYearAsync(db, Year, SnapshotWithTechnologyMoved(4));
            }

            Assert.Equal(1, bump.Inserted);
            Assert.Equal(0, bump.Updated);
            Assert.Equal(1, bump.Deleted);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                Assert.Equal(0, await db.CoefficientRules.CountAsync(row =>
                    row.RuleSetId == bump.RuleSetId && row.Source == RuleSource.Official
                    && row.CycleCode == CycleCodes.Collegial
                    && row.LevelCode == "3APIC"
                    && row.SubjectCode == "TECHNOLOGY"));
                Assert.Equal(1, await db.CoefficientRules.CountAsync(row =>
                    row.RuleSetId == bump.RuleSetId && row.Source == RuleSource.Official
                    && row.CycleCode == CycleCodes.Collegial
                    && row.LevelCode == "1APIC"
                    && row.SubjectCode == "TECHNOLOGY"));

                // Retired official rows are kept, with deleted_at set.
                CoefficientRule retired = await db.CoefficientRules.IgnoreQueryFilters().SingleAsync(row =>
                    row.RuleSetId == bump.RuleSetId && row.Source == RuleSource.Official
                    && row.CycleCode == CycleCodes.Collegial
                    && row.LevelCode == "3APIC"
                    && row.SubjectCode == "TECHNOLOGY");
                Assert.NotNull(retired.DeletedAt);
                Assert.Equal(1, retired.Coefficient);
                Assert.Equal(
                    1,
                    await db.CoefficientRules.IgnoreQueryFilters().CountAsync(row => row.RuleSetId == bump.RuleSetId && row.DeletedAt != null));

                List<RuleChangeLog> logs = await db.RuleChangeLogs.AsNoTracking()
                    .Where(row => row.TableName == "subject_coefficients")
                    .ToListAsync();
                Assert.Equal(2, logs.Count);
                Assert.Contains(logs, log => log.OldValue is not null && log.NewValue is null);
                Assert.Contains(logs, log => log.OldValue is null && log.NewValue is not null);
            }

            // Soft-deleted official rows are never resurrected: the key the v3 seed
            // retired stays inactive even though the v4 snapshot lists it again.
            RuleProvisionResult restore;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                restore = await RuleProvisioner.EnsureYearAsync(
                    db,
                    Year,
                    ReferenceDataLoader.Load() with { SeedVersion = 5 });
            }

            Assert.Equal(0, restore.Inserted);
            Assert.Equal(1, restore.Deleted);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                CoefficientRule technology = await db.CoefficientRules.IgnoreQueryFilters()
                    .SingleAsync(row => row.RuleSetId == restore.RuleSetId && row.Source == RuleSource.Official
                        && row.CycleCode == CycleCodes.Collegial
                        && row.LevelCode == "3APIC"
                        && row.SubjectCode == "TECHNOLOGY");
                Assert.NotNull(technology.DeletedAt);
                Assert.Equal(
                    2,
                    await db.CoefficientRules.IgnoreQueryFilters().CountAsync(row => row.RuleSetId == restore.RuleSetId && row.DeletedAt != null));
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task BlankYearCreatesNothingAndDoesNotThrow()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using Pencil2DbContext db = factory.CreateDbContext();
            await db.Database.MigrateAsync();

            RuleProvisionResult result = await RuleProvisioner.EnsureYearAsync(db, "   ");

            Assert.Equal(0, result.RuleSetId);
            Assert.False(result.CreatedSet);
            Assert.Equal(0, result.SeedVersion);
            Assert.Equal(0, await db.RuleSets.CountAsync());
            Assert.Equal(0, await db.CoefficientRules.CountAsync());
            Assert.Equal(0, await db.RuleChangeLogs.CountAsync());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CreateOnlyModeNeverSyncsAnOlderSet()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, PreviousYear);
            }

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(
                    db, PreviousYear, BumpedSnapshot(5, 4), RuleProvisionMode.CreateOnly);
            }

            Assert.False(result.CreatedSet);
            Assert.Equal(RuleProvisionSkips.CreateOnly, result.SkipReason);
            Assert.Equal(0, result.Inserted + result.Updated + result.Deleted);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet set = await db.RuleSets.AsNoTracking().SingleAsync();
                Assert.Equal(3, set.SeedVersion ?? 0);
                Assert.Equal(4, await MathTcsAsync(db));
                Assert.Equal(1, await db.RuleChangeLogs.CountAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CreateOnlyModeStillCreatesAMissingSet()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, PreviousYear, RuleProvisionMode.CreateOnly);
            }

            Assert.True(result.CreatedSet);
            Assert.Null(result.SkipReason);
            Assert.Equal(ExpectedCoefficientCount + ExpectedExamCountRows + ExpectedWeightCount, result.Inserted);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CreateOnlyModeDoesNotCreateWhenClosedSetAlreadyExists()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.RuleSets.Add(new RuleSet
                {
                    SchoolYear = PreviousYear,
                    Revision = 1,
                    Status = RuleSetStatuses.Closed,
                    SeedVersion = 2,
                    CreatedBy = "system",
                    Reason = "archived closed set",
                });
                await db.SaveChangesAsync();
            }

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, PreviousYear, RuleProvisionMode.CreateOnly);
            }

            Assert.False(result.CreatedSet);
            Assert.Equal(RuleProvisionSkips.CreateOnly, result.SkipReason);
            Assert.Equal(0, result.Inserted + result.Updated + result.Deleted);
            await using Pencil2DbContext check = factory.CreateDbContext();
            Assert.Equal(1, await check.RuleSets.CountAsync());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task ImportedSetWithoutSeedVersionIsNeverSynced()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);

            // A legacy-imported active set: no seed_version, one official row that
            // is NOT in the embedded CSVs (2BACSVT has no bulletin yet).
            int setId;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                var set = new RuleSet
                {
                    SchoolYear = Year,
                    Revision = 1,
                    Status = "draft",
                    CreatedBy = "legacy",
                    Reason = "legacy import",
                };
                db.RuleSets.Add(set);
                await db.SaveChangesAsync();
                setId = set.Id;
                db.CoefficientRules.Add(new CoefficientRule
                {
                    RuleSetId = setId,
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "2BAC",
                    StreamCode = "2BACSVT",
                    SubjectCode = "MATH",
                    Coefficient = 7,
                    Source = RuleSource.Official,
                    UpdatedBy = "legacy",
                    Reason = "legacy",
                });
                await db.SaveChangesAsync();
                set.Status = RuleSetStatuses.Active;
                await db.SaveChangesAsync();
            }

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            Assert.Equal(setId, result.RuleSetId);
            Assert.False(result.CreatedSet);
            Assert.Equal(RuleProvisionSkips.Unmanaged, result.SkipReason);
            Assert.Equal(0, result.Inserted + result.Updated + result.Deleted);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                CoefficientRule legacy = await db.CoefficientRules.AsNoTracking().SingleAsync();
                Assert.Equal("2BACSVT", legacy.StreamCode);
                Assert.Equal(7, legacy.Coefficient);
                Assert.Null((await db.RuleSets.AsNoTracking().SingleAsync()).SeedVersion);
                Assert.Equal(0, await db.RuleChangeLogs.CountAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task NewSetTakesTheNextFreeRevisionOfTheYear()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                db.RuleSets.Add(new RuleSet
                {
                    SchoolYear = Year, Revision = 1, Status = RuleSetStatuses.Closed, Reason = "closed",
                });
                db.RuleSets.Add(new RuleSet
                {
                    SchoolYear = Year, Revision = 2, Status = "draft", Reason = "draft",
                });
                await db.SaveChangesAsync();
            }

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            Assert.True(result.CreatedSet);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet active = await db.RuleSets.AsNoTracking()
                    .SingleAsync(row => row.Status == RuleSetStatuses.Active);
                Assert.Equal(3, active.Revision);
                Assert.Equal(result.RuleSetId, active.Id);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SoftDeletedOfficialRowIsNotResurrectedByAVersionBump()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, Year);
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE subject_coefficients SET deleted_at = {0} "
                        + "WHERE level_code = 'TC' AND stream_code = 'TCS' AND subject_code = 'MATH'",
                    UtcTextValueConverter.ToText(DateTime.UtcNow));
            }

            RuleProvisionResult result;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                result = await RuleProvisioner.EnsureYearAsync(db, Year, BumpedSnapshot(5, 4));
            }

            Assert.Equal(0, result.Inserted + result.Updated + result.Deleted);
            Assert.Equal(4, result.SeedVersion);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                CoefficientRule math = await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(row => row.RuleSetId == result.RuleSetId && row.LevelCode == "TC" && row.StreamCode == "TCS" && row.SubjectCode == "MATH");
                Assert.NotNull(math.DeletedAt);
                Assert.Equal(4, math.Coefficient);
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static Task<int> MathTcsAsync(Pencil2DbContext db) =>
        db.CoefficientRules.AsNoTracking()
            .Where(row => row.Source == RuleSource.Official
                && row.CycleCode == CycleCodes.Qualifiant
                && row.LevelCode == "TC"
                && row.StreamCode == "TCS"
                && row.SubjectCode == "MATH")
            .Select(row => row.Coefficient)
            .SingleAsync();

    [Fact]
    public async Task SimulatedMidProvisionFailureRollsBackTheWholeYear()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(), "pencil2-rule-provision-" + Guid.NewGuid().ToString("N") + ".db");
        var failing = new FailingCommandInterceptor();
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .AddInterceptors(failing)
            .Options;
        try
        {
            await using (var db = new Pencil2DbContext(options, new FixedClock()))
            {
                await db.Database.MigrateAsync();
                await LookupSeeder.SeedAsync(db);
            }

            failing.Enabled = true;
            await using (var db = new Pencil2DbContext(options, new FixedClock()))
            {
                Exception? failure = await Record.ExceptionAsync(
                    () => RuleProvisioner.EnsureYearAsync(db, Year));
                Assert.NotNull(failure);
            }

            Assert.True(failing.Triggered);
            failing.Enabled = false;

            await using (var db = new Pencil2DbContext(options, new FixedClock()))
            {
                Assert.Equal(0, await db.RuleSets.IgnoreQueryFilters().CountAsync());
                Assert.Equal(0, await db.CoefficientRules.IgnoreQueryFilters().CountAsync());
                Assert.Equal(0, await db.ExamCountRules.IgnoreQueryFilters().CountAsync());
                Assert.Equal(0, await db.SubjectWeightRules.IgnoreQueryFilters().CountAsync());
                Assert.Equal(0, await db.RuleChangeLogs.CountAsync());
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSeedSuccessorRollsBackAndSameContextCanRetry(bool ambientTransaction)
    {
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-rule-retry-" + Guid.NewGuid().ToString("N") + ".db");
        var failing = new FailingCommandInterceptor();
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .AddInterceptors(failing)
            .Options;
        try
        {
            await using var db = new Pencil2DbContext(options, new FixedClock());
            await db.Database.MigrateAsync();
            await LookupSeeder.SeedAsync(db);
            RuleProvisionResult initial = await RuleProvisioner.EnsureYearAsync(db, Year);
            await using var outer = ambientTransaction ? await db.Database.BeginTransactionAsync() : null;
            var pending = new RuleChangeLog
            {
                ChangedAt = db.UtcNow, ChangedBy = "pending", TableName = "stage_rule_sets",
                RuleSetId = initial.RuleSetId, EntityKey = "{}", Action = RuleChangeActions.SeedUpdate,
            };
            db.RuleChangeLogs.Add(pending);
            failing.Enabled = true;
            DbUpdateException error = await Assert.ThrowsAsync<DbUpdateException>(
                () => RuleProvisioner.EnsureYearAsync(db, Year, BumpedSnapshot(5, 4)));
            Assert.IsType<InvalidOperationException>(error.InnerException);
            failing.Enabled = false;
            Assert.True(failing.Triggered);
            Assert.Equal(1, await db.RuleSets.IgnoreQueryFilters().CountAsync());
            Assert.Equal(initial.RuleSetId, (await db.RuleSets.SingleAsync()).Id);
            Assert.Equal(RuleSetStatuses.Active, (await db.RuleSets.SingleAsync()).Status);
            Assert.Equal(4, await MathTcsAsync(db));
            Assert.Equal(1, await db.RuleChangeLogs.CountAsync());
            Assert.Equal(EntityState.Added, db.Entry(pending).State);
            Assert.True(db.Entry(pending).Property(row => row.Id).IsTemporary);

            RuleProvisionResult retried = await RuleProvisioner.EnsureYearAsync(db, Year, BumpedSnapshot(5, 4));
            Assert.NotEqual(initial.RuleSetId, retried.RuleSetId);
            Assert.Equal(2, await db.RuleSets.CountAsync());
            Assert.Equal(1, await db.RuleChangeLogs.CountAsync(row => row.ChangedBy == "pending"));
            if (outer is not null)
            {
                await outer.CommitAsync();
            }
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task InvalidSeedSnapshotLeavesPublishedRevisionUntouched()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await SeedAsync(factory);
            await using Pencil2DbContext db = factory.CreateDbContext();
            RuleProvisionResult initial = await RuleProvisioner.EnsureYearAsync(db, Year);
            ReferenceDataSnapshot original = ReferenceDataLoader.Load();
            ReferenceDataSnapshot invalid = original with
            {
                SeedVersion = original.SeedVersion + 1,
                Coefficients = original.Coefficients.Concat([original.Coefficients[0]]).ToArray(),
            };
            await Assert.ThrowsAsync<InvalidDataException>(() => RuleProvisioner.EnsureYearAsync(db, Year, invalid));
            Assert.Equal(1, await db.RuleSets.CountAsync());
            Assert.Equal(initial.RuleSetId, (await db.RuleSets.SingleAsync()).Id);
            Assert.Equal(RuleSetStatuses.Active, (await db.RuleSets.SingleAsync()).Status);
            Assert.Equal(4, await MathTcsAsync(db));
            Assert.Equal(1, await db.RuleChangeLogs.CountAsync());
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task SeedRetirementKeepsTombstonesWithoutAnAuditInterceptor()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-rule-tombstone-" + Guid.NewGuid().ToString("N") + ".db");
        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath)).Options;
        try
        {
            await using var db = new Pencil2DbContext(options, new FixedClock());
            await db.Database.MigrateAsync();
            await LookupSeeder.SeedAsync(db);
            await RuleProvisioner.EnsureYearAsync(db, Year);
            RuleProvisionResult retired = await RuleProvisioner.EnsureYearAsync(db, Year, SnapshotWithTechnologyMoved(4));
            RuleProvisionResult restored = await RuleProvisioner.EnsureYearAsync(
                db, Year, ReferenceDataLoader.Load() with { SeedVersion = 5 });

            Assert.NotNull((await db.CoefficientRules.IgnoreQueryFilters().SingleAsync(row =>
                row.RuleSetId == retired.RuleSetId && row.CycleCode == CycleCodes.Collegial
                && row.LevelCode == "3APIC" && row.SubjectCode == "TECHNOLOGY")).DeletedAt);
            Assert.NotNull((await db.CoefficientRules.IgnoreQueryFilters().SingleAsync(row =>
                row.RuleSetId == restored.RuleSetId && row.CycleCode == CycleCodes.Collegial
                && row.LevelCode == "3APIC" && row.SubjectCode == "TECHNOLOGY")).DeletedAt);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>The landed snapshot with one coefficient changed and a new seed version.</summary>
    private static ReferenceDataSnapshot BumpedSnapshot(int mathTcsCoefficient, int seedVersion)
    {
        ReferenceDataSnapshot original = ReferenceDataLoader.Load();
        CoefficientSeed[] coefficients = original.Coefficients
            .Select(row => row.CycleCode == CycleCodes.Qualifiant
                && row.LevelCode == "TC"
                && row.StreamCode == "TCS"
                && row.SubjectCode == "MATH"
                    ? row with { Coefficient = mathTcsCoefficient }
                    : row)
            .ToArray();
        return original with { Coefficients = coefficients, SeedVersion = seedVersion };
    }

    /// <summary>
    /// The landed snapshot with the 3APIC TECHNOLOGY coefficient retired and a new
    /// 1APIC TECHNOLOGY key added, at the requested seed version.
    /// </summary>
    private static ReferenceDataSnapshot SnapshotWithTechnologyMoved(int seedVersion)
    {
        ReferenceDataSnapshot original = ReferenceDataLoader.Load();
        List<CoefficientSeed> coefficients = original.Coefficients
            .Where(row => !(row.CycleCode == CycleCodes.Collegial
                && row.LevelCode == "3APIC"
                && row.StreamCode == "*"
                && row.SubjectCode == "TECHNOLOGY"))
            .ToList();
        coefficients.Add(new CoefficientSeed(
            CycleCodes.Collegial, "1APIC", "*", "TECHNOLOGY", 1, "bulletin-2025-26:1APIC"));
        return original with { Coefficients = coefficients, SeedVersion = seedVersion };
    }

    private static async Task SeedAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        await LookupSeeder.SeedAsync(db);
    }

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), "pencil2-rule-provision-" + Guid.NewGuid().ToString("N") + ".db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, new FixedClock()), dbPath);
    }

    private static void DeleteDatabase(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>Throws on the coefficient INSERT batch, i.e. after the rule-set row was written.</summary>
    private sealed class FailingCommandInterceptor : DbCommandInterceptor
    {
        public bool Enabled { get; set; }

        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            FailIfInsertingCoefficients(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            FailIfInsertingCoefficients(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            FailIfInsertingCoefficients(command);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void FailIfInsertingCoefficients(DbCommand command)
        {
            if (!Enabled || Triggered)
            {
                return;
            }

            string sql = command.CommandText;
            if (sql.Contains("subject_coefficients", StringComparison.Ordinal)
                && sql.Contains("INSERT", StringComparison.OrdinalIgnoreCase))
            {
                Triggered = true;
                throw new InvalidOperationException("simulated mid-provision failure");
            }
        }
    }
}
