using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>Exact parity of <see cref="BmScoringEngine"/> against fixtures/golden/bm.json.</summary>
public sealed class BmParityTests
{
    private const int ExpectedCaseCount = 44;
    private const int ComparableCaseCount = 43;
    private const int UnknownAxisIndex = 43;

    [Fact]
    public void FixtureHasFortyFourBmCases()
    {
        List<JsonElement> cases = LoadCases();
        Assert.Equal(ExpectedCaseCount, cases.Count);
    }

    public static IEnumerable<object[]> CaseIndices()
    {
        for (int index = 0; index < ComparableCaseCount; index++)
        {
            yield return new object[] { index };
        }
    }

    [Theory]
    [MemberData(nameof(CaseIndices))]
    public void BmCaseMatchesGoldenOutput(int caseIndex)
    {
        List<JsonElement> cases = LoadCases();
        Assert.True(caseIndex >= 0 && caseIndex < cases.Count, Describe(caseIndex, "case index out of range"));
        JsonElement input = cases[caseIndex].GetProperty("input");
        JsonElement expected = cases[caseIndex].GetProperty("output");
        BmAxis axis = AxisForCase(caseIndex, input);
        Dictionary<string, object?> data = ToData(input);
        BmScore actual = BmScoringEngine.Compute(axis, data);
        AssertScoreEqual(expected, actual, caseIndex);
    }

    [Fact]
    public void UnknownAxisThrowsInsteadOfGoldenNull()
    {
        List<JsonElement> cases = LoadCases();
        Assert.Equal(ExpectedCaseCount, cases.Count);
        JsonElement input = cases[UnknownAxisIndex].GetProperty("input");
        Assert.True(input.TryGetProperty("a", out JsonElement marker) && marker.GetInt32() == 1, "bm golden case 43 must stay the 'nope' probe");
        Dictionary<string, object?> data = ToData(input);
        Assert.Throws<ArgumentOutOfRangeException>(() => BmScoringEngine.Compute((BmAxis)999, data));
    }

