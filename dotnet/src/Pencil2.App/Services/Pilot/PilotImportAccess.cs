using Pencil2.Application.Auth;
using Pencil2.Contracts;

namespace Pencil2.App.Services.Pilot;

internal static class PilotImportAccess
{
    // Roster preview and the local access-code card have independent entry rules.
    internal static bool AllowsImport(SettingsBootstrapResponse? bootstrap) =>
        bootstrap is not null
        && bootstrap.SupportedPages.Contains("settings-imports", StringComparer.OrdinalIgnoreCase)
        && bootstrap.AllowedPages.Contains("settings-imports", StringComparer.OrdinalIgnoreCase)
        && bootstrap.GrantedCapabilities.Contains(Capability.ImportWrite.Name, StringComparer.OrdinalIgnoreCase);

    internal static void Observe(PilotSessionState? session, Action refresh, CancellationToken pageLifetime)
    {
        if (session is null)
        {
            return;
        }

        session.StateChanged += Dispatch;
        pageLifetime.Register(() => session.StateChanged -= Dispatch);

        void Dispatch()
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                RefreshActivePage();
            }
            else if (!dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(RefreshActivePage);
            }
        }

        void RefreshActivePage()
        {
            if (!pageLifetime.IsCancellationRequested)
            {
                refresh();
            }
        }
    }
}
