// Bounded UI-thread heartbeat: a background thread posts a callback to the
// WPF dispatcher every HeartbeatIntervalMs, with only one probe outstanding
// at a time (the next is posted after the previous executes); the lag
// between posting and execution measures how long the UI thread was busy,
// and a burst of queued probes can never cascade into a flood of stale lag
// events after a stall. Only aggregates are retained (count / over-threshold
// count / max / dropped), and lag events are capped at MaxRepetitiveEvents,
// so memory and log volume stay bounded for the whole run. Mirrors the
// proven NavPerf StallSampler approach without importing tool code.
using System.Diagnostics;
using System.Windows.Threading;

namespace Pencil2.App.Diagnostics;

/// <summary>Aggregate heartbeat totals emitted once when the monitor stops.</summary>
public sealed record HeartbeatSummaryData(
    long Samples,
    long OverThreshold,
    double MaxLagMs,
    long DroppedEvents,
    double DurationMs);

/// <summary>
/// Pure aggregation/budget logic for heartbeat samples: decides whether an
/// over-threshold lag may emit an event under the repetitive-event cap.
/// </summary>
public sealed class HeartbeatAggregator
{
    private readonly object _gate = new();
    private readonly double _thresholdMs;
    private readonly long _maxEvents;
    private long _samples;
    private long _overThreshold;
    private long _emittedEvents;
    private long _droppedEvents;
    private double _maxLagMs;

    public HeartbeatAggregator(double thresholdMs, long maxEvents)
    {
        _thresholdMs = thresholdMs >= 0 ? thresholdMs : 0;
        _maxEvents = maxEvents >= 0 ? maxEvents : 0;
    }

    /// <returns>True when this lag exceeded the threshold and may emit an event.</returns>
    public bool Record(double lagMs)
    {
        lock (_gate)
        {
            _samples++;
            if (lagMs > _maxLagMs)
            {
                _maxLagMs = lagMs;
            }

            if (lagMs <= _thresholdMs)
            {
                return false;
            }

            _overThreshold++;
            if (_emittedEvents < _maxEvents)
            {
                _emittedEvents++;
                return true;
            }

            _droppedEvents++;
            return false;
        }
    }

    public long Samples
    {
        get { lock (_gate) { return _samples; } }
    }

    public long OverThreshold
    {
        get { lock (_gate) { return _overThreshold; } }
    }

    public long DroppedEvents
    {
        get { lock (_gate) { return _droppedEvents; } }
    }

    public double MaxLagMs
    {
        get { lock (_gate) { return _maxLagMs; } }
    }

    public HeartbeatSummaryData Snapshot(double durationMs)
    {
        lock (_gate)
        {
            return new HeartbeatSummaryData(
                _samples, _overThreshold, _maxLagMs, _droppedEvents, durationMs);
        }
    }
}

/// <summary>
/// Posts heartbeat callbacks to a dispatcher from a background thread while
/// running. Constructing it starts the thread; <see cref="Dispose"/> stops it
/// and emits exactly one summary. Intended to be created only when the
/// opt-in diagnostics are enabled.
/// </summary>
public sealed class UiHeartbeatMonitor : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly PerformanceDiagnosticsOptions _options;
    private readonly Action<double, string, long, bool> _onSample;
    private readonly Action<HeartbeatSummaryData> _onSummary;
    private readonly HeartbeatAggregator _aggregator;
    private readonly Thread _thread;
    private volatile bool _stopped;
    private readonly object _callbackGate = new();
    private readonly long _startedAt;
    private long _sampleSequence;
    private bool _callbackCompleted;
    private int _disposed;
    private int _summaryEmitted;

    public UiHeartbeatMonitor(
        Dispatcher dispatcher,
        PerformanceDiagnosticsOptions options,
        Action<double, string, long, bool> onSample,
        Action<HeartbeatSummaryData> onSummary)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onSample);
        ArgumentNullException.ThrowIfNull(onSummary);
        _dispatcher = dispatcher;
        _options = options;
        _onSample = onSample;
        _onSummary = onSummary;
        _aggregator = new HeartbeatAggregator(
            options.HeartbeatThresholdMs, options.MaxRepetitiveEvents);
        _startedAt = Stopwatch.GetTimestamp();
        _thread = new Thread(Loop)
        {
            IsBackground = true,
            Name = "Pencil2-UiHeartbeat",
        };
        _thread.Start();
    }

    public HeartbeatAggregator Aggregator => _aggregator;

    private void Loop()
    {
        while (!_stopped)
        {
            try
            {
                Thread.Sleep((int)_options.HeartbeatIntervalMs);
            }
            catch (ThreadInterruptedException)
            {
                return;
            }

            if (_stopped)
            {
                return;
            }

            lock (_callbackGate)
            {
                _callbackCompleted = false;
            }

            long postedAt = Stopwatch.GetTimestamp();
            string stage = PerformanceMarkers.CurrentStage;
            long sequence = Interlocked.Increment(ref _sampleSequence);
            try
            {
                _dispatcher.BeginInvoke(
                    DispatcherPriority.Input,
                    new Action(() => Record(postedAt, stage, sequence)));
            }
            catch (Exception ex) when (ex is InvalidOperationException
                or TaskCanceledException
                or ObjectDisposedException)
            {
                // Dispatcher is shutting down; nothing left to measure.
                return;
            }

            // Wait for this single probe before posting the next, in bounded
            // waits so Dispose can stop the loop promptly during a long stall.
            lock (_callbackGate)
            {
                while (!_callbackCompleted && !_stopped)
                {
                    Monitor.Wait(_callbackGate, 200);
                }
            }
        }
    }

    private void Record(long postedAt, string stage, long sequence)
    {
        try
        {
            if (_stopped)
            {
                return;
            }

            double lagMs = (Stopwatch.GetTimestamp() - postedAt) * 1000.0 / Stopwatch.Frequency;
            bool emitEvent = _aggregator.Record(lagMs);
            _onSample(lagMs, stage, sequence, emitEvent);
        }
        catch (Exception)
        {
            // The callback runs on the UI thread: diagnostics must never
            // fault it. PerformanceMarkers already swallows internally;
            // this guards any other sink.
        }
        finally
        {
            lock (_callbackGate)
            {
                _callbackCompleted = true;
                Monitor.PulseAll(_callbackGate);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stopped = true;
        lock (_callbackGate)
        {
            Monitor.PulseAll(_callbackGate);
        }

        _thread.Join(1_000);

        if (Interlocked.Exchange(ref _summaryEmitted, 1) == 0)
        {
            double durationMs =
                (Stopwatch.GetTimestamp() - _startedAt) * 1000.0 / Stopwatch.Frequency;
            try
            {
                _onSummary(_aggregator.Snapshot(durationMs));
            }
            catch (Exception)
            {
                // Summary emission must never fault shutdown.
            }
        }

    }
}