    private static List<JsonElement> LoadCases()
    {
        string path = Path.Combine("fixtures", "golden", "bm.json");
        Assert.True(File.Exists(path), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        using FileStream stream = File.OpenRead(path);
        using JsonDocument document = JsonDocument.Parse(stream);
        Assert.Equal("bm", document.RootElement.GetProperty("engine").GetString());
        List<JsonElement> cases = new();
        foreach (JsonElement element in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            cases.Add(element.Clone());
        }

        return cases;
    }

    // bm.json carries no axis field; dispatch follows the GoldenGen emission order
    // (economic 0-27, followup 28-34, guidance 35-40, social 41, health 42, unknown 43).
    private static BmAxis AxisForCase(int caseIndex, JsonElement input)
    {
        if (caseIndex <= 27)
        {
            Assert.True(input.TryGetProperty("eco_status", out JsonElement _) || !input.EnumerateObject().Any(), Describe(caseIndex, "expected economic shape"));
            return BmAxis.Economic;
        }

        if (caseIndex <= 34)
        {
            Assert.True(input.TryGetProperty("calls_count", out JsonElement _) || !input.EnumerateObject().Any(), Describe(caseIndex, "expected followup shape"));
            return BmAxis.Followup;
        }

        if (caseIndex <= 40)
        {
            Assert.True(input.TryGetProperty("alignment_score", out JsonElement _) || !input.EnumerateObject().Any(), Describe(caseIndex, "expected guidance shape"));
            return BmAxis.Guidance;
        }

        if (caseIndex == 41)
        {
            Assert.True(!input.EnumerateObject().Any(), Describe(caseIndex, "expected empty social probe"));
            return BmAxis.Social;
        }

        Assert.True(caseIndex == 42, Describe(caseIndex, "unexpected bm case index"));
        Assert.True(!input.EnumerateObject().Any(), Describe(caseIndex, "expected empty health probe"));
        return BmAxis.Health;
    }

    private static Dictionary<string, object?> ToData(JsonElement input)
    {
        Dictionary<string, object?> data = new(StringComparer.Ordinal);
        foreach (JsonProperty property in input.EnumerateObject())
        {
            data[property.Name] = ToValue(property.Value);
        }

        return data;
    }

    private static object? ToValue(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return element.GetDouble();
            case JsonValueKind.String:
                return element.GetString();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Array:
                List<object?> items = new();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    items.Add(ToValue(item));
                }

                return items;
            case JsonValueKind.Object:
                Dictionary<string, object?> nested = new(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    nested[property.Name] = ToValue(property.Value);
                }

                return nested;
            default:
                return null;
        }
    }

    private static void AssertScoreEqual(JsonElement expected, BmScore actual, int caseIndex)
    {
        JsonElement score = expected.GetProperty("score");
        if (score.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(actual.Score);
        }
        else
        {
            Assert.NotNull(actual.Score);
            Assert.Equal(score.GetDouble(), actual.Score.Value);
        }

        JsonElement level = expected.GetProperty("level");
        if (level.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(actual.Level);
        }
        else
        {
            Assert.Equal(level.GetString(), actual.Level);
        }

        JsonElement subScores = expected.GetProperty("subScores");
        List<JsonProperty> expectedSubs = new();
        foreach (JsonProperty property in subScores.EnumerateObject())
        {
            expectedSubs.Add(property);
        }

        Assert.Equal(expectedSubs.Count, actual.SubScores.Count);
        foreach (JsonProperty property in expectedSubs)
        {
            Assert.True(actual.SubScores.ContainsKey(property.Name), Describe(caseIndex, "missing subScore " + property.Name));
            AssertSubValueEqual(property.Value, actual.SubScores[property.Name], Describe(caseIndex, property.Name));
        }
    }

    private static void AssertSubValueEqual(JsonElement expected, object? actual, string message)
    {
        Assert.True(expected.ValueKind != JsonValueKind.Undefined, message);
        if (expected.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(actual);
            return;
        }

        Assert.NotNull(actual);
        if (expected.ValueKind == JsonValueKind.Number)
        {
            Assert.Equal(expected.GetDouble(), Convert.ToDouble(actual, CultureInfo.InvariantCulture));
            return;
        }

        if (expected.ValueKind == JsonValueKind.String)
        {
            Assert.Equal(expected.GetString(), actual.ToString());
            return;
        }

        if (expected.ValueKind == JsonValueKind.Object)
        {
            Assert.True(actual is IReadOnlyDictionary<string, object?>, message);
            IReadOnlyDictionary<string, object?> actualDict = (IReadOnlyDictionary<string, object?>)actual;
            List<JsonProperty> expectedProps = new();
            foreach (JsonProperty property in expected.EnumerateObject())
            {
                expectedProps.Add(property);
            }

            Assert.Equal(expectedProps.Count, actualDict.Count);
            foreach (JsonProperty property in expectedProps)
            {
                Assert.True(actualDict.ContainsKey(property.Name), message);
                AssertSubValueEqual(property.Value, actualDict[property.Name], message);
            }

            return;
        }

        if (expected.ValueKind == JsonValueKind.Array)
        {
            Assert.True(actual is List<object?>, message);
            List<object?> actualItems = (List<object?>)actual;
            List<JsonElement> expectedItems = new();
            foreach (JsonElement item in expected.EnumerateArray())
            {
                expectedItems.Add(item);
            }

            Assert.Equal(expectedItems.Count, actualItems.Count);
            for (int i = 0; i < expectedItems.Count; i++)
            {
                AssertSubValueEqual(expectedItems[i], actualItems[i], message);
            }
        }
    }

    private static string Describe(int caseIndex, string field)
    {
        return string.Format(CultureInfo.InvariantCulture, "bm case {0}: {1}", caseIndex, field);
    }
}
