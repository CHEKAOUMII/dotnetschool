using System.Reflection;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Profile;

public sealed class ProfileCatalogParityTests
{
    [Theory]
    [InlineData("EcoTable")]
    [InlineData("SocTable")]
    [InlineData("HealthTable")]
    public void ScoredRadioValuesMatchTheCatalog(string fieldName)
    {
        var field = typeof(BmScoringEngine).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static)!;
        var tables = (Dictionary<string, Dictionary<string, int>>)field.GetValue(null)!;
        foreach ((string key, Dictionary<string, int> scores) in tables)
        {
            Assert.Equal(scores.Keys.Order(StringComparer.Ordinal),
                ProfileFieldOptions.Groups[key].Select(x => x.Value).Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("RiskFamilyStatuses", "family_status")]
    [InlineData("FragileStatuses", "eco_status")]
    [InlineData("SupportPrograms", "support_programs")]
    public void RiskEngineOptionsExistInCatalog(string fieldName, string group)
    {
        var field = typeof(StudentRiskEngine).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static)!;
        string[] scored = (string[])field.GetValue(null)!;
        var options = ProfileFieldOptions.Groups[group].Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        Assert.All(scored, value => Assert.Contains(value, options));
    }

    [Fact]
    public void AllEngineRedFlagsCanBeSelected()
    {
        var field = typeof(BmScoringEngine).GetField("HealthRedflagSymptoms", BindingFlags.NonPublic | BindingFlags.Static)!;
        var flags = (HashSet<string>)field.GetValue(null)!;
        var options = ProfileFieldOptions.Groups["psych_symptoms"].Select(x => x.Value).ToHashSet(StringComparer.Ordinal);
        Assert.Subset(options, flags);
    }
}
