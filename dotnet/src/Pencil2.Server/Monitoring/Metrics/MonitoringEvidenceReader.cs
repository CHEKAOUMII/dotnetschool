using System.Text.Json;

namespace Pencil2.Server.Monitoring;

internal static class MonitoringEvidenceReader
{
    private static readonly MonitoringEvidence Unknown = new("unknown", null);
    private const int MaxEvidenceBytes = 1024;

    internal static async Task<MonitoringEvidence> ReadAsync(
        string? directory,
        string fileName,
        DateTimeOffset now,
        DateTimeOffset oldestFresh,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            return Unknown;
        }

        try
        {
            await using var file = new FileStream(
                Path.Combine(directory, fileName), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, bufferSize: MaxEvidenceBytes, useAsync: true);
            byte[] bytes = new byte[MaxEvidenceBytes + 1];
            int length = await file.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken)
                .ConfigureAwait(false);
            if (length > MaxEvidenceBytes)
            {
                return Unknown;
            }

            using JsonDocument json = JsonDocument.Parse(bytes.AsMemory(0, length));
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2
                || !root.TryGetProperty("status", out JsonElement status) || status.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("measuredAtUtc", out JsonElement time) || time.ValueKind != JsonValueKind.String)
            {
                return Unknown;
            }

            string? statusText = status.GetString();
            string timeText = time.GetString()!;
            if (statusText is not ("ok" or "failed")
                || !(timeText.EndsWith('Z') || timeText.EndsWith("+00:00", StringComparison.Ordinal))
                || !time.TryGetDateTimeOffset(out DateTimeOffset measuredAt) || measuredAt > now)
            {
                return Unknown;
            }

            return new MonitoringEvidence(measuredAt < oldestFresh ? "stale" : statusText, measuredAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or JsonException or InvalidOperationException or System.Security.SecurityException)
        {
            return Unknown;
        }
    }
}
