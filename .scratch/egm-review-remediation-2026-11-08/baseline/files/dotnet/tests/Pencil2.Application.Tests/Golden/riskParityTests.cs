using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>Exact parity of <see cref="StudentRiskEngine"/> against fixtures/golden/risk.json.</summary>
public sealed class RiskParityTests
{
    private const int ExpectedCaseCount = 72;

    [Fact]
    public void FixtureHasSeventyTwoRiskCases()
    {
        List<JsonElement> cases = LoadCases();
        Assert.Equal(ExpectedCaseCount, cases.Count);
    }

    public static IEnumerable<object[]> CaseIndices()
    {
        for (int index = 0; index < ExpectedCaseCount; index++)
        {
            yield return new object[] { index };
        }
    }

    [Theory]
    [MemberData(nameof(CaseIndices))]
    public void RiskCaseMatchesGoldenOutput(int caseIndex)
    {
        List<JsonElement> cases = LoadCases();
        Assert.True(caseIndex >= 0 && caseIndex < cases.Count, Describe(caseIndex, "case index out of range"));
        JsonElement input = cases[caseIndex].GetProperty("input");
        JsonElement expected = cases[caseIndex].GetProperty("output");
        RiskInputs riskInputs = ToRiskInputs(input);
        // Golden fixtures describe the legacy five-axis weights; D-SP7 changes the defaults.
        RiskConfig legacy = new() { WeightA = 0.30, WeightB = 0.30, WeightC = 0.15, WeightD = 0.15, WeightE = 0.10, WeightF = 0 };
        RiskAssessment actual = StudentRiskEngine.Compute(riskInputs, legacy);
        AssertAssessmentEqual(expected, actual, caseIndex);
    }

    private static List<JsonElement> LoadCases()
    {
        string path = Path.Combine("fixtures", "golden", "risk.json");
        Assert.True(File.Exists(path), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        using FileStream stream = File.OpenRead(path);
        using JsonDocument document = JsonDocument.Parse(stream);
        Assert.Equal("risk", document.RootElement.GetProperty("engine").GetString());
        List<JsonElement> cases = new();
        foreach (JsonElement element in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            cases.Add(element.Clone());
        }

        return cases;
    }

    private static RiskInputs ToRiskInputs(JsonElement input)
    {
        double? generalAverage = GetNullableDouble(input, "generalAverage");
        List<double> subjectAverages = new();
        if (input.TryGetProperty("subjectAverages", out JsonElement subjects)
            && subjects.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in subjects.EnumerateArray())
            {
                subjectAverages.Add(item.GetDouble());
            }
        }

        double justifiedHours = GetDoubleOrZero(input, "justifiedHours");
        double unjustifiedHours = GetDoubleOrZero(input, "unjustifiedHours");
        double? scheduledHours = GetNullableDouble(input, "scheduledHours");
        double disciplinePenalties = GetDoubleOrZero(input, "disciplinePenalties");
        return new RiskInputs
        {
            GeneralAverage = generalAverage,
            SubjectAverages = subjectAverages,
            JustifiedHours = justifiedHours,
            UnjustifiedHours = unjustifiedHours,
            ScheduledHours = scheduledHours,
            DisciplinePenalties = disciplinePenalties,
        };
    }

    private static double GetDoubleOrZero(JsonElement input, string name)
    {
        if (input.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.Number)
        {
            return element.GetDouble();
        }

        return 0;
    }

    private static double? GetNullableDouble(JsonElement input, string name)
    {
        if (input.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.Number)
        {
            return element.GetDouble();
        }

        return null;
    }

    private static void AssertAssessmentEqual(JsonElement expected, RiskAssessment actual, int caseIndex)
    {
        JsonElement layer1 = expected.GetProperty("layer1");
        Assert.Equal(layer1.GetProperty("level").GetInt32(), (int)actual.Layer1.Level);
        Assert.Equal(layer1.GetProperty("label").GetString(), actual.Layer1.Label);
        List<JsonElement> criteria = new();
        foreach (JsonElement element in layer1.GetProperty("criteria").EnumerateArray())
        {
            criteria.Add(element);
        }

        Assert.Equal(criteria.Count, actual.Layer1.Criteria.Count);
        for (int i = 0; i < criteria.Count; i++)
        {
            Assert.Equal(criteria[i].GetProperty("key").GetString(), actual.Layer1.Criteria[i].Key);
            Assert.Equal(criteria[i].GetProperty("label").GetString(), actual.Layer1.Criteria[i].Label);
            AssertLevelEqual(criteria[i].GetProperty("level"), actual.Layer1.Criteria[i].Level, Describe(caseIndex, "layer1.criteria"));
            Assert.Equal(criteria[i].GetProperty("detail").GetString(), actual.Layer1.Criteria[i].Detail);
        }

        JsonElement layer2 = expected.GetProperty("layer2");
        Assert.Equal(layer2.GetProperty("composite").GetDouble(), actual.Layer2.Composite);
        Assert.Equal(layer2.GetProperty("level").GetInt32(), (int)actual.Layer2.Level);
        Assert.Equal(layer2.GetProperty("label").GetString(), actual.Layer2.Label);
        JsonElement axes = layer2.GetProperty("axes");
        string[] keys = new string[] { "A", "B", "C", "D", "E" };
        RiskAxisScore[] actualAxes = new RiskAxisScore[] { actual.Layer2.A, actual.Layer2.B, actual.Layer2.C, actual.Layer2.D, actual.Layer2.E };
        for (int i = 0; i < keys.Length; i++)
        {
            JsonElement axis = axes.GetProperty(keys[i]);
            Assert.Equal(axis.GetProperty("score").GetDouble(), actualAxes[i].Score);
            Assert.Equal(axis.GetProperty("weight").GetDouble(), actualAxes[i].Weight);
            AssertLevelEqual(axis.GetProperty("level"), actualAxes[i].Level, Describe(caseIndex, "layer2.axes"));
            Assert.Equal(axis.GetProperty("detail").GetString(), actualAxes[i].Detail);
        }

        JsonElement final = expected.GetProperty("final");
        Assert.Equal(final.GetProperty("level").GetInt32(), (int)actual.Final.Level);
        Assert.Equal(final.GetProperty("label").GetString(), actual.Final.Label);
        Assert.Equal(final.GetProperty("score").GetDouble(), actual.Final.Score);
        Assert.Equal(expected.GetProperty("recommendation").GetString(), actual.Recommendation);
    }

    private static void AssertLevelEqual(JsonElement element, RiskLevel? actual, string message)
    {
        Assert.True(element.ValueKind == JsonValueKind.Number || element.ValueKind == JsonValueKind.Null, message);
        if (element.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(actual);
        }
        else
        {
            Assert.NotNull(actual);
            Assert.Equal(element.GetInt32(), (int)actual.Value);
        }
    }

    private static string Describe(int caseIndex, string field)
    {
        return string.Format(CultureInfo.InvariantCulture, "risk case {0}: {1}", caseIndex, field);
    }
}
