using System.Diagnostics.CodeAnalysis;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Thread-safe in-process HTTP performance telemetry over a rolling 60-minute window.
/// Register as a singleton and call <see cref="ObserveAsync"/> from middleware around the
/// rest of the pipeline (it works on either side of the exception handler: a handled 5xx is
/// counted from the final status, an exception escaping <see cref="ObserveAsync"/> is counted
/// as a server error, and the original exception always propagates unchanged).
/// </summary>
/// <remarks>
/// <para>
/// Scope: only <c>/api/v1</c> requests are counted, so the module counts always sum to
/// <see cref="MonitoringPerformanceSnapshot.RequestCount"/>. Health/monitoring probes
/// (<c>/healthz</c>, <c>/readyz</c>, <c>/monitor</c>) and every non-API path are excluded
/// entirely. API paths are classified by fixed literal segment prefixes into the
/// <c>ModuleNames</c> allowlist below (module order in snapshots follows that list); no raw
/// path, query, identifier or other request data is ever retained or exposed. Dedicated
/// save modules cover the verified save/correction write flows (absences daily save and
/// historical correction, grade store save/correct, student register/movement/file saves,
/// timetable redistribution save); everything else falls under its unit prefix, with
/// unrecognized future <c>/api/v1</c> routes reported as <c>other</c>.
/// </para>
/// <para>
/// Counts and the duration sum are exact for every completed request in the window (no
/// sampling): requests are attributed to the minute in which they complete, kept in a fixed
/// ring of 60 per-minute buckets (current minute plus the previous 59, so effective retention
/// is 59-60 minutes at minute granularity). Durations themselves are stored only in a fixed
/// histogram (28 buckets, edges in <c>BucketUpperBoundsMs</c> plus an overflow bucket), which
/// bounds memory independently of request volume: at most 60 minutes x (1 total + 20 module
/// histograms). Percentiles use the nearest-rank method (rank = ceil(p*N), epsilon-guarded)
/// over the histogram merged across all window minutes, with linear interpolation inside the
/// selected bucket at position (k-0.5)/m assuming a uniform spread within the bucket; the
/// overflow bucket (&gt;= 60000 ms) reports its 60000 ms lower bound. The mean is computed
/// from the exact tick sum, not from the histogram. An empty window yields null percentiles
/// and mean rather than fabricated zeros.
/// </para>
/// <para>
/// Errors are completed requests whose final status is 5xx, plus requests where downstream
/// code threw a non-timeout exception. Timeouts are requests with final status 408 or 504,
/// an escaped <see cref="TimeoutException"/>, and not ordinary client disconnects; a 504 therefore counts in both
/// totals, every other timeout counts only as a timeout. Recording is fail-open: a failure in
/// the bookkeeping never fails the observed request. Data is in-memory only and resets when
/// the process restarts. Long-lived office WebSockets are counted separately from HTTP durations.
/// </para>
/// </remarks>
public sealed class MonitoringPerformance
{
    private const int WindowLengthMinutes = 60;

    // Keep these indices in the same order as ModuleNames.
    private const int AbsencesModule = 0;
    private const int AbsencesSaveModule = 1;
    private const int GradesModule = 2;
    private const int GradesSaveModule = 3;
    private const int StudentsModule = 4;
    private const int StudentsSaveModule = 5;
    private const int TimetableModule = 6;
    private const int TimetableSaveModule = 7;
    private const int ImportsModule = 8;
    private const int OfficeSyncModule = 9;
    private const int CorrespondenceModule = 10;
    private const int CouncilsModule = 11;
    private const int OrientationModule = 12;
    private const int StaffModule = 13;
    private const int ReportsModule = 14;
    private const int SettingsModule = 15;
    private const int AdminModule = 16;
    private const int AuthModule = 17;
    private const int DraftsModule = 18;
    private const int OtherModule = 19;

    private static readonly string[] ModuleNames = new[]
    {
        "absences", "absences-save", "grades", "grades-save", "students", "students-save",
        "timetable", "timetable-save", "imports", "office-sync", "correspondence", "councils",
        "orientation", "staff", "reports", "settings", "admin", "auth", "drafts", "other"
    };

    // Fixed histogram edges in milliseconds. Bucket i covers [edges[i-1], edges[i]) with an
    // implicit 0 lower bound for bucket 0; durations >= the last edge fall into the overflow bucket.
    private static readonly double[] BucketUpperBoundsMs = new double[]
    {
        1, 2, 3, 5, 7, 10, 15, 20, 30, 50, 75, 100, 150, 200, 300, 500, 750, 1000, 1500,
        2000, 3000, 5000, 7500, 10000, 15000, 30000, 60000
    };

