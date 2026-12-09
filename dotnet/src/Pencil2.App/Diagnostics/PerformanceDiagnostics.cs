// Opt-in, local performance diagnostics (plan Phase 0 / monitoring).
// Default off: every entry point returns immediately and nothing is started,
// recorded, or logged. When enabled before launch, markers are published as
// an EventSource (dotnet-trace), Meter counters (dotnet-counters), and a
// structured Serilog mirror in the normal app log. Only allowlisted technical
// names (startup phases, route ids, view-model type names, outcomes) and
// durations are emitted — never SQL, parameters, row data, or credentials.
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Windows.Threading;
using Serilog;

namespace Pencil2.App.Diagnostics;

/// <summary>
/// Environment-driven switches for the opt-in diagnostics. Read once per
/// process; changing a variable requires a restart. The same variable names
/// are read by the Infrastructure DB interceptors (see README.md here).
/// </summary>
public sealed record PerformanceDiagnosticsOptions(
    bool Enabled,
    double HeartbeatThresholdMs,
    double HeartbeatIntervalMs,
    double SlowSqlMs,
    long MaxRepetitiveEvents)
{
    public const string EnabledVariable = "PENCIL2_PERF";
    public const string HeartbeatThresholdVariable = "PENCIL2_PERF_HEARTBEAT_MS";
    public const string HeartbeatIntervalVariable = "PENCIL2_PERF_HEARTBEAT_INTERVAL_MS";
    public const string SlowSqlVariable = "PENCIL2_PERF_SLOW_SQL_MS";
    public const string MaxEventsVariable = "PENCIL2_PERF_MAX_EVENTS";

    public static PerformanceDiagnosticsOptions FromEnvironment(
        Func<string, string?>? getter = null)
    {
        getter ??= Environment.GetEnvironmentVariable;
        return new(
            Enabled: IsTrue(getter(EnabledVariable)),
            HeartbeatThresholdMs: ParseDouble(
                getter(HeartbeatThresholdVariable), fallback: 100, min: 10, max: 60_000),
            HeartbeatIntervalMs: ParseDouble(
                getter(HeartbeatIntervalVariable), fallback: 20, min: 5, max: 1_000),
            SlowSqlMs: ParseDouble(
                getter(SlowSqlVariable), fallback: 50, min: 1, max: 60_000),
            MaxRepetitiveEvents: ParseLong(
                getter(MaxEventsVariable), fallback: 500, min: 0, max: 100_000));
    }

    private static bool IsTrue(string? value)
    {
        string? trimmed = value?.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
    }

    private static double ParseDouble(string? value, double fallback, double min, double max) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? Math.Clamp(parsed, min, max)
            : fallback;

    private static long ParseLong(string? value, long fallback, long min, long max) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            ? Math.Clamp(parsed, min, max)
            : fallback;
}

/// <summary>
/// Discoverable marker provider: <c>dotnet-trace collect --providers Pencil2-Performance</c>.
/// </summary>
[EventSource(Name = "Pencil2-Performance")]
public sealed class PerformanceEventSource : EventSource
{
    public static PerformanceEventSource Instance { get; } = new();

    [Event(1, Level = EventLevel.Informational)]
    public void StartupPhase(string phase, double sinceOriginMs, long sequence, double processUptimeMs)
    {
        ArgumentNullException.ThrowIfNull(phase);
        WriteEvent(1, phase, sinceOriginMs, sequence, processUptimeMs);
    }

    [Event(2, Level = EventLevel.Informational)]
    public void NavigationRequested(string pageId, string source, double sinceOriginMs, long sequence)
    {
        ArgumentNullException.ThrowIfNull(pageId);
        ArgumentNullException.ThrowIfNull(source);
        WriteEvent(2, pageId, source, sinceOriginMs, sequence);
    }

    [Event(3, Level = EventLevel.Informational)]
    public void PageActivationCompleted(
        string pageId,
        string pageType,
        string outcome,
        double durationMs,
        double innerDurationMs,
        double sinceOriginMs,
        long sequence)
    {
        ArgumentNullException.ThrowIfNull(pageId);
        ArgumentNullException.ThrowIfNull(pageType);
        ArgumentNullException.ThrowIfNull(outcome);
        WriteEvent(3, pageId, pageType, outcome, durationMs, innerDurationMs, sinceOriginMs, sequence);
    }

