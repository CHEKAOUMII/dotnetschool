namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>Isolated, not activated: stored lifecycle states of a batch 14 invitation.</summary>
public enum IsolatedInvitationStatus
{
    Issued = 0,
    Reserved = 1,
    Consumed = 2,
    Revoked = 3,
    Superseded = 4,

    /// <summary>Effective-only view once <see cref="IsolatedInvitationRecord.ExpiresAtUtc"/> passes; never stored.</summary>
    Expired = 5,
}

/// <summary>Uniform preview verdict: every invalid presentation looks identical.</summary>
public sealed record IsolatedInvitationPreviewResult(
    bool IsValid,
    IsolatedInvitationPreview? Preview)
{
    public static IsolatedInvitationPreviewResult Invalid { get; } = new(false, null);
}

/// <summary>School identity shown for review before any account exists (spec §5.1).</summary>
public sealed record IsolatedInvitationPreview(
    Guid TenantId,
    string SchoolCode,
    string SchoolDisplayName,
    Guid InvitationId,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Isolated, not activated: the only invitation shape that may be persisted.
/// It carries the token fingerprint, never the plaintext token, plus the
/// school, delegator, purpose and 24-hour expiry (spec §5.1).
/// </summary>
public sealed record IsolatedInvitationRecord
{
    public IsolatedInvitationRecord(
        Guid invitationId,
        Guid tenantId,
        string schoolCode,
        string schoolDisplayName,
        string delegatorReference,
        string purpose,
        string tokenFingerprintHex,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        if (invitationId == Guid.Empty)
        {
            throw new ArgumentException("An invitation id is required.", nameof(invitationId));
        }

        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required.", nameof(tenantId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(schoolCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolDisplayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(delegatorReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        if (expiresAtUtc != IsolatedInvitationTokenFingerprint.ComputeExpiresAtUtc(issuedAtUtc))
        {
            throw new ArgumentException(
                "An isolated invitation expires exactly 24 hours after issuance.",
                nameof(expiresAtUtc));
        }

        InvitationId = invitationId;
        TenantId = tenantId;
        SchoolCode = schoolCode.Trim();
        SchoolDisplayName = schoolDisplayName.Trim();
        DelegatorReference = delegatorReference.Trim();
        Purpose = purpose.Trim();
        TokenFingerprintHex = IsolatedInvitationTokenFingerprint.RequireStoredFingerprint(tokenFingerprintHex);
        IssuedAtUtc = issuedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        Status = IsolatedInvitationStatus.Issued;
    }

    public Guid InvitationId { get; init; }

    public Guid TenantId { get; init; }

    /// <summary>Official school code (رمز المؤسسة), pinned for this invitation.</summary>
    public string SchoolCode { get; init; }

    public string SchoolDisplayName { get; init; }

    public string DelegatorReference { get; init; }

    public string Purpose { get; init; }

    /// <summary>SHA-256 fingerprint only. There is deliberately no plaintext-token property.</summary>
    public string TokenFingerprintHex { get; init; }

    public DateTimeOffset IssuedAtUtc { get; init; }

    public DateTimeOffset ExpiresAtUtc { get; init; }

    public IsolatedInvitationStatus Status { get; init; }

    /// <summary>Operation that atomically reserved this invitation, once reserved.</summary>
    public string? ReservationOperationId { get; init; }

    public DateTimeOffset? ReservedAtUtc { get; init; }

    public string? ConsumedOperationId { get; init; }

    public DateTimeOffset? ConsumedAtUtc { get; init; }

    /// <summary>Trace of the account created inside the school database, recorded at consume time.</summary>
    public string? AccountCreationTraceId { get; init; }

    /// <summary>
    /// True when this invitation was revoked or superseded while an operation was
    /// pending: the school stays blocked until the delegation conflict is resolved
    /// and documented (spec §5.1, parallel-acceptance P14-I06).
    /// </summary>
    public bool HasUnresolvedRevocationConflict { get; init; }

    public bool IsExpiredAt(DateTimeOffset nowUtc) =>
        IsolatedInvitationTokenFingerprint.IsExpired(ExpiresAtUtc, nowUtc);

    public IsolatedInvitationStatus GetEffectiveStatusAt(DateTimeOffset nowUtc) =>
        (Status is IsolatedInvitationStatus.Issued or IsolatedInvitationStatus.Reserved)
        && IsExpiredAt(nowUtc)
            ? IsolatedInvitationStatus.Expired
            : Status;

    public bool MatchesCandidateToken(string? candidateTokenText) =>
        IsolatedInvitationTokenFingerprint.MatchesToken(candidateTokenText, TokenFingerprintHex);
}

/// <summary>
/// Isolated, not activated: one issuance hand-off. The plaintext token exists
/// only here, in memory, for the single delivery to the verified delegate;
/// <see cref="ToString"/> is redacted so a log line cannot leak it.
/// </summary>
public sealed class IsolatedInvitationIssuance
{
    public IsolatedInvitationIssuance(IsolatedInvitationRecord invitation, string plaintextToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextToken);
        if (!invitation.MatchesCandidateToken(plaintextToken))
        {
            throw new ArgumentException(
                "The presented plaintext token does not match the stored fingerprint.",
                nameof(plaintextToken));
        }

        Invitation = invitation;
        PlaintextToken = plaintextToken;
    }

    public IsolatedInvitationRecord Invitation { get; }

    /// <summary>Channel-facing only: deliver once, then drop. Never persist or log.</summary>
    public string PlaintextToken { get; }

    public override string ToString() =>
        $"IsolatedInvitationIssuance(Invitation={Invitation.InvitationId:D}, Tenant={Invitation.TenantId:D}, " +
        $"SchoolCode={Invitation.SchoolCode}, ExpiresAtUtc={Invitation.ExpiresAtUtc:O}, Token=<redacted>)";
}

public enum IsolatedInvitationReserveOutcome
{
    Reserved = 0,
    AlreadyReservedBySameOperation = 1,
    AlreadyConsumedBySameOperation = 2,

    /// <summary>Uniform rejection: unknown, expired, revoked, superseded, wrong tenant or conflicting operation.</summary>
    Rejected = 3,
}

public enum IsolatedInvitationConsumeOutcome
{
    Consumed = 0,
    AlreadyConsumedBySameOperation = 1,

    /// <summary>Uniform rejection: no matching reservation, wrong operation, wrong trace or expired.</summary>
    Rejected = 2,
}

public enum IsolatedInvitationRevokeOutcome
{
    Revoked = 0,
    RevokedWhileReservedRequiresResolution = 1,
    AlreadyRevoked = 2,
    Rejected = 3,
}
