using System.Security.Cryptography;
using Pencil2.Infrastructure.Auth;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Auth;

/// <summary>H16/M23: PBKDF2 bounds and the D4 iteration bump.</summary>
public sealed class PasswordHasherTests
{
    private static string Pbkdf2Hash(string password, int iterations, int keyLength = 32)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, iterations, HashAlgorithmName.SHA256, keyLength);
        return $"pbkdf2${iterations}${Convert.ToHexString(salt).ToLowerInvariant()}${Convert.ToHexString(key).ToLowerInvariant()}";
    }

    [Fact]
    public void NewHashesUseSixHundredThousandIterationsAndVerify()
    {
        PasswordHasher hasher = new();

        string hash = hasher.Hash("Adm1n-passw0rd!");

        Assert.StartsWith("pbkdf2$600000$", hash);
        Assert.True(hasher.Verify("Adm1n-passw0rd!", hash));
        Assert.False(hasher.Verify("wrong", hash));
        Assert.False(hasher.NeedsRehash(hash));
    }

    [Fact]
    public void LegacyPbkdf2HashStillVerifiesAndIsMarkedForRehash()
    {
        PasswordHasher hasher = new();
        string legacy = Pbkdf2Hash("Adm1n-passw0rd!", iterations: 210_000);

        Assert.True(hasher.Verify("Adm1n-passw0rd!", legacy));
        Assert.True(hasher.NeedsRehash(legacy));
    }

    [Fact]
    public void UnboundedIterationCountIsRejectedWithoutDeriving()
    {
        PasswordHasher hasher = new();
        string salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        string expected = new('0', 64);

        // H16: used to attempt a two-billion-iteration PBKDF2.
        Assert.False(hasher.Verify("x", $"pbkdf2$2000000000${salt}${expected}"));
        Assert.False(hasher.Verify("x", $"pbkdf2$2000001${salt}${expected}"));
    }

    [Fact]
    public void NonStandardKeyLengthIsRejected()
    {
        PasswordHasher hasher = new();

        Assert.False(hasher.Verify("Adm1n-passw0rd!", Pbkdf2Hash("Adm1n-passw0rd!", 600_000, keyLength: 16)));
        string salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        Assert.False(hasher.Verify("x", $"pbkdf2$600000${salt}${new string('0', 200)}"));
    }

    [Theory]
    [InlineData("pbkdf2$abc$00$00")]
    [InlineData("pbkdf2$-1$00$00")]
    [InlineData("not-a-hash")]
    public void MalformedHashesAreRejected(string stored) =>
        Assert.False(new PasswordHasher().Verify("x", stored));
}
