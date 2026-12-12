// Task 6 integration tests: reference-data reads/writes against a real SQLite
// file (the LookupPlumbingTests temp-db style). The active rule set and its
// official rows are seeded directly here so the tests never depend on the
// RuleProvisioner; only the embedded reference-data snapshot defines the expected
// official values.
using System.Security.Cryptography;
using System.Text.Json;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Encryption;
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
            1, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste });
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
            Assert.NotEqual(fixture.RuleSetId, log.RuleSetId);
            Assert.Equal(custom.RuleSetId, log.RuleSetId);
            Assert.Equal("tester", log.ChangedBy);
            using JsonDocument oldValue = JsonDocument.Parse(log.OldValue!);
            Assert.Equal(4, oldValue.RootElement.GetProperty("coefficient").GetInt32());
            Assert.Equal("official", oldValue.RootElement.GetProperty("source").GetString());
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
            RuleSet active = await db.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
            CoefficientRule retired = await db.CoefficientRules.IgnoreQueryFilters()
                .SingleAsync(row => row.RuleSetId == active.Id && row.Source == RuleSource.Custom);
            Assert.NotNull(retired.DeletedAt);
            Assert.Equal(6, retired.Coefficient);
            Assert.Equal(
                0,
                await db.CoefficientRules.CountAsync(row => row.RuleSetId == active.Id && row.Source == RuleSource.Custom));
            Assert.Single(await db.CoefficientRules.Where(row => row.Source == RuleSource.Custom).ToListAsync());

            RuleChangeLog log = await db.RuleChangeLogs.SingleAsync(row => row.Action == RuleChangeActions.ResetOfficial);
            using JsonDocument newValue = JsonDocument.Parse(log.NewValue!);
            Assert.Equal(4, newValue.RootElement.GetProperty("coefficient").GetInt32());
            Assert.Equal("official", newValue.RootElement.GetProperty("source").GetString());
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
            RuleSet active = await db.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
            Assert.Single(custom, row => row.RuleSetId == active.Id && row.DeletedAt == null && row.Coefficient == 7);
            Assert.Contains(custom, row => row.DeletedAt != null && row.Coefficient == 6);
            Assert.Contains(custom, row => row.DeletedAt == null && row.Coefficient == 6);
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
            CycleCode = Collegial, LevelCode = "3APIC", SubjectCode = "TECHNOLOGY", ExamWeightBps = 6000, ActivityWeightBps = 4000,
        };
        Assert.True((await service.UpsertCustomExamCountAsync(Year, examCount, "عدد", null)).Ok);
        fixture.UseCycle(Collegial);
        Assert.True((await service.UpsertCustomWeightAsync(Year, weight, "نسبة", null)).Ok);

        fixture.UseCycle(Qualifiant);
        Assert.True((await service.ResetExamCountToOfficialAsync(
            Year, Qualifiant, "TC", "MATH", "إرجاع", null)).Ok);
        fixture.UseCycle(Collegial);
        Assert.True((await service.ResetWeightToOfficialAsync(
            Year, Collegial, "3APIC", "TECHNOLOGY", "إرجاع", null)).Ok);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            RuleSet active = await db.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
            ExamCountRule retiredExam = await db.ExamCountRules.IgnoreQueryFilters()
                .SingleAsync(row => row.RuleSetId == active.Id && row.Source == RuleSource.Custom);
            Assert.NotNull(retiredExam.DeletedAt);
            SubjectWeightRule retiredWeight = await db.SubjectWeightRules.IgnoreQueryFilters()
                .SingleAsync(row => row.RuleSetId == active.Id && row.Source == RuleSource.Custom);
            Assert.NotNull(retiredWeight.DeletedAt);

            Assert.Equal(0, await db.ExamCountRules.CountAsync(row => row.RuleSetId == active.Id && row.Source == RuleSource.Custom));
            Assert.Equal(0, await db.SubjectWeightRules.CountAsync(row => row.RuleSetId == active.Id && row.Source == RuleSource.Custom));
            Assert.Equal(
                2,
                await db.RuleChangeLogs.CountAsync(row => row.Action == RuleChangeActions.ResetOfficial));
        }

        examCount.ExamCount = 4;
        weight.ExamWeightBps = 8000;
        weight.ActivityWeightBps = 2000;
        fixture.UseCycle(Qualifiant);
        Assert.True((await service.UpsertCustomExamCountAsync(Year, examCount, "عدد جديد", null)).Ok);
        fixture.UseCycle(Collegial);
        Assert.True((await service.UpsertCustomWeightAsync(Year, weight, "نسبة جديدة", null)).Ok);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            List<ExamCountRule> examRows = await db.ExamCountRules.IgnoreQueryFilters()
                .Where(row => row.Source == RuleSource.Custom)
                .ToListAsync();
            RuleSet active = await db.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active);
            Assert.Single(examRows, row => row.RuleSetId == active.Id && row.DeletedAt == null && row.ExamCount == 4);
            Assert.Contains(examRows, row => row.DeletedAt != null && row.ExamCount == 5);
            Assert.Contains(examRows, row => row.DeletedAt == null && row.ExamCount == 5);

            List<SubjectWeightRule> weightRows = await db.SubjectWeightRules.IgnoreQueryFilters()
                .Where(row => row.Source == RuleSource.Custom)
                .ToListAsync();
            Assert.Single(weightRows, row => row.RuleSetId == active.Id && row.DeletedAt == null && row.ExamWeightBps == 8000);
            Assert.Contains(weightRows, row => row.DeletedAt != null && row.ExamWeightBps == 6000);
            Assert.Contains(weightRows, row => row.DeletedAt == null && row.ExamWeightBps == 6000);
        }
    }

    [Fact]
    public async Task CustomCoefficientFor2BacsVtIsResolvedByStageRuleResolver()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        RuleSetPayload before = await LoadPayloadAsync(fixture);
        CoefficientResolution official = StageRuleResolver.ResolveCoefficient(
            "MATH", null, GradingInput(before));
        Assert.True(official.Ok, official.Code);
        Assert.Equal(7, official.Coefficient);
        Assert.Equal("rule", official.Source);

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
        Assert.Equal(fixture.Clock.GetUtcNow().UtcDateTime, newest.ChangedAt);
        Assert.Equal("tester", newest.ChangedBy);
        Assert.Equal(ReferenceDataTables.Coefficients, newest.TableName);
        Assert.NotEqual(fixture.RuleSetId, newest.RuleSetId);
        Assert.Contains("MATH", newest.EntityKey, StringComparison.Ordinal);
        Assert.Equal("إرجاع", newest.Reason);
        Assert.Equal("M-3", newest.MemoRef);
        Assert.NotNull(newest.OldValue);
        using JsonDocument resetValue = JsonDocument.Parse(newest.NewValue!);
        Assert.Equal(4, resetValue.RootElement.GetProperty("coefficient").GetInt32());
        Assert.Equal("official", resetValue.RootElement.GetProperty("source").GetString());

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
        using JsonDocument initialValue = JsonDocument.Parse(all[2].OldValue!);
        Assert.Equal(4, initialValue.RootElement.GetProperty("coefficient").GetInt32());
    }

    [Fact]
    public async Task SeededV3DefaultsHaveZeroMissingRulesAcrossAllCycles()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        Assert.Empty(await service.GetMissingRulesAsync(Year, Qualifiant));
        fixture.UseCycle(Collegial);
        Assert.Empty(await service.GetMissingRulesAsync(Year, Collegial));
        fixture.UseCycle(CycleCodes.Primary);
        Assert.Empty(await service.GetMissingRulesAsync(Year, CycleCodes.Primary));
    }

    [Fact]
    public async Task MissingRulesExposeRemovedCoverageAndLocalCorrectionsCloseTheGaps()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            await db.CoefficientRules
                .Where(row => row.RuleSetId == fixture.RuleSetId && row.StreamCode == "2BACSVT")
                .ExecuteDeleteAsync();
            await db.SubjectWeightRules
                .Where(row => row.RuleSetId == fixture.RuleSetId
                    && row.CycleCode == Collegial
                    && row.LevelCode == "3APIC"
                    && row.SubjectCode == "TECHNOLOGY")
                .ExecuteDeleteAsync();
            await db.ExamCountRules
                .Where(row => row.RuleSetId == fixture.RuleSetId
                    && row.CycleCode == Collegial
                    && row.LevelCode == "1APIC"
                    && row.SubjectCode == "MATH")
                .ExecuteDeleteAsync();
        }

        IReadOnlyList<MissingRuleView> qualifiantBefore = await service.GetMissingRulesAsync(Year, Qualifiant);
        Assert.Null(Assert.Single(
            qualifiantBefore,
            view => view.LevelCode == "2BAC" && view.StreamCode == "2BACSVT" && view.Kind == MissingRuleKinds.Coefficient).Subjects);

        IReadOnlyList<MissingRuleView> collegialBefore = await service.GetMissingRulesAsync(Year, Collegial);
        MissingRuleView technology = Assert.Single(
            collegialBefore, view => view.LevelCode == "3APIC" && view.Kind == MissingRuleKinds.Weight);
        Assert.Equal(["TECHNOLOGY"], technology.Subjects!.Select(subject => subject.Code));
        Assert.Equal("التكنولوجيا", technology.Subjects![0].Label);
        MissingRuleView counts = Assert.Single(
            collegialBefore, view => view.LevelCode == "1APIC" && view.Kind == MissingRuleKinds.ExamCount);
        Assert.Equal(["MATH"], counts.Subjects!.Select(subject => subject.Code));
        Assert.DoesNotContain(collegialBefore, view => view.Kind == MissingRuleKinds.Coefficient);

        RuleEditResult coefficient = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit
            {
                CycleCode = Qualifiant, LevelCode = "2BAC", StreamCode = "2BACSVT", SubjectCode = "MATH", Coefficient = 7,
            },
            "مذكرة المسلك", null);
        Assert.True(coefficient.Ok, coefficient.ErrorCode);
        fixture.UseCycle(Collegial);
        RuleEditResult examCount = await service.UpsertCustomExamCountAsync(
            Year,
            new ExamCountEdit { CycleCode = Collegial, LevelCode = "1APIC", SubjectCode = "MATH", ExamCount = 3 },
            "عدد فروض المؤسسة", null);
        Assert.True(examCount.Ok, examCount.ErrorCode);
        RuleEditResult weight = await service.UpsertCustomWeightAsync(
            Year,
            new SubjectWeightEdit
            {
                CycleCode = Collegial, LevelCode = "3APIC", SubjectCode = "TECHNOLOGY", ExamWeightBps = 7500, ActivityWeightBps = 2500,
            },
            "نسبة المؤسسة", null);
        Assert.True(weight.Ok, weight.ErrorCode);

        IReadOnlyList<MissingRuleView> qualifiantAfter = await service.GetMissingRulesAsync(Year, Qualifiant);
        Assert.DoesNotContain(qualifiantAfter, view => view.StreamCode == "2BACSVT");
        IReadOnlyList<MissingRuleView> collegialAfter = await service.GetMissingRulesAsync(Year, Collegial);
        Assert.DoesNotContain(collegialAfter, view => view.Kind == MissingRuleKinds.Weight);
        Assert.DoesNotContain(collegialAfter, view => view.Kind == MissingRuleKinds.ExamCount);
    }

    [Fact]
    public async Task PerLevelWeightUpsertDriftsAndResetsIndependently()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();

        IReadOnlyList<SubjectWeightRuleView> before = await service.GetWeightsAsync(Year, Qualifiant);
        Assert.Contains(before, row => row.LevelCode == "TC" && row.SubjectCode == "MATH" && row.EffectiveExamWeightBps == 10000);
        Assert.Contains(before, row => row.LevelCode == "2BAC" && row.SubjectCode == "MATH" && row.EffectiveExamWeightBps == 10000);

        RuleEditResult edit = await service.UpsertCustomWeightAsync(
            Year,
            new SubjectWeightEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 4000 },
            "تعديل الجذع", null);
        Assert.True(edit.Ok, edit.ErrorCode);

        IReadOnlyList<SubjectWeightRuleView> afterEdit = await service.GetWeightsAsync(Year, Qualifiant);
        SubjectWeightRuleView tc = Assert.Single(afterEdit, row => row.LevelCode == "TC" && row.SubjectCode == "MATH");
        SubjectWeightRuleView twoBac = Assert.Single(afterEdit, row => row.LevelCode == "2BAC" && row.SubjectCode == "MATH");
        Assert.Equal(6000, tc.EffectiveExamWeightBps);
        Assert.Equal("custom", tc.Source);
        Assert.Equal(10000, twoBac.EffectiveExamWeightBps);
        Assert.Equal("official", twoBac.Source);

        RuleEditResult reset = await service.ResetWeightToOfficialAsync(Year, Qualifiant, "TC", "MATH", "إرجاع", null);
        Assert.True(reset.Ok, reset.ErrorCode);
        SubjectWeightRuleView afterReset = Assert.Single(
            await service.GetWeightsAsync(Year, Qualifiant),
            row => row.LevelCode == "TC" && row.SubjectCode == "MATH");
        Assert.Equal(10000, afterReset.EffectiveExamWeightBps);
        Assert.Equal("official", afterReset.Source);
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
                (await db.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active)).Id,
                Qualifiant,
                "TC",
                "TCS",
                "MATH");
        }

        IReadOnlyList<CoefficientRuleView> after = await service.GetCoefficientsAsync(Year, Qualifiant, "TC", "TCS");
        Assert.True(after.Single(view => view.SubjectCode == "MATH").IsDrifted);
    }

    [Fact]
    public async Task SuccessiveEditsKeepAllPriorRowsAndMoveYearCycleBinding()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            db.CycleProfiles.Add(new Pencil2.Domain.Lookups.CycleProfile
            {
                CycleCode = Qualifiant, ProfileVersion = "v1",
            });
            db.CycleProfileAssignments.Add(new Pencil2.Domain.Lookups.CycleProfileAssignment
            {
                SchoolYear = Year, CycleCode = Qualifiant, ProfileVersion = "v1", RuleSetId = fixture.RuleSetId,
            });
            await db.SaveChangesAsync();
        }

        EfReferenceDataService service = fixture.CreateService();
        string original = await SnapshotRowsAsync(fixture, fixture.RuleSetId);
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "coefficient", "C")).Ok);
        int coefficientRevision = await ActiveIdAsync(fixture);
        string afterCoefficient = await SnapshotRowsAsync(fixture, coefficientRevision);
        Assert.True((await service.UpsertCustomExamCountAsync(Year,
            new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 5 },
            "count", "E")).Ok);
        int countRevision = await ActiveIdAsync(fixture);
        string afterCount = await SnapshotRowsAsync(fixture, countRevision);
        Assert.True((await service.UpsertCustomWeightAsync(Year,
            new SubjectWeightEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 4000 },
            "weight", "W")).Ok);
        int weightRevision = await ActiveIdAsync(fixture);

        Assert.Equal(original, await SnapshotRowsAsync(fixture, fixture.RuleSetId));
        Assert.Equal(afterCoefficient, await SnapshotRowsAsync(fixture, coefficientRevision));
        Assert.Equal(afterCount, await SnapshotRowsAsync(fixture, countRevision));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Equal(4, await check.RuleSets.CountAsync());
        Assert.Equal(3, await check.RuleSets.CountAsync(row => row.Status == RuleSetStatuses.Closed));
        Assert.Equal(weightRevision, (await check.CycleProfileAssignments.SingleAsync()).RuleSetId);
        Assert.Equal(new[] { coefficientRevision, countRevision, weightRevision },
            await check.RuleChangeLogs.OrderBy(row => row.Id).Select(row => row.RuleSetId!.Value).ToArrayAsync());
    }

    [Fact]
    public async Task IdenticalEditsAndMissingResetsDoNotCreateRevisionsOrLogs()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 4), "same", null)).Ok);
        Assert.True((await service.ResetCoefficientToOfficialAsync(Year, Qualifiant, "TC", "TCS", "MATH", "same", null)).Ok);
        Assert.True((await service.ResetExamCountToOfficialAsync(Year, Qualifiant, "TC", "MATH", "same", null)).Ok);
        Assert.True((await service.ResetWeightToOfficialAsync(Year, Qualifiant, "TC", "MATH", "same", null)).Ok);
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "change", null)).Ok);
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "same", null)).Ok);
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        Assert.Equal(2, await db.RuleSets.CountAsync());
        Assert.Single(await db.RuleChangeLogs.ToListAsync());
    }

    [Theory]
    [InlineData("coefficient", false)]
    [InlineData("count", false)]
    [InlineData("weight", false)]
    [InlineData("coefficient", true)]
    [InlineData("count", true)]
    [InlineData("weight", true)]
    public async Task ConcurrentPublicationRejectsStaleEditOrResetWithoutAnotherRevision(string kind, bool reset)
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService ordinary = fixture.CreateService();
        if (reset)
        {
            Assert.True((await WriteRuleAsync(ordinary, kind, false)).Ok);
        }

        var barrier = new TransactionBarrier();
        EfReferenceDataService delayed = fixture.CreateService(barrier);
        Task<RuleEditResult> pending = WriteRuleAsync(delayed, kind, reset);
        try
        {
            await barrier.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True((await ordinary.UpsertCustomCoefficientAsync(
                Year, Coefficient("MATH", reset && kind == "coefficient" ? 7 : 6), "concurrent", null)).Ok);
            int currentId = await ActiveIdAsync(fixture);
            string currentRows = await SnapshotRowsAsync(fixture, currentId);
            await using Pencil2DbContext before = fixture.Factory.CreateDbContext();
            int logs = await before.RuleChangeLogs.CountAsync();

            barrier.Continue.TrySetResult();
            BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => pending);
            Assert.Equal(StageRuleErrorCodes.InvalidRuleVersion, error.Code);
            Assert.Equal(currentId, await ActiveIdAsync(fixture));
            Assert.Equal(currentRows, await SnapshotRowsAsync(fixture, currentId));
            await using Pencil2DbContext after = fixture.Factory.CreateDbContext();
            Assert.Equal(logs, await after.RuleChangeLogs.CountAsync());
        }
        finally
        {
            barrier.Continue.TrySetResult();
        }
    }

    [Theory]
    [InlineData("coefficient")]
    [InlineData("count")]
    [InlineData("weight")]
    public async Task MutatingCallerEditDuringPublicationDoesNotChangeCapturedValues(string kind)
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        var barrier = new TransactionBarrier();
        EfReferenceDataService service = fixture.CreateService(barrier);
        var coefficient = Coefficient("MATH", 6);
        var count = new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "*", SubjectCode = "MATH", ExamCount = 5 };
        var weight = new SubjectWeightEdit
        {
            CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 4000,
        };
        Task<RuleEditResult> pending = kind switch
        {
            "coefficient" => service.UpsertCustomCoefficientAsync(Year, coefficient, "captured", null),
            "count" => service.UpsertCustomExamCountAsync(Year, count, "captured", null),
            _ => service.UpsertCustomWeightAsync(Year, weight, "captured", null),
        };
        try
        {
            await barrier.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
            coefficient.Coefficient = 12;
            count.ExamCount = 9;
            weight.ExamWeightBps = 9000;
            weight.ActivityWeightBps = 1000;
            barrier.Continue.TrySetResult();
            Assert.True((await pending).Ok);
            await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
            RuleChangeLog log = await check.RuleChangeLogs.SingleAsync();
            using JsonDocument changed = JsonDocument.Parse(log.NewValue!);
            Assert.Equal(kind switch { "coefficient" => 6, "count" => 5, _ => 6000 },
                changed.RootElement.GetProperty(kind switch
                {
                    "coefficient" => "coefficient", "count" => "exam_count", _ => "exam_weight_bps",
                }).GetInt32());
        }
        finally
        {
            barrier.Continue.TrySetResult();
        }
    }

    private static Task<RuleEditResult> WriteRuleAsync(EfReferenceDataService service, string kind, bool reset) =>
        (kind, reset) switch
        {
            ("coefficient", false) => service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "change", null),
            ("count", false) => service.UpsertCustomExamCountAsync(Year,
                new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "*", SubjectCode = "MATH", ExamCount = 5 }, "change", null),
            ("weight", false) => service.UpsertCustomWeightAsync(Year,
                new SubjectWeightEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 4000 }, "change", null),
            ("coefficient", true) => service.ResetCoefficientToOfficialAsync(Year, Qualifiant, "TC", "TCS", "MATH", "reset", null),
            ("count", true) => service.ResetExamCountToOfficialAsync(Year, Qualifiant, "TC", "MATH", "reset", null),
            _ => service.ResetWeightToOfficialAsync(Year, Qualifiant, "TC", "MATH", "reset", null),
        };

    [Fact]
    public async Task SeedBumpPreservesAllCustomRowsAndTheEntirePreviousRevision()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "coefficient", null)).Ok);
        Assert.True((await service.UpsertCustomExamCountAsync(Year,
            new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 5 },
            "count", null)).Ok);
        Assert.True((await service.UpsertCustomWeightAsync(Year,
            new SubjectWeightEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamWeightBps = 6000, ActivityWeightBps = 4000 },
            "weight", null)).Ok);
        int previousId = await ActiveIdAsync(fixture);
        string previousRows = await SnapshotRowsAsync(fixture, previousId);

        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            ReferenceDataSnapshot original = ReferenceDataLoader.Load();
            CoefficientSeed[] updated = original.Coefficients.Select(row =>
                row.CycleCode == Qualifiant && row.LevelCode == "TC" && row.StreamCode == "TCS" && row.SubjectCode == "MATH"
                    ? row with { Coefficient = 5 } : row).ToArray();
            await RuleProvisioner.EnsureYearAsync(db, Year, original with { SeedVersion = original.SeedVersion + 1, Coefficients = updated });
        }

        Assert.Equal(previousRows, await SnapshotRowsAsync(fixture, previousId));
        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        int activeId = (await check.RuleSets.SingleAsync(row => row.Status == RuleSetStatuses.Active)).Id;
        Assert.NotEqual(previousId, activeId);
        Assert.Equal(RuleSetStatuses.Closed, (await check.RuleSets.SingleAsync(row => row.Id == previousId)).Status);
        Assert.Equal(6, (await check.CoefficientRules.SingleAsync(row => row.RuleSetId == activeId && row.Source == RuleSource.Custom)).Coefficient);
        Assert.Equal(5, (await check.ExamCountRules.SingleAsync(row => row.RuleSetId == activeId && row.Source == RuleSource.Custom)).ExamCount);
        Assert.Equal(6000, (await check.SubjectWeightRules.SingleAsync(row => row.RuleSetId == activeId && row.Source == RuleSource.Custom)).ExamWeightBps);
    }

    [Fact]
    public async Task PublishedRowsRejectAppendModifyAndDeleteThroughSyncAndAsyncSaves()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "change", null)).Ok);
        int activeId = await ActiveIdAsync(fixture);

        string[] kinds = ["coefficient", "count", "weight"];
        string[] operations = ["append", "modify", "delete"];
        bool[] saveModes = [false, true];
        bool[] explicitAcceptModes = [false, true];
        var cases = from setId in new[] { fixture.RuleSetId, activeId }
                    from kind in kinds
                    from operation in operations
                    from asynchronous in saveModes
                    from explicitAccept in explicitAcceptModes
                    select (setId, kind, operation, asynchronous, explicitAccept);
        foreach (var (setId, kind, operation, asynchronous, explicitAccept) in cases)
        {
            await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
            AuditableEntity row = kind switch
            {
                "coefficient" => await db.CoefficientRules.FirstAsync(row => row.RuleSetId == setId),
                "count" => await db.ExamCountRules.FirstAsync(row => row.RuleSetId == setId),
                _ => await db.SubjectWeightRules.FirstAsync(row => row.RuleSetId == setId),
            };
            if (operation == "append")
            {
                db.Entry(row).State = EntityState.Detached;
                row.Id = 0;
                db.Add(row);
            }
            else if (operation == "delete")
            {
                db.Remove(row);
            }
            else
            {
                db.Entry(row).Property("Reason").CurrentValue = "direct mutation";
            }

            if (asynchronous)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    explicitAccept ? db.SaveChangesAsync(false) : db.SaveChangesAsync());
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() =>
                    explicitAccept ? db.SaveChanges(false) : db.SaveChanges());
            }
        }
    }

    [Fact]
    public async Task PublishedHeaderCannotBeReopenedToBypassRowProtection()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        Assert.True((await service.UpsertCustomCoefficientAsync(Year, Coefficient("MATH", 6), "change", null)).Ok);
        int activeId = await ActiveIdAsync(fixture);

        foreach (int id in new[] { fixture.RuleSetId, activeId })
        {
            await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
            RuleSet set = await db.RuleSets.SingleAsync(row => row.Id == id);
            set.Status = "draft";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task CountAndWeightChangesAuditEffectiveValuesAndRepeatedEditsAreNoOps()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        EfReferenceDataService service = fixture.CreateService();
        int officialCount;
        int officialExamWeight;
        int officialActivityWeight;
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            officialCount = (await db.ExamCountRules.SingleAsync(row => row.RuleSetId == fixture.RuleSetId
                && row.CycleCode == Qualifiant && row.LevelCode == "TC" && row.SubjectCode == "MATH")).ExamCount;
            SubjectWeightRule official = await db.SubjectWeightRules.SingleAsync(row => row.RuleSetId == fixture.RuleSetId
                && row.CycleCode == Qualifiant && row.LevelCode == "TC" && row.SubjectCode == "MATH");
            officialExamWeight = official.ExamWeightBps;
            officialActivityWeight = official.ActivityWeightBps;
        }

        var count = new ExamCountEdit { CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH", ExamCount = officialCount == 5 ? 4 : 5 };
        var weight = new SubjectWeightEdit
        {
            CycleCode = Qualifiant, LevelCode = "TC", SubjectCode = "MATH",
            ExamWeightBps = officialExamWeight == 6000 ? 7000 : 6000,
            ActivityWeightBps = officialExamWeight == 6000 ? 3000 : 4000,
        };
        Assert.True((await service.UpsertCustomExamCountAsync(Year, count, "count", "C")).Ok);
        Assert.True((await service.UpsertCustomExamCountAsync(Year, count, "same", null)).Ok);
        Assert.True((await service.UpsertCustomWeightAsync(Year, weight, "weight", "W")).Ok);
        Assert.True((await service.UpsertCustomWeightAsync(Year, weight, "same", null)).Ok);
        Assert.True((await service.ResetExamCountToOfficialAsync(Year, Qualifiant, "TC", "MATH", "reset count", "RC")).Ok);
        Assert.True((await service.ResetWeightToOfficialAsync(Year, Qualifiant, "TC", "MATH", "reset weight", "RW")).Ok);
        Assert.True((await service.ResetExamCountToOfficialAsync(Year, Qualifiant, "TC", "MATH", "same", null)).Ok);
        Assert.True((await service.ResetWeightToOfficialAsync(Year, Qualifiant, "TC", "MATH", "same", null)).Ok);

        await using Pencil2DbContext check = fixture.Factory.CreateDbContext();
        Assert.Equal(5, await check.RuleSets.CountAsync());
        List<RuleChangeLog> logs = await check.RuleChangeLogs.OrderBy(row => row.Id).ToListAsync();
        Assert.Equal(4, logs.Count);
        Assert.Equal("C", logs[0].MemoRef);
        Assert.Equal("W", logs[1].MemoRef);
        Assert.Equal("RC", logs[2].MemoRef);
        Assert.Equal("RW", logs[3].MemoRef);
        using JsonDocument oldCount = JsonDocument.Parse(logs[0].OldValue!);
        using JsonDocument oldWeight = JsonDocument.Parse(logs[1].OldValue!);
        using JsonDocument resetCount = JsonDocument.Parse(logs[2].NewValue!);
        using JsonDocument resetWeight = JsonDocument.Parse(logs[3].NewValue!);
        Assert.Equal(officialCount, oldCount.RootElement.GetProperty("exam_count").GetInt32());
        Assert.Equal(officialExamWeight, oldWeight.RootElement.GetProperty("exam_weight_bps").GetInt32());
        Assert.Equal(officialActivityWeight, oldWeight.RootElement.GetProperty("activity_weight_bps").GetInt32());
        Assert.Equal(officialCount, resetCount.RootElement.GetProperty("exam_count").GetInt32());
        Assert.Equal(officialExamWeight, resetWeight.RootElement.GetProperty("exam_weight_bps").GetInt32());
        Assert.All(new[] { oldCount, oldWeight, resetCount, resetWeight },
            value => Assert.Equal("official", value.RootElement.GetProperty("source").GetString()));
    }

    [Fact]
    public async Task SectionTrackAndCrossCycleEducationLevelsAreExcludedFromReferenceDataAndWrites()
    {
        await using ReferenceDataFixture fixture = await ReferenceDataFixture.CreateAsync();
        await using (Pencil2DbContext db = fixture.Factory.CreateDbContext())
        {
            // Mirrors rows inserted by EfStudentRepository.ResolveLevel / QualifiantSectionLevelBackfill
            // plus stray cross-cycle rows in education_levels.
            db.EducationLevels.AddRange(
                new EducationLevel { LevelCode = "TCSF", CycleCode = Qualifiant, LabelAr = "جذع مشترك علمي فرنسية", SortOrder = 99, IsActive = true, Source = RuleSource.Custom },
                new EducationLevel { LevelCode = "1BACSH", CycleCode = Qualifiant, LabelAr = "الأولى باك آداب وعلوم إنسانية", SortOrder = 99, IsActive = true, Source = RuleSource.Custom },
                new EducationLevel { LevelCode = "2BACSH", CycleCode = Qualifiant, LabelAr = "الثانية باك علوم إنسانية", SortOrder = 99, IsActive = true, Source = RuleSource.Custom },
                new EducationLevel { LevelCode = "2BACSPF", CycleCode = Qualifiant, LabelAr = "الثانية باك فيزياء فرنسية", SortOrder = 99, IsActive = true, Source = RuleSource.Custom },
                new EducationLevel { LevelCode = "1APIC", CycleCode = Qualifiant, LabelAr = "الأولى إعدادي", SortOrder = 99, IsActive = true, Source = RuleSource.Custom },
                new EducationLevel { LevelCode = "TC", CycleCode = Collegial, LabelAr = "الجذع المشترك", SortOrder = 99, IsActive = true, Source = RuleSource.Custom });
            await db.SaveChangesAsync();
        }

        EfReferenceDataService service = fixture.CreateService();

        ReferenceDataCatalogs qualifiantCatalogs = await service.GetCatalogsAsync(Qualifiant);
        Assert.Equal(["TC", "1BAC", "2BAC"], qualifiantCatalogs.Levels.Select(option => option.Code).ToArray());

        ReferenceDataCatalogs collegialCatalogs = await service.GetCatalogsAsync(Collegial);
        Assert.Equal(["1APIC", "2APIC", "3APIC"], collegialCatalogs.Levels.Select(option => option.Code).ToArray());

        IReadOnlyList<LookupLabelView> qualifiantLabels = await service.GetLabelsAsync(Qualifiant);
        Assert.Equal(["TC", "1BAC", "2BAC"],
            qualifiantLabels.Where(row => row.TableName == ReferenceDataTables.Levels).Select(row => row.Code).ToArray());

        IReadOnlyList<LookupLabelView> collegialLabels = await service.GetLabelsAsync(Collegial);
        Assert.Equal(["1APIC", "2APIC", "3APIC"],
            collegialLabels.Where(row => row.TableName == ReferenceDataTables.Levels).Select(row => row.Code).ToArray());

        // Official bulletins cover 1BACSH and 2BACSH under 1BAC/2BAC; track rows in education_levels
        // must neither hijack prefix resolution nor create bogus missing-coefficient gaps.
        string[] qualifiantLevels = ["TC", "1BAC", "2BAC"];
        string[] collegialLevels = ["1APIC", "2APIC", "3APIC"];

        IReadOnlyList<MissingRuleView> qualifiantMissing = await service.GetMissingRulesAsync(Year, Qualifiant);
        Assert.All(qualifiantMissing, gap => Assert.Contains(gap.LevelCode, qualifiantLevels));
        Assert.DoesNotContain(qualifiantMissing, gap => gap.StreamCode is "1BACSH" or "2BACSH");

        IReadOnlyList<MissingRuleView> collegialMissing = await service.GetMissingRulesAsync(Year, Collegial);
        Assert.All(collegialMissing, gap => Assert.Contains(gap.LevelCode, collegialLevels));

        RuleEditResult trackCoeff = await service.UpsertCustomCoefficientAsync(
            Year,
            new CoefficientEdit { CycleCode = Qualifiant, LevelCode = "TCSF", StreamCode = "*", SubjectCode = "MATH", Coefficient = 4 },
            "سبب", null);
        Assert.False(trackCoeff.Ok);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, trackCoeff.ErrorCode);

        RuleEditResult trackLabel = await service.UpdateLabelAsync(
            Year, ReferenceDataTables.Levels, "TCSF", Qualifiant, "تسمية", "سبب", null);
        Assert.False(trackLabel.Ok);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, trackLabel.ErrorCode);

        fixture.UseCycle(Collegial);
        RuleEditResult crossCycleExamCount = await service.UpsertCustomExamCountAsync(
            Year,
            new ExamCountEdit { CycleCode = Collegial, LevelCode = "TC", SubjectCode = "MATH", ExamCount = 2 },
            "سبب", null);
        Assert.False(crossCycleExamCount.Ok);
        Assert.Equal(StageRuleErrorCodes.RulesInputInvalid, crossCycleExamCount.ErrorCode);
    }

    private static async Task<int> ActiveIdAsync(ReferenceDataFixture fixture)
    {
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        return await db.RuleSets.Where(row => row.Status == RuleSetStatuses.Active).Select(row => row.Id).SingleAsync();
    }

    private static async Task<string> SnapshotRowsAsync(ReferenceDataFixture fixture, int setId)
    {
        await using Pencil2DbContext db = fixture.Factory.CreateDbContext();
        List<CoefficientRule> coefficients = await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == setId).OrderBy(row => row.Id).ToListAsync();
        List<ExamCountRule> counts = await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == setId).OrderBy(row => row.Id).ToListAsync();
        List<SubjectWeightRule> weights = await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == setId).OrderBy(row => row.Id).ToListAsync();
        return JsonSerializer.Serialize(new { coefficients, counts, weights });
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
        return (await new EfStageRuleSetStore(fixture.Factory).GetActiveAsync(Year, Qualifiant))!;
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
                LevelCode = seed.LevelCode,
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
        private readonly byte[] key;

        private ReferenceDataFixture(Pencil2DbContextFactory factory, string dbPath, int ruleSetId, byte[] key)
        {
            Factory = factory;
            DbPath = dbPath;
            RuleSetId = ruleSetId;
            this.key = key;
        }

        public Pencil2DbContextFactory Factory { get; }

        public string DbPath { get; }

        public int RuleSetId { get; }

        public StubActorProvider Actor { get; } = new();

        public StubCurrentUser CurrentUser { get; } = new();
        public FixedClock Clock { get; } = new();

        public static async Task<ReferenceDataFixture> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), "pencil2-refdata-" + Guid.NewGuid().ToString("N") + ".db");
            var clock = new FixedClock();
            var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, clock);
            int ruleSetId;
            try
            {
                await using Pencil2DbContext db = factory.CreateDbContext();
                await db.Database.MigrateAsync();
                await LookupSeeder.SeedAsync(db);
                RuleSet set = new()
                {
                    SchoolYear = Year,
                    Revision = 1,
                    Status = "draft",
                    Reason = "test",
                    SeedVersion = LookupSeedData.SeedVersion,
                };
                db.RuleSets.Add(set);
                await db.SaveChangesAsync();
                ruleSetId = set.Id;
                SeedOfficialRows(db, ruleSetId);
                await db.SaveChangesAsync();
                set.Status = RuleSetStatuses.Active;
                await db.SaveChangesAsync();
            }
            catch
            {
                DeleteDatabase(dbPath);
                throw;
            }

            return new ReferenceDataFixture(factory, dbPath, ruleSetId, key);
        }

        public EfReferenceDataService CreateService() => new(
            Factory, Actor, CurrentUser, guard: new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock));

        public EfReferenceDataService CreateService(TransactionBarrier barrier)
        {
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(DbPath))
                .AddInterceptors(new SqlitePragmaInterceptor(() => (byte[])key.Clone(), true), barrier)
                .Options;
            return new EfReferenceDataService(new BarrierFactory(options, Clock, CurrentUser), Actor, CurrentUser,
                guard: new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock));
        }

        public void UseCycle(string cycle) =>
            Actor.Current = new ActorContext(1, cycle, new HashSet<string> { Roles.Directeur });

        public ValueTask DisposeAsync()
        {
            DeleteDatabase(DbPath);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BarrierFactory(
        DbContextOptions<Pencil2DbContext> options, TimeProvider clock, ICurrentUser user)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options, clock, user);
    }

    private sealed class TransactionBarrier : DbTransactionInterceptor
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Reached.TrySetResult();
            await Continue.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; set; } = new(
            1, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur });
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

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
