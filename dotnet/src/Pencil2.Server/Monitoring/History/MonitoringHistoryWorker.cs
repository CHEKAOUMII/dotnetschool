namespace Pencil2.Server.Monitoring;

/// <summary>
/// Background sampler: periodically reads <see cref="MonitoringMetrics"/> and
/// appends the aggregate point (plus any transition events) to the dedicated
/// monitoring store, even when nobody has the dashboard open. Opt-in only:
/// when history is not usable the service exits immediately. Every failure is
/// swallowed after the next-cycle retry so sampling can never affect the app.
/// </summary>
public sealed class MonitoringHistoryWorker(
    MonitoringMetrics metrics,
    IMonitoringHistoryStore store,
    MonitoringHistoryOptions options,
    TimeProvider clock,
    ILogger<MonitoringHistoryWorker>? logger = null,
    MonitoringDetailsReader? detailsReader = null,
    MonitoringPerformance? performance = null) : BackgroundService
{
    private readonly MonitoringNetworkRates _networkRates = new();

    private static readonly TimeSpan SampleTimeout = TimeSpan.FromSeconds(15);
    private static readonly Action<ILogger, string, Exception?> LogFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "HistorySamplingFailed"),
            "Monitoring history sampling failed ({ErrorType}). Retrying next cycle.");

    private MonitoringHistoryPoint? _previous;
    private bool _schemaReady;
    private long _cycles;

    /// <summary>Takes one sample now. Used by the loop and by tests; failures propagate to the caller.</summary>
    public async Task<MonitoringHistoryPoint> SampleOnceAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SampleTimeout);
        MonitoringSnapshot snapshot = await metrics.ReadAsync(timeout.Token).ConfigureAwait(false);

        // Detail sources are independent: any one failing leaves its fields
        // null and never discards the core point sampled above.
        MonitoringDetails? details = null;
        if (detailsReader is not null)
        {
            try
            {
                using var detailTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                detailTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                details = await detailsReader.ReadHistoryResourcesAsync(detailTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                details = null;
            }
        }

        MonitoringPerformanceSnapshot? performanceSnapshot = null;
        try
        {
            performanceSnapshot = performance?.Read();
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            performanceSnapshot = null;
        }

        (double? networkReceive, double? networkSend) = _networkRates.Read();

        var point = new MonitoringHistoryPoint(
            snapshot.MeasuredAtUtc.ToUniversalTime(),
            snapshot.ServiceAvailable,
            snapshot.DatabaseReady,
            snapshot.ResponseMs,
            snapshot.StorageUsedPercent,
            snapshot.ErrorCount,
            snapshot.StartedAtUtc.ToUniversalTime())
        {
            CpuPercent = details?.CpuPercent,
            MemoryUsedBytes = details?.MemoryUsedBytes,
            MemoryLimitBytes = details?.MemoryLimitBytes,
            DbSizeBytes = details?.DbSizeBytes,
            DbConnections = details?.DbConnections,
            DbActive = details?.DbActive,
            DbWaiting = details?.DbWaiting,
            DbBlocked = details?.DbBlocked,
            DiskFreeBytes = details?.DiskFreeBytes,
            DiskTotalBytes = details?.DiskTotalBytes,
            NetworkReceiveBytesPerSecond = networkReceive,
            NetworkSendBytesPerSecond = networkSend,
            HttpRequestCount = performanceSnapshot?.RequestCount,
            HttpErrorCount = performanceSnapshot?.ErrorCount,
            HttpP95Ms = performanceSnapshot?.P95Ms,
            HttpMeanMs = performanceSnapshot?.MeanMs,
            OfficeConnections = performanceSnapshot?.OfficeConnections
        };

        IReadOnlyList<MonitoringHistoryEvent> transitions =
            MonitoringHistoryEventRules.Transitions(_previous, point);
        // One atomic append: the point and its transition events commit together
        // or not at all, so _previous only advances past a fully stored sample.
        await store.AppendSampleAsync(point, transitions, timeout.Token).ConfigureAwait(false);

        _previous = point;
        return point;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IsUsable)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!_schemaReady)
                {
                    await store.EnsureSchemaAsync(stoppingToken).ConfigureAwait(false);
                    // A lost commit acknowledgement can leave the database ahead of the local baseline.
                    _previous = await store.LatestPointAsync(clock.GetUtcNow(), stoppingToken).ConfigureAwait(false);
                    _schemaReady = true;
                }

                await SampleOnceAsync(stoppingToken).ConfigureAwait(false);
                _cycles++;
                if (_cycles == 1 || _cycles % 60 == 0)
                {
                    DateTimeOffset cutoff = clock.GetUtcNow().ToUniversalTime().Add(-options.Retention);
                    await store.PurgeOlderThanAsync(cutoff, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Never log the exception message: store errors may embed
                // connection details. The type name is safe and enough to triage.
                if (logger is not null)
                {
                    LogFailure(logger, ex.GetType().Name, null);
                }
                _schemaReady = false;
            }

            try
            {
                await Task.Delay(options.SampleInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
