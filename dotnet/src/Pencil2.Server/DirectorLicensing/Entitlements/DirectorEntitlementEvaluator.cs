using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Unified per-tenant entitlement decision (stage 08, contracts section 2):
/// the tenant's mode selects exactly one governing source.
/// <list type="bullet">
/// <item><b>Legacy</b> — the existing institution subscription decision
/// (<see cref="SubscriptionEnforcement.Decide"/>) governs, unchanged.</item>
/// <item><b>Shadow</b> — Legacy still governs; the personal outcome is
/// computed and reported (<see cref="DirectorEntitlementDecision.ShadowDiffers"/>)
/// but grants nothing and creates no balance.</item>
/// <item><b>Personal</b> — only the director personal licence governs; the
/// legacy record is ignored entirely.</item>
/// <item><b>Frozen</b> — school access stops (reads and writes) until the
/// difference is settled.</item>
/// <item><b>Unknown</b> stored mode — fail closed.</item>
/// </list>
/// A tenant with no <c>entitlement_sources</c> row is not migrated yet and
/// governs as Legacy. Operational state always wins over any licence:
/// renewal never lifts a suspension, and an assignment cutoff is effective
/// from its stored instant even if a worker has not yet reacted. Decisions
/// are never cached across requests; the caller re-evaluates per operation.
/// Audit writes, backups and operator procedures are system continuations
/// and are not routed through this evaluator. Pure: no IO, injected clock.
/// </summary>
internal static class DirectorEntitlementEvaluator
{
    /// <summary>
    /// Decides one read- or write-shaped school operation for
    /// <paramref name="tenantId"/> at <paramref name="nowUtc"/>.
    /// </summary>
    /// <param name="legacyGateEnabled">
    /// The legacy feature-15 gate flag (Tenancy:SubscriptionEnforcementEnabled);
    /// only the Legacy/Shadow side consults it. In Personal mode it is ignored.
    /// </param>
    internal static DirectorEntitlementDecision Decide(
        DateTimeOffset nowUtc,
        TenantOperationalState operational,
        Guid tenantId,
        RegistrySubscriptionRecord? legacySubscription,
        bool legacyGateEnabled,
        DirectorEntitlementFacts facts,
        bool isWrite,
        DirectorEntitlementEvaluationContext? context = null)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(facts.Mode);
        ArgumentNullException.ThrowIfNull(facts.Assignments);
        ArgumentNullException.ThrowIfNull(facts.LicensesByDirector);
        ArgumentNullException.ThrowIfNull(facts.TrialsByDirector);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        TenantOperationalState normalizedOperational =
            Enum.IsDefined(operational) ? operational : TenantOperationalState.Unknown;

        SubscriptionEnforcementDecision legacy = SubscriptionEnforcement.Decide(
            normalizedOperational,
            legacySubscription,
            tenantId,
            now,
            isWrite,
            legacyGateEnabled);
        PersonalOutcome personal = DecidePersonal(now, normalizedOperational, tenantId, facts, isWrite, context);

