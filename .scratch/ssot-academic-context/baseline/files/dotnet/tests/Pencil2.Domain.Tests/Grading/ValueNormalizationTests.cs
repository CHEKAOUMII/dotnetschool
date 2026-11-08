using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Domain.Tests.Grading;

/// <summary>M: rounding comment and invalid-month canonicalisation.</summary>
public sealed class ValueNormalizationTests
{
    [Theory]
    [InlineData(1.234, 1.23)]
    [InlineData(0.005, 0.01)]
    [InlineData(-1.5, -1.5)]
    public void Round2MatchesJavaScriptMathRound(double input, double expected) =>
        Assert.Equal(expected, GradeValues.Round2(input));

    [Fact]
    public void CanonicalizeLeavesAnInvalidMonthAsEntered()
    {
        Assert.Equal("5", AbsenceMonth.Canonicalize("2024-05"));
        Assert.Equal("2024-13", AbsenceMonth.Canonicalize("2024-13"));
        Assert.Throws<ArgumentException>(() => AbsenceMonth.Validate("2024-13"));
    }
}
