using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Pencil2.UI.Accessibility;

/// <summary>
/// Announces concise page-scoped feedback through WPF automation live-region events.
/// Repeated calls with the same message are collapsed per scope.
/// </summary>
public static class LiveAnnouncer
{
    private sealed class AnnouncementState
    {
        public string? LastMessage { get; set; }
        public bool LastAssertive { get; set; }
        public string? OriginalName { get; set; }
        public int Revision { get; set; }
    }

    private static readonly ConditionalWeakTable<FrameworkElement, AnnouncementState> States = [];

    public static void Announce(FrameworkElement? scope, string? message, bool assertive = false)
    {
        if (scope is null || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        AnnouncementState state = States.GetValue(scope, _ => new AnnouncementState());
        int revision;
        lock (state)
        {
            if (string.Equals(state.LastMessage, message, StringComparison.Ordinal)
                && state.LastAssertive == assertive)
            {
                return;
            }

            state.LastMessage = message;
            state.LastAssertive = assertive;
            revision = ++state.Revision;
        }

        Action announce = () => AnnounceCore(scope, message, assertive, state, revision);
        if (scope.Dispatcher.CheckAccess())
        {
            announce();
        }
        else
        {
            scope.Dispatcher.BeginInvoke(DispatcherPriority.Background, announce);
        }
    }

    private static void AnnounceCore(
        FrameworkElement scope,
        string message,
        bool assertive,
        AnnouncementState state,
        int revision)
    {
        AutomationProperties.SetLiveSetting(
            scope,
            assertive ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);

        if (scope is TextBlock textBlock)
        {
            textBlock.Text = message;
        }
        else
        {
            state.OriginalName ??= AutomationProperties.GetName(scope);
            AutomationProperties.SetName(scope, message);
        }

        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            if (scope is not TextBlock)
            {
                RestoreOriginalName(scope, state, revision);
            }

            return;
        }

        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(scope);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);

        if (scope is TextBlock)
        {
            return;
        }

        scope.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            RestoreOriginalName(scope, state, revision));
    }

    private static void RestoreOriginalName(
        FrameworkElement scope,
        AnnouncementState state,
        int revision)
    {
        lock (state)
        {
            if (state.Revision != revision)
            {
                return;
            }

            AutomationProperties.SetName(scope, state.OriginalName);
            state.OriginalName = null;
        }
    }
}
