// WPF entry point (ADR-0003: PostgreSQL / Pencil2.Server is the sole runtime mode).
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Shell;
using Pencil2.App.Startup;
using Pencil2.UI.Theming;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Contracts.Client;
using Serilog;
using Pencil2.App.Diagnostics;

namespace Pencil2.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "WPF owns the Application lifetime; OnExit disposes the single-instance mutex.")]
public partial class App : System.Windows.Application
{
    private IHost? _host;
    internal Common.Documents.DirectorLicenseDocumentGate? DocumentGate =>
        _host?.Services.GetService<Common.Documents.DirectorLicenseDocumentGate>();
    private SingleInstanceService? _singleInstance;
    private ProcessAppRestart? _pendingRestart;
#if DEBUG
    private AgentUiBridge? _agentUiBridge;
#endif

    internal static bool IsFatalOrFailedShutdown
    {
        get => AppHostFactory.IsFatalOrFailedShutdown;
        set => AppHostFactory.IsFatalOrFailedShutdown = value;
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
#if DEBUG
        if (e.Args is ["--shared-student-prototype", "editor" or "director"])
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWindow = new StudentProfile.Prototype.SharedStudentWindow(e.Args[1] == "editor");
            MainWindow.Show();
            return;
        }
#endif
        IsFatalOrFailedShutdown = false;
        // Enforce central PostgreSQL server mode regardless of external config or legacy flags.
        string[] hostArgs = [.. e.Args, "--ServerPilot:Enabled=true"];
        try
        {
            Log.Logger = AppLogging.CreateBootstrapLogger(hostArgs);
        }
        catch
        {
            // Keep default logger on failure; startup must not fail because of logging.
        }

        // Opt-in perf markers (no-op unless PENCIL2_PERF is set before launch).
        PerformanceMarkers.Begin(Dispatcher);

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            EnsureLanguageConfigured();

            _host = AppHostFactory.Create(hostArgs);
            PerformanceMarkers.StartupPhase("host_created");
            Pencil2Options options = _host.Services.GetRequiredService<Pencil2Options>();

            // Refuse a second copy bound to the same workstation data directory.
            _singleInstance = new SingleInstanceService(options);
            if (!_singleInstance.TryAcquire())
            {
                _singleInstance.Dispose();
                _singleInstance = null;
                _host.Dispose();
                _host = null;
                Shutdown(0);
                return;
            }

            IServiceProvider services = _host.Services;
            if (services.GetRequiredService<IAppRestart>() is ProcessAppRestart restart)
            {
                restart.BeforeLaunch = ReleaseSingleInstance;
                restart.DeferLaunchUntilExit = true;
                _pendingRestart = restart;
            }

            IMessageService messages = services.GetRequiredService<IMessageService>();
            ILocalizer localizer = services.GetRequiredService<ILocalizer>();
            ICommandErrorSink errors = services.GetRequiredService<ICommandErrorSink>();
            AppHostFactory.AttachGlobalHandlers(this, errors, localizer);
            if (messages is WpfMessageService wpf)
            {
                wpf.EnableDialogFallback();
            }

            // Apply the persisted theme before any window (login/shell) renders.
            services.GetRequiredService<ThemeManager>().Apply(Resources);

            INavigationService navigation = services.GetRequiredService<INavigationService>();
            PageRegistrations.RegisterFactories(
                navigation,
                vmType => PageViewModelFactory.Create(services, vmType));

