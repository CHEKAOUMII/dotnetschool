using System.IO;
using Microsoft.Extensions.Configuration;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.App.Tests.Services;

public sealed class AppHostFactoryTests
{
    [Fact]
    public void LogsFollowTheConfiguredDatabaseDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-data-" + Guid.NewGuid().ToString("N"));
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DbPath"] = Path.Combine(dir, "custom.db"),
            })
            .Build();

        Pencil2Options options = Pencil2Options.FromConfiguration(configuration);

        Assert.Equal(dir, options.DataDir);
        Assert.Equal(Path.Combine(dir, "logs", "pencil2-.log"), options.LogPath());
    }

    [Fact]
    public void ResolveLogPathMatchesWithAndWithoutDbPath()
    {
        IConfiguration withDbPath = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DbPath"] = @"X:\custom\school.db",
            })
            .Build();

        Assert.Equal(@"X:\custom\logs\pencil2-.log", AppLogging.ResolveLogPath(withDbPath));

        IConfiguration withoutDbPath = new ConfigurationBuilder().Build();
        string expectedDefault = Path.Combine(Pencil2Options.DataDirectory(), "logs", "pencil2-.log");
        Assert.Equal(expectedDefault, AppLogging.ResolveLogPath(withoutDbPath));
    }

    [Fact]
    public void BootstrapConfigurationResolvesLogPathFromCommandLine()
    {
        IConfiguration config = AppLogging.BootstrapConfiguration(["--DbPath=X:\\a\\pencil2.db"]);
        Assert.Equal(@"X:\a\logs\pencil2-.log", AppLogging.ResolveLogPath(config));
    }

    [Fact]
    public void FatalMessageUnexpectedErrorIncludesReferenceSuffix()
    {
        ResxLocalizer localizer = new();
        UserError error = new(ErrorKind.Unexpected, "dummy", MessageSeverity.Error, "A1B2C3D4", " (رقم المرجع: A1B2C3D4)");

        string message = AppHostFactory.FatalMessage(localizer, error);

        Assert.Contains(localizer.GetString(KnownFailureKeys.Fatal), message);
        Assert.EndsWith(" (رقم المرجع: A1B2C3D4)", message);
    }

    [Fact]
    public void FatalMessageExpectedErrorHasNoReferenceSuffix()
    {
        ResxLocalizer localizer = new();
        UserError error = new(ErrorKind.Expected, "فشل متوقع", MessageSeverity.Warning, null, string.Empty);

        string message = AppHostFactory.FatalMessage(localizer, error);

        Assert.Equal(localizer.GetString(KnownFailureKeys.Fatal), message);
        Assert.DoesNotContain("رقم المرجع", message);
    }

    [Fact]
    public void StartupFailureMessageExpectedErrorShowsExpectedMessage()
    {
        ResxLocalizer localizer = new();
        BusinessRuleException ex = new("فشل إعداد أولي");
        UserError error = ErrorPresenter.Present(ex, localizer, Serilog.Log.Logger, () => "12345678");

        string message = AppHostFactory.StartupFailureMessage(localizer, error);

        Assert.Equal($"{localizer.GetString(KnownFailureKeys.StartupFailed)}\nفشل إعداد أولي", message);
        Assert.DoesNotContain("12345678", message);
    }

    [Fact]
    public void StartupFailureMessageUnexpectedErrorShowsGenericTextAndReferenceId()
    {
        ResxLocalizer localizer = new();
        InvalidOperationException ex = new("secret database error");
        UserError error = ErrorPresenter.Present(ex, localizer, Serilog.Log.Logger, () => "87654321");

        string message = AppHostFactory.StartupFailureMessage(localizer, error);

        Assert.StartsWith(localizer.GetString(KnownFailureKeys.StartupFailed), message);
        Assert.Contains(localizer.GetString("ErrorUnexpected"), message);
        Assert.Contains("87654321", message);
        Assert.DoesNotContain("secret database error", message);
    }
}
