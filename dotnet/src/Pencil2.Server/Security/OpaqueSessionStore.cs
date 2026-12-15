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
    DateTimeOffset SlidingExpiresAtUtc)
{
    /// <summary>
    /// Tenant this session was issued for, in multi-school mode. Absent (null) in
    /// single-school mode; the routed destination must match it on every request.
    /// </summary>
    public Guid? TenantId { get; init; }

    /// <summary>
    /// Registry access generation observed at issuance, in multi-school mode. A
    /// suspension or destination switch raises it, which revokes this session.
    /// Absent (null) in single-school mode.
    /// </summary>
    public long? AccessGeneration { get; init; }
}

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
