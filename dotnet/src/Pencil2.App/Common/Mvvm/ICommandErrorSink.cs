using Pencil2.App.Common.Errors;

namespace Pencil2.App.Common.Mvvm;

public interface ICommandErrorSink
{
    /// <summary>Classifies, logs and toasts a failure. Cancellation is ignored.</summary>
    void Report(Exception exception);

    /// <summary>Classifies and logs a failure without a toast, for pages that show errors inline.</summary>
    UserError Describe(Exception exception);
}
