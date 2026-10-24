using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.App.Tests;

/// <summary>Builds the exact production container against a throw-away data folder.</summary>
internal sealed class TestHost : IDisposable
{
    public TestHost(string? dir = null, bool encrypted = true, bool keepFiles = false)
    {
        _keepFiles = keepFiles;
        DataDir = dir ?? Path.Combine(Path.GetTempPath(), "pencil2-apptests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDir);
        SqliteConnectionFactory.EnsureInitialized();
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DbPath"] = Path.Combine(DataDir, "pencil2.db"),
            ["Encryption:Enabled"] = encrypted ? "true" : "false",
        }).Build();
        ServiceCollection services = new();
        AppHostFactory.ConfigureServices(services, config);
        Registrations = services;
        Services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false });
    }

    private readonly bool _keepFiles;

    public string DataDir { get; }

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
