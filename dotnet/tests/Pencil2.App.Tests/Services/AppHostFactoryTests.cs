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
}
