using Pencil2.App.StageRules;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class StageRulesRowsTests
{
    [Fact]
    public void ChangeLogRowsUseTheHouseDateTimeFormat()
    {
        var changedAt = new DateTime(2026, 10, 22, 14, 5, 0, DateTimeKind.Local);
        var row = new ChangeLogRowViewModel(new RuleChangeLogView(
            Id: 1,
            ChangedAt: changedAt,
            ChangedBy: "principal",
            TableName: ReferenceDataTables.Coefficients,
            RuleSetId: null,
            EntityKey: "{}",
            Action: "seed_update",
            OldValue: null,
            NewValue: null,
            Reason: "سبب اختباري",
            MemoRef: null));

        Assert.Equal("22/10/2026 14:05", row.ChangedAtDisplay);
    }

    [Fact]
    public void ExamCountAndWeightRowsDisplayArabicWildcardAndConcreteLevelCodes()
    {
        var wildcardCount = new ExamCountRowViewModel(new ExamCountRuleView(
            CycleCodes.Qualifiant, "*", "MATH", "الرياضيات", 2, null, 2, RuleSourceText.Official, false));
        var scopedWeight = new WeightRowViewModel(new SubjectWeightRuleView(
            CycleCodes.Collegial, "3APIC", "TECHNOLOGY", "التكنولوجيا", 7500, 2500, null, null, 7500, 2500, RuleSourceText.Official, false));
        var wildcardWeight = new WeightRowViewModel(new SubjectWeightRuleView(
            CycleCodes.Qualifiant, "*", "MATH", "الرياضيات", 7500, 2500, null, null, 7500, 2500, RuleSourceText.Official, false));

        Assert.Equal("كل المستويات (*)", wildcardCount.LevelDisplay);
        Assert.Equal("3APIC", scopedWeight.LevelDisplay);
        Assert.Equal("كل المستويات (*)", wildcardWeight.LevelDisplay);
    }

    [Fact]
    public void RuleEditShowsLevelPickerWhenAddingWeight()
    {
        var edit = new RuleEditViewModel(
            RuleEditKind.Weight,
            "إضافة نسبة مادة",
            "قاعدة محلية جديدة",
            canReset: false,
            isNew: true)
        {
            CycleCode = CycleCodes.Qualifiant,
            LevelCode = "TC",
        };

        Assert.True(edit.ShowLevelPicker);
        Assert.Equal("TC", edit.LevelCode);
        Assert.False(edit.ShowStreamPicker);
    }
}
