using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

/// <summary>
/// Helper for coordinating the Save / Discard / Stay exit dialog with WPF messaging
/// and the active timetable workspace session.
/// </summary>
public static class TimetableExitDialogHelper
{
    /// <summary>
    /// Prompts the user with a 3-button dialog (Save, Discard, Stay) and returns their decision.
    /// </summary>
    public static async Task<WorkspaceExitChoice> PromptExitChoiceAsync(
        IMessageService messages,
        ILocalizer localizer,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(localizer);

        string title = localizer.GetString("Nav.UnsavedTitle") ?? "تغييرات غير محفوظة";
        string message = localizer.GetString("Timetable.ExitUnsavedMessage")
            ?? "لديك تغييرات غير محفوظة في جدول الحصص. ماذا تريد أن تفعل؟";

        string saveText = localizer.GetString("Common.Save") ?? "حفظ";
        string discardText = localizer.GetString("Common.Discard") ?? "تجاهل التغييرات";
        string stayText = localizer.GetString("Common.Stay") ?? "البقاء";

        var request = new ActionRequest(
            Title: title,
            Message: message,
            Buttons: [saveText, discardText, stayText],
            Type: ConfirmType.Warning);

        int buttonIndex = await messages.ActionAsync(request, ct).ConfigureAwait(true);

        return buttonIndex switch
        {
            0 => WorkspaceExitChoice.Save,
            1 => WorkspaceExitChoice.Discard,
            _ => WorkspaceExitChoice.Stay,
        };
    }

    /// <summary>
    /// Coordinates leaving the workspace: if dirty, prompts Save/Discard/Stay and executes the choice.
    /// Returns true if navigation or exit should proceed; false if aborted.
    /// </summary>
    public static async Task<bool> ConfirmExitWithDialogAsync(
        ITimetableWorkspaceSession session,
        IMessageService messages,
        ILocalizer localizer,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(localizer);

        if (!session.IsDirty)
        {
            return true;
        }

        WorkspaceExitChoice selectedChoice = WorkspaceExitChoice.Stay;
        bool canExit = await session.HandleExitAsync(
            async () =>
            {
                selectedChoice = await PromptExitChoiceAsync(messages, localizer, ct).ConfigureAwait(true);
                return selectedChoice;
            },
            ct).ConfigureAwait(true);

        if (!canExit && selectedChoice == WorkspaceExitChoice.Save)
        {
            TimetableSaveResult? failure = session.LastExitSaveFailure;
            string errorText = failure?.ErrorMessage ?? "تعذر حفظ جدول الحصص.";
            if (failure?.FailureException is { } failureEx)
            {
                UserError described = ErrorPresenter.Present(failureEx, localizer, Serilog.Log.Logger, CommandErrorSink.NewErrorId);
                if (!string.IsNullOrEmpty(described.ReferenceSuffix))
                {
                    errorText += described.ReferenceSuffix;
                }
            }

            messages.Toast(errorText, MessageSeverity.Error);
        }

        return canExit;
    }
}
