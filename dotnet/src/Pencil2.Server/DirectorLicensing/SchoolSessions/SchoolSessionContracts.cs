// Stage 11 (director-personal-license plan P11): school-session assignment
// contracts. A school session may be issued only from an approved assignment
// open for a verified personal director whose tenant is currently enabled,
// whose school profile exists and whose personal licence is currently
// enabled. Ongoing requests re-check the assignment, entitlement mode,
// archive state and licence live in the registry on every request; nothing
// here trusts a client-supplied school membership.
namespace Pencil2.Server.DirectorLicensing;

/// <summary>Entitlement source modes stored in <c>director.entitlement_sources.mode</c> (case-sensitive).</summary>
internal static class SchoolSessionEntitlementModes
{
    internal const string Legacy = "Legacy";
    internal const string Shadow = "Shadow";
    internal const string Personal = "Personal";
    internal const string Frozen = "Frozen";
}

/// <summary>Assignment statuses that may carry a school session while inside their window.</summary>
internal static class SchoolSessionAssignmentStatuses
{
    internal const string Verified = "Verified";
    internal const string Active = "Active";
    internal const string Ending = "Ending";
    internal const string Ended = "Ended";
}

/// <summary>Personal licence kinds stored in <c>director.licenses.kind</c> (case-sensitive).</summary>
internal static class SchoolSessionLicenseKinds
{
    internal const string Paid = "Paid";
    internal const string Grant = "Grant";
    internal const string Trial = "Trial";
}

/// <summary>Stable machine-readable denial/allowance codes for school-session decisions.</summary>
internal static class SchoolSessionReasonCodes
{
    internal const string Allowed = "SCHOOL_SESSION_ALLOWED";
    internal const string LegacyPassThrough = "SCHOOL_SESSION_LEGACY";
    internal const string Unavailable = "SCHOOL_SESSION_VALIDATION_UNAVAILABLE";
    internal const string AssignmentNotFound = "ASSIGNMENT_NOT_FOUND";
    internal const string AssignmentNotActive = "ASSIGNMENT_NOT_ACTIVE";
    internal const string AssignmentEnded = "ASSIGNMENT_ENDED";
    internal const string AssignmentNotStarted = "ASSIGNMENT_NOT_STARTED";
    internal const string AssignmentCutoffPassed = "ASSIGNMENT_CUTOFF_PASSED";
    internal const string AssignmentVersionStale = "ASSIGNMENT_VERSION_STALE";
    internal const string AssignmentBindingMismatch = "ASSIGNMENT_BINDING_MISMATCH";
    internal const string DirectorNotVerified = "DIRECTOR_NOT_VERIFIED";
    internal const string LocalUserNotLinked = "LOCAL_USER_NOT_LINKED";
    internal const string SchoolProfileMissing = "SCHOOL_PROFILE_MISSING";
    internal const string SchoolArchived = "SCHOOL_ARCHIVED";
    internal const string TenantFrozen = "TENANT_FROZEN";
    internal const string EntitlementModeNotPersonal = "ENTITLEMENT_MODE_NOT_PERSONAL";
    internal const string EntitlementModeUnknown = "ENTITLEMENT_MODE_UNKNOWN";
    internal const string LicenseMissing = "LICENSE_MISSING";
    internal const string LicenseNotEnabled = "LICENSE_NOT_ENABLED";
    internal const string LicenseNotStarted = "LICENSE_NOT_STARTED";
    internal const string LicenseExpired = "LICENSE_EXPIRED";
    internal const string LicenseTrialWorkspaceRequired = "LICENSE_TRIAL_WORKSPACE_REQUIRED";
    internal const string AssignmentSessionRequired = "ASSIGNMENT_SESSION_REQUIRED";
    internal const string SessionGenerationStale = "SESSION_GENERATION_STALE";
    internal const string SessionBindingMismatch = "SESSION_BINDING_MISMATCH";
}

/// <summary>Outcome kind of a pure school-session decision.</summary>
public enum SchoolSessionDecisionKind
{
    /// <summary>Tenant has not migrated (Legacy/Shadow/no row): today's behaviour is preserved exactly.</summary>
    LegacyPassThrough,

    /// <summary>Assignment, entitlement and licence all currently allow school work.</summary>
    Allowed,

    /// <summary>
    /// Assignment is still valid but the personal licence has expired: the
    /// session stays alive for reads/exports only (spec section 7); gated
    /// writes must be refused by the caller (see SubscriptionWritePolicy).
    /// </summary>
    ReadOnlyLicenseExpired,

    /// <summary>Denied with a stable reason code; the caller maps it to 403.</summary>
    Denied,

    /// <summary>The assignment does not exist or does not belong to the verified director; caller maps it to 404.</summary>
    NotFound,

    /// <summary>The registry could not be checked; the caller maps it to retryable 503 and must not fall back to allow.</summary>
    Unavailable,
}

