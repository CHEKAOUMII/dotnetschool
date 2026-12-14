using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringDetailsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] ExpectedFields =
    [
        "backupDurationSeconds", "backupSizeBytes", "backupStartedAtUtc", "cpuPercent", "dbActive", "dbBlocked",
        "dbCacheHitPercent", "dbConnections", "dbDeadlocks", "dbLastAutovacuumUtc",
        "dbLongestQueryMs", "dbMaxConnections", "dbSizeBytes", "dbWaiting", "diskFreeBytes",
        "diskTotalBytes", "jobStartedAtUtc", "jobStatus", "lastExternalSuccessUtc",
        "memoryLimitBytes", "memoryUsedBytes", "restoreDurationSeconds", "snapshotAtUtc", "externalProbes"
    ];

    [Fact]
    public async Task MissingSourcesSerializeEveryNullableFieldAsNullExceptLocalMemory()
    {
        MonitoringDetails details = await CreateReader().ReadAsync();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(details));
        JsonElement root = json.RootElement;

        Assert.Equal(
            ExpectedFields.Order(StringComparer.Ordinal),
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        foreach (string name in ExpectedFields)
        {
            if (name is "memoryUsedBytes" or "memoryLimitBytes")
            {
                continue;
            }

            Assert.Equal(JsonValueKind.Null, root.GetProperty(name).ValueKind);
        }

        // Memory comes from the cgroup or this process, so it may be present even with
        // nothing configured; when present it must be a real positive reading.
        if (details.MemoryUsedBytes is not null)
        {
            Assert.True(details.MemoryUsedBytes > 0);
        }

        if (details.MemoryLimitBytes is not null)
        {
            Assert.True(details.MemoryLimitBytes > 0);
        }

        Assert.All(
            new long?[]
            {
                details.DbSizeBytes, details.DbConnections, details.DbMaxConnections, details.DbActive,
                details.DbWaiting, details.DbDeadlocks, details.DbBlocked
            },
            value => Assert.Null(value));
        Assert.Null(details.DbCacheHitPercent);
        Assert.Null(details.DbLongestQueryMs);
        Assert.Null(details.DbLastAutovacuumUtc);
    }

    [Fact]
    public async Task ReadsValidLegacyEvidenceSidecarAndConfiguredDisk()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "last-external-success.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "job.json"),
                """{"status":"running","startedAtUtc":"2026-12-12T11:00:00Z","measuredAtUtc":"2026-12-12T11:30:00+00:00"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "recovery-v2.json"),
                """{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T09:00:00Z","backupSizeBytes":12345,"backupDurationSeconds":61.5,"restoreDurationSeconds":900}""");

            MonitoringDetails details = await CreateReader(directory.FullName, directory.FullName).ReadAsync();

            Assert.Equal(Now.AddHours(-2), details.LastExternalSuccessUtc);
            Assert.Equal("running", details.JobStatus);
            Assert.Equal(Now.AddHours(-1), details.JobStartedAtUtc);
            Assert.Equal(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero), details.SnapshotAtUtc);
            Assert.Equal(12345, details.BackupSizeBytes);
            Assert.Equal(61.5, details.BackupDurationSeconds);
            Assert.Equal(900, details.RestoreDurationSeconds);
            Assert.NotNull(details.DiskTotalBytes);
            Assert.NotNull(details.DiskFreeBytes);
            Assert.True(details.DiskTotalBytes > 0);
            Assert.InRange(details.DiskFreeBytes!.Value, 0, details.DiskTotalBytes!.Value);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"status":"failed","measuredAtUtc":"2026-12-12T10:00:00Z"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T12:00:01Z"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00+01:00"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00"}""")]
    [InlineData("""{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z","extra":1}""")]
    [InlineData("""{"status":"ok","status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""")]
    [InlineData("""{"status":"ok"}""")]
    [InlineData("malformed")]
    [InlineData("")]
    public async Task InvalidLastExternalSuccessBecomesNull(string contents)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory.FullName, "last-external-success.json"), contents);

            MonitoringDetails details = await CreateReader(directory.FullName).ReadAsync();

            Assert.Null(details.LastExternalSuccessUtc);
            Assert.Null(details.JobStatus);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"status":"done","startedAtUtc":"2026-12-12T11:00:00Z","measuredAtUtc":"2026-12-12T11:30:00Z"}""")]
    [InlineData("""{"status":"running","startedAtUtc":"2026-12-12T11:30:01Z","measuredAtUtc":"2026-12-12T11:30:00Z"}""")]
    [InlineData("""{"status":"running","startedAtUtc":"2026-12-12T11:00:00+01:00","measuredAtUtc":"2026-12-12T11:30:00Z"}""")]
    [InlineData("""{"status":"running","startedAtUtc":"2026-12-12T11:00:00Z","measuredAtUtc":"2026-12-12T12:00:01Z"}""")]
    [InlineData("""{"status":"running","startedAtUtc":"2026-12-12T11:00:00Z"}""")]
    [InlineData("""{"status":"running","startedAtUtc":"2026-12-12T11:00:00Z","measuredAtUtc":"2026-12-12T11:30:00Z","note":"x"}""")]
    public async Task InvalidJobBecomesNullWithoutDiscardingValidLastExternalSuccess(string contents)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "last-external-success.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "job.json"), contents);

            MonitoringDetails details = await CreateReader(directory.FullName).ReadAsync();

            Assert.Equal(Now.AddHours(-2), details.LastExternalSuccessUtc);
            Assert.Null(details.JobStatus);
            Assert.Null(details.JobStartedAtUtc);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"schema":"other","measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T09:00:00Z","backupSizeBytes":1}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T12:00:01Z","snapshotAtUtc":"2026-12-12T09:00:00Z"}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T11:36:00Z"}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T11:35:00+02:00","snapshotAtUtc":"2026-12-12T09:00:00Z"}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","backupSizeBytes":-1}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","backupSizeBytes":1.5}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","backupDurationSeconds":-0.5}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","restoreDurationSeconds":"900"}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T09:00:00Z"}""")]
    [InlineData("""{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T09:00:00Z","unexpected":true}""")]
    [InlineData("""{"measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T09:00:00Z"}""")]
    public async Task InvalidSidecarBecomesAllNullWithoutDiscardingLegacyEvidence(string contents)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "last-external-success.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "job.json"),
                """{"status":"ok","startedAtUtc":"2026-12-12T08:00:00Z","measuredAtUtc":"2026-12-12T08:30:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "recovery-v2.json"), contents);

            MonitoringDetails details = await CreateReader(directory.FullName).ReadAsync();

            Assert.Equal(Now.AddHours(-2), details.LastExternalSuccessUtc);
            Assert.Equal("ok", details.JobStatus);
            Assert.Null(details.SnapshotAtUtc);
            Assert.Null(details.BackupSizeBytes);
            Assert.Null(details.BackupDurationSeconds);
            Assert.Null(details.RestoreDurationSeconds);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task IndependentAvailabilityRejectsImpossibleCountsAndMarksOldEvidence()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(directory.FullName, "external-probes.json");
            const string valid = """{"measuredAtUtc":"2026-12-12T11:40:00Z","completed":2,"healthSuccess":2,"readySuccess":1,"healthOk":true,"readyOk":false}""";
            await File.WriteAllTextAsync(path, valid);
            var reader = CreateReader(directory.FullName);
            var sample = Assert.IsType<ExternalProbeSummary>((await reader.ReadAsync()).ExternalProbes);
            Assert.True(sample.Stale);
            Assert.True(sample.HealthOk);
            Assert.False(sample.ReadyOk);
            await File.WriteAllTextAsync(path, valid.Replace("Success\":2", "Success\":3", StringComparison.Ordinal));
            Assert.Null((await reader.ReadAsync()).ExternalProbes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task VerifiedArchiveStartIsNotMistakenForASnapshot()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "recovery-v2.json"),
                """{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","backupStartedAtUtc":"2026-12-12T09:00:00Z","backupSizeBytes":400}""");
            var reader = CreateReader(directory.FullName);
            Assert.Null((await reader.ReadAsync()).BackupStartedAtUtc);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "last-external-success.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
            var result = await reader.ReadAsync();
            Assert.Equal(Now.AddHours(-3), result.BackupStartedAtUtc);
            Assert.Null(result.SnapshotAtUtc);
            Assert.Equal(400, result.BackupSizeBytes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OversizedAndRelativeEvidencePathsBecomeNull()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            const string valid = """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""";
            await File.WriteAllTextAsync(
                Path.Combine(directory.FullName, "last-external-success.json"), valid.PadRight(1025));

            MonitoringDetails oversized = await CreateReader(directory.FullName).ReadAsync();
            Assert.Null(oversized.LastExternalSuccessUtc);

            MonitoringDetails relative = await CreateReader("evidence", "missing-storage").ReadAsync();
            Assert.Null(relative.LastExternalSuccessUtc);
            Assert.Null(relative.DiskFreeBytes);
            Assert.Null(relative.DiskTotalBytes);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task NonPostgreSqlFactoryYieldsNullDatabaseFieldsWithoutThrowing()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "test.db"),
                Pooling = false
            };
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(connectionString.ToString()).Options;

            MonitoringDetails details = await CreateReader(dbFactory: new TestDbFactory(options)).ReadAsync();

            Assert.Null(details.DbSizeBytes);
            Assert.Null(details.DbConnections);
            Assert.Null(details.DbMaxConnections);
            Assert.Null(details.DbActive);
            Assert.Null(details.DbWaiting);
            Assert.Null(details.DbDeadlocks);
            Assert.Null(details.DbCacheHitPercent);
            Assert.Null(details.DbLongestQueryMs);
            Assert.Null(details.DbBlocked);
            Assert.Null(details.DbLastAutovacuumUtc);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SecondReadReportsCpuOnlyAsRealBoundedAverageAndCallerCancellationPropagates()
    {
        var clock = new FixedClock();
        MonitoringDetailsReader reader = CreateReader(clock: clock);

        MonitoringDetails first = await reader.ReadAsync();
        Assert.Null(first.CpuPercent);
        clock.UtcNow = Now.AddMilliseconds(25);
        MonitoringDetails second = await reader.ReadAsync();
        if (second.CpuPercent is not null)
        {
            Assert.InRange(second.CpuPercent.Value, 0, 100);
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => reader.ReadAsync(new CancellationToken(canceled: true)));
    }

    private static MonitoringDetailsReader CreateReader(
        string? evidenceDirectory = null,
        string? storagePath = null,
        IDbContextFactory<Pencil2DbContext>? dbFactory = null,
        TimeProvider? clock = null)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Monitoring:EvidenceDirectory"] = evidenceDirectory,
                ["Monitoring:StoragePath"] = storagePath
            }).Build();
        return new MonitoringDetailsReader(configuration, clock ?? new FixedClock(), dbFactory);
    }

    private sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = Now;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    private sealed class TestDbFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }
}
