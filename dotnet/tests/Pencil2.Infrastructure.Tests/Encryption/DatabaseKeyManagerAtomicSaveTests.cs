using System.IO;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>H8: keys.json must never be left in a partially written state.</summary>
public sealed class DatabaseKeyManagerAtomicSaveTests
{
    private static string NewDataDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void FailedReplaceKeepsTheOldKeyFileIntact()
    {
        string dir = NewDataDir();
        try
        {
            string path = Path.Combine(dir, "keys.json");
            var manager = new DatabaseKeyManager(dir);
            manager.Initialize("Old-passw0rd!");
            byte[] before = File.ReadAllBytes(path);
            byte[] dbKey = manager.UnlockWithDpapi();

            // Hold a read handle without FileShare.Delete so the rename in
            // File.Replace fails, after Save has already read the old file.
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Assert.ThrowsAny<IOException>(() => manager.ChangePassword(dbKey, "New-passw0rd!"));
            }

            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.False(File.Exists(path + ".tmp"));
            Assert.Equal(dbKey, manager.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SuccessfulReplaceWritesValidFileAndKeepsBakCopy()
    {
        string dir = NewDataDir();
        try
        {
            string path = Path.Combine(dir, "keys.json");
            var manager = new DatabaseKeyManager(dir);
            manager.Initialize("Old-passw0rd!");
            byte[] oldBytes = File.ReadAllBytes(path);
            byte[] dbKey = manager.UnlockWithDpapi();

            manager.ChangePassword(dbKey, "New-passw0rd!");

            Assert.False(File.Exists(path + ".tmp"));
            Assert.True(File.Exists(path + ".bak"));
            Assert.Equal(oldBytes, File.ReadAllBytes(path + ".bak"));
            Assert.Equal(dbKey, manager.UnlockWithPassword("New-passw0rd!"));
            Assert.Throws<KeyUnlockException>(() => manager.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