        DirectorEntitlementModeSnapshot mode = facts.Mode;
        return mode.Mode switch
        {
            DirectorEntitlementMode.Legacy => FromLegacy(mode, legacy, personal, isWrite),
            DirectorEntitlementMode.Shadow => FromShadow(mode, legacy, personal, isWrite),
            DirectorEntitlementMode.Personal => FromPersonal(mode, legacy, personal, isWrite),
            DirectorEntitlementMode.Frozen => FromFrozen(mode, legacy, personal, isWrite),
            _ => FromUnknownMode(mode, legacy, personal, isWrite),
        };
    }

    /// <summary>
    /// Decides whether <paramref name="expectedDirectorId"/> may open the
    /// trial workspace within <paramref name="expectedWorkspaceId"/> (when
    /// supplied). Trial allocation and start are unit 12A's job; this only
    /// judges the stored trial row at <paramref name="nowUtc"/>. The trial
    /// row is authoritative; a Trial licence projection that does not cover
    /// now fails closed. Mode is deliberately not consulted here: the
    /// trial workspace is not the school tenant.
    /// </summary>
    internal static DirectorTrialDecision DecideTrialWorkspace(
        DateTimeOffset nowUtc,
        Guid expectedDirectorId,
        Guid? expectedWorkspaceId,
        DirectorTrialSnapshot? trial,
        DirectorLicenseSnapshot? license,
        DirectorAssignmentSnapshot? assignment)
    {
        if (expectedDirectorId == Guid.Empty)
        {
            throw new ArgumentException("Director id must not be empty.", nameof(expectedDirectorId));
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        DirectorLicenseKind licenseKind = license?.Kind ?? DirectorLicenseKind.Unknown;

        DirectorTrialDecision Deny(string code, string detail) => new(
            Allowed: false,
            ReasonCode: code,
            Detail: detail,
            DirectorId: trial?.DirectorId,
            WorkspaceId: trial?.WorkspaceId,
            TrialEndsAtUtc: trial?.EndsAtUtc,
            LicenseKind: licenseKind);

        if (trial is null)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialMissing,
                "No trial is stored for this director; failing closed.");
        }

        if (trial.DirectorId != expectedDirectorId)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialDirectorMismatch,
                "Trial belongs to a different director.");
        }

        if (expectedWorkspaceId.HasValue && trial.WorkspaceId != expectedWorkspaceId.Value)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialWorkspaceMismatch,
                "Trial workspace does not match the requested workspace.");
        }

        if (assignment is not null && assignment.DirectorId != trial.DirectorId)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialDirectorMismatch,
                "Trial assignment belongs to a different director.");
        }

        switch (trial.Status)
        {
            case DirectorTrialStatuses.TrialExpired:
                return Deny(DirectorEntitlementReasonCodes.TrialExpiredCode, "Trial has expired.");
            case DirectorTrialStatuses.ConversionPending:
                return Deny(DirectorEntitlementReasonCodes.TrialNotActive,
                    "Trial is awaiting conversion; school access follows the personal licence.");
            case DirectorTrialStatuses.Ready:
            case DirectorTrialStatuses.Eligible:
                return Deny(DirectorEntitlementReasonCodes.TrialNotStarted,
                    "Trial has not started; opening has not consumed it.");
            case DirectorTrialStatuses.WaitingForCapacity:
            case DirectorTrialStatuses.TrialReview:
                return Deny(DirectorEntitlementReasonCodes.TrialNotActive,
                    "Trial is not active yet.");
            case DirectorTrialStatuses.Denied:
                return Deny(DirectorEntitlementReasonCodes.TrialNotActive,
                    "Trial right was denied after review.");
            case DirectorTrialStatuses.Converted:
                return Deny(DirectorEntitlementReasonCodes.TrialNotActive,
                    "Trial was converted; school access follows the personal licence.");
            case DirectorTrialStatuses.Ended:
                return Deny(DirectorEntitlementReasonCodes.TrialExpiredCode,
                    "Trial has ended.");
            case DirectorTrialStatuses.TrialActive:
                break;
            default:
                return Deny(DirectorEntitlementReasonCodes.TrialStatusUnknown,
                    "Trial status is not recognised; failing closed.");
        }

        if (trial.StartsAtUtc is null || trial.EndsAtUtc is null
            || trial.EndsAtUtc.Value <= trial.StartsAtUtc.Value)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialContractInvalid,
                "Active trial has no usable period; failing closed.");
        }

        if (now < trial.StartsAtUtc.Value)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialNotStarted,
                "Trial period has not started.");
        }

        if (now >= trial.EndsAtUtc.Value)
        {
            return Deny(DirectorEntitlementReasonCodes.TrialExpiredCode,
                "Trial period has ended.");
        }

        if (license is { Kind: DirectorLicenseKind.Trial, HasValidPeriod: true }
            && !license.Covers(now))
        {
            return Deny(DirectorEntitlementReasonCodes.TrialExpiredCode,
                "Trial licence projection does not cover now; failing closed.");
        }

        return new DirectorTrialDecision(
            Allowed: true,
            ReasonCode: DirectorTrialStatuses.TrialActive,
            Detail: "Trial workspace is within its period.",
            DirectorId: trial.DirectorId,
            WorkspaceId: trial.WorkspaceId,
            TrialEndsAtUtc: trial.EndsAtUtc,
            LicenseKind: licenseKind);
    }

    /// <summary>
    /// Evaluates a Trial tenant slot (<c>TenantKind == "Trial"</c>) solely
    /// from the trial, its holding director's account/assignment, and any
    /// superseding Paid/Grant licence — never from
    /// <c>registry.tenant_subscriptions</c>.
    /// </summary>
    internal static DirectorEntitlementDecision DecideTrialTenant(
        DateTimeOffset nowUtc,
        TenantOperationalState operational,
        Guid workspaceId,
        DirectorTrialTenantFacts facts,
        bool isWrite,
        bool allowReadyOpen = false)
    {
        if (workspaceId == Guid.Empty)
        {
            throw new ArgumentException("Workspace id must not be empty.", nameof(workspaceId));
        }

        ArgumentNullException.ThrowIfNull(facts);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        TenantOperationalState normalizedOperational =
            Enum.IsDefined(operational) ? operational : TenantOperationalState.Unknown;

        DirectorTrialSnapshot? trial = facts.Trial;
        DirectorAssignmentSnapshot? assignment = facts.Assignment;
        DirectorLicenseSnapshot? license = facts.License;
        DirectorLicenseKind licenseKind = license?.Kind ?? DirectorLicenseKind.Trial;

        DirectorEntitlementDecision Outcome(bool allowed, string code, string detail) => new(
            Mode: DirectorEntitlementMode.Personal,
            ModeRowPresent: false,
            GoverningSource: DirectorEntitlementSource.Personal,
            Allowed: allowed,
            IsWrite: isWrite,
            IsReadOnlyOutcome: false,
            IsGraceWarningRequired: false,
            ReasonCode: code,
            Detail: detail,
            LicenseKind: licenseKind,
            DirectorId: trial?.DirectorId,
            AssignmentId: assignment?.Id,
            AssignmentVersion: assignment?.Version,
            LegacyAllowed: null,
            LegacyReasonCode: null,
            PersonalAllowed: allowed,
            PersonalReasonCode: code,
            ShadowDiffers: false,
            GateEnabled: true,
            LegacyDecision: null);

        if (normalizedOperational != TenantOperationalState.Active)
        {
            return Outcome(false, OperationalReasonCode(normalizedOperational),
                "Trial workspace is not operationally active.");
        }

        if (trial is null)
        {
            return Outcome(false, DirectorEntitlementReasonCodes.TrialMissing,
                "No trial is allocated to this workspace; failing closed.");
        }

        if (trial.WorkspaceId != workspaceId)
        {
            return Outcome(false, DirectorEntitlementReasonCodes.TrialWorkspaceMismatch,
                "Trial workspace does not match the requested tenant.");
        }

        if (!facts.AccountActiveAndVerified)
        {
            return Outcome(false, DirectorEntitlementReasonCodes.TrialNotActive,
                "Trial holder account is not active and verified.");
        }

        if (assignment is null)
        {
            return Outcome(false, DirectorEntitlementReasonCodes.AssignmentMissing,
                "Trial holder has no assignment for the target school.");
        }

        if (!IsTrialAssignmentCurrent(assignment, now))
        {
            return Outcome(false, NoGrantingAssignmentReason([assignment], now, out string detail), detail);
        }

        if (license is { Kind: DirectorLicenseKind.Paid or DirectorLicenseKind.Grant }
            && license.HasValidPeriod
            && license.Covers(now))
        {
            return Outcome(false, DirectorEntitlementReasonCodes.TrialNotActive,
                "Active Paid or Grant personal licence supersedes trial workspace access.");
        }

        if (string.Equals(trial.Status, DirectorTrialStatuses.Ready, StringComparison.Ordinal))
        {
            return !isWrite && allowReadyOpen
                ? Outcome(true, DirectorTrialStatuses.Ready, "Trial workspace is ready for initial open.")
                : Outcome(false, DirectorEntitlementReasonCodes.TrialNotStarted,
                    "Trial has not started; opening has not consumed it.");
        }

        DirectorTrialDecision workspaceDecision = DecideTrialWorkspace(
            now,
            trial.DirectorId,
            workspaceId,
            trial,
            license,
            assignment);
        return Outcome(workspaceDecision.Allowed, workspaceDecision.ReasonCode, workspaceDecision.Detail);
    }

    private static bool IsTrialAssignmentCurrent(DirectorAssignmentSnapshot assignment, DateTimeOffset now)
    {
        if (assignment.StartsAtUtc is { } start && now < start)
        {
            return false;
        }

        return assignment.Status switch
        {
            DirectorAssignmentStatuses.Verified or DirectorAssignmentStatuses.Active =>
                assignment.EndsAtUtc is null || now < assignment.EndsAtUtc.Value,
            DirectorAssignmentStatuses.Ending =>
                assignment.EndsAtUtc is not null && now < assignment.EndsAtUtc.Value,
            _ => false,
        };
    }

    private static DirectorEntitlementDecision FromLegacy(
        DirectorEntitlementModeSnapshot mode,
        SubscriptionEnforcementDecision legacy,
        PersonalOutcome personal,
        bool isWrite) =>
        new(
            Mode: mode.Mode,
            ModeRowPresent: mode.RowPresent,
            GoverningSource: DirectorEntitlementSource.Legacy,
            Allowed: legacy.Allowed,
            IsWrite: isWrite,
            IsReadOnlyOutcome: IsLegacyReadOnlyOutcome(legacy),
            IsGraceWarningRequired: legacy.IsGraceWarningRequired,
            ReasonCode: legacy.ReasonCode,
            Detail: legacy.Detail,
            LicenseKind: personal.LicenseKind,
            DirectorId: personal.DirectorId,
            AssignmentId: personal.AssignmentId,
            AssignmentVersion: personal.AssignmentVersion,
            LegacyAllowed: legacy.Allowed,
            LegacyReasonCode: legacy.ReasonCode,
            PersonalAllowed: personal.Allowed,
            PersonalReasonCode: personal.ReasonCode,
            ShadowDiffers: false,
            GateEnabled: legacy.GateEnabled,
            LegacyDecision: legacy);

    private static DirectorEntitlementDecision FromShadow(
        DirectorEntitlementModeSnapshot mode,
        SubscriptionEnforcementDecision legacy,
        PersonalOutcome personal,
        bool isWrite) =>
        new(
            Mode: mode.Mode,
            ModeRowPresent: mode.RowPresent,
            GoverningSource: DirectorEntitlementSource.Legacy,
            Allowed: legacy.Allowed,
            IsWrite: isWrite,
            IsReadOnlyOutcome: IsLegacyReadOnlyOutcome(legacy),
            IsGraceWarningRequired: legacy.IsGraceWarningRequired,
            ReasonCode: legacy.ReasonCode,
            Detail: legacy.Detail,
            LicenseKind: personal.LicenseKind,
            DirectorId: personal.DirectorId,
            AssignmentId: personal.AssignmentId,
            AssignmentVersion: personal.AssignmentVersion,
            LegacyAllowed: legacy.Allowed,
            LegacyReasonCode: legacy.ReasonCode,
            PersonalAllowed: personal.Allowed,
            PersonalReasonCode: personal.ReasonCode,
            // The comparison is about the allow/deny answer only; a shadow
            // difference is recorded by the caller, never treated as a licence.
            ShadowDiffers: legacy.Allowed != personal.Allowed,
            GateEnabled: legacy.GateEnabled,
            LegacyDecision: legacy);

    private static DirectorEntitlementDecision FromPersonal(
        DirectorEntitlementModeSnapshot mode,
        SubscriptionEnforcementDecision legacy,
        PersonalOutcome personal,
        bool isWrite) =>
        new(
            Mode: mode.Mode,
            ModeRowPresent: mode.RowPresent,
            GoverningSource: DirectorEntitlementSource.Personal,
            Allowed: personal.Allowed,
            IsWrite: isWrite,
            IsReadOnlyOutcome: personal.IsReadOnlyOutcome,
            IsGraceWarningRequired: false,
            ReasonCode: personal.ReasonCode,
            Detail: personal.Detail,
            LicenseKind: personal.LicenseKind,
            DirectorId: personal.DirectorId,
            AssignmentId: personal.AssignmentId,
            AssignmentVersion: personal.AssignmentVersion,
            LegacyAllowed: legacy.Allowed,
            LegacyReasonCode: legacy.ReasonCode,
            PersonalAllowed: personal.Allowed,
            PersonalReasonCode: personal.ReasonCode,
            ShadowDiffers: false,
            GateEnabled: true,
            LegacyDecision: legacy);

    private static DirectorEntitlementDecision FromFrozen(
        DirectorEntitlementModeSnapshot mode,
        SubscriptionEnforcementDecision legacy,
        PersonalOutcome personal,
        bool isWrite) =>
        new(
            Mode: mode.Mode,
            ModeRowPresent: mode.RowPresent,
            GoverningSource: DirectorEntitlementSource.Frozen,
            Allowed: false,
            IsWrite: isWrite,
            IsReadOnlyOutcome: false,
            IsGraceWarningRequired: false,
            ReasonCode: DirectorEntitlementReasonCodes.Frozen,
            Detail: "Entitlement source is frozen for this tenant until differences are settled.",
            LicenseKind: personal.LicenseKind,
            DirectorId: personal.DirectorId,
            AssignmentId: personal.AssignmentId,
            AssignmentVersion: personal.AssignmentVersion,
            LegacyAllowed: legacy.Allowed,
            LegacyReasonCode: legacy.ReasonCode,
            PersonalAllowed: personal.Allowed,
            PersonalReasonCode: personal.ReasonCode,
            ShadowDiffers: false,
            GateEnabled: true,
            LegacyDecision: legacy);

    private static DirectorEntitlementDecision FromUnknownMode(
        DirectorEntitlementModeSnapshot mode,
        SubscriptionEnforcementDecision legacy,
        PersonalOutcome personal,
        bool isWrite) =>
        new(
            Mode: DirectorEntitlementMode.Unknown,
            ModeRowPresent: mode.RowPresent,
            GoverningSource: DirectorEntitlementSource.Unknown,
            Allowed: false,
            IsWrite: isWrite,
            IsReadOnlyOutcome: false,
            IsGraceWarningRequired: false,
            ReasonCode: DirectorEntitlementReasonCodes.ModeUnknown,
            Detail: "Stored entitlement mode is not recognised; failing closed.",
            LicenseKind: personal.LicenseKind,
            DirectorId: personal.DirectorId,
            AssignmentId: personal.AssignmentId,
            AssignmentVersion: personal.AssignmentVersion,
            LegacyAllowed: legacy.Allowed,
            LegacyReasonCode: legacy.ReasonCode,
            PersonalAllowed: personal.Allowed,
            PersonalReasonCode: personal.ReasonCode,
            ShadowDiffers: false,
            GateEnabled: true,
            LegacyDecision: legacy);

    private static bool IsLegacyReadOnlyOutcome(SubscriptionEnforcementDecision legacy) =>
        legacy.EffectiveSubscriptionState is SubscriptionState.ReadOnly or SubscriptionState.Expired
        && legacy.OperationalState == TenantOperationalState.Active;

    private sealed record PersonalOutcome(
        bool Allowed,
        bool IsReadOnlyOutcome,
        string ReasonCode,
        string Detail,
        DirectorLicenseKind LicenseKind,
        Guid? DirectorId,
        Guid? AssignmentId,
        long? AssignmentVersion)
    {
        internal static PersonalOutcome Deny(
            string code, string detail,
            DirectorLicenseKind kind = DirectorLicenseKind.Unknown,
            Guid? directorId = null, Guid? assignmentId = null, long? assignmentVersion = null) =>
            new(false, false, code, detail, kind, directorId, assignmentId, assignmentVersion);
    }

    private static PersonalOutcome DecidePersonal(
        DateTimeOffset now,
        TenantOperationalState operational,
        Guid tenantId,
        DirectorEntitlementFacts facts,
        bool isWrite,
        DirectorEntitlementEvaluationContext? context)
    {
        if (operational != TenantOperationalState.Active)
        {
            return PersonalOutcome.Deny(
                OperationalReasonCode(operational),
                "Tenant is not operationally active; a licence never overrides this.");
        }

        var candidates = new List<DirectorAssignmentSnapshot>();
        foreach (DirectorAssignmentSnapshot assignment in facts.Assignments)
        {
            if (assignment.TenantId == tenantId)
            {
                candidates.Add(assignment);
            }
        }

        var granting = new List<DirectorAssignmentSnapshot>();
        foreach (DirectorAssignmentSnapshot assignment in candidates)
        {
            if (IsGranting(assignment, now))
            {
                granting.Add(assignment);
            }
        }

        if (granting.Count > 1)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.MultipleGrantingAssignments,
                "More than one assignment grants this tenant; failing closed.");
        }

        if (granting.Count == 0)
        {
            return PersonalOutcome.Deny(
                NoGrantingAssignmentReason(candidates, now, out string detail), detail);
        }

        DirectorAssignmentSnapshot active = granting[0];

        if (context?.ExpectedDirectorId is { } expectedDirector
            && active.DirectorId != expectedDirector)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.AssignmentDirectorMismatch,
                "Granting assignment belongs to a different director.",
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (context?.ExpectedLocalUserId is { } expectedLocalUser
            && active.LocalUserId != expectedLocalUser)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.AssignmentLocalUserMismatch,
                "Granting assignment is bound to a different local user.",
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (context?.ExpectedAssignmentVersion is { } expectedVersion
            && active.Version != expectedVersion)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.AssignmentVersionMismatch,
                "Granting assignment version does not match the pinned session version.",
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        DirectorLicenseSnapshot? license = null;
        if (facts.LicensesByDirector.TryGetValue(active.DirectorId, out DirectorLicenseSnapshot? stored))
        {
            license = stored;
        }

        if (license is null)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.LicenseMissing,
                "No personal licence is stored for the assigned director; failing closed.",
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (license.Kind == DirectorLicenseKind.Unknown)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.LicenseKindUnknown,
                "Personal licence kind is not recognised; failing closed.",
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (license.Kind == DirectorLicenseKind.Trial)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.TrialDoesNotOpenSchool,
                "A trial licence opens only its isolated trial workspace, never this school.",
                kind: DirectorLicenseKind.Trial,
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (!license.HasValidPeriod)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.LicenseContractInvalid,
                "Personal licence period is invalid; failing closed.",
                kind: license.Kind,
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (now < license.StartsAtUtc)
        {
            return PersonalOutcome.Deny(
                DirectorEntitlementReasonCodes.LicenseNotStarted,
                "Personal licence period has not started.",
                kind: license.Kind,
                directorId: active.DirectorId, assignmentId: active.Id, assignmentVersion: active.Version);
        }

        if (now >= license.EndsAtUtc)
        {
            // Expired but the assignment continues: reads, authorized
            // printing and export continue; every write (import and office
            // binding creation included) is denied (spec section 7, V12).
            return new PersonalOutcome(
                Allowed: !isWrite,
                IsReadOnlyOutcome: true,
                ReasonCode: DirectorEntitlementReasonCodes.LicenseExpired,
                Detail: "Personal licence has expired; reads continue, writes are denied.",
                LicenseKind: license.Kind,
                DirectorId: active.DirectorId,
                AssignmentId: active.Id,
                AssignmentVersion: active.Version);
        }

        return new PersonalOutcome(
            Allowed: true,
            IsReadOnlyOutcome: false,
            ReasonCode: license.Kind == DirectorLicenseKind.Paid
                ? DirectorEntitlementReasonCodes.LicensePaidActive
                : DirectorEntitlementReasonCodes.LicenseGrantActive,
            Detail: license.Kind == DirectorLicenseKind.Paid
                ? "Paid personal licence is in period."
                : "Grant personal licence is in period.",
            LicenseKind: license.Kind,
            DirectorId: active.DirectorId,
            AssignmentId: active.Id,
            AssignmentVersion: active.Version);
    }

    private static bool IsGranting(DirectorAssignmentSnapshot assignment, DateTimeOffset now)
    {
        bool started = assignment.StartsAtUtc is null || now >= assignment.StartsAtUtc.Value;
        if (!started)
        {
            return false;
        }

        return assignment.Status switch
        {
            DirectorAssignmentStatuses.Active =>
                assignment.EndsAtUtc is null || now < assignment.EndsAtUtc.Value,
            DirectorAssignmentStatuses.Ending =>
                assignment.EndsAtUtc is not null && now < assignment.EndsAtUtc.Value,
            _ => false,
        };
    }

    private static string NoGrantingAssignmentReason(
        List<DirectorAssignmentSnapshot> candidates,
        DateTimeOffset now,
        out string detail)
    {
        foreach (DirectorAssignmentSnapshot assignment in candidates)
        {
            if (assignment.Status is DirectorAssignmentStatuses.Active or DirectorAssignmentStatuses.Ending
                && assignment.EndsAtUtc is { } end && now >= end)
            {
                detail = "Assignment cutoff instant has passed; access is denied by time even before workers react.";
                return DirectorEntitlementReasonCodes.AssignmentEnded;
            }
        }

        foreach (DirectorAssignmentSnapshot assignment in candidates)
        {
            if (assignment.Status == DirectorAssignmentStatuses.Ending && assignment.EndsAtUtc is null)
            {
                detail = "Ending assignment has no confirmed cutoff instant; failing closed.";
                return DirectorEntitlementReasonCodes.AssignmentEndingWithoutCutoff;
            }
        }

        foreach (DirectorAssignmentSnapshot assignment in candidates)
        {
            if (assignment.Status is DirectorAssignmentStatuses.Active or DirectorAssignmentStatuses.Ending
                && assignment.StartsAtUtc is { } start && now < start)
            {
                detail = "Assignment period has not started yet.";
                return DirectorEntitlementReasonCodes.AssignmentNotYetActive;
            }
        }

        foreach (DirectorAssignmentSnapshot assignment in candidates)
        {
            if (assignment.Status == DirectorAssignmentStatuses.Verified)
            {
                detail = "Assignment is verified but not active; verification alone grants no school access.";
                return DirectorEntitlementReasonCodes.AssignmentNotActive;
            }
        }

        foreach (DirectorAssignmentSnapshot assignment in candidates)
        {
            if (assignment.Status == DirectorAssignmentStatuses.Ended)
            {
                detail = "Assignment has ended.";
                return DirectorEntitlementReasonCodes.AssignmentEnded;
            }
        }

        if (candidates.Count > 0)
        {
            detail = "Assignment status is not recognised; failing closed.";
            return DirectorEntitlementReasonCodes.AssignmentStatusUnknown;
        }

        detail = "No assignment exists for this tenant; failing closed.";
        return DirectorEntitlementReasonCodes.AssignmentMissing;
    }

    private static string OperationalReasonCode(TenantOperationalState operational) => operational switch
    {
        TenantOperationalState.Suspended => SubscriptionDecisionReason.OperationalSuspended.ToString(),
        TenantOperationalState.Maintenance => SubscriptionDecisionReason.OperationalMaintenance.ToString(),
        TenantOperationalState.Provisioning => SubscriptionDecisionReason.OperationalProvisioning.ToString(),
        TenantOperationalState.AwaitingActivation => SubscriptionDecisionReason.OperationalAwaitingActivation.ToString(),
        TenantOperationalState.Archived => SubscriptionDecisionReason.OperationalArchived.ToString(),
        _ => SubscriptionDecisionReason.OperationalStateUnknown.ToString(),
    };
}

