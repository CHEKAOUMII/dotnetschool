using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>One sampled server measurement. Unknown values stay null; gaps are never filled with invented values.</summary>
public sealed record MonitoringHistoryPoint(
    [property: JsonPropertyName("measuredAtUtc")] DateTimeOffset MeasuredAtUtc,
    [property: JsonPropertyName("serviceAvailable")] bool ServiceAvailable,
    [property: JsonPropertyName("databaseReady")] bool? DatabaseReady,
    [property: JsonPropertyName("responseMs")] double? ResponseMs,
    [property: JsonPropertyName("storageUsedPercent")] double? StorageUsedPercent,
    [property: JsonPropertyName("errorCount")] long ErrorCount,
    [property: JsonPropertyName("startedAtUtc")] DateTimeOffset StartedAtUtc)
{
    // Optional detail metrics (all nullable, explicitly camelCase). A failed
    // detail source leaves its fields null without discarding the core point.
    // Http* values describe the rolling 60-minute performance window at sample
    // time; consecutive samples therefore overlap and must never be summed.

    [property: JsonPropertyName("cpuPercent"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? CpuPercent { get; init; }

    [property: JsonPropertyName("memoryUsedBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? MemoryUsedBytes { get; init; }

    [property: JsonPropertyName("memoryLimitBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? MemoryLimitBytes { get; init; }

    [property: JsonPropertyName("dbSizeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DbSizeBytes { get; init; }

    [property: JsonPropertyName("dbConnections"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DbConnections { get; init; }

    [property: JsonPropertyName("dbActive"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DbActive { get; init; }

    [property: JsonPropertyName("dbWaiting"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DbWaiting { get; init; }

    [property: JsonPropertyName("dbBlocked"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DbBlocked { get; init; }

    [property: JsonPropertyName("diskFreeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DiskFreeBytes { get; init; }

    [property: JsonPropertyName("diskTotalBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? DiskTotalBytes { get; init; }

    [property: JsonPropertyName("networkReceiveBytesPerSecond"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? NetworkReceiveBytesPerSecond { get; init; }

    [property: JsonPropertyName("networkSendBytesPerSecond"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? NetworkSendBytesPerSecond { get; init; }

    [property: JsonPropertyName("httpRequestCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? HttpRequestCount { get; init; }

    [property: JsonPropertyName("httpErrorCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? HttpErrorCount { get; init; }

    [property: JsonPropertyName("httpP95Ms"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? HttpP95Ms { get; init; }

    [property: JsonPropertyName("httpMeanMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public double? HttpMeanMs { get; init; }

    [property: JsonPropertyName("officeConnections"), JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public long? OfficeConnections { get; init; }
}

/// <summary>One status transition observed between two consecutive samples.</summary>
public sealed record MonitoringHistoryEvent(
    [property: JsonPropertyName("atUtc")] DateTimeOffset AtUtc,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("status")] string Status);

/// <summary>Bounded history window returned to the protected dashboard. Empty means no measurement, never "healthy".</summary>
public sealed record MonitoringHistory(
    [property: JsonPropertyName("points")] IReadOnlyList<MonitoringHistoryPoint> Points,
    [property: JsonPropertyName("events")] IReadOnlyList<MonitoringHistoryEvent> Events)
{
    public static MonitoringHistory Empty { get; } = new([], []);
}

/// <summary>
/// Outcome of one history read, distinguishing <see cref="Disabled"/> (history is
/// not configured), <see cref="Unavailable"/> (the store could not be read),
/// <see cref="Empty"/> (the store answered but holds no points in the window) and
/// <see cref="Ok"/> (points were returned). <see cref="ErrorType"/> carries only the
/// safe exception type name for the unavailable case, never exception text, which
/// may embed connection details.
/// </summary>
public sealed record MonitoringHistoryReadResult(
    MonitoringHistory History,
    string State,
    string? ErrorType)
{
    public const string Disabled = "disabled";
    public const string Unavailable = "unavailable";
    public const string Empty = "empty";
    public const string Ok = "ok";

    public static MonitoringHistoryReadResult DisabledResult { get; } =
        new(MonitoringHistory.Empty, Disabled, null);

    public static MonitoringHistoryReadResult UnavailableResult(string errorType) =>
        new(MonitoringHistory.Empty, Unavailable, errorType);

    public static MonitoringHistoryReadResult FromHistory(MonitoringHistory history) => new(
        history, history.Points.Count > 0 ? Ok : Empty, null);
}
