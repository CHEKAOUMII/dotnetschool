using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Per-tenant entitlement source mode (<c>director.entitlement_sources.mode</c>,
/// case-sensitive). Exactly one source governs a tenant at any time
/// (contracts section 2, ADR 0005 decision 3): <see cref="Legacy"/> keeps the
/// institution subscription, <see cref="Shadow"/> computes the personal
/// entitlement for comparison only, <see cref="Personal"/> lets the director
/// personal licence decide alone, and <see cref="Frozen"/> stops school
/// access until differences are settled. An unrecognised stored value maps
/// to <see cref="Unknown"/> and fails closed.
/// </summary>
internal enum DirectorEntitlementMode
{
    Unknown = 0,
    Legacy,
    Shadow,
    Personal,
    Frozen,
}

/// <summary>
/// Personal licence kinds (<c>director.licenses.kind</c>, case-sensitive).
/// <see cref="Paid"/> and <see cref="Grant"/> both allow full school work
/// while in period, but they stay distinct facts: a grant never records a
/// payment and never by itself permits an archive takeover. <see cref="Trial"/>
/// never opens the real school; trial workspaces are decided by the trial row.
/// </summary>
internal enum DirectorLicenseKind
{
    Unknown = 0,
    Paid,
    Grant,
    Trial,
}

/// <summary>Which source produced the governing decision.</summary>
internal enum DirectorEntitlementSource
{
    Unknown = 0,
    Legacy,
    Personal,
    Frozen,
}

/// <summary>Exact stored strings for <c>director.entitlement_sources.mode</c>.</summary>
internal static class DirectorEntitlementModes
{
    internal const string Legacy = "Legacy";
    internal const string Shadow = "Shadow";
    internal const string Personal = "Personal";
    internal const string Frozen = "Frozen";

    internal static DirectorEntitlementMode Parse(string? value) => value switch
    {
        Legacy => DirectorEntitlementMode.Legacy,
        Shadow => DirectorEntitlementMode.Shadow,
        Personal => DirectorEntitlementMode.Personal,
        Frozen => DirectorEntitlementMode.Frozen,
        _ => DirectorEntitlementMode.Unknown,
    };
}

/// <summary>Exact stored strings for <c>director.licenses.kind</c>.</summary>
internal static class DirectorLicenseKinds
{
    internal const string Paid = "Paid";
    internal const string Grant = "Grant";
    internal const string Trial = "Trial";

    internal static DirectorLicenseKind Parse(string? value) => value switch
    {
        Paid => DirectorLicenseKind.Paid,
        Grant => DirectorLicenseKind.Grant,
        Trial => DirectorLicenseKind.Trial,
        _ => DirectorLicenseKind.Unknown,
    };
}

/// <summary>
/// Exact assignment statuses read by this evaluator
/// (<c>director.assignments.status</c>, case-sensitive). Only
/// <see cref="Active"/> and <see cref="Ending"/> inside their time window
/// grant school access; <see cref="Verified"/> alone grants nothing.
/// </summary>
internal static class DirectorAssignmentStatuses
{
    internal const string Verified = "Verified";
    internal const string Active = "Active";
    internal const string Ending = "Ending";
    internal const string Ended = "Ended";
}

/// <summary>
/// Exact trial statuses read by this evaluator
/// (<c>director.trials.status</c>, case-sensitive; contracts section 7).
/// Vocabulary mirrors unit 12A's <c>TrialStatuses</c>.
/// </summary>
internal static class DirectorTrialStatuses
{
    internal const string Eligible = "Eligible";
    internal const string TrialReview = "TrialReview";
    internal const string Denied = "Denied";
    internal const string WaitingForCapacity = "WaitingForCapacity";
    internal const string Ready = "Ready";
    internal const string TrialActive = "TrialActive";
    internal const string TrialExpired = "TrialExpired";
    internal const string ConversionPending = "ConversionPending";
    internal const string Converted = "Converted";
    internal const string Ended = "Ended";
}

/// <summary>Stable reason codes emitted by the stage-08 evaluator.</summary>
internal static class DirectorEntitlementReasonCodes
{
    internal const string ModeUnknown = "EntitlementModeUnknown";
    internal const string Frozen = "EntitlementFrozen";
    internal const string AssignmentMissing = "AssignmentMissing";
    internal const string AssignmentNotActive = "AssignmentNotActive";
    internal const string AssignmentNotYetActive = "AssignmentNotYetActive";
    internal const string AssignmentEnded = "AssignmentEnded";
    internal const string AssignmentEndingWithoutCutoff = "AssignmentEndingWithoutCutoff";
    internal const string AssignmentStatusUnknown = "AssignmentStatusUnknown";
    internal const string MultipleGrantingAssignments = "MultipleGrantingAssignments";
    internal const string AssignmentVersionMismatch = "AssignmentVersionMismatch";
    internal const string AssignmentDirectorMismatch = "AssignmentDirectorMismatch";
    internal const string AssignmentLocalUserMismatch = "AssignmentLocalUserMismatch";
    internal const string LicenseMissing = "LicenseMissing";
    internal const string LicenseKindUnknown = "LicenseKindUnknown";
    internal const string LicenseContractInvalid = "LicenseContractInvalid";
    internal const string LicenseNotStarted = "LicenseNotStarted";
    internal const string LicensePaidActive = "DirectorLicensePaidActive";
    internal const string LicenseGrantActive = "DirectorLicenseGrantActive";
    internal const string LicenseExpired = "DirectorLicenseExpired";
    internal const string TrialDoesNotOpenSchool = "TrialDoesNotOpenSchool";
    internal const string TrialMissing = "TrialMissing";
    internal const string TrialDirectorMismatch = "TrialDirectorMismatch";
    internal const string TrialWorkspaceMismatch = "TrialWorkspaceMismatch";
    internal const string TrialNotStarted = "TrialNotStarted";
    internal const string TrialNotActive = "TrialNotActive";
    internal const string TrialExpiredCode = "TrialExpired";
    internal const string TrialContractInvalid = "TrialContractInvalid";
    internal const string TrialStatusUnknown = "TrialStatusUnknown";
}

/// <summary>
/// One stored personal licence row (<c>director.licenses</c>). Dates are
/// stored as supplied and normalized to UTC here; period consistency is
/// judged at decision time so a corrupt row fails closed.
/// </summary>
internal sealed record DirectorLicenseSnapshot
{
    public DirectorLicenseSnapshot(
        Guid directorId,
        string? rawKind,
        DateTimeOffset startsAtUtc,
        DateTimeOffset endsAtUtc,
        long revision,
        Guid operationId)
    {
        DirectorId = directorId;
        RawKind = rawKind;
        Kind = DirectorLicenseKinds.Parse(rawKind);
        StartsAtUtc = startsAtUtc.ToUniversalTime();
        EndsAtUtc = endsAtUtc.ToUniversalTime();
        Revision = revision;
        OperationId = operationId;
    }

    public Guid DirectorId { get; init; }

    public DirectorLicenseKind Kind { get; init; }

    /// <summary>Stored kind text, verbatim (case-sensitive source of <see cref="Kind"/>).</summary>
    public string? RawKind { get; init; }

    public DateTimeOffset StartsAtUtc { get; init; }

    public DateTimeOffset EndsAtUtc { get; init; }

    public long Revision { get; init; }

    public Guid OperationId { get; init; }

    /// <summary>True when the stored period is a usable half-open [start, end) interval.</summary>
    public bool HasValidPeriod => EndsAtUtc > StartsAtUtc;

    /// <summary>True when <paramref name="nowUtc"/> lies in [start, end).</summary>
    public bool Covers(DateTimeOffset nowUtc)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        return now >= StartsAtUtc && now < EndsAtUtc;
    }
}

