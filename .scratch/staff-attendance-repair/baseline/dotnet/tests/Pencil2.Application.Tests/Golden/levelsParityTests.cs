using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Levels;
using Pencil2.Application.StageRules;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>
/// Golden parity for <c>fixtures/golden/levels.json</c> (120 cases).
/// Cases 0-71 are GoldenGen output: indices 0-11 carry bare inputs for
/// <c>inferCycleFromSection</c>, 12-23 for <c>inferCycleFromLevel</c>, 24-35 for
/// <c>inferEducationPlacement</c> called with a scalar (destructured to
/// undefined/undefined, hence null; the null input throws, preserved quirk),
/// then 24 collegial and 12 qualifiant <c>fn</c> cases. Cases 72-119 are
/// hand-authored <c>fn</c> cases (12 section + 12 level + 11 placement +
/// 13 qualifiant) mined from the Electron spec tests.
/// <c>resolveLevel</c> and <c>matchLevelFromSection</c> are behaviorally identical
/// in the Electron source (match delegates to resolve), so both collegial fns run
/// <c>CollegialLevels.MatchFromSection</c>; order comes from the engine catalog.
/// </summary>
public sealed class LevelsParityTests
{
    private const int GoldenSectionCaseCount = 12;
    private const int GoldenLevelCaseCount = 12;
    private const int GoldenPlacementCaseCount = 12;
    private const int ExpectedTotalCases = 120;

    private static readonly string FixturePath = Path.Combine("fixtures", "golden", "levels.json");
    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

    private static readonly string[] ExpectedQualifiantCodes = new string[]
    {
        "TCSF", "TCSA", "TCS", "TCLSH", "TCL", "TCTF",
        "1BACSMF", "1BACSMA", "1BACSM", "1BACSEF", "1BACSEA", "1BACSE",
        "1BACSH", "1BACL", "1BACSEG", "1BACECO", "1BACGE",
        "2BACSMA", "2BACSMB", "2BACSM", "2BACSVTF", "2BACSVT",
        "2BACPCF", "2BACPC", "2BACSPF", "2BACSP",
        "2BACSHF", "2BACSH", "2BACL", "2BACLETF", "2BACLET",
        "2BACSECF", "2BACSEC", "2BACSE", "2BACECO",
        "2BACSGCF", "2BACSGC", "2BACGC", "2BACSA", "2BACOAF", "2BACAO",
    };

