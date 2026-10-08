using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

public sealed class StudentAveragesParityTests
{
    private const string FixturePath = "fixtures/golden/student-averages.json";
    private const int ExpectedCaseCount = 16;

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
            if (input.ValueKind == JsonValueKind.Array)
            {
                List<GradeRecord> grades = ToGradeRecords(input, index);
                string?[] branches = new string?[] { null, "sciences" };
                foreach (string? branch in branches)
                {
                    StudentAveragesResult actual = StudentAverages.ComputeStudentAverages(grades, branch, null);
                    AssertStudentAveragesEqual(expected, actual, index, branch);
                }
            }
            else if (input.ValueKind == JsonValueKind.Object)
            {
                AssertRound2Case(input, expected, index);
            }
            else
            {
                Assert.Fail(string.Format(
                    CultureInfo.InvariantCulture,
                    "Case {0}: student-averages input must be an array or fn object but was {1}.",
                    index,
                    input.ValueKind));
            }

            index++;
        }
    }

    private static void AssertRound2Case(JsonElement input, JsonElement expected, int index)
    {
        string fn = input.GetProperty("fn").GetString() ?? string.Empty;
        Assert.True(string.Equals(fn, "round2", StringComparison.Ordinal), string.Format(
            CultureInfo.InvariantCulture, "Case {0}: unknown student-averages fn '{1}'.", index, fn));
        double n = input.GetProperty("n").GetDouble();
        double actual = GradeValues.Round2(n);
        double expectedValue = expected.GetDouble();
        Assert.True(expectedValue == actual, string.Format(
            CultureInfo.InvariantCulture,
            "Case {0}: round2({1}) expected {2} but was {3}.",
            index,
            n,
            expectedValue,
            actual));
    }

    private static void AssertStudentAveragesEqual(
        JsonElement expected, StudentAveragesResult actual, int index, string? branch)
    {
        AssertNullableDouble(expected, "term1", actual.Term1, index, branch);
        AssertNullableDouble(expected, "term2", actual.Term2, index, branch);
        AssertNullableDouble(expected, "general", actual.General, index, branch);
        bool expectedIncomplete = expected.GetProperty("incomplete").GetBoolean();
        Assert.True(expectedIncomplete == actual.Incomplete, string.Format(
            CultureInfo.InvariantCulture,
            "Case {0} branch '{1}': incomplete expected {2} but was {3}.",
            index,
            branch ?? "<null>",
            expectedIncomplete,
            actual.Incomplete));
        JsonElement metadata = expected.GetProperty("metadata");
        string expectedStatus = metadata.GetProperty("status").GetString() ?? string.Empty;
        Assert.True(string.Equals(expectedStatus, actual.Metadata.Status, StringComparison.Ordinal), string.Format(
            CultureInfo.InvariantCulture,
            "Case {0} branch '{1}': status expected '{2}' but was '{3}'.",
            index,
            branch ?? "<null>",
            expectedStatus,
            actual.Metadata.Status));
        bool expectedBlocked = metadata.GetProperty("officialExportBlocked").GetBoolean();
        Assert.True(expectedBlocked == actual.Metadata.OfficialExportBlocked, string.Format(
            CultureInfo.InvariantCulture,
            "Case {0} branch '{1}': officialExportBlocked expected {2} but was {3}.",
            index,
            branch ?? "<null>",
            expectedBlocked,
            actual.Metadata.OfficialExportBlocked));
        int expectedMissing = metadata.GetProperty("missingCoefficients").GetArrayLength();
        int actualMissing = actual.Metadata.MissingCoefficients.Count;
        Assert.True(expectedMissing == actualMissing, string.Format(
            CultureInfo.InvariantCulture,
            "Case {0} branch '{1}': missingCoefficients length expected {2} but was {3}.",
            index,
            branch ?? "<null>",
            expectedMissing,
            actualMissing));
    }

    private static void AssertNullableDouble(
        JsonElement expected, string name, double? actual, int index, string? branch)
    {
        JsonElement element = expected.GetProperty(name);
        double? expectedValue = element.ValueKind == JsonValueKind.Null ? null : element.GetDouble();
        Assert.True(expectedValue == actual, string.Format(
            CultureInfo.InvariantCulture,
            "Case {0} branch '{1}': {2} expected {3} but was {4}.",
            index,
            branch ?? "<null>",
            name,
            expectedValue?.ToString(CultureInfo.InvariantCulture) ?? "<null>",
            actual?.ToString(CultureInfo.InvariantCulture) ?? "<null>"));
    }

    private static List<GradeRecord> ToGradeRecords(JsonElement input, int index)
    {
        List<GradeRecord> grades = new List<GradeRecord>();
        foreach (JsonElement item in input.EnumerateArray())
        {
            string subject = item.GetProperty("subject").GetString() ?? string.Empty;
            double grade = item.GetProperty("grade").GetDouble();
            string? semester = null;
            if (item.TryGetProperty("semester", out JsonElement semesterElement))
            {
                semester = ToSemesterText(semesterElement, index);
            }

            grades.Add(new GradeRecord { Subject = subject, Grade = grade, Semester = semester });
        }

        return grades;
    }

    private static string? ToSemesterText(JsonElement element, int index)
    {
        if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.GetDouble().ToString(CultureInfo.InvariantCulture);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return element.GetString();
        }

        Assert.Fail(string.Format(
            CultureInfo.InvariantCulture,
            "Case {0}: semester must be a number, string, or null but was {1}.",
            index,
            element.ValueKind));
        return null;
    }

    private static JsonDocument LoadFixture()
    {
        Assert.True(File.Exists(FixturePath), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        string json = File.ReadAllText(FixturePath);
        return JsonDocument.Parse(json);
    }
}
