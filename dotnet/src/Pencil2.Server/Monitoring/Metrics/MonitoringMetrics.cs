using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Monitoring;

public sealed class MonitoringMetrics(
    IConfiguration configuration,
    TimeProvider clock,
    IDbContextFactory<Pencil2DbContext>? dbFactory = null)
{
    private readonly DateTimeOffset _startedAtUtc = GetProcessStartUtc();
    private long _errorCount;

    internal void CountServerError() => Interlocked.Increment(ref _errorCount);

    internal DateTimeOffset StartedAtUtc => _startedAtUtc;

    public async Task<MonitoringSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (bool? databaseReady, double? responseMs) = await ProbeDatabaseAsync(cancellationToken)
            .ConfigureAwait(false);
        double? storageUsed = ReadStorageUsed(configuration["Monitoring:StoragePath"]);
        DateTimeOffset measuredAt = clock.GetUtcNow().ToUniversalTime();
        string? evidenceDirectory = configuration["Monitoring:EvidenceDirectory"];
        Task<MonitoringEvidence> local = MonitoringEvidenceReader.ReadAsync(
            evidenceDirectory, "local.json", measuredAt, measuredAt.AddHours(-25), cancellationToken);
        Task<MonitoringEvidence> external = MonitoringEvidenceReader.ReadAsync(
            evidenceDirectory, "external.json", measuredAt, measuredAt.AddHours(-24), cancellationToken);
        Task<MonitoringEvidence> restore = MonitoringEvidenceReader.ReadAsync(
            evidenceDirectory, "restore.json", measuredAt, measuredAt.AddMonths(-3), cancellationToken);
        await Task.WhenAll(local, external, restore).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return new MonitoringSnapshot(
            measuredAt, true, databaseReady, responseMs, storageUsed, Interlocked.Read(ref _errorCount),
            _startedAtUtc, await local.ConfigureAwait(false), await external.ConfigureAwait(false),
            await restore.ConfigureAwait(false));
    }

    private async Task<(bool? Ready, double? ResponseMs)> ProbeDatabaseAsync(CancellationToken cancellationToken)
    {
        if (dbFactory is null)
        {
            return (null, null);
        }

        using var probeDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeDeadline.CancelAfter(TimeSpan.FromSeconds(2));
        long started = Stopwatch.GetTimestamp();
        bool ready;
        try
        {
            await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(probeDeadline.Token)
                .ConfigureAwait(false);
            DbConnection connection = db.Database.GetDbConnection();
            await connection.OpenAsync(probeDeadline.Token).ConfigureAwait(false);
            await using DbCommand probe = connection.CreateCommand();
            // Mirror the core schema check in readiness without fetching school data.
            probe.CommandText = "SELECT 1 FROM school_years LIMIT 1";
            probe.CommandTimeout = 2;
            _ = await probe.ExecuteScalarAsync(probeDeadline.Token).ConfigureAwait(false);
            ready = !probeDeadline.IsCancellationRequested;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
            or OperationCanceledException)
        {
            ready = false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return (ready, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private static double? ReadStorageUsed(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return null;
        }

        try
        {
            if (!Path.IsPathFullyQualified(configuredPath) || !Directory.Exists(configuredPath))
            {
                return null;
            }

            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredPath));
            // Use the deepest containing mount, including bind mounts on Linux.
            DriveInfo? drive = DriveInfo.GetDrives()
                .Where(candidate => IsOnDrive(path, candidate.Name))
                .MaxBy(candidate => candidate.Name.Length);
            if (drive is null)
            {
                return null;
            }

            long totalBytes = drive.TotalSize;
            long freeBytes = drive.TotalFreeSpace;
            return totalBytes > 0 && freeBytes >= 0 && freeBytes <= totalBytes
                ? 100d * (totalBytes - freeBytes) / totalBytes
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static bool IsOnDrive(string path, string driveName)
    {
        string mountPath = Path.TrimEndingDirectorySeparator(driveName);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string prefix = Path.EndsInDirectorySeparator(mountPath)
            ? mountPath
            : mountPath + Path.DirectorySeparatorChar;
        return path.Equals(mountPath, comparison) || path.StartsWith(prefix, comparison);
    }

    private static DateTimeOffset GetProcessStartUtc()
    {
        using var process = Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }
}
