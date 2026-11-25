using System.Data;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Pencil2.Infrastructure.Data;

public enum SqliteMigrationLockState
{
    Occupied,
    Unknown,
}

public sealed class SqliteMigrationLockException : InvalidOperationException
{
    public SqliteMigrationLockException(
        SqliteMigrationLockState state,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        State = state;
    }

    public SqliteMigrationLockState State { get; }
}

/// <summary>Applies EF migrations and restores SQLite foreign-key enforcement on the same connection.</summary>
public static class SqliteMigrationRunner
{
    internal const string ForeignKeyCleanupFailureDataKey =
        "Pencil2.Infrastructure.Data.SqliteMigrationRunner.ForeignKeyCleanupFailure";

    public static async Task ValidateMigrationLockAsync(
        Pencil2DbContext db,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        DbConnection connection = db.Database.GetDbConnection();
        bool closeAfter = connection.State != ConnectionState.Open;
        if (closeAfter)
        {
            await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await EnsureMigrationLockIsAvailableAsync(connection, ct).ConfigureAwait(false);
        }
        finally
        {
            if (closeAfter)
            {
                await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    public static Task MigrateAsync(Pencil2DbContext db, CancellationToken ct = default) =>
        RunAsync(db, cancellationToken => db.Database.MigrateAsync(cancellationToken), ct);

    public static Task MigrateToAsync(
        Pencil2DbContext db,
        string targetMigration,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetMigration);
        return RunAsync(
            db,
            cancellationToken => db.GetService<IMigrator>()
                .MigrateAsync(targetMigration, cancellationToken),
            ct);
    }

    private static async Task RunAsync(
        Pencil2DbContext db,
        Func<CancellationToken, Task> migrateAsync,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(migrateAsync);
        if (db.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException(
                "SqliteMigrationRunner.MigrateAsync cannot run inside an active transaction because SQLite foreign-key PRAGMA toggles require no outer transaction.");
        }

        // Hold the EF connection open across migration and cleanup so the PRAGMA
        // runs on the same physical connection after any failed transaction unwinds.
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        DbConnection connection = db.Database.GetDbConnection();
        Exception? migrationFailure = null;
        try
        {
            await EnsureMigrationLockIsAvailableAsync(connection, ct).ConfigureAwait(false);
            await migrateAsync(ct).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            migrationFailure = failure;
            throw;
        }
        finally
        {
            try
            {
                await RestoreAndReleaseAsync(db, connection).ConfigureAwait(false);
            }
            catch (Exception cleanupFailure) when (migrationFailure is not null)
            {
                migrationFailure.Data[ForeignKeyCleanupFailureDataKey] = cleanupFailure;
            }
        }
    }

    private static async Task EnsureMigrationLockIsAvailableAsync(
        DbConnection connection,
        CancellationToken cancellationToken)
    {
        await using DbCommand tableCommand = connection.CreateCommand();
        tableCommand.CommandTimeout = 2;
        tableCommand.CommandText =
            """
            SELECT COUNT(*)
            FROM main."sqlite_schema"
            WHERE "type" = 'table' AND "name" = '__EFMigrationsLock';
            """;

        object? tableResult;
        try
        {
            tableResult = await tableCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw CreateUnknownLockFailure(failure);
        }

        if (Convert.ToInt64(tableResult, System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            return;
        }

        await using DbCommand schemaCommand = connection.CreateCommand();
        schemaCommand.CommandTimeout = 2;
        schemaCommand.CommandText = """PRAGMA main.table_info("__EFMigrationsLock");""";

        bool hasIdColumn = false;
        bool hasTimestampColumn = false;
        try
        {
            await using DbDataReader reader =
                await schemaCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string columnName = reader.GetString(1);
                hasIdColumn |= string.Equals(columnName, "Id", StringComparison.Ordinal);
                hasTimestampColumn |= string.Equals(columnName, "Timestamp", StringComparison.Ordinal);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw CreateUnknownLockFailure(failure);
        }

        if (!hasIdColumn || !hasTimestampColumn)
        {
            throw CreateUnknownLockFailure(
                new InvalidOperationException("The EF migration lock table has an unexpected schema."));
        }

        await using DbCommand lockCommand = connection.CreateCommand();
        lockCommand.CommandTimeout = 2;
        lockCommand.CommandText = """SELECT COUNT(*) FROM main."__EFMigrationsLock";""";
        object? lockResult;
        try
        {
            lockResult = await lockCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw CreateUnknownLockFailure(failure);
        }

        if (Convert.ToInt64(lockResult, System.Globalization.CultureInfo.InvariantCulture) > 0)
        {
            throw new SqliteMigrationLockException(
                SqliteMigrationLockState.Occupied,
                "SQLite migrations cannot start because __EFMigrationsLock is occupied. Confirm that no other Pencil2 process is migrating, then recover the lock deliberately; it was not cleared automatically.");
        }
    }

    private static SqliteMigrationLockException CreateUnknownLockFailure(Exception failure) =>
        new(
            SqliteMigrationLockState.Unknown,
            "SQLite migration locking could not be inspected safely. The migration was stopped and the lock was not changed.",
            failure);

    private static async Task RestoreAndReleaseAsync(Pencil2DbContext db, DbConnection connection)
    {
        try
        {
            await RestoreForeignKeysAsync(connection).ConfigureAwait(false);
        }
        catch (Exception restorationFailure)
        {
            try
            {
                await DiscardConnectionAsync(connection).ConfigureAwait(false);
            }
            catch (Exception discardFailure)
            {
                throw new AggregateException(restorationFailure, discardFailure);
            }

            throw;
        }
        finally
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task RestoreForeignKeysAsync(DbConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException("The SQLite migration connection closed before cleanup.");
        }

        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys = 1;";
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        command.CommandText = "PRAGMA foreign_keys;";
        if (await command.ExecuteScalarAsync(CancellationToken.None).ConfigureAwait(false) is not 1L)
        {
            throw new InvalidOperationException("SQLite foreign-key enforcement could not be restored after migration.");
        }
    }

    private static async Task DiscardConnectionAsync(DbConnection connection)
    {
        try
        {
            if (connection is SqliteConnection sqlite)
            {
                SqliteConnection.ClearPool(sqlite);
            }
        }
        finally
        {
            await connection.CloseAsync().ConfigureAwait(false);
        }
    }
}
