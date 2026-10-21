// F2: Generic Host + Serilog + global exception handlers.
// The WPF entry point (Program.cs / App.xaml, out of this package's scope)
// calls AppHostFactory.Create() and AttachGlobalHandlers().
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Encryption;
using Serilog;
using System.Windows;
using System.Windows.Threading;

namespace Pencil2.App.Services;

public sealed record Pencil2Options(
    string DbPath,
    bool EncryptionEnabled,
    int BackupKeepCount)
{
    public static Pencil2Options FromConfiguration(IConfiguration config) => new(
        config["DbPath"] ?? DefaultDbPath(),
        config.GetValue("Encryption:Enabled", true),
        config.GetValue("Backup:Keep", 10));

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
    public static IHost Create(string[]? args = null)
    {
        // Production startup ordering: the SQLCipher native provider must win
        // before any connection (EF or direct) opens. App.OnStartup also calls
        // this first; repeating it here keeps non-WPF hosts (tests, tools) safe.
        SqliteConnectionFactory.EnsureInitialized();

        var host = Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration(config => config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true))
            .UseSerilog((context, services, logger) =>
            {
                // M8: the log folder follows the configured DbPath instead of
                // the hard-coded LocalApplicationData\Pencil2.
                string logPath = Pencil2Options.FromConfiguration(context.Configuration).LogPath();
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                logger
                    .ReadFrom.Configuration(context.Configuration)
                    .ReadFrom.Services(services)
                    .Enrich.FromLogContext()
                    .WriteTo.File(
                        logPath,
                        rollingInterval: RollingInterval.Day,
                        retainedFileCountLimit: 14,
                        shared: false,
                        formatProvider: System.Globalization.CultureInfo.InvariantCulture);
            })
            .ConfigureServices((context, services) => ConfigureServices(services, context.Configuration))
            .Build();

        return host;
    }

    /// <summary>
    /// Registers every service of the app. Public so tests can build the exact production
    /// container (with a temp <c>DbPath</c>) without starting WPF or Serilog.
    /// </summary>
    public static void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        var options = Pencil2Options.FromConfiguration(configuration);
        Directory.CreateDirectory(options.DataDir);

        services.AddSingleton(options);
        services.AddSingleton<ILocalizer, ResxLocalizer>();
        services.AddSingleton<IMessageService, WpfMessageService>();
        services.AddSingleton<IPrintService, NotConfiguredPrintService>();
        services.AddSingleton<IShortcutService, ShortcutService>();
        services.AddSingleton<IFilterManager, FilterManager>();
        services.AddSingleton<ICommandErrorSink, CommandErrorSink>();
        services.AddSingleton<Navigation.PageRegistry>();
        services.AddSingleton<Navigation.INavigationService, Navigation.NavigationService>();
        services.AddSingleton(_ => new Theming.ThemeManager(Path.Combine(options.DataDir, "settings.json")));
        services.AddSingleton<Students.IStudentListFilterStore>(
            _ => new Students.JsonStudentListFilterStore(Path.Combine(options.DataDir, "students-list-filters.json")));
        // Key provisioning: login/first-run unlocks via DatabaseKeyManager
        // and provisions the result into this shared source (null until
        // unlock; encrypted opens fail closed while it is null).
        DatabaseKeySource keySource = new();
        services.AddSingleton(keySource);
        EncryptionOptions encryptionOptions = new();
        configuration.GetSection(EncryptionOptions.SectionName).Bind(encryptionOptions);
        services.AddSingleton(encryptionOptions);
        services.AddSingleton(new DatabaseKeyManager(options.DataDir, encryptionOptions, options.DbPath));
        // D3: the first-run admin's login password owns the DB-key password slot.
        services.AddSingleton<Pencil2.Application.SettingsMin.IDatabaseKeyPasswordSlot, DatabaseKeySlotPasswordSync>();
        services.AddSingleton<IBackupService>(provider => new EncryptedBackupService(
            options.DbPath,
            options.DataDir,
            () => keySource.Key,
            new BackupOptions { KeepCount = options.BackupKeepCount },
            provider.GetRequiredService<TimeProvider>(),
            Path.Combine(options.DataDir, encryptionOptions.KeyFileName)));
        services.AddPencil2Session();
        services.AddPencil2Data(options.DbPath, () => keySource.Key, options.EncryptionEnabled);
        services.AddPencil2Application();
    }

    /// <summary>
    /// Global fail-safe handlers: recoverable domain failures become a toast,
    /// while an unknown UI-thread exception is fatal (dialog + shutdown).
    /// </summary>
    public static void AttachGlobalHandlers(System.Windows.Application app, IMessageService messages, ILocalizer localizer)
    {
        app.DispatcherUnhandledException += (_, e) =>
        {
            if (ExceptionTriage.IsRecoverable(e.Exception))
            {
                Log.Error(e.Exception, "Recoverable UI exception");
                e.Handled = true;
                messages.Toast(
                    UnhandledMessage(localizer.GetString("ErrorUnexpected"), e.Exception),
                    MessageSeverity.Error);
                return;
            }

            Log.Fatal(e.Exception, "Unhandled UI exception");
            e.Handled = true;
            System.Windows.MessageBox.Show(
                UnhandledMessage(localizer.GetString("ErrorUnexpected"), e.Exception),
                "Pencil2",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error,
                System.Windows.MessageBoxResult.OK,
                System.Windows.MessageBoxOptions.RtlReading | System.Windows.MessageBoxOptions.RightAlign);
            app.Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Log.Fatal(e.ExceptionObject as Exception, "Unhandled AppDomain exception");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error(e.Exception, "Unobserved task exception");
            e.SetObserved();
        };
    }

    /// <summary>
    /// M12: the toast keeps the localized headline but also shows the exception
    /// message, so a half-state failure is diagnosable instead of generic.
    /// </summary>
    public static string UnhandledMessage(string headline, Exception exception) =>
        string.IsNullOrWhiteSpace(exception.Message)
            ? headline
            : $"{headline}: {exception.Message}";
}
