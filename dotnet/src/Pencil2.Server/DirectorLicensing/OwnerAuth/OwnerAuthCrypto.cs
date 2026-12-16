using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Cryptographic helpers for the persistent platform-owner factor: PBKDF2
/// password material in the established
/// <c>&lt;base64 16-byte salt&gt;.&lt;base64 32-byte hash&gt;</c> format
/// (600,000 SHA-256 iterations), RFC 6238 TOTP with a ±1 step window and
/// fixed-time compares, SHA-256 hex digests for tokens/proofs, and
/// single-use backup-code hashing. No secret is ever logged or returned.
/// </summary>
internal static class OwnerAuthCrypto
{
    internal const int Pbkdf2Iterations = 600_000;

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private static readonly byte[] DummySalt = new byte[16];
    private static readonly byte[] DummyHash = new byte[32];

    internal static string HashPassword(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        Span<byte> hash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, hash, Pbkdf2Iterations, HashAlgorithmName.SHA256);
        string material = string.Concat(
            Convert.ToBase64String(salt), ".", Convert.ToBase64String(hash));
        CryptographicOperations.ZeroMemory(hash);
        CryptographicOperations.ZeroMemory(salt);
        return material;
    }

    internal static bool VerifyPassword(string? storedMaterial, string? password)
    {
        ParsedPassword? parsed = ParsedPassword.TryParse(storedMaterial);
        return VerifyPassword(parsed, password);
    }

    private static bool VerifyPassword(ParsedPassword? parsed, string? password)
    {
        if (password is not { Length: > 0 and <= 512 })
        {
            return false;
        }

        byte[] salt = parsed?.Salt ?? DummySalt;
        byte[] expectedHash = parsed?.Hash ?? DummyHash;
        Span<byte> actualHash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, actualHash, Pbkdf2Iterations, HashAlgorithmName.SHA256);
        bool matches = CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        CryptographicOperations.ZeroMemory(actualHash);
        return parsed is not null && matches;
    }

    /// <summary>Runs the same PBKDF2 cost against dummy material (unknown owners).</summary>
    internal static void BurnDummyPasswordWork(string? password)
    {
        ReadOnlySpan<char> effective = password is { Length: > 0 and <= 512 }
            ? password.AsSpan()
            : "owner-factor-dummy-password".AsSpan();
        Span<byte> hash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(effective, DummySalt, hash, Pbkdf2Iterations, HashAlgorithmName.SHA256);
        CryptographicOperations.ZeroMemory(hash);
    }

    /// <summary>Decodes a 32-character Base32 secret into its 20-byte key, or null when malformed.</summary>
    internal static byte[]? TryDecodeTotpSecret(string? secretBase32)
    {
        if (secretBase32 is null)
        {
            return null;
        }

        string normalized = secretBase32.Trim().ToUpperInvariant();
        if (normalized.Length != 32)
        {
            return null;
        }

        byte[] key = new byte[20];
        int buffer = 0;
        int bufferedBits = 0;
        int output = 0;
        foreach (char symbol in normalized)
        {
            int value = Base32Alphabet.IndexOf(symbol, StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | value;
            bufferedBits += 5;
            if (bufferedBits >= 8)
            {
                if (output >= key.Length)
                {
                    return null;
                }

                bufferedBits -= 8;
                key[output++] = (byte)(buffer >> bufferedBits);
                buffer &= (1 << bufferedBits) - 1;
            }
        }

        return output == key.Length ? key : null;
    }

    internal static bool IsValidTotpSecret(string? secretBase32) =>
        TryDecodeTotpSecret(secretBase32) is not null;

    /// <summary>
    /// Finds the TOTP step (−1/0/+1 around <paramref name="now"/>) a 6-digit
    /// code belongs to, evaluating every step with a fixed-time compare, or
    /// null when the code is malformed or outside the window. Replay
    /// against the durable last-accepted step is the caller's check.
    /// </summary>
    internal static long? FindTotpStep(byte[] totpKey, string? code, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(totpKey);
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        long currentStep = now.ToUniversalTime().ToUnixTimeSeconds() / 30;
        Span<byte> submitted = stackalloc byte[6];
        Encoding.ASCII.GetBytes(code, submitted);
        Span<byte> expected = stackalloc byte[6];
        Span<byte> counter = stackalloc byte[8];
        Span<byte> digest = stackalloc byte[20];
        long? match = null;
        for (long step = Math.Max(0, currentStep - 1); step <= currentStep + 1; step++)
        {
            BinaryPrimitives.WriteInt64BigEndian(counter, step);
            // HMAC-SHA1 is the RFC 6238 TOTP default for authenticator interoperability.
#pragma warning disable CA5350
            HMACSHA1.HashData(totpKey, counter, digest);
#pragma warning restore CA5350
            int offset = digest[^1] & 0x0f;
            int value = (BinaryPrimitives.ReadInt32BigEndian(digest[offset..]) & int.MaxValue) % 1_000_000;
            for (int digit = expected.Length - 1; digit >= 0; digit--)
            {
                expected[digit] = (byte)('0' + value % 10);
                value /= 10;
            }

            if (CryptographicOperations.FixedTimeEquals(submitted, expected))
            {
                match = step;
            }
        }

        return match;
    }

    internal static string NewOpaqueToken() =>
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    internal static string Sha256Hex(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    /// <summary>Fixed-time comparison of two equal-length hex digests.</summary>
    internal static bool FixedTimeHexEquals(string? presentedHex, string? storedHex)
    {
        if (presentedHex is null || storedHex is null || presentedHex.Length != storedHex.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(presentedHex), Encoding.ASCII.GetBytes(storedHex));
    }

    internal static bool FixedTimeHashEquals(string? presentedRaw, string? storedHashHex) =>
        presentedRaw is not null && FixedTimeHexEquals(Sha256Hex(presentedRaw), storedHashHex);

    internal static string NormalizeContact(string contact) =>
        contact.Trim().ToLowerInvariant();

    internal static string NormalizeBackupCode(string code) =>
        code.Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();

    internal static string HashBackupCode(string code) =>
        Sha256Hex(NormalizeBackupCode(code));

    private sealed record ParsedPassword(byte[] Salt, byte[] Hash)
    {
        internal static ParsedPassword? TryParse(string? material)
        {
            if (material is not { Length: 69 } || material[24] != '.')
            {
                return null;
            }

            byte[] salt = new byte[16];
            byte[] hash = new byte[32];
            if (!Convert.TryFromBase64Chars(material.AsSpan(0, 24), salt, out int saltLength)
                || saltLength != salt.Length
                || !Convert.TryFromBase64Chars(material.AsSpan(25), hash, out int hashLength)
                || hashLength != hash.Length)
            {
                return null;
            }

            return new ParsedPassword(salt, hash);
        }
    }
}
