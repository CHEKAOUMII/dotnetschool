using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

public sealed class PostgresFailureClassifierTests
{
    [Theory]
    [InlineData("23505", DbFailure.Duplicate)]
    [InlineData("23503", DbFailure.RelatedRecord)]
    [InlineData("23502", DbFailure.InvalidData)]
    [InlineData("23514", DbFailure.InvalidData)]
    [InlineData("40001", DbFailure.ConcurrentChange)]
    [InlineData("40P01", DbFailure.ConcurrentChange)]
    [InlineData("55P03", DbFailure.Busy)]
    [InlineData("57014", DbFailure.Busy)]
    [InlineData("53100", DbFailure.DiskFull)]
    [InlineData("25006", DbFailure.ReadOnly)]
    [InlineData("XX001", DbFailure.Damaged)]
    [InlineData("42P01", DbFailure.None)]
    public void PostgresExceptionSqlStatesClassifyCorrectly(string sqlState, DbFailure expected)
    {
        var pgEx = new PostgresException("simulated postgres error", "ERROR", "ERROR", sqlState);
        var wrapped = new DbUpdateException("An error occurred while saving entity changes.", pgEx);

        Assert.Equal(expected, DbFailureClassifier.Classify(pgEx));
        Assert.Equal(expected, DbFailureClassifier.ClassifyChain(pgEx));
        Assert.Equal(DbFailure.None, DbFailureClassifier.Classify(wrapped));
        Assert.Equal(expected, DbFailureClassifier.ClassifyChain(wrapped));
    }

    [Theory]
    [InlineData("40001", true)]
    [InlineData("40P01", true)]
    [InlineData("23505", false)]
    [InlineData("55P03", false)]
    [InlineData("57014", false)]
    [InlineData("53100", false)]
    public void IsRetryableSerializationOrDeadlockRecognizes40001And40P01Only(
        string sqlState,
        bool expected)
    {
        var pgEx = new PostgresException("simulated postgres error", "ERROR", "ERROR", sqlState);
        var wrapped = new DbUpdateException("outer", pgEx);

        Assert.Equal(expected, DbFailureClassifier.IsRetryableSerializationOrDeadlock(pgEx));
        Assert.Equal(expected, DbFailureClassifier.IsRetryableSerializationOrDeadlock(wrapped));
    }

    [Fact]
    public void IsRetryableSerializationOrDeadlockReturnsFalseForNullAndNonPostgresExceptions()
    {
        Assert.False(DbFailureClassifier.IsRetryableSerializationOrDeadlock(null));
        Assert.False(DbFailureClassifier.IsRetryableSerializationOrDeadlock(new InvalidOperationException("nope")));
    }

    [Theory]
    [InlineData("57P01", true)]
    [InlineData("57P02", true)]
    [InlineData("57P03", true)]
    [InlineData("53300", true)]
    [InlineData("23505", false)]
    [InlineData("40001", false)]
    public void IsTransientConnectionFailureRecognizesDisconnectAndPoolExhaustion(
        string sqlState,
        bool expected)
    {
        var pgEx = new PostgresException("simulated connection state", "FATAL", "FATAL", sqlState);
        var wrapped = new InvalidOperationException("outer", pgEx);

        Assert.Equal(expected, DbFailureClassifier.IsTransientConnectionFailure(pgEx));
        Assert.Equal(expected, DbFailureClassifier.IsTransientConnectionFailure(wrapped));
    }

    [Fact]
    public void IsTransientConnectionFailureRecognizesTimeoutsAndTransientNpgsqlExceptions()
    {
        Assert.True(DbFailureClassifier.IsTransientConnectionFailure(new TimeoutException("timed out")));
        Assert.True(DbFailureClassifier.IsTransientConnectionFailure(
            new DbUpdateException("outer", new TimeoutException("timed out"))));
        Assert.True(DbFailureClassifier.IsTransientConnectionFailure(
            new NpgsqlException("network blip", new IOException("connection reset"))));
        Assert.False(DbFailureClassifier.IsTransientConnectionFailure(null));
        Assert.False(DbFailureClassifier.IsTransientConnectionFailure(new InvalidOperationException("non-transient")));
    }

    [Fact]
    public void TeacherPprConstraintDetectsPostgresUniqueViolationByConstraintNameAndFallbackMessage()
    {
        var pprByConstraint = new PostgresException(
            "duplicate key value violates unique constraint",
            "ERROR",
            "ERROR",
            "23505",
            constraintName: "ix_teachers_ppr_school_year");
        var wrappedByConstraint = new DbUpdateException("save failed", pprByConstraint);

        Assert.True(TeacherPprConstraint.IsViolation(wrappedByConstraint));
        BusinessRuleException rule = TeacherPprConstraint.ToBusinessRule(wrappedByConstraint);
        Assert.Equal(TeacherFailure.DuplicatePpr.Code, rule.Code);
        Assert.Same(wrappedByConstraint, rule.InnerException);

        var pprByMessage = new PostgresException(
            "duplicate key value violates unique constraint \"ux_teachers_ppr_school_year\"",
            "ERROR",
            "ERROR",
            "23505");
        Assert.True(TeacherPprConstraint.IsViolation(new DbUpdateException("save failed", pprByMessage)));

        var otherUnique = new PostgresException(
            "duplicate key value violates unique constraint",
            "ERROR",
            "ERROR",
            "23505",
            constraintName: "ix_students_code_school_year");
        Assert.False(TeacherPprConstraint.IsViolation(new DbUpdateException("save failed", otherUnique)));

        var nonUnique = new PostgresException(
            "foreign key violation on teachers_ppr",
            "ERROR",
            "ERROR",
            "23503",
            constraintName: "fk_teachers_ppr");
        Assert.False(TeacherPprConstraint.IsViolation(new DbUpdateException("save failed", nonUnique)));
    }
}
