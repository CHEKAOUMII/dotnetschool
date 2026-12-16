using System.IO;
using System.Printing;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.App.Tests.Common;

public sealed class ErrorClassifierTests
{
    [Fact]
    public void ClassifyNullThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => ErrorClassifier.Classify(null!));
    }

    [Fact]
    public void OperationCanceledExceptionClassifiesAsCancelled()
    {
        var oce = new OperationCanceledException();
        var classification = ErrorClassifier.Classify(oce);

        Assert.Equal(ErrorKind.Cancelled, classification.Kind);
        Assert.Same(oce, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void WrappedHttpTimeoutIsReportedAsAServerTimeout()
    {
        var timeout = new TimeoutException();
        var error = new TaskCanceledException("Request timed out", timeout);
        var classification = ErrorClassifier.Classify(error);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(timeout, classification.Root);
        Assert.Equal(KnownFailureKeys.ServerTimeout, classification.MessageKey);
    }

    [Fact]
    public void TaskCanceledExceptionClassifiesAsCancelled()
    {
        var tce = new TaskCanceledException();
        var classification = ErrorClassifier.Classify(tce);

        Assert.Equal(ErrorKind.Cancelled, classification.Kind);
        Assert.Same(tce, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void AggregateExceptionOfCancellationsClassifiesAsCancelled()
    {
        var agg = new AggregateException(new OperationCanceledException(), new TaskCanceledException());
        var classification = ErrorClassifier.Classify(agg);

        Assert.Equal(ErrorKind.Cancelled, classification.Kind);
        Assert.Same(agg, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    public static TheoryData<UserFacingException> UserFacingSubtypes => new()
    {
        new StudentValidationException("invalid student"),
        new AuthorizationException(AuthorizationErrorCodes.Forbidden, "forbidden"),
        new UserAdminException(UserAdminException.UserNotFoundCode, "user missing"),
        new AbsenceValidationException("invalid absence"),
        new ModuleNotAvailableException("IPort"),
        new BusinessRuleException("rule violation"),
    };

    [Theory]
    [MemberData(nameof(UserFacingSubtypes))]
    public void EveryUserFacingExceptionSubtypeClassifiesAsExpected(UserFacingException ex)
    {
        var classification = ErrorClassifier.Classify(ex);

        Assert.Equal(ErrorKind.Expected, classification.Kind);
        Assert.Same(ex, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void TargetInvocationExceptionWrappingUserFacingExceptionClassifiesAsExpected()
    {
        var inner = new StudentValidationException("student invalid");
        var tie = new TargetInvocationException(inner);

        var classification = ErrorClassifier.Classify(tie);

        Assert.Equal(ErrorKind.Expected, classification.Kind);
        Assert.Same(inner, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void AggregateExceptionWrappingUserFacingExceptionClassifiesAsExpected()
    {
        var inner = new AuthorizationException(AuthorizationErrorCodes.Forbidden, "denied");
        var agg = new AggregateException(new OperationCanceledException(), inner);

        var classification = ErrorClassifier.Classify(agg);

        Assert.Equal(ErrorKind.Expected, classification.Kind);
        Assert.Same(inner, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void MixedAggregateExceptionChoosesHighestSeverity()
    {
        var expected = new StudentValidationException("invalid student");
#pragma warning disable CA2201 // test input
        var unexpected = new NullReferenceException("boom");
#pragma warning restore CA2201
        var aggWithUnexpected = new AggregateException(new OperationCanceledException(), expected, unexpected);

        ErrorClassification unexpectedResult = ErrorClassifier.Classify(aggWithUnexpected);
        Assert.Equal(ErrorKind.Unexpected, unexpectedResult.Kind);
        Assert.Same(unexpected, unexpectedResult.Root);
        Assert.Null(unexpectedResult.MessageKey);

        var known = new IOException("disk full", unchecked((int)0x80070070));
        var aggWithKnown = new AggregateException(expected, known);

        ErrorClassification knownResult = ErrorClassifier.Classify(aggWithKnown);
        Assert.Equal(ErrorKind.Known, knownResult.Kind);
        Assert.Same(known, knownResult.Root);
        Assert.Equal(KnownFailureKeys.DiskFull, knownResult.MessageKey);
    }

    [Fact]
    public void BusinessRuleExceptionWrappingSqliteExceptionClassifiesAsExpected()
    {
        var sqlite = new SqliteException("busy", 5);
        var bre = new BusinessRuleException("user friendly", "CODE", sqlite);

        var classification = ErrorClassifier.Classify(bre);

        Assert.Equal(ErrorKind.Expected, classification.Kind);
        Assert.Same(bre, classification.Root);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void DbUpdateExceptionWithSqliteUniqueClassifiesAsDuplicate()
    {
        var sqliteUnique = new SqliteException("UNIQUE constraint failed: t.col", 19, 2067);
        var dbEx = new DbUpdateException("update failed", sqliteUnique);

        var classification = ErrorClassifier.Classify(dbEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(sqliteUnique, classification.Root);
        Assert.Equal(KnownFailureKeys.DuplicateRecord, classification.MessageKey);
    }

    [Fact]
    public void InvalidOperationExceptionWrappingBusySqliteClassifiesAsDatabaseBusy()
    {
        var sqliteBusy = new SqliteException("database is locked", 5);
        var wrap = new InvalidOperationException("db op failed", sqliteBusy);

        var classification = ErrorClassifier.Classify(wrap);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(sqliteBusy, classification.Root);
        Assert.Equal(KnownFailureKeys.DatabaseBusy, classification.MessageKey);
    }

    [Fact]
    public void IOExceptionSharingViolationClassifiesAsFileInUse()
    {
        var ioEx = new IOException("in use", unchecked((int)0x80070020)); // Win32 code 32

        var classification = ErrorClassifier.Classify(ioEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(ioEx, classification.Root);
        Assert.Equal(KnownFailureKeys.FileInUse, classification.MessageKey);
    }

    [Fact]
    public void IOExceptionLockViolationClassifiesAsFileInUse()
    {
        var ioEx = new IOException("locked", unchecked((int)0x80070021)); // Win32 code 33

        var classification = ErrorClassifier.Classify(ioEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(ioEx, classification.Root);
        Assert.Equal(KnownFailureKeys.FileInUse, classification.MessageKey);
    }

    [Fact]
    public void IOExceptionDiskFullClassifiesAsDiskFull()
    {
        var ioEx = new IOException("disk full", unchecked((int)0x80070070)); // Win32 code 112

        var classification = ErrorClassifier.Classify(ioEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(ioEx, classification.Root);
        Assert.Equal(KnownFailureKeys.DiskFull, classification.MessageKey);
    }

    [Fact]
    public void UnauthorizedAccessExceptionClassifiesAsFileAccessDenied()
    {
        var authEx = new UnauthorizedAccessException("no permission");

        var classification = ErrorClassifier.Classify(authEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(authEx, classification.Root);
        Assert.Equal(KnownFailureKeys.FileAccessDenied, classification.MessageKey);
    }

    public static TheoryData<Exception> FileNotFoundExceptions => new()
    {
        new FileNotFoundException("missing.xlsx"),
        new DirectoryNotFoundException("missing dir"),
        new PathTooLongException("path too long"),
        new IOException("win32 file not found", unchecked((int)0x80070002)),
        new IOException("win32 path not found", unchecked((int)0x80070003)),
        new IOException("win32 filename range", unchecked((int)0x800700CE)),
    };

    [Theory]
    [MemberData(nameof(FileNotFoundExceptions))]
    public void MissingFileAndPathExceptionsClassifyAsFileNotFound(Exception ex)
    {
        ErrorClassification classification = ErrorClassifier.Classify(ex);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(ex, classification.Root);
        Assert.Equal(KnownFailureKeys.FileNotFound, classification.MessageKey);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070005))]
    [InlineData(unchecked((int)0x80070013))]
    public void IOExceptionAccessDeniedAndWriteProtectClassifyAsFileAccessDenied(int hresult)
    {
        var ioEx = new IOException("denied", hresult);

        ErrorClassification classification = ErrorClassifier.Classify(ioEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(ioEx, classification.Root);
        Assert.Equal(KnownFailureKeys.FileAccessDenied, classification.MessageKey);
    }

    [Fact]
    public void IOExceptionHandleDiskFullClassifiesAsDiskFull()
    {
        var ioEx = new IOException("handle disk full", unchecked((int)0x80070027)); // Win32 code 39

        ErrorClassification classification = ErrorClassifier.Classify(ioEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(ioEx, classification.Root);
        Assert.Equal(KnownFailureKeys.DiskFull, classification.MessageKey);
    }

    [Fact]
    public void NonWin32FacilityIOExceptionDoesNotMisclassifyByLowWord()
    {
        var ioEx = new IOException("non-win32 facility", unchecked((int)0x80130020));

        ErrorClassification classification = ErrorClassifier.Classify(ioEx);

        Assert.Equal(ErrorKind.Unexpected, classification.Kind);
        Assert.Null(classification.MessageKey);
    }

    [Fact]
    public void PrintSystemExceptionClassifiesAsPrintFailed()
    {
        var printEx = new PrintSystemException();

        ErrorClassification classification = ErrorClassifier.Classify(printEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(printEx, classification.Root);
        Assert.Equal(KnownFailureKeys.PrintFailed, classification.MessageKey);
    }

    [Fact]
    public void DbUpdateConcurrencyExceptionClassifiesAsConcurrentChange()
    {
        var concurrencyEx = new DbUpdateConcurrencyException("concurrency issue");

        var classification = ErrorClassifier.Classify(concurrencyEx);

        Assert.Equal(ErrorKind.Known, classification.Kind);
        Assert.Same(concurrencyEx, classification.Root);
        Assert.Equal(KnownFailureKeys.ConcurrentChange, classification.MessageKey);
    }

    public static TheoryData<Exception> UnexpectedExceptions => new()
    {
        new InvalidOperationException("general failure"),
#pragma warning disable CA2201 // test inputs
        new NullReferenceException(),
#pragma warning restore CA2201
        new ArgumentException("bad argument"),
        new KeyUnlockException("wrong password"),
        new ReferenceDataException("file.csv", 10, "bad syntax"),
        new AggregateException(new InvalidOperationException("non-cancel inner")),
    };

    [Theory]
    [MemberData(nameof(UnexpectedExceptions))]
    public void InvariantAndUnknownExceptionsClassifyAsUnexpected(Exception ex)
    {
        var classification = ErrorClassifier.Classify(ex);

        Assert.Equal(ErrorKind.Unexpected, classification.Kind);
        Assert.Null(classification.MessageKey);
    }
}
