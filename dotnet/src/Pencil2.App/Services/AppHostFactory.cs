// F2: Generic Host + Serilog + global exception handlers.
// The WPF entry point (Program.cs / App.xaml, out of this package's scope)
// calls AppHostFactory.Create() and AttachGlobalHandlers().
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Serilog;
using System.Windows.Threading;
#if DEBUG
using Pencil2.App.Diagnostics;
#endif

namespace Pencil2.App.Services;

public sealed record Pencil2Options(
    string DbPath,
    bool EncryptionEnabled,
    int BackupKeepCount,
    int BackupKeepDays = 14,
    int BackupKeepPreMigration = 3)
{
    public static Pencil2Options FromConfiguration(IConfiguration config)
    {
        // A restart from the former practice instance must never open the school database.
        if (config["PracticeSchoolYear"] is not null)
        {
            throw new Pencil2.Domain.Common.BusinessRuleException(
                "افتح التطبيق من اختصاره المعتاد، ثم أعد فتح السنة المطلوبة من مركز الاستيراد.");
        }

        string? configuredDataDir = config["DataDir"];
        string dbPath = config["DbPath"]
            ?? (!string.IsNullOrWhiteSpace(configuredDataDir)
                ? Path.Combine(Path.GetFullPath(configuredDataDir.Trim()), "pencil2.db")
                : DefaultDbPath());

        // Release builds never honor Encryption:Enabled=false from configuration
        // (environment/command line included); the downgrade stays a Debug/test aid.
        bool encryptionEnabled =
#if DEBUG
            config.GetValue("Encryption:Enabled", true);
#else
            true;
#endif

        return new(
            dbPath,
            encryptionEnabled,
            config.GetValue("Backup:Keep", 10),
            config.GetValue("Backup:KeepDays", 14),
            config.GetValue("Backup:KeepPreMigration", 3));
    }

    /// <summary>Folder holding the DB, key file and backups (derived from <see cref="DbPath"/>).</summary>
    public string DataDir => Path.GetDirectoryName(Path.GetFullPath(DbPath)) ?? DataDirectory();

    public static string DataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pencil2");

    public static string DefaultDbPath() => Path.Combine(DataDirectory(), "pencil2.db");

    /// <summary>M8: one data directory per process; logs live beside the DB.</summary>
    public string LogPath() => Path.Combine(DataDir, "logs", "pencil2-.log");
}

public static class AppHostFactory
{
    private static volatile bool s_isFatalOrFailedShutdown;

    internal static bool IsFatalOrFailedShutdown
    {
        get => s_isFatalOrFailedShutdown;
        set => s_isFatalOrFailedShutdown = value;
    }

    internal static bool ShouldRunExitBackup(
        bool recoveryMode,
        bool isFatalOrFailedShutdown,
        DatabaseLifecycleState? lifecycleState) =>
        !recoveryMode && !isFatalOrFailedShutdown && lifecycleState != DatabaseLifecycleState.Closing;

    public static IHost Create(string[]? args = null) => CreateHostBuilder(args).Build();

    /// <summary>
    /// Builds the host pipeline without building the container, so configuration
    /// composition can be exercised with a temporary content root.
    /// </summary>
    internal static IHostBuilder CreateHostBuilder(string[]? args)
    {
        // Keep the generic host's provider order: command line > environment > JSON.
        return Host.CreateDefaultBuilder(args)
            // N16: fail at startup, in every environment, when the graph is
            // incomplete or a singleton captures a scoped service.
            .UseDefaultServiceProvider((_, options) => ConfigureProviderValidation(options))
            .UseSerilog((context, services, logger) =>
            {
                // M8: the log folder follows the configured DbPath instead of
                // the hard-coded LocalApplicationData\Pencil2.
                string logPath = AppLogging.ResolveLogPath(context.Configuration);
                string? dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                logger
                    .ReadFrom.Configuration(context.Configuration)
                    .ReadFrom.Services(services);
                AppLogging.ConfigureFileSink(logger, logPath);
            })
            .ConfigureServices((context, services) => ConfigureServices(services, context.Configuration));
    }

    /// <summary>Provider validation is mandatory, so a broken graph never waits for the first navigation.</summary>
    internal static void ConfigureProviderValidation(ServiceProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.ValidateOnBuild = true;
        options.ValidateScopes = true;
    }

    /// <summary>
    /// Registers every service of the app. Public so tests can build the exact production
    /// container (with a temp <c>DbPath</c>) without starting WPF or Serilog.
    /// </summary>
    public static void ConfigureServices(IServiceCollection services, IConfiguration configuration) =>
        ConfigureServices(services, configuration, Pencil2Options.FromConfiguration(configuration));

