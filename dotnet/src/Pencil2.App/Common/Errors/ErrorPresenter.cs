using System.Linq;
using System.Net;
using Pencil2.App.Services;
using Pencil2.Contracts.Client;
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
                string userMessage = ResolveExpectedMessage(classification.Root, classification.MessageKey, localizer);

                string? code = (classification.Root as UserFacingException)?.Code
                    ?? (classification.Root as Pencil2ApiException)?.ErrorCode;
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
    /// D-RF11: a stable Code resolves <c>Errors.{Code}</c> across locales; however, when
    /// the current UI culture is Arabic (<c>ar</c>) and a domain/application exception
    /// carries a specific contextual Arabic message (with no format arguments), preserve
    /// that specific message instead of clobbering it with a generic code bucket.
    /// </summary>
    private static string ResolveExpectedMessage(
        Exception root,
        string? messageKey,
        ILocalizer localizer)
    {
        if (root is Pencil2ApiException apiEx)
        {
            if (!string.IsNullOrWhiteSpace(messageKey)
                && localizer.TryGetString(messageKey, out string apiLocalized))
            {
                return apiLocalized;
            }

            if (apiEx.StatusCode == HttpStatusCode.UnprocessableEntity
                && string.Equals(apiEx.FailureKind, "BusinessRule", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(apiEx.Message))
            {
                return apiEx.Message;
            }

            return localizer.GetString(KnownFailureKeys.ServerUnavailable);
        }

        if (root is UserFacingException userFacing
            && !string.IsNullOrWhiteSpace(userFacing.Code))
        {
            bool preserveContextualArabic =
                userFacing.Arguments.Count == 0
                && string.Equals(localizer.CurrentCulture.TwoLetterISOLanguageName, "ar", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(root.Message)
                && root.Message.Any(static ch => ch is >= '\u0600' and <= '\u06FF');

            if (!preserveContextualArabic
                && localizer.TryGetString($"Errors.{userFacing.Code}", out string localized))
            {
                if (userFacing.Arguments.Count == 0)
                {
                    return localized;
                }

                try
                {
                    return string.Format(localizer.CurrentCulture, localized, userFacing.Arguments.ToArray());
                }
                catch (FormatException)
                {
                    return localized;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(root.Message))
        {
            return root.Message;
        }

        return localizer.GetString("ErrorUnexpected");
    }
}
