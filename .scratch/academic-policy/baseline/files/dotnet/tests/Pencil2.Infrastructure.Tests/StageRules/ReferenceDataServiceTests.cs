// Task 6 integration tests: reference-data reads/writes against a real SQLite
// file (the LookupPlumbingTests temp-db style). The active rule set and its
// official rows are seeded directly here so the tests never depend on the
// RuleProvisioner; only the embedded reference-data snapshot defines the expected
// official values.
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.Infrastructure.Tests.StageRules;

public sealed class ReferenceDataServiceTests
{
    private const string Year = "2025/2026";
    private const string Qualifiant = CycleCodes.Qualifiant;
    private const string Collegial = CycleCodes.Collegial;

    [Fact]
    public async Task ForbiddenRoleWritesNothing()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        fixture.Actor.Current = new ActorContext(
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Viewer });
        EfReferenceDataService service = fixture.CreateService();

        RuleEditResult result = await service.UpsertCustomCoefficientAsync(
            Year, Coefficient("MATH", 6), "سبب", null);

        Assert.False(result.Ok);
        Assert.Equal(StageRuleErrorCodes.Forbidden, result.ErrorCode);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(0, await db.CoefficientRules.CountAsync(row => row.Source == RuleSource.Custom));
        Assert.Equal(0, await db.RuleChangeLogs.CountAsync());
    }

    [Fact]
    public async Task MissingSessionIsForbiddenInsteadOfThrowing()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        var service = new EfReferenceDataService(
            fixture.Factory, new ThrowingActorProvider(), fixture.CurrentUser);

        RuleEditResult result = await service.UpsertCustomCoefficientAsync(
            Year, Coefficient("MATH", 6), "سبب", null);

        Assert.False(result.Ok);
        Assert.Equal(StageRuleErrorCodes.Forbidden, result.ErrorCode);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(0, await db.CoefficientRules.CountAsync(row => row.Source == RuleSource.Custom));
        Assert.Equal(0, await db.RuleChangeLogs.CountAsync());
    }

    [Fact]
    public async Task ValidationRejectsOutOfRangeUnknownKeysAndMissingReasonWithoutWriting()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleEditResult examZero = await service.UpsertCustomExamCountAsync(
            Year, new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 0 },
            "سبب", null);
        Assert.Equal(StageRuleErrorCodes.ExamCountOutOfRange, examZero.ErrorCode);

        RuleEditResult examThirteen = await service.UpsertCustomExamCountAsync(
            Year, new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 13 },
            "سبب", null);
        Assert.Equal(StageRuleErrorCodes.ExamCountOutOfRange, examThirteen.ErrorCode);

        RuleEditResult badWeights = await service.UpsertCustomWeightAsync(
            Year,
            new SubjectWeightEdit { CycleCode = Qualifiant, SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 3000 },
            "سبب", null);
        Assert.Equal(StageRuleErrorCodes.SubjectWeightOutOfRange, badWeights.ErrorCode);

        RuleEditResult unknownSubject = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "TC", StreamCode = "TCS", SubjectCode = "NOPE", Coefficient = 4,
            },
            "سبب", null);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, unknownSubject.ErrorCode);

        RuleEditResult unknownLevel = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "9XYZ", StreamCode = "TCS", SubjectCode = "MATH", Coefficient = 4,
            },
            "سبب", null);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, unknownLevel.ErrorCode);

        RuleEditResult missingReason = await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), null, null);
        Assert.Equal(StageRuleErrorCodes.ReasonRequired, missingReason.ErrorCode);

        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(0, await db.CoefficientRules.CountAsync(row => row.Source == RuleSource.Custom));
        Assert.Equal(0, await db.ExamCountRules.CountAsync(row => row.Source == RuleSource.Custom));
        Assert.Equal(0, await db.SubjectWeightRules.CountAsync(row => row.Source == RuleSource.Custom));
        Assert.Equal(0, await db.RuleChangeLogs.CountAsync());
    }

    [Fact]
    public async Task UpsertCustomCoefficientWritesOneRowAndOneLog()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleEditResult result = await service.UpsertCustomCoefficientAsync(
            Year, Coefficient("MATH", 6), "تصحيح محلي", "مذكرة-1");
        Assert.True(result.Ok, result.ErrorCode);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            CoefficientRule custom = await db.CoefficientRules.SingleAsync(row => row.Source == RuleSource.Custom);
            Assert.Equal(6, custom.Coefficient);
            Assert.Equal("tester", custom.UpdatedBy);
            Assert.Equal("تصحيح محلي", custom.Reason);

            RuleChangeLog log = await db.RuleChangeLogs.SingleAsync();
            Assert.Equal(RuleChangeActions.UpsertCustom, log.Action);
            Assert.Equal(ReferenceDataTables.Coefficients, log.TableName);
            Assert.Equal(fixture.RuleSetId, log.RuleSetId);
            Assert.Equal("tester", log.ChangedBy);
            Assert.Null(log.OldValue);
            Assert.Equal("مذكرة-1", log.MemoRef);
            using JsonDocument newValue = JsonDocument.Parse(log.NewValue!);
            Assert.Equal(6, newValue.RootElement.GetProperty("coefficient").GetInt32());
        }

        IReadOnlyList<CoefficientRuleView> rows =
            await service.GetCoefficientsAsync(Year, Qualifiant, "TC", "TCS");
        CoefficientRuleView math = rows.Single(view => view.SubjectCode == "MATH");
        Assert.Equal(4, math.OfficialCoefficient);
        Assert.Equal(6, math.CustomCoefficient);
        Assert.Equal(6, math.EffectiveCoefficient);
        Assert.Equal("custom", math.Source);
        Assert.False(math.IsDrifted);
    }

    [Fact]
    public async Task ResetSoftDeletesTheCustomRowAndAllowsReAddingTheSameKey()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "تصحيح", null)).Ok);

        RuleEditResult reset = await service.ResetCoefficientToOfficialAsync(
            Year, Qualifiant, "TC", "TCS", "MATH", "إرجاع", "مذكرة-2");
        Assert.True(reset.Ok, reset.ErrorCode);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            CoefficientRule retired = await db.CoefficientRules.IgnoreQueryFilters()
                .SingleAsync(row => row.Source == RuleSource.Custom);
            Assert.NotNull(retired.DeletedAt);
            Assert.Equal(6, retired.Coefficient);
            Assert.Equal(
                0,
                await db.CoefficientRules.CountAsync(row => row.Source == RuleSource.Custom));

            RuleChangeLog log = await db.RuleChangeLogs.SingleAsync(row => row.Action == RuleChangeActions.ResetOfficial);
            Assert.Null(log.NewValue);
            using JsonDocument oldValue = JsonDocument.Parse(log.OldValue!);
            Assert.Equal(6, oldValue.RootElement.GetProperty("coefficient").GetInt32());
        }

        IReadOnlyList<CoefficientRuleView> rows =
            await service.GetCoefficientsAsync(Year, Qualifiant, "TC", "TCS");
        CoefficientRuleView math = rows.Single(view => view.SubjectCode == "MATH");
        Assert.Null(math.CustomCoefficient);
        Assert.Equal(4, math.EffectiveCoefficient);
        Assert.Equal("official", math.Source);

        // The natural-key UNIQUE index is partial, so the same key can come back.
        RuleEditResult readded = await service.UpsertCustomCoefficientAsync(
            Year, Coefficient("MATH", 7), "تصحيح جديد", null);
        Assert.True(readded.Ok, readded.ErrorCode);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            List<CoefficientRule> custom = await db.CoefficientRules.IgnoreQueryFilters()
                .Where(row => row.Source == RuleSource.Custom)
                .ToListAsync();
            Assert.Equal(2, custom.Count);
            Assert.Single(custom, row => row.DeletedAt == null && row.Coefficient == 7);
            Assert.Single(custom, row => row.DeletedAt != null && row.Coefficient == 6);
        }
    }

    [Fact]
    public async Task ExamCountAndWeightResetsSoftDeleteTheCustomRowsAndAllowReAddingTheSameKey()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        ExamCountEdit examCount = new()
        {
            CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 5,
        };
        SubjectWeightEdit weight = new()
        {
            CycleCode = Collegial, SubjectCode = "TECHNOLOGY", ExamWeightBps = 7500, ActivityWeightBps = 2500,
        };
        Assert.True((await service.UpsertCustomExamCountAsync(Year, examCount, "عدد", null)).Ok);
        Assert.True((await service.UpsertCustomWeightAsync(Year, weight, "نسبة", null)).Ok);

        Assert.True((await service.ResetExamCountToOfficialAsync(
            Year, Qualifiant, "TC", "MATH", "إرجاع", null)).Ok);
        Assert.True((await service.ResetWeightToOfficialAsync(
            Year, Collegial, "TECHNOLOGY", "إرجاع", null)).Ok);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            ExamCountRule retiredExam = await db.ExamCountRules.IgnoreQueryFilters()
                .SingleAsync(row => row.Source == RuleSource.Custom);
            Assert.NotNull(retiredExam.DeletedAt);
            SubjectWeightRule retiredWeight = await db.SubjectWeightRules.IgnoreQueryFilters()
                .SingleAsync(row => row.Source == RuleSource.Custom);
            Assert.NotNull(retiredWeight.DeletedAt);

            Assert.Equal(0, await db.ExamCountRules.CountAsync(row => row.Source == RuleSource.Custom));
            Assert.Equal(0, await db.SubjectWeightRules.CountAsync(row => row.Source == RuleSource.Custom));
            Assert.Equal(
                2,
                await db.RuleChangeLogs.CountAsync(row => row.Action == RuleChangeActions.ResetOfficial));
        }

        examCount.ExamCount = 4;
        weight.ExamWeightBps = 8000;
        weight.ActivityWeightBps = 2000;
        Assert.True((await service.UpsertCustomExamCountAsync(Year, examCount, "عدد جديد", null)).Ok);
        Assert.True((await service.UpsertCustomWeightAsync(Year, weight, "نسبة جديدة", null)).Ok);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            List<ExamCountRule> examRows = await db.ExamCountRules.IgnoreQueryFilters()
                .Where(row => row.Source == RuleSource.Custom)
                .ToListAsync();
            Assert.Equal(2, examRows.Count);
            Assert.Single(examRows, row => row.DeletedAt == null && row.ExamCount == 4);
            Assert.Single(examRows, row => row.DeletedAt != null && row.ExamCount == 5);

            List<SubjectWeightRule> weightRows = await db.SubjectWeightRules.IgnoreQueryFilters()
                .Where(row => row.Source == RuleSource.Custom)
                .ToListAsync();
            Assert.Equal(2, weightRows.Count);
            Assert.Single(weightRows, row => row.DeletedAt == null && row.ExamWeightBps == 8000);
            Assert.Single(weightRows, row => row.DeletedAt != null && row.ExamWeightBps == 7500);
        }
    }

    [Fact]
    public async Task CustomCoefficientFor2BacsVtIsResolvedByStageRuleResolver()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleSetPayload before = await LoadPayloadAsync(fixture);
        CoefficientResolution unresolved = StageRuleResolver.ResolveCoefficient(
            "MATH", null, GradingInput(before));
        Assert.False(unresolved.Ok);
        Assert.Equal(StageRuleErrorCodes.MissingRule, unresolved.Code);

        RuleEditResult added = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "2BAC", StreamCode = "2BACSVT", SubjectCode = "MATH", Coefficient = 3,
            },
            "مسلك بلا Bulletin",
            null);
        Assert.True(added.Ok, added.ErrorCode);

        RuleSetPayload after = await LoadPayloadAsync(fixture);
        CoefficientResolution resolved = StageRuleResolver.ResolveCoefficient("MATH", null, GradingInput(after));
        Assert.True(resolved.Ok, resolved.Code);
        Assert.Equal(3, resolved.Coefficient);
        Assert.Equal("admin_override", resolved.Source);
    }

    [Fact]
    public async Task LabelCorrectionSurvivesSeedingAndResetRestoresTheOfficialLabel()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleEditResult update = await service.UpdateLabelAsync(
            Year, ReferenceDataTables.Levels, "TC", Qualifiant, "جذع مشترك معدل", "تصحيح الاسم", "مذكرة-3");
        Assert.True(update.Ok, update.ErrorCode);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            EducationLevel tc = await db.EducationLevels.SingleAsync(
                row => row.CycleCode == Qualifiant && row.LevelCode == "TC");
            Assert.Equal("جذع مشترك معدل", tc.LabelAr);
            Assert.Equal(RuleSource.Custom, tc.Source);

            await LookupSeeder.SeedAsync(db);
            db.ChangeTracker.Clear();
            EducationLevel reseeded = await db.EducationLevels.AsNoTracking().SingleAsync(
                row => row.CycleCode == Qualifiant && row.LevelCode == "TC");
            Assert.Equal("جذع مشترك معدل", reseeded.LabelAr);
        }

        IReadOnlyList<LookupLabelView> labels = await service.GetLabelsAsync(Qualifiant);
        LookupLabelView level = labels.Single(
            view => view.TableName == ReferenceDataTables.Levels && view.Code == "TC");
        Assert.Equal("الجذع المشترك", level.OfficialLabel);
        Assert.Equal("جذع مشترك معدل", level.CustomLabel);
        Assert.Equal("جذع مشترك معدل", level.EffectiveLabel);
        Assert.True(level.IsCustom);

        RuleEditResult reset = await service.ResetLabelAsync(
            Year, ReferenceDataTables.Levels, "TC", Qualifiant, "إرجاع الاسم", null);
        Assert.True(reset.Ok, reset.ErrorCode);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            EducationLevel tc = await db.EducationLevels.SingleAsync(
                row => row.CycleCode == Qualifiant && row.LevelCode == "TC");
            Assert.Equal("الجذع المشترك", tc.LabelAr);
            Assert.Null(tc.Source);
        }

        IReadOnlyList<RuleChangeLogView> log = await service.GetChangeLogAsync();
        Assert.Equal(2, log.Count);
        Assert.Equal(RuleChangeActions.LabelReset, log[0].Action);
        Assert.Equal(RuleChangeActions.LabelUpdate, log[1].Action);
        Assert.Equal(ReferenceDataTables.Levels, log[0].TableName);
        Assert.Null(log[0].RuleSetId);
        Assert.Equal("مذكرة-3", log[1].MemoRef);
    }

    [Fact]
    public async Task ChangeLogIsNewestFirstAndMapsEveryField()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "إضافة", "M-1")).Ok);
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 7), "تعديل", "M-2")).Ok);
        Assert.True((await service.ResetCoefficientToOfficialAsync(
            Year, Qualifiant, "TC", "TCS", "MATH", "إرجاع", "M-3")).Ok);

        IReadOnlyList<RuleChangeLogView> page = await service.GetChangeLogAsync(2);
        Assert.Equal(2, page.Count);

        RuleChangeLogView newest = page[0];
        Assert.Equal(RuleChangeActions.ResetOfficial, newest.Action);
        Assert.True(newest.ChangedAt > DateTime.UtcNow.AddDays(-1));
        Assert.Equal("tester", newest.ChangedBy);
        Assert.Equal(ReferenceDataTables.Coefficients, newest.TableName);
        Assert.Equal(fixture.RuleSetId, newest.RuleSetId);
        Assert.Contains("MATH", newest.EntityKey, StringComparison.Ordinal);
        Assert.Equal("إرجاع", newest.Reason);
        Assert.Equal("M-3", newest.MemoRef);
        Assert.NotNull(newest.OldValue);
        Assert.Null(newest.NewValue);

        RuleChangeLogView updated = page[1];
        Assert.Equal(RuleChangeActions.UpsertCustom, updated.Action);
        Assert.Equal("M-2", updated.MemoRef);
        using JsonDocument oldValue = JsonDocument.Parse(updated.OldValue!);
        Assert.Equal(6, oldValue.RootElement.GetProperty("coefficient").GetInt32());
        using JsonDocument newValue = JsonDocument.Parse(updated.NewValue!);
        Assert.Equal(7, newValue.RootElement.GetProperty("coefficient").GetInt32());

        IReadOnlyList<RuleChangeLogView> all = await service.GetChangeLogAsync();
        Assert.Equal(3, all.Count);
        Assert.Equal(RuleChangeActions.UpsertCustom, all[2].Action);
        Assert.Null(all[2].OldValue);
    }

    [Fact]
    public async Task MissingRulesExpose2BacsVtAndTheTechnologyWeightGap()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        IReadOnlyList<MissingRuleView> qualifiant = await service.GetMissingRulesAsync(Year, Qualifiant);
        Assert.Contains(
            qualifiant,
            view => view.LevelCode == "2BAC" && view.StreamCode == "2BACSVT" && view.Kind == "coefficient");
        Assert.Contains(
            qualifiant,
            view => view.LevelCode == "1BAC" && view.StreamCode == "1BACSEG" && view.Kind == "coefficient");

        IReadOnlyList<MissingRuleView> collegial = await service.GetMissingRulesAsync(Year, Collegial);
        Assert.Contains(
            collegial,
            view => view.LevelCode == "3APIC" && view.StreamCode == LookupSeedData.WildcardCode && view.Kind == "weight");
        Assert.DoesNotContain(collegial, view => view.Kind == "coefficient");
    }

    [Fact]
    public async Task MissingRulesNameTheSubjectsAndIncludeExamCountGaps()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        IReadOnlyList<MissingRuleView> collegial = await service.GetMissingRulesAsync(Year, Collegial);
        MissingRuleView technology = Assert.Single(
            collegial, view => view.LevelCode == "3APIC" && view.Kind == MissingRuleKinds.Weight);
        Assert.Equal(["TECHNOLOGY"], technology.Subjects!.Select(subject => subject.Code));
        Assert.Equal("التكنولوجيا", technology.Subjects![0].Label);
        // The collegial cycle has no exam-count rows at all: every level reports them.
        foreach (string level in new[] { "1APIC", "2APIC", "3APIC" })
        {
            MissingRuleView counts = Assert.Single(
                collegial, view => view.LevelCode == level && view.Kind == MissingRuleKinds.ExamCount);
            Assert.Contains(counts.Subjects!, subject => subject.Code == "MATH");
        }

        IReadOnlyList<MissingRuleView> qualifiant = await service.GetMissingRulesAsync(Year, Qualifiant);
        // CONDUCT has a coefficient but no exam count by nature: never an exam-count gap,
        // and every other bulletin subject has a '*' exam count.
        Assert.DoesNotContain(qualifiant, view => view.Kind == MissingRuleKinds.ExamCount);
        Assert.DoesNotContain(
            qualifiant, view => view.StreamCode == "TCS" && view.Kind == MissingRuleKinds.Weight);
        Assert.Null(Assert.Single(
            qualifiant,
            view => view.StreamCode == "2BACSVT" && view.Kind == MissingRuleKinds.Coefficient).Subjects);
    }

    [Fact]
    public async Task LocalCorrectionsCloseTheGapsTheyFill()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleEditResult coefficient = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "2BAC", StreamCode = "2BACSVT", SubjectCode = "MATH", Coefficient = 7,
            },
            "مذكرة المسلك", null);
        Assert.True(coefficient.Ok, coefficient.ErrorCode);
        RuleEditResult examCount = await service.UpsertCustomExamCountAsync(
            Year,
            new ExamCountEdit { CycleCode = Collegial, LevelCode = "*", SubjectCode = "MATH", ExamCount = 3 },
            "عدد فروض المؤسسة", null);
        Assert.True(examCount.Ok, examCount.ErrorCode);
        RuleEditResult weight = await service.UpsertCustomWeightAsync(
            Year,
            new SubjectWeightEdit
            {
                CycleCode = Collegial, SubjectCode = "TECHNOLOGY", ExamWeightBps = 7500, ActivityWeightBps = 2500,
            },
            "نسبة المؤسسة", null);
        Assert.True(weight.Ok, weight.ErrorCode);

        IReadOnlyList<MissingRuleView> qualifiant = await service.GetMissingRulesAsync(Year, Qualifiant);
        Assert.DoesNotContain(qualifiant, view => view.StreamCode == "2BACSVT");
        Assert.DoesNotContain(qualifiant, view => view.Kind == MissingRuleKinds.ExamCount);
        Assert.Contains(
            qualifiant, view => view.StreamCode == "2BACSMA" && view.Kind == MissingRuleKinds.Coefficient);

        IReadOnlyList<MissingRuleView> collegial = await service.GetMissingRulesAsync(Year, Collegial);
        Assert.DoesNotContain(collegial, view => view.Kind == MissingRuleKinds.Weight);
        Assert.All(
            collegial.Where(view => view.Kind == MissingRuleKinds.ExamCount),
            view => Assert.DoesNotContain(view.Subjects!, subject => subject.Code == "MATH"));
    }

    [Fact]
    public async Task CoefficientStreamMustBelongToItsQualifiantLevel()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleEditResult mismatch = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "TC", StreamCode = "2BACSP", SubjectCode = "MATH", Coefficient = 3,
            },
            "سبب", null);
        Assert.False(mismatch.Ok);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, mismatch.ErrorCode);

        RuleEditResult wildcardLevel = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "*", StreamCode = "2BACSP", SubjectCode = "MATH", Coefficient = 3,
            },
            "سبب", null);
        Assert.True(wildcardLevel.Ok, wildcardLevel.ErrorCode);
    }

    [Fact]
    public async Task DriftAppearsWhenTheOfficialRowMovesAfterTheCustomCorrection()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "تصحيح", null)).Ok);

        IReadOnlyList<CoefficientRuleView> before = await service.GetCoefficientsAsync(Year, Qualifiant, "TC", "TCS");
        Assert.False(before.Single(view => view.SubjectCode == "MATH").IsDrifted);

        string future = UtcTextValueConverter.ToText(DateTime.UtcNow.AddSeconds(10));
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE subject_coefficients SET updated_at = {0} "
                    + "WHERE rule_set_id = {1} AND cycle_code = {2} AND level_code = {3} "
                    + "AND stream_code = {4} AND subject_code = {5} AND source = 'official'",
                future,
                fixture.RuleSetId,
                Qualifiant,
                "TC",
                "TCS",
                "MATH");
        }

        IReadOnlyList<CoefficientRuleView> after = await service.GetCoefficientsAsync(Year, Qualifiant, "TC", "TCS");
        Assert.True(after.Single(view => view.SubjectCode == "MATH").IsDrifted);
    }

    private static CoefficientEdit Coefficient(string subject, int coefficient) => new()
    {
        CycleCode = Qualifiant,
        LevelCode = "TC",
        StreamCode = "TCS",
        SubjectCode = subject,
        Coefficient = coefficient,
    };

    private static GradingContextInput GradingInput(RuleSetPayload payload) => new()
    {
        CycleCode = Qualifiant,
        LevelCode = "2BAC",
        StreamCode = "2BACSVT",
        SubjectCode = "MATH",
        SchoolYear = Year,
        RuleSet = payload,
    };

    /// <summary>Loads the active payload exactly as the page/app would: a plain EF query + row mapping.</summary>
    private static async Task<RuleSetPayload> LoadPayloadAsync(ReferenceDataFixture fixture)
    {
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        List<CoefficientRule> rows = await db.CoefficientRules.AsNoTracking()
            .Where(row => row.RuleSetId == fixture.RuleSetId)
            .ToListAsync();
        return new RuleSetPayload
        {
            RuleSet = new StageRuleSet
            {
                Id = fixture.RuleSetId,
                SchoolYear = Year,
                Revision = 1,
                Status = RuleSetStatuses.Active,
            },
            Coefficients = rows
                .Select(row => new CoefficientRuleRow
                {
                    RuleSetId = row.RuleSetId,
                    CycleCode = row.CycleCode,
                    LevelCode = row.LevelCode,
                    StreamCode = row.StreamCode,
                    SubjectCode = row.SubjectCode,
                    Coefficient = row.Coefficient,
                    Source = row.Source,
                })
                .ToList(),
        };
    }

    private static void SeedOfficialRows(Pencil2DbContext db, int ruleSetId)
    {
        ReferenceDataSnapshot snapshot = ReferenceDataLoader.Load();
        foreach (CoefficientSeed seed in snapshot.Coefficients)
        {
            db.CoefficientRules.Add(new CoefficientRule
            {
                RuleSetId = ruleSetId,
                CycleCode = seed.CycleCode,
                LevelCode = seed.LevelCode,
                StreamCode = seed.StreamCode,
                SubjectCode = seed.SubjectCode,
                Coefficient = seed.Coefficient,
                Source = RuleSource.Official,
            });
        }

        foreach (SubjectWeightSeed seed in snapshot.Weights)
        {
            db.SubjectWeightRules.Add(new SubjectWeightRule
            {
                RuleSetId = ruleSetId,
                CycleCode = seed.CycleCode,
                SubjectCode = seed.SubjectCode,
                ExamWeightBps = seed.ExamWeightBps,
                ActivityWeightBps = seed.ActivityWeightBps,
                Source = RuleSource.Official,
            });
        }

        foreach (ExamCountSeed seed in snapshot.ExamCounts)
        {
            db.ExamCountRules.Add(new ExamCountRule
            {
                RuleSetId = ruleSetId,
                CycleCode = seed.CycleCode,
                LevelCode = seed.LevelCode,
                SubjectCode = seed.SubjectCode,
                ExamCount = seed.ExamCount,
                Source = RuleSource.Official,
            });
        }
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

    private sealed class ReferenceDataFixture : IAsyncDisposable
    {
        private ReferenceDataFixture(Pencil2DbContextFactory factory, string dbPath, int ruleSetId)
        {
            Factory = factory;
            DbPath = dbPath;
            RuleSetId = ruleSetId;
        }

        public Pencil2DbContextFactory Factory { get; }

        public string DbPath { get; }

        public int RuleSetId { get; }

        public StubActorProvider Actor { get; } = new();

        public StubCurrentUser CurrentUser { get; } = new();

        public static async Task<ReferenceDataFixture> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-refdata-" + Guid.NewGuid().ToString("N") + ".db");
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
            int ruleSetId;
            try
            {
                await using Pencil2DbContext db = factory.CreateDbContext();
                await db.Database.EnsureCreatedAsync();
                await LookupSeeder.SeedAsync(db);
                RuleSet set = new()
                {
                    SchoolYear = Year,
                    Revision = 1,
                    Status = RuleSetStatuses.Active,
                    Reason = "test",
                    SeedVersion = LookupSeedData.SeedVersion,
                };
                db.RuleSets.Add(set);
                await db.SaveChangesAsync();
                ruleSetId = set.Id;
                SeedOfficialRows(db, ruleSetId);
                await db.SaveChangesAsync();
            }
            catch
            {
                DeleteDatabase(dbPath);
                throw;
            }

            return new ReferenceDataFixture(factory, dbPath, ruleSetId);
        }

        public EfReferenceDataService CreateService() => new(Factory, Actor, CurrentUser);

        public ValueTask DisposeAsync()
        {
            DeleteDatabase(DbPath);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; set; } = new(
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Admin });
    }

    private sealed class ThrowingActorProvider : IActorProvider
    {
        public ActorContext Current =>
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public long? UserId => 1;

        public string? UserName => "tester";
    }
}
