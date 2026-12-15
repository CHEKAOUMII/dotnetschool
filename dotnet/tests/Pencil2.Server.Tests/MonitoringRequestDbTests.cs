using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringRequestDbTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private const string PostgreSqlProvider = "Npgsql.EntityFrameworkCore.PostgreSQL";
    private const string SqliteProvider = "Microsoft.EntityFrameworkCore.Sqlite";

    [Fact]
    public void EmptyWindowSerializesExactContractWithEmptyModules()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        RequestDbSnapshot snapshot = metrics.Read();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web));
        JsonElement root = json.RootElement;

        // Exact contract (names and order) promised to the monitoring endpoint.
        Assert.Equal(
            ["windowMinutes", "modules"],
            root.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(60, root.GetProperty("windowMinutes").GetInt32());
        JsonElement modules = root.GetProperty("modules");
        Assert.Equal(JsonValueKind.Array, modules.ValueKind);
        Assert.Empty(modules.EnumerateArray());
        Assert.Equal(60, snapshot.WindowMinutes);
        Assert.Empty(snapshot.Modules);
    }

    [Fact]
    public async Task CountsHttpAndPostgreSqlCommandTimePerModuleWithoutLeakingRequestData()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 10,
            recordCommands: m =>
            {
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(4), PostgreSqlProvider);
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(6), PostgreSqlProvider);
            });
        await RunAsync(
            metrics, clock, "/api/v1/grades/store/save", durationMs: 20, method: "POST",
            query: "?studentId=987654&section=SecretSection",
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(5), PostgreSqlProvider));
        await RunAsync(metrics, clock, "/api/v1/absences/daily-screen", durationMs: 10);
        await RunAsync(
            metrics, clock, "/api/v1/absences/daily-save-checked", durationMs: 30, method: "POST",
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(30), PostgreSqlProvider));

        RequestDbSnapshot snapshot = metrics.Read();

        RequestDbModuleSnapshot grades = Module(snapshot, "grades");
        Assert.Equal(1, grades.Requests);
        Assert.Equal(2, grades.Commands);
        Assert.Equal(10d, grades.DbMs, tolerance: 0.001);
        Assert.Equal(10d, grades.RequestMs, tolerance: 0.001);

        RequestDbModuleSnapshot gradesSave = Module(snapshot, "grades-save");
        Assert.Equal(1, gradesSave.Requests);
        Assert.Equal(1, gradesSave.Commands);
        Assert.Equal(5d, gradesSave.DbMs, tolerance: 0.001);
        Assert.Equal(20d, gradesSave.RequestMs, tolerance: 0.001);

        // A completed request with no PostgreSQL commands is a measured zero, not missing data.
        RequestDbModuleSnapshot absences = Module(snapshot, "absences");
        Assert.Equal(1, absences.Requests);
        Assert.Equal(0, absences.Commands);
        Assert.Equal(0d, absences.DbMs, tolerance: 0.001);
        Assert.Equal(10d, absences.RequestMs, tolerance: 0.001);

        RequestDbModuleSnapshot absencesSave = Module(snapshot, "absences-save");
        Assert.Equal(1, absencesSave.Requests);
        Assert.Equal(1, absencesSave.Commands);
        Assert.Equal(30d, absencesSave.DbMs, tolerance: 0.001);
        Assert.Equal(30d, absencesSave.RequestMs, tolerance: 0.001);

        // Lossless reconciliation of request counts with the allowlisted modules.
        Assert.Equal(4, snapshot.Modules.Sum(module => module.Requests));

        string serialized = JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web);
        Assert.DoesNotContain("987654", serialized);
        Assert.DoesNotContain("SecretSection", serialized);
        Assert.DoesNotContain("/api/v1", serialized);
        Assert.DoesNotContain("store/save", serialized);
        Assert.DoesNotContain("daily-save-checked", serialized);
        Assert.DoesNotContain("Npgsql", serialized);
    }

    [Fact]
    public async Task ModuleSerializesWithExactPropertyNamesAndOrder()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 9,
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(4), PostgreSqlProvider));

        using JsonDocument json = JsonDocument.Parse(
            JsonSerializer.Serialize(metrics.Read(), JsonSerializerOptions.Web));
        JsonElement module = Assert.Single(json.RootElement.GetProperty("modules").EnumerateArray());
        Assert.Equal(
            ["name", "requests", "commands", "dbMs", "requestMs"],
            module.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal("grades", module.GetProperty("name").GetString());
        Assert.Equal(1, module.GetProperty("requests").GetInt64());
        Assert.Equal(1, module.GetProperty("commands").GetInt64());
        Assert.Equal(4d, module.GetProperty("dbMs").GetDouble(), tolerance: 0.001);
        Assert.Equal(9d, module.GetProperty("requestMs").GetDouble(), tolerance: 0.001);
    }

    [Fact]
    public async Task NonPostgreSqlUnknownProviderAndNegativeDurationsAreIgnored()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 12,
            recordCommands: m =>
            {
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(50), SqliteProvider);
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(50), null);
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(50), string.Empty);
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(-5), PostgreSqlProvider);
                m.RecordCommandExecuted(TimeSpan.FromMilliseconds(3), PostgreSqlProvider);
            });

        RequestDbModuleSnapshot grades = Module(metrics.Read(), "grades");
        Assert.Equal(1, grades.Requests);
        Assert.Equal(1, grades.Commands);
        Assert.Equal(3d, grades.DbMs, tolerance: 0.001);
        Assert.Equal(12d, grades.RequestMs, tolerance: 0.001);
    }

    [Fact]
    public async Task CommandsOutsideAnyRequestAreIgnored()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(25), PostgreSqlProvider);

        RequestDbSnapshot snapshot = metrics.Read();
        Assert.Empty(snapshot.Modules);
    }

    [Fact]
    public async Task ProbesMonitorAndNonApiTrafficAreExcludedEntirelyEvenWithDatabaseWork()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);
        int downstreamInvocations = 0;

        foreach (string path in new[]
        {
            "/monitor/insights", "/monitor", "/monitor/performance", "/healthz", "/readyz",
            "/api/v1/office-telemetry", "/", "/favicon.ico", "/api/v10/grades/store/list"
        })
        {
            await RunAsync(
                metrics, clock, path, statusCode: 200,
                recordCommands: m =>
                {
                    downstreamInvocations++;
                    m.RecordCommandExecuted(TimeSpan.FromMilliseconds(40), PostgreSqlProvider);
                });
        }

        // Excluded requests still pass through to the pipeline exactly once each.
        Assert.Equal(9, downstreamInvocations);
        RequestDbSnapshot snapshot = metrics.Read();
        Assert.Empty(snapshot.Modules);
    }

    [Fact]
    public async Task OfficeSyncWebSocketHandshakeIsPassedThroughUncounted()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);
        DefaultHttpContext context = CreateContext("/api/v1/office-realtime/negotiate");
        context.Request.Headers.Upgrade = "websocket";
        bool invoked = false;

        await metrics.ObserveAsync(context, _ =>
        {
            invoked = true;
            metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(15), PostgreSqlProvider);
            return Task.CompletedTask;
        });

        Assert.True(invoked);
        Assert.Empty(metrics.Read().Modules);
    }

    [Fact]
    public async Task ConcurrentRequestsAreIsolatedPerRequestAndModule()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);
        var gateGrades = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateAbsences = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startedGrades = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var startedAbsences = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task gradesTask = Task.Run(() => metrics.ObserveAsync(
            CreateContext("/api/v1/grades/store/list"),
            _ =>
            {
                metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(11), PostgreSqlProvider);
                startedGrades.TrySetResult();
                return gateGrades.Task;
            }));
        await startedGrades.Task;

        Task absencesTask = Task.Run(() => metrics.ObserveAsync(
            CreateContext("/api/v1/absences/daily-screen"),
            _ =>
            {
                metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(22), PostgreSqlProvider);
                metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(8), PostgreSqlProvider);
                startedAbsences.TrySetResult();
                return gateAbsences.Task;
            }));
        await startedAbsences.Task;

        // In-flight requests are not completed yet, so nothing is recorded.
        Assert.Empty(metrics.Read().Modules);

        gateAbsences.SetResult();
        await absencesTask;
        RequestDbModuleSnapshot afterAbsences = Module(metrics.Read(), "absences");
        Assert.Equal(1, afterAbsences.Requests);
        Assert.Equal(2, afterAbsences.Commands);
        Assert.Equal(30d, afterAbsences.DbMs, tolerance: 0.001);
        Assert.Single(metrics.Read().Modules);

        gateGrades.SetResult();
        await gradesTask;

        RequestDbSnapshot snapshot = metrics.Read();
        RequestDbModuleSnapshot grades = Module(snapshot, "grades");
        Assert.Equal(1, grades.Requests);
        Assert.Equal(1, grades.Commands);
        Assert.Equal(11d, grades.DbMs, tolerance: 0.001);
        Assert.Equal(2, snapshot.Modules.Sum(module => module.Requests));
    }

    [Fact]
    public async Task NestedObservationAttributesCommandsToTheInnermostRequest()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        await metrics.ObserveAsync(CreateContext("/api/v1/grades/store/list"), async _ =>
        {
            clock.AdvanceMs(2);
            await metrics.ObserveAsync(CreateContext("/api/v1/absences/daily-screen"), _ =>
            {
                metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(8), PostgreSqlProvider);
                clock.AdvanceMs(3);
                return Task.CompletedTask;
            });
            metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(2), PostgreSqlProvider);
        });

        RequestDbSnapshot snapshot = metrics.Read();
        RequestDbModuleSnapshot grades = Module(snapshot, "grades");
        Assert.Equal(1, grades.Requests);
        Assert.Equal(1, grades.Commands);
        Assert.Equal(2d, grades.DbMs, tolerance: 0.001);
        Assert.Equal(5d, grades.RequestMs, tolerance: 0.001);

        RequestDbModuleSnapshot absences = Module(snapshot, "absences");
        Assert.Equal(1, absences.Requests);
        Assert.Equal(1, absences.Commands);
        Assert.Equal(8d, absences.DbMs, tolerance: 0.001);
        Assert.Equal(3d, absences.RequestMs, tolerance: 0.001);
    }

    [Theory]
    [InlineData("/api/v1/absences/daily-save", "absences-save")]
    [InlineData("/api/v1/absences/daily-screen", "absences")]
    [InlineData("/api/v1/grades/store/save", "grades-save")]
    [InlineData("/api/v1/grades/store/list", "grades")]
    [InlineData("/api/v1/students/movements/record", "students-save")]
    [InlineData("/api/v1/students/movements", "students")]
    [InlineData("/api/v1/timetable/redistribution/save", "timetable-save")]
    [InlineData("/api/v1/timetable/store/document", "timetable")]
    [InlineData("/api/v1/imports/commit", "imports")]
    [InlineData("/api/v1/office-realtime/negotiate", "office-sync")]
    [InlineData("/api/v1/correspondence/letters", "correspondence")]
    [InlineData("/api/v1/councils/class-council/overview", "councils")]
    [InlineData("/api/v1/orientation/screen", "orientation")]
    [InlineData("/api/v1/staff/daily-report", "reports")]
    [InlineData("/api/v1/teachers/list", "staff")]
    [InlineData("/api/v1/calendar/years", "settings")]
    [InlineData("/api/v1/admin/users", "admin")]
    [InlineData("/api/v1/auth/login", "auth")]
    [InlineData("/api/v1/drafts/access", "drafts")]
    [InlineData("/api/v1/some-future-route", "other")]
    [InlineData("/API/V1/GRADES/STORE/LIST", "grades")]
    public async Task ClassificationMatchesTheMonitoringPerformanceAllowlist(string path, string expectedModule)
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);
        var performanceClock = new FakeClock(Start);
        var performance = new MonitoringPerformance(performanceClock);

        await RunAsync(metrics, clock, path, durationMs: 4);
        await performance.ObserveAsync(CreateContext(path), _ =>
        {
            performanceClock.AdvanceMs(4);
            return Task.CompletedTask;
        });

        RequestDbModuleSnapshot module = Assert.Single(metrics.Read().Modules);
        Assert.Equal(expectedModule, module.Name);
        MonitoringPerformanceModuleSnapshot performanceModule = Assert.Single(performance.Read().Modules);
        Assert.Equal(performanceModule.Name, module.Name);
    }

    [Fact]
    public async Task RollingWindowExpiresMinuteBucketsAfterSixtyMinutes()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);

        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 10,
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(6), PostgreSqlProvider));
        Assert.Equal(1, Module(metrics.Read(), "grades").Requests);

        // Still inside the window: the current minute is 59 minutes after the bucket minute.
        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal(1, Module(metrics.Read(), "grades").Requests);

        // 60 minutes after the bucket minute the bucket has expired from the ring.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(metrics.Read().Modules);

        // A new request reuses the same ring slot and must not resurrect the expired counts.
        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 5,
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(2), PostgreSqlProvider));
        RequestDbModuleSnapshot fresh = Module(metrics.Read(), "grades");
        Assert.Equal(1, fresh.Requests);
        Assert.Equal(1, fresh.Commands);
        Assert.Equal(2d, fresh.DbMs, tolerance: 0.001);
        Assert.Equal(5d, fresh.RequestMs, tolerance: 0.001);
    }

    [Fact]
    public async Task EscapedExceptionPropagatesUnchangedAndTheCompletedRequestKeepsItsCommands()
    {
        var clock = new FakeClock(Start);
        using var metrics = new RequestDbMetrics(clock);
        var failure = new InvalidOperationException("synthetic failure");

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            metrics.ObserveAsync(CreateContext("/api/v1/grades/store/list"), _ =>
            {
                metrics.RecordCommandExecuted(TimeSpan.FromMilliseconds(4), PostgreSqlProvider);
                clock.AdvanceMs(5);
                throw failure;
            }));

        Assert.Same(failure, thrown);
        RequestDbModuleSnapshot grades = Module(metrics.Read(), "grades");
        Assert.Equal(1, grades.Requests);
        Assert.Equal(1, grades.Commands);
        Assert.Equal(4d, grades.DbMs, tolerance: 0.001);
        Assert.Equal(5d, grades.RequestMs, tolerance: 0.001);
    }

    [Fact]
    public async Task DisposeStopsCommandAttributionButKeepsReadsWorking()
    {
        var clock = new FakeClock(Start);
        var metrics = new RequestDbMetrics(clock);

        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 10,
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(4), PostgreSqlProvider));
        metrics.Dispose();

        await RunAsync(
            metrics, clock, "/api/v1/grades/store/list", durationMs: 10,
            recordCommands: m => m.RecordCommandExecuted(TimeSpan.FromMilliseconds(9), PostgreSqlProvider));

        RequestDbModuleSnapshot grades = Module(metrics.Read(), "grades");
        Assert.Equal(2, grades.Requests);
        Assert.Equal(1, grades.Commands);
        Assert.Equal(4d, grades.DbMs, tolerance: 0.001);
        Assert.Equal(20d, grades.RequestMs, tolerance: 0.001);
    }

    [Fact]
    public async Task NullArgumentsAreRejected()
    {
        using var metrics = new RequestDbMetrics(new FakeClock(Start));

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => metrics.ObserveAsync(null!, _ => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => metrics.ObserveAsync(new DefaultHttpContext(), null!));
    }

    private static RequestDbModuleSnapshot Module(RequestDbSnapshot snapshot, string name) =>
        Assert.Single(snapshot.Modules, module => module.Name == name);

    private static DefaultHttpContext CreateContext(string path, string method = "GET")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        return context;
    }

    private static async Task RunAsync(
        RequestDbMetrics metrics,
        FakeClock clock,
        string path,
        int statusCode = 200,
        double durationMs = 1,
        string method = "GET",
        string query = "",
        Action<RequestDbMetrics>? recordCommands = null)
    {
        DefaultHttpContext context = CreateContext(path, method);
        if (query.Length > 0)
        {
            context.Request.QueryString = new QueryString(query);
        }

        await metrics.ObserveAsync(context, _ =>
        {
            clock.AdvanceMs(durationMs);
            recordCommands?.Invoke(metrics);
            context.Response.StatusCode = statusCode;
            return Task.CompletedTask;
        });
    }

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
