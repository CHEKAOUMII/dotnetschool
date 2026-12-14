using Npgsql;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// PostgreSQL-backed history in the dedicated monitoring store named by
/// <c>Monitoring:HistoryConnectionString</c>. Only aggregate measurements and
/// transition kinds/statuses are stored: no persons, credentials, request bodies,
/// or raw SQL. Every operation carries a short timeout so history work can never
/// stall the application; callers degrade to an empty, honest history on failure.
/// </summary>
public sealed class PostgreSqlMonitoringHistoryStore(string? connectionString) : IMonitoringHistoryStore
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(10);

    private const string CreatePointsTable = """
        CREATE TABLE IF NOT EXISTS monitoring_history_points (
            measured_at_utc timestamptz NOT NULL,
            service_available boolean NOT NULL,
            database_ready boolean NULL,
            response_ms double precision NULL,
            storage_used_percent double precision NULL,
            error_count bigint NOT NULL,
            started_at_utc timestamptz NOT NULL,
            cpu_percent double precision NULL,
            memory_used_bytes bigint NULL,
            memory_limit_bytes bigint NULL,
            db_size_bytes bigint NULL,
            db_connections bigint NULL,
            db_active bigint NULL,
            db_waiting bigint NULL,
            db_blocked bigint NULL,
            disk_free_bytes bigint NULL,
            disk_total_bytes bigint NULL,
            network_receive_bytes_per_second double precision NULL,
            network_send_bytes_per_second double precision NULL,
            http_request_count bigint NULL,
            http_error_count bigint NULL,
            http_p95_ms double precision NULL,
            office_connections bigint NULL,
            http_mean_ms double precision NULL,
            PRIMARY KEY (measured_at_utc, started_at_utc)
        )
        """;

    // Idempotent upgrade for stores created before the detail metrics existed.
    private const string UpgradePointsColumns = """
        ALTER TABLE monitoring_history_points
            ADD COLUMN IF NOT EXISTS cpu_percent double precision NULL,
            ADD COLUMN IF NOT EXISTS memory_used_bytes bigint NULL,
            ADD COLUMN IF NOT EXISTS memory_limit_bytes bigint NULL,
            ADD COLUMN IF NOT EXISTS db_size_bytes bigint NULL,
            ADD COLUMN IF NOT EXISTS db_connections bigint NULL,
            ADD COLUMN IF NOT EXISTS db_active bigint NULL,
            ADD COLUMN IF NOT EXISTS db_waiting bigint NULL,
            ADD COLUMN IF NOT EXISTS db_blocked bigint NULL,
            ADD COLUMN IF NOT EXISTS disk_free_bytes bigint NULL,
            ADD COLUMN IF NOT EXISTS disk_total_bytes bigint NULL,
            ADD COLUMN IF NOT EXISTS network_receive_bytes_per_second double precision NULL,
            ADD COLUMN IF NOT EXISTS network_send_bytes_per_second double precision NULL,
            ADD COLUMN IF NOT EXISTS http_request_count bigint NULL,
            ADD COLUMN IF NOT EXISTS http_error_count bigint NULL,
            ADD COLUMN IF NOT EXISTS http_p95_ms double precision NULL,
            ADD COLUMN IF NOT EXISTS office_connections bigint NULL,
            ADD COLUMN IF NOT EXISTS http_mean_ms double precision NULL
        """;

    private const string CreatePointsIndex = """
        CREATE INDEX IF NOT EXISTS ix_monitoring_history_points_measured
            ON monitoring_history_points (measured_at_utc)
        """;

    private const string CreateEventsTable = """
        CREATE TABLE IF NOT EXISTS monitoring_history_events (
            id bigserial PRIMARY KEY,
            at_utc timestamptz NOT NULL,
            kind text NOT NULL,
            status text NOT NULL
        )
        """;

    private const string CreateEventsIndex = """
        CREATE INDEX IF NOT EXISTS ix_monitoring_history_events_at
            ON monitoring_history_events (at_utc)
        """;

    private const string InsertPoint = """
        INSERT INTO monitoring_history_points
            (measured_at_utc, service_available, database_ready, response_ms,
             storage_used_percent, error_count, started_at_utc,
             cpu_percent, memory_used_bytes, memory_limit_bytes,
             db_size_bytes, db_connections, db_active, db_waiting, db_blocked,
             disk_free_bytes, disk_total_bytes,
             network_receive_bytes_per_second, network_send_bytes_per_second,
             http_request_count, http_error_count, http_p95_ms, office_connections, http_mean_ms)
        VALUES (@measured_at_utc, @service_available, @database_ready, @response_ms,
             @storage_used_percent, @error_count, @started_at_utc,
             @cpu_percent, @memory_used_bytes, @memory_limit_bytes,
             @db_size_bytes, @db_connections, @db_active, @db_waiting, @db_blocked,
             @disk_free_bytes, @disk_total_bytes,
             @network_receive_bytes_per_second, @network_send_bytes_per_second,
             @http_request_count, @http_error_count, @http_p95_ms, @office_connections, @http_mean_ms)
        ON CONFLICT (measured_at_utc, started_at_utc) DO NOTHING
        """;

    private const string InsertEvent = """
        INSERT INTO monitoring_history_events (at_utc, kind, status)
        VALUES (@at_utc, @kind, @status)
        """;

    // Anchor buckets to the requested window, reserving one place for the
    // newest actual observation. A sparse tail must not look artificially old.
    private const string SelectPoints = """
        WITH sampled AS (
            SELECT DISTINCT ON (floor(extract(epoch FROM (measured_at_utc - @from_utc)) / @bucket_seconds))
                measured_at_utc, started_at_utc
            FROM monitoring_history_points
            WHERE measured_at_utc BETWEEN @from_utc AND @to_utc
            ORDER BY floor(extract(epoch FROM (measured_at_utc - @from_utc)) / @bucket_seconds),
                     measured_at_utc, started_at_utc
            LIMIT (@max_points - 1)
        ), latest AS (
            SELECT measured_at_utc, started_at_utc
            FROM monitoring_history_points
            WHERE measured_at_utc BETWEEN @from_utc AND @to_utc
            ORDER BY measured_at_utc DESC, started_at_utc DESC LIMIT 1
        )
        SELECT
            measured_at_utc, service_available, database_ready, response_ms,
            storage_used_percent, error_count, started_at_utc,
            cpu_percent, memory_used_bytes, memory_limit_bytes,
            db_size_bytes, db_connections, db_active, db_waiting, db_blocked,
            disk_free_bytes, disk_total_bytes,
            network_receive_bytes_per_second, network_send_bytes_per_second,
            http_request_count, http_error_count, http_p95_ms, office_connections, http_mean_ms
        FROM monitoring_history_points
        JOIN (SELECT * FROM sampled UNION SELECT * FROM latest) AS selected
            USING (measured_at_utc, started_at_utc)
        ORDER BY measured_at_utc, started_at_utc
        """;

    private const string SelectEvents = """
        SELECT at_utc, kind, status
        FROM monitoring_history_events
        WHERE at_utc >= @from_utc AND at_utc <= @to_utc
        ORDER BY at_utc DESC
        LIMIT @max_events
        """;

    private const string DeleteOldPoints = """
        DELETE FROM monitoring_history_points WHERE measured_at_utc < @cutoff_utc
        """;

    private const string DeleteOldEvents = """
        DELETE FROM monitoring_history_events WHERE at_utc < @cutoff_utc
        """;

    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (string sql in new[] { CreatePointsTable, UpgradePointsColumns, CreatePointsIndex, CreateEventsTable, CreateEventsIndex })
        {
            await using var command = Command(connection, sql, cancellationToken);
            _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<MonitoringHistoryPoint?> LatestPointAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT measured_at_utc, service_available, database_ready, response_ms,
                   storage_used_percent, error_count, started_at_utc,
                   cpu_percent, memory_used_bytes, memory_limit_bytes,
                   db_size_bytes, db_connections, db_active, db_waiting, db_blocked,
                   disk_free_bytes, disk_total_bytes,
                   network_receive_bytes_per_second, network_send_bytes_per_second,
                   http_request_count, http_error_count, http_p95_ms, office_connections, http_mean_ms
            FROM monitoring_history_points
            WHERE measured_at_utc BETWEEN @cutoff AND @now
            ORDER BY measured_at_utc DESC LIMIT 1
            """;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(connection, sql, cancellationToken);
        command.Parameters.AddWithValue("cutoff", now.AddDays(-30));
        command.Parameters.AddWithValue("now", now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadPoint(reader) : null;
    }

    private static MonitoringHistoryPoint ReadPoint(NpgsqlDataReader reader) => new(
        reader.GetFieldValue<DateTimeOffset>(0), reader.GetBoolean(1),
        reader.IsDBNull(2) ? null : reader.GetBoolean(2),
        reader.IsDBNull(3) ? null : reader.GetDouble(3),
        reader.IsDBNull(4) ? null : reader.GetDouble(4),
        reader.GetInt64(5), reader.GetFieldValue<DateTimeOffset>(6))
    {
        CpuPercent = reader.IsDBNull(7) ? null : reader.GetDouble(7),
        MemoryUsedBytes = reader.IsDBNull(8) ? null : reader.GetInt64(8),
        MemoryLimitBytes = reader.IsDBNull(9) ? null : reader.GetInt64(9),
        DbSizeBytes = reader.IsDBNull(10) ? null : reader.GetInt64(10),
        DbConnections = reader.IsDBNull(11) ? null : reader.GetInt64(11),
        DbActive = reader.IsDBNull(12) ? null : reader.GetInt64(12),
        DbWaiting = reader.IsDBNull(13) ? null : reader.GetInt64(13),
        DbBlocked = reader.IsDBNull(14) ? null : reader.GetInt64(14),
        DiskFreeBytes = reader.IsDBNull(15) ? null : reader.GetInt64(15),
        DiskTotalBytes = reader.IsDBNull(16) ? null : reader.GetInt64(16),
        NetworkReceiveBytesPerSecond = reader.IsDBNull(17) ? null : reader.GetDouble(17),
        NetworkSendBytesPerSecond = reader.IsDBNull(18) ? null : reader.GetDouble(18),
        HttpRequestCount = reader.IsDBNull(19) ? null : reader.GetInt64(19),
        HttpErrorCount = reader.IsDBNull(20) ? null : reader.GetInt64(20),
        HttpP95Ms = reader.IsDBNull(21) ? null : reader.GetDouble(21),
        OfficeConnections = reader.IsDBNull(22) ? null : reader.GetInt64(22),
        HttpMeanMs = reader.IsDBNull(23) ? null : reader.GetDouble(23)
    };

    public async Task AppendSampleAsync(
        MonitoringHistoryPoint point,
        IReadOnlyList<MonitoringHistoryEvent> transitions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        // One transaction for the sample point and every transition it caused:
        // a crash or cancellation part-way can never leave a point whose events
        // are missing (or events describing a transition that was never sampled).
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        await using (var command = Command(connection, InsertPoint, cancellationToken, transaction))
        {
            AddPointParameters(command, point);
            // A retried sample already owns its transitions in the same committed transaction.
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                return;
            }
        }

        foreach (MonitoringHistoryEvent historyEvent in transitions)
        {
            await using var command = Command(connection, InsertEvent, cancellationToken, transaction);
            command.Parameters.AddWithValue("at_utc", historyEvent.AtUtc);
            command.Parameters.AddWithValue("kind", historyEvent.Kind);
            command.Parameters.AddWithValue("status", historyEvent.Status);
            _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddPointParameters(NpgsqlCommand command, MonitoringHistoryPoint point)
    {
        command.Parameters.AddWithValue("measured_at_utc", point.MeasuredAtUtc);
        command.Parameters.AddWithValue("service_available", point.ServiceAvailable);
        command.Parameters.AddWithValue("database_ready", (object?)point.DatabaseReady ?? DBNull.Value);
        command.Parameters.AddWithValue("response_ms", (object?)point.ResponseMs ?? DBNull.Value);
        command.Parameters.AddWithValue("storage_used_percent", (object?)point.StorageUsedPercent ?? DBNull.Value);
        command.Parameters.AddWithValue("error_count", point.ErrorCount);
        command.Parameters.AddWithValue("started_at_utc", point.StartedAtUtc);
        command.Parameters.AddWithValue("cpu_percent", (object?)point.CpuPercent ?? DBNull.Value);
        command.Parameters.AddWithValue("memory_used_bytes", (object?)point.MemoryUsedBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("memory_limit_bytes", (object?)point.MemoryLimitBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("db_size_bytes", (object?)point.DbSizeBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("db_connections", (object?)point.DbConnections ?? DBNull.Value);
        command.Parameters.AddWithValue("db_active", (object?)point.DbActive ?? DBNull.Value);
        command.Parameters.AddWithValue("db_waiting", (object?)point.DbWaiting ?? DBNull.Value);
        command.Parameters.AddWithValue("db_blocked", (object?)point.DbBlocked ?? DBNull.Value);
        command.Parameters.AddWithValue("disk_free_bytes", (object?)point.DiskFreeBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("disk_total_bytes", (object?)point.DiskTotalBytes ?? DBNull.Value);
        command.Parameters.AddWithValue("network_receive_bytes_per_second", (object?)point.NetworkReceiveBytesPerSecond ?? DBNull.Value);
        command.Parameters.AddWithValue("network_send_bytes_per_second", (object?)point.NetworkSendBytesPerSecond ?? DBNull.Value);
        command.Parameters.AddWithValue("http_request_count", (object?)point.HttpRequestCount ?? DBNull.Value);
        command.Parameters.AddWithValue("http_error_count", (object?)point.HttpErrorCount ?? DBNull.Value);
        command.Parameters.AddWithValue("http_p95_ms", (object?)point.HttpP95Ms ?? DBNull.Value);
        command.Parameters.AddWithValue("http_mean_ms", (object?)point.HttpMeanMs ?? DBNull.Value);
        command.Parameters.AddWithValue("office_connections", (object?)point.OfficeConnections ?? DBNull.Value);
    }

    public async Task<MonitoringHistory> ReadAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int maxPoints,
        int maxEvents,
        CancellationToken cancellationToken)
    {
        int pointLimit = Math.Max(1, maxPoints);
        int eventLimit = Math.Max(1, maxEvents);
        double bucketSeconds = Math.Max(
            1d, Math.Ceiling(Math.Max(1d, (toUtc - fromUtc).TotalSeconds) / Math.Max(1, pointLimit - 1)));

        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);

        var points = new List<MonitoringHistoryPoint>();
        await using (var command = Command(connection, SelectPoints, cancellationToken))
        {
            command.Parameters.AddWithValue("from_utc", fromUtc);
            command.Parameters.AddWithValue("to_utc", toUtc);
            command.Parameters.AddWithValue("bucket_seconds", bucketSeconds);
            command.Parameters.AddWithValue("max_points", pointLimit);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                points.Add(ReadPoint(reader));
            }
        }

        var events = new List<MonitoringHistoryEvent>();
        await using (var command = Command(connection, SelectEvents, cancellationToken))
        {
            command.Parameters.AddWithValue("from_utc", fromUtc);
            command.Parameters.AddWithValue("to_utc", toUtc);
            command.Parameters.AddWithValue("max_events", eventLimit);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                events.Add(new MonitoringHistoryEvent(
                    reader.GetFieldValue<DateTimeOffset>(0),
                    reader.GetString(1),
                    reader.GetString(2)));
            }
        }

        events.Reverse();
        return new MonitoringHistory(points, events);
    }

    public async Task PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (string sql in new[] { DeleteOldPoints, DeleteOldEvents })
        {
            await using var command = Command(connection, sql, cancellationToken);
            command.Parameters.AddWithValue("cutoff_utc", cutoffUtc);
            _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Monitoring history store is not configured.");
        }

        var connection = new NpgsqlConnection(connectionString);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(OperationTimeout);
            await connection.OpenAsync(timeout.Token).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static NpgsqlCommand Command(
        NpgsqlConnection connection, string sql, CancellationToken cancellationToken, NpgsqlTransaction? transaction = null)
    {
        _ = cancellationToken;
        return new NpgsqlCommand(sql, connection, transaction) { CommandTimeout = 5 };
    }
}
