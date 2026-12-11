using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.StageRules;

/// <summary>
/// Unit tests pinning the Best() rule precedence policy:
/// custom (admin_override) beats ministry-official (rule) within the same key,
/// regardless of the sequence ordering of rows in the rule set payload.
/// </summary>
public sealed class StageRuleResolverPrecedenceTests
{
    private const string Qualifiant = "secondary_qualifiant";

    [Fact]
    public void CoefficientRuleCustomBeatsOfficialRegardlessOfOrder()
    {
        var inputOfficialFirst = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "TCS",
            StreamCode = "STE",
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Coefficients =
                [
                    new CoefficientRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        StreamCode = "STE",
                        SubjectCode = "MATH",
                        Coefficient = 2,
                        Source = RuleSource.Official,
                    },
                    new CoefficientRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        StreamCode = "STE",
                        SubjectCode = "MATH",
                        Coefficient = 5,
                        Source = RuleSource.Custom,
                    },
                ],
            },
        };

        var inputCustomFirst = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "TCS",
            StreamCode = "STE",
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Coefficients =
                [
                    new CoefficientRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        StreamCode = "STE",
                        SubjectCode = "MATH",
                        Coefficient = 5,
                        Source = RuleSource.Custom,
                    },
                    new CoefficientRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        StreamCode = "STE",
                        SubjectCode = "MATH",
                        Coefficient = 2,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var inputOfficialOnly = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "TCS",
            StreamCode = "STE",
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Coefficients =
                [
                    new CoefficientRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        StreamCode = "STE",
                        SubjectCode = "MATH",
                        Coefficient = 2,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var resOffFirst = StageRuleResolver.ResolveCoefficient("MATH", null, inputOfficialFirst);
        var resCustFirst = StageRuleResolver.ResolveCoefficient("MATH", null, inputCustomFirst);
        var resOffOnly = StageRuleResolver.ResolveCoefficient("MATH", null, inputOfficialOnly);

        Assert.True(resOffFirst.Ok);
        Assert.Equal(5, resOffFirst.Coefficient);
        Assert.Equal("admin_override", resOffFirst.Source);

        Assert.True(resCustFirst.Ok);
        Assert.Equal(5, resCustFirst.Coefficient);
        Assert.Equal("admin_override", resCustFirst.Source);

        Assert.True(resOffOnly.Ok);
        Assert.Equal(2, resOffOnly.Coefficient);
        Assert.Equal("rule", resOffOnly.Source);
    }

    [Fact]
    public void ExamCountRuleCustomBeatsOfficialRegardlessOfOrder()
    {
        var inputOfficialFirst = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "TCS",
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                ExamCounts =
                [
                    new ExamCountRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        SubjectCode = "MATH",
                        ExamCount = 2,
                        Source = RuleSource.Official,
                    },
                    new ExamCountRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        SubjectCode = "MATH",
                        ExamCount = 4,
                        Source = RuleSource.Custom,
                    },
                ],
            },
        };

        var inputCustomFirst = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "TCS",
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                ExamCounts =
                [
                    new ExamCountRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        SubjectCode = "MATH",
                        ExamCount = 4,
                        Source = RuleSource.Custom,
                    },
                    new ExamCountRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        SubjectCode = "MATH",
                        ExamCount = 2,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var inputOfficialOnly = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "TCS",
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                ExamCounts =
                [
                    new ExamCountRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "TCS",
                        SubjectCode = "MATH",
                        ExamCount = 2,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var resOffFirst = StageRuleResolver.ResolveExamCount("MATH", null, inputOfficialFirst);
        var resCustFirst = StageRuleResolver.ResolveExamCount("MATH", null, inputCustomFirst);
        var resOffOnly = StageRuleResolver.ResolveExamCount("MATH", null, inputOfficialOnly);

        Assert.True(resOffFirst.Ok);
        Assert.Equal(4, resOffFirst.ExamCount);
        Assert.Equal("admin_override", resOffFirst.Source);

        Assert.True(resCustFirst.Ok);
        Assert.Equal(4, resCustFirst.ExamCount);
        Assert.Equal("admin_override", resCustFirst.Source);

        Assert.True(resOffOnly.Ok);
        Assert.Equal(2, resOffOnly.ExamCount);
        Assert.Equal("rule", resOffOnly.Source);
    }

    [Fact]
    public void SubjectWeightRuleCustomBeatsOfficialRegardlessOfOrder()
    {
        var inputOfficialFirst = new GradingContextInput
        {
            CycleCode = Qualifiant,
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Weights =
                [
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        SubjectCode = "MATH",
                        ExamWeightBps = 7500,
                        ActivityWeightBps = 2500,
                        Source = RuleSource.Official,
                    },
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        SubjectCode = "MATH",
                        ExamWeightBps = 5000,
                        ActivityWeightBps = 5000,
                        Source = RuleSource.Custom,
                    },
                ],
            },
        };

        var inputCustomFirst = new GradingContextInput
        {
            CycleCode = Qualifiant,
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Weights =
                [
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        SubjectCode = "MATH",
                        ExamWeightBps = 5000,
                        ActivityWeightBps = 5000,
                        Source = RuleSource.Custom,
                    },
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        SubjectCode = "MATH",
                        ExamWeightBps = 7500,
                        ActivityWeightBps = 2500,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var inputOfficialOnly = new GradingContextInput
        {
            CycleCode = Qualifiant,
            SubjectCode = "MATH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Weights =
                [
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        SubjectCode = "MATH",
                        ExamWeightBps = 7500,
                        ActivityWeightBps = 2500,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var resOffFirst = StageRuleResolver.ResolveWeights("MATH", inputOfficialFirst);
        var resCustFirst = StageRuleResolver.ResolveWeights("MATH", inputCustomFirst);
        var resOffOnly = StageRuleResolver.ResolveWeights("MATH", inputOfficialOnly);

        Assert.True(resOffFirst.Ok);
        Assert.Equal(0.5, resOffFirst.ExamWeight);
        Assert.Equal(0.5, resOffFirst.ActivityWeight);
        Assert.Equal("admin_override", resOffFirst.Source);

        Assert.True(resCustFirst.Ok);
        Assert.Equal(0.5, resCustFirst.ExamWeight);
        Assert.Equal(0.5, resCustFirst.ActivityWeight);
        Assert.Equal("admin_override", resCustFirst.Source);

        Assert.True(resOffOnly.Ok);
        Assert.Equal(0.75, resOffOnly.ExamWeight);
        Assert.Equal(0.25, resOffOnly.ActivityWeight);
        Assert.Equal("rule", resOffOnly.Source);
    }

    [Fact]
    public void SubjectWeightRuleFallsBackFromExactLevelToWildcardAndResolvesPrimary()
    {
        var input = new GradingContextInput
        {
            CycleCode = Qualifiant,
            LevelCode = "2BAC",
            SubjectCode = "ENGLISH",
            RuleSet = new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, Status = RuleSetStatuses.Active },
                Weights =
                [
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "*",
                        SubjectCode = "ENGLISH",
                        ExamWeightBps = 6000,
                        ActivityWeightBps = 4000,
                        Source = RuleSource.Official,
                    },
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = Qualifiant,
                        LevelCode = "2BAC",
                        SubjectCode = "ENGLISH",
                        ExamWeightBps = 7500,
                        ActivityWeightBps = 2500,
                        Source = RuleSource.Official,
                    },
                    new SubjectWeightRuleRow
                    {
                        RuleSetId = 1,
                        CycleCode = CycleCodes.Primary,
                        LevelCode = "3AP",
                        SubjectCode = "MATH",
                        ExamWeightBps = 10000,
                        ActivityWeightBps = 0,
                        Source = RuleSource.Official,
                    },
                ],
            },
        };

        var exact = StageRuleResolver.ResolveWeights("ENGLISH", input);
        Assert.True(exact.Ok);
        Assert.Equal(0.75, exact.ExamWeight);
        Assert.Equal(0.25, exact.ActivityWeight);

        input.LevelCode = "TC";
        var fallback = StageRuleResolver.ResolveWeights("ENGLISH", input);
        Assert.True(fallback.Ok);
        Assert.Equal(0.60, fallback.ExamWeight);
        Assert.Equal(0.40, fallback.ActivityWeight);

        input.CycleCode = CycleCodes.Primary;
        input.LevelCode = null;
        input.Section = "3AP-1";
        input.SubjectCode = "MATH";
        var primary = StageRuleResolver.ResolveWeights("الرياضيات", input);
        Assert.True(primary.Ok);
        Assert.Equal(1.0, primary.ExamWeight);
        Assert.Equal(0.0, primary.ActivityWeight);

        // 1APIC must never match primary 1AP.
        input.Section = "1APIC-1";
        var wrongCyclePrefix = StageRuleResolver.ResolveWeights("الرياضيات", input);
        Assert.False(wrongCyclePrefix.Ok);
        Assert.Equal(StageRuleErrorCodes.MissingRule, wrongCyclePrefix.Code);
    }
}
