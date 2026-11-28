using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class StudentRiskEngineAgeCriterionContractTests
{
    public static TheoryData<RiskAgeInputs?> UnusableAgeEvaluations => new()
    {
        null,
        new(
            null,
            null,
            null,
            CompulsorySchoolingStatus.Unknown,
            false,
            0,
            0,
            null,
            "لا بيانات سن أو تكرار قابلة للتقييم"),
    };

    [Theory]
    [InlineData(RiskLevel.Risk)]
    [InlineData(RiskLevel.Critical)]
    public void RepetitionOnlyEvaluationAddsAgeCriterionWithoutChangingLayerTwo(RiskLevel expectedLevel)
    {
        RiskInputs inputs = CreateInputs();
        RiskAssessment baseline = StudentRiskEngine.Compute(inputs);
        const string detail = "تكراران مرصودان من دون تاريخ ازدياد صالح";
        RiskAgeInputs ageInput = new(
            null,
            null,
            null,
            CompulsorySchoolingStatus.Unknown,
            true,
            1,
            2,
            expectedLevel,
            detail);

        RiskAssessment actual = StudentRiskEngine.Compute(inputs with { AgeOverLevel = ageInput });
        RiskCriterion age = Assert.Single(actual.Layer1.Criteria, criterion => criterion.Key == "AGE");

        Assert.Equal(RiskLevel.Normal, baseline.Layer1.Level);
        Assert.Equal(RiskLevel.Normal, baseline.Layer2.Level);
        Assert.Equal(baseline.Layer1.Criteria.Count + 1, actual.Layer1.Criteria.Count);
        Assert.Equal("تجاوز السن / التكرار", age.Label);
        Assert.Equal(expectedLevel, age.Level);
        Assert.Equal(detail, age.Detail);
        Assert.Equal(expectedLevel, actual.Layer1.Level);
        Assert.Equal(expectedLevel, actual.Final.Level);
        Assert.Equal(baseline.Layer2, actual.Layer2);
        Assert.True(actual.Layer2.F.Weight > 0);
    }

    [Theory]
    [MemberData(nameof(UnusableAgeEvaluations))]
    public void MissingUsableEvaluationPreservesAssessment(RiskAgeInputs? ageInput)
    {
        RiskInputs inputs = CreateInputs();
        RiskAssessment expected = StudentRiskEngine.Compute(inputs);

        RiskAssessment actual = StudentRiskEngine.Compute(inputs with { AgeOverLevel = ageInput });

        AssertAssessmentEqual(expected, actual);
    }

    private static RiskInputs CreateInputs() => new()
    {
        GeneralAverage = 12,
        SubjectAverages = [12, 14],
        UnjustifiedHours = 4,
        ScheduledHours = 40,
        Guidance = new(true, 28, "sp"),
    };

    private static void AssertAssessmentEqual(RiskAssessment expected, RiskAssessment actual)
    {
        Assert.Equal(expected.Layer1.Level, actual.Layer1.Level);
        Assert.Equal(expected.Layer1.Label, actual.Layer1.Label);
        Assert.Equal(expected.Layer1.Criteria.Count, actual.Layer1.Criteria.Count);
        for (int index = 0; index < expected.Layer1.Criteria.Count; index++)
        {
            Assert.Equal(expected.Layer1.Criteria[index], actual.Layer1.Criteria[index]);
        }

        Assert.Equal(expected.Layer2, actual.Layer2);
        Assert.Equal(expected.Final, actual.Final);
        Assert.Equal(expected.Recommendation, actual.Recommendation);
    }
}
