using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Domain.Tests.Grading;

public sealed class GradeBandsTests
{
    [Theory]
    [InlineData(9.99, GradeBand.Poor)]
    [InlineData(9.994, GradeBand.Poor)]
    [InlineData(9.995, GradeBand.Poor)]
    [InlineData(9.996, GradeBand.Pass)]
    [InlineData(10.0, GradeBand.Pass)]
    [InlineData(11.99, GradeBand.Pass)]
    [InlineData(12.0, GradeBand.Average)]
    [InlineData(13.995, GradeBand.Good)]
    [InlineData(16.0, GradeBand.Excellent)]
    [InlineData(20.0, GradeBand.Excellent)]
    public void BoundaryTheoryClassifiesCorrectly(double value, GradeBand expected)
    {
        GradeBand actual = GradeBands.Classify(value);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FormatAverageTextAndColourAgree()
    {
        // 9.996 rounds to 10.00 and should receive the Pass colour (#ffc107), not Poor (#f44336)
        var result9996 = GradeValues.FormatAverage(9.996);
        Assert.Equal("10.00", result9996.Text);
        Assert.Equal("#ffc107", result9996.Color);

        // 13.995 rounds to 14.00 and should receive Good colour (#8bc34a)
        var result13995 = GradeValues.FormatAverage(13.995);
        Assert.Equal("14.00", result13995.Text);
        Assert.Equal("#8bc34a", result13995.Color);
    }
}
