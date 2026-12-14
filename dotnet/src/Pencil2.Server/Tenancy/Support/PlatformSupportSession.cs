// Wave-8 track 1 (security S2 / P12A-02): PURE decision model for a future
// platform support session. This is deliberately NOT a service: it issues no
// token, reads no database, verifies no MFA code and registers nothing. It
// exists so the coordinator can wire a real session service (approval store,
// MFA verifier, expiry job, audit) behind exactly these rules instead of
// inventing them at the endpoint. Until that wiring exists the standing
// registry support database role remains an operator-tooling credential only
// and must stay out of HTTP-server processes (see wave-7 S2); this model
// cannot narrow that grant by itself (RegistrySchema.cs is coordinator-owned).
//
// Rules enforced here (fail-closed, in order):
//   1. Gate off (default) denies everything.
//   2. Operational state other than Active denies everything tenant-facing,
//      regardless of approvals (isolation/suspension priority, mirroring the
//      subscription layer's precedence).
//   3. The requester must be a platform operator; a school actor (including
//      a Directeur) cannot request a platform support session.
//   4. Dual approval is mandatory and cannot be bypassed: a Directeur of the
//      SAME tenant plus an independent second platform approver who is not
//      the requester, both fresh, with a stated problem. A delegate approver
//      is not modelled: delegate definition is an open D08 decision, so any
//      non-Directeur school approver is denied rather than guessed at.
//   5. MFA is an assertion supplied by a future verifier (this model never
//      sees a code): verified, by the requester, and fresh.
//   6. Single tenant, bound to the live registry access generation, with a
//      bounded window; expiry or generation change kills it.
//   7. Read-only by default. Editing needs a SEPARATE edit approval (its own
//      dual approval plus a rollback point id), which can never substitute
//      for the session approval itself — and even then the write still needs
//      the live subscription write admission (TenantWriteAdmission).
// All durations are proposed parameters pending D08 approval; the 30-minute
// session bound from the spec is a proposal, not an approved value.
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>Proposed bounds for the support-session model. Disabled by default.</summary>
public sealed class PlatformSupportSessionOptions
{
    /// <summary>Master switch. False (default): every evaluation denies.</summary>
    public bool Enabled { get; set; }

