using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Release/deploy reading for <c>GET /monitor/releases</c>: the running server
/// assembly version, configured minimum client version, process start, and the
/// optional <c>release-history.json</c> evidence. Absent or invalid evidence
/// yields <c>events: null</c> while the server fields stay available; a restart
/// alone never produces a release event.
/// </summary>
internal sealed record MonitoringReleasesSummary(
    [property: JsonPropertyName("serverVersion"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string ServerVersion,
    [property: JsonPropertyName("minClientVersion"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? MinClientVersion,
    [property: JsonPropertyName("startedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset StartedAtUtc,
    [property: JsonPropertyName("events"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] IReadOnlyList<ReleaseEventSummary>? Events);

/// <summary>One recorded image switch. Image fields are 12 lowercase hex characters only.</summary>
internal sealed record ReleaseEventSummary(
    [property: JsonPropertyName("atUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset AtUtc,
    [property: JsonPropertyName("action"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Action,
    [property: JsonPropertyName("outcome"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Outcome,
    [property: JsonPropertyName("fromImage"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string FromImage,
    [property: JsonPropertyName("toImage"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string ToImage);

internal static class MonitoringReleasesReader
{
    private const int MaxBytes = 32 * 1024;
    private const int MaxEvents = 50;

    private static readonly string[] RootFields = ["schema", "events"];
    private static readonly string[] EventFields = ["atUtc", "action", "outcome", "fromImage", "toImage"];
    private static readonly HashSet<string> Actions = new(StringComparer.Ordinal) { "activate", "rollback" };
    private static readonly HashSet<string> Outcomes =
        new(StringComparer.Ordinal) { "healthy", "restored", "recovery-required" };

    internal static string ServerVersion => typeof(MonitoringReleasesReader).Assembly.GetName().Version!.ToString();

    internal static async Task<MonitoringReleasesSummary> ReadAsync(
        string? directory,
        string? minClientVersion,
        DateTimeOffset startedAtUtc,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ReleaseEventSummary>? events = await ReadEventsAsync(
            directory, now.ToUniversalTime(), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new MonitoringReleasesSummary(
            ServerVersion,
            Version.TryParse(minClientVersion, out var minimum) ? minimum.ToString() : null,
            startedAtUtc.ToUniversalTime(),
            events);
    }

    private static async Task<IReadOnlyList<ReleaseEventSummary>?> ReadEventsAsync(
        string? directory, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return null;
        }

        using JsonDocument? json = await MonitoringDetailsEvidence.ReadJsonAsync(
            directory, "release-history.json", MaxBytes, cancellationToken).ConfigureAwait(false);
        if (json is null || !HasExactFields(json.RootElement, RootFields))
        {
            return null;
        }

        JsonElement root = json.RootElement;
        if (!root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number
            || !schema.TryGetInt32(out int version) || version != 1
            || !root.TryGetProperty("events", out JsonElement eventsElement)
            || eventsElement.ValueKind != JsonValueKind.Array
            || eventsElement.GetArrayLength() > MaxEvents)
        {
            return null;
        }

        var events = new List<ReleaseEventSummary>(eventsElement.GetArrayLength());
        DateTimeOffset? previousAt = null;
        foreach (JsonElement element in eventsElement.EnumerateArray())
        {
            ReleaseEventSummary? item = ReadEvent(element, nowUtc);
            if (item is null || previousAt is { } previous && item.AtUtc >= previous)
            {
                return null;
            }

            previousAt = item.AtUtc;
            events.Add(item);
        }

        return events;
    }

    private static ReleaseEventSummary? ReadEvent(JsonElement element, DateTimeOffset nowUtc)
    {
        if (element.ValueKind != JsonValueKind.Object || !HasExactFields(element, EventFields)
            || !TryGetUtcZ(element, "atUtc", nowUtc, out DateTimeOffset atUtc)
            || !TryGetEnum(element, "action", Actions, out string? action)
            || !TryGetEnum(element, "outcome", Outcomes, out string? outcome)
            || !TryGetImageId(element, "fromImage", out string? fromImage)
            || !TryGetImageId(element, "toImage", out string? toImage))
        {
            return null;
        }

        return new ReleaseEventSummary(atUtc, action!, outcome!, fromImage!, toImage!);
    }

    private static bool HasExactFields(JsonElement element, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name) || !allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                return false;
            }
        }

        return seen.Count == allowed.Length;
    }

    private static bool TryGetEnum(JsonElement root, string name, HashSet<string> allowed, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString();
        return value is not null && allowed.Contains(value);
    }

    private static bool TryGetImageId(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString();
        return value is { Length: 12 } && value.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static bool TryGetUtcZ(JsonElement root, string name, DateTimeOffset upperBound, out DateTimeOffset value)
    {
        value = default;
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = element.GetString();
        if (text is null || !text.Contains('T') || !text.EndsWith('Z')
            || !element.TryGetDateTimeOffset(out DateTimeOffset parsed))
        {
            return false;
        }

        parsed = parsed.ToUniversalTime();
        if (parsed > upperBound)
        {
            return false;
        }

        value = parsed;
        return true;
    }
}