/// <summary>
/// Store-backed evaluator seam for the tenant host (parent wiring): loads
/// the tenant's mode and personal facts live on every call (no caching, no
/// stored allow), resolves the legacy side through
/// <see cref="RegistrySubscriptionStore"/> only when the mode actually
/// consults it (Legacy/Shadow with the legacy gate on), and delegates to
/// the pure <see cref="DirectorEntitlementEvaluator.Decide"/>. Store
/// failures propagate so the caller can deny with a retryable
/// registry-unavailable outcome — verification failure never defaults to
/// read access.
/// </summary>
internal interface ITenantEntitlementEvaluator
{
    Task<DirectorEntitlementDecision> EvaluateAsync(
        Guid tenantId,
        TenantOperationalState operational,
        bool isWrite,
        CancellationToken ct = default);

    Task<DirectorEntitlementDecision> EvaluateAsync(
        Guid tenantId,
        TenantOperationalState operational,
        bool isWrite,
        DirectorEntitlementEvaluationContext? context,
        CancellationToken ct = default);
}

/// <summary>Live <see cref="ITenantEntitlementEvaluator"/> over the entitlement reader.</summary>
internal sealed class DirectorTenantEntitlementEvaluator : ITenantEntitlementEvaluator
{
    private readonly RegistrySubscriptionStore? _legacyStore;
    private readonly DirectorEntitlementStore _entitlements;
    private readonly TimeProvider _clock;
    private readonly bool _legacyGateEnabled;

