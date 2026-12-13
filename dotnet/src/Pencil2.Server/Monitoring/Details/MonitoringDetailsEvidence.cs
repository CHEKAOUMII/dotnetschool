using System.Text.Json;

namespace Pencil2.Server.Monitoring;

/// <summary>Recovery fields parsed from the evidence directory; all null when unavailable.</summary>
internal sealed record MonitoringEvidenceDetails(
    DateTimeOffset? LastExternalSuccessUtc,
    string? JobStatus,
    DateTimeOffset? JobStartedAtUtc,
    DateTimeOffset? BackupStartedAtUtc,
    DateTimeOffset? SnapshotAtUtc,
    long? BackupSizeBytes,
    double? BackupDurationSeconds,
    double? RestoreDurationSeconds)
{
    internal static readonly MonitoringEvidenceDetails Empty = new(null, null, null, null, null, null, null, null);
}

/// <summary>
/// Strict reader for <c>last-external-success.json</c>, <c>job.json</c>, and the optional
/// <c>recovery-v2.json</c> sidecar. Legacy files keep their existing two/three-field
/// contracts. The sidecar is a separate, versioned, all-or-nothing record: unknown or
/// duplicate keys, a wrong <c>schema</c>, malformed values, or timestamps after
/// <c>measuredAtUtc</c>/now invalidate the whole sidecar without affecting legacy fields.
/// No value is ever copied out of a file into a different field.
/// </summary>
internal static class MonitoringDetailsEvidence
{
    internal const int MaxLegacyBytes = 1024;
    private const int MaxSidecarBytes = 4096;
    private const double MaxDurationSeconds = 30d * 24d * 3600d;
    private const string SidecarSchema = "pencil2.recovery.v2";

    private static readonly string[] SidecarFields =
    [
        "schema", "measuredAtUtc", "backupStartedAtUtc", "snapshotAtUtc", "backupSizeBytes",
        "backupDurationSeconds", "restoreDurationSeconds"
    ];

    internal static async Task<MonitoringEvidenceDetails> ReadAsync(
        string? directory,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return MonitoringEvidenceDetails.Empty;
        }

        DateTimeOffset? lastExternalSuccess = await ReadLastExternalSuccessAsync(
            directory, now, cancellationToken).ConfigureAwait(false);
        (string? jobStatus, DateTimeOffset? jobStartedAt) = await ReadJobAsync(
            directory, now, cancellationToken).ConfigureAwait(false);
        RecoverySidecar sidecar = await ReadSidecarAsync(
            directory, now, lastExternalSuccess, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return new MonitoringEvidenceDetails(
            lastExternalSuccess, jobStatus, jobStartedAt,
            sidecar.BackupStartedAtUtc, sidecar.SnapshotAtUtc, sidecar.BackupSizeBytes,
            sidecar.BackupDurationSeconds, sidecar.RestoreDurationSeconds);
    }

    private sealed record RecoverySidecar(
        DateTimeOffset? BackupStartedAtUtc,
        DateTimeOffset? SnapshotAtUtc,
        long? BackupSizeBytes,
        double? BackupDurationSeconds,
        double? RestoreDurationSeconds)
    {
        internal static readonly RecoverySidecar Empty = new(null, null, null, null, null);
    }

    private static async Task<DateTimeOffset?> ReadLastExternalSuccessAsync(
        string directory, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using JsonDocument? json = await ReadJsonAsync(
            directory, "last-external-success.json", MaxLegacyBytes, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }

        JsonElement root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
            || !root.TryGetProperty("status", out JsonElement status) || status.ValueKind != JsonValueKind.String
            || status.GetString() != "ok"
            || !root.TryGetProperty("measuredAtUtc", out JsonElement measured)
            || !TryGetUtc(measured, now, out DateTimeOffset measuredAt))
        {
            return null;
        }