    [Event(4, Level = EventLevel.Informational)]
    public void ViewTurnCompleted(string pageId, double sinceRequestMs, double sinceOriginMs)
    {
        ArgumentNullException.ThrowIfNull(pageId);
        WriteEvent(4, pageId, sinceRequestMs, sinceOriginMs);
    }

    [Event(5, Level = EventLevel.Warning)]
    public void HeartbeatLag(double lagMs, double thresholdMs, string stage, long sampleSequence)
    {
        ArgumentNullException.ThrowIfNull(stage);
        WriteEvent(5, lagMs, thresholdMs, stage, sampleSequence);
    }

    [Event(6, Level = EventLevel.Informational)]
    public void HeartbeatSummary(
        long samples,
        long overThreshold,
        double maxLagMs,
        long droppedEvents,
        double durationMs)
    {
        WriteEvent(6, samples, overThreshold, maxLagMs, droppedEvents, durationMs);
    }
}

/// <summary>
/// Static facade used by App/Shell instrumentation. Every method is a no-op
/// when disabled and swallows its own failures: diagnostics must never break
/// startup, navigation, or the UI thread.
/// </summary>
public static class PerformanceMarkers
{
    private static readonly PerformanceDiagnosticsOptions s_options =
        PerformanceDiagnosticsOptions.FromEnvironment();
    private static readonly Meter s_meter = new("Pencil2.Performance");
    private static readonly Histogram<double> s_startupPhaseMs =
        s_meter.CreateHistogram<double>("pencil2.perf.startup_phase_ms", unit: "ms");
    private static readonly Histogram<double> s_pageActivationMs =
        s_meter.CreateHistogram<double>("pencil2.perf.page_activation_ms", unit: "ms");
    private static readonly Histogram<double> s_viewTurnMs =
        s_meter.CreateHistogram<double>("pencil2.perf.navigation_view_turn_ms", unit: "ms");
    private static readonly Histogram<double> s_heartbeatLagMs =
        s_meter.CreateHistogram<double>("pencil2.perf.heartbeat_lag_ms", unit: "ms");
    private static readonly Counter<long> s_heartbeatSamples =
        s_meter.CreateCounter<long>("pencil2.perf.heartbeat.samples");
    private static readonly Counter<long> s_heartbeatOverThreshold =
        s_meter.CreateCounter<long>("pencil2.perf.heartbeat.over_threshold");
    private static readonly Counter<long> s_eventsDropped =
        s_meter.CreateCounter<long>("pencil2.perf.events_dropped");

    private static readonly HashSet<string> s_startupPhases = new(StringComparer.Ordinal)
    {
        "onstartup_entry",
        "host_created",
        "session_ready",
        "shell_shown",
        "switchers_loaded",
        "shell_ready",
        "startup_failed",
        "app_exit",
    };

    private static readonly Process s_process = Process.GetCurrentProcess();

    private static volatile string s_stage = "none";
    private static long s_originTimestamp;
    private static long s_sequence;
    private static long s_failed;
    private static long s_heartbeatStarted;
    private static long s_shutdown;
    private static UiHeartbeatMonitor? s_heartbeat;

    public static bool Enabled =>
        s_options.Enabled && Volatile.Read(ref s_failed) == 0;

    public static PerformanceDiagnosticsOptions Options => s_options;

    /// <summary>Current heartbeat stage label (a route id or "none").</summary>
    public static string CurrentStage => s_stage;

    /// <summary>Monotonic timestamp for caller-measured spans; 0 when disabled.</summary>
    public static long GetTimestamp() => Enabled ? Stopwatch.GetTimestamp() : 0;

    public static void SetStage(string? stage)
    {
        if (Enabled)
        {
            s_stage = SafeTechnicalName(stage, "none");
        }
    }

