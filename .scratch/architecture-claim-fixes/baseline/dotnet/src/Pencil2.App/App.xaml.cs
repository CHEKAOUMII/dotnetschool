// WPF entry point. Startup order (plan G1): host -> unlock DB key -> migrate ->
// first-run wizard (if needed) -> login -> shell. Exit: encrypted backup.
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Shell;
using Pencil2.App.Startup;
using Pencil2.UI.Theming;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Serilog;

namespace Pencil2.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "WPF owns the Application lifetime; OnExit disposes the single-instance mutex.")]
public partial class App : System.Windows.Application
{
    private IHost? _host;
    private SingleInstanceService? _singleInstance;
    private ShutdownCoordinator? _shutdown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            Log.Logger = AppLogging.CreateBootstrapLogger(e.Args);
        }
        catch
        {
            // Keep default logger on failure; startup must not fail because of logging.
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        try
        {
            EnsureLanguageConfigured();
            SqliteConnectionFactory.EnsureInitialized();
            SqliteConnectionFactory.AssertCipherProvider();

            _host = AppHostFactory.Create(e.Args);
            Pencil2Options options = _host.Services.GetRequiredService<Pencil2Options>();

            // M13: refuse a second copy before it can open the same database.
            _singleInstance = new SingleInstanceService(options);
            if (!_singleInstance.TryAcquire(e.Args))
            {
                _singleInstance.Dispose();
                _singleInstance = null;
                _host.Dispose();
                _host = null;
                Shutdown();
                return;
            }

            IServiceProvider services = _host.Services;
            if (services.GetRequiredService<IAppRestart>() is ProcessAppRestart restart)
            {
                restart.BeforeLaunch = ReleaseSingleInstance;
            }

            IMessageService messages = services.GetRequiredService<IMessageService>();
            ILocalizer localizer = services.GetRequiredService<ILocalizer>();
            AppHostFactory.AttachGlobalHandlers(this, services.GetRequiredService<ICommandErrorSink>(), localizer);
            if (messages is WpfMessageService wpf)
            {
                wpf.EnableDialogFallback();
            }

            // M1: apply the persisted theme before any window (unlock/setup/login/shell) renders.
            services.GetRequiredService<ThemeManager>().Apply(Resources);

            if (!await StartSessionAsync(services).ConfigureAwait(true))
            {
                Shutdown();
                return;
            }

            INavigationService navigation = services.GetRequiredService<INavigationService>();
            PageRegistrations.RegisterFactories(
                navigation,
                vmType => PageViewModelFactory.Create(services, vmType));

            AppSession session = services.GetRequiredService<AppSession>();
            DatabaseLifecycle lifecycle = services.GetRequiredService<DatabaseLifecycle>();
            ShellViewModel shellViewModel = new(
                services.GetRequiredService<PageRegistry>(),
                navigation,
                messages,
                services.GetRequiredService<ThemeManager>(),
                localizer,
                services.GetRequiredService<Pencil2.App.Common.Mvvm.ICommandErrorSink>(),
                services.GetRequiredService<IModuleAvailability>(),
                session,
                session,
                session.User?.Role ?? "viewer",
                databaseLifecycle: lifecycle,
                documentPreview: services.GetRequiredService<Common.Documents.IDocumentPreviewPresentation>());
            services.GetRequiredService<DestinationSwitchBridge>().Attach(shellViewModel);
            _shutdown = new ShutdownCoordinator(
                services.GetRequiredService<IBackupService>(),
                visible => shellViewModel.IsShutdownBusy = visible,
                ex => Log.Error(ex, "Backup on exit failed"),
                lifecycle);
            ShellWindow window = new(_shutdown, navigation,
                _host.Services.GetRequiredService<Common.Documents.IDocumentOutputService>()) { DataContext = shellViewModel };
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
            await shellViewModel.LoadCyclesAsync().ConfigureAwait(true);
            await shellViewModel.LoadSchoolYearsAsync().ConfigureAwait(true);

            // Open the home page once the year/cycle context exists; without
            // this the content area stays empty until a sidebar click.
            await shellViewModel.NavigateHomeAsync().ConfigureAwait(true);

            // Task 21 / D-RF9: purge aged audit rows once per run, in the
            // background, on the shared side of the lifecycle gate.
            StartAuditRetention(services);
        }
        catch (Exception ex)
        {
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

    /// <summary>
    /// Task 21 / D-RF9: one background retention purge per run. It runs on the
    /// shared side of the database gate; a failure is logged and never blocks
    /// or crashes the app.
    /// </summary>
    private static void StartAuditRetention(IServiceProvider services)
    {
        DatabaseLifecycle lifecycle = services.GetRequiredService<DatabaseLifecycle>();
        AuditRetentionService retention = services.GetRequiredService<AuditRetentionService>();
        _ = Task.Run(async () =>
        {
            try
            {
                int purged = await lifecycle.RunSharedAsync(retention.PurgeAsync).ConfigureAwait(false);
                if (purged > 0)
                {
                    Log.Information("Audit retention purged {PurgedRows} rows", purged);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(ex, "Audit retention purge failed");
            }
        });
    }

    /// <summary>Unlock -> migrate -> first-run -> login. Returns false when the user cancels.</summary>
    private static async Task<bool> StartSessionAsync(IServiceProvider services)
    {
        StartupCoordinator startup = services.GetRequiredService<StartupCoordinator>();
        IFirstRunSetup setup = services.GetRequiredService<IFirstRunSetup>();

        if (!await startup.UnlockAsync(PromptUnlockAsync).ConfigureAwait(true))
        {
            return false;
        }

        if (!startup.KeyFileMissing)
        {
            await startup.MigrateAsync().ConfigureAwait(true);
            await startup.SeedLookupsAsync().ConfigureAwait(true);
        }

        if (await setup.IsSetupRequiredAsync().ConfigureAwait(true))
        {
            SetupWindow wizard = new(ActivatorUtilities.CreateInstance<SetupViewModel>(services));
            if (wizard.ShowDialog() != true)
            {
                return false;
            }
        }

        // H5/D5: page_role_access overrides must be in the sync cache before the
        // shell builds its sidebar and the first CanAccess call runs.
        await services.GetRequiredService<Navigation.PageRegistry>().LoadOverridesAsync().ConfigureAwait(true);

        Pencil2Options options = services.GetRequiredService<Pencil2Options>();
        LoginWindow login = new(
            services.GetRequiredService<LoginService>(),
            services.GetRequiredService<ICommandErrorSink>(),
            new RememberedLogin(Path.Combine(options.DataDir, "login.json")));
        if (login.ShowDialog() != true)
        {
            return false;
        }

        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync().ConfigureAwait(true);
        await startup.EnsureYearRulesAsync().ConfigureAwait(true);

        return true;
    }

    private static Task<UnlockAttempt?> PromptUnlockAsync(string? error)
    {
        UnlockWindow dialog = new(error);
        return Task.FromResult(dialog.ShowDialog() == true ? dialog.Result : null);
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

    protected override async void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (e.Cancel || _shutdown is null || _shutdown.IsCompleted)
        {
            return;
        }

        // Windows wants to end the session. Give the exit backup the same bounded
        // path as OnExit, then shut down; never start a second backup.
        e.Cancel = true;
        await CompleteSessionEndingAsync(_shutdown).ConfigureAwait(true);
    }

    private async Task CompleteSessionEndingAsync(ShutdownCoordinator shutdown)
    {
        try
        {
            if (shutdown.BackupAttempted)
            {
                await shutdown.WaitForBackupAsync(ShutdownCoordinator.ExitBackupTimeout)
                    .ConfigureAwait(true);
            }
            else
            {
                await shutdown.RequestCloseAsync(static () => { }, ShutdownCoordinator.ExitBackupTimeout)
                    .ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Session-ending backup failed");
        }
        finally
        {
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            // The shell Closing path records the backup task as soon as it starts.
            // OnExit waits for that task (bounded) instead of starting a second
            // backup; the fallback only covers exits that never showed a window.
            DatabaseLifecycle? lifecycle = _host.Services.GetService<DatabaseLifecycle>();
            if (_shutdown?.BackupAttempted == true)
            {
                if (!_shutdown.WaitForBackupAsync(ShutdownCoordinator.ExitBackupTimeout)
                    .GetAwaiter().GetResult())
                {
                    Log.Warning(
                        "The exit backup did not complete successfully within {Timeout}",
                        ShutdownCoordinator.ExitBackupTimeout);
                }
            }
            else if (lifecycle?.State != DatabaseLifecycleState.Closing)
            {
                BackupOnExit(_host.Services);
            }

            Task.Run(() => _host.StopAsync()).GetAwaiter().GetResult();
            _host.Dispose();
            _host = null;
        }

        _singleInstance?.Dispose();
        _singleInstance = null;

        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>Encrypted backup with rotation (F11). Never blocks exit on failure.</summary>
    private static void BackupOnExit(IServiceProvider services)
    {
        try
        {
            Pencil2Options options = services.GetRequiredService<Pencil2Options>();
            DatabaseKeySource keys = services.GetRequiredService<DatabaseKeySource>();
            if (!File.Exists(options.DbPath))
            {
                return;
            }

            if (options.EncryptionEnabled && !keys.IsProvisioned)
            {
                Log.Warning("Skipping backup on exit: database encryption is enabled but key is not provisioned.");
                return;
            }

            IBackupService backup = services.GetRequiredService<IBackupService>();
            using var cts = new CancellationTokenSource();
            cts.CancelAfter(ShutdownCoordinator.ExitBackupTimeout);
            Task.Run(() => backup.CreateBackupAsync(BackupReason.Routine, cts.Token))
                .WaitAsync(ShutdownCoordinator.ExitBackupTimeout)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Backup on exit failed");
        }
    }
}
