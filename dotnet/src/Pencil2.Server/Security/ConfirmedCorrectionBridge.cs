using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Security;

/// <summary>
/// Issues short-lived, single-use, HMAC-signed correction tokens bound to the active session
/// and rehydrates <see cref="ConfirmedCorrection.Current"/> across HTTP request boundaries.
/// </summary>
public interface IServerCorrectionTokenService
{
    CorrectionPrepareResponse Prepare(CorrectionOperation operation, string boundReason);

    Task<T> ExecuteWithConfirmedCorrectionAsync<T>(
        ConfirmedCorrectionEnvelope envelope,
        CorrectionOperation expectedOperation,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default);
}

/// <summary>
/// Default <see cref="IServerCorrectionTokenService"/> using HMAC-SHA256 signatures and an atomic
/// in-memory pending-nonce registry to prevent replay and cross-session/target tampering.
/// </summary>
public sealed class ServerCorrectionTokenService(
    ICorrectionSession correctionSession,
    ServerRequestContextAccessor requestAccessor,
    TimeProvider clock,
    IOptions<ServerOptions> options,
    TenantOperationScope? tenantScope = null) : IServerCorrectionTokenService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ICorrectionSession _correctionSession = correctionSession ?? throw new ArgumentNullException(nameof(correctionSession));
    private readonly TenantOperationScope? _tenantScope = tenantScope;
    private readonly ServerRequestContextAccessor _requestAccessor = requestAccessor ?? throw new ArgumentNullException(nameof(requestAccessor));
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IOptions<ServerOptions> _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly byte[] _signingKey = (options ?? throw new ArgumentNullException(nameof(options))).Value.GetSigningKeyBytes();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pendingNonces = new(StringComparer.Ordinal);

    public CorrectionPrepareResponse Prepare(CorrectionOperation operation, string boundReason)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (string.IsNullOrWhiteSpace(boundReason))
        {
            throw new BusinessRuleException(
                "A non-empty correction reason is required.",
                "CORRECTION_REASON_REQUIRED");
        }
        string normalizedReason = boundReason.Trim();

        ServerRequestContext requestContext = _requestAccessor.Current
            ?? throw new BusinessRuleException(
                "An authenticated server request context is required to prepare a correction.",
                "CORRECTION_UNAUTHENTICATED");

        try
        {
            using PendingCorrection pending = new CorrectionExecution(_correctionSession, _clock).Prepare(operation);
        }
        catch (InvalidOperationException ex)
        {
            throw new BusinessRuleException(ex.Message, AcademicWriteGuardErrorCodes.NonCurrentYear, ex);
        }

        DateTimeOffset now = _clock.GetUtcNow();
        PurgeExpiredNonces(now);

        DateTimeOffset expiresAtUtc = now.AddMinutes(_options.Value.CorrectionTokenLifetimeMinutes);
        string nonce = EncodeBase64Url(RandomNumberGenerator.GetBytes(24));

        TenantDestination? tenant = _tenantScope?.RequireCurrent();
        CorrectionTokenPayload payload = new(
            SessionTokenHash: requestContext.Session.TokenHash,
            UserId: requestContext.Session.UserId,
            OperationName: operation.Name.Trim(),
            SchoolYear: SchoolYearCalendar.ValidateSchoolYear(operation.SchoolYear),
            CycleCode: operation.CycleCode.Trim(),
            CapabilityName: operation.Capability.Name,
            CapabilityPageId: operation.Capability.PageId,
            Target: operation.Target,
            BoundReason: normalizedReason,
            Nonce: nonce,
            ExpiresAtUtc: expiresAtUtc,
            TenantId: tenant?.TenantId,
            AccessGeneration: tenant?.AccessGeneration);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        byte[] signatureBytes = HMACSHA256.HashData(_signingKey, payloadBytes);
        string token = $"{EncodeBase64Url(payloadBytes)}.{EncodeBase64Url(signatureBytes)}";

        _pendingNonces[nonce] = expiresAtUtc;
        return new CorrectionPrepareResponse(token, expiresAtUtc);
    }

    public async Task<T> ExecuteWithConfirmedCorrectionAsync<T>(
        ConfirmedCorrectionEnvelope envelope,
        CorrectionOperation expectedOperation,
        Func<CancellationToken, Task<T>> action,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(expectedOperation);
        ArgumentNullException.ThrowIfNull(action);
        ct.ThrowIfCancellationRequested();

        ServerRequestContext requestContext = _requestAccessor.Current
            ?? throw new BusinessRuleException(
                "An authenticated server request context is required.",
                "CORRECTION_UNAUTHENTICATED");

        CorrectionTokenPayload payload = ParseAndVerifyToken(envelope.Token);

        DateTimeOffset now = _clock.GetUtcNow();
        if (now >= payload.ExpiresAtUtc)
        {
            _pendingNonces.TryRemove(payload.Nonce, out _);
            throw new BusinessRuleException(
                "The correction confirmation token has expired.",
                "CORRECTION_TOKEN_EXPIRED");
        }

        if (!MatchesRequestAndOperation(payload, requestContext, expectedOperation, envelope.Reason))
        {
            throw new BusinessRuleException(
                "The correction confirmation token does not match the active session, operation, or reason.",
                "CORRECTION_TOKEN_MISMATCH");
        }

        PendingCorrection pending;
        ConfirmedCorrection confirmed;
        try
        {
            pending = new CorrectionExecution(_correctionSession, _clock).Prepare(expectedOperation);
            confirmed = pending.Confirm(envelope.Reason);
        }
        catch (InvalidOperationException ex)
        {
            throw new BusinessRuleException(ex.Message, AcademicWriteGuardErrorCodes.NonCurrentYear, ex);
        }

        using (pending)
        using (confirmed)
        {
            if (!_pendingNonces.TryRemove(payload.Nonce, out DateTimeOffset recordedExpiry) || now >= recordedExpiry)
            {
                throw new BusinessRuleException(
                    "The correction confirmation token has already been used or is no longer pending.",
                    "CORRECTION_TOKEN_REPLAYED");
            }

            requestContext.RestoreCorrectionOnRollback = () =>
            {
                if (_clock.GetUtcNow() < recordedExpiry)
                {
                    _pendingNonces.TryAdd(payload.Nonce, recordedExpiry);
                }
            };
            return await confirmed.ExecuteAsync(action, ct).ConfigureAwait(false);
        }
    }

    private CorrectionTokenPayload ParseAndVerifyToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new BusinessRuleException(
                "Correction confirmation token is required.",
                "CORRECTION_TOKEN_INVALID");
        }

        int separatorIndex = token.IndexOf('.', StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex >= token.Length - 1 || token.IndexOf('.', separatorIndex + 1) >= 0)
        {
            throw new BusinessRuleException(
                "Correction confirmation token format is invalid.",
                "CORRECTION_TOKEN_INVALID");
        }

        string payloadPart = token[..separatorIndex];
        string signaturePart = token[(separatorIndex + 1)..];

        if (!TryDecodeBase64Url(payloadPart, out byte[] payloadBytes)
            || !TryDecodeBase64Url(signaturePart, out byte[] providedSignature))
        {
            throw new BusinessRuleException(
                "Correction confirmation token encoding is invalid.",
                "CORRECTION_TOKEN_INVALID");
        }

        byte[] expectedSignature = HMACSHA256.HashData(_signingKey, payloadBytes);
        if (!CryptographicOperations.FixedTimeEquals(providedSignature, expectedSignature))
        {
            throw new BusinessRuleException(
                "Correction confirmation token signature is invalid.",
                "CORRECTION_TOKEN_INVALID");
        }

        CorrectionTokenPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<CorrectionTokenPayload>(payloadBytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new BusinessRuleException(
                "Correction confirmation token payload is invalid.",
                "CORRECTION_TOKEN_INVALID",
                ex);
        }

        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Nonce)
            || string.IsNullOrWhiteSpace(payload.BoundReason))
        {
            throw new BusinessRuleException(
                "Correction confirmation token payload is invalid.",
                "CORRECTION_TOKEN_INVALID");
        }

        return payload;
    }

    private bool MatchesRequestAndOperation(
        CorrectionTokenPayload payload,
        ServerRequestContext requestContext,
        CorrectionOperation expectedOperation,
        string reason)
    {
        // In multi-school hosting a token minted for school A never matches school B,
        // even for the same user/session values. The check runs before the nonce is
        // consumed, so a refused cross-tenant attempt leaves the original token valid.
        if (_tenantScope is not null)
        {
            TenantDestination destination = _tenantScope.RequireCurrent();
            if (payload.TenantId != destination.TenantId || payload.AccessGeneration != destination.AccessGeneration)
            {
                return false;
            }
        }

        if (!string.Equals(payload.SessionTokenHash, requestContext.Session.TokenHash, StringComparison.Ordinal)
            || payload.UserId != requestContext.Session.UserId)
        {
            return false;
        }

        string expectedOpName = string.IsNullOrWhiteSpace(expectedOperation.Name)
            ? string.Empty
            : expectedOperation.Name.Trim();
        string expectedYear = string.IsNullOrWhiteSpace(expectedOperation.SchoolYear)
            ? string.Empty
            : expectedOperation.SchoolYear.Trim();
        string expectedCycle = string.IsNullOrWhiteSpace(expectedOperation.CycleCode)
            ? string.Empty
            : expectedOperation.CycleCode.Trim();

        if (string.IsNullOrWhiteSpace(reason)
            || !string.Equals(payload.BoundReason, reason.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        return string.Equals(payload.OperationName, expectedOpName, StringComparison.Ordinal)
            && string.Equals(payload.SchoolYear, expectedYear, StringComparison.Ordinal)
            && string.Equals(payload.CycleCode, expectedCycle, StringComparison.Ordinal)
            && string.Equals(payload.CapabilityName, expectedOperation.Capability.Name, StringComparison.Ordinal)
            && string.Equals(payload.CapabilityPageId, expectedOperation.Capability.PageId, StringComparison.Ordinal)
            && payload.Target == expectedOperation.Target;
    }

    private void PurgeExpiredNonces(DateTimeOffset now)
    {
        foreach (KeyValuePair<string, DateTimeOffset> entry in _pendingNonces)
        {
            if (now >= entry.Value)
            {
                _pendingNonces.TryRemove(entry);
            }
        }
    }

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

    private sealed record CorrectionTokenPayload(
        string SessionTokenHash,
        long UserId,
        string OperationName,
        string SchoolYear,
        string CycleCode,
        string CapabilityName,
        string? CapabilityPageId,
        CorrectionTarget Target,
        string BoundReason,
        string Nonce,
        DateTimeOffset ExpiresAtUtc,
        Guid? TenantId = null,
        long? AccessGeneration = null);
}
