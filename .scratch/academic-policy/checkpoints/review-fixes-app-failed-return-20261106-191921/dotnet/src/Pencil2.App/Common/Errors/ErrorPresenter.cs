using System.Linq;
using Pencil2.App.Services;
using Pencil2.Domain.Common;

namespace Pencil2.App.Common.Errors;

internal static class ErrorPresenter
{
    internal static UserError Present(
        Exception exception,
        ILocalizer localizer,
        Serilog.ILogger logger,
        Func<string> newErrorId)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(newErrorId);

        var classification = ErrorClassifier.Classify(exception);

        switch (classification.Kind)
        {
            case ErrorKind.Cancelled:
                return new UserError(ErrorKind.Cancelled, string.Empty, MessageSeverity.Info, null, string.Empty);

            case ErrorKind.Expected:
            {
                string userMessage = ResolveExpectedMessage(classification.Root, localizer);

                string? code = (classification.Root as UserFacingException)?.Code;
                logger.Information(
                    "User-facing failure {ExceptionType} {ErrorCode}: {UserMessage}",
                    classification.Root.GetType().Name,
                    code,
                    userMessage);

                return new UserError(ErrorKind.Expected, userMessage, MessageSeverity.Warning, null, string.Empty);
            }

            case ErrorKind.Known:
            {
                string id = newErrorId();
                logger.Error(exception, "Known failure {ErrorId} {MessageKey}", id, classification.MessageKey);
                string suffix = " " + localizer.GetString(KnownFailureKeys.Reference, id);
                string text = localizer.GetString(classification.MessageKey!) + suffix;
                return new UserError(ErrorKind.Known, text, MessageSeverity.Error, id, suffix);
            }

            case ErrorKind.Unexpected:
            default:
            {
                string id = newErrorId();
                logger.Error(exception, "Unexpected failure {ErrorId}", id);
                string suffix = " " + localizer.GetString(KnownFailureKeys.Reference, id);
                string text = localizer.GetString("ErrorUnexpected") + suffix;
                return new UserError(ErrorKind.Unexpected, text, MessageSeverity.Error, id, suffix);
            }
        }
    }

    /// <summary>
    /// D-RF11: a stable Code resolves <c>Errors.{Code}</c>; Message is only a
    /// fallback for failures that have no localized key.
    /// </summary>
    private static string ResolveExpectedMessage(Exception root, ILocalizer localizer)
    {
        if (root is UserFacingException userFacing
            && !string.IsNullOrWhiteSpace(userFacing.Code)
            && localizer.TryGetString($"Errors.{userFacing.Code}", out string localized))
        {
            return userFacing.Arguments.Count == 0
                ? localized
                : string.Format(localizer.CurrentCulture, localized, userFacing.Arguments.ToArray());
        }

        if (!string.IsNullOrWhiteSpace(root.Message))
        {
            return root.Message;
        }

        return localizer.GetString("ErrorUnexpected");
    }
}