    internal DirectorTenantEntitlementEvaluator(
        RegistrySubscriptionStore? legacyStore,
        DirectorEntitlementStore entitlements,
        TimeProvider? clock,
        bool legacyGateEnabled)
    {
        ArgumentNullException.ThrowIfNull(entitlements);
        _legacyStore = legacyStore;
        _entitlements = entitlements;
        _clock = clock ?? TimeProvider.System;
        _legacyGateEnabled = legacyGateEnabled;
    }

    public Task<DirectorEntitlementDecision> EvaluateAsync(
        Guid tenantId,
        TenantOperationalState operational,
        bool isWrite,
        CancellationToken ct = default) =>
        EvaluateAsync(tenantId, operational, isWrite, context: null, ct);

    public async Task<DirectorEntitlementDecision> EvaluateAsync(
        Guid tenantId,
        TenantOperationalState operational,
        bool isWrite,
        DirectorEntitlementEvaluationContext? context,
        CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        DateTimeOffset now = _clock.GetUtcNow();
        bool allowReadyOpen = !isWrite && TrialTenantAdmissionScope.IsReadyOpenAllowed(tenantId);
        if (TrialTenantAdmissionScope.IsTrialTenant(tenantId))
        {
            DirectorTrialTenantFacts trialFacts = await _entitlements
                .LoadTrialTenantFactsAsync(tenantId, ct).ConfigureAwait(false);
            return DirectorEntitlementEvaluator.DecideTrialTenant(
                now, operational, tenantId, trialFacts, isWrite, allowReadyOpen);
        }

        DirectorEntitlementFacts facts = await _entitlements
            .LoadForTenantAsync(tenantId, ct).ConfigureAwait(false);

        if (!facts.Mode.RowPresent && facts.Assignments.Count == 0)
        {
            DirectorTrialTenantFacts trialFacts = await _entitlements
                .LoadTrialTenantFactsAsync(tenantId, ct).ConfigureAwait(false);
            if (trialFacts.Trial is not null)
            {
                return DirectorEntitlementEvaluator.DecideTrialTenant(
                    now, operational, tenantId, trialFacts, isWrite, allowReadyOpen);
            }
        }

        RegistrySubscriptionRecord? legacy = null;
        if (_legacyStore is not null && _legacyGateEnabled
            && facts.Mode.Mode is DirectorEntitlementMode.Legacy or DirectorEntitlementMode.Shadow)
        {
            legacy = await _legacyStore.GetAsync(tenantId, ct).ConfigureAwait(false);
        }

        return DirectorEntitlementEvaluator.Decide(
            now,
            operational,
            tenantId,
            legacy,
            _legacyGateEnabled,
            facts,
            isWrite,
            context);
    }
}