            while (true)
            {
                if (!await StartSessionAsync(services).ConfigureAwait(true))
                {
                    Shutdown();
                    return;
                }

                PerformanceMarkers.StartupPhase("session_ready");

                AppSession session = services.GetRequiredService<AppSession>();
                PilotSessionState pilotSession = services.GetRequiredService<PilotSessionState>();
                ISchoolCalendar? schoolCalendar = services.GetService<ISchoolCalendar>();
                ShellViewModel shellViewModel = new(
                    services.GetRequiredService<PageRegistry>(),
                    navigation,
                    messages,
                    services.GetRequiredService<ThemeManager>(),
                    localizer,
                    errors,
                    services.GetRequiredService<IModuleAvailability>(),
                    session,
                    session,
                    session.User?.Role ?? string.Empty,
                    databaseLifecycle: null,
                    documentPreview: services.GetRequiredService<Common.Documents.IDocumentPreviewPresentation>(),
                    backupService: null,
                    pilotSession: pilotSession,
                    schoolCalendar: schoolCalendar,
                    appSession: session);
                services.GetRequiredService<DestinationSwitchBridge>().Attach(shellViewModel);
                ShellWindow window = new(
                    shutdown: null,
                    navigation,
                    _host.Services.GetRequiredService<Common.Documents.IDocumentOutputService>(),
                    null,
                    errors)
                {
                    DataContext = shellViewModel,
                };

                TaskCompletionSource<bool> sessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnLogoutCompleted() => sessionEnded.TrySetResult(true);
                void OnWindowClosed(object? _, EventArgs __) => sessionEnded.TrySetResult(false);
                shellViewModel.LogoutCompleted += OnLogoutCompleted;
                window.Closed += OnWindowClosed;

                MainWindow = window;
                ShutdownMode = ShutdownMode.OnMainWindowClose;
                window.Show();

                // M3: proactive idle/expiry lock. Input resets the idle budget; the
                // timer clears the session (and raises SessionExpired, returning the
                // shell to login) when the budget or the server expiry has elapsed.
                DispatcherTimer idleTimer = new() { Interval = TimeSpan.FromSeconds(30) };
                bool monitorIdleSession = true;
                Task idleCheck = Task.CompletedTask;
                void OnIdleTimerTick(object? sender, EventArgs args)
                {
                    idleTimer.Stop();
                    idleCheck = CheckIdleSessionAsync();
                }

                async Task CheckIdleSessionAsync()
                {
                    try
                    {
                        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(3));
                        await pilotSession.LockSessionIfIdleOrExpiredAsync(cts.Token).ConfigureAwait(true);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Idle session lock check failed");
                    }
                    finally
                    {
                        if (monitorIdleSession && pilotSession.IsAuthenticated)
                        {
                            idleTimer.Start();
                        }
                    }
                }

                idleTimer.Tick += OnIdleTimerTick;
                idleTimer.Start();
                window.PreviewMouseDown += (_, _) => pilotSession.TouchActivity();
                window.PreviewKeyDown += (_, _) => pilotSession.TouchActivity();
                window.PreviewTouchDown += (_, _) => pilotSession.TouchActivity();
                window.PreviewMouseWheel += (_, _) => pilotSession.TouchActivity();

                PerformanceMarkers.StartupPhase("shell_shown");
#if DEBUG
                _agentUiBridge = services.GetService<AgentUiBridge>();
                _agentUiBridge?.Start(window, shellViewModel, session, localizer);
#endif
                await shellViewModel.LoadCyclesAsync().ConfigureAwait(true);
                await shellViewModel.LoadSchoolYearsAsync().ConfigureAwait(true);
                PerformanceMarkers.StartupPhase("switchers_loaded");

                // Open the home page once the year/cycle context exists; without
                // this the content area stays empty until a sidebar click.
                await shellViewModel.NavigateHomeAsync().ConfigureAwait(true);
                PerformanceMarkers.StartupPhase("shell_ready");