    public static IEnumerable<object[]> CaseIndexes()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        int count = fixture.RootElement.GetProperty("cases").GetArrayLength();
        for (int index = 0; index < count; index++)
        {
            yield return new object[] { index };
        }
    }

    [Theory]
    [MemberData(nameof(CaseIndexes))]
    public void CaseMatchesGoldenFixture(int index)
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        JsonElement testCase = fixture.RootElement.GetProperty("cases")[index];
        JsonElement input = testCase.GetProperty("input");
        if (input.ValueKind != JsonValueKind.Object)
        {
            AssertGoldenPrefixCase(testCase, input, index);
            return;
        }

        string fn = input.TryGetProperty("fn", out JsonElement fnElement)
            && fnElement.ValueKind == JsonValueKind.String
            ? fnElement.GetString() ?? string.Empty
            : string.Empty;
        switch (fn)
        {
            case "collegial.matchLevelFromSection":
            case "collegial.resolveLevel":
                AssertCollegialCase(testCase, input);
                break;
            case "qualifiant.matchLevelFromSection":
                AssertQualifiantCase(testCase, input);
                break;
            case "cycles.inferCycleFromSection":
                AssertCycleCase(testCase, EducationCycles.InferCycleFromSection(ReadOptionalString(input, "section")));
                break;
            case "cycles.inferCycleFromLevel":
                AssertCycleCase(testCase, EducationCycles.InferCycleFromLevel(ReadOptionalString(input, "level")));
                break;
            case "cycles.inferEducationPlacement":
                AssertCycleCase(testCase, EducationCycles.InferEducationPlacement(
                    ReadOptionalString(input, "section"),
                    ReadOptionalString(input, "level")));
                break;
            default:
                Assert.Fail(string.Format(
                    CultureInfo.InvariantCulture,
                    "Case {0}: unknown levels fn '{1}'.",
                    index,
                    fn));
                break;
        }
    }

    [Fact]
    public void LevelsFixtureDeclaresExpectedCoverage()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        int total = 0;
        int supported = 0;
        foreach (JsonElement testCase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (IsSupportedCase(total, testCase))
            {
                supported++;
            }

            total++;
        }

        Assert.Equal(ExpectedTotalCases, total);
        Assert.Equal(ExpectedTotalCases, supported);
    }

    [Fact]
    public void CollegialCatalogMatchesGoldenFixture()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        HashSet<string> expectedRows = new(StringComparer.Ordinal);
        foreach (JsonElement testCase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            if (!IsCollegialCase(testCase))
            {
                continue;
            }

            JsonElement output = testCase.GetProperty("output");
            if (output.ValueKind == JsonValueKind.Object)
            {
                expectedRows.Add(ToCompactJson(output));
            }
        }

        HashSet<string> actualRows = new(StringComparer.Ordinal);
        foreach ((string code, string name, int order) in CollegialLevels.Levels)
        {
            JsonObject row = new()
            {
                ["code"] = code,
                ["name"] = name,
                ["order"] = order,
            };
            actualRows.Add(ToCompactJson(row));
        }

        List<string> expected = new(expectedRows);
        expected.Sort(StringComparer.Ordinal);
        List<string> actual = new(actualRows);
        actual.Sort(StringComparer.Ordinal);
        Assert.Equal(string.Join("\n", expected), string.Join("\n", actual));
    }

    [Fact]
    public void QualifiantCatalogMatchesElectronSpec()
    {
        // Shape asserted by tests/qualifiant-level-catalog.test.js (S2-2):
        // 41 codes, js/utils.js insertion order, no '*' adapter row.
        Assert.Equal(ExpectedQualifiantCodes.Length, QualifiantLevels.Levels.Count);
        for (int i = 0; i < ExpectedQualifiantCodes.Length; i++)
        {
            Assert.Equal(ExpectedQualifiantCodes[i], QualifiantLevels.Levels[i].Code);
        }

        foreach ((string Code, string Name, int Order) level in QualifiantLevels.Levels)
        {
            Assert.False(string.IsNullOrWhiteSpace(level.Name));
            Assert.InRange(level.Order, 1, 20);
        }

        Assert.DoesNotContain(QualifiantLevels.Levels, level => level.Code == "*");
        Assert.Contains(QualifiantLevels.Levels, level => level.Code == "TCSF" && level.Order == 1);
        Assert.Contains(QualifiantLevels.Levels, level => level.Code == "2BACPC" && level.Order == 14);
        Assert.Contains(QualifiantLevels.Levels, level => level.Code == "2BACAO" && level.Order == 20);
    }

    private static void AssertGoldenPrefixCase(JsonElement testCase, JsonElement input, int index)
    {
        string? scalar = input.ValueKind == JsonValueKind.String ? input.GetString() : null;
        if (index < GoldenSectionCaseCount)
        {
            AssertCycleCase(testCase, EducationCycles.InferCycleFromSection(scalar));
            return;
        }

        if (index < GoldenSectionCaseCount + GoldenLevelCaseCount)
        {
            AssertCycleCase(testCase, EducationCycles.InferCycleFromLevel(scalar));
            return;
        }

        if (index < GoldenSectionCaseCount + GoldenLevelCaseCount + GoldenPlacementCaseCount)
        {
            AssertGoldenPlacementCase(testCase);
            return;
        }

        Assert.Fail(string.Format(
            CultureInfo.InvariantCulture,
            "Case {0}: bare (fn-less) input is only valid in the 36-case GoldenGen prefix.",
            index));
    }

    private static void AssertGoldenPlacementCase(JsonElement testCase)
    {
        // GoldenGen calls inferEducationPlacement with the scalar itself: a string
        // destructures to { section: undefined, level: undefined } (hence null),
        // while a null input throws a TypeError (hence the error case).
        if (testCase.TryGetProperty("error", out _))
        {
            Assert.Throws<ArgumentNullException>(() =>
            {
                EducationCycles.InferEducationPlacement((EducationPlacement?)null);
            });
            return;
        }

        AssertCycleCase(testCase, EducationCycles.InferEducationPlacement(null, null));
    }

    private static void AssertCollegialCase(JsonElement testCase, JsonElement input)
    {
        (string? code, string? name) = CollegialLevels.MatchFromSection(ReadOptionalString(input, "section"));
        JsonNode? actual = null;
        if (code is not null)
        {
            actual = new JsonObject
            {
                ["code"] = code,
                ["name"] = name,
                ["order"] = CollegialOrder(code),
            };
        }

        Assert.Equal(ToCompactJson(testCase.GetProperty("output")), ToCompactJson(actual));
    }

    private static void AssertQualifiantCase(JsonElement testCase, JsonElement input)
    {
        (string Code, string Name, int Order) hit =
            QualifiantLevels.MatchLevelFromSection(ReadOptionalString(input, "section"));
        JsonObject actual = new()
        {
            ["code"] = hit.Code,
            ["name"] = hit.Name,
            ["order"] = hit.Order,
        };

        Assert.Equal(ToCompactJson(testCase.GetProperty("output")), ToCompactJson(actual));
    }

    private static void AssertCycleCase(JsonElement testCase, string? actualCycle)
    {
        JsonNode? actual = actualCycle is null ? null : JsonValue.Create(actualCycle);
        Assert.Equal(ToCompactJson(testCase.GetProperty("output")), ToCompactJson(actual));
    }

    private static bool IsSupportedCase(int index, JsonElement testCase)
    {
        JsonElement input = testCase.GetProperty("input");
        if (input.ValueKind != JsonValueKind.Object)
        {
            return index < GoldenSectionCaseCount + GoldenLevelCaseCount + GoldenPlacementCaseCount;
        }

        if (!input.TryGetProperty("fn", out JsonElement fn) || fn.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? name = fn.GetString();
        return string.Equals(name, "collegial.matchLevelFromSection", StringComparison.Ordinal)
            || string.Equals(name, "collegial.resolveLevel", StringComparison.Ordinal)
            || string.Equals(name, "qualifiant.matchLevelFromSection", StringComparison.Ordinal)
            || string.Equals(name, "cycles.inferCycleFromSection", StringComparison.Ordinal)
            || string.Equals(name, "cycles.inferCycleFromLevel", StringComparison.Ordinal)
            || string.Equals(name, "cycles.inferEducationPlacement", StringComparison.Ordinal);
    }

    private static bool IsCollegialCase(JsonElement testCase)
    {
        JsonElement input = testCase.GetProperty("input");
        if (input.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!input.TryGetProperty("fn", out JsonElement fn))
        {
            return false;
        }

        string? name = fn.ValueKind == JsonValueKind.String ? fn.GetString() : null;
        return string.Equals(name, "collegial.matchLevelFromSection", StringComparison.Ordinal)
            || string.Equals(name, "collegial.resolveLevel", StringComparison.Ordinal);
    }

    private static string? ReadOptionalString(JsonElement input, string property)
    {
        if (input.TryGetProperty(property, out JsonElement element)
            && element.ValueKind == JsonValueKind.String)
        {
            return element.GetString();
        }

        return null;
    }

    private static int CollegialOrder(string code)
    {
        foreach ((string Code, string Name, int Order) level in CollegialLevels.Levels)
        {
            if (string.Equals(level.Code, code, StringComparison.Ordinal))
            {
                return level.Order;
            }
        }

        throw new InvalidOperationException(string.Format(
            CultureInfo.InvariantCulture,
            "Collegial code '{0}' is missing from the engine catalog.",
            code));
    }

    private static string LoadFixtureJson()
    {
        if (!File.Exists(FixturePath))
        {
            throw new InvalidOperationException("Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        }

        return File.ReadAllText(FixturePath);
    }

    private static string ToCompactJson(JsonElement element)
    {
        JsonNode? node = JsonSerializer.Deserialize<JsonNode>(element.GetRawText(), CompactJson);
        return ToCompactJson(node);
    }

    private static string ToCompactJson(JsonNode? node)
    {
        return JsonSerializer.Serialize(node, CompactJson);
    }
}
