using System.Globalization;
using Microsoft.Extensions.Configuration;
using Pencil2.Contracts;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringRecoveryJobsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task RecoveryReadsMatchedPolicyAndDrillWithTargets()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await WriteStandardEvidenceAsync(directory.FullName);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "backup-policy.json"),
                """{"schema":1,"measuredAtUtc":"2026-12-12T10:00:00Z","retentionDays":14,"encryption":"age","checksum":"sha256"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-11T06:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore-drill.json"),
                """{"schema":1,"measuredAtUtc":"2026-12-11T06:00:00Z","outageAtUtc":"2026-12-11T04:00:00Z","snapshotAtUtc":"2026-12-10T02:15:00Z","verifiedAtUtc":"2026-12-11T03:30:00Z","officesReadyAtUtc":"2026-12-11T05:30:00Z"}""");

            MonitoringRecoverySummary summary = await ReadRecoveryAsync(directory.FullName, rpoHours: "24", rtoMinutes: "120");

            Assert.Equal(Now.AddHours(-2), summary.LastExternalSuccessUtc);
            Assert.Equal(14, summary.RetentionDays);
            Assert.Equal("age", summary.Encryption);
            Assert.Equal("sha256", summary.Checksum);
            Assert.Equal(Now.AddHours(-2), summary.PolicyMeasuredAtUtc);
            Assert.Equal("snapshot", summary.DataAgeBasis);
            Assert.Equal((long)(Now - new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero)).TotalSeconds,
                summary.DataAgeSeconds);
            Assert.Equal(24, summary.RpoTargetHours);
            Assert.False(summary.RpoExceeded);
            Assert.Equal("timer-template", summary.ScheduleSource);
            Assert.Equal(new DateTimeOffset(2026, 12, 13, 2, 15, 0, TimeSpan.Zero), summary.NextBackupWindowStartUtc);
            Assert.Equal(new DateTimeOffset(2026, 12, 13, 2, 35, 0, TimeSpan.Zero), summary.NextBackupWindowEndUtc);

            RecoveryDrillSummary drill = Assert.IsType<RecoveryDrillSummary>(summary.Drill);
            Assert.Equal(25 * 3600 + 45 * 60, drill.RpoSeconds);
            Assert.Equal(90 * 60, drill.RtoSeconds);
            Assert.False(drill.RpoMet);
            Assert.True(drill.RtoMet);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InvalidPolicyDoesNotHideLastVerifiedBackup()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await WriteStandardEvidenceAsync(directory.FullName);
            const string valid = """{"schema":1,"measuredAtUtc":"2026-12-12T10:00:00Z","retentionDays":14,"encryption":"age","checksum":"sha256"}""";
            foreach (string invalid in new[]
            {
                valid.Replace("10:00:00", "13:00:00", StringComparison.Ordinal),
                valid.Replace("14", "0", StringComparison.Ordinal),
                valid.Replace("age", "none", StringComparison.Ordinal),
                valid.Replace("sha256", "other", StringComparison.Ordinal),
                valid[..^1] + ",\"retentionDays\":14}",
                valid[..^1] + ",\"path\":\"private\"}",
                valid + new string(' ', 4096)
            })
            {
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, "backup-policy.json"), invalid);
                MonitoringRecoverySummary summary = await ReadRecoveryAsync(directory.FullName);
                Assert.Null(summary.RetentionDays);
                Assert.Equal(Now.AddHours(-2), summary.LastExternalSuccessUtc);
                Assert.Equal(42, summary.BackupSizeBytes);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task RecoveryRejectsMismatchedPolicyAndOutOfOrderDrill()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await WriteStandardEvidenceAsync(directory.FullName);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "backup-policy.json"),
                """{"schema":1,"measuredAtUtc":"2026-12-12T09:00:00Z","retentionDays":14,"encryption":"age","checksum":"sha256"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-11T06:00:00Z"}""");
            // verifiedAtUtc after outageAtUtc breaks snapshot<=verified<=outage.
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore-drill.json"),
                """{"schema":1,"measuredAtUtc":"2026-12-11T06:00:00Z","outageAtUtc":"2026-12-11T04:00:00Z","snapshotAtUtc":"2026-12-11T02:00:00Z","verifiedAtUtc":"2026-12-11T05:00:00Z","officesReadyAtUtc":"2026-12-11T05:30:00Z"}""");

            MonitoringRecoverySummary summary = await ReadRecoveryAsync(directory.FullName);

            Assert.Null(summary.RetentionDays);
            Assert.Null(summary.Encryption);
            Assert.Null(summary.Checksum);
            Assert.Null(summary.PolicyMeasuredAtUtc);
            Assert.Equal(Now.AddHours(-2), summary.LastExternalSuccessUtc);
            Assert.Null(summary.Drill);
            Assert.Null(summary.RpoTargetHours);
            Assert.Null(summary.RtoTargetMinutes);
            Assert.Null(summary.RpoExceeded);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RecoveryUsesBackupStartEstimateAndUnapprovedTargetsStayNull()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "last-external-success.json"),
                """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "recovery-v2.json"),
                """{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","backupStartedAtUtc":"2026-12-12T08:00:00Z","backupSizeBytes":10}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore.json"),
                """{"status":"failed","measuredAtUtc":"2026-12-11T06:00:00Z"}""");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "restore-drill.json"),
                """{"schema":1,"measuredAtUtc":"2026-12-11T06:00:00Z","outageAtUtc":"2026-12-11T04:00:00Z","snapshotAtUtc":"2026-12-11T02:00:00Z","verifiedAtUtc":"2026-12-11T03:00:00Z","officesReadyAtUtc":"2026-12-11T05:00:00Z"}""");

            MonitoringRecoverySummary summary = await ReadRecoveryAsync(directory.FullName, rpoHours: "not-a-number");

            Assert.Equal("backup-started-estimate", summary.DataAgeBasis);
            Assert.Equal((long)(Now - new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero)).TotalSeconds,
                summary.DataAgeSeconds);
            Assert.Null(summary.RpoTargetHours);
            Assert.Null(summary.RpoExceeded);
            Assert.Null(summary.Drill);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("2026-12-12T01:00:00Z", "2026-12-12T02:15:00Z")]
    [InlineData("2026-12-12T02:20:00Z", "2026-12-12T02:15:00Z")]
    [InlineData("2026-12-12T02:36:00Z", "2026-12-13T02:15:00Z")]
    public void NextBackupWindowFollowsTimerTemplate(string nowText, string expectedStartText)
    {
        var now = DateTimeOffset.Parse(nowText, CultureInfo.InvariantCulture);
        var (start, end) = MonitoringRecoveryReader.NextBackupWindow(now);
        Assert.Equal(DateTimeOffset.Parse(expectedStartText, CultureInfo.InvariantCulture), start);
        Assert.Equal(start.AddMinutes(20), end);
    }

    [Fact]
    public void PurgeMetricsDistinguishUnknownPartialFailedAndWaiting()
    {
        var clock = new FakeClock(Now);
        var metrics = new BackgroundJobMetrics(clock);

        PurgeJobSummary unknown = metrics.ReadPurge();
        Assert.Equal("unknown", unknown.Status);
        Assert.Null(unknown.LastOutcome);
        Assert.Null(unknown.ScannedCount);

        metrics.BeginPurgeAttempt(1);
        Assert.Equal("running", metrics.ReadPurge().Status);
        metrics.RecordPurgeResult(new StagedUploadPurgeResult(
            ScannedCount: 10, PurgedCount: 7, AlreadyPurgedCount: 1, MissingFileCount: 1,
            DeletedFileCount: 6, BytesReclaimed: 1234, FileDeleteFailureCount: 1,
            RowDeleteFailureCount: 0, InvalidExpiryCount: 0, NotYetDueCount: 0,
            InvalidPathCount: 0, BatchCount: 2));
        clock.Advance(TimeSpan.FromSeconds(90));
        metrics.CompletePurgeCycle();

        PurgeJobSummary partial = metrics.ReadPurge();
        Assert.Equal("partial", partial.Status);
        Assert.Equal("partial", partial.LastOutcome);
        Assert.Equal(90, partial.LastDurationSeconds);
        Assert.Equal(7, partial.PurgedCount);
        Assert.Equal(1, partial.Attempts);

        metrics.RecordWaiting(TimeSpan.FromMinutes(15));
        PurgeJobSummary waiting = metrics.ReadPurge();
        Assert.Equal("waiting", waiting.Status);
        Assert.Equal("partial", waiting.LastOutcome);
        Assert.Equal(Now.AddSeconds(90).AddMinutes(15), waiting.NextExpectedAtUtc);

        metrics.BeginPurgeAttempt(1);
        metrics.FailPurgeAttempt(1, willRetry: true);
        Assert.Equal("retrying", metrics.ReadPurge().Status);
        metrics.BeginPurgeAttempt(2);
        metrics.FailPurgeAttempt(2, willRetry: false);
        PurgeJobSummary failed = metrics.ReadPurge();
        Assert.Equal("failed", failed.Status);
        Assert.Equal("failed", failed.LastOutcome);
        Assert.Equal(2, failed.Attempts);
    }

    [Fact]
    public void OfficeQueueCountsReplacePerOfficeAndExpireWithPresence()
    {
        var clock = new FakeClock(Now);
        var metrics = new OfficeMetrics(clock);
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Version version = new(1, 0, 0);

        Assert.Null(metrics.ReadQueueCounts());

        metrics.Record(new OfficeReport(first, [])
        {
            ImportQueue = new OfficeImportQueueCounts(Pending: 2, Committed: 1)
        }, "hash-a", version);
        // Replacement, not accumulation, for the same office.
        metrics.Record(new OfficeReport(first, [])
        {
            ImportQueue = new OfficeImportQueueCounts(Pending: 5, Uncertain: 1)
        }, "hash-a", version);
        metrics.Record(new OfficeReport(second, [])
        {
            ImportQueue = new OfficeImportQueueCounts(Pending: 1, Failed: 3)
        }, "hash-b", version);
        // An older-client report without the optional snapshot adds no queue data.
        metrics.Record(new OfficeReport(Guid.NewGuid(), []), "hash-c", version);

        OfficeQueueSummary summary = Assert.IsType<OfficeQueueSummary>(metrics.ReadQueueCounts());
        Assert.Equal(2, summary.ReportingOffices);
        Assert.Equal(6, summary.Pending);
        Assert.Equal(1, summary.Uncertain);
        Assert.Equal(3, summary.Failed);
        Assert.Null(summary.Previewing);

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Null(metrics.ReadQueueCounts());
    }

    private static async Task WriteStandardEvidenceAsync(string directory)
    {
        await File.WriteAllTextAsync(Path.Combine(directory, "last-external-success.json"),
            """{"status":"ok","measuredAtUtc":"2026-12-12T10:00:00Z"}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "recovery-v2.json"),
            """{"schema":"pencil2.recovery.v2","measuredAtUtc":"2026-12-12T10:00:00Z","snapshotAtUtc":"2026-12-12T09:00:00Z","backupStartedAtUtc":"2026-12-12T08:30:00Z","backupSizeBytes":42,"backupDurationSeconds":60}""");
    }

    private static Task<MonitoringRecoverySummary> ReadRecoveryAsync(
        string evidenceDirectory, string? rpoHours = null, string? rtoMinutes = null) =>
        MonitoringRecoveryReader.ReadAsync(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Monitoring:EvidenceDirectory"] = evidenceDirectory,
                ["Monitoring:RpoHours"] = rpoHours,
                ["Monitoring:RtoMinutes"] = rtoMinutes
            }).Build(),
            Now, CancellationToken.None);

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan amount) => _now += amount;
    }
}
