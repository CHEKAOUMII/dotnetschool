using System.Text.Json.Serialization;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Point-in-time operational details for the monitoring dashboard. Every field is
/// nullable: a field is null when its source is unconfigured, unreadable, invalid,
/// or not measurable in the current scope — never replaced by an invented value.
/// Scope of each measurement:
/// <list type="bullet">
/// <item><c>cpuPercent</c>/<c>memoryUsedBytes</c>: container (cgroup v2, then v1) on
/// Linux when readable — CPU as a percent of the container CPU quota when one is set,
/// otherwise of the visible logical processors, averaged since the previous read —
/// otherwise this <c>Pencil2.Server</c> process (CPU then means percent of all visible
/// logical processors). First read after start has no CPU average and reports null.</item>
/// <item><c>memoryLimitBytes</c>: only the cgroup hard limit; null when unlimited/absent.</item>
/// <item><c>diskFreeBytes</c>/<c>diskTotalBytes</c>: filesystem containing
/// <c>Monitoring:StoragePath</c> (the configured data path), not necessarily the host disk.</item>
/// <item><c>dbSizeBytes</c> … <c>dbLastAutovacuumUtc</c>: current PostgreSQL database;
/// connection/activity counts are cluster-wide as visible to the application role and
/// include the probe connection itself. Deadlock and cache-hit values are cumulative
/// counters since the last statistics reset for the current database, not rates.</item>
/// <item><c>dbWaiting</c> counts backends waiting on a lock; <c>dbBlocked</c> is the subset
/// actively blocked by another backend. <c>dbLongestQueryMs</c> covers currently active
/// backends other than the probe backend.</item>
/// <item>Recovery fields come from the legacy evidence files
/// (<c>last-external-success.json</c>, <c>job.json</c>) and the optional
/// <c>recovery-v2.json</c> sidecar in <c>Monitoring:EvidenceDirectory</c>;
/// <c>snapshotAtUtc</c> is the backup snapshot time recorded by the sidecar producer,
/// not the time of this read.</item>
/// </list>
/// </summary>
public sealed record MonitoringDetails(
    [property: JsonPropertyName("cpuPercent"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? CpuPercent,
    [property: JsonPropertyName("memoryUsedBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? MemoryUsedBytes,
    [property: JsonPropertyName("memoryLimitBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? MemoryLimitBytes,
    [property: JsonPropertyName("diskFreeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DiskFreeBytes,
    [property: JsonPropertyName("diskTotalBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DiskTotalBytes,
    [property: JsonPropertyName("dbSizeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbSizeBytes,
    [property: JsonPropertyName("dbConnections"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbConnections,
    [property: JsonPropertyName("dbMaxConnections"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbMaxConnections,
    [property: JsonPropertyName("dbActive"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbActive,
    [property: JsonPropertyName("dbWaiting"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbWaiting,
    [property: JsonPropertyName("dbDeadlocks"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbDeadlocks,
    [property: JsonPropertyName("dbCacheHitPercent"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? DbCacheHitPercent,
    [property: JsonPropertyName("dbLongestQueryMs"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? DbLongestQueryMs,
    [property: JsonPropertyName("dbBlocked"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? DbBlocked,
    [property: JsonPropertyName("dbLastAutovacuumUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? DbLastAutovacuumUtc,
    [property: JsonPropertyName("lastExternalSuccessUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? LastExternalSuccessUtc,
    [property: JsonPropertyName("jobStatus"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? JobStatus,
    [property: JsonPropertyName("jobStartedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? JobStartedAtUtc,
    [property: JsonPropertyName("backupStartedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? BackupStartedAtUtc,
    [property: JsonPropertyName("snapshotAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? SnapshotAtUtc,
    [property: JsonPropertyName("backupSizeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? BackupSizeBytes,
    [property: JsonPropertyName("backupDurationSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? BackupDurationSeconds,
    [property: JsonPropertyName("restoreDurationSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? RestoreDurationSeconds,
    [property: JsonPropertyName("externalProbes")] ExternalProbeSummary? ExternalProbes);

public sealed record ExternalProbeSummary(DateTimeOffset MeasuredAtUtc, int Completed, int HealthSuccess,
    int ReadySuccess, bool HealthOk, bool ReadyOk, bool Stale);
