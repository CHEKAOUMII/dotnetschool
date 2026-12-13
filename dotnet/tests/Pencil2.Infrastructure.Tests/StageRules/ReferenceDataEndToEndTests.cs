// Task 9: one end-to-end reference-data scenario on a fresh temporary SQLite file.
// LookupSeeder -> RuleProvisioner -> resolve -> local correction -> simulated seed
// version bump -> drift -> reset to the (new) official. Every step asserts the
// engine result, not just the stored row, so the wiring is exercised as a whole.

using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class ReferenceDataEndToEndTests
{
    private const string Year = "2025/2026";

    [Fact]
    public async Task SeedProvisionCorrectBumpDriftAndResetRoundTrip()
    {
        var clock = new TestClock();
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory(clock);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                await LookupSeeder.SeedAsync(db);
            }

            // 1) Provision the official rules for the active year.
            RuleProvisionResult provisioned;
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                provisioned = await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            Assert.True(provisioned.CreatedSet);
            Assert.Equal(ReferenceDataLoader.SeedVersion, provisioned.SeedVersion);
            ReferenceDataSnapshot expectedSeed = ReferenceDataLoader.Load();
            Assert.Equal(
                expectedSeed.Coefficients.Count,
                provisioned.Inserted - expectedSeed.ExamCounts.Count - expectedSeed.Weights.Count);

            // 2) The store resolves the official coefficient through the pure resolver.
            var store = new EfStageRuleSetStore(factory);
            CoefficientResolution beforeCorrection = await ResolveMathAsync(store);
            Assert.True(beforeCorrection.Ok);
            Assert.Equal(4, beforeCorrection.Coefficient);
            Assert.Equal("rule", beforeCorrection.Source);

            // 3) A local correction (custom wins) with a reason and a memo reference.
            var actor = new AdminActor();
            var service = new EfReferenceDataService(factory, actor, new TestCurrentUser(),
                guard: new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock));
            RuleEditResult corrected = await service.UpsertCustomCoefficientAsync(
                Year,
                new CoefficientEdit
                {
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "TC",
                    StreamCode = "TCS",
                    SubjectCode = "MATH",
                    Coefficient = 6,
                },
                "تصحيح محلي",
                "مذكرة 42");
            Assert.True(corrected.Ok, corrected.ErrorCode);

            CoefficientResolution afterCorrection = await ResolveMathAsync(store);
            Assert.True(afterCorrection.Ok);
            Assert.Equal(6, afterCorrection.Coefficient);
            Assert.Equal("admin_override", afterCorrection.Source);

            // 4) Simulate the next app release: a NEW official value for the same key
            //    and a higher seed version, then re-provision.
            ReferenceDataSnapshot current = ReferenceDataLoader.Load();
            clock.Now = clock.Now.AddMinutes(1);
            var bumped = current with
            {
                SeedVersion = current.SeedVersion + 1,
                Coefficients = current.Coefficients
                    .Select(row => row.CycleCode == CycleCodes.Qualifiant
                        && row.LevelCode == "TC"
                        && row.StreamCode == "TCS"
                        && row.SubjectCode == "MATH"
                            ? row with { Coefficient = 5 }
                            : row)
                    .ToList(),
            };
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleProvisionResult synced = await RuleProvisioner.EnsureYearAsync(db, Year, bumped);
                Assert.False(synced.CreatedSet);
                Assert.False(synced.Inserted > 0, "a version bump must not duplicate rows");
                Assert.True(synced.Updated >= 1);
                Assert.Equal(bumped.SeedVersion, synced.SeedVersion);
            }

            // 5) The local correction still wins; the official row changed underneath it,
            //    and the row reports drift.
            IReadOnlyList<CoefficientRuleView> rows = await service.GetCoefficientsAsync(
                Year, CycleCodes.Qualifiant, "TC", "TCS");
            CoefficientRuleView math = Assert.Single(rows, row => row.SubjectCode == "MATH");
            Assert.Equal(5, math.OfficialCoefficient);
            Assert.Equal(6, math.CustomCoefficient);
            Assert.Equal(6, math.EffectiveCoefficient);
            Assert.Equal("custom", math.Source);
            Assert.True(math.IsDrifted);

            CoefficientResolution afterBump = await ResolveMathAsync(store);
            Assert.True(afterBump.Ok);
            Assert.Equal(6, afterBump.Coefficient);
            Assert.Equal("admin_override", afterBump.Source);

            // 6) Reset to official: the custom row is gone and the NEW official value applies.
            RuleEditResult reset = await service.ResetCoefficientToOfficialAsync(
                Year, CycleCodes.Qualifiant, "TC", "TCS", "MATH", "العودة إلى الرسمي", null);
            Assert.True(reset.Ok, reset.ErrorCode);

            CoefficientResolution afterReset = await ResolveMathAsync(store);
            Assert.True(afterReset.Ok);
            Assert.Equal(5, afterReset.Coefficient);
            Assert.Equal("rule", afterReset.Source);

            IReadOnlyList<CoefficientRuleView> resetRows = await service.GetCoefficientsAsync(
                Year, CycleCodes.Qualifiant, "TC", "TCS");
            CoefficientRuleView resetMath = Assert.Single(resetRows, row => row.SubjectCode == "MATH");
            Assert.Null(resetMath.CustomCoefficient);
            Assert.Equal(5, resetMath.EffectiveCoefficient);
            Assert.False(resetMath.IsDrifted);

            // 7) The change log tells the whole story, newest first.
            IReadOnlyList<RuleChangeLogView> log = await service.GetChangeLogAsync(500);
            Assert.Contains(log, row => row.Action == RuleChangeActions.UpsertCustom
                && row.TableName == ReferenceDataTables.Coefficients
                && row.Reason == "تصحيح محلي"
                && row.MemoRef == "مذكرة 42");
            Assert.Contains(log, row => row.Action == RuleChangeActions.SeedUpdate
                && row.TableName == ReferenceDataTables.Coefficients);
            Assert.Contains(log, row => row.Action == RuleChangeActions.ResetOfficial
                && row.TableName == ReferenceDataTables.Coefficients);
            Assert.True(log[0].ChangedAt >= log[^1].ChangedAt);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    /// <summary>The exact resolver call shape an engine/UI consumer uses.</summary>
    private static async Task<CoefficientResolution> ResolveMathAsync(EfStageRuleSetStore store)
    {
        RuleSetPayload? payload = await store.GetActiveAsync(Year, CycleCodes.Qualifiant);
        Assert.NotNull(payload);
        return StageRuleResolver.ResolveCoefficient(
            "الرياضيات",
            "TCS",
            new GradingContextInput
            {
                CycleCode = CycleCodes.Qualifiant,
                SchoolYear = Year,
                RuleSet = payload,
            });
    }

    private sealed class AdminActor : IActorProvider
    {
        public ActorContext Current { get; } = new(
            1, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur });
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public long? UserId => 1;

        public string? UserName => "e2e";
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory(TimeProvider clock)
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-e2e-" + Guid.NewGuid().ToString("N") + ".db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, clock), dbPath);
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
}
