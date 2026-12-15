using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Pencil2.Application.Issuance;
using Pencil2.Domain.Common;
using Pencil2.Domain.Issuance;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Security;

/// <summary>
/// Issues and validates short-lived, HMAC-signed calculation preview tokens.
/// A token is minted when the server returns the authoritative full student
/// profile and binds that exact profile's canonical
/// <see cref="AcademicGradingSnapshot"/> (by SHA-256 hash) to the issuing
/// actor, login session, education cycle, document/data school years, student
/// record, rule revision and, in multi-school hosting, the minting tenant and its
/// access generation. Issuance preparation must present a valid token,
/// which proves the frozen record is the server-authenticated preview.
///
/// The token lifetime is 15 minutes from server authentication of the profile
/// request, capped at the end of the issuing login session. Tokens are signed
/// with a purpose-derived key so correction tokens (a separate purpose sharing
/// the configured server signing secret) can never be replayed as previews.
/// </summary>
public sealed class CalculationPreviewTokenService(
    TimeProvider clock,
    IOptions<ServerOptions> options,
    TenantOperationScope? tenantScope = null)
{
    public const string Purpose = "calculation-preview-v1";

    public const string PreviewRequiredCode = "CALCULATION_PREVIEW_REQUIRED";

    public const string PreviewExpiredCode = "CALCULATION_PREVIEW_EXPIRED";

    public const string PreviewMismatchCode = "CALCULATION_PREVIEW_MISMATCH";

    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] PurposeKeyLabel =
        Encoding.UTF8.GetBytes("Pencil2 token purpose: calculation-preview-v1");

    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly TenantOperationScope? _tenantScope = tenantScope;
    private readonly byte[] _signingKey = DerivePurposeKey(
        (options ?? throw new ArgumentNullException(nameof(options))).Value.GetSigningKeyBytes());

    /// <summary>
    /// Mints a preview token for the canonical snapshot of the profile that was
    /// just authenticated and built for <paramref name="studentCode"/>.
    /// </summary>
    public (string Token, DateTimeOffset ExpiresAtUtc) Issue(
        ServerRequestContext context,
        AcademicGradingSnapshot snapshot,
        string studentCode)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(snapshot);
        string code = string.IsNullOrWhiteSpace(studentCode)
            ? snapshot.StudentCode?.Trim() ?? string.Empty
            : studentCode.Trim();

        (_, string snapshotHash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);

        DateTimeOffset now = _clock.GetUtcNow();
        DateTimeOffset expiresAtUtc = now.Add(Lifetime);
        DateTimeOffset sessionEnd = context.Session.AbsoluteExpiresAtUtc;
        if (sessionEnd < expiresAtUtc)
        {
            expiresAtUtc = sessionEnd;
        }

        TenantDestination? tenant = _tenantScope?.RequireCurrent();
        PreviewTokenPayload payload = new(
            Purpose: Purpose,
            SessionTokenHash: context.Session.TokenHash,
            UserId: context.Session.UserId,
            CycleCode: context.ActiveCycleCode?.Trim() ?? snapshot.CycleCode,
            DocumentSchoolYear: context.SelectedSchoolYear?.Trim() ?? snapshot.DocumentSchoolYear,
            DataSchoolYear: snapshot.DataSchoolYear,
            StudentCode: code,
            RuleSetId: snapshot.RuleSetId,
            RuleRevision: snapshot.RuleRevision,
            SnapshotSha256: snapshotHash,
            ExpiresAtUtc: expiresAtUtc,
            TenantId: tenant?.TenantId,
            AccessGeneration: tenant?.AccessGeneration);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        byte[] signatureBytes = HMACSHA256.HashData(_signingKey, payloadBytes);
        string token = $"{EncodeBase64Url(payloadBytes)}.{EncodeBase64Url(signatureBytes)}";
        return (token, expiresAtUtc);
    }

    /// <summary>
    /// Requires a valid preview token whose bindings match the current request
    /// session and the proposed frozen record. Failures are precise and
    /// recoverable: missing (<see cref="PreviewRequiredCode"/>), expired
    /// (<see cref="PreviewExpiredCode"/>), or otherwise mismatched
    /// (<see cref="PreviewMismatchCode"/>); the caller should refresh the
    /// profile preview and retry preparation with a fresh operation.
    /// </summary>
    public (string Json, string Hash) Validate(
        string? token,
        ServerRequestContext context,
        CalculationIssuanceRecord record)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(record);

        if (string.IsNullOrWhiteSpace(token))
        {
            throw new BusinessRuleException(
                "A calculation preview token is required; refresh the student profile preview before preparing issuance.",
                PreviewRequiredCode);
        }

        PreviewTokenPayload payload = ParseAndVerifyToken(token);

        DateTimeOffset now = _clock.GetUtcNow();
        if (now >= payload.ExpiresAtUtc)
        {
            throw new BusinessRuleException(
                "The calculation preview has expired; refresh the student profile preview before preparing issuance.",
                PreviewExpiredCode);
        }

        if (!MatchesRequestAndRecord(payload, context, record))
        {
            throw Mismatch();
        }

        AcademicGradingSnapshot? snapshot = AcademicGradingSnapshot.Deserialize(record.GradingSnapshotJson);
        if (snapshot is null || snapshot.IsBlank != record.IsBlank)
        {
            throw Mismatch();
        }

        (string canonicalJson, string canonicalHash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        if (!string.Equals(canonicalHash, payload.SnapshotSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw Mismatch();
        }

        return (canonicalJson, canonicalHash);
    }

    private PreviewTokenPayload ParseAndVerifyToken(string token)
    {
        int separatorIndex = token.IndexOf('.', StringComparison.Ordinal);
        if (separatorIndex <= 0
            || separatorIndex >= token.Length - 1
            || token.IndexOf('.', separatorIndex + 1) >= 0)
        {
            throw Mismatch();
        }

        string payloadPart = token[..separatorIndex];
        string signaturePart = token[(separatorIndex + 1)..];

        if (!TryDecodeBase64Url(payloadPart, out byte[] payloadBytes)
            || !TryDecodeBase64Url(signaturePart, out byte[] providedSignature))
        {
            throw Mismatch();
        }

        byte[] expectedSignature = HMACSHA256.HashData(_signingKey, payloadBytes);
        if (!CryptographicOperations.FixedTimeEquals(providedSignature, expectedSignature))
        {
            throw Mismatch();
        }

        PreviewTokenPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<PreviewTokenPayload>(payloadBytes, JsonOptions);
        }
        catch (JsonException)
        {
            throw Mismatch();
        }

        if (payload is null
            || !string.Equals(payload.Purpose, Purpose, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(payload.SessionTokenHash)
            || string.IsNullOrWhiteSpace(payload.SnapshotSha256))
        {
            throw Mismatch();
        }

        return payload;
    }

    private bool MatchesRequestAndRecord(
        PreviewTokenPayload payload,
        ServerRequestContext context,
        CalculationIssuanceRecord record)
    {
        return TenantMatches(payload)
            && string.Equals(payload.SessionTokenHash, context.Session.TokenHash, StringComparison.Ordinal)
            && payload.UserId == context.Session.UserId
            && string.Equals(payload.CycleCode, context.ActiveCycleCode?.Trim(), StringComparison.Ordinal)
            && string.Equals(payload.CycleCode, record.CycleCode?.Trim(), StringComparison.Ordinal)
            && string.Equals(payload.DocumentSchoolYear, context.SelectedSchoolYear?.Trim(), StringComparison.Ordinal)
            && string.Equals(payload.DocumentSchoolYear, record.DocumentSchoolYear?.Trim(), StringComparison.Ordinal)
            && string.Equals(payload.DataSchoolYear, record.DataSchoolYear?.Trim(), StringComparison.Ordinal)
            && string.Equals(payload.StudentCode, record.StudentCode?.Trim(), StringComparison.Ordinal)
            && payload.RuleSetId == record.RuleSetId
            && payload.RuleRevision == record.RuleRevision;
    }

    /// <summary>
    /// In multi-school hosting the token is bound to the tenant and access generation
    /// that minted it; a preview issued for school A never validates inside school B.
    /// Without a tenant scope (single-school hosting) tenant fields are ignored.
    /// </summary>
    private bool TenantMatches(PreviewTokenPayload payload)
    {
        if (_tenantScope is null)
        {
            return true;
        }

        TenantDestination destination = _tenantScope.RequireCurrent();
        return payload.TenantId == destination.TenantId
            && payload.AccessGeneration == destination.AccessGeneration;
    }

    private static BusinessRuleException Mismatch() => new(
        "The calculation preview token is invalid or does not match the proposed issuance; refresh the student profile preview before preparing issuance.",
        PreviewMismatchCode);

    private static byte[] DerivePurposeKey(byte[] signingKey) =>
        HMACSHA256.HashData(signingKey, PurposeKeyLabel);

    private static string EncodeBase64Url(byte[] bytes) => Base64Url.EncodeToString(bytes);

    private static bool TryDecodeBase64Url(string input, out byte[] bytes)
    {
        if (string.IsNullOrWhiteSpace(input) || !Base64Url.IsValid(input))
        {
            bytes = [];
            return false;
        }

        bytes = Base64Url.DecodeFromChars(input);
        return true;
    }

    private sealed record PreviewTokenPayload(
        string Purpose,
        string SessionTokenHash,
        long UserId,
        string CycleCode,
        string DocumentSchoolYear,
        string DataSchoolYear,
        string StudentCode,
        int? RuleSetId,
        int? RuleRevision,
        string SnapshotSha256,
        DateTimeOffset ExpiresAtUtc,
        Guid? TenantId = null,
        long? AccessGeneration = null);
}
