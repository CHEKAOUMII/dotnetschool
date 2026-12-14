using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Point-in-time snapshot of the rolling 60-minute HTTP/DB window maintained by
/// <see cref="RequestDbMetrics"/>. <see cref="Modules"/> is empty (never null) when the
/// window contains no completed requests.
/// </summary>
public sealed record RequestDbSnapshot(
    [property: JsonPropertyName("windowMinutes")] int WindowMinutes,
    [property: JsonPropertyName("modules")] IReadOnlyList<RequestDbModuleSnapshot> Modules);

/// <summary>Per-module HTTP and EF Core PostgreSQL command aggregates over <see cref="RequestDbSnapshot.WindowMinutes"/> minutes.</summary>
public sealed record RequestDbModuleSnapshot(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("requests")] long Requests,
    [property: JsonPropertyName("commands")] long Commands,
    [property: JsonPropertyName("dbMs")] double DbMs,
    [property: JsonPropertyName("requestMs")] double RequestMs);
