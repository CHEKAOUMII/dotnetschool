using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.App.Tests;

/// <summary>Builds the exact production container against a throw-away data folder.</summary>
internal sealed class TestHost : IDisposable
{
    public TestHost(string? dir = null, bool encrypted = true, bool keepFiles = false, TimeProvider? clock = null)
    {
        _keepFiles = keepFiles;
        DataDir = dir ?? Path.Combine(Path.GetTempPath(), "pencil2-apptests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDir);
        SqliteConnectionFactory.EnsureInitialized();
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DbPath"] = Path.Combine(DataDir, "pencil2.db"),
        }).Build();
        ServiceCollection services = new();
        Pencil2Options options = Pencil2Options.FromConfiguration(config) with { EncryptionEnabled = encrypted };
        AppHostFactory.ConfigureServices(services, config, options);
        if (clock is not null)
        {
            services.AddSingleton(clock);
        }
        // Restore ends with a relaunch. Tests must never spawn a process, so the
        // production restart hook is replaced with a recording no-op by default.
        Restart = new RecordingAppRestart();
        services.AddSingleton<IAppRestart>(Restart);
        Registrations = services;
        // Match the production host (AppHostFactory): a page graph that cannot be
        // built must fail in tests, not only when the shell first navigates to it.
        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private readonly bool _keepFiles;

    public string DataDir { get; }

    /// <summary>Records restore-triggered relaunches instead of starting a process.</summary>
    public RecordingAppRestart Restart { get; }

    /// <summary>The production registrations, for tests that must inspect bindings.</summary>
    public ServiceCollection Registrations { get; }

    public ServiceProvider Services { get; }

    public string DbPath => Path.Combine(DataDir, "pencil2.db");

    public void Dispose()
    {
        Services.Dispose();
        TestDb.ClearPool(DbPath);
        if (_keepFiles)
        {
            return;
        }

        try
        {
            Directory.Delete(DataDir, recursive: true);
        }
        catch (IOException)
        {
            // best effort: SQLite may still hold a handle briefly
        }
    }
}
