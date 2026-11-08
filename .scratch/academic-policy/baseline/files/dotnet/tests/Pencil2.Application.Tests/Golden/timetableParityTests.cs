using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>
/// Golden parity for <c>fixtures/golden/timetable.json</c>, produced from
/// <c>js/shared/timetable-move-logic.js</c>: slot-key join, consecutive-period
/// lookup (including the unknown-start quirk), and internal-gap detection.
/// Case dispatch follows the levels parity pattern.
/// </summary>
public sealed class TimetableParityTests
{
    private static readonly string FixturePath = Path.Combine("fixtures", "golden", "timetable.json");
    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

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
        JsonElement output = testCase.GetProperty("output");

        JsonNode? actual;
        if (input.ValueKind == JsonValueKind.Object)
        {
            string day = input.GetProperty("day").GetString() ?? string.Empty;
            string period = input.GetProperty("period").GetString() ?? string.Empty;
            string section = input.GetProperty("section").GetString() ?? string.Empty;
            actual = JsonValue.Create(TimetableMoveLogic.BuildSlotKey(day, period, section));
        }
        else if (input.ValueKind == JsonValueKind.Array && output.ValueKind == JsonValueKind.Array)
        {
            // GoldenGen called getConsecutivePeriods with a single array argument,
            // so PERIODS.indexOf missed and the guard returned []. The port expresses
            // the same miss as "a start key that is not a valid H1-H4 period yields []".
            string unrecognizedStart = ToCompactJson(input);
            IReadOnlyList<string> periods = TimetableMoveLogic.GetConsecutivePeriods(unrecognizedStart, input.GetArrayLength());
            JsonArray array = new();
            foreach (string period in periods)
            {
                array.Add(JsonValue.Create(period));
            }

            actual = array;
        }
        else if (input.ValueKind == JsonValueKind.Array)
        {
            List<bool> occupancy = new(input.GetArrayLength());
            foreach (JsonElement element in input.EnumerateArray())
            {
                occupancy.Add(JsTruthy(element));
            }

            actual = JsonValue.Create(TimetableMoveLogic.HasInternalGap(occupancy));
        }
        else
        {
            throw new InvalidOperationException("Unsupported timetable case shape.");
        }

        Assert.Equal(ToCompactJson(output), ToCompactJson(actual));
    }

    [Fact]
    public void FixtureDeclaresSixCasesAcrossThreeGroups()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        Assert.Equal("timetable", fixture.RootElement.GetProperty("engine").GetString());
        JsonElement cases = fixture.RootElement.GetProperty("cases");
        int slotKeys = 0;
        int consecutive = 0;
        int gaps = 0;
        foreach (JsonElement testCase in cases.EnumerateArray())
        {
            JsonElement input = testCase.GetProperty("input");
            JsonElement output = testCase.GetProperty("output");
            if (input.ValueKind == JsonValueKind.Object)
            {
                slotKeys++;
            }
            else if (output.ValueKind == JsonValueKind.Array)
            {
                consecutive++;
            }
            else
            {
                gaps++;
            }
        }

        Assert.Equal(2, slotKeys);
        Assert.Equal(2, consecutive);
        Assert.Equal(2, gaps);
    }

    [Fact]
    public void PeriodCatalogIsH1ThroughH4()
    {
        Assert.Equal(new List<string> { "H1", "H2", "H3", "H4" }, TimetableMoveLogic.Periods);
    }

    [Fact]
    public void SlotKeyJoinsDayPeriodTypeAndPeriod()
    {
        Assert.Equal("monday|morning|H1", TimetableMoveLogic.BuildSlotKey("monday", "morning", "H1"));
    }

    [Fact]
    public void ConsecutivePeriodsStartMidChain()
    {
        Assert.Equal(
            new List<string> { "H2", "H3" },
            TimetableMoveLogic.GetConsecutivePeriods("H2", 2));
    }

    [Fact]
    public void ConsecutivePeriodsClampAtEndOfDay()
    {
        Assert.Equal(
            new List<string> { "H3", "H4" },
            TimetableMoveLogic.GetConsecutivePeriods("H3", 5));
    }

    [Fact]
    public void ConsecutivePeriodsUnknownStartReturnsEmpty()
    {
        Assert.Empty(TimetableMoveLogic.GetConsecutivePeriods("H9", 3));
        Assert.Empty(TimetableMoveLogic.GetConsecutivePeriods(null, 3));
    }

    [Fact]
    public void ConsecutivePeriodsNonPositiveCountReturnsEmpty()
    {
        Assert.Empty(TimetableMoveLogic.GetConsecutivePeriods("H1", 0));
        Assert.Empty(TimetableMoveLogic.GetConsecutivePeriods("H2", -1));
    }

    [Fact]
    public void ConsecutivePeriodsLookupIsCaseSensitive()
    {
        Assert.Empty(TimetableMoveLogic.GetConsecutivePeriods("h1", 2));
    }

    [Fact]
    public void ConsecutivePeriodsIgnorePeriodType()
    {
        Assert.Equal(
            new List<string> { "H1", "H2" },
            TimetableMoveLogic.GetConsecutivePeriods("H1", 2, "afternoon"));
    }

    [Fact]
    public void GapAllOccupiedHasNoGap()
    {
        Assert.False(TimetableMoveLogic.HasInternalGap(new List<bool> { true, true, true }));
    }

    [Fact]
    public void GapEmptyDayHasNoGap()
    {
        Assert.False(TimetableMoveLogic.HasInternalGap(new List<bool>()));
        Assert.False(TimetableMoveLogic.HasInternalGap(new List<bool> { false, false }));
    }

    [Fact]
    public void GapHoleBetweenLessonsIsGap()
    {
        Assert.True(TimetableMoveLogic.HasInternalGap(new List<bool> { true, false, true }));
        Assert.True(TimetableMoveLogic.HasInternalGap(new List<bool> { false, true, false, true, false }));
    }

    [Fact]
    public void GapSingleLessonHasNoGap()
    {
        Assert.False(TimetableMoveLogic.HasInternalGap(new List<bool> { false, true, false }));
        Assert.False(TimetableMoveLogic.HasInternalGap(new List<bool> { true, true, false, false }));
    }

    private static bool JsTruthy(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined => false,
            JsonValueKind.Number => element.GetDouble() != 0.0,
            JsonValueKind.String => !string.IsNullOrEmpty(element.GetString()),
            _ => true,
        };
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
