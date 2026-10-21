using System;
using System.IO;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>R4: encryption is enabled, so a non-SQLCipher provider must fail closed.</summary>
public sealed class CipherProviderGuardTests
{
    [Fact]
    public void DefaultProbeFindsSqlCipher()
    {
        SqliteConnectionFactory.EnsureInitialized();
        SqliteConnectionFactory.AssertCipherProvider();
    }

    [Fact]
    public void EmptyCipherVersionThrows()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => SqliteConnectionFactory.AssertCipherProvider(() => string.Empty));
        Assert.Contains("SQLCipher", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullCipherVersionThrows()
    {
        Assert.Throws<InvalidOperationException>(
            () => SqliteConnectionFactory.AssertCipherProvider(() => null));
    }

    [Fact]
    public void FactoryThrowsOnFirstEncryptedOpenWhenProbeReportsNoCipher()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-guard-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(
            dbPath,
            () => null,
            encryptionEnabled: true,
            cipherVersionProbe: () => null);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(factory.CreateDbContext);
        Assert.Contains("plaintext", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FactoryDoesNotCheckTheProviderWhenEncryptionIsDisabled()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-guard-" + Guid.NewGuid().ToString("N") + ".db");
        int probes = 0;
        var factory = new Pencil2DbContextFactory(
            dbPath,
            () => null,
            encryptionEnabled: false,
            cipherVersionProbe: () =>
            {
                probes++;
                return null;
            });

        using var context = factory.CreateDbContext();
        Assert.Equal(0, probes);
    }
}
