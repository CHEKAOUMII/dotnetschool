using Xunit;
using System.IO;
using Pencil2.App.Common.Documents;

namespace Pencil2.App.Tests.Common.Documents;

public class BrowserProfileLeaseTests
{
    [Fact]
    public void LiveLeaseIsSkippedAndReleasedLeaseIsCleaned()
    {
        string root = Path.Combine(BrowserProfileLease.LocalRoot, "tests-" + Guid.NewGuid());
        var lease = BrowserProfileLease.CreateIn(root);
        try
        {
            Assert.Equal(0, BrowserProfileLease.CleanupInactive(root));
            Assert.True(Directory.Exists(lease.SessionPath));
            Assert.True(lease.ReleaseAfterBrowserExit());
            Assert.Equal(1, BrowserProfileLease.CleanupInactive(root));
            Assert.False(Directory.Exists(lease.SessionPath));
        }
        finally { lease.ReleaseAfterBrowserExit(); lease.CleanupReleased(); if (Directory.Exists(root)) { Directory.Delete(root); } }
    }

    [Fact]
    public void LockedInactiveLeaseIsDeferredUntilLockReleased()
    {
        string root = Path.Combine(BrowserProfileLease.LocalRoot, "tests-" + Guid.NewGuid());
        var lease = BrowserProfileLease.CreateIn(root);
        try
        {
            Assert.True(lease.ReleaseAfterBrowserExit());
            using (var locked = new FileStream(Path.Combine(lease.SessionPath, "lease"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { Assert.Equal(0, BrowserProfileLease.CleanupInactive(root)); }
            Assert.True(lease.CleanupReleased());
            Assert.False(Directory.Exists(lease.SessionPath));
        }
        finally { lease.ReleaseAfterBrowserExit(); lease.CleanupReleased(); if (Directory.Exists(root)) { Directory.Delete(root); } }
    }

    [Fact]
    public void UnknownAndMalformedMarkersAreSkipped()
    {
        string root = Path.Combine(BrowserProfileLease.LocalRoot, "tests-" + Guid.NewGuid());
        string unknown = Path.Combine(root, "unknown");
        string malformed = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(unknown);
        Directory.CreateDirectory(malformed);
        try
        {
            File.WriteAllText(Path.Combine(malformed, "owner.json"), "{");
            Assert.Equal(0, BrowserProfileLease.CleanupInactive(root));
            Assert.True(Directory.Exists(unknown));
            Assert.True(Directory.Exists(malformed));
        }
        finally { File.Delete(Path.Combine(malformed, "owner.json")); Directory.Delete(malformed); Directory.Delete(unknown); Directory.Delete(root); }
    }

    [Fact]
    public void OutsideOwnedRootIsRejected()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(() => BrowserProfileLease.CreateIn(root));
        Assert.Throws<InvalidOperationException>(() => BrowserProfileLease.CleanupInactive(root));
    }
}


