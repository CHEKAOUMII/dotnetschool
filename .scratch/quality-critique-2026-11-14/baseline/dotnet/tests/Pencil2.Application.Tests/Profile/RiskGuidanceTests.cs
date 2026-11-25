using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class RiskGuidanceTests
{
    [Fact]
    public void MismatchedGuidanceRaisesCompositeAndNotApplicableRedistributesWeight()
    {
        RiskAssessment matched = StudentRiskEngine.Compute(new RiskInputs { Guidance = new(true, 88, "sp") });
        RiskAssessment mismatched = StudentRiskEngine.Compute(new RiskInputs { Guidance = new(true, 28, "sp") });
        Assert.Equal(12, matched.Layer2.F.Score);
        Assert.Equal(72, mismatched.Layer2.F.Score);
        Assert.True(mismatched.Layer2.Composite > matched.Layer2.Composite);
        RiskAssessment excluded = StudentRiskEngine.Compute(new RiskInputs { Guidance = new(false, 28, "sp") });
        Assert.Equal("غير منطبق", excluded.Layer2.F.Detail);
        Assert.Null(excluded.Layer2.F.Level);
        Assert.Equal(0, excluded.Layer2.F.Weight);
        Assert.Equal(1, excluded.Layer2.A.Weight + excluded.Layer2.B.Weight + excluded.Layer2.C.Weight + excluded.Layer2.D.Weight + excluded.Layer2.E.Weight, 10);
    }

    [Theory]
    [InlineData("economic_fragile")]
    [InlineData("family_issues")]
    [InlineData("psych_symptoms")]
    [InlineData("health_issues")]
    [InlineData("excessive_absence")]
    [InlineData("low_grades")]
    [InlineData("guidance_mismatch")]
    public void EachDerivedFlagFollowsItsTrigger(string expected)
    {
        RiskInputs inputs = expected switch
        {
            "economic_fragile" => new() { Economic = new() { Status = "poor" } },
            "family_issues" => new() { Social = new() { Risks = ["neglect"] } },
            "psych_symptoms" => new() { Health = new() { PsychSymptoms = ["anxiety", "crying"] } },
            "health_issues" => new() { Health = new() { HealthGen = "bad" } },
            "excessive_absence" => new() { UnjustifiedHours = 8 },
            "low_grades" => new() { GeneralAverage = 5 },
            "guidance_mismatch" => new() { Guidance = new(true, 28, "sp") },
            _ => throw new ArgumentOutOfRangeException(nameof(expected)),
        };
        Assert.Contains(expected, RiskInputsBuilder.ActiveFlags(inputs, StudentRiskEngine.Compute(inputs)));
    }

    [Fact]
    public void BuilderUsesCurrentProfileAndTabValues()
    {
        StudentAveragesResult averages = new(12, 14, 13, false, new("complete", false, []));
        StudentProfileDto profile = new(null, true, averages, [], new Dictionary<string, double> { ["math"] = 13 },
            true, true, false, 2, 9, [], true, [], true);
        RiskSocialInputs social = new() { FamilyStatus = "widow", DistanceKm = 11, Risks = ["neglect"] };
        RiskEconomicInputs economic = new() { Status = "poor", SupportPrograms = ["meal"] };
        RiskHealthInputs health = new() { HealthGen = "bad" };
        GuidanceResult guidance = new(true, 72, "sp", 12, 14, "good", "", "");
        RiskInputs inputs = RiskInputsBuilder.Build(profile, social, economic, health, guidance);
        Assert.Equal(13, inputs.GeneralAverage);
        Assert.Equal([13], inputs.SubjectAverages);
        Assert.Equal(9, inputs.UnjustifiedHours);
        Assert.Equal(social, inputs.Social);
        Assert.Equal(economic, inputs.Economic);
        Assert.Equal(health, inputs.Health);
        Assert.Equal(new RiskGuidanceInputs(true, 72, "sp"), inputs.Guidance);
    }
}
