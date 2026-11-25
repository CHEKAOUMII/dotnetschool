using Pencil2.App.Services;
using Pencil2.App.Settings;
using Xunit;

namespace Pencil2.App.Tests.Services;

/// <summary>M13: only one Pencil2 process may open the database.</summary>
public sealed class SingleInstanceServiceTests
{
    [Fact]
    public void DifferentDataFoldersGetDifferentMutexNames()
    {
        string first = Path.Combine(Path.GetTempPath(), "pencil2-first");
        string second = Path.Combine(Path.GetTempPath(), "pencil2-second");

        Assert.NotEqual(
            SingleInstanceService.BuildMutexName(first),
            SingleInstanceService.BuildMutexName(second));
    }

    [Fact]
    public void EquivalentFolderPathsGetTheSameMutexName()
    {
        string folder = Path.Combine(Path.GetTempPath(), "Pencil2-Same-Folder");

        Assert.Equal(
            SingleInstanceService.BuildMutexName(folder),
            SingleInstanceService.BuildMutexName(folder.ToUpperInvariant() + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void SecondAcquireFailsUntilTheFirstInstanceIsDisposed()
    {
        string folder = Path.Combine(Path.GetTempPath(), "pencil2-" + Guid.NewGuid().ToString("N"));
        using var first = new SingleInstanceService(OptionsFor(folder));
        Assert.True(first.TryAcquire());

        using (var second = new SingleInstanceService(OptionsFor(folder)))
        {
            Assert.False(second.TryAcquire());
        }

        first.Dispose();

        using var third = new SingleInstanceService(OptionsFor(folder));
        Assert.True(third.TryAcquire());
    }

    [Fact]
    public void AccessDeniedOpeningMutexIsTreatedAsAlreadyRunning()
    {
        string folder = Path.Combine(Path.GetTempPath(), "pencil2-" + Guid.NewGuid().ToString("N"));
        using var service = new SingleInstanceService(
            OptionsFor(folder),
            _ => throw new UnauthorizedAccessException());

        Assert.False(service.TryAcquire());
        Assert.False(service.IsFirstInstance);
    }

    private static Pencil2Options OptionsFor(string dataDir) =>
        new(Path.Combine(dataDir, "pencil2.db"), EncryptionEnabled: true, BackupKeepCount: 10);
}
