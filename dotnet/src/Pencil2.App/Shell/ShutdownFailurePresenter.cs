using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;

namespace Pencil2.App.Shell;

/// <summary>
/// Presents the normal-close backup warning through the existing message
/// boundary. <see cref="ICommandErrorSink.Describe"/> classifies and logs the
/// failure and supplies its user-facing message or error reference, so raw
/// exception text never reaches the dialog.
/// </summary>
internal static class ShutdownFailurePresenter
{
    internal static async Task PresentAsync(
        Exception exception,
        ICommandErrorSink errors,
        IMessageService messages,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(localizer);

        UserError error = errors.Describe(exception);
        if (error.Kind == ErrorKind.Cancelled)
        {
            return;
        }

        string warning = exception is TimeoutException
            ? localizer.GetString("Shutdown.BackupTimedOut")
            : localizer.GetString("Shutdown.BackupFailed");
        string message = error.Kind is ErrorKind.Expected or ErrorKind.Known
            ? warning + "\n" + error.Message
            : warning + error.ReferenceSuffix;

        await messages.ActionAsync(new ActionRequest(
            localizer.GetString("Shutdown.BackupWarningTitle"),
            message,
            [localizer.GetString("DialogConfirmInfo")],
            ConfirmType.Warning)).ConfigureAwait(true);
    }
}