                bool relaunchLogin = await sessionEnded.Task.ConfigureAwait(true);
                monitorIdleSession = false;
                idleTimer.Stop();
                idleTimer.Tick -= OnIdleTimerTick;
                shellViewModel.LogoutCompleted -= OnLogoutCompleted;
                window.Closed -= OnWindowClosed;
                if (!relaunchLogin)
                {
                    await idleCheck.ConfigureAwait(true);
                    break;
                }

                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                MainWindow = null;
#if DEBUG
                _agentUiBridge?.Stop();
                _agentUiBridge = null;
#endif
                await window.CloseEndedSessionAsync().ConfigureAwait(true);
                await idleCheck.ConfigureAwait(true);
                navigation.ResetSession();
                services.GetRequiredService<Students.IStudentListFilterStore>().Save(new());
                services.GetRequiredService<PilotIdempotentOperationRunner>().ResetSession();
            }
        }
        catch (Exception ex)
        {
            PerformanceMarkers.StartupPhase("startup_failed");
            IsFatalOrFailedShutdown = true;
            ILocalizer localizer = _host?.Services.GetService<ILocalizer>() ?? new ResxLocalizer();
            UserError error = ErrorPresenter.Present(ex, localizer, Log.Logger, CommandErrorSink.NewErrorId);
            Log.Fatal("Startup failed {ErrorId}", error.ErrorId);
            MessageBox.Show(
                AppHostFactory.StartupFailureMessage(localizer, error),
                "Pencil2",
                MessageBoxButton.OK,
                MessageBoxImage.Error,
                MessageBoxResult.OK,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            Shutdown(1);
        }
    }

    /// <summary>Authenticates against Pencil2.Server over HTTPS and hydrates session scope and page overrides.</summary>
    private static async Task<bool> StartSessionAsync(IServiceProvider services)
    {
        ILocalizer localizer = services.GetRequiredService<ILocalizer>();
        Pencil2Options options = services.GetRequiredService<Pencil2Options>();
        PilotSessionState pilotSession = services.GetRequiredService<PilotSessionState>();
        ICommandErrorSink errors = services.GetRequiredService<ICommandErrorSink>();

        while (true)
        {
            LoginWindow pilotLogin = new(
                login: null,
                errors: errors,
                remembered: null,
                pilotSession: pilotSession,
                rememberedPilot: new RememberedPilotLogin(Path.Combine(options.DataDir, "pilot-login.json")),
                localizer: localizer);
            if (pilotLogin.ShowDialog() != true)
            {
                return false;
            }

            try
            {
                await services.GetRequiredService<AppSession>().InitializeAfterLoginAsync().ConfigureAwait(true);
                await services.GetRequiredService<PageRegistry>().LoadOverridesAsync().ConfigureAwait(true);
                return true;
            }
            catch (Exception ex) when (ex is Pencil2ApiException or HttpRequestException or TimeoutException
                or OperationCanceledException or AuthorizationException)
            {
                await pilotSession.LogoutAsync().ConfigureAwait(true);
                errors.Report(ex);
            }
        }
    }

    private static bool s_languageConfigured;

    private static void EnsureLanguageConfigured()
    {
        if (s_languageConfigured)
        {
            return;
        }

        s_languageConfigured = true;
        try
        {
            FrameworkElement.LanguageProperty.OverrideMetadata(
                typeof(FrameworkElement),
                new FrameworkPropertyMetadata(
                    System.Windows.Markup.XmlLanguage.GetLanguage(
                        System.Globalization.CultureInfo.CurrentUICulture.IetfLanguageTag)));
        }
        catch (InvalidOperationException)
        {
            // Already overridden (e.g. in test runner or secondary launch)
        }
    }

    private void ReleaseSingleInstance()
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        PerformanceMarkers.Shutdown();
#if DEBUG
        _agentUiBridge?.Stop();
        _agentUiBridge = null;
#endif
        if (_host is not null)
        {
            LogoutPilotOnExit(_host.Services.GetService<PilotSessionState>());

            Task.Run(() => _host.StopAsync()).GetAwaiter().GetResult();
            _host.Dispose();
            _host = null;
        }

        _singleInstance?.Dispose();
        _singleInstance = null;

        Log.CloseAndFlush();
        _pendingRestart?.CompleteDeferredLaunch();
        _pendingRestart = null;
        base.OnExit(e);
    }

    private static void LogoutPilotOnExit(PilotSessionState? pilotSession)
    {
        if (pilotSession is not { IsAuthenticated: true })
        {
            return;
        }

        try
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(3));
            Task.Run(() => pilotSession.LogoutAsync(cts.Token))
                .WaitAsync(TimeSpan.FromSeconds(3))
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Best-effort pilot logout on exit failed");
        }
    }
}
