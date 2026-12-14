using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Started = new(2026, 12, 12, 11, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HistorySerializesWithTheExactWebJsonContract()
    {
        var history = new MonitoringHistory(
            [new MonitoringHistoryPoint(Now, true, null, null, null, 3, Started)
            {
                DbSizeBytes = 4096,
                DiskFreeBytes = 100,
                DiskTotalBytes = 200,
                NetworkReceiveBytesPerSecond = 12.5,
                NetworkSendBytesPerSecond = 3.5
            }],
            [new MonitoringHistoryEvent(Now, "database", "unknown")]);

        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(history));
        JsonElement root = json.RootElement;
        Assert.Equal(["events", "points"],
            root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

        JsonElement point = root.GetProperty("points")[0];
        Assert.Equal(
            ["cpuPercent", "databaseReady", "dbActive", "dbBlocked", "dbConnections", "dbSizeBytes",
                "dbWaiting", "diskFreeBytes", "diskTotalBytes", "errorCount", "httpErrorCount",
                "httpMeanMs", "httpP95Ms", "httpRequestCount", "measuredAtUtc", "memoryLimitBytes", "memoryUsedBytes",
                "networkReceiveBytesPerSecond", "networkSendBytesPerSecond", "officeConnections",
                "responseMs", "serviceAvailable", "startedAtUtc", "storageUsedPercent"],
            point.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.True(point.GetProperty("serviceAvailable").GetBoolean());
        Assert.Equal(3, point.GetProperty("errorCount").GetInt64());
        Assert.Equal(4096, point.GetProperty("dbSizeBytes").GetInt64());
        Assert.Equal(100, point.GetProperty("diskFreeBytes").GetInt64());
        Assert.Equal(12.5, point.GetProperty("networkReceiveBytesPerSecond").GetDouble());
        Assert.Equal(JsonValueKind.Null, point.GetProperty("databaseReady").ValueKind);
        Assert.Equal(JsonValueKind.Null, point.GetProperty("responseMs").ValueKind);
        Assert.Equal(JsonValueKind.Null, point.GetProperty("storageUsedPercent").ValueKind);
        Assert.Equal(JsonValueKind.Null, point.GetProperty("cpuPercent").ValueKind);
        Assert.Equal(JsonValueKind.Null, point.GetProperty("httpP95Ms").ValueKind);
        Assert.Equal(JsonValueKind.Null, point.GetProperty("httpMeanMs").ValueKind);

        JsonElement historyEvent = root.GetProperty("events")[0];
        Assert.Equal(["atUtc", "kind", "status"],
            historyEvent.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("database", historyEvent.GetProperty("kind").GetString());
        Assert.Equal("unknown", historyEvent.GetProperty("status").GetString());
    }

    [Fact]
    public async Task DisabledReaderReportsDisabledWithoutTouchingTheStore()
    {
        var store = new FakeStore();
        store.Seeded = HistoryWith(5, 5);
        var reader = new MonitoringHistoryReader(store, new MonitoringHistoryOptions(), new FixedClock());

        MonitoringHistoryReadResult result = await reader.ReadAsync(60);

        Assert.Equal(MonitoringHistoryReadResult.Disabled, result.State);
        Assert.Null(result.ErrorType);
        Assert.Empty(result.History.Points);
        Assert.Empty(result.History.Events);
        Assert.Equal(0, store.ReadCalls);
    }

    [Fact]
    public async Task FailingStoreReportsUnavailableWithSafeErrorTypeOnly()
    {
        var store = new FakeStore { ThrowOnRead = true };
        var reader = new MonitoringHistoryReader(store, EnabledOptions(), new FixedClock());

        MonitoringHistoryReadResult result = await reader.ReadAsync(60);

        Assert.Equal(MonitoringHistoryReadResult.Unavailable, result.State);
        Assert.Equal(nameof(InvalidOperationException), result.ErrorType);
        Assert.Empty(result.History.Points);
        Assert.Empty(result.History.Events);
        Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task EnabledButUnconfiguredReaderReportsUnavailableWithoutTouchingTheStore()
    {
        var store = new FakeStore();
        var options = new MonitoringHistoryOptions { Enabled = true, ConnectionString = null };
        var reader = new MonitoringHistoryReader(store, options, new FixedClock());

        MonitoringHistoryReadResult result = await reader.ReadAsync(60);

        Assert.Equal(MonitoringHistoryReadResult.Unavailable, result.State);
        Assert.Equal(nameof(InvalidOperationException), result.ErrorType);
        Assert.Equal(0, store.ReadCalls);
    }

    [Fact]
    public async Task ReadableEmptyStoreReportsEmptyAndSeededStoreReportsOk()
    {
        var emptyReader = new MonitoringHistoryReader(new FakeStore(), EnabledOptions(), new FixedClock());
        MonitoringHistoryReadResult empty = await emptyReader.ReadAsync(60);
        Assert.Equal(MonitoringHistoryReadResult.Empty, empty.State);
        Assert.Null(empty.ErrorType);

        var seededStore = new FakeStore { Seeded = HistoryWith(2, 1) };
        var okReader = new MonitoringHistoryReader(seededStore, EnabledOptions(), new FixedClock());
        MonitoringHistoryReadResult ok = await okReader.ReadAsync(60);
        Assert.Equal(MonitoringHistoryReadResult.Ok, ok.State);
        Assert.Null(ok.ErrorType);
        Assert.Equal(2, ok.History.Points.Count);
    }

    [Fact]
    public async Task InternalReadTimeoutIsUnavailableNotCallerCancellation()
    {
        var store = new FakeStore { ReadException = new TaskCanceledException("Host=unused;Password=SECRET") };
        var reader = new MonitoringHistoryReader(store, EnabledOptions(), new FixedClock());

        MonitoringHistoryReadResult result = await reader.ReadAsync(60, CancellationToken.None);

        Assert.Equal(MonitoringHistoryReadResult.Unavailable, result.State);
        Assert.Equal(nameof(TaskCanceledException), result.ErrorType);
        Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(result));
    }

    [Fact]
    public async Task UnavailableReadLogsOnlyTheSafeErrorType()
    {
        var logger = new CapturingLogger<MonitoringHistoryReader>();
        var reader = new MonitoringHistoryReader(
            new FakeStore { ThrowOnRead = true }, EnabledOptions(), new FixedClock(), logger);

        _ = await reader.ReadAsync(60);

        string logged = Assert.Single(logger.Messages);
        Assert.Contains(nameof(InvalidOperationException), logged, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=", logged, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-5, 60)]
    [InlineData(120, 120)]
    [InlineData(999999, 43200)]
    public async Task ReadWindowIsClampedAndDefaultsToOneHour(int minutes, int expectedMinutes)
    {
        var store = new FakeStore();
        var reader = new MonitoringHistoryReader(store, EnabledOptions(), new FixedClock());

        _ = await reader.ReadAsync(minutes);

        Assert.Equal(Now, store.LastTo);
        Assert.Equal(Now.AddMinutes(-expectedMinutes), store.LastFrom);
    }

    [Fact]
    public async Task ReaderBoundsOversizedStoreResultsToTheMostRecentItems()
    {
        var store = new FakeStore();
        store.Seeded = HistoryWith(10, 5);
        var options = new MonitoringHistoryOptions
        {
            Enabled = true,
            ConnectionString = "unused",
            MaxPoints = 3,
            MaxEvents = 2
        };
        var reader = new MonitoringHistoryReader(store, options, new FixedClock());

        MonitoringHistoryReadResult result = await reader.ReadAsync(60);
        MonitoringHistory history = result.History;

        Assert.Equal(MonitoringHistoryReadResult.Ok, result.State);
        Assert.Equal(3, history.Points.Count);
        Assert.Equal(Now.AddMinutes(-2), history.Points[0].MeasuredAtUtc);
        Assert.Equal(2, history.Events.Count);
        Assert.Equal(Now.AddMinutes(-1), history.Events[0].AtUtc);
    }

    [Fact]
    public async Task CallerCancellationPropagatesFromTheReader()
    {
        var reader = new MonitoringHistoryReader(
            new FakeStore(), EnabledOptions(), new FixedClock());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(60, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void FirstObservedPointIsABaselineNotATransition()
    {
        Assert.Empty(MonitoringHistoryEventRules.Transitions(null, Point(Now, true, true, Started)));
    }

    [Fact]
    public void UnchangedPointsProduceNoEvents()
    {
        MonitoringHistoryPoint previous = Point(Now.AddMinutes(-1), true, false, Started);
        Assert.Empty(MonitoringHistoryEventRules.Transitions(previous, Point(Now, true, false, Started)));
    }

    [Fact]
    public void ServiceDatabaseAndProcessTransitionsAreReportedOnceEach()
    {
        MonitoringHistoryPoint previous = Point(Now.AddMinutes(-1), true, true, Started);

        IReadOnlyList<MonitoringHistoryEvent> serviceDown =
            MonitoringHistoryEventRules.Transitions(previous, Point(Now, false, true, Started));
        Assert.Equal([new MonitoringHistoryEvent(Now, "service", "unavailable")], serviceDown);

        IReadOnlyList<MonitoringHistoryEvent> databaseUnknown =
            MonitoringHistoryEventRules.Transitions(previous, Point(Now, true, null, Started));
        Assert.Equal([new MonitoringHistoryEvent(Now, "database", "unknown")], databaseUnknown);

        IReadOnlyList<MonitoringHistoryEvent> restarted =
            MonitoringHistoryEventRules.Transitions(previous, Point(Now, true, true, Started.AddMinutes(30)));
        Assert.Equal([new MonitoringHistoryEvent(Now, "process", "restarted")], restarted);
    }

    [Fact]
    public async Task WorkerSampleAppendsTheRealMetricsPoint()
    {
        var store = new FakeStore();
        MonitoringHistoryWorker worker = CreateWorker(store);

        MonitoringHistoryPoint point = await worker.SampleOnceAsync(CancellationToken.None);
        MonitoringHistoryPoint second = await worker.SampleOnceAsync(CancellationToken.None);

        Assert.Equal(2, store.Points.Count);
        Assert.Equal(point, store.Points[0]);
        Assert.Equal(second, store.Points[1]);
        Assert.True(point.ServiceAvailable);
        Assert.Null(point.DatabaseReady);
        Assert.Null(point.ResponseMs);
        Assert.Equal(Now, point.MeasuredAtUtc);
        Assert.Empty(store.Events);
        // Each sample must reach the store as one atomic point+events append.
        Assert.Equal(2, store.Samples.Count);
        Assert.Equal(point, store.Samples[0].Point);
        Assert.Equal(second, store.Samples[1].Point);
    }

    [Fact]
    public async Task FailedAtomicAppendStoresNothingAndDoesNotAdvanceTheBaseline()
    {
        var store = new FakeStore { ThrowOnAppend = true };
        MonitoringHistoryWorker worker = CreateWorker(store);

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => worker.SampleOnceAsync(CancellationToken.None));
        Assert.Empty(store.Points);
        Assert.Empty(store.Events);
        Assert.Empty(store.Samples);

        store.ThrowOnAppend = false;
        MonitoringHistoryPoint point = await worker.SampleOnceAsync(CancellationToken.None);
        Assert.Equal(point, Assert.Single(store.Points));
        Assert.Equal(point, Assert.Single(store.Samples).Point);
        Assert.Empty(store.Samples[0].Transitions);
    }

    [Fact]
    public async Task WorkerSampleCopiesIndependentDetailSourcesAndKeepsCorePoint()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "last-external-success.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "recovery-v2.json"),
                """{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","backupSizeBytes":4096,"backupDurationSeconds":30}""");
            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Monitoring:EvidenceDirectory"] = directory.FullName,
                    ["Monitoring:StoragePath"] = directory.FullName
                }).Build();
            var details = new MonitoringDetailsReader(configuration, new FixedClock());
            var store = new FakeStore();
            var worker = new MonitoringHistoryWorker(
                new MonitoringMetrics(configuration, new FixedClock()), store, EnabledOptions(), new FixedClock(),
                logger: null, detailsReader: details, performance: new MonitoringPerformance(new FixedClock()));

            MonitoringHistoryPoint point = await worker.SampleOnceAsync(CancellationToken.None);

            Assert.True(point.ServiceAvailable);
            // DbSizeBytes comes from the PostgreSQL probe (no factory here), so it
            // legitimately stays null while disk/http detail sources propagate.
            Assert.Null(point.DbSizeBytes);
            Assert.NotNull(point.DiskTotalBytes);
            Assert.NotNull(point.DiskFreeBytes);
            Assert.True(point.DiskFreeBytes <= point.DiskTotalBytes);
            Assert.Equal(0, point.HttpRequestCount);
            Assert.Equal(0, point.OfficeConnections);
            Assert.Null(point.HttpP95Ms);
            Assert.Null(point.HttpMeanMs);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExtensionIsDisabledByDefaultAndRegistersReaderAndWorker()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddLogging();
        services.AddMonitoringMetrics();
        services.AddMonitoringHistory();

        await using ServiceProvider provider = services.BuildServiceProvider();
        MonitoringHistoryOptions options = provider.GetRequiredService<MonitoringHistoryOptions>();
        Assert.False(options.Enabled);
        Assert.Null(options.ConnectionString);

        MonitoringHistoryReader reader = provider.GetRequiredService<MonitoringHistoryReader>();
        MonitoringHistoryReadResult result = await reader.ReadAsync(60);
        Assert.Equal(MonitoringHistoryReadResult.Disabled, result.State);
        Assert.Empty(result.History.Points);
        Assert.Empty(result.History.Events);

        Assert.Contains(
            provider.GetServices<IHostedService>(),
            worker => worker is MonitoringHistoryWorker);
    }

    [Fact]
    public void ExtensionParsesOptInTextbookConfigurationWithoutConnecting()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Monitoring:HistoryEnabled"] = "true",
                ["Monitoring:HistoryConnectionString"] = "Host=unused;Database=monitoring",
                ["Monitoring:HistorySampleIntervalSeconds"] = "5",
                ["Monitoring:HistoryMaxPoints"] = "999999"
            }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddMonitoringMetrics();
        services.AddMonitoringHistory();

        using ServiceProvider provider = services.BuildServiceProvider();
        MonitoringHistoryOptions options = provider.GetRequiredService<MonitoringHistoryOptions>();

        Assert.True(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(10), options.SampleInterval);
        Assert.Equal(10000, options.MaxPoints);
        Assert.Equal(TimeSpan.FromDays(30), options.Retention);
        _ = provider.GetRequiredService<MonitoringHistoryReader>();
    }

    private static MonitoringHistoryWorker CreateWorker(FakeStore store)
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();
        var metrics = new MonitoringMetrics(configuration, new FixedClock());
        return new MonitoringHistoryWorker(
            metrics, store, EnabledOptions(), new FixedClock());
    }

    private static MonitoringHistoryOptions EnabledOptions() => new()
    {
        Enabled = true,
        ConnectionString = "unused"
    };

    private static MonitoringHistoryPoint Point(
        DateTimeOffset at, bool serviceAvailable, bool? databaseReady, DateTimeOffset startedAtUtc) =>
        new(at, serviceAvailable, databaseReady, 12.5, 42.0, 1, startedAtUtc);

    private static MonitoringHistory HistoryWith(int points, int events) => new(
        Enumerable.Range(0, points)
            .Select(index => Point(Now.AddMinutes(-(points - 1 - index)), true, true, Started))
            .ToList(),
        Enumerable.Range(0, events)
            .Select(index => new MonitoringHistoryEvent(
                Now.AddMinutes(-(events - 1 - index)), "database", "ready"))
            .ToList());

    private sealed class FakeStore : IMonitoringHistoryStore
    {
        public List<MonitoringHistoryPoint> Points { get; } = [];

        public List<MonitoringHistoryEvent> Events { get; } = [];

        public List<(MonitoringHistoryPoint Point, IReadOnlyList<MonitoringHistoryEvent> Transitions)> Samples { get; } = [];

        public MonitoringHistory Seeded { get; set; } = MonitoringHistory.Empty;

        public bool ThrowOnRead { get; init; }

        public Exception? ReadException { get; init; }

        public bool ThrowOnAppend { get; set; }

        public int ReadCalls { get; private set; }

        public DateTimeOffset LastFrom { get; private set; }

        public DateTimeOffset LastTo { get; private set; }

        public Task EnsureSchemaAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<MonitoringHistoryPoint?> LatestPointAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(Points.LastOrDefault());

        public Task AppendSampleAsync(
            MonitoringHistoryPoint point,
            IReadOnlyList<MonitoringHistoryEvent> transitions,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ThrowOnAppend)
            {
                throw new InvalidOperationException("Host=unused;Password=SECRET");
            }

            Points.Add(point);
            Events.AddRange(transitions);
            Samples.Add((point, transitions));
            return Task.CompletedTask;
        }

        public Task<MonitoringHistory> ReadAsync(
            DateTimeOffset fromUtc,
            DateTimeOffset toUtc,
            int maxPoints,
            int maxEvents,
            CancellationToken cancellationToken)
        {
            ReadCalls++;
            LastFrom = fromUtc;
            LastTo = toUtc;
            if (ReadException is not null)
            {
                throw ReadException;
            }

            if (ThrowOnRead)
            {
                throw new InvalidOperationException("Host=unused;Password=SECRET");
            }

            return Task.FromResult(Seeded);
        }

        public Task PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
