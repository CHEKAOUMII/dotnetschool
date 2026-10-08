// WPF entry point: builds the Generic Host, attaches global handlers,
// opens the shell window with a DI-composed view-model.
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Theming;
using Pencil2.Infrastructure.Encryption;
using Serilog;

namespace Pencil2.App;

public partial class App : System.Windows.Application
{
    private IHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        SqliteConnectionFactory.EnsureInitialized();

        var host = AppHostFactory.Create(e.Args);
        _host = host;

        var messages = host.Services.GetRequiredService<IMessageService>();
        var localizer = host.Services.GetRequiredService<ILocalizer>();
        AppHostFactory.AttachGlobalHandlers(this, messages, localizer);

        // All 25 pages must resolve or NavigateAsync returns false everywhere.
        PageRegistrations.RegisterFactories(
            host.Services.GetRequiredService<INavigationService>(),
            vmType => ActivatorUtilities.GetServiceOrCreateInstance(host.Services, vmType));

        var window = new ShellWindow
        {
            DataContext = new ShellViewModel(
                host.Services.GetRequiredService<PageRegistry>(),
                host.Services.GetRequiredService<INavigationService>(),
                messages,
                host.Services.GetRequiredService<ThemeManager>(),
                localizer),
        };
        window.Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        base.OnExit(e);

        if (_host is not null)
        {
            await _host.StopAsync().ConfigureAwait(true);
            _host.Dispose();
            _host = null;
        }

        Log.CloseAndFlush();
    }
}
