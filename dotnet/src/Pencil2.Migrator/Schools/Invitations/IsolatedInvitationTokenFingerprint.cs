using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Isolated, not activated: pure invitation-token fingerprinting for batch 14
/// rehearsal (spec §5.1). A token is 256 random bits; only its SHA-256
/// fingerprint (64 lowercase hex characters) may ever be stored. The plaintext
/// token format (43 base64url characters) is deliberately rejected wherever a
/// stored fingerprint is expected, so explicit plaintext storage cannot round-trip.
/// </summary>
public static class IsolatedInvitationTokenFingerprint
{
    public const int TokenLengthBytes = 32;

    public const int FingerprintLengthHex = 64;

    public const int LifetimeHours = 24;

    public static TimeSpan Lifetime => TimeSpan.FromHours(LifetimeHours);

    public static byte[] GenerateTokenBytes() => RandomNumberGenerator.GetBytes(TokenLengthBytes);

    public static string EncodeTokenText(ReadOnlySpan<byte> tokenBytes)
    {
        if (tokenBytes.Length != TokenLengthBytes)
        {
            throw new ArgumentException(
                $"An isolated invitation token must be exactly {TokenLengthBytes} bytes (256 bits).",
                nameof(tokenBytes));
        }

        return Convert.ToBase64String(tokenBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool TryDecodeTokenText(string? tokenText, out byte[]? tokenBytes)
    {
        tokenBytes = null;
        if (string.IsNullOrWhiteSpace(tokenText) || tokenText.Length != 43)
        {
            return false;
        }

        string base64 = tokenText.Trim().Replace('-', '+').Replace('_', '/');
        switch (base64.Length % 4)
        {
            case 0:
                break;
            case 2:
                base64 += "==";
                break;
            case 3:
                base64 += "=";
                break;
            default:
                return false;
        }

        try
        {
            byte[] decoded = Convert.FromBase64String(base64);
            if (decoded.Length != TokenLengthBytes)
            {
                return false;
            }

            // Reject non-canonical encodings (padding or ignored characters).
            if (!string.Equals(EncodeTokenText(decoded), tokenText.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            tokenBytes = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string ComputeFingerprintHex(ReadOnlySpan<byte> tokenBytes)
    {
        if (tokenBytes.Length != TokenLengthBytes)
        {
            throw new ArgumentException(
                $"Only a {TokenLengthBytes}-byte token can be fingerprinted.",
                nameof(tokenBytes));
        }

        byte[] hash = SHA256.HashData(tokenBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool TryComputeFingerprintHex(string? tokenText, out string? fingerprintHex)
    {
        fingerprintHex = null;
        if (!TryDecodeTokenText(tokenText, out byte[]? tokenBytes) || tokenBytes is null)
        {
            return false;
        }

        fingerprintHex = ComputeFingerprintHex(tokenBytes);
        return true;
    }

    /// <summary>
    /// Validates a value proposed for storage as a fingerprint. Plaintext tokens,
    /// truncated hashes and any non-canonical form are rejected.
    /// </summary>
    public static string RequireStoredFingerprint(string? fingerprintHex)
    {
        if (!IsStoredFingerprint(fingerprintHex))
        {
            throw new ArgumentException(
                "Stored invitation fingerprints must be the 64-character lowercase hex SHA-256 digest; plaintext tokens are never storable.",
                nameof(fingerprintHex));
        }

        return fingerprintHex!.ToLowerInvariant();
    }

    public static bool IsStoredFingerprint(string? fingerprintHex)
    {
        if (fingerprintHex is null || fingerprintHex.Length != FingerprintLengthHex)
        {
            return false;
        }

        foreach (char c in fingerprintHex)
        {
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Constant-time candidate check; every malformed input simply does not match.</summary>
    public static bool MatchesToken(string? candidateTokenText, string? storedFingerprintHex)
    {
        if (!IsStoredFingerprint(storedFingerprintHex))
        {
            return false;
        }

        if (!TryDecodeTokenText(candidateTokenText, out byte[]? candidateBytes) || candidateBytes is null)
        {
            return false;
        }

        byte[] candidateHash = SHA256.HashData(candidateBytes);
        byte[] storedHash = Convert.FromHexString(storedFingerprintHex!);
        return CryptographicOperations.FixedTimeEquals(candidateHash, storedHash);
    }

    public static DateTimeOffset ComputeExpiresAtUtc(DateTimeOffset issuedAtUtc) =>
        issuedAtUtc.Add(Lifetime);

    /// <summary>Expiry is exclusive: the exact expiry instant is already invalid.</summary>
    public static bool IsExpired(DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        nowUtc >= expiresAtUtc;

    /// <summary>SHA-256 of UTF-8 text, kept for synthetic test traces (never for tokens).</summary>
    internal static string ComputeTextFingerprintHex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