/// <summary>One pure school-session decision with its stable reason code.</summary>
public sealed record SchoolSessionDecision(SchoolSessionDecisionKind Kind, string ReasonCode)
{
    internal static SchoolSessionDecision Legacy() => new(SchoolSessionDecisionKind.LegacyPassThrough, SchoolSessionReasonCodes.LegacyPassThrough);
    internal static SchoolSessionDecision Allow() => new(SchoolSessionDecisionKind.Allowed, SchoolSessionReasonCodes.Allowed);
    internal static SchoolSessionDecision ReadOnlyExpired() => new(SchoolSessionDecisionKind.ReadOnlyLicenseExpired, SchoolSessionReasonCodes.LicenseExpired);
    internal static SchoolSessionDecision Deny(string reasonCode) => new(SchoolSessionDecisionKind.Denied, reasonCode);
    internal static SchoolSessionDecision Missing() => new(SchoolSessionDecisionKind.NotFound, SchoolSessionReasonCodes.AssignmentNotFound);
    internal static SchoolSessionDecision Unavailable() => new(SchoolSessionDecisionKind.Unavailable, SchoolSessionReasonCodes.Unavailable);

    internal bool AllowsSchoolWork => Kind is SchoolSessionDecisionKind.Allowed or SchoolSessionDecisionKind.ReadOnlyLicenseExpired;
}

/// <summary>Assignment row as read from the registry for open/access decisions.</summary>
public sealed record SchoolSessionAssignmentSnapshot(
    Guid Id,
    Guid DirectorId,
    Guid TenantId,
    long? LocalUserId,
    string Status,
    long Version,
    DateTimeOffset? StartsAtUtc,
    DateTimeOffset? EndsAtUtc);

/// <summary>Personal account verification facts (verified timestamp present and not closed).</summary>
public sealed record SchoolSessionAccountSnapshot(bool Verified, string Status);

/// <summary>Personal licence row as read from the registry.</summary>
public sealed record SchoolSessionLicenseSnapshot(string Kind, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc);

/// <summary>Latest archive row for a tenant as read from the registry.</summary>
public sealed record SchoolSessionArchiveSnapshot(string Status, long Generation, DateTimeOffset CutoffUtc,
    long? ReplacementAccessGeneration = null);

/// <summary>
/// Full registry snapshot behind an assignment open. <see cref="EntitlementMode"/>
/// is null when the tenant has no entitlement-source row yet (not migrated).
/// </summary>
public sealed record SchoolSessionOpenSnapshot(
    SchoolSessionAccountSnapshot Account,
    SchoolSessionAssignmentSnapshot Assignment,
    bool ProfileExists,
    string? EntitlementMode,
    SchoolSessionLicenseSnapshot? License,
    SchoolSessionArchiveSnapshot? Archive);

/// <summary>
/// Binding between an issued opaque school-session token hash and the
/// assignment (and version) it was issued for. Persisted in
/// <c>director.school_session_bindings</c> by this unit; the validator reads
/// it live on every request and re-checks the assignment row itself, so a
/// version bump, cutoff or closure takes effect immediately.
/// </summary>
public sealed record SchoolSessionBindingRecord(
    string TokenHash,
    Guid AssignmentId,
    long AssignmentVersion,
    Guid DirectorId,
    Guid TenantId,
    long LocalUserId,
    long AccessGeneration,
    DateTimeOffset CreatedAtUtc,
    Guid? DeviceId = null);

/// <summary>
/// Registry snapshot behind an ongoing-request access decision.
/// <see cref="Binding"/> is null for sessions issued outside assignment open
/// (legacy local sign-in). <see cref="SessionRoleDirecteur"/> is the live
/// session role normalized to the canonical directeur value.
/// </summary>
public sealed record SchoolSessionAccessSnapshot(
    string? EntitlementMode,
    SchoolSessionBindingRecord? Binding,
    long SessionLocalUserId,
    bool SessionRoleDirecteur,
    Guid TenantId,
    long AccessGeneration,
    SchoolSessionAssignmentSnapshot? Assignment,
    SchoolSessionAccountSnapshot? Account,
    bool ProfileExists,
    SchoolSessionLicenseSnapshot? License,
    SchoolSessionArchiveSnapshot? Archive);

/// <summary>Request handed to the session issuer after assignment open was approved.</summary>
public sealed record SchoolSessionIssueRequest(
    Guid TenantId,
    long LocalUserId,
    string UserName,
    string? Email,
    string Role,
    Guid AssignmentId,
    long AssignmentVersion,
    Guid DirectorId,
    Guid? OfficeBindingId,
    Guid? DeviceId = null);

/// <summary>
/// Successful assignment-open body: the school-session bearer token (also
/// aliased as <c>sessionToken</c>, matching the pilot client naming) plus the
/// server-proven steering facts. The token must only be presented to the
/// returned tenant; the client never chooses the tenant itself.
/// </summary>
public sealed record SchoolSessionOpenResponse(
    string Token,
    string SessionToken,
    DateTimeOffset ExpiresAtUtc,
    Guid TenantId,
    string? SchoolCode,
    Guid AssignmentId,
    long AssignmentVersion,
    long AccessGeneration,
    long LocalUserId,
    long ConfigVersion);
