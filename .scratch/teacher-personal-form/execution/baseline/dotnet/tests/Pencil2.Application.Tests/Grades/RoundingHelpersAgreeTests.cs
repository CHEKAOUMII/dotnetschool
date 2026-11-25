using Pencil2.Application.Profile;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class RoundingHelpersAgreeTests
{
    [Fact]
    public void RoundingHelpersAgreeOnGradeRange()
    {
        for (int i = 0; i <= 20000; i++)
        {
            double value = i / 1000.0;
            double domainRounded = GradeValues.Round2(value);
            double riskRounded = StudentRiskEngine.Round2(value);
            double bmRounded = BmScoringEngine.Round2(value);

            Assert.Equal(domainRounded, riskRounded);
            Assert.Equal(domainRounded, bmRounded);
        }
    }
}
