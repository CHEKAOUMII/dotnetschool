using Pencil2.App.Common;
using Pencil2.App.Services;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Common;

/// <summary>Task 14: only known domain failures may keep the shell alive.</summary>
public sealed class ExceptionTriageTests
{
    public static TheoryData<Exception> Recoverable => new()
    {
        new ModuleNotAvailableException("IGradeStore"),
        new AuthorizationException(AuthorizationErrorCodes.Forbidden, "forbidden"),
        new StudentValidationException("invalid student"),
        new AbsenceValidationException("invalid absence"),
        new CycleAccess.CycleAccessException(CycleAccess.ErrorCodes.Forbidden, "forbidden cycle"),
        new OperationCanceledException(),
        new TaskCanceledException(),
    };

    public static TheoryData<Exception> Fatal => new()
    {
        new InvalidOperationException("broken invariant"),
#pragma warning disable CA2201 // triage input, never thrown: NullReferenceException must stay fatal
        new NullReferenceException(),
        new Exception("unknown"),
#pragma warning restore CA2201
        new ArgumentException("bad argument"),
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
