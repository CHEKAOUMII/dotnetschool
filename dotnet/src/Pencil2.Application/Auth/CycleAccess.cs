using Pencil2.Domain.Common;

namespace Pencil2.Application.Auth;

/// <summary>
/// Academic scope guard. Every stored role can work in every supported education
/// cycle, so a cycle needs no per-account grant; a request may still only act
/// inside the cycle the session has selected.
/// </summary>
public static class CycleAccess
{
    /// <summary>
    /// The requested cycle must be the actor's active session cycle. The actor's
    /// roles never widen this: no role may reach a cycle without selecting it.
    /// </summary>
    public static void RequireActorCycle(ActorContext actor, string cycleCode)
    {
        string activeCycle = AccessPolicy.RequireCycle(actor);
        if (string.IsNullOrWhiteSpace(cycleCode)
            || !string.Equals(activeCycle, cycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }
}