/// <summary>One stored trial row (<c>director.trials</c>).</summary>
internal sealed record DirectorTrialSnapshot
{
    public DirectorTrialSnapshot(
        Guid directorId,
        Guid tenantId,
        Guid workspaceId,
        string? status,
        DateTimeOffset? startsAtUtc,
        DateTimeOffset? endsAtUtc,
        long revision)
    {
        DirectorId = directorId;
        TenantId = tenantId;
        WorkspaceId = workspaceId;
        Status = status ?? string.Empty;
        StartsAtUtc = startsAtUtc?.ToUniversalTime();
        EndsAtUtc = endsAtUtc?.ToUniversalTime();
        Revision = revision;
    }

    public Guid DirectorId { get; init; }

    public Guid TenantId { get; init; }

    public Guid WorkspaceId { get; init; }

    /// <summary>Stored status text, verbatim (case-sensitive).</summary>
    public string Status { get; init; }

    public DateTimeOffset? StartsAtUtc { get; init; }

    public DateTimeOffset? EndsAtUtc { get; init; }

    public long Revision { get; init; }
}

/// <summary>One stored assignment row (<c>director.assignments</c>).</summary>
internal sealed record DirectorAssignmentSnapshot
{
    public DirectorAssignmentSnapshot(
        Guid id,
        Guid directorId,
        Guid tenantId,
        long? localUserId,
        string? status,
        long version,
        DateTimeOffset? startsAtUtc,
        DateTimeOffset? endsAtUtc)
    {
        Id = id;
        DirectorId = directorId;
        TenantId = tenantId;
        LocalUserId = localUserId;
        Status = status ?? string.Empty;
        Version = version;
        StartsAtUtc = startsAtUtc?.ToUniversalTime();
        EndsAtUtc = endsAtUtc?.ToUniversalTime();
    }

