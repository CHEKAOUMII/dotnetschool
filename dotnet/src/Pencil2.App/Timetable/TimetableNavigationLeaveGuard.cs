using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

/// <summary>
/// Keeps internal timetable navigation prompt-free while guarding external exits.
/// </summary>
public sealed class TimetableNavigationLeaveGuard : INavigationLeaveGuard
{
    private readonly ITimetableWorkspaceSession _session;
    private readonly IMessageService _messages;
    private readonly ILocalizer _localizer;

    public TimetableNavigationLeaveGuard(
        ITimetableWorkspaceSession session,
        IMessageService messages,
        ILocalizer localizer)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
    }

    public Task<NavigationLeaveDecision> EvaluateAsync(
        NavigationLeaveContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_session.IsDirty)
        {
            return Task.FromResult(NavigationLeaveDecision.Continue);
        }

        if (context.DestinationPageId is not null
            && _session.IsInternalDestination(context.CurrentPageId)
            && (_session.IsInternalDestination(context.DestinationPageId)
                || _session.IsInternalDestination(context.ResolvedDestinationPageId)))
        {
            return Task.FromResult(NavigationLeaveDecision.Allow);
        }

        return PromptExitAsync(ct);
    }

    private async Task<NavigationLeaveDecision> PromptExitAsync(CancellationToken ct)
    {
        bool canExit = await TimetableExitDialogHelper
            .ConfirmExitWithDialogAsync(_session, _messages, _localizer, ct)
            .ConfigureAwait(true);
        return canExit
            ? NavigationLeaveDecision.Continue
            : NavigationLeaveDecision.Block;
    }
}
