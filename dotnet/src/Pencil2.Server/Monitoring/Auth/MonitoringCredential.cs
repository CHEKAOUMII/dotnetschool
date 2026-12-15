using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Pencil2.Server.Monitoring;

internal sealed class MonitoringCredential(string username, byte[] salt, byte[] hash, byte[] totpKey)
{
    private const int Iterations = 600_000;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static MonitoringCredential? Create(string? username, string? passwordHash, string? totpSecret)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Length > 128 || username.Trim() != username ||
            passwordHash is not { Length: 69 } || passwordHash[24] != '.' || totpSecret is not { Length: 32 })
        {
            return null;
        }

        byte[] salt = new byte[16];
        byte[] hash = new byte[32];
        if (!Convert.TryFromBase64Chars(passwordHash.AsSpan(0, 24), salt, out int saltLength) ||
            saltLength != salt.Length ||
            !Convert.TryFromBase64Chars(passwordHash.AsSpan(25), hash, out int hashLength) ||
            hashLength != hash.Length)
        {
            return null;
        }

        byte[] key = new byte[20];
        int buffer = 0;
        int bufferedBits = 0;
        int output = 0;
        foreach (char digit in totpSecret)
        {
            int value = Base32Alphabet.IndexOf(digit);
            if (value < 0)
            {
                return null;
            }

            buffer = (buffer << 5) | value;
            bufferedBits += 5;
            if (bufferedBits >= 8)
            {
                bufferedBits -= 8;
                key[output++] = (byte)(buffer >> bufferedBits);
                buffer &= (1 << bufferedBits) - 1;
            }
        }

        return new MonitoringCredential(username, salt, hash, key);
    }

    public bool VerifyPassword(string? submittedUsername, string? password)
    {
        if (submittedUsername is not { Length: > 0 and <= 128 } || password is not { Length: > 0 and <= 512 })
        {
            return false;
        }

        Span<byte> actualHash = stackalloc byte[32];
        Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, actualHash, Iterations, HashAlgorithmName.SHA256);
        bool matches = CryptographicOperations.FixedTimeEquals(actualHash, hash);
        CryptographicOperations.ZeroMemory(actualHash);
        return matches && string.Equals(username, submittedUsername, StringComparison.Ordinal);
    }

    public long? FindTotpStep(string? code, DateTimeOffset now)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
        {
            return null;
        }

        long currentStep = now.ToUnixTimeSeconds() / 30;
        Span<byte> submitted = stackalloc byte[6];
        System.Text.Encoding.ASCII.GetBytes(code, submitted);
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
}
