using System.IO;
using Microsoft.Extensions.Configuration;
using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Services;

/// <summary>M12: the global handler surfaces the exception message with the headline.</summary>
public sealed class AppHostFactoryTests
{
    [Fact]
    public void UnhandledMessageAppendsTheExceptionMessage()
    {
        var exception = new InvalidOperationException("database is locked");

        Assert.Equal(
            "حدث خطأ غير متوقع: database is locked",
            AppHostFactory.UnhandledMessage("حدث خطأ غير متوقع", exception));
    }

    [Fact]
    public void UnhandledMessageFallsBackToTheHeadlineForAnEmptyMessage()
    {
        Assert.Equal(
            "حدث خطأ غير متوقع",
            AppHostFactory.UnhandledMessage("حدث خطأ غير متوقع", new InvalidOperationException(string.Empty)));
    }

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
}
