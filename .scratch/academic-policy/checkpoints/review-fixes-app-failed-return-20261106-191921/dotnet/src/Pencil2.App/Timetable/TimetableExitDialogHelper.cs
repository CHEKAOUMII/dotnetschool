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

        if (!session.IsDirty)
        {
            return true;
        }

        return await session.HandleExitAsync(() => PromptExitChoiceAsync(messages, localizer, ct), ct)
            .ConfigureAwait(true);
    }
}
