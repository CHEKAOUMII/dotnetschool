using Pencil2.Application.Auth;

namespace Pencil2.Application.Issuance;

/// <summary>
/// Evaluates whether a caller is entitled to read or write durable calculation
/// issuance evidence. Reads require the profile page capability and the caller's
/// cycle scope; writes (preparation and lifecycle transitions) require the same
/// plus a non-blank cycle. Historical document-year evidence is append-only
/// metadata and never requires a reopen capability; callers must pass the
/// authorized cycle explicitly.
/// </summary>
public static class IssuanceEntitlement
{
    public static void RequireRead(ActorContext? actor, string? expectedCycleCode = null)
    {
        if (actor is null)
        {
            throw new InvalidOperationException("An authenticated actor is required to read issuance evidence.");
        }

        AccessPolicy.Require(actor, Capability.PageView("student-profile-prototype"));

        string actorCycle = AccessPolicy.RequireCycle(actor);
        if (!string.IsNullOrWhiteSpace(expectedCycleCode)
            && !string.Equals(actorCycle, expectedCycleCode.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The requested issuance cycle does not match the actor cycle.");
        }
    }

    public static void RequireWrite(ActorContext? actor, string recordCycleCode)
    {
        if (actor is null)
        {
            throw new InvalidOperationException("An authenticated actor is required to write issuance evidence.");
        }

        if (string.IsNullOrWhiteSpace(recordCycleCode))
        {
            throw new InvalidOperationException("A cycle is required to write issuance evidence.");
        }

        AccessPolicy.Require(actor, Capability.PageView("student-profile-prototype"));

        string actorCycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(actorCycle, recordCycleCode.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The issuance cycle does not match the actor cycle.");
        }
    }
}