    /// <summary>
    /// Sets the measurement origin, emits <c>onstartup_entry</c>, and starts the
    /// bounded UI heartbeat. Called once from <c>App.OnStartup</c> after the
    /// bootstrap logger exists; a no-op when disabled.
    /// </summary>
    public static void Begin(Dispatcher? dispatcher = null)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            EnsureOrigin();
            StartupPhase("onstartup_entry");
            if (dispatcher is not null
                && Interlocked.Exchange(ref s_heartbeatStarted, 1) == 0)
            {
                s_heartbeat = new UiHeartbeatMonitor(
                    dispatcher,
                    s_options,
                    OnHeartbeatSample,
                    OnHeartbeatSummary);
            }
        }
        catch (Exception)
        {
            Disable();
        }
    }

    /// <summary>
    /// Stops the heartbeat (emitting its summary) and marks app exit. A no-op
    /// when disabled, never begun, or already shut down.
    /// </summary>
    public static void Shutdown()
    {
        if (!Enabled || Volatile.Read(ref s_originTimestamp) == 0
            || Interlocked.Exchange(ref s_shutdown, 1) != 0)
        {
            return;
        }

        try
        {
            s_heartbeat?.Dispose();
            s_heartbeat = null;
            StartupPhase("app_exit");
        }
        catch (Exception)
        {
            Disable();
        }
    }

    public static void StartupPhase(string phase)
    {
        if (!Enabled || !s_startupPhases.Contains(phase))
        {
            return;
        }

        try
        {
            EnsureOrigin();
            long now = Stopwatch.GetTimestamp();
            double sinceOriginMs = ElapsedMs(s_originTimestamp, now);
            long sequence = Interlocked.Increment(ref s_sequence);
            double uptimeMs = ProcessUptimeMs();
            PerformanceEventSource.Instance.StartupPhase(phase, sinceOriginMs, sequence, uptimeMs);
            s_startupPhaseMs.Record(sinceOriginMs, new TagList { { "phase", phase } });
            Log.Information(
                "Pencil2Perf StartupPhase Phase={PerfPhase} SinceOriginMs={SinceOriginMs} Sequence={Sequence} ProcessUptimeMs={ProcessUptimeMs}",
                phase, sinceOriginMs, sequence, uptimeMs);
        }
        catch (Exception)
        {
            Disable();
        }
    }

    /// <returns>The request timestamp (for <see cref="ViewTurnCompleted"/>), or 0.</returns>
    public static long NavigationRequested(string? pageId, string source)
    {
        if (!Enabled)
        {
            return 0;
        }

        try
        {
            EnsureOrigin();
            long now = Stopwatch.GetTimestamp();
            string safePageId = SafeTechnicalName(pageId, "none");
            string safeSource = string.Equals(source, "home", StringComparison.Ordinal)
                ? "home"
                : "navigate";
            long sequence = Interlocked.Increment(ref s_sequence);
            double sinceOriginMs = ElapsedMs(s_originTimestamp, now);
            PerformanceEventSource.Instance.NavigationRequested(
                safePageId, safeSource, sinceOriginMs, sequence);
            Log.Information(
                "Pencil2Perf NavigationRequested PageId={PageId} Source={Source} SinceOriginMs={SinceOriginMs} Sequence={Sequence}",
                safePageId, safeSource, sinceOriginMs, sequence);
            return now;
        }
        catch (Exception)
        {
            Disable();
            return 0;
        }
    }

    public static void ViewTurnCompleted(string? pageId, long requestedAtTimestamp)
    {
        if (!Enabled || requestedAtTimestamp <= 0)
        {
            return;
        }

        try
        {
            EnsureOrigin();
            long now = Stopwatch.GetTimestamp();
            double sinceRequestMs = ElapsedMs(requestedAtTimestamp, now);
            double sinceOriginMs = ElapsedMs(s_originTimestamp, now);
            string safePageId = SafeTechnicalName(pageId, "none");
            PerformanceEventSource.Instance.ViewTurnCompleted(
                safePageId, sinceRequestMs, sinceOriginMs);
            s_viewTurnMs.Record(sinceRequestMs, new TagList { { "page_id", safePageId } });
            Log.Information(
                "Pencil2Perf ViewTurnCompleted PageId={PageId} SinceRequestMs={SinceRequestMs} SinceOriginMs={SinceOriginMs}",
                safePageId, sinceRequestMs, sinceOriginMs);
        }
        catch (Exception)
        {
            Disable();
        }
    }

    /// <summary>
    /// Records the end of the shell's shared <c>ActivateAsync</c> call. This is
    /// an activation trace, not a first-useful-action or render measurement:
    /// it includes the shared database-gate wait and excludes view layout.
    /// Durations are -1 when the caller supplied no timestamp (disabled path).
    /// </summary>
    public static void ActivationCompleted(
        string? pageId,
        string? pageType,
        string outcome,
        long startedAtTimestamp,
        long innerStartedAtTimestamp)
    {
        if (!Enabled)
        {
            return;
        }

        try
        {
            EnsureOrigin();
            long now = Stopwatch.GetTimestamp();
            string safePageId = SafeTechnicalName(pageId, "none");
            string safePageType = SafeTechnicalName(pageType, "unknown");
            string safeOutcome = outcome switch
            {
                "completed" or "cancelled" or "failed" => outcome,
                _ => "unknown",
            };
            double durationMs = startedAtTimestamp > 0
                ? ElapsedMs(startedAtTimestamp, now)
                : -1;
            double innerDurationMs = innerStartedAtTimestamp > 0
                ? ElapsedMs(innerStartedAtTimestamp, now)
                : -1;
            double sinceOriginMs = ElapsedMs(s_originTimestamp, now);
            long sequence = Interlocked.Increment(ref s_sequence);
            PerformanceEventSource.Instance.PageActivationCompleted(
                safePageId, safePageType, safeOutcome, durationMs, innerDurationMs, sinceOriginMs, sequence);
            if (durationMs >= 0)
            {
                s_pageActivationMs.Record(
                    durationMs,
                    new TagList
                    {
                        { "page_id", safePageId },
                        { "page_type", safePageType },
                        { "outcome", safeOutcome },
                    });
            }

            Log.Information(
                "Pencil2Perf PageActivationCompleted PageId={PageId} PageType={PageType} Outcome={Outcome} DurationMs={DurationMs} InnerDurationMs={InnerDurationMs} SinceOriginMs={SinceOriginMs} Sequence={Sequence}",
                safePageId, safePageType, safeOutcome, durationMs, innerDurationMs, sinceOriginMs, sequence);
        }
        catch (Exception)
        {
            Disable();
        }
    }

    private static void OnHeartbeatSample(double lagMs, string stage, long sampleSequence, bool emitEvent)
    {
        try
        {
            s_heartbeatSamples.Add(1);
            bool overThreshold = lagMs > s_options.HeartbeatThresholdMs;
            if (overThreshold)
            {
                s_heartbeatOverThreshold.Add(1);
                s_heartbeatLagMs.Record(lagMs, new TagList { { "stage", stage } });
            }

            if (!emitEvent)
            {
                if (overThreshold)
                {
                    s_eventsDropped.Add(1, new TagList { { "category", "heartbeat_lag" } });
                }

                return;
            }

            PerformanceEventSource.Instance.HeartbeatLag(
                lagMs, s_options.HeartbeatThresholdMs, stage, sampleSequence);
            Log.Warning(
                "Pencil2Perf HeartbeatLag LagMs={LagMs} ThresholdMs={ThresholdMs} Stage={Stage} SampleSequence={SampleSequence}",
                lagMs, s_options.HeartbeatThresholdMs, stage, sampleSequence);
        }
        catch (Exception)
        {
            Disable();
        }
    }

    private static void OnHeartbeatSummary(HeartbeatSummaryData summary)
    {
        try
        {
            PerformanceEventSource.Instance.HeartbeatSummary(
                summary.Samples,
                summary.OverThreshold,
                summary.MaxLagMs,
                summary.DroppedEvents,
                summary.DurationMs);
            Log.Information(
                "Pencil2Perf HeartbeatSummary Samples={Samples} OverThreshold={OverThreshold} MaxLagMs={MaxLagMs} DroppedEvents={DroppedEvents} DurationMs={DurationMs}",
                summary.Samples, summary.OverThreshold, summary.MaxLagMs, summary.DroppedEvents, summary.DurationMs);
        }
        catch (Exception)
        {
            Disable();
        }
    }

    private static void EnsureOrigin() =>
        _ = Interlocked.CompareExchange(ref s_originTimestamp, Stopwatch.GetTimestamp(), 0);

    private static double ElapsedMs(long fromTimestamp, long toTimestamp) =>
        (toTimestamp - fromTimestamp) * 1000.0 / Stopwatch.Frequency;

    private static double ProcessUptimeMs()
    {
        try
        {
            return (DateTime.UtcNow - s_process.StartTime.ToUniversalTime()).TotalMilliseconds;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static string SafeTechnicalName(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        string trimmed = value.Trim();
        // Route ids and type names are technical tokens; anything with
        // whitespace or control characters is collapsed to the fallback so a
        // stray caller value can never inject free text into the markers.
        foreach (char c in trimmed)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                return fallback;
            }
        }

        return trimmed.Length <= 128 ? trimmed : fallback;
    }

    private static void Disable() => Interlocked.Exchange(ref s_failed, 1);
}
