using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Pencil2.Server.Monitoring;

/// <summary>Attributes EF Core command durations to completed HTTP requests in a 60-minute ring.
/// Concurrent commands can overlap, so their sum may exceed HTTP time. Raw ADO.NET and
/// background work without a request context are outside the measurement.</summary>
public sealed class RequestDbMetrics : IDisposable
{
    private const int WindowLengthMinutes = 60;

    private const string EfListenerName = "Microsoft.EntityFrameworkCore";
    private const string CommandExecutedEventName = "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuted";
    private const string CommandErrorEventName = "Microsoft.EntityFrameworkCore.Database.Command.CommandError";
    private const string PostgreSqlProviderMarker = "Npgsql.EntityFrameworkCore.PostgreSQL";

    private readonly Lock _gate = new();
    private readonly Lock _listenerGate = new();
    private readonly TimeProvider _clock;
    private readonly MinuteBucket[] _minutes;
    private readonly AsyncLocal<RequestTracker?> _currentTracker = new();
    private readonly HashSet<DiagnosticListener> _subscribedListeners = new();
    private readonly List<IDisposable> _efSubscriptions = [];
    private readonly IDisposable _allListenersSubscription;
    private volatile bool _disposed;

    /// <summary>
    /// Creates the collector and subscribes to EF Core's diagnostics listener. The optional
    /// <see cref="TimeProvider"/> exists for deterministic testing and dependency injection;
    /// when DI supplies one it is shared with the rest of the monitoring components,
    /// otherwise <see cref="TimeProvider.System"/> is used.
    /// </summary>
    public RequestDbMetrics(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _minutes = new MinuteBucket[WindowLengthMinutes];
        for (int i = 0; i < _minutes.Length; i++)
        {
            _minutes[i] = new MinuteBucket();
        }

        // Subscribing to AllListeners also delivers listeners EF Core created earlier.
        _allListenersSubscription = DiagnosticListener.AllListeners.Subscribe(new AllListenersObserver(this));
    }

