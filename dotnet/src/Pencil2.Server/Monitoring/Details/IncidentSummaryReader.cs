using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Summary published by the independent external monitor from its incident journal.
/// A file that is absent, oversized, or fails any strict check reads as null — never
/// as a partial or invented summary. <see cref="Stale"/> is server-derived only; the
/// published file must not carry it.
/// </summary>
internal sealed record IncidentSummary(
    [property: JsonPropertyName("schema"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Schema,
    [property: JsonPropertyName("measuredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset MeasuredAtUtc,
    [property: JsonPropertyName("completed"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Completed,
    [property: JsonPropertyName("expected"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Expected,
    [property: JsonPropertyName("longestGapSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? LongestGapSeconds,
    [property: JsonPropertyName("coverageAvailable"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool CoverageAvailable,
    [property: JsonPropertyName("truncated"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool Truncated,
    [property: JsonPropertyName("incidents"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] IReadOnlyList<IncidentSummaryItem> Incidents,
    [property: JsonPropertyName("stale"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool Stale);

/// <summary>One incident occurrence from the external monitor journal.</summary>
internal sealed record IncidentSummaryItem(
    [property: JsonPropertyName("incident"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Incident,
    [property: JsonPropertyName("stage"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Stage,
    [property: JsonPropertyName("reason"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Reason,
    [property: JsonPropertyName("severity"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Severity,
    [property: JsonPropertyName("openedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset OpenedAtUtc,
    [property: JsonPropertyName("lastSeenAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset LastSeenAtUtc,
    [property: JsonPropertyName("recoveredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? RecoveredAtUtc,
    [property: JsonPropertyName("ackedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? AckedAtUtc,
    [property: JsonPropertyName("delivery"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Delivery,
    [property: JsonPropertyName("attempts"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Attempts,
    [property: JsonPropertyName("lastAttemptAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? LastAttemptAtUtc,
    [property: JsonPropertyName("notice"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Notice);

/// <summary>
/// Strict single-pass reader for <c>external-incidents.json</c> in the evidence
/// directory. The file is read at most once and bounded to 256 KiB / 200 incidents;
/// unknown, duplicate, or missing fields (including nullable ones), non-Z times,
/// times after <c>measuredAtUtc</c>/<paramref name="now"/>, enum values outside the
/// external monitor's vocabulary, and duplicate occurrences reject the whole file.
/// </summary>
internal static class IncidentSummaryReader
{
    private const int MaxBytes = 256 * 1024;
    private const int MaxIncidents = 200;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    private static readonly string[] TopFields =
    [
        "schema", "measuredAtUtc", "completed", "expected", "longestGapSeconds",
        "coverageAvailable", "truncated", "incidents"
    ];

    private static readonly string[] IncidentFields =
    [
        "incident", "stage", "reason", "severity", "openedAtUtc", "lastSeenAtUtc",
        "recoveredAtUtc", "ackedAtUtc", "delivery", "attempts", "lastAttemptAtUtc", "notice"
    ];

    // Stage and reason vocabularies mirror evaluate.py findings (and probe.py
    // classify() reasons for the service incident).
    private static readonly Dictionary<string, string[]> StagesByIncident = new(StringComparer.Ordinal)
    {
        ["service"] = ["healthz", "readyz", "healthz,readyz"],
        ["backup-local"] = ["local-copy"],
        ["backup-external"] = ["external-copy"],
        ["backup-job"] = ["backup-job"],
        ["backup-overrun"] = ["backup-job"],
        ["backup-schedule"] = ["backup-schedule"],
        ["backup-age"] = ["external-age"],
        ["disk"] = ["disk"]
    };

    private static readonly string[] EvidenceReasons =
        ["evidence-missing", "evidence-invalid", "status-failed", "evidence-stale"];

    private static readonly Dictionary<string, string[]> ReasonsByIncident = new(StringComparer.Ordinal)
    {
        ["service"] = ["unreachable", "not-ok", "http-status", "invalid-body", "unavailable"],
        ["backup-local"] = EvidenceReasons,
        ["backup-external"] = EvidenceReasons,
        ["backup-job"] = EvidenceReasons,
        ["backup-overrun"] = ["overrun"],
        ["backup-schedule"] = ["not-started"],
        ["backup-age"] = ["evidence-missing", "evidence-invalid", "too-old"],
        ["disk"] = ["evidence-missing", "evidence-invalid", "evidence-stale", "disk-high"]
    };

    private static readonly HashSet<string> Severities = new(StringComparer.Ordinal) { "failure", "warning" };
    private static readonly HashSet<string> Deliveries = new(StringComparer.Ordinal) { "pending", "accepted", "failed", "unknown" };
    private static readonly HashSet<string> Notices = new(StringComparer.Ordinal) { "failure", "repeat", "recovery" };

    internal static async Task<IncidentSummary?> ReadAsync(
        string? directory,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return null;
        }

        DateTimeOffset nowUtc = now.ToUniversalTime();
        using JsonDocument? json = await MonitoringDetailsEvidence.ReadJsonAsync(
            directory, "external-incidents.json", MaxBytes, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        JsonElement root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !HasExactFields(root, TopFields)
            || !root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.Number
            || !schema.TryGetInt32(out int schemaVersion) || schemaVersion != 1
            || !root.TryGetProperty("measuredAtUtc", out JsonElement measuredElement)
            || !TryGetUtcZ(measuredElement, nowUtc, out DateTimeOffset measuredAt)
            || !TryGetCount(root, "completed", allowNull: false, out int? completed)
            || !TryGetCount(root, "expected", allowNull: true, out int? expected)
            || !TryGetCount(root, "longestGapSeconds", allowNull: true, out int? longestGap)
            || !TryGetBool(root, "coverageAvailable", out bool coverageAvailable)
            || !TryGetBool(root, "truncated", out bool truncated)
            || !root.TryGetProperty("incidents", out JsonElement incidentsElement)
            || incidentsElement.ValueKind != JsonValueKind.Array
            || incidentsElement.GetArrayLength() > MaxIncidents)
        {
            return null;
        }

        var items = new List<IncidentSummaryItem>(incidentsElement.GetArrayLength());
        var occurrences = new HashSet<(string Incident, DateTimeOffset OpenedAtUtc)>();
        foreach (JsonElement element in incidentsElement.EnumerateArray())
        {
            IncidentSummaryItem? item = ReadIncident(element, measuredAt);
            if (item is null || !occurrences.Add((item.Incident, item.OpenedAtUtc)))
            {
                return null;
            }

            items.Add(item);
        }

        return new IncidentSummary(
            schemaVersion, measuredAt, completed!.Value, expected, longestGap,
            coverageAvailable, truncated, items, nowUtc - measuredAt > StaleAfter);
    }

    private static IncidentSummaryItem? ReadIncident(JsonElement element, DateTimeOffset measuredAt)
    {
        if (element.ValueKind != JsonValueKind.Object || !HasExactFields(element, IncidentFields)
            || !TryGetEnum(element, "incident", StagesByIncident.Keys, out string? incident)
            || !TryGetEnum(element, "stage", StagesByIncident[incident!], out string? stage)
            || !TryGetEnum(element, "reason", ReasonsByIncident[incident!], out string? reason)
            || !TryGetEnum(element, "severity", Severities, out string? severity)
            || !TryGetEnum(element, "delivery", Deliveries, out string? delivery)
            || !TryGetEnum(element, "notice", Notices, out string? notice)
            || !TryGetCount(element, "attempts", allowNull: false, out int? attempts))
        {
            return null;
        }

        if (!TryGetUtcZ(element.GetProperty("openedAtUtc"), measuredAt, out DateTimeOffset openedAt)
            || !TryGetUtcZ(element.GetProperty("lastSeenAtUtc"), measuredAt, out DateTimeOffset lastSeenAt)
            || lastSeenAt < openedAt
            || !TryGetNullableUtcZ(element, "recoveredAtUtc", measuredAt, out DateTimeOffset? recoveredAt)
            || (recoveredAt is not null && recoveredAt < openedAt)
            || !TryGetNullableUtcZ(element, "ackedAtUtc", measuredAt, out DateTimeOffset? ackedAt)
            || (ackedAt is not null && ackedAt < openedAt)
            || !TryGetNullableUtcZ(element, "lastAttemptAtUtc", measuredAt, out DateTimeOffset? lastAttemptAt)
            || (lastAttemptAt is not null && lastAttemptAt < openedAt))
        {
            return null;
        }

        return new IncidentSummaryItem(
            incident!, stage!, reason!, severity!, openedAt, lastSeenAt,
            recoveredAt, ackedAt, delivery!, attempts!.Value, lastAttemptAt, notice!);
    }

    private static bool HasExactFields(JsonElement element, string[] allowed)
    {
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

    private static bool TryGetEnum(JsonElement root, string name, IEnumerable<string> allowed, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out JsonElement element)
            || element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = element.GetString();
        if (text is null || !allowed.Contains(text, StringComparer.Ordinal))
        {
            return false;
        }

        value = text;
        return true;
    }

    private static bool TryGetCount(JsonElement root, string name, bool allowNull, out int? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out JsonElement element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Null)
        {
            return allowNull;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int count) || count < 0)
        {
            return false;
        }

        value = count;
        return true;
    }

    private static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out JsonElement element)
            || element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        value = element.GetBoolean();
        return true;
    }

    private static bool TryGetNullableUtcZ(
        JsonElement root, string name, DateTimeOffset upperBound, out DateTimeOffset? value)
    {
        value = null;
        JsonElement element = root.GetProperty(name);
        if (element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!TryGetUtcZ(element, upperBound, out DateTimeOffset parsed))
        {
            return false;
        }

        value = parsed;
        return true;
    }

    private static bool TryGetUtcZ(JsonElement element, DateTimeOffset upperBound, out DateTimeOffset value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.String)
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
