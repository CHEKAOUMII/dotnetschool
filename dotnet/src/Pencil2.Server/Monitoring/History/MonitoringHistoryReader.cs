using System.Data.Common;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Distinguishes an empty window from an unavailable or disabled history store.
/// Caller cancellation propagates independently of the store deadline.
/// </summary>
public sealed class MonitoringHistoryReader(
    IMonitoringHistoryStore store,
    MonitoringHistoryOptions options,
    TimeProvider clock,
    ILogger<MonitoringHistoryReader>? logger = null)
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(15);

    private static readonly Action<ILogger, string, Exception?> LogFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "HistoryReadFailed"),
            "Monitoring history read unavailable ({ErrorType}).");

    public async Task<MonitoringHistoryReadResult> ReadAsync(int minutes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.Enabled)
        {
            return MonitoringHistoryReadResult.DisabledResult;
        }

        if (!options.IsUsable)
        {
            return Unavailable(nameof(InvalidOperationException));
        }

        int windowMinutes = minutes <= 0
            ? MonitoringHistoryOptions.DefaultMaxWindowMinutes
            : Math.Min(minutes, MonitoringHistoryOptions.MaxWindowMinutes);
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
        DateTimeOffset from = now.AddMinutes(-windowMinutes);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ReadTimeout);
            MonitoringHistory history = await store.ReadAsync(
                from, now, options.MaxPoints, options.MaxEvents, timeout.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return MonitoringHistoryReadResult.FromHistory(Bound(history));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or OperationCanceledException
            or InvalidOperationException or ArgumentException or FormatException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Unavailable(ex.GetType().Name);
        }
    }

    private MonitoringHistoryReadResult Unavailable(string errorType)
    {
        // Connection details may be embedded in the exception text.
        if (logger is not null)
        {
            LogFailure(logger, errorType, null);
        }

        return MonitoringHistoryReadResult.UnavailableResult(errorType);
    }

    private MonitoringHistory Bound(MonitoringHistory history)
    {
        IReadOnlyList<MonitoringHistoryPoint> points = history.Points;
        if (points.Count > options.MaxPoints)
        {
            points = points.Skip(points.Count - options.MaxPoints).ToList();
        }

        IReadOnlyList<MonitoringHistoryEvent> events = history.Events;
        if (events.Count > options.MaxEvents)
        {
            events = events.Skip(events.Count - options.MaxEvents).ToList();
        }

        return ReferenceEquals(points, history.Points) && ReferenceEquals(events, history.Events)
            ? history
            : new MonitoringHistory(points, events);
    }
}
