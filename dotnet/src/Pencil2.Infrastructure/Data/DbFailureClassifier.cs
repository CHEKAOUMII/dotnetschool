using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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

        return DbFailure.None;
    }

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
