using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Pencil2.Application.Auth;

namespace Pencil2.Server.Security;

/// <summary>Server-side session state stored keyed only by the SHA-256 hash of the opaque bearer token.</summary>
public sealed record OpaqueSessionRecord(
    string TokenHash,
    long UserId,
    string UserName,
    string? Email,
    string Role,
    IReadOnlyList<string> AllowedCycles,
    long LoginGeneration,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset AbsoluteExpiresAtUtc,
    DateTimeOffset SlidingExpiresAtUtc);

/// <summary>Server-side opaque session lifecycle store supporting creation, sliding validation, and immediate revocation.</summary>
public interface IOpaqueSessionStore
{
    Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default);

    Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default);

    Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default);

    Task RevokeAsync(string rawToken, CancellationToken ct = default);

    Task RevokeAllForUserAsync(long userId, CancellationToken ct = default);

    /// <summary>
    /// Ends every session of the account and issues exactly one new session as a
    /// single atomic step, so a completed password change leaves one usable session.
    /// </summary>
    Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default);
}

/// <summary>
/// Thread-safe in-memory <see cref="IOpaqueSessionStore"/> issuing 256-bit base64url opaque tokens
/// and storing only SHA-256 hex digests with absolute and sliding expiration enforcement.
/// </summary>
public sealed class InMemoryOpaqueSessionStore(TimeProvider clock, IOptions<ServerOptions> options) : IOpaqueSessionStore
{
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IOptions<ServerOptions> _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly ConcurrentDictionary<string, OpaqueSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, long> _userLoginGenerations = new();
    private readonly ConcurrentDictionary<long, long> _userMinValidGeneration = new();

    public Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        ArgumentNullException.ThrowIfNull(allowedCycles);
        ct.ThrowIfCancellationRequested();

        string resolvedRole = RequireStoredRole(role);
        string rawToken = EncodeBase64Url(RandomNumberGenerator.GetBytes(32));
        string tokenHash = HashToken(rawToken);
        string[] cyclesSnapshot = allowedCycles
            .Where(static c => !string.IsNullOrWhiteSpace(c))
            .Select(static c => c.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        long generation = _userLoginGenerations.AddOrUpdate(userId, 1L, static (_, current) => current + 1);
        DateTimeOffset now = _clock.GetUtcNow();
        ServerOptions serverOptions = _options.Value;
        DateTimeOffset absoluteExpiresAtUtc = now.AddHours(serverOptions.SessionLifetimeHours);
        DateTimeOffset slidingExpiresAtUtc = ComputeSlidingExpiry(now, serverOptions.SlidingExpirationMinutes, absoluteExpiresAtUtc);

        OpaqueSessionRecord record = new(
            TokenHash: tokenHash,
            UserId: userId,
            UserName: userName.Trim(),
            Email: string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            Role: resolvedRole,
            AllowedCycles: cyclesSnapshot,
            LoginGeneration: generation,
            CreatedAtUtc: now,
            AbsoluteExpiresAtUtc: absoluteExpiresAtUtc,
            SlidingExpiresAtUtc: slidingExpiresAtUtc);

        _sessions[tokenHash] = record;
        return Task.FromResult((rawToken, record));
    }

    public Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default) =>
        ValidateAsync(rawToken, touch: true, ct);

    public Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default) =>
        ValidateAsync(rawToken, touch: false, ct);

    private Task<OpaqueSessionRecord?> ValidateAsync(string rawToken, bool touch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return Task.FromResult<OpaqueSessionRecord?>(null);
        }

        string tokenHash = HashToken(rawToken);
        byte[] expectedHashBytes = Encoding.ASCII.GetBytes(tokenHash);

        while (true)
        {
            if (!_sessions.TryGetValue(tokenHash, out OpaqueSessionRecord? existing))
            {
                return Task.FromResult<OpaqueSessionRecord?>(null);
            }

            if (_userMinValidGeneration.TryGetValue(existing.UserId, out long minGeneration)
                && existing.LoginGeneration < minGeneration)
            {
                _sessions.TryRemove(tokenHash, out _);
                return Task.FromResult<OpaqueSessionRecord?>(null);
            }

            byte[] storedHashBytes = Encoding.ASCII.GetBytes(existing.TokenHash);
            if (!CryptographicOperations.FixedTimeEquals(storedHashBytes, expectedHashBytes))
            {
                return Task.FromResult<OpaqueSessionRecord?>(null);
            }

            DateTimeOffset now = _clock.GetUtcNow();
            if (now >= existing.AbsoluteExpiresAtUtc || now >= existing.SlidingExpiresAtUtc)
            {
                _sessions.TryRemove(new KeyValuePair<string, OpaqueSessionRecord>(tokenHash, existing));
                return Task.FromResult<OpaqueSessionRecord?>(null);
            }

            if (!touch) { return Task.FromResult<OpaqueSessionRecord?>(existing); }

            DateTimeOffset nextSliding = ComputeSlidingExpiry(
                now,
                _options.Value.SlidingExpirationMinutes,
                existing.AbsoluteExpiresAtUtc);

            OpaqueSessionRecord updated = existing with { SlidingExpiresAtUtc = nextSliding };
            if (_sessions.TryUpdate(tokenHash, updated, existing))
            {
                return Task.FromResult<OpaqueSessionRecord?>(updated);
            }
        }
    }

    public Task RevokeAsync(string rawToken, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(rawToken))
        {
            string tokenHash = HashToken(rawToken);
            _sessions.TryRemove(tokenHash, out _);
        }

        return Task.CompletedTask;
    }

    public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        long nextGeneration = _userLoginGenerations.AddOrUpdate(userId, 1L, static (_, current) => current + 1);
        _userMinValidGeneration.AddOrUpdate(userId, nextGeneration + 1, (_, current) => Math.Max(current, nextGeneration + 1));

        foreach (KeyValuePair<string, OpaqueSessionRecord> entry in _sessions)
        {
            if (entry.Value.UserId == userId)
            {
                // Remove by key so a concurrent sliding-expiry TryUpdate cannot keep the entry alive.
                _sessions.TryRemove(entry.Key, out _);
            }
        }

        return Task.CompletedTask;
    }

    public async Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default)
    {
        // Single-process store: revoking before issuing leaves exactly one session.
        await RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        return await CreateAsync(userId, userName, email, role, allowedCycles, ct).ConfigureAwait(false);
    }

    /// <summary>A session is only ever issued for one of the four stored roles.</summary>
    internal static string RequireStoredRole(string? role) =>
        Roles.Normalize(role)
        ?? throw new ArgumentException("A session role must be one of the four stored roles.", nameof(role));

    private static DateTimeOffset ComputeSlidingExpiry(
        DateTimeOffset now,
        int slidingExpirationMinutes,
        DateTimeOffset absoluteExpiresAtUtc)
    {
        DateTimeOffset sliding = now.AddMinutes(slidingExpirationMinutes);
        return sliding > absoluteExpiresAtUtc ? absoluteExpiresAtUtc : sliding;
    }

    private static string HashToken(string rawToken)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(rawToken);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private static string EncodeBase64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
}
