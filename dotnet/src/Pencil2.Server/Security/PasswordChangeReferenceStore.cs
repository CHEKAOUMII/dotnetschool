namespace Pencil2.Server.Security;

/// <summary>
/// One-use, short-lived password-change references for multi-school mode. A reference
/// is issued when sign-in proves the account credentials but requires a password
/// change, and is bound to exactly one tenant and one account. Presenting it (with the
/// credentials) at password change consumes it atomically inside the same unit of
/// work as the password update, so two concurrent attempts cannot both succeed and a
/// reference issued by one school is meaningless in another.
/// </summary>
public interface IPasswordChangeReferenceStore
{
    /// <summary>Issues a fresh reference for the account in the routed tenant and returns the raw (secret) value.</summary>
    Task<string> IssueAsync(long userId, Guid tenantId, CancellationToken ct = default);

    /// <summary>
    /// Atomically consumes the reference when it is live, unconsumed, unexpired and
    /// bound to this tenant and account. Returns false otherwise, changing nothing.
    /// </summary>
    Task<bool> TryConsumeAsync(string rawReference, long userId, Guid tenantId, CancellationToken ct = default);
}
