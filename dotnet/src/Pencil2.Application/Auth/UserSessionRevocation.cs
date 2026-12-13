namespace Pencil2.Application.Auth;

/// <summary>
/// Ends every active server session of an account. The implementation joins the
/// caller's unit of work, so a revocation commits or rolls back together with the
/// account change that caused it and is never a separate later step.
/// </summary>
public interface IUserSessionRevocation
{
    Task RevokeAllForUserAsync(long userId, CancellationToken ct = default);
}
