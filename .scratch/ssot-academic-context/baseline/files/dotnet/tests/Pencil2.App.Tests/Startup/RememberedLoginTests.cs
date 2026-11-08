using Pencil2.App.Startup;
using Xunit;

namespace Pencil2.App.Tests.Startup;

public sealed class RememberedLoginTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "p2-remember-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "login.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void LoadReturnsNullWhenNothingSaved()
    {
        Assert.Null(new RememberedLogin(FilePath).Load());
    }

    [Fact]
    public void SaveThenLoadRoundTripsTrimmedUserName()
    {
        var store = new RememberedLogin(FilePath);
        store.Save("  admin  ");

        Assert.Equal("admin", new RememberedLogin(FilePath).Load());
        Assert.DoesNotContain("password", File.ReadAllText(FilePath), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void SavingBlankForgetsUser(string? blank)
    {
        var store = new RememberedLogin(FilePath);
        store.Save("admin");
        store.Save(blank);

        Assert.Null(store.Load());
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void CorruptFileIsIgnored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{not json");

        Assert.Null(new RememberedLogin(FilePath).Load());
    }
}
