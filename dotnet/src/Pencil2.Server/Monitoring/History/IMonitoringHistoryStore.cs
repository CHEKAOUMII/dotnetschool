namespace Pencil2.Server.Monitoring;

/// <summary>
/// Storage seam for monitoring history. Implementations must bound every read and
/// must not fabricate points for periods where no sample was taken.
/// </summary>
public interface IMonitoringHistoryStore
{
    Task EnsureSchemaAsync(CancellationToken cancellationToken);

    Task<MonitoringHistoryPoint?> LatestPointAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Persists one sampled point together with the transition events it caused,
    /// atomically: either the whole sample is stored or none of it is.
    /// </summary>
    Task AppendSampleAsync(
        MonitoringHistoryPoint point,
        IReadOnlyList<MonitoringHistoryEvent> transitions,
        CancellationToken cancellationToken);

    Task<MonitoringHistory> ReadAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int maxPoints,
        int maxEvents,
        CancellationToken cancellationToken);

    Task PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken);
}
