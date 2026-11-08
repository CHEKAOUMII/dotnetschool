using System.Collections.Generic;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

/// <summary>M: critical boundary is inclusive and zero catalog sizes stay finite.</summary>
public sealed class RiskThresholdTests
{
    [Fact]
    public void ExactlySeventyPercentBelowPassMarkIsCritical()
    {
        List<double> subjects = [.. Enumerable.Repeat(5d, 7), .. Enumerable.Repeat(15d, 3)];
        RiskAssessment result = StudentRiskEngine.Compute(new RiskInputs
        {
            GeneralAverage = 15,
            SubjectAverages = subjects,
        });

        Assert.Equal(RiskLevel.Critical, result.Layer1.Level);
    }

    [Fact]
    public void ZeroCatalogSizesDoNotProduceNaNOrInfinity()
    {
        RiskAssessment result = StudentRiskEngine.Compute(
            new RiskInputs
            {
                Economic = new RiskEconomicInputs
                {
                    Status = "poor",
                    UnmetNeeds = ["a", "b"],
                    IncomeSource = "none",
                },
                Health = new RiskHealthInputs
                {
                    HealthGen = "bad",
                    PsychSymptoms = ["a"],
                    LearningDisorders = ["b"],
                },
            },
            new RiskConfig { EconomicCatalogSize = 0, HealthCatalogSize = 0 });

        Assert.True(double.IsFinite(result.Layer2.Composite));
        Assert.True(double.IsFinite(result.Layer2.D.Score));
        Assert.True(double.IsFinite(result.Layer2.E.Score));
        Assert.True(double.IsFinite(result.Final.Score));
    }
}
