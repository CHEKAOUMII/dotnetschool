using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

/// <summary>H9: French decimal input must not be inflated tenfold by comma grouping.</summary>
public sealed class BmScoringEngineTests
{
    [Theory]
    [InlineData("12,5", 12.5)]
    [InlineData("12.5", 12.5)]
    [InlineData("0,5", 0.5)]
    [InlineData("1 234,56", 1234.56)]
    [InlineData("\u00A01\u202F234,56", 1234.56)]
    [InlineData("1.234,56", 1234.56)]
    [InlineData("1,234.56", 1234.56)]
    public void DecimalInputIsParsedWithFrenchOrEnglishSeparators(string input, double expected)
    {
        BmScore score = BmScoringEngine.ComputeGuidance(
            new Dictionary<string, object?> { ["alignment_score"] = input });

        Assert.Equal(expected, Assert.IsType<double>(score.SubScores["alignment"]), precision: 2);
    }

    [Fact]
    public void CommaDecimalDistanceDoesNotCrossTheTenKilometreThreshold()
    {
        BmScore score = BmScoringEngine.ComputeEconomic(
            new Dictionary<string, object?> { ["distance_km"] = "1,5" });

        // "1,5" used to parse as 15 km and add distance points.
        Assert.Equal(0, Assert.IsType<int>(score.SubScores["distance_km"]));
    }

    [Fact]
    public void GenuineFifteenKilometresStillScores()
    {
        BmScore score = BmScoringEngine.ComputeEconomic(
            new Dictionary<string, object?> { ["distance_km"] = "15" });

        Assert.True(Assert.IsType<int>(score.SubScores["distance_km"]) > 0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("12,3,4")]
    public void MalformedNumbersStayAbsent(string input)
    {
        BmScore score = BmScoringEngine.ComputeGuidance(
            new Dictionary<string, object?> { ["lit_avg"] = input, ["sci_avg"] = "10" });

        Assert.Null(score.Score);
    }
}
