using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringPostgreSqlTests
{
    [PostgreSql19Fact]
    public async Task HistoryUpgradeKeepsLegacyPointsAndBothEndsOfTheThirtyDayWindow()
    {
        string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)
            ?? throw new InvalidOperationException("A disposable PostgreSQL 19 test server is required.");
        string name = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string cs = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, name);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ct = timeout.Token;
            var now = new DateTimeOffset(2026, 12, 13, 12, 1, 0, TimeSpan.Zero);
            var start = now.AddDays(-30);
            var store = new PostgreSqlMonitoringHistoryStore(cs);
            await using var connection = new NpgsqlConnection(cs);
            await connection.OpenAsync(ct);
            await using var seed = new NpgsqlCommand("""
                CREATE TABLE monitoring_history_points (
                    measured_at_utc timestamptz NOT NULL, service_available boolean NOT NULL,
                    database_ready boolean, response_ms double precision, storage_used_percent double precision,
                    error_count bigint NOT NULL, started_at_utc timestamptz NOT NULL,
                    PRIMARY KEY (measured_at_utc, started_at_utc));
                INSERT INTO monitoring_history_points
                  SELECT t, true, true, 10, 43, 0, @start
                  FROM generate_series(@start, @end - interval '1 minute', interval '1 minute') t;
                """, connection);
            seed.Parameters.AddWithValue("start", start);
            seed.Parameters.AddWithValue("end", now);
            await seed.ExecuteNonQueryAsync(ct);
            await store.EnsureSchemaAsync(ct);
            await store.EnsureSchemaAsync(ct);
            var last = new MonitoringHistoryPoint(now, true, true, 4.5, 60.5, 3, start)
            {
                CpuPercent = 18.5, MemoryUsedBytes = 3_500_000_000, MemoryLimitBytes = 8_000_000_000,
                DiskTotalBytes = 12_000_000_000, DiskFreeBytes = 4_740_000_000, DbSizeBytes = 5_000_000_000,
                DbConnections = 15, DbActive = 4, DbBlocked = 2, DbWaiting = 3,
                NetworkReceiveBytesPerSecond = 1024.75, NetworkSendBytesPerSecond = 200.5,
                HttpRequestCount = 1234, HttpErrorCount = 0, HttpP95Ms = 20.25, HttpMeanMs = 12.5, OfficeConnections = 7
            };
            await store.AppendSampleAsync(last, [], ct);
            Assert.Equal(last, await store.LatestPointAsync(now, ct));
            var window = await store.ReadAsync(start, now, 100, 10, ct);
            Assert.InRange(window.Points.Count, 3, 100);
            Assert.Equal(start, window.Points[0].MeasuredAtUtc);
            Assert.Equal(43d, window.Points[0].StorageUsedPercent);
            Assert.Null(window.Points[0].DbSizeBytes);
            Assert.Null(window.Points[0].HttpMeanMs);
            Assert.Null(window.Points[0].NetworkReceiveBytesPerSecond);
            Assert.Equal(last, window.Points[^1]);
            Assert.True(window.Points.Zip(window.Points.Skip(1)).All(pair => pair.First.MeasuredAtUtc < pair.Second.MeasuredAtUtc));
        }
        finally
        {
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(admin, name);
        }
    }

    [PostgreSql19Fact]
    public async Task DisposableDatabaseReportsStatsAndRetainsRealMeasurementsAcrossRestart()
    {
        string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)
            ?? throw new InvalidOperationException("A disposable PostgreSQL 19 test server is required.");
        string name = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string cs = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, name);
        try
        {
            var config = new ConfigurationBuilder().Build();
            var factory = Pencil2DbContextFactory.CreatePostgreSql(cs);
            // The real application initializes EF before serving the console. Keep first-use
            // model compilation out of the reader's two-second database probe deadline.
            await using (var setup = factory.CreateDbContext())
            {
                await setup.Database.OpenConnectionAsync();
            }
            var reader = new MonitoringDetailsReader(config, TimeProvider.System, factory);
            var stats = await reader.ReadAsync();
            Assert.True(stats.DbSizeBytes > 0);
            Assert.True(stats.DbConnections >= 1);
            Assert.True(stats.DbMaxConnections >= stats.DbConnections);
            Assert.NotNull(stats.DbWaiting);
            Assert.NotNull(stats.DbDeadlocks);

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ct = deadline.Token;
            var store = new PostgreSqlMonitoringHistoryStore(cs);
            await store.EnsureSchemaAsync(ct);
            var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
            var point = new MonitoringHistoryPoint(now.AddMinutes(-1), true, null, null, null, 0, now.AddHours(-1));
            var prior = point with { MeasuredAtUtc = now.AddDays(-31), StartedAtUtc = now.AddDays(-32) };
            var change = new MonitoringHistoryEvent(now, "database", "ready");
            await store.AppendSampleAsync(prior, [change with { AtUtc = prior.MeasuredAtUtc }], ct);
            await store.AppendSampleAsync(point, [change], ct);
            await store.AppendSampleAsync(point, [change], ct);
            await store.PurgeOlderThanAsync(now.AddDays(-30), ct);
            var reopened = new PostgreSqlMonitoringHistoryStore(cs);
            await reopened.EnsureSchemaAsync(ct);
            Assert.Equal(point, await reopened.LatestPointAsync(now, ct));
            var result = await reopened.ReadAsync(now.AddDays(-32), now, 100, 100, ct);
            Assert.Equal(point, Assert.Single(result.Points));
            Assert.Equal(change, Assert.Single(result.Events));
            var sampler = new MonitoringHistoryWorker(new MonitoringMetrics(config, TimeProvider.System),
                reopened, new MonitoringHistoryOptions(), TimeProvider.System, detailsReader: reader);
            var sample = await sampler.SampleOnceAsync(ct);
            Assert.True(sample.DbSizeBytes > 0);
            Assert.True(sample.DbConnections > 0);
            Assert.Null(sample.NetworkReceiveBytesPerSecond);
            Assert.Null(sample.HttpRequestCount);
        }
        finally
        {
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(admin, name);
        }
    }

    [PostgreSql19Fact]
    public async Task FailedSecondTransitionRollsBackThePointAndFirstTransition()
    {
        string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)
            ?? throw new InvalidOperationException("A disposable PostgreSQL 19 test server is required.");
        string name = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string cs = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, name);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var ct = timeout.Token;
            var store = new PostgreSqlMonitoringHistoryStore(cs);
            await store.EnsureSchemaAsync(ct);
            await using var connection = new NpgsqlConnection(cs);
            await connection.OpenAsync(ct);
            await using var constraint = new NpgsqlCommand(
                "ALTER TABLE monitoring_history_events ADD CHECK (kind <> 'database')", connection);
            await constraint.ExecuteNonQueryAsync(ct);
            var now = new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
            var point = new MonitoringHistoryPoint(now, true, false, 250, null, 0, now);
            MonitoringHistoryEvent[] events = [new(now, "process", "restarted"), new(now, "database", "not-ready")];

            var error = await Assert.ThrowsAsync<PostgresException>(() => store.AppendSampleAsync(point, events, ct));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            var window = await store.ReadAsync(now.AddMinutes(-1), now.AddMinutes(1), 10, 10, ct);
            Assert.Empty(window.Points);
            Assert.Empty(window.Events);
        }
        finally
        {
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(admin, name);
        }
    }
}
