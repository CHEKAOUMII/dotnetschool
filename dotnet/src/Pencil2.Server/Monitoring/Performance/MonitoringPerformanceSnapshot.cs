using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Point-in-time snapshot of the rolling 60-minute HTTP performance window maintained by
/// <see cref="MonitoringPerformance"/>. Percentile and mean fields are null when the window
/// contains no completed requests; <see cref="Modules"/> is empty (never null) in that case.
/// </summary>
public sealed record MonitoringPerformanceSnapshot(
    [property: JsonPropertyName("windowMinutes")] int WindowMinutes,
    [property: JsonPropertyName("requestCount")] long RequestCount,
    [property: JsonPropertyName("errorCount")] long ErrorCount,
    [property: JsonPropertyName("inFlight")] long InFlight,
    [property: JsonPropertyName("timeoutCount")] long TimeoutCount,
    [property: JsonPropertyName("p50Ms"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? P50Ms,
    [property: JsonPropertyName("p95Ms"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? P95Ms,
    [property: JsonPropertyName("p99Ms"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? P99Ms,
    [property: JsonPropertyName("meanMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? MeanMs,
    [property: JsonPropertyName("modules")] IReadOnlyList<MonitoringPerformanceModuleSnapshot> Modules,
    [property: JsonPropertyName("officeConnections")] long OfficeConnections,
    [property: JsonPropertyName("cancelledCount")] long CancelledCount,
    [property: JsonPropertyName("conflictCount")] long ConflictCount);

/// <summary>Per-module aggregates over the same rolling window as <see cref="MonitoringPerformanceSnapshot"/>.</summary>
public sealed record MonitoringPerformanceModuleSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("requestCount")] long RequestCount,
    [property: JsonPropertyName("errorCount")] long ErrorCount,
    [property: JsonPropertyName("p95Ms"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? P95Ms);
