// Decides whether a UI-thread exception is a normal, user-recoverable failure
// (toast and continue) or an invariant violation that must shut the app down.

using Pencil2.App.Services;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Students;

namespace Pencil2.App.Common;

public static class ExceptionTriage
{
    /// <summary>Known domain failures that keep the shell alive.</summary>
    public static bool IsRecoverable(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            ModuleNotAvailableException => true,
            AuthorizationException => true,
            StudentValidationException => true,
            AbsenceValidationException => true,
            CycleAccess.CycleAccessException => true,
            OperationCanceledException => true,
            _ => false,
        };
    }
}
