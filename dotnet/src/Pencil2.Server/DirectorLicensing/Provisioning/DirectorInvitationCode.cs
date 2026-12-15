using System.Security.Cryptography;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Personal first-director invitation code format for unit 07. This mirrors
/// the migrator-side token format (<c>IsolatedInvitationTokenFingerprint</c>):
/// 32 random bytes rendered as a 43-character base64url string, with only the
/// lowercase hex SHA-256 fingerprint ever stored. The server assembly cannot
/// reference the migrator, so the decode/fingerprint rules are restated here
/// and must stay byte-compatible with the trusted provisioner that issues
/// codes. A plaintext code is never logged or persisted by this unit.
/// </summary>
internal static class DirectorInvitationCode
{
    internal const int TokenLengthBytes = 32;
    internal const int TokenTextLength = 43;

    internal static (string Code, string FingerprintHex) Generate()
    {
        byte[] tokenBytes = RandomNumberGenerator.GetBytes(TokenLengthBytes);
        return (EncodeTokenText(tokenBytes), ComputeFingerprintHex(tokenBytes));
    }

    internal static bool TryComputeFingerprintHex(string? code, out string? fingerprintHex)
    {
        fingerprintHex = null;
        if (!TryDecodeTokenText(code, out byte[]? tokenBytes) || tokenBytes is null)
        {
            return false;
        }

        fingerprintHex = ComputeFingerprintHex(tokenBytes);
        return true;
    }

    internal static string ComputeFingerprintHex(ReadOnlySpan<byte> tokenBytes)
    {
        if (tokenBytes.Length != TokenLengthBytes)
        {
            throw new ArgumentException(
                $"A director invitation code must be exactly {TokenLengthBytes} bytes (256 bits).",
                nameof(tokenBytes));
        }

        byte[] hash = SHA256.HashData(tokenBytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Expiry is exclusive: the exact expiry instant is already invalid.</summary>
    internal static bool IsExpired(DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
        nowUtc >= expiresAtUtc;

    internal static string EncodeTokenText(ReadOnlySpan<byte> tokenBytes)
    {
        if (tokenBytes.Length != TokenLengthBytes)
        {
            throw new ArgumentException(
                $"A director invitation code must be exactly {TokenLengthBytes} bytes (256 bits).",
                nameof(tokenBytes));
        }

        return Convert.ToBase64String(tokenBytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static bool TryDecodeTokenText(string? code, out byte[]? tokenBytes)
    {
        tokenBytes = null;
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != TokenTextLength)
        {
            return false;
        }

        string trimmed = code.Trim();
        string base64 = trimmed.Replace('-', '+').Replace('_', '/');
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

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return false;
        }

        // Reject non-canonical encodings (padding or ignored characters).
        if (decoded.Length != TokenLengthBytes
            || !string.Equals(EncodeTokenText(decoded), trimmed, StringComparison.Ordinal))
        {
            return false;
        }

        tokenBytes = decoded;
        return true;
    }
}
