using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.App.Common;
using Pencil2.App.Services;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.App.Tests.Common;

/// <summary>Task 14 & Task 3: triage delegates to ErrorClassifier; unexpected failures are fatal.</summary>
public sealed class ExceptionTriageTests
{
    public static TheoryData<Exception> Recoverable => new()
    {
        new ModuleNotAvailableException("IGradeStore"),
        new AuthorizationException(AuthorizationErrorCodes.Forbidden, "forbidden"),
        new StudentValidationException("invalid student"),
        new AbsenceValidationException("invalid absence"),
        new UserAdminException(UserAdminException.UserNotFoundCode, "user missing"),
        new OperationCanceledException(),
        new TaskCanceledException(),
        new BusinessRuleException("business rule violated"),
        new SqliteException("database is locked", 5),
        new DbUpdateException("failed", new SqliteException("UNIQUE constraint failed: t.col", 19, 2067)),
        new DbUpdateConcurrencyException("concurrency error"),
        new IOException("in use", unchecked((int)0x80070020)),
        new UnauthorizedAccessException("access denied"),
    };

    public static TheoryData<Exception> Fatal => new()
    {
        new InvalidOperationException("broken invariant"),
#pragma warning disable CA2201 // triage input, never thrown: NullReferenceException must stay fatal
        new NullReferenceException(),
        new Exception("unknown"),
#pragma warning restore CA2201
        new ArgumentException("bad argument"),
        new KeyUnlockException("wrong password"),
    };

    [Theory]
    [MemberData(nameof(Recoverable))]
    public void KnownDomainFailuresAreRecoverable(Exception exception) =>
        Assert.True(ExceptionTriage.IsRecoverable(exception));

    [Theory]
    [MemberData(nameof(Fatal))]
    public void UnknownFailuresAreFatal(Exception exception) =>
        Assert.False(ExceptionTriage.IsRecoverable(exception));

    [Fact]
    public void NullIsRejected() =>
        Assert.Throws<ArgumentNullException>(() => ExceptionTriage.IsRecoverable(null!));
}
