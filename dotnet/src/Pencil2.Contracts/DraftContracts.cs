using System.Security.Cryptography;
using System.Text.Json;

namespace Pencil2.Contracts;

public sealed record DraftTarget(string Page, string Cycle, string Year, string Section,
    DateOnly? Date = null, string? Subject = null, string? Semester = null, int PageNumber = 1);

public sealed record DraftReceipt(string OperationId, string RequestHash);
public sealed record DraftAccessRequest(DraftTarget Target, DraftReceipt? Receipt = null);
public enum DraftOutcome { Unknown, InFlight, Applied }
public sealed record DraftAccessResponse(long UserId, string Deployment, string Institution,
    byte[] Key, DraftOutcome Outcome);

/// <summary>Bind the stored operation id to the authorized draft destination. The
/// random nonce prevents correlation across different operations for that target.</summary>
public static class DraftOperationIds
{
    public static byte[] DeriveKey(byte[] accessKey) => HMACSHA256.HashData(accessKey, "draft-receipt-v1"u8);

    public static string Create(byte[] key)
    {
        Span<byte> nonce = stackalloc byte[16];
        RandomNumberGenerator.Fill(nonce);
        return Convert.ToHexStringLower(nonce) + Convert.ToHexStringLower(HMACSHA256.HashData(key, nonce).AsSpan(0, 16));
    }

    public static bool Matches(byte[] key, string id)
    {
        Span<byte> bytes = stackalloc byte[32];
        return id is { Length: 64 } && Convert.FromHexString(id, bytes, out _, out _) == System.Buffers.OperationStatus.Done
            && CryptographicOperations.FixedTimeEquals(bytes[16..], HMACSHA256.HashData(key, bytes[..16]).AsSpan(0, 16));
    }
}

/// <summary>Identical envelope for the write filter and read-only receipt checks.</summary>
public static class OperationDigest
{
    public static string Compute(string operation, string? cycle, string? year, string commandJson,
        SortedDictionary<string, string>? routes = null)
    {
        byte[] envelope = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Operation = operation,
            CycleCode = cycle?.Trim() ?? string.Empty,
            SelectedSchoolYear = year?.Trim() ?? string.Empty,
            RouteValues = routes ?? new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            CommandJson = commandJson,
        }, JsonSerializerOptions.Web);
        return Convert.ToHexStringLower(SHA256.HashData(envelope));
    }
}
