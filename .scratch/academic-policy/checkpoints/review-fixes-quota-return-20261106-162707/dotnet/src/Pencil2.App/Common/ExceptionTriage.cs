// Decides whether a UI-thread exception is a normal, user-recoverable failure
// (toast and continue) or an invariant violation that must shut the app down.

using Pencil2.App.Common.Errors;

namespace Pencil2.App.Common;

public static class ExceptionTriage
{
    /// <summary>Known domain failures that keep the shell alive.</summary>
    public static bool IsRecoverable(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return ErrorClassifier.Classify(exception).Kind is not ErrorKind.Unexpected;
    }
}
