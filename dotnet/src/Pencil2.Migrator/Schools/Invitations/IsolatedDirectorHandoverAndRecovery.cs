namespace Pencil2.Migrator.Schools.Invitations;

public enum IsolatedDirectorHandoverBlocker
{
    SuccessorBelongsToAnotherSchool = 0,
    DelegationNotVerified = 1,
    SuccessorAccountNotReady = 2,
    SuccessorLoginNotVerified = 3,
    SuccessorIsNotActiveDirector = 4,
    PredecessorAlreadyInactive = 5,
}

/// <summary>
/// Isolated, not activated: recorded facts for one director handover inside a
/// single school (spec §5.3). The gate below only judges the order — successor
/// login must succeed before any predecessor revocation — it creates nothing.
/// </summary>
public sealed record IsolatedDirectorHandoverEvidence
{
    public Guid TenantId { get; init; }

    public Guid SuccessorTenantId { get; init; }

    public bool DelegationVerified { get; init; }

    public bool SuccessorAccountReady { get; init; }

    /// <summary>Successful successor sign-in, proven before revocation is even considered.</summary>
    public bool SuccessorLoginVerified { get; init; }

    public bool SuccessorIsActiveDirector { get; init; }

    public bool PredecessorIsStillActiveBeforeHandover { get; init; }
}

/// <summary>Pure verdict: may the (separate, real) revocation step proceed?</summary>
public sealed record IsolatedDirectorHandoverDecision(
    bool IsPredecessorRevocationAllowed,
    IReadOnlyList<IsolatedDirectorHandoverBlocker> Blockers)
{
    /// <summary>Always false: this gate creates and revokes no accounts.</summary>
    public bool CreatesAccounts { get; }

    /// <summary>Always false: revocation stays with the account-administration path.</summary>
    public bool RevokesPredecessor { get; }
}

/// <summary>
/// Isolated, not activated: pure handover ordering gate (spec §5.3,
/// parallel-acceptance P14-R01/R02). A successor from another school is always
/// rejected — no files, session memory or staff history cross schools with a person.
/// </summary>
public static class IsolatedDirectorHandoverGate
{
    public static IsolatedDirectorHandoverDecision Evaluate(IsolatedDirectorHandoverEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.TenantId == Guid.Empty || evidence.SuccessorTenantId == Guid.Empty)
        {
            throw new ArgumentException("Both the school and the successor school must be identified.");
        }

        List<IsolatedDirectorHandoverBlocker> blockers = [];

        if (evidence.SuccessorTenantId != evidence.TenantId)
        {
            blockers.Add(IsolatedDirectorHandoverBlocker.SuccessorBelongsToAnotherSchool);
        }

        if (!evidence.DelegationVerified)
        {
            blockers.Add(IsolatedDirectorHandoverBlocker.DelegationNotVerified);
        }

        if (!evidence.SuccessorAccountReady)
        {
            blockers.Add(IsolatedDirectorHandoverBlocker.SuccessorAccountNotReady);
        }

        if (!evidence.SuccessorLoginVerified)
        {
            blockers.Add(IsolatedDirectorHandoverBlocker.SuccessorLoginNotVerified);
        }

        if (!evidence.SuccessorIsActiveDirector)
        {
            blockers.Add(IsolatedDirectorHandoverBlocker.SuccessorIsNotActiveDirector);
        }

        if (!evidence.PredecessorIsStillActiveBeforeHandover)
        {
            blockers.Add(IsolatedDirectorHandoverBlocker.PredecessorAlreadyInactive);
        }

        return new IsolatedDirectorHandoverDecision(blockers.Count == 0, blockers);
    }
}

public enum IsolatedSoleDirectorRecoveryBlocker
{
    IndependentDelegationNotVerified = 0,
    OperatorDecisionNotRecorded = 1,
    ResetWindowMissingOrExpired = 2,
    SessionRevocationNotConfirmed = 3,
    NoExistingUsersToRecover = 4,
    DatabaseReinitializationForbidden = 5,
}

/// <summary>
/// Isolated, not activated: recorded preconditions for recovering the sole
/// director of a school that already has users (spec §5.3, P14-R03). A staff
/// password reset by the director uses the existing account path and is not
/// modelled here; an unverified email address follows the administrative route.
/// </summary>
public sealed record IsolatedSoleDirectorRecoveryEvidence
{
    public Guid TenantId { get; init; }

    public bool IndependentDelegationVerified { get; init; }

    public string? DelegationReference { get; init; }

    public bool OperatorDecisionRecorded { get; init; }

    public string? OperatorDecisionReference { get; init; }

    /// <summary>End of the limited-time reset window; the instant itself is already too late.</summary>
    public DateTimeOffset? LimitedResetWindowEndsAtUtc { get; init; }

    public bool SessionsRevocationConfirmed { get; init; }

    public bool DatabaseContainsExistingUsers { get; init; }

    /// <summary>Must stay false: recovery never reinitializes a database that has users.</summary>
    public bool ReinitializationRequested { get; init; }
}

public sealed record IsolatedSoleDirectorRecoveryDecision(
    bool IsLimitedResetAuthorized,
    IReadOnlyList<IsolatedSoleDirectorRecoveryBlocker> Blockers)
{
    /// <summary>Always false: the checklist creates no account and resets no password.</summary>
    public bool CreatesAccounts { get; }

    /// <summary>Always false by construction.</summary>
    public bool ReinitializesDatabase { get; }

    /// <summary>Session revocation is always required alongside any authorized reset.</summary>
    public bool RequiresSessionRevocation { get; } = true;
}

/// <summary>
/// Isolated, not activated: restricted checklist for sole-director recovery
/// (spec §5.3). Authorization here is a pure verdict over recorded evidence;
/// performing the time-limited reset and session revocation remains with the
/// existing account paths under a recorded operator decision.
/// </summary>
public static class IsolatedSoleDirectorRecoveryChecklist
{
    public static IsolatedSoleDirectorRecoveryDecision Evaluate(
        IsolatedSoleDirectorRecoveryEvidence evidence,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.TenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required.", nameof(evidence));
        }

        List<IsolatedSoleDirectorRecoveryBlocker> blockers = [];

        if (!evidence.IndependentDelegationVerified
            || string.IsNullOrWhiteSpace(evidence.DelegationReference))
        {
            blockers.Add(IsolatedSoleDirectorRecoveryBlocker.IndependentDelegationNotVerified);
        }

        if (!evidence.OperatorDecisionRecorded
            || string.IsNullOrWhiteSpace(evidence.OperatorDecisionReference))
        {
            blockers.Add(IsolatedSoleDirectorRecoveryBlocker.OperatorDecisionNotRecorded);
        }

        if (evidence.LimitedResetWindowEndsAtUtc is null
            || evidence.LimitedResetWindowEndsAtUtc.Value <= nowUtc)
        {
            blockers.Add(IsolatedSoleDirectorRecoveryBlocker.ResetWindowMissingOrExpired);
        }

        if (!evidence.SessionsRevocationConfirmed)
        {
            blockers.Add(IsolatedSoleDirectorRecoveryBlocker.SessionRevocationNotConfirmed);
        }

        if (!evidence.DatabaseContainsExistingUsers)
        {
            blockers.Add(IsolatedSoleDirectorRecoveryBlocker.NoExistingUsersToRecover);
        }

        if (evidence.ReinitializationRequested)
        {
            blockers.Add(IsolatedSoleDirectorRecoveryBlocker.DatabaseReinitializationForbidden);
        }

        return new IsolatedSoleDirectorRecoveryDecision(blockers.Count == 0, blockers);
    }
}
