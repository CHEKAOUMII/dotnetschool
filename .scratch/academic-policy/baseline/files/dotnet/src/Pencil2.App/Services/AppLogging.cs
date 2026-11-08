using System.Globalization;
using System.IO;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Extensions.Hosting;

namespace Pencil2.App.Services;

public static class AppLogging
{
    public static void ConfigureFileSink(LoggerConfiguration configuration, string logPath)
    {
        configuration
            .Enrich.FromLogContext()
            .WriteTo.File(
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: false,
                formatProvider: CultureInfo.InvariantCulture);
    }

    public static string ResolveLogPath(IConfiguration config) =>
        Pencil2Options.FromConfiguration(config).LogPath();

    public static IConfiguration BootstrapConfiguration(string[]? args) =>
        new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .AddCommandLine(args ?? [])
            .Build();

    public static ReloadableLogger CreateBootstrapLogger(string[]? args)
    {
        IConfiguration config = BootstrapConfiguration(args);
        string logPath = ResolveLogPath(config);
        string? directory = Path.GetDirectoryName(logPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var lc = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Debug(formatProvider: CultureInfo.InvariantCulture);
        ConfigureFileSink(lc, logPath);
        return lc.CreateBootstrapLogger();
    }
}
