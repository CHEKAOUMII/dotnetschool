namespace Pencil2.Application.Auth;

/// <summary>
/// Caller-resolved security context. The host resolves the cycle from the session;
/// services never accept a cycle from renderer input and never guess one.
/// </summary>
/// <param name="UserId">Authenticated user id.</param>
/// <param name="CycleCode">Session education cycle (must be a supported cycle).</param>
/// <param name="Roles">Stored role slugs of the session user.</param>
/// <param name="Username">Authenticated username or display name.</param>
public sealed record ActorContext(long UserId, string CycleCode, IReadOnlySet<string> Roles, string Username = "");

/// <summary>The current session actor. Resolved once per operation by Application services.</summary>
public interface IActorProvider
{
    ActorContext Current { get; }
}
