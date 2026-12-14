using Npgsql;

namespace Pencil2.Migrator.Schools.Database;

/// <summary>
/// Sanitized SQL failure. The message carries only the SQLSTATE (or a generic
/// connection-failure marker); server detail text — which can echo literals —
/// is deliberately dropped so secrets can never reach logs through exceptions.
/// </summary>
public sealed class SchoolDatabaseSqlException : Exception
{
    public SchoolDatabaseSqlException(string sqlState)
        : base($"PostgreSQL error {sqlState}.")
    {
        SqlState = sqlState;
    }

    /// <summary>PostgreSQL SQLSTATE (for example <c>42501</c>), or <c>08006</c> for transport failures.</summary>
    public string SqlState { get; }
}

/// <summary>
/// One dedicated provisioning session (a single physical connection).
/// <para>
/// The provisioner relies on session semantics: the advisory lock is session-level,
/// role creation runs in an explicit <c>BEGIN</c>/<c>COMMIT</c> issued through this
/// executor, and <c>CREATE DATABASE</c> must run outside any transaction block.
/// Implementations must therefore execute commands in order on one session in
/// autocommit mode unless the provisioner issued <c>BEGIN</c>.
/// </para>
/// <para>
/// SQL text passed here is built only from validated identifiers and provenance
/// values, plus the salted runtime-role verifier inside <c>CREATE ROLE</c>.
/// Implementations must never log SQL text or exception detail.
/// </para>
/// </summary>
public interface ISchoolDatabaseSqlExecutor : IAsyncDisposable
{
    /// <summary>Executes one statement; throws <see cref="SchoolDatabaseSqlException"/> on failure.</summary>
    Task ExecuteAsync(string sql, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the first row, one string per column (<c>null</c> for database NULL),
    /// or an empty list when the query returns no row.
    /// </summary>
    Task<IReadOnlyList<string?>> QuerySingleRowAsync(string sql, CancellationToken cancellationToken = default);

    /// <summary>Returns the first column of the first row, or <c>null</c> when there is no row/value.</summary>
    Task<string?> QuerySingleScalarAsync(string sql, CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="ISchoolDatabaseSqlExecutor"/> over one <see cref="NpgsqlConnection"/>.
/// The connection string comes from the integrator's secret store and is never
/// printed by this component. Errors are sanitized to SQLSTATEs.
/// </summary>
public sealed class NpgsqlSchoolDatabaseSqlExecutor : ISchoolDatabaseSqlExecutor
{
    private readonly NpgsqlConnection _connection;
    private readonly bool _ownsConnection;
    private readonly int _commandTimeoutSeconds;
    private bool _opened;

    /// <summary>Creates an executor that owns a new connection from <paramref name="connectionString"/>.</summary>
    public NpgsqlSchoolDatabaseSqlExecutor(string connectionString, int commandTimeoutSeconds = 60)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connection = SchoolConnections.Create(connectionString);
        _ownsConnection = true;
        _commandTimeoutSeconds = commandTimeoutSeconds;
    }

    /// <summary>
    /// Creates an executor over an existing connection. The caller keeps ownership
    /// unless <paramref name="ownsConnection"/> is set; disposal closes the session
    /// either way so a session advisory lock cannot survive the operation.
    /// </summary>
    public NpgsqlSchoolDatabaseSqlExecutor(
        NpgsqlConnection connection,
        bool ownsConnection = false,
        int commandTimeoutSeconds = 60)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _ownsConnection = ownsConnection;
        _commandTimeoutSeconds = commandTimeoutSeconds;
    }

    /// <inheritdoc/>
    public async Task ExecuteAsync(string sql, CancellationToken cancellationToken = default)
    {
        await EnsureOpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using NpgsqlCommand command = CreateCommand(sql);
            _ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Sanitize(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string?>> QuerySingleRowAsync(
        string sql,
        CancellationToken cancellationToken = default)
    {
        await EnsureOpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using NpgsqlCommand command = CreateCommand(sql);
            await using NpgsqlDataReader reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return [];
            }

            string?[] cells = new string?[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
            {
                cells[i] = reader.IsDBNull(i) ? null : reader.GetValue(i)?.ToString();
            }

            return cells;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Sanitize(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<string?> QuerySingleScalarAsync(string sql, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string?> row = await QuerySingleRowAsync(sql, cancellationToken).ConfigureAwait(false);
        return row.Count == 0 ? null : row[0];
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _connection.CloseAsync().ConfigureAwait(false);
        if (_ownsConnection)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private NpgsqlCommand CreateCommand(string sql) =>
        new(sql, _connection) { CommandTimeout = _commandTimeoutSeconds };

    private async Task EnsureOpenAsync(CancellationToken cancellationToken)
    {
        if (_opened)
        {
            return;
        }

        try
        {
            if (_connection.State != System.Data.ConnectionState.Open)
            {
                await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            _opened = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Sanitize(ex);
        }
    }

    private static SchoolDatabaseSqlException Sanitize(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                return new SchoolDatabaseSqlException(postgres.SqlState ?? "XX000");
            }

            if (current is NpgsqlException)
            {
                return new SchoolDatabaseSqlException("08006");
            }
        }

        return new SchoolDatabaseSqlException("XX000");
    }
}
