// Task 5 tests: EfStageRuleSetStore projects the provisioned official rows into the
// resolver payload, scoped to one cycle, and StageRuleResolver then returns the
// bulletin values (or MISSING_RULE where no 2025/26 bulletin exists). A local
// custom row overrides the official row with the same natural key. Each test
// provisions a temp encrypted SQLite database through the real provisioner.

using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class EfStageRuleSetStoreTests
{
    private const string Year = "2025/2026";

    [Fact]
    public async Task MathematicsInTcsResolvesTheBulletinCoefficient()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            RuleSetPayload payload = await LoadPayloadAsync(factory, CycleCodes.Qualifiant);
            Assert.All(payload.Coefficients, row => Assert.Equal(CycleCodes.Qualifiant, row.CycleCode));

            var input = new GradingContextInput
            {
                CycleCode = CycleCodes.Qualifiant,
                SchoolYear = Year,
                RuleSet = payload,
            };

            CoefficientResolution result = StageRuleResolver.ResolveCoefficient("الرياضيات", "TCS", input);

            Assert.True(result.Ok);
            Assert.Equal(4, result.Coefficient);
            Assert.Equal("rule", result.Source);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task PhysicalEducationInTclshResolvesTheBulletinCoefficient()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            RuleSetPayload payload = await LoadPayloadAsync(factory, CycleCodes.Qualifiant);
            var input = new GradingContextInput
            {
                CycleCode = CycleCodes.Qualifiant,
                SchoolYear = Year,
                RuleSet = payload,
            };

            CoefficientResolution result =
                StageRuleResolver.ResolveCoefficient("التربية البدنية", "TCLSH", input);

            Assert.True(result.Ok);
            Assert.Equal(2, result.Coefficient);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Seeded2BacsVtAndUnseededStreamFollowReferenceRules()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            RuleSetPayload payload = await LoadPayloadAsync(factory, CycleCodes.Qualifiant);
            var input = new GradingContextInput
            {
                CycleCode = CycleCodes.Qualifiant,
                SchoolYear = Year,
                RuleSet = payload,
            };

            CoefficientResolution svt =
                StageRuleResolver.ResolveCoefficient("الرياضيات", "2BACSVT", input);
            Assert.True(svt.Ok);
            Assert.Equal(7, svt.Coefficient);

            CoefficientResolution unseeded =
                StageRuleResolver.ResolveCoefficient("الرياضيات", "TCT", input);
            Assert.False(unseeded.Ok);
            Assert.Equal(StageRuleErrorCodes.MissingRule, unseeded.Code);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CollegialSectionResolvesTheWildcardStreamCoefficient()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            RuleSetPayload payload = await LoadPayloadAsync(factory, CycleCodes.Collegial);
            var input = new GradingContextInput
            {
                CycleCode = CycleCodes.Collegial,
                Section = "1APIC-1",
                SchoolYear = Year,
                RuleSet = payload,
            };

            CoefficientResolution result = StageRuleResolver.ResolveCoefficient("الرياضيات", null, input);

            Assert.True(result.Ok);
            Assert.Equal(5, result.Coefficient);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task WeightsFollowTheReferenceDocument()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            RuleSetPayload collegial = await LoadPayloadAsync(factory, CycleCodes.Collegial);
            WeightsResolution technology = StageRuleResolver.ResolveWeights(
                "التكنولوجيا",
                new GradingContextInput
                {
                    CycleCode = CycleCodes.Collegial,
                    Section = "3APIC-1",
                    RuleSet = collegial,
                });
            Assert.True(technology.Ok);
            Assert.Equal(0.75, technology.ExamWeight);
            Assert.Equal(0.25, technology.ActivityWeight);

            RuleSetPayload qualifiant = await LoadPayloadAsync(factory, CycleCodes.Qualifiant);
            WeightsResolution conduct = StageRuleResolver.ResolveWeights(
                "المواظبة والسلوك",
                new GradingContextInput
                {
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "2BAC",
                    RuleSet = qualifiant,
                });
            Assert.True(conduct.Ok);
            Assert.Equal(1.0, conduct.ExamWeight);
            Assert.Equal(0.0, conduct.ActivityWeight);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task CustomCoefficientWinsOverTheOfficialRow()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                RuleSet previous = await db.RuleSets.SingleAsync();
                RuleSet set = await RuleRevisionPublisher.CloneDraftAsync(db, previous, "principal", "custom", default);
                db.CoefficientRules.Add(new CoefficientRule
                {
                    RuleSetId = set.Id,
                    CycleCode = CycleCodes.Qualifiant,
                    LevelCode = "TC",
                    StreamCode = "TCS",
                    SubjectCode = "MATH",
                    Coefficient = 9,
                    Source = RuleSource.Custom,
                    UpdatedBy = "principal",
                    Reason = "custom",
                });
                await RuleRevisionPublisher.PublishAsync(db, set, previous, default);
            }

            RuleSetPayload payload = await LoadPayloadAsync(factory, CycleCodes.Qualifiant);
            var input = new GradingContextInput
            {
                CycleCode = CycleCodes.Qualifiant,
                SchoolYear = Year,
                RuleSet = payload,
            };

            CoefficientResolution result = StageRuleResolver.ResolveCoefficient("الرياضيات", "TCS", input);

            Assert.True(result.Ok);
            Assert.Equal(9, result.Coefficient);
            Assert.Equal("admin_override", result.Source);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task YearWithoutAnActiveSetReturnsNull()
    {
        (Pencil2DbContextFactory factory, string dbPath) = await ProvisionAsync();
        try
        {
            EfStageRuleSetStore store = new(factory);

            RuleSetPayload? payload = await store.GetActiveAsync("2030/2031", CycleCodes.Qualifiant);

            Assert.Null(payload);
        }
        finally
        {
            DeleteDatabase(dbPath);
        }
    }

    private static async Task<RuleSetPayload> LoadPayloadAsync(
        Pencil2DbContextFactory factory,
        string cycleCode)
    {
        EfStageRuleSetStore store = new(factory);
        RuleSetPayload? payload = await store.GetActiveAsync(Year, cycleCode);
        RuleSetPayload resolved = Assert.IsType<RuleSetPayload>(payload);
        StageRuleSet set = Assert.IsType<StageRuleSet>(resolved.RuleSet);
        Assert.Equal(Year, set.SchoolYear);
        Assert.Equal(RuleSetStatuses.Active, set.Status);
        return resolved;
    }

    private static async Task<(Pencil2DbContextFactory Factory, string DbPath)> ProvisionAsync()
    {
        (Pencil2DbContextFactory factory, string dbPath) = CreateFactory();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.EnsureCreatedAsync();
                await LookupSeeder.SeedAsync(db);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await RuleProvisioner.EnsureYearAsync(db, Year);
            }

            return (factory, dbPath);
        }
        catch
        {
            DeleteDatabase(dbPath);
            throw;
        }
    }

    private static (Pencil2DbContextFactory Factory, string DbPath) CreateFactory()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), "pencil2-rule-store-" + Guid.NewGuid().ToString("N") + ".db");
        return (new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true), dbPath);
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