    // Fixed literal-prefix allowlist, most specific first. Every prefix is a real route or
    // route group in Pencil2.Server; matching is by whole path segments, case-insensitive,
    // and only ever against these constants (never against caller-supplied path text).
    private static readonly (string Prefix, int ModuleIndex)[] ClassificationRules =
        new (string Prefix, int ModuleIndex)[]
        {
            // Dedicated save/correction write flows that can surface slow saves and 409 conflicts.
            ("/api/v1/absences/daily-save", AbsencesSaveModule),
            ("/api/v1/absences/daily-save-checked", AbsencesSaveModule),
            ("/api/v1/absences/historical-correct", AbsencesSaveModule),
            ("/api/v1/absences/students/save", AbsencesSaveModule),
            ("/api/v1/grades/store/save", GradesSaveModule),
            ("/api/v1/grades/store/save-many", GradesSaveModule),
            ("/api/v1/grades/store/correct", GradesSaveModule),
            ("/api/v1/grades/store/teacher-correct", GradesSaveModule),
            ("/api/v1/students/register/save", StudentsSaveModule),
            ("/api/v1/students/movements/record", StudentsSaveModule),
            ("/api/v1/students/movements/correct", StudentsSaveModule),
            ("/api/v1/students/status/bulk-update", StudentsSaveModule),
            ("/api/v1/students/files/toggle", StudentsSaveModule),
            ("/api/v1/students/files/bulk", StudentsSaveModule),
            ("/api/v1/students/files/correct", StudentsSaveModule),
            ("/api/v1/student-profile/tabs/save", StudentsSaveModule),
            ("/api/v1/timetable/redistribution/save", TimetableSaveModule),

            // Functional units.
            ("/api/v1/office-realtime", OfficeSyncModule),
            ("/api/v1/imports", ImportsModule),
            ("/api/v1/absences", AbsencesModule),
            ("/api/v1/corrections", AbsencesModule),
            ("/api/v1/grades", GradesModule),
            ("/api/v1/students", StudentsModule),
            ("/api/v1/student-profile", StudentsModule),
            ("/api/v1/roster", StudentsModule),
            ("/api/v1/timetable", TimetableModule),
            ("/api/v1/councils", CouncilsModule),
            ("/api/v1/orientation", OrientationModule),
            ("/api/v1/correspondence", CorrespondenceModule),
            ("/api/v1/staff/daily-report", ReportsModule),
            ("/api/v1/staff", StaffModule),
            ("/api/v1/teachers", StaffModule),
            ("/api/v1/settings", SettingsModule),
            ("/api/v1/calendar", SettingsModule),
            ("/api/v1/admin", AdminModule),
            ("/api/v1/auth", AuthModule),
            ("/api/v1/drafts", DraftsModule),
            ("/api/v1", OtherModule),
        };

    internal static int BucketCount => BucketUpperBoundsMs.Length + 1;

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly MinuteBucket[] _minutes;
    private long _inFlight;
    private long _officeConnections;

    /// <summary>
    /// Creates the collector. The optional <see cref="TimeProvider"/> exists for deterministic
    /// testing and dependency injection; when DI supplies one it is shared with the rest of
    /// the monitoring components, otherwise <see cref="TimeProvider.System"/> is used.
    /// </summary>
    public MonitoringPerformance(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _minutes = new MinuteBucket[WindowLengthMinutes];
        for (int i = 0; i < _minutes.Length; i++)
        {
            _minutes[i] = new MinuteBucket();
        }
    }

    /// <summary>
    /// Observes one request: invokes <paramref name="next"/> exactly once, records the completed
    /// request (duration, error/timeout classification, module) and rethrows any downstream
    /// exception unchanged. Excluded paths (probes and non-API routes) pass straight through.
    /// </summary>
    [SuppressMessage("Reliability", "CA1031:Do not catch general exception types",
        Justification = "Performance telemetry is fail-open: a bookkeeping failure must never fail the observed request; downstream exceptions themselves are rethrown unchanged.")]
    public async Task ObserveAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        int moduleIndex = Classify(context.Request.Path);
        if (moduleIndex < 0)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        // SignalR installs WebSocket middleware inside its endpoint, after this observer.
        // The hub filter counts successful handshakes. Never time the transport lifetime as HTTP.
        if (moduleIndex == OfficeSyncModule &&
            (context.WebSockets.IsWebSocketRequest || HttpMethods.IsConnect(context.Request.Method)
             || string.Equals(context.Request.Headers.Upgrade, "websocket", StringComparison.OrdinalIgnoreCase)))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        long startedTimestamp = _clock.GetTimestamp();
        Interlocked.Increment(ref _inFlight);
        bool timedOut = false;
        bool cancelled = false;
        bool escapedError = false;
        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
            {
                cancelled = true;
            }
            else if (exception is TimeoutException)
            {
                timedOut = true;
            }
            else
            {
                escapedError = true;
            }