    /// <summary>Maximum session window (proposed 30 minutes; not an approved D08 value).</summary>
    public TimeSpan MaxDuration { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Maximum age of either approval at evaluation (proposed; pending D08).</summary>
    public TimeSpan MaxApprovalAge { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Maximum age of the MFA assertion at evaluation (proposed; pending D08).</summary>
    public TimeSpan MaxMfaAge { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// One dual-approval record: school-side Directeur approval for one tenant
/// plus an independent platform second approver. Carries no secrets.
/// </summary>
public sealed record SupportApprovalRecord(
    Guid TenantId,
    Guid SchoolApproverUserId,
    SchoolRole SchoolApproverRole,
    Guid OpsApproverOperatorId,
    DateTimeOffset ApprovedAtUtc,
    string ProblemStatement);

/// <summary>
/// Separate edit approval (P12A-03): granted after the session exists, with
/// its own dual approval and a rollback point inside the target school.
/// </summary>
public sealed record SupportEditApprovalRecord(
    string RollbackPointId,
    Guid SchoolApproverUserId,
    Guid OpsApproverOperatorId,
    DateTimeOffset ApprovedAtUtc);

/// <summary>
/// Everything a future session service must collect before asking the gate.
/// <paramref name="MfaVerified"/> is asserted by the coordinator-side MFA
/// verifier; this model only checks its freshness, never a code value.
/// </summary>
public sealed record PlatformSupportSessionRequest(
    ActorIdentityIsolated RequestingActor,
    Guid TenantId,
    long AccessGeneration,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    bool MfaVerified,
    DateTimeOffset MfaVerifiedAtUtc,
    SupportApprovalRecord? Approval,
    SupportEditApprovalRecord? EditApproval);

/// <summary>Result of one support-session evaluation. Denials carry no tenant detail beyond the bound id.</summary>
public sealed record PlatformSupportSessionDecision(
    bool Allowed,
    string ReasonCode,
    Guid TenantId,
    DateTimeOffset ExpiresAtUtc,
    bool IsReadOnly,
    bool CanEdit)
{
    /// <summary>Stable allow code for a live read-only (or read/edit-approved) session.</summary>
    public const string AllowedCode = "SupportSessionAllowed";
}

/// <summary>Pure fail-closed gate for <see cref="PlatformSupportSessionRequest"/>.</summary>
public static class PlatformSupportSessionGate
{
    /// <summary>
    /// Evaluates one support-session request at <paramref name="nowUtc"/>
    /// against the LIVE operational state and access generation re-read by
    /// the caller (never a cached decision). Unknown enum values forged via
    /// casts deny instead of widening access.
    /// </summary>
    public static PlatformSupportSessionDecision Evaluate(
        PlatformSupportSessionRequest request,
        TenantOperationalState operationalState,
        long liveAccessGeneration,
        DateTimeOffset nowUtc,
        PlatformSupportSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        DateTimeOffset now = nowUtc.ToUniversalTime();

        static PlatformSupportSessionDecision Deny(Guid tenantId, string reason) =>
            new(false, reason, tenantId, default, IsReadOnly: true, CanEdit: false);

        if (!options.Enabled)
        {
            return Deny(request.TenantId, "SupportGateDisabled");
        }

        // Wave-10 fail-closed options guard: a non-positive duration bound
        // is a misconfiguration, not a policy. Without this check a zero
        // approval/MFA bound would still admit same-instant assertions;
        // deny the whole evaluation instead. (Upper bounds stay a D08
        // coordinator-configuration decision; see the wave-10 report.)
        if (options.MaxDuration <= TimeSpan.Zero
            || options.MaxApprovalAge <= TimeSpan.Zero
            || options.MaxMfaAge <= TimeSpan.Zero)
        {
            return Deny(request.TenantId, "SupportOptionsInvalid");
        }

        // Isolation priority: suspension/maintenance/provisioning/etc. wins
        // over every approval, exactly as operational state wins over any
        // subscription state in the subscription layer.
        if (!Enum.IsDefined(operationalState) || operationalState != TenantOperationalState.Active)
        {
            return Deny(request.TenantId, "SupportOperationalNotActive");
        }

        if (request.TenantId == Guid.Empty)
        {
            return Deny(Guid.Empty, "SupportInvalidTenant");
        }

        if (request.AccessGeneration < 1 || request.AccessGeneration != liveAccessGeneration)
        {
            return Deny(request.TenantId, "SupportGenerationMismatch");
        }

        Guid requesterOperatorId = request.RequestingActor.PlatformOperator?.OperatorId ?? Guid.Empty;
        if (request.RequestingActor.Kind != ActorKind.PlatformOperator
            || request.RequestingActor.PlatformOperator is null
            || request.RequestingActor.School is not null
            || requesterOperatorId == Guid.Empty)
        {
            return Deny(request.TenantId, "SupportRequesterNotPlatformOperator");
        }

        SupportApprovalRecord? approval = request.Approval;
        if (approval is null)
        {
            return Deny(request.TenantId, "SupportMissingDualApproval");
        }

        if (approval.TenantId != request.TenantId)
        {
            return Deny(request.TenantId, "SupportApprovalTenantMismatch");
        }

        if (!Enum.IsDefined(approval.SchoolApproverRole)
            || approval.SchoolApproverRole != SchoolRole.Directeur
            || approval.SchoolApproverUserId == Guid.Empty)
        {
            return Deny(request.TenantId, "SupportSchoolApproverNotDirecteur");
        }

        if (approval.OpsApproverOperatorId == Guid.Empty
            || approval.OpsApproverOperatorId == requesterOperatorId)
        {
            return Deny(request.TenantId, "SupportApproversNotIndependent");
        }

        if (string.IsNullOrWhiteSpace(approval.ProblemStatement))
        {
            return Deny(request.TenantId, "SupportMissingProblemStatement");
        }

        DateTimeOffset approvedAt = approval.ApprovedAtUtc.ToUniversalTime();
        if (approvedAt > now)
        {
            return Deny(request.TenantId, "SupportApprovalInFuture");
        }

        if (now - approvedAt > options.MaxApprovalAge)
        {
            return Deny(request.TenantId, "SupportApprovalStale");
        }

        if (!request.MfaVerified)
        {
            return Deny(request.TenantId, "SupportMfaNotVerified");
        }

        DateTimeOffset mfaAt = request.MfaVerifiedAtUtc.ToUniversalTime();
        if (mfaAt > now)
        {
            return Deny(request.TenantId, "SupportMfaInFuture");
        }

        if (now - mfaAt > options.MaxMfaAge)
        {
            return Deny(request.TenantId, "SupportMfaStale");
        }

        DateTimeOffset issuedAt = request.IssuedAtUtc.ToUniversalTime();
        DateTimeOffset expiresAt = request.ExpiresAtUtc.ToUniversalTime();
        if (issuedAt > now)
        {
            return Deny(request.TenantId, "SupportNotYetIssued");
        }

        if (expiresAt <= issuedAt || expiresAt - issuedAt > options.MaxDuration)
        {
            return Deny(request.TenantId, "SupportInvalidWindow");
        }

        if (now >= expiresAt)
        {
            return Deny(request.TenantId, "SupportExpired");
        }

        bool canEdit = IsEditApprovalValid(request.EditApproval, requesterOperatorId, issuedAt, now, options);
        return new PlatformSupportSessionDecision(
            Allowed: true,
            PlatformSupportSessionDecision.AllowedCode,
            request.TenantId,
            expiresAt,
            IsReadOnly: !canEdit,
            CanEdit: canEdit);
    }

    private static bool IsEditApprovalValid(
        SupportEditApprovalRecord? editApproval,
        Guid requesterOperatorId,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset nowUtc,
        PlatformSupportSessionOptions options)
    {
        if (editApproval is null
            || string.IsNullOrWhiteSpace(editApproval.RollbackPointId)
            || editApproval.SchoolApproverUserId == Guid.Empty
            || editApproval.OpsApproverOperatorId == Guid.Empty
            || editApproval.OpsApproverOperatorId == requesterOperatorId)
        {
            return false;
        }

        DateTimeOffset approvedAt = editApproval.ApprovedAtUtc.ToUniversalTime();
        // A blanket edit approval minted before the session existed can never
        // authorize edits inside it; stale approvals die with the same bound
        // as the session approval.
        return approvedAt >= issuedAtUtc
            && approvedAt <= nowUtc
            && nowUtc - approvedAt <= options.MaxApprovalAge;
    }

    /// <summary>True only for a live allowed session bound to this tenant at this instant.</summary>
    public static bool CanReadTenant(PlatformSupportSessionDecision decision, Guid tenantId, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return decision.Allowed
            && tenantId != Guid.Empty
            && decision.TenantId == tenantId
            && nowUtc.ToUniversalTime() < decision.ExpiresAtUtc;
    }

    /// <summary>
    /// True only when the session is live for this tenant AND a valid separate
    /// edit approval exists. A support write additionally needs the live
    /// subscription write admission; this never substitutes for it.
    /// </summary>
    public static bool CanEditTenant(PlatformSupportSessionDecision decision, Guid tenantId, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(decision);
        return decision.CanEdit && CanReadTenant(decision, tenantId, nowUtc);
    }
}
