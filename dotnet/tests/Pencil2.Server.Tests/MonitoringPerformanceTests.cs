using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringPerformanceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EmptyWindowSerializesAsNullPercentilesWithEmptyModules()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web));
        JsonElement root = json.RootElement;

        // Exact contract (names and order) promised to the monitoring endpoint.
        Assert.Equal(
            [
                "windowMinutes", "requestCount", "errorCount", "inFlight", "timeoutCount",
                "p50Ms", "p95Ms", "p99Ms", "meanMs", "modules", "officeConnections", "cancelledCount", "conflictCount"
            ],
            root.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(60, root.GetProperty("windowMinutes").GetInt32());
        Assert.Equal(0, root.GetProperty("requestCount").GetInt64());
        Assert.Equal(0, root.GetProperty("errorCount").GetInt64());
        Assert.Equal(0, root.GetProperty("inFlight").GetInt64());
        Assert.Equal(0, root.GetProperty("timeoutCount").GetInt64());
        foreach (string name in new[] { "p50Ms", "p95Ms", "p99Ms", "meanMs" })
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty(name).ValueKind);
        }

        JsonElement modules = root.GetProperty("modules");
        Assert.Equal(JsonValueKind.Array, modules.ValueKind);
        Assert.Empty(modules.EnumerateArray());
        Assert.Empty(snapshot.Modules);
        Assert.Null(snapshot.P50Ms);
        Assert.Null(snapshot.P95Ms);
        Assert.Null(snapshot.P99Ms);
        Assert.Null(snapshot.MeanMs);
    }

    [Fact]
    public async Task CountsAreExactAndSnapshotsNeverLeakRawPathsOrIdentifiers()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        await RunAsync(performance, clock, "/api/v1/grades/store/list", statusCode: 200, durationMs: 10);
        await RunAsync(
            performance, clock, "/api/v1/grades/store/save", statusCode: 409, durationMs: 20,
            method: "POST", query: "?studentId=987654&section=SecretSection");
        await RunAsync(performance, clock, "/api/v1/absences/daily-screen", statusCode: 200, durationMs: 10);
        await RunAsync(
            performance, clock, "/api/v1/absences/daily-save-checked", statusCode: 500, durationMs: 30, method: "POST");
        await RunAsync(performance, clock, "/api/v1/unknown-future-unit", statusCode: 200, durationMs: 10);

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(5, snapshot.RequestCount);
        Assert.Equal(1, snapshot.ErrorCount);
        Assert.Equal(0, snapshot.TimeoutCount);
        Assert.Equal(0, snapshot.InFlight);
        // 409 conflicts are saves, not server errors; only the 500 counts as an error.
        Assert.Equal(16d, snapshot.MeanMs!.Value, tolerance: 0.001);

        Assert.Equal(1, Module(snapshot, "grades").RequestCount);
        Assert.Equal(0, Module(snapshot, "grades").ErrorCount);
        Assert.Equal(1, Module(snapshot, "grades-save").RequestCount);
        Assert.Equal(0, Module(snapshot, "grades-save").ErrorCount);
        Assert.NotNull(Module(snapshot, "grades-save").P95Ms);
        Assert.Equal(1, Module(snapshot, "absences").RequestCount);
        Assert.Equal(1, Module(snapshot, "absences-save").RequestCount);
        Assert.Equal(1, Module(snapshot, "absences-save").ErrorCount);
        Assert.Equal(1, Module(snapshot, "other").RequestCount);

        // Lossless reconciliation: module counts always sum to the total.
        Assert.Equal(snapshot.RequestCount, snapshot.Modules.Sum(module => module.RequestCount));
        Assert.Equal(snapshot.ErrorCount, snapshot.Modules.Sum(module => module.ErrorCount));

        string serialized = JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web);
        Assert.DoesNotContain("987654", serialized);
        Assert.DoesNotContain("SecretSection", serialized);
        Assert.DoesNotContain("/api/v1", serialized);
        Assert.DoesNotContain("store/save", serialized);
        Assert.DoesNotContain("daily-save-checked", serialized);
    }

    [Fact]
    public async Task ProbesAndNonApiTrafficAreExcludedEntirely()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        await RunAsync(performance, clock, "/healthz", statusCode: 200);
        await RunAsync(performance, clock, "/readyz", statusCode: 503);
        await RunAsync(performance, clock, "/monitor/snapshot", statusCode: 200);
        await RunAsync(performance, clock, "/monitor", statusCode: 200);
        await RunAsync(performance, clock, "/", statusCode: 404);
        await RunAsync(performance, clock, "/favicon.ico", statusCode: 404);
        await RunAsync(performance, clock, "/api/v10/grades/store/list", statusCode: 200);

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(0, snapshot.RequestCount);
        Assert.Equal(0, snapshot.ErrorCount);
        Assert.Equal(0, snapshot.TimeoutCount);
        Assert.Equal(0, snapshot.InFlight);
        Assert.Empty(snapshot.Modules);
        Assert.Null(snapshot.P95Ms);
        Assert.Null(snapshot.MeanMs);
    }

    [Theory]
    [InlineData("/api/v1/office-realtime", "office-sync")]
    [InlineData("/api/v1/office-realtime/negotiate", "office-sync")]
    [InlineData("/api/v1/imports/commit", "imports")]
    [InlineData("/api/v1/imports/massar-roster/preview", "imports")]
    [InlineData("/api/v1/imports/fet-mappings/sections", "imports")]
    [InlineData("/api/v1/imports/leases/heartbeat", "imports")]
    [InlineData("/api/v1/absences/daily-save", "absences-save")]
    [InlineData("/api/v1/absences/daily-save-checked", "absences-save")]
    [InlineData("/api/v1/absences/historical-correct", "absences-save")]
    [InlineData("/api/v1/absences/daily-screen", "absences")]
    [InlineData("/api/v1/corrections/prepare", "absences")]
    [InlineData("/api/v1/grades/store/save", "grades-save")]
    [InlineData("/api/v1/grades/store/save-many", "grades-save")]
    [InlineData("/api/v1/grades/store/teacher-correct", "grades-save")]
    [InlineData("/api/v1/grades/store/list", "grades")]
    [InlineData("/api/v1/grades/sheet-overview", "grades")]
    [InlineData("/api/v1/students/movements/record", "students-save")]
    [InlineData("/api/v1/students/movements/correct", "students-save")]
    [InlineData("/api/v1/students/register/save", "students-save")]
    [InlineData("/api/v1/students/movements", "students")]
    [InlineData("/api/v1/student-profile/issuance/prepare", "students")]
    [InlineData("/api/v1/roster/students/list", "students")]
    [InlineData("/api/v1/timetable/redistribution/save", "timetable-save")]
    [InlineData("/api/v1/timetable/store/document", "timetable")]
    [InlineData("/api/v1/staff/daily-report", "reports")]
    [InlineData("/api/v1/staff/attendance/query", "staff")]
    [InlineData("/api/v1/teachers/list", "staff")]
    [InlineData("/api/v1/correspondence/letters", "correspondence")]
    [InlineData("/api/v1/councils/class-council/overview", "councils")]
    [InlineData("/api/v1/orientation/screen", "orientation")]
    [InlineData("/api/v1/calendar/years", "settings")]
    [InlineData("/api/v1/settings/stage-rules/exam-counts/upsert", "settings")]
    [InlineData("/api/v1/admin/users", "admin")]
    [InlineData("/api/v1/auth/login", "auth")]
    [InlineData("/api/v1/drafts/access", "drafts")]
    [InlineData("/api/v1/some-future-route", "other")]
    [InlineData("/API/V1/GRADES/STORE/LIST", "grades")]
    public async Task ClassifiesRealApiPathsIntoTheFixedModuleAllowlist(string path, string expectedModule)
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        await RunAsync(performance, clock, path, statusCode: 200, durationMs: 4);

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(1, snapshot.RequestCount);
        MonitoringPerformanceModuleSnapshot module = Assert.Single(snapshot.Modules);
        Assert.Equal(expectedModule, module.Name);
        Assert.Equal(1, module.RequestCount);
        Assert.Equal(0, module.ErrorCount);
        Assert.NotNull(module.P95Ms);
    }

    [Fact]
    public async Task PercentilesComeFromTheAggregatedHistogramWithDocumentedInterpolation()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        // Durations 10..100 ms. Histogram buckets (ms): [10,15)x1, [20,30)x1, [30,50)x2,
        // [50,75)x3, [75,100)x2, [100,150)x1. Nearest-rank p50 is the 5th value (bucket
        // [50,75), 1st of 3) -> 50 + 25 * (0.5/3) = 54.1666...; p95/p99 are the 10th value
        // (bucket [100,150), only value) -> midpoint 125. The mean uses the exact tick sum.
        foreach (int durationMs in new[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100 })
        {
            await RunAsync(
                performance, clock, "/api/v1/grades/store/list", statusCode: 200, durationMs: durationMs);
        }

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(10, snapshot.RequestCount);
        Assert.Equal(55d, snapshot.MeanMs!.Value, tolerance: 0.001);
        Assert.Equal(54.1666666667d, snapshot.P50Ms!.Value, tolerance: 0.001);
        Assert.Equal(125d, snapshot.P95Ms!.Value, tolerance: 0.001);
        Assert.Equal(snapshot.P95Ms, snapshot.P99Ms);
        Assert.True(snapshot.P50Ms <= snapshot.P95Ms);
        Assert.Equal(snapshot.P95Ms, Module(snapshot, "grades").P95Ms);
    }

    [Fact]
    public async Task OverflowDurationsReportTheDocumentedHistogramLowerBound()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        await RunAsync(
            performance, clock, "/api/v1/imports/commit", statusCode: 200, durationMs: 120_000, method: "POST");

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(1, snapshot.RequestCount);
        Assert.Equal(120_000d, snapshot.MeanMs!.Value, tolerance: 0.001);
        Assert.Equal(60_000d, snapshot.P50Ms!.Value, tolerance: 0.001);
        Assert.Equal(60_000d, Module(snapshot, "imports").P95Ms!.Value, tolerance: 0.001);
    }

    [Fact]
    public async Task RollingWindowExpiresMinuteBucketsAfterSixtyMinutes()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        await RunAsync(performance, clock, "/api/v1/grades/store/list", statusCode: 200, durationMs: 10);
        Assert.Equal(1, performance.Read().RequestCount);

        // Still inside the window: the current minute is 59 minutes after the bucket minute.
        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(1, performance.Read().RequestCount);

        // 60 minutes after the bucket minute the bucket has expired from the ring.
        clock.Advance(TimeSpan.FromMinutes(1));
        MonitoringPerformanceSnapshot expired = performance.Read();
        Assert.Equal(0, expired.RequestCount);
        Assert.Empty(expired.Modules);
        Assert.Null(expired.P95Ms);
        Assert.Null(expired.MeanMs);

        // A new request reuses the same ring slot and must not resurrect the expired counts.
        await RunAsync(performance, clock, "/api/v1/grades/store/list", statusCode: 200, durationMs: 5);
        MonitoringPerformanceSnapshot fresh = performance.Read();
        Assert.Equal(1, fresh.RequestCount);
        Assert.Equal(1, Module(fresh, "grades").RequestCount);
    }

    [Fact]
    public async Task EscapedServerExceptionIsCountedAndTheOriginalExceptionPropagates()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);
        var context = CreateContext("/api/v1/grades/store/list");
        var failure = new InvalidOperationException("synthetic failure");

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            performance.ObserveAsync(context, _ =>
            {
                clock.AdvanceMs(5);
                throw failure;
            }));

        Assert.Same(failure, thrown);
        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(1, snapshot.RequestCount);
        Assert.Equal(1, snapshot.ErrorCount);
        Assert.Equal(0, snapshot.TimeoutCount);
        Assert.Equal(0, snapshot.InFlight);
        Assert.Equal(1, Module(snapshot, "grades").ErrorCount);
    }

    [Fact]
    public async Task ClientAbortedOperationIsSeparateFromTimeoutOrError()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);
        var context = CreateContext("/api/v1/absences/daily-save", method: "POST");
        using var cancellation = new CancellationTokenSource();
        context.RequestAborted = cancellation.Token;
        cancellation.Cancel();
        var failure = new OperationCanceledException(cancellation.Token);

        OperationCanceledException thrown = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            performance.ObserveAsync(context, _ =>
            {
                clock.AdvanceMs(5);
                throw failure;
            }));

        Assert.Same(failure, thrown);
        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(1, snapshot.RequestCount);
        Assert.Equal(0, snapshot.ErrorCount);
        Assert.Equal(0, snapshot.TimeoutCount);
        Assert.Equal(1, snapshot.CancelledCount);
        Assert.Equal(0, snapshot.InFlight);
    }

    [Fact]
    public async Task EscapedTimeoutExceptionCountsAsTimeoutNotError()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);
        var context = CreateContext("/api/v1/imports/commit", method: "POST");
        var failure = new TimeoutException("synthetic timeout");

        TimeoutException thrown = await Assert.ThrowsAsync<TimeoutException>(() =>
            performance.ObserveAsync(context, _ =>
            {
                clock.AdvanceMs(7);
                throw failure;
            }));

        Assert.Same(failure, thrown);
        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(1, snapshot.RequestCount);
        Assert.Equal(0, snapshot.ErrorCount);
        Assert.Equal(1, snapshot.TimeoutCount);
    }

    [Fact]
    public async Task Status408IsTimeoutOnlyAndStatus504IsTimeoutAndError()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);

        await RunAsync(performance, clock, "/api/v1/grades/store/list", statusCode: 408, durationMs: 3);
        MonitoringPerformanceSnapshot after408 = performance.Read();
        Assert.Equal(1, after408.RequestCount);
        Assert.Equal(0, after408.ErrorCount);
        Assert.Equal(1, after408.TimeoutCount);

        await RunAsync(performance, clock, "/api/v1/grades/store/list", statusCode: 504, durationMs: 3);
        MonitoringPerformanceSnapshot after504 = performance.Read();
        Assert.Equal(2, after504.RequestCount);
        Assert.Equal(1, after504.ErrorCount);
        Assert.Equal(2, after504.TimeoutCount);
    }

    [Fact]
    public async Task InFlightReflectsOnlyObservationsStillRunning()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource[2];
        for (int i = 0; i < started.Length; i++)
        {
            started[i] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        var tasks = new List<Task>();
        for (int i = 0; i < 2; i++)
        {
            int index = i;
            tasks.Add(performance.ObserveAsync(
                CreateContext("/api/v1/grades/store/list"),
                _ =>
                {
                    started[index].TrySetResult();
                    return gate.Task;
                }));
            await started[index].Task;
        }

        MonitoringPerformanceSnapshot running = performance.Read();
        Assert.Equal(2, running.InFlight);
        Assert.Equal(0, running.RequestCount);
        Assert.Empty(running.Modules);

        gate.SetResult();
        await Task.WhenAll(tasks);

        MonitoringPerformanceSnapshot finished = performance.Read();
        Assert.Equal(0, finished.InFlight);
        Assert.Equal(2, finished.RequestCount);
    }

    [Fact]
    public async Task ConcurrentCompletionsAreCountedLosslessly()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);
        string[] paths = new[]
        {
            "/api/v1/grades/store/list",
            "/api/v1/absences/daily-screen",
            "/api/v1/imports/state",
            "/api/v1/office-realtime",
            "/api/v1/students/movements"
        };

        await Task.WhenAll(Enumerable.Range(0, 200).Select(i => RunAsync(
            performance, clock, paths[i % paths.Length],
            statusCode: i % 5 == 0 ? 500 : 200, durationMs: 1)));

        MonitoringPerformanceSnapshot snapshot = performance.Read();
        Assert.Equal(200, snapshot.RequestCount);
        Assert.Equal(40, snapshot.ErrorCount);
        Assert.Equal(0, snapshot.TimeoutCount);
        Assert.Equal(0, snapshot.InFlight);
        Assert.Equal(200, snapshot.Modules.Sum(module => module.RequestCount));
        Assert.Equal(40, Module(snapshot, "grades").RequestCount);
        Assert.Equal(40, Module(snapshot, "grades").ErrorCount);
        Assert.Equal(40, Module(snapshot, "absences").RequestCount);
        Assert.Equal(40, Module(snapshot, "imports").RequestCount);
        Assert.Equal(40, Module(snapshot, "office-sync").RequestCount);
        Assert.Equal(40, Module(snapshot, "students").RequestCount);
    }

    [Fact]
    public async Task ConflictsExpireWithTheirMinuteBucket()
    {
        var clock = new FakeClock(Start);
        var performance = new MonitoringPerformance(clock);
        await RunAsync(performance, clock, "/api/v1/students/register/save", statusCode: 409, durationMs: 1);
        Assert.Equal(1, performance.Read().ConflictCount);
        clock.AdvanceMs(3_600_000);
        Assert.Equal(0, performance.Read().ConflictCount);
    }

    [Fact]
    public async Task NullArgumentsAreRejected()
    {
        var performance = new MonitoringPerformance(new FakeClock(Start));

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => performance.ObserveAsync(null!, _ => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => performance.ObserveAsync(new DefaultHttpContext(), null!));
    }

    private static MonitoringPerformanceModuleSnapshot Module(
        MonitoringPerformanceSnapshot snapshot, string name) =>
        Assert.Single(snapshot.Modules, module => module.Name == name);

    private static DefaultHttpContext CreateContext(string path, string method = "GET")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        return context;
    }

    private static async Task RunAsync(
        MonitoringPerformance performance,
        FakeClock clock,
        string path,
        int statusCode = 200,
        double durationMs = 1,
        string method = "GET",
        string query = "")
    {
        DefaultHttpContext context = CreateContext(path, method);
        if (query.Length > 0)
        {
            context.Request.QueryString = new QueryString(query);
        }

        await performance.ObserveAsync(context, _ =>
        {
            clock.AdvanceMs(durationMs);
            context.Response.StatusCode = statusCode;
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Deterministic clock whose UtcNow, timestamp and frequency all describe the same
    /// manually advanced instant, so request durations in tests are exact.
    /// </summary>
    private sealed class FakeClock : TimeProvider
    {
        private long _utcTicks;

        public FakeClock(DateTimeOffset now) => _utcTicks = now.UtcTicks;

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public override long GetTimestamp() => Interlocked.Read(ref _utcTicks);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan duration) => Interlocked.Add(ref _utcTicks, duration.Ticks);

        public void AdvanceMs(double milliseconds) =>
            Advance(TimeSpan.FromMilliseconds(milliseconds));
    }
}
