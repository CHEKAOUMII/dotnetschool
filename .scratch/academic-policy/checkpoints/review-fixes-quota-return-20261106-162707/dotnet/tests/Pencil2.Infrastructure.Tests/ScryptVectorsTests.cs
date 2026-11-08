using System.Security.Cryptography;
using System.Text;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests;

public sealed class ScryptVectorsTests
{
    // RFC 7914, Section 12: P="", S="", N=16, r=1, p=1, dkLen=64.
    private const string Vector1Hex =
        "77d6576238657b203b19ca42c18a0497" +
        "f16b4844e3074ae8dfdffa3fede21442" +
        "fcd0069ded0948f8326a753a0fc81f17" +
        "e8d3e0fb2e0d3628cf35e20c38d18906";

    // RFC 7914, Section 12: P="password", S="NaCl", N=1024, r=8, p=16, dkLen=64.
    private const string Vector2Hex =
        "fdbabe1c9d3472007856e7190d01e9fe" +
        "7c6ad7cbc8237830e77376634b373162" +
        "2eaf30d92e22a3886ff109279d9830da" +
        "c727afb94a83ee6d8360cbdfa2cc0640";

    // RFC 7914, Section 12: P="pleaseletmein", S="SodiumChloride",
    // N=16384, r=8, p=1, dkLen=64 (same N/r/p as the Electron app).
    private const string Vector3Hex =
        "7023bdcb3afd7348461c06cd81fd38eb" +
        "fda8fbba904f8e3ea9b543f6545da1f2" +
        "d5432955613f0fcf62d49705242a9af9" +
        "e61e85dc0d651e40dfcf017b45575887";

    // Golden hash produced by the ORIGINAL Electron module
    // (main/auth/password.js hashPassword) with a fixed synthetic password
    // and fixed salt: hashPassword('SyntheticCompat-7kQ!',
    // '0123456789abcdef0123456789abcdef').
    private const string OriginalAppPassword = "SyntheticCompat-7kQ!";
    private const string OriginalAppStoredHash =
        "scrypt$0123456789abcdef0123456789abcdef$" +
        "6ec72540e32fa2338e36c5c2bf3fe5d2" +
        "78367e3672a03ff428e30a14275d8be0" +
        "d315aa3dcf81641f84e771fa37633380" +
        "2d32ac5932ddb31083ad6dd9da9d39c4";

    [Fact]
    public void Rfc7914Vector1EmptyInput()
    {
        byte[] actual = ScryptKdf.DeriveKey(string.Empty, string.Empty, 16, 1, 1, 64);
        Assert.Equal(Convert.FromHexString(Vector1Hex), actual);
    }

    [Fact]
    public void Rfc7914Vector2ParallelLanes()
    {
        byte[] salt = Encoding.ASCII.GetBytes("NaCl");
        byte[] actual = ScryptKdf.DeriveKey("password", salt, 1024, 8, 16, 64);
        Assert.Equal(Convert.FromHexString(Vector2Hex), actual);
    }

    // Regression: the legacy Auth.Scrypt guard used "r * p >= 30" and rejected
    // RFC 7914 vector 2 (r=8, p=16); the bound is 2^30 / 128 per Section 2.
    [Fact]
    public void LegacyScryptDerivesRfc7914Vector2()
    {
        byte[] password = Encoding.ASCII.GetBytes("password");
        byte[] salt = Encoding.ASCII.GetBytes("NaCl");
        byte[] actual = Scrypt.DeriveKey(password, salt, 1024, 8, 16, 64);
        Assert.Equal(Convert.FromHexString(Vector2Hex), actual);
    }

    [Fact]
    public void Rfc7914Vector3ElectronScaleParams()
    {
        byte[] password = Encoding.ASCII.GetBytes("pleaseletmein");
        byte[] salt = Encoding.ASCII.GetBytes("SodiumChloride");
        byte[] actual = ScryptKdf.DeriveKey(password, salt, 16384, 8, 1, 64);
        Assert.Equal(Convert.FromHexString(Vector3Hex), actual);
    }

    [Fact]
    public void OriginalAppGoldenHashVerifies()
    {
        string[] parts = OriginalAppStoredHash.Split('$');
        Assert.Equal(3, parts.Length);
        Assert.Equal("scrypt", parts[0]);

        // Node passes the stored hex salt as UTF-8 bytes (never hex-decoded).
        byte[] saltBytes = Encoding.UTF8.GetBytes(parts[1]);
        byte[] expected = Convert.FromHexString(parts[2]);
        Assert.Equal(ScryptKdf.ElectronKeyLength, expected.Length);

        byte[] actual = ScryptKdf.DeriveKey(
            OriginalAppPassword, saltBytes,
            ScryptKdf.ElectronN, ScryptKdf.ElectronR, ScryptKdf.ElectronP,
            ScryptKdf.ElectronKeyLength);
        Assert.True(CryptographicOperations.FixedTimeEquals(expected, actual));
    }

    [Fact]
    public void OriginalAppGoldenHashRejectsWrongPassword()
    {
        string[] parts = OriginalAppStoredHash.Split('$');
        byte[] saltBytes = Encoding.UTF8.GetBytes(parts[1]);
        byte[] expected = Convert.FromHexString(parts[2]);
        byte[] actual = ScryptKdf.DeriveKey(
            OriginalAppPassword + "WRONG", saltBytes,
            ScryptKdf.ElectronN, ScryptKdf.ElectronR, ScryptKdf.ElectronP,
            ScryptKdf.ElectronKeyLength);
        Assert.False(CryptographicOperations.FixedTimeEquals(expected, actual));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(1000)]
    public void InvalidCostParameterThrows(int n)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ScryptKdf.DeriveKey([], [], n, 8, 1, 32));
    }

    [Fact]
    public void InvalidBlockSizeThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ScryptKdf.DeriveKey([], [], 16, 0, 1, 32));
    }

    [Fact]
    public void InvalidParallelizationThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ScryptKdf.DeriveKey([], [], 16, 1, 0, 32));
    }

    [Fact]
    public void InvalidDerivedKeyLengthThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ScryptKdf.DeriveKey([], [], 16, 1, 1, 0));
    }

    [Fact]
    public void NullPasswordThrows()
    {
        Assert.Throws<ArgumentNullException>(
            () => ScryptKdf.DeriveKey((byte[])null!, [], 16, 1, 1, 32));
    }

    [Fact]
    public void NullSaltThrows()
    {
        Assert.Throws<ArgumentNullException>(
            () => ScryptKdf.DeriveKey([], (byte[])null!, 16, 1, 1, 32));
    }
}