    /// <summary>
    /// Observes one request: installs a fresh per-request command tracker on the current
    /// async flow, invokes <paramref name="next"/> exactly once, records the completed
    /// request (HTTP elapsed plus the PostgreSQL command time attributed to it) and
    /// rethrows any downstream exception unchanged. Excluded paths (probes, the monitoring
    /// console, non-API routes) pass straight through with no tracker installed, so their
    /// database work is never attributed.
    /// </summary>
    [SuppressMessage("Reliability", "CA1031:Do not catch general exception types",
        Justification = "Performance telemetry is fail-open: a bookkeeping failure must never fail the observed request; downstream exceptions themselves are rethrown unchanged.")]
    public async Task ObserveAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        int moduleIndex = MonitoringPerformance.ClassifyRequest(context);
        if (moduleIndex < 0)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        long startedTimestamp = _clock.GetTimestamp();
        var tracker = new RequestTracker();
        RequestTracker? previousTracker = _currentTracker.Value;
        _currentTracker.Value = tracker;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        finally
        {
            // Restore first so no later work on this flow can be attributed to the
            // completed request; a nested observer resumes its own tracker here.
            _currentTracker.Value = previousTracker;
            try
            {
                long elapsedTicks = _clock.GetElapsedTime(startedTimestamp, _clock.GetTimestamp()).Ticks;
                (long commands, long dbTicks) = tracker.Snapshot();
                RecordCompletion(moduleIndex, elapsedTicks, commands, dbTicks);
            }
            catch (Exception)
            {
                // Fail-open by design: telemetry must never break the observed request.
            }
        }
    }

    /// <summary>Returns a consistent snapshot of the current rolling 60-minute window.</summary>
    public RequestDbSnapshot Read()
    {
        long currentMinute = _clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerMinute;
        long windowStartMinute = currentMinute - (WindowLengthMinutes - 1);

        long[] moduleRequestCounts = new long[MonitoringPerformance.Modules.Length];
        long[] moduleCommandCounts = new long[MonitoringPerformance.Modules.Length];
        long[] moduleDbTicks = new long[MonitoringPerformance.Modules.Length];
        long[] moduleRequestTicks = new long[MonitoringPerformance.Modules.Length];

        lock (_gate)
        {
            foreach (MinuteBucket slot in _minutes)
            {
                if (slot.MinuteKey < windowStartMinute || slot.MinuteKey > currentMinute)
                {
                    continue;
                }

                for (int moduleIndex = 0; moduleIndex < MonitoringPerformance.Modules.Length; moduleIndex++)
                {
                    ModuleBucket module = slot.Modules[moduleIndex];
                    if (module.RequestCount == 0)
                    {
                        continue;
                    }

                    moduleRequestCounts[moduleIndex] += module.RequestCount;
                    moduleCommandCounts[moduleIndex] += module.CommandCount;
                    moduleDbTicks[moduleIndex] += module.DbTicks;
                    moduleRequestTicks[moduleIndex] += module.SumTicks;
                }
            }
        }

        var modules = new List<RequestDbModuleSnapshot>();
        for (int moduleIndex = 0; moduleIndex < MonitoringPerformance.Modules.Length; moduleIndex++)
        {
            if (moduleRequestCounts[moduleIndex] == 0)
            {
                continue;
            }

            modules.Add(new RequestDbModuleSnapshot(
                MonitoringPerformance.Modules[moduleIndex],
                moduleRequestCounts[moduleIndex],
                moduleCommandCounts[moduleIndex],
                TicksToMs(moduleDbTicks[moduleIndex]),
                TicksToMs(moduleRequestTicks[moduleIndex])));
        }

        return new RequestDbSnapshot(WindowLengthMinutes, modules);
    }

    /// <summary>
    /// Stops the EF diagnostics subscriptions. Afterwards no command is attributed any
    /// more; <see cref="ObserveAsync"/>/<see cref="Read"/> keep working so a host shutting
    /// down never faults on a late call.
    /// </summary>
    public void Dispose()
    {
        lock (_listenerGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _allListenersSubscription.Dispose();
            foreach (IDisposable subscription in _efSubscriptions)
            {
                subscription.Dispose();
            }

            _efSubscriptions.Clear();
            _subscribedListeners.Clear();
        }
    }

    /// <summary>
    /// Attributes one executed EF Core command to the request active on the current async
    /// flow (if any). This is the single entry point the diagnostics handler funnels into
    /// after extracting duration and provider name; it is internal so tests can drive the
    /// exact production path without a database.
    /// </summary>
    internal void RecordCommandExecuted(TimeSpan duration, string? providerName)
    {
        if (_disposed || duration < TimeSpan.Zero)
        {
            return;
        }

        if (providerName != PostgreSqlProviderMarker)
        {
            return;
        }

        if (_currentTracker.Value is not { } tracker)
        {
            return;
        }

        tracker.AddCommand(duration.Ticks);
    }

    [SuppressMessage("Reliability", "CA1031:Do not catch general exception types",
        Justification = "Diagnostics handling is fail-open: a bookkeeping failure must never fault the EF Core operation that raised the event.")]
    private void OnEfCommandEvent(KeyValuePair<string, object?> entry)
    {
        try
        {
            if (_disposed)
            {
                return;
            }

            if (entry.Key != CommandExecutedEventName && entry.Key != CommandErrorEventName)
            {
                return;
            }

            if (_currentTracker.Value is not null && entry.Value is CommandEndEventData command)
            {
                RecordCommandExecuted(command.Duration, command.Context?.Database.ProviderName);
            }
        }
        catch (Exception)
        {
            // Fail-open by design: diagnostics must never fault a database operation.
        }
    }

    private void SubscribeToEfListener(DiagnosticListener listener)
    {
        lock (_listenerGate)
        {
            if (_disposed || !_subscribedListeners.Add(listener))
            {
                return;
            }

            IDisposable subscription = listener.Subscribe(
                new EfObserver(this),
                static name => name == CommandExecutedEventName || name == CommandErrorEventName);
            _efSubscriptions.Add(subscription);
        }
    }

    private static double TicksToMs(long ticks) => ticks / (double)TimeSpan.TicksPerMillisecond;

    private void RecordCompletion(int moduleIndex, long requestTicks, long commands, long dbTicks)
    {
        if (requestTicks < 0)
        {
            // A non-monotonic clock must not produce negative durations.
            requestTicks = 0;
        }

        if (commands < 0)
        {
            commands = 0;
        }

        if (dbTicks < 0)
        {
            dbTicks = 0;
        }

        long minuteKey = _clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerMinute;

        lock (_gate)
        {
            int slotIndex = (int)(((minuteKey % WindowLengthMinutes) + WindowLengthMinutes) % WindowLengthMinutes);
            MinuteBucket slot = _minutes[slotIndex];
            if (slot.MinuteKey != minuteKey)
            {
                slot.Reset(minuteKey);
            }

            ModuleBucket module = slot.Modules[moduleIndex];
            module.RequestCount++;
            module.CommandCount += commands;
            module.DbTicks += dbTicks;
            module.SumTicks += requestTicks;
        }
    }

    /// <summary>Per-request command accumulator; mutated from possibly parallel command events.</summary>
    private sealed class RequestTracker
    {
        private long _commands;
        private long _dbTicks;

        public void AddCommand(long dbTicks)
        {
            Interlocked.Increment(ref _commands);
            Interlocked.Add(ref _dbTicks, dbTicks);
        }

        public (long Commands, long DbTicks) Snapshot() =>
            (Interlocked.Read(ref _commands), Interlocked.Read(ref _dbTicks));
    }

    private sealed class AllListenersObserver(RequestDbMetrics metrics) : IObserver<DiagnosticListener>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(DiagnosticListener value)
        {
            if (string.Equals(value.Name, EfListenerName, StringComparison.Ordinal))
            {
                metrics.SubscribeToEfListener(value);
            }
        }
    }

    private sealed class EfObserver(RequestDbMetrics metrics) : IObserver<KeyValuePair<string, object?>>
    {
        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void OnNext(KeyValuePair<string, object?> value) => metrics.OnEfCommandEvent(value);
    }

    private sealed class MinuteBucket
    {
        public long MinuteKey { get; private set; } = long.MinValue;

        public ModuleBucket[] Modules { get; } = CreateModuleBuckets();

        public void Reset(long minuteKey)
        {
            MinuteKey = minuteKey;
            foreach (ModuleBucket module in Modules)
            {
                module.Reset();
            }
        }

        private static ModuleBucket[] CreateModuleBuckets()
        {
            var modules = new ModuleBucket[MonitoringPerformance.Modules.Length];
            for (int i = 0; i < modules.Length; i++)
            {
                modules[i] = new ModuleBucket();
            }

            return modules;
        }
    }

    private sealed class ModuleBucket
    {
        public long RequestCount { get; set; }

        public long CommandCount { get; set; }

        public long DbTicks { get; set; }

        public long SumTicks { get; set; }

        public void Reset()
        {
            RequestCount = 0;
            CommandCount = 0;
            DbTicks = 0;
            SumTicks = 0;
        }
    }
}
