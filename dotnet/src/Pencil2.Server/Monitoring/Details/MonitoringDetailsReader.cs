using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Singleton reader for <see cref="MonitoringDetails"/>. All sources are best-effort and
/// bounded: each independently fails to nulls (never invented values), caller cancellation
/// propagates, and the PostgreSQL probe group is capped by a short deadline. See
/// <see cref="MonitoringDetails"/> for the exact scope of every field.
/// </summary>
public sealed class MonitoringDetailsReader(
    IConfiguration configuration,
    TimeProvider clock,
    IDbContextFactory<Pencil2DbContext>? dbFactory = null)
{
    private static readonly TimeSpan DatabaseTimeout = TimeSpan.FromSeconds(2);
    private const int MaxCgroupBytes = 4096;

    // Activity counts are cluster-wide as visible to the application role; the probe
    // backend excludes itself only from the longest-active-query aggregate.
    private const string ActivitySql = """
        SELECT
          (SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend'),
          current_setting('max_connections')::integer,
          (SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend' AND state = 'active'),
          (SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend' AND wait_event_type = 'Lock'),
          (SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend'
              AND wait_event_type = 'Lock' AND cardinality(pg_blocking_pids(pid)) > 0),
          (SELECT max(extract(epoch FROM (clock_timestamp() - query_start)) * 1000.0)
             FROM pg_stat_activity
            WHERE backend_type = 'client backend' AND state = 'active' AND query_start IS NOT NULL AND pid <> pg_backend_pid())
        """;
    private const string DatabaseStatsSql = """
        SELECT deadlocks,
               CASE WHEN blks_hit + blks_read = 0 THEN NULL
                    ELSE 100.0 * blks_hit / (blks_hit + blks_read) END
          FROM pg_stat_database
         WHERE datname = current_database()
        """;
    private const string DatabaseSizeSql = "SELECT pg_database_size(current_database())";
    private const string LastAutovacuumSql =
        "SELECT max(last_autovacuum) FROM pg_stat_user_tables";

    private readonly object _cpuLock = new();
    private CpuSample? _lastCpu;

    public Task<MonitoringDetails> ReadAsync(CancellationToken cancellationToken = default) =>
        ReadCoreAsync(includeEvidence: true, cancellationToken);

    internal Task<MonitoringDetails> ReadHistoryResourcesAsync(CancellationToken cancellationToken) =>
        ReadCoreAsync(includeEvidence: false, cancellationToken);

    private async Task<MonitoringDetails> ReadCoreAsync(bool includeEvidence, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();

        (double? cpuPercent, long? memoryUsed, long? memoryLimit) = ReadResources(now);
        (long? diskFree, long? diskTotal) = ReadDisk(configuration["Monitoring:StoragePath"]);
        MonitoringEvidenceDetails evidence = includeEvidence ? await MonitoringDetailsEvidence.ReadAsync(
            configuration["Monitoring:EvidenceDirectory"], now, cancellationToken).ConfigureAwait(false)
            : MonitoringEvidenceDetails.Empty;
        var probes = includeEvidence ? await MonitoringDetailsEvidence.ReadProbesAsync(
            configuration["Monitoring:EvidenceDirectory"], now, cancellationToken).ConfigureAwait(false) : null;
        DatabaseDetails database = await ReadDatabaseAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        return new MonitoringDetails(
            cpuPercent, memoryUsed, memoryLimit, diskFree, diskTotal,
            database.SizeBytes, database.Connections, database.MaxConnections,
            database.Active, database.Waiting, database.Deadlocks,
            database.CacheHitPercent, database.LongestQueryMs, database.Blocked,
            database.LastAutovacuumUtc,
            evidence.LastExternalSuccessUtc, evidence.JobStatus, evidence.JobStartedAtUtc,
            evidence.BackupStartedAtUtc, evidence.SnapshotAtUtc, evidence.BackupSizeBytes,
            evidence.BackupDurationSeconds, evidence.RestoreDurationSeconds, probes);
    }

    private sealed record CpuSample(string Basis, DateTimeOffset AtUtc, long CpuMicroseconds, double Cores);

    private sealed record DatabaseDetails(
        long? SizeBytes,
        long? Connections,
        long? MaxConnections,
        long? Active,
        long? Waiting,
        long? Deadlocks,
        double? CacheHitPercent,
        double? LongestQueryMs,
        long? Blocked,
        DateTimeOffset? LastAutovacuumUtc)
    {
        internal static readonly DatabaseDetails Empty =
            new(null, null, null, null, null, null, null, null, null, null);
    }

    // --- Process/container resources -------------------------------------------------
    // Scope is chosen per read: cgroup (container) when its files are readable on Linux,
    // otherwise this process. Fields are never mixed across scopes within one result.

    private (double? CpuPercent, long? MemoryUsedBytes, long? MemoryLimitBytes) ReadResources(DateTimeOffset now)
    {
        if (OperatingSystem.IsLinux())
        {
            (double? CpuPercent, long? MemoryUsedBytes, long? MemoryLimitBytes)? cgroup =
                ReadCgroupResources(now);
            if (cgroup is not null)
            {
                return cgroup.Value;
            }
        }

        long? memoryUsed = null;
        double? cpuPercent = null;
        try
        {
            using Process process = Process.GetCurrentProcess();
            long workingSet = process.WorkingSet64;
            memoryUsed = workingSet > 0 ? workingSet : null;
            double cpuMicroseconds = process.TotalProcessorTime.TotalMilliseconds * 1000d;
            if (cpuMicroseconds >= 0 && double.IsFinite(cpuMicroseconds))
            {
                cpuPercent = UpdateCpuPercent(
                    "process", now, (long)cpuMicroseconds, Environment.ProcessorCount);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
            or NotSupportedException or System.Security.SecurityException)
        {
            return (null, memoryUsed, null);
        }

        return (cpuPercent, memoryUsed, null);
    }

    private (double? CpuPercent, long? MemoryUsedBytes, long? MemoryLimitBytes)? ReadCgroupResources(
        DateTimeOffset now)
    {
        // cgroup v2 (production containers).
        string? memoryCurrent = ReadSmallText("/sys/fs/cgroup/memory.current");
        string? cpuStat = ReadSmallText("/sys/fs/cgroup/cpu.stat");
        if (memoryCurrent is not null || cpuStat is not null)
        {
            long? memoryLimit = null;
            string? memoryMax = ReadSmallText("/sys/fs/cgroup/memory.max");
            if (memoryMax is not null && memoryMax.Trim() != "max")
            {
                memoryLimit = ParseNonNegativeInt64(memoryMax);
            }

            long? cpuUsage = ParseUsageUsec(cpuStat);
            double cores = ParseCpuMaxCores(ReadSmallText("/sys/fs/cgroup/cpu.max"));
            return (
                cpuUsage is null ? null : UpdateCpuPercent("cgroup2", now, cpuUsage.Value, cores),
                ParseNonNegativeInt64(memoryCurrent),
                memoryLimit);
        }

        // cgroup v1 fallback.
        string? usageBytes = ReadSmallText("/sys/fs/cgroup/memory/memory.usage_in_bytes");
        string? cpuUsageNs = ReadSmallText("/sys/fs/cgroup/cpu/cpuacct.usage");
        if (usageBytes is not null || cpuUsageNs is not null)
        {
            long? memoryLimit = null;
            long? limit = ParseNonNegativeInt64(
                ReadSmallText("/sys/fs/cgroup/memory/memory.limit_in_bytes"));
            // v1 reports a near-unlimited sentinel instead of a real limit when unset.
            if (limit is > 0 and < (1L << 62))
            {
                memoryLimit = limit;
            }

            long? usageNs = ParseNonNegativeInt64(cpuUsageNs);
            double cores = ParseCfsCores(
                ReadSmallText("/sys/fs/cgroup/cpu/cpu.cfs_quota_us"),
                ReadSmallText("/sys/fs/cgroup/cpu/cpu.cfs_period_us"));
            return (
                usageNs is null ? null : UpdateCpuPercent("cgroup1", now, usageNs.Value / 1000, cores),
                ParseNonNegativeInt64(usageBytes),
                memoryLimit);
        }

        return null;
    }

    private double? UpdateCpuPercent(string basis, DateTimeOffset now, long cpuMicroseconds, double cores)
    {
        lock (_cpuLock)
        {
            CpuSample? previous = _lastCpu;
            _lastCpu = new CpuSample(basis, now, cpuMicroseconds, cores);
            if (previous is null || previous.Basis != basis)
            {
                return null;
            }

            double wallSeconds = (now - previous.AtUtc).TotalSeconds;
            long cpuDelta = cpuMicroseconds - previous.CpuMicroseconds;
            if (wallSeconds <= 0 || cpuDelta < 0 || cores <= 0 || !double.IsFinite(cores))
            {
                return null;
            }

            double percent = 100d * (cpuDelta / 1_000_000d) / (wallSeconds * cores);
            return double.IsFinite(percent) && percent >= 0 ? Math.Min(percent, 100d) : null;
        }
    }

    private static string? ReadSmallText(string path)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: MaxCgroupBytes);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            char[] buffer = new char[MaxCgroupBytes];
            int read = reader.ReadBlock(buffer, 0, buffer.Length);
            return read == 0 ? null : new string(buffer, 0, read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static long? ParseNonNegativeInt64(string? text)
    {
        return text is not null
            && long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long value)
            && value >= 0
            ? value
            : null;
    }

    private static long? ParseUsageUsec(string? cpuStat)
    {
        if (cpuStat is null)
        {
            return null;
        }

        foreach (string line in cpuStat.Split('\n'))
        {
            if (line.StartsWith("usage_usec ", StringComparison.Ordinal))
            {
                return ParseNonNegativeInt64(line["usage_usec ".Length..]);
            }
        }

        return null;
    }

    private static double ParseCpuMaxCores(string? cpuMax)
    {
        if (cpuMax is not null)
        {
            string[] parts = cpuMax.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[0] != "max"
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long quota)
                && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long period)
                && quota > 0 && period > 0)
            {
                return quota / (double)period;
            }
        }

        return Environment.ProcessorCount;
    }

    private static double ParseCfsCores(string? quotaText, string? periodText)
    {
        if (long.TryParse(quotaText?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long quota)
            && long.TryParse(periodText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long period)
            && quota > 0 && period > 0)
        {
            return quota / (double)period;
        }

        return Environment.ProcessorCount;
    }

    // --- Disk -----------------------------------------------------------------------
    // Filesystem containing Monitoring:StoragePath (deepest matching mount), which in
    // the container deployment is the staged-uploads/data volume, not the host root.

    private static (long? FreeBytes, long? TotalBytes) ReadDisk(string? configuredPath)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return (null, null);
        }

        try
        {
            if (!Path.IsPathFullyQualified(configuredPath))
            {
                return (null, null);
            }

            string fullPath = Path.GetFullPath(configuredPath);
            string? root = Directory.Exists(fullPath)
                ? fullPath
                : File.Exists(fullPath) ? Path.GetDirectoryName(fullPath) : null;
            if (root is null)
            {
                return (null, null);
            }

            string path = Path.TrimEndingDirectorySeparator(root);
            DriveInfo? drive = DriveInfo.GetDrives()
                .Where(candidate => IsOnDrive(path, candidate.Name))
                .MaxBy(candidate => candidate.Name.Length);
            if (drive is null)
            {
                return (null, null);
            }

            long totalBytes = drive.TotalSize;
            long freeBytes = drive.TotalFreeSpace;
            return totalBytes > 0 && freeBytes >= 0 && freeBytes <= totalBytes
                ? (freeBytes, totalBytes)
                : (null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or System.Security.SecurityException)
        {
            return (null, null);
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

    // --- PostgreSQL ------------------------------------------------------------------
    // Four tiny aggregate queries, each independently failing to nulls so a permission
    // denial on one view (for example the database-size function) cannot discard the
    // others. Nothing but aggregate numbers/timestamps leaves the database: no query
    // text, user names, or row data is ever selected.

    private async Task<DatabaseDetails> ReadDatabaseAsync(CancellationToken cancellationToken)
    {
        if (dbFactory is null)
        {
            return DatabaseDetails.Empty;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(DatabaseTimeout);
        Pencil2DbContext db;
        try
        {
            db = await dbFactory.CreateDbContextAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
            or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return DatabaseDetails.Empty;
        }

        await using (db)
        {
            if (!db.Database.IsNpgsql())
            {
                return DatabaseDetails.Empty;
            }

            DbConnection connection = db.Database.GetDbConnection();
            try
            {
                await connection.OpenAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
                or OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return DatabaseDetails.Empty;
            }

            long? connections = null, maxConnections = null, active = null, waiting = null;
            long? blocked = null;
            double? longestQuery = null;
            object?[]? activity = await ReadRowAsync(
                connection, ActivitySql, deadline.Token, cancellationToken).ConfigureAwait(false);
            if (activity is { Length: 6 })
            {
                connections = ToInt64(activity[0]);
                maxConnections = ToInt64(activity[1]);
                active = ToInt64(activity[2]);
                waiting = ToInt64(activity[3]);
                blocked = ToInt64(activity[4]);
                longestQuery = ToDouble(activity[5]);
            }

            long? deadlocks = null;
            double? cacheHit = null;
            object?[]? stats = await ReadRowAsync(
                connection, DatabaseStatsSql, deadline.Token, cancellationToken).ConfigureAwait(false);
            if (stats is { Length: 2 })
            {
                deadlocks = ToInt64(stats[0]);
                cacheHit = ToDouble(stats[1]);
                if (cacheHit is < 0 or > 100)
                {
                    cacheHit = null;
                }
            }

            long? sizeBytes = null;
            object?[]? size = await ReadRowAsync(
                connection, DatabaseSizeSql, deadline.Token, cancellationToken).ConfigureAwait(false);
            if (size is { Length: 1 })
            {
                sizeBytes = ToInt64(size[0]);
                if (sizeBytes is < 0)
                {
                    sizeBytes = null;
                }
            }

            DateTimeOffset? lastAutovacuum = null;
            object?[]? autovacuum = await ReadRowAsync(
                connection, LastAutovacuumSql, deadline.Token, cancellationToken).ConfigureAwait(false);
            if (autovacuum is { Length: 1 })
            {
                lastAutovacuum = ToUtc(autovacuum[0]);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new DatabaseDetails(
                sizeBytes, connections, maxConnections, active, waiting, deadlocks,
                cacheHit, longestQuery, blocked, lastAutovacuum);
        }
    }

    private static async Task<object?[]?> ReadRowAsync(
        DbConnection connection, string sql, CancellationToken deadlineToken, CancellationToken callerToken)
    {
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 2;
            await using DbDataReader reader = await command.ExecuteReaderAsync(deadlineToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(deadlineToken).ConfigureAwait(false))
            {
                return null;
            }

            object[] values = new object[reader.FieldCount];
            _ = reader.GetValues(values);
            return values;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException or TimeoutException
            or OperationCanceledException)
        {
            callerToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static long? ToInt64(object? value)
    {
        try
        {
            return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static double? ToDouble(object? value)
    {
        try
        {
            if (value is null or DBNull)
            {
                return null;
            }

            double result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(result) ? result : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ToUtc(object? value)
    {
        return value switch
        {
            null or DBNull => null,
            DateTimeOffset dto => dto.ToUniversalTime(),
            DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc), TimeSpan.Zero),
            _ => null
        };
    }
}
