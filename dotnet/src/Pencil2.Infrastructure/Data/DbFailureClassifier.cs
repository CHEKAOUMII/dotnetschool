using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SQLitePCL;

namespace Pencil2.Infrastructure.Data;

public enum DbFailure
{
    None,
    Busy,
    ReadOnly,
    DiskFull,
    Damaged,
    Duplicate,
    RelatedRecord,
    InvalidData,
    ConcurrentChange,
}

public static class DbFailureClassifier
{
    private const int SqliteConstraintUnique = 2067;
    private const int SqliteConstraintPrimaryKey = 1555;
    private const int SqliteConstraintRowId = 2579;
    private const int SqliteConstraintForeignKey = 787;
    private const int SqliteConstraintNotNull = 1299;

    public static DbFailure ClassifyChain(Exception? exception)
    {
        for (Exception? curr = exception; curr is not null; curr = curr.InnerException)
        {
            DbFailure failure = Classify(curr);
            if (failure is not DbFailure.None)
            {
                return failure;
            }
        }

        return DbFailure.None;
    }

    public static DbFailure Classify(Exception? exception)
    {
        if (exception is null)
        {
            return DbFailure.None;
        }

        if (exception is DbUpdateConcurrencyException)
        {
            return DbFailure.ConcurrentChange;
        }

        if (exception is SqliteException sqliteEx)
        {
            return sqliteEx.SqliteErrorCode switch
            {
                raw.SQLITE_BUSY or raw.SQLITE_LOCKED or raw.SQLITE_IOERR or raw.SQLITE_CANTOPEN => DbFailure.Busy,
                raw.SQLITE_READONLY or raw.SQLITE_PERM => DbFailure.ReadOnly,
                raw.SQLITE_FULL => DbFailure.DiskFull,
                raw.SQLITE_CORRUPT or raw.SQLITE_NOTADB => DbFailure.Damaged,
                raw.SQLITE_CONSTRAINT => ClassifyConstraint(sqliteEx),
                _ => DbFailure.None,
            };
        }

        if (exception is PostgresException pgEx)
        {
            DbFailure pgFailure = ClassifyPostgres(pgEx);
            if (pgFailure is not DbFailure.None)
            {
                return pgFailure;
            }
        }

        if (exception is NpgsqlException { IsTransient: true })
        {
            return DbFailure.Busy;
        }

        return DbFailure.None;
    }

    public static bool IsRetryableSerializationOrDeadlock(Exception? exception)
    {
        for (Exception? curr = exception; curr is not null; curr = curr.InnerException)
        {
            if (curr is PostgresException { SqlState: "40001" or "40P01" })
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsTransientConnectionFailure(Exception? exception)
    {
        for (Exception? curr = exception; curr is not null; curr = curr.InnerException)
        {
            if (curr is TimeoutException)
            {
                return true;
            }

            if (curr is PostgresException pgEx)
            {
                if (pgEx.SqlState is "57P01" or "57P02" or "57P03" or "53300")
                {
                    return true;
                }

                continue;
            }

            if (curr is NpgsqlException { IsTransient: true })
            {
                return true;
            }
        }

        return false;
    }

    private static DbFailure ClassifyPostgres(PostgresException pgEx) =>
        pgEx.SqlState switch
        {
            "23505" => DbFailure.Duplicate,
            "23503" => DbFailure.RelatedRecord,
            "23502" or "23514" or "22P02" => DbFailure.InvalidData,
            "40001" or "40P01" => DbFailure.ConcurrentChange,
            "55P03" or "57014" or "53300" => DbFailure.Busy,
            "53100" => DbFailure.DiskFull,
            "25006" or "42501" => DbFailure.ReadOnly,
            "XX001" or "XX002" => DbFailure.Damaged,
            _ => DbFailure.None,
        };

    private static DbFailure ClassifyConstraint(SqliteException sqliteEx)
    {
        int extCode = sqliteEx.SqliteExtendedErrorCode;
        if (extCode is SqliteConstraintUnique or SqliteConstraintPrimaryKey or SqliteConstraintRowId)
        {
            return DbFailure.Duplicate;
        }

        if (extCode is SqliteConstraintForeignKey)
        {
            return DbFailure.RelatedRecord;
        }

        if (extCode is SqliteConstraintNotNull)
        {
            return DbFailure.InvalidData;
        }

        string message = sqliteEx.Message;
        if (message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase))
        {
            return DbFailure.Duplicate;
        }

        if (message.Contains("FOREIGN KEY constraint failed", StringComparison.OrdinalIgnoreCase))
        {
            return DbFailure.RelatedRecord;
        }

        if (message.Contains("NOT NULL constraint failed", StringComparison.OrdinalIgnoreCase))
        {
            return DbFailure.InvalidData;
        }

        return DbFailure.InvalidData;
    }
}