/// <summary>
/// Request-local ambient scope passing router-verified <c>TenantKind</c> and
/// trial-open admission across <see cref="Tenancy.Subscriptions.SubscriptionWriteGate"/>
/// without altering its public contract.
/// </summary>
internal static class TrialTenantAdmissionScope
{
    private static readonly AsyncLocal<(Guid TenantId, string TenantKind)?> CurrentTenant = new();
    private static readonly AsyncLocal<Guid?> CurrentReadyOpenWorkspace = new();

    internal static IDisposable EnterTenantKind(Guid tenantId, string? tenantKind)
    {
        if (tenantId == Guid.Empty || string.IsNullOrEmpty(tenantKind))
        {
            return NullDisposable.Instance;
        }

        var prior = CurrentTenant.Value;
        CurrentTenant.Value = (tenantId, tenantKind);
        return new RestoreTenant(prior);
    }

    internal static IDisposable EnterReadyOpen(Guid workspaceId)
    {
        if (workspaceId == Guid.Empty)
        {
            return NullDisposable.Instance;
        }

        Guid? prior = CurrentReadyOpenWorkspace.Value;
        CurrentReadyOpenWorkspace.Value = workspaceId;
        return new RestoreReadyOpen(prior);
    }

    internal static bool IsTrialTenant(Guid tenantId) =>
        CurrentTenant.Value is { } current
        && current.TenantId == tenantId
        && string.Equals(current.TenantKind, "Trial", StringComparison.Ordinal);

    internal static bool IsReadyOpenAllowed(Guid workspaceId) =>
        CurrentReadyOpenWorkspace.Value is { } allowed && allowed == workspaceId;

    private sealed class NullDisposable : IDisposable
    {
        internal static readonly NullDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class RestoreTenant((Guid TenantId, string TenantKind)? prior) : IDisposable
    {
        public void Dispose() => CurrentTenant.Value = prior;
    }

    private sealed class RestoreReadyOpen(Guid? prior) : IDisposable
    {
        public void Dispose() => CurrentReadyOpenWorkspace.Value = prior;
    }
}
