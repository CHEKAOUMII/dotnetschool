using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>
/// Golden parity for the lockout engine (<c>fixtures/golden/lockout.json</c>).
/// <c>nextLockoutDurationMs</c> and <c>buildFailedAttemptUpdate</c> compare exactly.
/// <c>evaluateLoginAttempt</c> is mapped to the JS result shape: the C# evaluation
/// carries no count/reason, so the test asserts reason "locked" when denied and
/// echoes the input record's attempts as count when allowed.
/// </summary>
public sealed class LockoutParityTests
{
    private static readonly string FixturePath = Path.Combine("fixtures", "golden", "lockout.json");
    private static readonly JsonSerializerOptions CompactJson = new() { WriteIndented = false };

    public static IEnumerable<object[]> LockoutCaseIndexes()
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
    [MemberData(nameof(LockoutCaseIndexes))]
    public void LockoutCaseMatchesGoldenFixture(int index)
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        JsonElement testCase = fixture.RootElement.GetProperty("cases")[index];
        JsonElement input = testCase.GetProperty("input");
        JsonElement output = testCase.GetProperty("output");
        string fn = input.GetProperty("fn").GetString() ?? string.Empty;
        if (string.Equals(fn, "nextLockoutDurationMs", StringComparison.Ordinal))
        {
            AssertNextLockoutDuration(input, output);
            return;
        }

        if (string.Equals(fn, "evaluateLoginAttempt", StringComparison.Ordinal))
        {
            AssertEvaluateLoginAttempt(input, output);
            return;
        }

        if (string.Equals(fn, "buildFailedAttemptUpdate", StringComparison.Ordinal))
        {
            AssertBuildFailedAttemptUpdate(input, output);
            return;
        }

        Assert.Fail(string.Format(CultureInfo.InvariantCulture, "Unknown lockout fn '{0}' at case {1}.", fn, index));
    }

    [Fact]
    public void LockoutFixtureHasExpectedCaseCount()
    {
        string json = LoadFixtureJson();
        using JsonDocument fixture = JsonDocument.Parse(json);
        string? engine = fixture.RootElement.GetProperty("engine").GetString();
        Assert.Equal("lockout", engine);
        Assert.Equal(18, fixture.RootElement.GetProperty("cases").GetArrayLength());
    }

    private static void AssertNextLockoutDuration(JsonElement input, JsonElement expected)
    {
        long n = input.GetProperty("n").GetInt64();
        long actual = LockoutPolicy.NextLockoutDurationMs(n);
        Assert.Equal(expected.GetInt64(), actual);
    }

    private static void AssertEvaluateLoginAttempt(JsonElement input, JsonElement expected)
    {
        LockoutPolicy.AttemptRecord? record = ParseAttemptRecord(input.GetProperty("record"));
        long nowMs = input.GetProperty("nowMs").GetInt64();
        LockoutPolicy.AttemptEvaluation evaluation = LockoutPolicy.EvaluateLoginAttempt(record, nowMs);
        JsonObject actual = new()
        {
            ["allowed"] = evaluation.Allowed,
        };
        if (evaluation.Expired)
        {
            actual["expired"] = true;
        }
        else if (!evaluation.Allowed)
        {
            actual["retryAfterMs"] = evaluation.RetryAfterMs;
            actual["reason"] = "locked";
        }
        else if (record is not null)
        {
            actual["count"] = record.Attempts;
        }

        Assert.Equal(ToCompactJson(expected), ToCompactJson(actual));
    }

    private static void AssertBuildFailedAttemptUpdate(JsonElement input, JsonElement expected)
    {
        LockoutPolicy.AttemptRecord? record = ParseAttemptRecord(input.GetProperty("record"));
        long nowMs = input.GetProperty("nowMs").GetInt64();
        LockoutPolicy.AttemptRecord updated = LockoutPolicy.BuildFailedAttemptUpdate(record, nowMs);
        JsonObject actual = new()
        {
            ["attempts"] = updated.Attempts,
            ["locked_until"] = updated.LockedUntilMs,
            ["updated_at"] = updated.UpdatedAtMs,
        };
        Assert.Equal(ToCompactJson(expected), ToCompactJson(actual));
    }

    private static LockoutPolicy.AttemptRecord? ParseAttemptRecord(JsonElement record)
    {
        if (record.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        long attempts = GetLongOrDefault(record, "attempts");
        long lockedUntil = GetLongOrDefault(record, "locked_until");
        long updatedAt = GetLongOrDefault(record, "updated_at");
        return new LockoutPolicy.AttemptRecord(attempts, lockedUntil, updatedAt);
    }

    private static long GetLongOrDefault(JsonElement record, string propertyName)
    {
        if (!record.TryGetProperty(propertyName, out JsonElement value))
        {
            return 0;
        }

        return value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;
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
