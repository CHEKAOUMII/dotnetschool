using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

// Parity with js/cc-rules.js via fixtures/golden/cc-rules.json (F13 GoldenGen).
// Case shapes: {probe} presence markers, bare detectBranch inputs, {subject,
// grades} averages, and {subject, branch, context} exam-count resolutions.
public sealed class CcRulesParityTests
{
    // getExamCount has no C# counterpart: in js/cc-rules.js it is a thin
    // throwing wrapper over resolveExamCount, while C# exposes only the
    // non-throwing StageRuleResolver.ResolveExamCount form.
    private static readonly Dictionary<string, (Type Type, string Method)> ProbeApis =
        new Dictionary<string, (Type Type, string Method)>(StringComparer.Ordinal)
        {
            ["detectBranch"] = (typeof(BranchDetection), nameof(BranchDetection.DetectBranch)),
            ["resolveExamCount"] = (typeof(StageRuleResolver), nameof(StageRuleResolver.ResolveExamCount)),
            ["getExamCount"] = (typeof(StageRuleResolver), nameof(StageRuleResolver.ResolveExamCount)),
            ["computeSubjectAverage"] = (typeof(SubjectAveraging), nameof(SubjectAveraging.ComputeSubjectAverage)),
        };

    [Fact]
    public void ProbeApisExist()
    {
        using JsonDocument fixture = LoadFixture("cc-rules.json");
        Assert.Equal("cc-rules", fixture.RootElement.GetProperty("engine").GetString());
        int index = 0;
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            if (!IsObjectWith(input, "probe"))
            {
                index++;
                continue;
            }

            string? probe = GetOptionalString(input, "probe");
            string? output = kase.GetProperty("output").GetString();
            Assert.True(string.Equals(output, "present", StringComparison.Ordinal), ProbeOutputMessage(index, probe, output));
            Assert.True(probe is not null && ProbeApis.ContainsKey(probe), UnknownProbeMessage(index, probe));
            (Type type, string method) = ProbeApis[probe!];
            MethodInfo? target = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static);
            Assert.True(target is not null, MissingApiMessage(index, probe, type, method));
            checkedCases++;
            index++;
        }

        Assert.Equal(4, checkedCases);
    }

    [Fact]
    public void DetectBranchMatchesGoldenFixture()
    {
        using JsonDocument fixture = LoadFixture("cc-rules.json");
        int index = 0;
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            if (input.ValueKind == JsonValueKind.Object)
            {
                index++;
                continue;
            }

            string? className = input.ValueKind == JsonValueKind.String ? input.GetString() : null;
            string? actual = BranchDetection.DetectBranch(className);
            JsonElement output = kase.GetProperty("output");
            if (output.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                Assert.True(actual is null, DetectBranchMessage(index, className, "<null>", actual));
            }
            else
            {
                string? expected = output.GetString();
                Assert.True(string.Equals(expected, actual, StringComparison.Ordinal), DetectBranchMessage(index, className, expected, actual));
            }

            checkedCases++;
            index++;
        }

        Assert.Equal(6, checkedCases);
    }

    [Fact]
    public void ComputeSubjectAverageMatchesGoldenFixture()
    {
        using JsonDocument fixture = LoadFixture("cc-rules.json");
        int index = 0;
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            if (!IsObjectWith(input, "grades"))
            {
                index++;
                continue;
            }

            string? subject = GetOptionalString(input, "subject");
            List<(string? Subject, object? Grade)> grades = ProjectGrades(input.GetProperty("grades"));
            double actual = SubjectAveraging.ComputeSubjectAverage(subject, grades, context: null);
            double expected = kase.GetProperty("output").GetDouble();
            Assert.True(expected == actual, AverageMessage(index, subject, expected, actual));
            checkedCases++;
            index++;
        }

        Assert.Equal(15, checkedCases);
    }

    [Fact]
    public void ResolveExamCountMatchesGoldenFixture()
    {
        using JsonDocument fixture = LoadFixture("cc-rules.json");
        int index = 0;
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            if (!IsObjectWith(input, "branch") && !IsObjectWith(input, "context"))
            {
                index++;
                continue;
            }

            string? subject = GetOptionalString(input, "subject");
            string? branch = GetOptionalString(input, "branch");
            GradingContextInput? context = ToContextInput(input.GetProperty("context"));
            ExamCountResolution actual = StageRuleResolver.ResolveExamCount(subject, branch, context);
            AssertExamCountResolution(index, kase.GetProperty("output"), actual);
            checkedCases++;
            index++;
        }

        Assert.Equal(2, checkedCases);
    }

    private static void AssertExamCountResolution(int index, JsonElement expected, ExamCountResolution actual)
    {
        Assert.True(expected.GetProperty("ok").GetBoolean() == actual.Ok, ResolutionMessage(index, "ok", expected.GetRawText(), actual.Ok.ToString(CultureInfo.InvariantCulture)));
        if (expected.TryGetProperty("success", out JsonElement success))
        {
            Assert.True(success.GetBoolean() == actual.Ok, ResolutionMessage(index, "success", success.GetRawText(), actual.Ok.ToString(CultureInfo.InvariantCulture)));
        }

        if (expected.TryGetProperty("code", out JsonElement code))
        {
            string? expectedCode = code.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : code.GetString();
            Assert.True(string.Equals(expectedCode, actual.Code, StringComparison.Ordinal), ResolutionMessage(index, "code", expectedCode, actual.Code));
        }

        if (expected.TryGetProperty("examCount", out JsonElement examCount))
        {
            Assert.True(examCount.GetInt32() == actual.ExamCount, ResolutionMessage(index, "examCount", examCount.GetRawText(), actual.ExamCount.ToString(CultureInfo.InvariantCulture)));
        }

        if (expected.TryGetProperty("source", out JsonElement source))
        {
            string? expectedSource = source.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : source.GetString();
            Assert.True(string.Equals(expectedSource, actual.Source, StringComparison.Ordinal), ResolutionMessage(index, "source", expectedSource, actual.Source));
        }

        if (expected.TryGetProperty("incomplete", out JsonElement incomplete))
        {
            Assert.True(incomplete.GetBoolean() == !actual.Ok, ResolutionMessage(index, "incomplete", incomplete.GetRawText(), (!actual.Ok).ToString(CultureInfo.InvariantCulture)));
        }

        if (expected.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
        {
            // C# StageRuleError models code/message/details only; the JS envelope
            // extras (name, retryable, severity, classification) have no C# shape.
            if (error.TryGetProperty("code", out JsonElement errorCode))
            {
                Assert.True(string.Equals(errorCode.GetString(), actual.Error?.Code, StringComparison.Ordinal), ResolutionMessage(index, "error.code", errorCode.GetString(), actual.Error?.Code));
            }

            if (error.TryGetProperty("userMessage", out JsonElement userMessage))
            {
                Assert.True(string.Equals(userMessage.GetString(), actual.Error?.Message, StringComparison.Ordinal), ResolutionMessage(index, "error.userMessage", userMessage.GetString(), actual.Error?.Message));
            }
        }

        if (expected.TryGetProperty("details", out JsonElement details) && details.ValueKind == JsonValueKind.Object)
        {
            AssertDetail(index, details, "cycleCode", actual.Details.CycleCode);
            AssertDetail(index, details, "cycleLabel", actual.Details.CycleLabel);
            AssertDetail(index, details, "levelCode", actual.Details.LevelCode);
            AssertDetail(index, details, "levelLabel", actual.Details.LevelLabel);
            AssertDetail(index, details, "streamCode", actual.Details.StreamCode);
            AssertDetail(index, details, "streamLabel", actual.Details.StreamLabel);
            AssertDetail(index, details, "subject", actual.Details.Subject);
            AssertDetail(index, details, "normalizedSubject", actual.Details.NormalizedSubject);
            AssertDetail(index, details, "schoolYear", actual.Details.SchoolYear);
            if (details.TryGetProperty("subjectCode", out JsonElement _))
            {
                AssertDetail(index, details, "subjectCode", actual.Details.SubjectCode);
            }
        }
    }

    private static void AssertDetail(int index, JsonElement details, string name, string? actual)
    {
        if (!details.TryGetProperty(name, out JsonElement value))
        {
            return;
        }

        string? expected = value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : value.GetString();
        Assert.True(string.Equals(expected, actual, StringComparison.Ordinal), ResolutionMessage(index, "details." + name, expected, actual));
    }

    private static List<(string? Subject, object? Grade)> ProjectGrades(JsonElement grades)
    {
        List<(string? Subject, object? Grade)> projected = new();
        foreach (JsonElement element in grades.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                // js/cc-rules.js reads .subject/.grade off each element; bare
                // numbers expose neither property (both undefined), so every
                // fixture grade maps to a record with missing fields.
                projected.Add((null, null));
                continue;
            }

            string? subject = GetOptionalString(element, "subject");
            object? grade = null;
            if (element.TryGetProperty("grade", out JsonElement raw))
            {
                grade = ToGradeValue(raw);
            }

            projected.Add((subject, grade));
        }

        return projected;
    }

    private static object? ToGradeValue(JsonElement raw)
    {
        if (raw.ValueKind == JsonValueKind.Number)
        {
            return raw.GetDouble();
        }

        if (raw.ValueKind == JsonValueKind.String)
        {
            return raw.GetString();
        }

        if (raw.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return raw.GetBoolean();
        }

        return null;
    }

    private static GradingContextInput? ToContextInput(JsonElement context)
    {
        if (context.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (context.TryGetProperty("ruleSet", out JsonElement ruleSet) && ruleSet.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            throw new InvalidOperationException("cc-rules fixture context carries a ruleSet payload; no C# JSON mapping exists for it.");
        }

        GradingContextInput input = new()
        {
            CycleCode = GetFirstString(context, "cycleCode", "cycle_code"),
            CycleLabel = GetFirstString(context, "cycleLabel", "cycle_label"),
            LevelCode = GetFirstString(context, "levelCode", "level_code"),
            LevelLabel = GetFirstString(context, "levelLabel", "level_label"),
            StreamCode = GetFirstString(context, "streamCode", "stream_code"),
            StreamLabel = GetFirstString(context, "streamLabel", "stream_label"),
            Stream = GetFirstString(context, "stream", "stream_name"),
            Section = GetOptionalString(context, "section"),
            ClassName = GetOptionalString(context, "className"),
            SubjectCode = GetFirstString(context, "subjectCode", "subject_code"),
            Subject = GetFirstString(context, "subject", "subjectName"),
            SchoolYear = GetFirstString(context, "schoolYear", "school_year") ?? GetOptionalString(context, "year"),
        };
        return input;
    }

    private static JsonDocument LoadFixture(string fileName)
    {
        string path = Path.Combine("fixtures", "golden", fileName);
        Assert.True(File.Exists(path), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static bool IsObjectWith(JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement _);
    }

    private static string? GetOptionalString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return value.GetRawText();
    }

    private static string? GetFirstString(JsonElement element, string first, string second)
    {
        return GetOptionalString(element, first) ?? GetOptionalString(element, second);
    }

    private static string ProbeOutputMessage(int index, string? probe, string? output)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "cc-rules case {0}: probe '{1}' expected output 'present' but was '{2}'.",
            index,
            probe ?? "<null>",
            output ?? "<null>");
    }

    private static string UnknownProbeMessage(int index, string? probe)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "cc-rules case {0}: probe '{1}' has no mapped C# API.",
            index,
            probe ?? "<null>");
    }

    private static string MissingApiMessage(int index, string? probe, Type type, string method)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "cc-rules case {0}: probe '{1}' expected static API {2}.{3}.",
            index,
            probe ?? "<null>",
            type.FullName ?? type.Name,
            method);
    }

    private static string DetectBranchMessage(int index, string? className, string? expected, string? actual)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "cc-rules case {0}: DetectBranch(className={1}) expected {2} but was {3}.",
            index,
            className ?? "<null>",
            expected ?? "<null>",
            actual ?? "<null>");
    }

    private static string AverageMessage(int index, string? subject, double expected, double actual)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "cc-rules case {0}: ComputeSubjectAverage(subject={1}) expected {2} but was {3}.",
            index,
            subject ?? "<null>",
            expected.ToString(CultureInfo.InvariantCulture),
            actual.ToString(CultureInfo.InvariantCulture));
    }

    private static string ResolutionMessage(int index, string field, string? expected, string? actual)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "cc-rules case {0}: ResolveExamCount field '{1}' expected '{2}' but was '{3}'.",
            index,
            field,
            expected ?? "<null>",
            actual ?? "<null>");
    }
}
