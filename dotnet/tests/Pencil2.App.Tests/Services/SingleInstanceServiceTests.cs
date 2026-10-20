using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Services;

/// <summary>M13: only one Pencil2 process may open the database.</summary>
public sealed class SingleInstanceServiceTests
{
    [Fact]
    public void SecondAcquireFailsUntilTheFirstInstanceIsDisposed()
    {
        using var first = new SingleInstanceService();
        Assert.True(first.TryAcquire());

        using (var second = new SingleInstanceService())
        {
            Assert.False(second.TryAcquire());
        }

        first.Dispose();

        using var third = new SingleInstanceService();
        Assert.True(third.TryAcquire());
    }
}
