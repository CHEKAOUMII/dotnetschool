using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;
using SQLitePCL;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class DbFailureClassifierTests
{
    [Fact]
    public void UniqueConstraintViolationClassifiesAsDuplicate()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (id INTEGER PRIMARY KEY, code TEXT UNIQUE); INSERT INTO t (code) VALUES ('a');";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT INTO t (code) VALUES ('a');";
        var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());

        Assert.Equal(DbFailure.Duplicate, DbFailureClassifier.Classify(ex));
    }

    [Fact]
    public void ForeignKeyViolationClassifiesAsRelatedRecord()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = @"
            PRAGMA foreign_keys = ON;
            CREATE TABLE parent (id INTEGER PRIMARY KEY);
            CREATE TABLE child (id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES parent(id));";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT INTO child (parent_id) VALUES (999);";
        var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());

        Assert.Equal(DbFailure.RelatedRecord, DbFailureClassifier.Classify(ex));
    }

    [Fact]
    public void NotNullConstraintViolationClassifiesAsInvalidData()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (id INTEGER PRIMARY KEY, val TEXT NOT NULL);";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "INSERT INTO t (val) VALUES (NULL);";
        var ex = Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());

        Assert.Equal(DbFailure.InvalidData, DbFailureClassifier.Classify(ex));
    }

    [Theory]
    [InlineData(raw.SQLITE_BUSY, DbFailure.Busy)]
    [InlineData(raw.SQLITE_LOCKED, DbFailure.Busy)]
    [InlineData(raw.SQLITE_READONLY, DbFailure.ReadOnly)]
    [InlineData(raw.SQLITE_FULL, DbFailure.DiskFull)]
    [InlineData(raw.SQLITE_CORRUPT, DbFailure.Damaged)]
    [InlineData(raw.SQLITE_NOTADB, DbFailure.Damaged)]
    public void ConstructedSqliteExceptionsClassifyCorrectly(int errorCode, DbFailure expected)
    {
        var ex = new SqliteException("test error", errorCode);
        Assert.Equal(expected, DbFailureClassifier.Classify(ex));
    }

    [Fact]
    public void FallbackMessageMatchingWorksWhenExtendedCodeIsGenericConstraint()
    {
        var uniqueEx = new SqliteException("UNIQUE constraint failed: table.column", raw.SQLITE_CONSTRAINT, raw.SQLITE_CONSTRAINT);
        Assert.Equal(DbFailure.Duplicate, DbFailureClassifier.Classify(uniqueEx));

        var fkEx = new SqliteException("FOREIGN KEY constraint failed", raw.SQLITE_CONSTRAINT, raw.SQLITE_CONSTRAINT);
        Assert.Equal(DbFailure.RelatedRecord, DbFailureClassifier.Classify(fkEx));

        var notNullEx = new SqliteException("NOT NULL constraint failed: table.column", raw.SQLITE_CONSTRAINT, raw.SQLITE_CONSTRAINT);
        Assert.Equal(DbFailure.InvalidData, DbFailureClassifier.Classify(notNullEx));

        var otherConstraintEx = new SqliteException("CHECK constraint failed", raw.SQLITE_CONSTRAINT, raw.SQLITE_CONSTRAINT);
        Assert.Equal(DbFailure.InvalidData, DbFailureClassifier.Classify(otherConstraintEx));
    }

    [Fact]
    public void DbUpdateConcurrencyExceptionClassifiesAsConcurrentChange()
    {
        var ex = new DbUpdateConcurrencyException("concurrency violation");
        Assert.Equal(DbFailure.ConcurrentChange, DbFailureClassifier.Classify(ex));
    }

    [Fact]
    public void OtherExceptionsClassifyAsNone()
    {
        Assert.Equal(DbFailure.None, DbFailureClassifier.Classify(new InvalidOperationException()));
        Assert.Equal(DbFailure.None, DbFailureClassifier.Classify(null!));
    }

    [Fact]
    public void ClassifyChainUnwrapsDbUpdateExceptionWrappingSqliteException()
    {
        var innerUnique = new SqliteException("UNIQUE constraint failed: t.code", raw.SQLITE_CONSTRAINT, raw.SQLITE_CONSTRAINT_UNIQUE);
        var wrappedUnique = new DbUpdateException("An error occurred while saving the entity changes.", innerUnique);

        Assert.Equal(DbFailure.None, DbFailureClassifier.Classify(wrappedUnique));
        Assert.Equal(DbFailure.Duplicate, DbFailureClassifier.ClassifyChain(wrappedUnique));

        var innerBusy = new SqliteException("database is locked", raw.SQLITE_BUSY);
        var wrappedBusy = new DbUpdateException("An error occurred while saving the entity changes.", innerBusy);
        Assert.Equal(DbFailure.Busy, DbFailureClassifier.ClassifyChain(wrappedBusy));

        Assert.Equal(DbFailure.None, DbFailureClassifier.ClassifyChain(new DbUpdateException("no sqlite inner", new InvalidOperationException())));
        Assert.Equal(DbFailure.None, DbFailureClassifier.ClassifyChain(null));
    }
}
