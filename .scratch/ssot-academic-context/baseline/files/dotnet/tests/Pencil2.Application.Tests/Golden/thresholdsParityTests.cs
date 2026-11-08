using System.Globalization;
using System.IO;
using System.Text.Json;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

public sealed class ThresholdsParityTests
{
    private const string FixturePath = "fixtures/golden/thresholds.json";
    private const int ExpectedCaseCount = 144;

    [Fact]
    public void FixtureHasExpectedCaseCount()
    {
        using JsonDocument fixture = LoadFixture();
        int count = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            count++;
        }

        Assert.Equal(ExpectedCaseCount, count);
    }

    [Fact]
    public void GoldenCasesMatchElectronOutputs()
    {
        using JsonDocument fixture = LoadFixture();
        int index = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            JsonElement expected = kase.GetProperty("output");
            if (input.ValueKind == JsonValueKind.Object)
            {
                AssertFnCase(input, expected, index);
            }
            else
            {
                double mark = ToMark(input, index);
                ThresholdBandResult actual = StageThresholds.ResolveMentionBand(mark, null);
                AssertBandEqual(expected, actual, index);
            }

            index++;
        }
    }

    private static void AssertFnCase(JsonElement input, JsonElement expected, int index)
    {
        string fn = input.GetProperty("fn").GetString() ?? string.Empty;
        double mark = ToMark(input.GetProperty("mark"), index);
        if (string.Equals(fn, "resolveGradeComment", StringComparison.Ordinal))
        {
            ThresholdBandResult actual = StageThresholds.ResolveGradeComment(mark, null);
            AssertBandEqual(expected, actual, index);
        }
        else if (string.Equals(fn, "isPassingAverage", StringComparison.Ordinal))
        {
            bool actual = StageThresholds.IsPassingAverage(mark);
            bool expectedValue = expected.GetBoolean();
            Assert.True(expectedValue == actual, string.Format(
                CultureInfo.InvariantCulture,
                "Case {0}: isPassingAverage expected {1} but was {2}.",
                index,
                expectedValue,
                actual));
        }
        else
        {
            Assert.Fail(string.Format(
                CultureInfo.InvariantCulture, "Case {0}: unknown thresholds fn '{1}'.", index, fn));
        }
    }

    private static void AssertBandEqual(JsonElement expected, ThresholdBandResult actual, int index)
    {
        bool expectedOk = expected.GetProperty("ok").GetBoolean();
        Assert.True(expectedOk == actual.Ok, string.Format(
            CultureInfo.InvariantCulture,
            "Case {0}: ok expected {1} but was {2}.",
            index,
            expectedOk,
            actual.Ok));
        if (expected.TryGetProperty("code", out JsonElement codeElement))
        {
            string? expectedCode = codeElement.ValueKind == JsonValueKind.Null ? null : codeElement.GetString();
            Assert.True(string.Equals(expectedCode, actual.Code, StringComparison.Ordinal), string.Format(
                CultureInfo.InvariantCulture,
                "Case {0}: code expected '{1}' but was '{2}'.",
                index,
                expectedCode ?? "<null>",
                actual.Code ?? "<null>"));
        }
        else
        {
            Assert.True(actual.Code is null, string.Format(
                CultureInfo.InvariantCulture,
                "Case {0}: code expected absent but was '{1}'.",
                index,
                actual.Code ?? "<null>"));
        }

        if (expectedOk)
        {
            AssertBandField(expected, "stage", actual.Stage, index);
            AssertBandField(expected, "key", actual.Key, index);
            AssertBandField(expected, "label", actual.Label, index);
            AssertBandNumber(expected, "min", actual.Min, index);
            AssertBandNumber(expected, "max", actual.Max, index);
        }
    }

    private static void AssertBandField(JsonElement expected, string name, string? actual, int index)
    {
        if (expected.TryGetProperty(name, out JsonElement element))
        {
            string? expectedValue = element.ValueKind == JsonValueKind.Null ? null : element.GetString();
            Assert.True(string.Equals(expectedValue, actual, StringComparison.Ordinal), string.Format(
                CultureInfo.InvariantCulture,
                "Case {0}: {1} expected '{2}' but was '{3}'.",
                index,
                name,
                expectedValue ?? "<null>",
                actual ?? "<null>"));
        }
    }

    private static void AssertBandNumber(JsonElement expected, string name, double actual, int index)
    {
        if (expected.TryGetProperty(name, out JsonElement element))
        {
            double expectedValue = element.GetDouble();
            Assert.True(expectedValue == actual, string.Format(
                CultureInfo.InvariantCulture,
                "Case {0}: {1} expected {2} but was {3}.",
                index,
                name,
                expectedValue,
                actual));
        }
    }

    private static double ToMark(JsonElement element, int index)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.GetDouble();
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return double.NaN;
        }

        Assert.Fail(string.Format(
            CultureInfo.InvariantCulture,
            "Case {0}: threshold mark must be a number or null but was {1}.",
            index,
            element.ValueKind));
        return double.NaN;
    }

    private static JsonDocument LoadFixture()
    {
        Assert.True(File.Exists(FixturePath), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        string json = File.ReadAllText(FixturePath);
        return JsonDocument.Parse(json);
    }
}
