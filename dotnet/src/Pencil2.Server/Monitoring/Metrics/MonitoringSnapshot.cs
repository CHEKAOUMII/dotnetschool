using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

public sealed record MonitoringSnapshot(
    [property: JsonPropertyName("measuredAtUtc")] DateTimeOffset MeasuredAtUtc,
    [property: JsonPropertyName("serviceAvailable")] bool ServiceAvailable,
    [property: JsonPropertyName("databaseReady"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? DatabaseReady,
    [property: JsonPropertyName("responseMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? ResponseMs,
    [property: JsonPropertyName("storageUsedPercent"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? StorageUsedPercent,
    [property: JsonPropertyName("errorCount")] long ErrorCount,
    [property: JsonPropertyName("startedAtUtc")] DateTimeOffset StartedAtUtc,
    [property: JsonPropertyName("localBackup")] MonitoringEvidence LocalBackup,
    [property: JsonPropertyName("externalBackup")] MonitoringEvidence ExternalBackup,
    [property: JsonPropertyName("restoreDrill")] MonitoringEvidence RestoreDrill);

public sealed record MonitoringEvidence(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("measuredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? MeasuredAtUtc);
