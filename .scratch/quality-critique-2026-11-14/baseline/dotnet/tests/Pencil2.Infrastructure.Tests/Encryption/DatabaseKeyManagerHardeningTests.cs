using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>M22/H16/D3: corrupt key files fail as KeyUnlockException; owner slot re-wrap.</summary>
public sealed class DatabaseKeyManagerHardeningTests
{
    private static DatabaseKeyManager NewInitialized(string dir, out string recoveryKey)
    {
        DatabaseKeyManager keys = new(dir);
        recoveryKey = keys.Initialize("First-passw0rd!");
        return keys;
    }

    private static void MutateKeyFile(string dir, Action<JsonNode> mutate)
    {
        string path = Path.Combine(dir, "keys.json");
        JsonNode root = JsonNode.Parse(File.ReadAllText(path))
            ?? throw new InvalidOperationException("unreadable test key file");
        mutate(root);
        File.WriteAllText(path, root.ToJsonString());
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"Version\":1}")]
    [InlineData("null")]
    public void InvalidJsonThrowsKeyUnlockExceptionFromBothPaths(string contents)
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out _);
            File.WriteAllText(Path.Combine(dir, "keys.json"), contents);
            string anyRecoveryKey = RecoveryKey.Format(RecoveryKey.Generate());

            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("First-passw0rd!"));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(anyRecoveryKey));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TruncatedCiphertextThrowsKeyUnlockExceptionInsteadOfOverflow()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out string recoveryKey);
            MutateKeyFile(dir, root =>
            {
                root["Password"]!["Ciphertext"] = Convert.ToBase64String(new byte[4]);
                root["Recovery"]!["Ciphertext"] = Convert.ToBase64String(new byte[4]);
            });

            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("First-passw0rd!"));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(recoveryKey));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void InvalidBase64AndNonceLengthThrowKeyUnlockException()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out string recoveryKey);
            MutateKeyFile(dir, root =>
            {
                root["Password"]!["Salt"] = "!!!not-base64!!!";
                root["Recovery"]!["Nonce"] = Convert.ToBase64String(new byte[3]);
            });

            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("First-passw0rd!"));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(recoveryKey));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void UnboundedStoredIterationsAreRejectedQuickly()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out string recoveryKey);
            MutateKeyFile(dir, root => root["Password"]!["Iterations"] = 2_000_000_000);

            // Load() rejects the slot; no two-billion-iteration derivation happens.
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("First-passw0rd!"));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(recoveryKey));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PasswordOwnerIsPersistedAndReadByANewManager()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out _);
            Assert.Equal(0, keys.PasswordOwnerUserId);

            keys.SetPasswordOwner(7);

            Assert.Equal(7, keys.PasswordOwnerUserId);
            Assert.Equal(7, new DatabaseKeyManager(dir).PasswordOwnerUserId);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task DatabaseKeySlotSyncStagesAndPromotesOnlyTheOwner()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out string recoveryKey);
            byte[] dbKey = keys.UnlockWithDpapi();
            DatabaseKeySource source = new();
            source.Provision(dbKey);
            DatabaseKeySlotPasswordSync sync = new(keys, source);
            keys.SetPasswordOwner(7);

            Assert.Equal(7, await sync.GetOwnerUserIdAsync());
            Assert.False(await sync.StagePasswordAsync(8, "Other-passw0rd!"));
            Assert.False(await sync.PromoteStagedPasswordAsync(8));
            Assert.True(await sync.StagePasswordAsync(7, "New-passw0rd!"));
            Assert.True(await sync.PromoteStagedPasswordAsync(7));

            byte[] rotated = keys.UnlockWithPassword("New-passw0rd!");
            Assert.NotEqual(dbKey, rotated);
            Assert.Equal(rotated, source.Key);
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("First-passw0rd!"));
            // The recovery slot is untouched by a password change and resolves the
            // same (rotated) data key.
            Assert.Equal(rotated, keys.UnlockWithRecoveryKey(recoveryKey));

            // P1: a second rotation in the same session must verify the key source
            // against the newly written keys.json, not the stale first key.
            Assert.True(await sync.StagePasswordAsync(7, "Third-passw0rd!"));
            Assert.True(await sync.PromoteStagedPasswordAsync(7));
            byte[] rotatedAgain = keys.UnlockWithPassword("Third-passw0rd!");
            Assert.NotEqual(rotated, rotatedAgain);
            Assert.Equal(rotatedAgain, source.Key);
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("New-passw0rd!"));
            Assert.Equal(rotatedAgain, keys.UnlockWithRecoveryKey(recoveryKey));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task DatabaseKeySlotSyncFailsClosedWhenTheDatabaseIsLocked()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            DatabaseKeyManager keys = NewInitialized(dir, out _);
            keys.SetPasswordOwner(7);
            DatabaseKeySlotPasswordSync sync = new(keys, new DatabaseKeySource());

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sync.StagePasswordAsync(7, "New-passw0rd!"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConstructorRejectsOutOfRangeIterationConfiguration()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new DatabaseKeyManager(dir, new EncryptionOptions { Pbkdf2Iterations = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new DatabaseKeyManager(dir, new EncryptionOptions { Pbkdf2Iterations = 2_000_001 }));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
