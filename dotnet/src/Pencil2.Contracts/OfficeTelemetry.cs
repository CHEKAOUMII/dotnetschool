using System.Text.Json.Serialization;

namespace Pencil2.Contracts;

public static class OfficeTelemetry
{
    public const string Path = "/api/v1/office-telemetry";
    public const int MaxSamples = 100;
    public const int MaxImportFiles = 50;
    public const int MaxDurationMs = 3_600_000;
}

public enum OfficeMetric
{
    SaveConfirmed = 1,
    SaveUnconfirmed,
    SaveConflict,
    SaveFailed,
    Reconnected,
    ChangeApplied,
    EditingDelay,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfficeSample(OfficeScreen Screen, OfficeMetric Metric, int DurationMs);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfficeReport(Guid Installation, OfficeSample[] Samples)
{
    /// <summary>
    /// Latest import-queue snapshot from this office, or null for clients that do not
    /// report queue state (including older clients). A present snapshot replaces the
    /// previous one wholesale; its own fields stay null when that state is unavailable.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OfficeImportQueueCounts? ImportQueue { get; init; }
}

/// <summary>
/// Bounded per-state counts of the desktop import-preview queue. Only available
/// states are sent; every field is nullable so a missing measurement is never
/// reported as zero. Counts only: no file names, paths, or queue content.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfficeImportQueueCounts(
    long? Pending = null,
    long? Previewing = null,
    long? AwaitingReview = null,
    long? Blocked = null,
    long? Uncertain = null,
    long? Failed = null,
    long? Committed = null,
    long? Cancelled = null,
    long? Skipped = null);