    internal static void ConfigureServices(
        IServiceCollection services, IConfiguration configuration, Pencil2Options options)
    {
        ServerPilotOptions pilotOptions = ServerPilotOptions.FromConfiguration(configuration);
        if (!pilotOptions.Enabled)
        {
            // Automated SQLite test fixtures only (ADR-0003); production runs in server mode.
            SqliteConnectionFactory.EnsureInitialized();
        }

        Directory.CreateDirectory(options.DataDir);
        if (LocalDataDirectoryAcl.IsDefaultDataDirectory(options.DataDir)
            && !LocalDataDirectoryAcl.TryEnsureCurrentUserOnly(options.DataDir))
        {
            Log.Warning("Could not restrict the local data directory ACL; continuing with inherited permissions");
        }

        services.AddSingleton(options);
        services.AddSingleton(pilotOptions);
        services.AddSingleton<Pencil2.App.Startup.IOfficeDeviceBindingStore>(
            new Pencil2.App.Startup.OfficeDeviceBindingStore(Path.Combine(options.DataDir, "office-binding.json")));
        services.AddSingleton<PilotIdempotentOperationRunner>();
        services.AddSingleton(sp => new PilotSessionState(
            sp.GetRequiredService<ServerPilotOptions>(),
            sp.GetRequiredService<Pencil2.Application.Auth.SessionContext>(),
            sp.GetService<Func<Uri, Pencil2.Contracts.Client.IPencil2PilotClient>>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetService<Pencil2.App.Startup.IOfficeDeviceBindingStore>()));
        services.AddSingleton<ILocalizer, ResxLocalizer>();
        services.AddSingleton<IMessageService, WpfMessageService>();
        services.AddSingleton<IShortcutService, ShortcutService>();
        services.AddSingleton<ICommandErrorSink, CommandErrorSink>();
        // Task 9 / D-RF8: the process-wide database gate and its relaunch hook.
        services.AddSingleton<DatabaseLifecycle>();
        services.AddSingleton<IAppRestart, ProcessAppRestart>();
        services.AddSingleton<Navigation.PageRegistry>();
        services.AddSingleton<Navigation.INavigationService, Navigation.NavigationService>();
        services.AddSingleton(_ => new Pencil2.UI.Theming.ThemeManager(
            Path.Combine(options.DataDir, "settings.json"),
            static (message, error) => Log.Warning(error, "{ThemeSettingsFailure}", message),
            initialPalette: Pencil2.UI.Theming.AppPalette.Atlas));
        services.AddSingleton<Students.IStudentListFilterStore>(
            _ => new Students.JsonStudentListFilterStore(Path.Combine(options.DataDir, "students-list-filters.json")));
        // Key provisioning: login/first-run unlocks via DatabaseKeyManager
        // and provisions the result into this shared source (null until
        // unlock; encrypted opens fail closed while it is null).
        // In server mode these descriptors must remain valid for constructor validation,
        // but resolving any local SQLite key/backup path fails before touching SQLCipher.
        DatabaseKeySource? keySource = null;
        EncryptionOptions encryptionOptions = new();
        configuration.GetSection(EncryptionOptions.SectionName).Bind(encryptionOptions);
        services.AddSingleton(encryptionOptions);
        if (pilotOptions.Enabled)
        {
            services.AddSingleton<DatabaseKeySource>(
                _ => ThrowLocalSqliteDisabled<DatabaseKeySource>());
            services.AddSingleton<IRecoveryKeyPrompt>(
                _ => ThrowLocalSqliteDisabled<IRecoveryKeyPrompt>());
            services.AddSingleton<DatabaseKeyManager>(_ => ThrowLocalSqliteDisabled<DatabaseKeyManager>());
            services.AddSingleton<DatabaseKeySlotPasswordSync>(
                _ => ThrowLocalSqliteDisabled<DatabaseKeySlotPasswordSync>());
            services.AddSingleton<Pencil2.Application.SettingsMin.IDatabaseKeyPasswordSlot>(
                _ => ThrowLocalSqliteDisabled<Pencil2.Application.SettingsMin.IDatabaseKeyPasswordSlot>());
            services.AddSingleton<EncryptedBackupService>(
                _ => ThrowLocalSqliteDisabled<EncryptedBackupService>());
            services.AddSingleton<IBackupService>(_ => ThrowLocalSqliteDisabled<IBackupService>());
        }
        else
        {
            keySource = new DatabaseKeySource();
            services.AddSingleton(keySource);
            services.AddSingleton<IRecoveryKeyPrompt, WpfRecoveryKeyPrompt>();
            services.AddSingleton(new DatabaseKeyManager(options.DataDir, encryptionOptions, options.DbPath));
            // D3: the first-run admin's login password owns the DB-key password slot.
            // D-RF8: the App-level decorator puts the promote rekey on the exclusive
            // side of the gate; Infrastructure stays unaware of the gate.
            services.AddSingleton<DatabaseKeySlotPasswordSync>();
            services.AddSingleton<Pencil2.Application.SettingsMin.IDatabaseKeyPasswordSlot>(provider =>
                new GatedDatabaseKeySlot(
                    provider.GetRequiredService<DatabaseKeySlotPasswordSync>(),
                    provider.GetRequiredService<DatabaseLifecycle>()));
            services.AddSingleton(provider => new EncryptedBackupService(
                options.DbPath,
                options.DataDir,
                () => keySource!.Key,
                new BackupOptions
                {
                    KeepCount = options.BackupKeepCount,
                    KeepDailyDays = options.BackupKeepDays,
                    KeepPreMigration = options.BackupKeepPreMigration,
                },
                provider.GetRequiredService<TimeProvider>(),
                Path.Combine(options.DataDir, encryptionOptions.KeyFileName),
                recoveryPrompt: provider.GetRequiredService<IRecoveryKeyPrompt>()));
            services.AddSingleton<IBackupService>(provider => new GatedBackupService(
                provider.GetRequiredService<EncryptedBackupService>(),
                provider.GetRequiredService<DatabaseLifecycle>(),
                provider.GetRequiredService<IAppRestart>()));
        }

        services.AddPencil2Session();
        Func<byte[]?> sqliteKeyProvider = pilotOptions.Enabled
            ? static () => null
            : () => keySource!.Key;
        services.AddPencil2Data(options.DbPath, sqliteKeyProvider, options.EncryptionEnabled);
        if (pilotOptions.Enabled)
        {
            // Replace the SQLite factory registered by AddPencil2Data with a fail-closed factory.
            // Shared ViewModels can still construct cleanly in DI, while any attempt to open or
            // create a local SQLite DbContext fails immediately before touching disk or SQLCipher.
            services.AddSingleton<IDbContextFactory<Pencil2DbContext>, FailClosedServerModeDbContextFactory>();
        }

        // Registered after AddPencil2Data so the App-level decorator is the
        // IUnitOfWork every consumer receives; Infrastructure stays unaware.
        services.AddTransient<IUnitOfWork>(provider => new GatedUnitOfWork(
            new EfUnitOfWork(provider.GetRequiredService<AmbientDbScope>()),
            provider.GetRequiredService<DatabaseLifecycle>()));
        services.AddPencil2Application();
        if (pilotOptions.Enabled)
        {
            // Keep LoginService registered for constructor-validation compatibility,
            // but fail closed if legacy code attempts to resolve the SQLite login path.
            services.AddTransient<LoginService>(_ => ThrowLocalSqliteDisabled<LoginService>());
        }

#if DEBUG
        services.AddSingleton<AgentUiBridge>();
#endif
        services.AddCorrectionStores();
        if (pilotOptions.Enabled)
        {
            services.AddPencil2PilotOverrides();
        }
    }