        return measuredAt;
    }

    private static async Task<(string? Status, DateTimeOffset? StartedAt)> ReadJobAsync(
        string directory, DateTimeOffset now, CancellationToken cancellationToken)
    {
        using JsonDocument? json = await ReadJsonAsync(
            directory, "job.json", MaxLegacyBytes, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return (null, null);
        }

        JsonElement root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 3
            || !root.TryGetProperty("status", out JsonElement status) || status.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("startedAtUtc", out JsonElement startedElement)
            || !root.TryGetProperty("measuredAtUtc", out JsonElement measuredElement)
            || !TryGetUtc(startedElement, now, out DateTimeOffset startedAt)
            || !TryGetUtc(measuredElement, now, out DateTimeOffset measuredAt)
            || startedAt > measuredAt)
        {
            return (null, null);
        }

        string? statusText = status.GetString();
        return statusText is ("running" or "ok" or "failed")
            ? (statusText, startedAt)
            : (null, null);
    }

    private static async Task<RecoverySidecar> ReadSidecarAsync(
        string directory, DateTimeOffset now, DateTimeOffset? lastExternalSuccess, CancellationToken cancellationToken)
    {
        using JsonDocument? json = await ReadJsonAsync(
            directory, "recovery-v2.json", MaxSidecarBytes, cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return RecoverySidecar.Empty;
        }

        JsonElement root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return RecoverySidecar.Empty;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!seen.Add(property.Name) || !SidecarFields.Contains(property.Name, StringComparer.Ordinal))
            {
                return RecoverySidecar.Empty;
            }
        }

        if (!root.TryGetProperty("schema", out JsonElement schema) || schema.ValueKind != JsonValueKind.String
            || schema.GetString() != SidecarSchema
            || !root.TryGetProperty("measuredAtUtc", out JsonElement measuredElement)
            || !TryGetUtc(measuredElement, now, out DateTimeOffset measuredAt))
        {
            return RecoverySidecar.Empty;
        }

        DateTimeOffset? snapshotAt = null;
        if (root.TryGetProperty("snapshotAtUtc", out JsonElement snapshotElement))
        {
            if (!TryGetUtc(snapshotElement, now, out DateTimeOffset snapshot)
                || snapshot > measuredAt)
            {
                return RecoverySidecar.Empty;
            }

            snapshotAt = snapshot;
        }

        // A partial copy must not pair metadata from one archive with another verification.
        if (measuredAt != lastExternalSuccess)
        {
            return RecoverySidecar.Empty;
        }

        DateTimeOffset? backupStartedAt = null;
        if (root.TryGetProperty("backupStartedAtUtc", out JsonElement start))
        {
            if (!TryGetUtc(start, snapshotAt ?? measuredAt, out DateTimeOffset started))
            {
                return RecoverySidecar.Empty;
            }

            backupStartedAt = started;
        }

        long? backupSize = null;
        if (root.TryGetProperty("backupSizeBytes", out JsonElement sizeElement))
        {
            if (sizeElement.ValueKind != JsonValueKind.Number
                || !sizeElement.TryGetInt64(out long size) || size < 0)
            {
                return RecoverySidecar.Empty;
            }

            backupSize = size;
        }

        if (!TryGetOptionalDuration(root, "backupDurationSeconds", out double? backupDuration)
            || !TryGetOptionalDuration(root, "restoreDurationSeconds", out double? restoreDuration))
        {
            return RecoverySidecar.Empty;
        }

        return new RecoverySidecar(backupStartedAt, snapshotAt, backupSize, backupDuration, restoreDuration);
    }

    private static bool TryGetOptionalDuration(JsonElement root, string name, out double? duration)
    {
        duration = null;
        if (!root.TryGetProperty(name, out JsonElement element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double value)
            || !double.IsFinite(value) || value < 0 || value > MaxDurationSeconds)
        {
            return false;
        }

        duration = value;
        return true;
    }

    internal static bool TryGetUtc(JsonElement element, DateTimeOffset now, out DateTimeOffset value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = element.GetString();
        if (text is null
            || !(text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal))
            || !element.TryGetDateTimeOffset(out DateTimeOffset parsed))
        {
            return false;
        }

        parsed = parsed.ToUniversalTime();
        if (parsed > now)
        {
            return false;
        }

        value = parsed;
        return true;
    }

    internal static async Task<ExternalProbeSummary?> ReadProbesAsync(
        string? directory, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return null;
        }

        using var json = await ReadJsonAsync(directory, "external-probes.json", MaxLegacyBytes, cancellationToken)
            .ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }

        JsonElement root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 6
            || !root.TryGetProperty("measuredAtUtc", out var time) || !TryGetUtc(time, now, out var measured)
            || !root.TryGetProperty("completed", out var count) || count.ValueKind != JsonValueKind.Number
            || !count.TryGetInt32(out int n) || n is < 1 or > 20_000
            || !root.TryGetProperty("healthSuccess", out var health) || health.ValueKind != JsonValueKind.Number
            || !health.TryGetInt32(out int h) || h < 0 || h > n
            || !root.TryGetProperty("readySuccess", out var ready) || ready.ValueKind != JsonValueKind.Number
            || !ready.TryGetInt32(out int r) || r < 0 || r > n
            || !root.TryGetProperty("healthOk", out var live) || live.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || !root.TryGetProperty("readyOk", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || (live.GetBoolean() ? h == 0 : h == n) || (ok.GetBoolean() ? r == 0 : r == n))
        {
            return null;
        }

        return new ExternalProbeSummary(measured, n, h, r, live.GetBoolean(), ok.GetBoolean(),
            now - measured > TimeSpan.FromMinutes(15));
    }

    internal static async Task<JsonDocument?> ReadJsonAsync(
        string directory, string fileName, int maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            string path = Path.Combine(directory, fileName);
            // Evidence must be a regular file, never a link to data elsewhere.
            if (new FileInfo(path).LinkTarget is not null)
            {
                return null;
            }

            await using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: maxBytes, useAsync: true);
            byte[] bytes = new byte[maxBytes + 1];
            int length = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken)
                .ConfigureAwait(false);
            if (length == 0 || length > maxBytes)
            {
                return null;
            }

            return JsonDocument.Parse(bytes.AsMemory(0, length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or JsonException or InvalidOperationException
            or System.Security.SecurityException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
