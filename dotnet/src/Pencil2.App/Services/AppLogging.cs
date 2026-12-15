using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Hosting;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace Pencil2.App.Services;

public static partial class AppLogging
{
    private const string LogOutputTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    [GeneratedRegex(
        @"(?i)\b(password|passwd|pwd|secret|token|access[_-]?token|session[_-]?token|refresh[_-]?token|credential|authorization|api[_-]?key)\b(""?\s*[:=]\s*)(""[^""]*""|'[^']*'|[^\s,;\]\}]+)",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex SecretAssignmentPattern();

    [GeneratedRegex(
        @"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(
        @"(?:(?<![A-Za-z0-9])[A-Za-z]:[\\/]|\\\\)[^\r\n""'<>|]+",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 1000)]
    private static partial Regex WindowsPathPattern();

    public static void ConfigureFileSink(LoggerConfiguration configuration, string logPath)
    {
        configuration
            .Enrich.FromLogContext()
            .WriteTo.File(
                new SensitiveTextRedactingFormatter(),
                logPath,
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: false);
    }

    /// <summary>
    /// Scrubs secret assignments, bearer tokens, and absolute Windows paths from text
    /// destined for the log file (exception messages may otherwise leak file names,
    /// local data, or credential material — security review, low).
    /// </summary>
    public static string RedactSensitiveText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string scrubbed = BearerPattern().Replace(text, "Bearer ***");
        scrubbed = SecretAssignmentPattern().Replace(scrubbed, "$1$2***");
        scrubbed = WindowsPathPattern().Replace(scrubbed, "<path>");
        return scrubbed;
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
        Pencil2Options options = Pencil2Options.FromConfiguration(config);
        if (LocalDataDirectoryAcl.IsDefaultDataDirectory(options.DataDir))
        {
            _ = LocalDataDirectoryAcl.TryEnsureCurrentUserOnly(options.DataDir);
        }

        var lc = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Debug(formatProvider: CultureInfo.InvariantCulture);
        ConfigureFileSink(lc, options.LogPath());
        return lc.CreateBootstrapLogger();
    }

    /// <summary>File-sink formatter that redacts secrets and local paths from the rendered event.</summary>
    private sealed class SensitiveTextRedactingFormatter : ITextFormatter
    {
        private readonly MessageTemplateTextFormatter _inner =
            new(LogOutputTemplate, CultureInfo.InvariantCulture);

        public void Format(LogEvent logEvent, TextWriter output)
        {
            ArgumentNullException.ThrowIfNull(logEvent);
            ArgumentNullException.ThrowIfNull(output);

            using StringWriter buffer = new(CultureInfo.InvariantCulture);
            _inner.Format(logEvent, buffer);
            output.Write(RedactSensitiveText(buffer.ToString()));
        }
    }
}