    private static T ThrowLocalSqliteDisabled<T>() =>
        throw new InvalidOperationException(
            $"{typeof(T).Name} is unavailable when ServerPilot is enabled; use Pencil2.Server.");

    private sealed class FailClosedServerModeDbContextFactory : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => ThrowLocalSqliteDisabled<Pencil2DbContext>();

        public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<Pencil2DbContext>(new InvalidOperationException(
                $"{nameof(Pencil2DbContext)} is unavailable when ServerPilot is enabled; use Pencil2.Server."));
    }

    /// <summary>
    /// Global fail-safe handlers: recoverable domain failures become a toast,
    /// while an unknown UI-thread exception is fatal (dialog + shutdown).
    /// </summary>
    public static void AttachGlobalHandlers(System.Windows.Application app, ICommandErrorSink errors, ILocalizer localizer)
    {
        app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            if (ExceptionTriage.IsRecoverable(e.Exception))
            {
                errors.Report(e.Exception);
                return;
            }

            IsFatalOrFailedShutdown = true;
            UserError error = errors.Describe(e.Exception);
            Log.Fatal("Fatal UI exception {ErrorId}; shutting down", error.ErrorId);
            System.Windows.MessageBox.Show(
                FatalMessage(localizer, error),
                "Pencil2",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error,
                System.Windows.MessageBoxResult.OK,
                System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
            app.Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled AppDomain exception (terminating: {IsTerminating})", e.IsTerminating);
            if (e.IsTerminating)
            {
                Log.CloseAndFlush();
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
    }

    internal static string FatalMessage(ILocalizer localizer, UserError error) =>
        localizer.GetString(KnownFailureKeys.Fatal) + error.ReferenceSuffix;

    internal static string StartupFailureMessage(ILocalizer localizer, UserError error) =>
        $"{localizer.GetString(KnownFailureKeys.StartupFailed)}\n{error.Message}";
}