            throw;
        }
        finally
        {
            int statusCode = context.Response.StatusCode;
            bool isError = escapedError || statusCode is >= 500 and <= 599;
            bool isTimeout = timedOut
                || statusCode == StatusCodes.Status408RequestTimeout
                || statusCode == StatusCodes.Status504GatewayTimeout;
            try
            {
                RecordCompletion(moduleIndex, startedTimestamp, isError, isTimeout, cancelled, statusCode == StatusCodes.Status409Conflict);
            }
            catch (Exception)
            {
                // Fail-open by design: telemetry must never break the observed request.
            }

            Interlocked.Decrement(ref _inFlight);
        }
    }

    internal void OfficeConnected() => Interlocked.Increment(ref _officeConnections);

    internal void OfficeDisconnected() => Interlocked.Decrement(ref _officeConnections);

    /// <summary>Returns a consistent snapshot of the current rolling 60-minute window.</summary>
    public MonitoringPerformanceSnapshot Read()
    {
        long currentMinute = _clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerMinute;
        long windowStartMinute = currentMinute - (WindowLengthMinutes - 1);

        long[] totalHistogram = new long[BucketCount];
        long[][] moduleHistograms = new long[ModuleNames.Length][];
        long[] moduleRequestCounts = new long[ModuleNames.Length];
        long[] moduleErrorCounts = new long[ModuleNames.Length];
        for (int i = 0; i < moduleHistograms.Length; i++)
        {
            moduleHistograms[i] = new long[BucketCount];
        }

        long requestCount = 0;
        long errorCount = 0;
        long timeoutCount = 0;
        long cancelledCount = 0;
        long conflicts = 0;
        long sumTicks = 0;

        lock (_gate)
        {
            foreach (MinuteBucket slot in _minutes)
            {
                if (slot.MinuteKey < windowStartMinute || slot.MinuteKey > currentMinute)
                {
                    continue;
                }

                requestCount += slot.RequestCount;
                errorCount += slot.ErrorCount;
                timeoutCount += slot.TimeoutCount;
                cancelledCount += slot.CancelledCount;
                conflicts += slot.ConflictCount;
                sumTicks += slot.SumTicks;
                for (int bucket = 0; bucket < BucketCount; bucket++)
                {
                    totalHistogram[bucket] += slot.Histogram[bucket];
                }

                for (int moduleIndex = 0; moduleIndex < ModuleNames.Length; moduleIndex++)
                {
                    ModuleBucket module = slot.Modules[moduleIndex];
                    if (module.RequestCount == 0)
                    {
                        continue;
                    }

                    moduleRequestCounts[moduleIndex] += module.RequestCount;
                    moduleErrorCounts[moduleIndex] += module.ErrorCount;
                    if (module.Histogram is { } histogram)
                    {
                        for (int bucket = 0; bucket < BucketCount; bucket++)
                        {
                            moduleHistograms[moduleIndex][bucket] += histogram[bucket];
                        }
                    }
                }
            }
        }

        var modules = new List<MonitoringPerformanceModuleSnapshot>();
        for (int moduleIndex = 0; moduleIndex < ModuleNames.Length; moduleIndex++)
        {
            if (moduleRequestCounts[moduleIndex] == 0)
            {
                continue;
            }

            modules.Add(new MonitoringPerformanceModuleSnapshot(
                ModuleNames[moduleIndex],
                moduleRequestCounts[moduleIndex],
                moduleErrorCounts[moduleIndex],
                Percentile(moduleHistograms[moduleIndex], moduleRequestCounts[moduleIndex], 0.95)));
        }

        double? meanMs = requestCount == 0
            ? null
            : (double)sumTicks / TimeSpan.TicksPerSecond * 1000d / requestCount;

        return new MonitoringPerformanceSnapshot(
            WindowLengthMinutes,
            requestCount,
            errorCount,
            Interlocked.Read(ref _inFlight),
            timeoutCount,
            Percentile(totalHistogram, requestCount, 0.50),
            Percentile(totalHistogram, requestCount, 0.95),
            Percentile(totalHistogram, requestCount, 0.99),
            meanMs,
            modules,
            Interlocked.Read(ref _officeConnections),
            cancelledCount,
            conflicts);
    }

    private static int Classify(PathString path)
    {
        // Monitoring/health probes are never counted. They also fall outside the /api/v1 scope
        // below; the explicit check keeps the guarantee if the scope rule ever changes. This
        // also keeps the monitoring console itself (including any performance endpoint mounted
        // under it) out of the measurements.
        if (path.StartsWithSegments("/healthz", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments(Pencil2.Contracts.OfficeTelemetry.Path, StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/readyz", StringComparison.OrdinalIgnoreCase)
            || path.StartsWithSegments("/monitor", StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        // Only API traffic is in scope; everything else (root, static assets, unknown hosts
        // of 404s) is passed through uncounted so totals always reconcile with the modules.
        if (!path.StartsWithSegments("/api/v1", StringComparison.OrdinalIgnoreCase))
        {
            return -1;
        }

        foreach ((string prefix, int moduleIndex) in ClassificationRules)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return moduleIndex;
            }
        }

        return OtherModule;
    }

    private void RecordCompletion(int moduleIndex, long startedTimestamp, bool isError, bool isTimeout, bool cancelled, bool conflict)
    {
        long elapsedTicks = _clock.GetElapsedTime(startedTimestamp, _clock.GetTimestamp()).Ticks;
        if (elapsedTicks < 0)
        {
            // A non-monotonic clock must not produce negative durations.
            elapsedTicks = 0;
        }

        long minuteKey = _clock.GetUtcNow().UtcTicks / TimeSpan.TicksPerMinute;
        int bucket = BucketIndex(elapsedTicks * (1000d / TimeSpan.TicksPerSecond));

        lock (_gate)
        {
            int slotIndex = (int)(((minuteKey % WindowLengthMinutes) + WindowLengthMinutes) % WindowLengthMinutes);
            MinuteBucket slot = _minutes[slotIndex];
            if (slot.MinuteKey != minuteKey)
            {
                slot.Reset(minuteKey);
            }

            slot.RequestCount++;
            if (isError)
            {
                slot.ErrorCount++;
            }

            if (isTimeout)
            {
                slot.TimeoutCount++;
            }

            if (cancelled)
            {
                slot.CancelledCount++;
            }
            if (conflict)
            {
                slot.ConflictCount++;
            }
            slot.SumTicks += elapsedTicks;
            slot.Histogram[bucket]++;

            ModuleBucket module = slot.Modules[moduleIndex];
            module.RequestCount++;
            if (isError)
            {
                module.ErrorCount++;
            }

            module.Histogram ??= new long[BucketCount];
            module.Histogram[bucket]++;
        }
    }

    internal static int BucketIndex(double durationMs)
    {
        for (int i = 0; i < BucketUpperBoundsMs.Length; i++)
        {
            if (durationMs < BucketUpperBoundsMs[i])
            {
                return i;
            }
        }

        return BucketUpperBoundsMs.Length;
    }

    internal static double? Percentile(long[] histogram, long totalCount, double fraction)
    {
        if (totalCount <= 0)
        {
            return null;
        }

        // Nearest-rank method. The epsilon guards against binary floating-point results such
        // as 0.99 * 100 == 99.00000000000001 incorrectly rounding the rank up.
        long rank = (long)Math.Ceiling((fraction * totalCount) - 1e-9);
        rank = Math.Clamp(rank, 1, totalCount);

        long cumulative = 0;
        for (int bucket = 0; bucket < histogram.Length; bucket++)
        {
            long inBucket = histogram[bucket];
            if (inBucket == 0)
            {
                continue;
            }

            cumulative += inBucket;
            if (cumulative < rank)
            {
                continue;
            }

            double lowerBoundMs = bucket == 0 ? 0d : BucketUpperBoundsMs[bucket - 1];
            if (bucket == BucketUpperBoundsMs.Length)
            {
                // The overflow bucket has no finite upper bound; report its lower bound.
                return lowerBoundMs;
            }

            double upperBoundMs = BucketUpperBoundsMs[bucket];
            long rankInBucket = rank - (cumulative - inBucket);
            double position = (rankInBucket - 0.5d) / inBucket;
            return lowerBoundMs + ((upperBoundMs - lowerBoundMs) * position);
        }

        return BucketUpperBoundsMs[^1];
    }

    private sealed class MinuteBucket
    {
        public long MinuteKey { get; private set; } = long.MinValue;

        public long RequestCount { get; set; }

        public long ErrorCount { get; set; }

        public long TimeoutCount { get; set; }
        public long CancelledCount { get; set; }
        public long ConflictCount { get; set; }

        public long SumTicks { get; set; }

        public long[] Histogram { get; } = new long[BucketCount];

        public ModuleBucket[] Modules { get; } = CreateModuleBuckets();

        public void Reset(long minuteKey)
        {
            MinuteKey = minuteKey;
            RequestCount = 0;
            ErrorCount = 0;
            TimeoutCount = 0;
            CancelledCount = 0;
            ConflictCount = 0;
            SumTicks = 0;
            Array.Clear(Histogram);
            foreach (ModuleBucket module in Modules)
            {
                module.Reset();
            }
        }

        private static ModuleBucket[] CreateModuleBuckets()
        {
            var modules = new ModuleBucket[ModuleNames.Length];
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

        public long ErrorCount { get; set; }

        public long[]? Histogram { get; set; }

        public void Reset()
        {
            RequestCount = 0;
            ErrorCount = 0;
            Histogram = null;
        }
    }
}