    public Guid Id { get; init; }

    public Guid DirectorId { get; init; }

    public Guid TenantId { get; init; }

    public long? LocalUserId { get; init; }

    /// <summary>Stored status text, verbatim (case-sensitive).</summary>
    public string Status { get; init; }

    public long Version { get; init; }

    public DateTimeOffset? StartsAtUtc { get; init; }

    public DateTimeOffset? EndsAtUtc { get; init; }
}

/// <summary>
/// The stored entitlement-source row for one tenant, or its absence. No row
/// means the tenant was never migrated and is governed as
/// <see cref="DirectorEntitlementMode.Legacy"/> (with
/// <see cref="RowPresent"/> false so callers can tell "not migrated" from an
/// explicit Legacy row); a present row with an unrecognised mode maps to
/// <see cref="DirectorEntitlementMode.Unknown"/> and fails closed.
/// </summary>
internal sealed record DirectorEntitlementModeSnapshot(
    bool RowPresent,
    DirectorEntitlementMode Mode,
    string? RawMode,
    long? Revision,
    Guid? MigrationOperationId,
    DateTimeOffset? SwitchedAtUtc)
{
    /// <summary>The not-migrated default: Legacy governs, no row exists.</summary>
    internal static DirectorEntitlementModeSnapshot NotMigrated { get; } =
        new(false, DirectorEntitlementMode.Legacy, null, null, null, null);
}

/// <summary>
/// Everything the pure evaluator needs about one tenant, in one read:
/// the mode row, the tenant's candidate assignments (Verified / Active /
/// Ending), and the licence + trial rows of each candidate director.
/// </summary>
internal sealed record DirectorEntitlementFacts(
    DirectorEntitlementModeSnapshot Mode,
    IReadOnlyList<DirectorAssignmentSnapshot> Assignments,
    IReadOnlyDictionary<Guid, DirectorLicenseSnapshot?> LicensesByDirector,
    IReadOnlyDictionary<Guid, DirectorTrialSnapshot?> TrialsByDirector)
{
    /// <summary>Empty facts for a tenant with no mode row and no assignments.</summary>
    internal static DirectorEntitlementFacts Empty { get; } = new(
        DirectorEntitlementModeSnapshot.NotMigrated,
        [],
        new Dictionary<Guid, DirectorLicenseSnapshot?>(),
        new Dictionary<Guid, DirectorTrialSnapshot?>());
}

/// <summary>
/// Optional session pins for one evaluation. When the parent host has
/// already authenticated a school session it can demand that the granting
/// assignment is exactly the pinned one (director, local user, version);
/// a mismatch denies instead of silently governing by another assignment.
/// </summary>
internal sealed record DirectorEntitlementEvaluationContext(
    Guid? ExpectedDirectorId = null,
    long? ExpectedLocalUserId = null,
    long? ExpectedAssignmentVersion = null);

/// <summary>
/// One evaluator outcome for a read- or write-shaped school operation.
/// <see cref="Allowed"/> is the governing answer; in
/// <see cref="DirectorEntitlementMode.Shadow"/> the legacy side governs and
/// the personal side is reported for comparison only (never a licence).
/// <see cref="IsReadOnlyOutcome"/> marks "reads allowed, writes denied"
/// (expired personal licence, or the legacy ReadOnly/Expired pass-through).
/// </summary>
internal sealed record DirectorEntitlementDecision(
    DirectorEntitlementMode Mode,
    bool ModeRowPresent,
    DirectorEntitlementSource GoverningSource,
    bool Allowed,
    bool IsWrite,
    bool IsReadOnlyOutcome,
    bool IsGraceWarningRequired,
    string ReasonCode,
    string Detail,
    DirectorLicenseKind LicenseKind,
    Guid? DirectorId,
    Guid? AssignmentId,
    long? AssignmentVersion,
    bool? LegacyAllowed,
    string? LegacyReasonCode,
    bool? PersonalAllowed,
    string? PersonalReasonCode,
    bool ShadowDiffers,
    bool GateEnabled,
    SubscriptionEnforcementDecision? LegacyDecision);

/// <summary>
/// One trial-workspace outcome. Trial allocation and start are owned by
/// unit 12A; this decision only judges the stored trial row (and reports the
/// licence kind) at evaluation time.
/// </summary>
internal sealed record DirectorTrialDecision(
    bool Allowed,
    string ReasonCode,
    string Detail,
    Guid? DirectorId,
    Guid? WorkspaceId,
    DateTimeOffset? TrialEndsAtUtc,
    DirectorLicenseKind LicenseKind);
