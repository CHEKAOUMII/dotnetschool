// Stage 11: pure school-session decisions (no IO). Keeping the decision in
// one place guarantees the open endpoint, the per-request middleware check,
// the office-watch tick and the local-password closures all apply the same
// order: entitlement mode, session binding, assignment identity/version and
// window (cutoff), verified director, school profile, archive state, then
// the personal licence. Periods are [start, end): the end instant itself is
// already outside the licence/assignment (contracts section 6).
namespace Pencil2.Server.DirectorLicensing;

internal static class SchoolSessionPolicy
{
    /// <summary>
    /// Decides whether <c>POST /api/v1/director/assignments/{id}/open</c> may
    /// issue a school session. The snapshot is loaded scoped to the verified
    /// director, so a null snapshot means "not found or not yours".
    /// </summary>
    internal static SchoolSessionDecision DecideOpen(DateTimeOffset nowUtc, SchoolSessionOpenSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return SchoolSessionDecision.Missing();
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();

        if (!IsVerifiedAccount(snapshot.Account))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.DirectorNotVerified);
        }

        SchoolSessionDecision assignment = CheckAssignmentWindow(now, snapshot.Assignment);
        if (assignment.Kind == SchoolSessionDecisionKind.Denied)
        {
            return assignment;
        }

        if (snapshot.Assignment.LocalUserId is null)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LocalUserNotLinked);
        }

        if (!snapshot.ProfileExists)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.SchoolProfileMissing);
        }

        if (IsFrozen(snapshot.EntitlementMode))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.TenantFrozen);
        }

        if (!string.Equals(snapshot.EntitlementMode, SchoolSessionEntitlementModes.Personal, StringComparison.Ordinal))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.EntitlementModeNotPersonal);
        }

        if (IsBlockingArchiveForOpen(snapshot.Archive))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.SchoolArchived);
        }

        return CheckLicenseForOpen(now, snapshot.License);
    }

    /// <summary>
    /// Decides whether an already-issued school session may continue for the
    /// current request. Legacy and Shadow tenants pass through untouched so
    /// today's behaviour is preserved until a tenant is migrated to Personal;
    /// Frozen denies every session. In Personal mode a directeur session must
    /// be assignment-bound (a local-password session, including a newly
    /// created/promoted local directeur, is refused), staff sessions keep
    /// working on their local accounts, and a bound session re-checks the
    /// assignment version/window, profile, archive and licence live.
    /// </summary>
    internal static SchoolSessionDecision DecideAccess(DateTimeOffset nowUtc, SchoolSessionAccessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        string? mode = snapshot.EntitlementMode;

        if (mode is null
            || string.Equals(mode, SchoolSessionEntitlementModes.Legacy, StringComparison.Ordinal)
            || string.Equals(mode, SchoolSessionEntitlementModes.Shadow, StringComparison.Ordinal))
        {
            return SchoolSessionDecision.Legacy();
        }

        if (IsFrozen(mode))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.TenantFrozen);
        }

        if (!string.Equals(mode, SchoolSessionEntitlementModes.Personal, StringComparison.Ordinal))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.EntitlementModeUnknown);
        }

        SchoolSessionBindingRecord? binding = snapshot.Binding;
        if (binding is null)
        {
            // Unbound sessions: staff keep their local accounts; a directeur
            // session in a migrated tenant must have come from assignment
            // open, never from a local password (new or promoted alike).
            return snapshot.SessionRoleDirecteur
                ? SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentSessionRequired)
                : SchoolSessionDecision.Allow();
        }

        if (binding.TenantId != snapshot.TenantId || binding.LocalUserId != snapshot.SessionLocalUserId)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.SessionBindingMismatch);
        }

        if (binding.AccessGeneration != snapshot.AccessGeneration)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.SessionGenerationStale);
        }

        SchoolSessionAssignmentSnapshot? assignment = snapshot.Assignment;
        if (assignment is null)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentNotFound);
        }

        if (assignment.Id != binding.AssignmentId
            || assignment.DirectorId != binding.DirectorId
            || assignment.TenantId != snapshot.TenantId
            || assignment.LocalUserId != snapshot.SessionLocalUserId)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentBindingMismatch);
        }

        if (assignment.Version != binding.AssignmentVersion)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentVersionStale);
        }

        if (snapshot.Account is null || !IsVerifiedAccount(snapshot.Account))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.DirectorNotVerified);
        }

        SchoolSessionDecision window = CheckAssignmentWindow(now, assignment);
        if (window.Kind == SchoolSessionDecisionKind.Denied)
        {
            return window;
        }

        if (!snapshot.ProfileExists)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.SchoolProfileMissing);
        }

        if (IsBlockingArchiveForAccess(snapshot.Archive, snapshot.AccessGeneration))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.SchoolArchived);
        }

        return CheckLicenseForAccess(now, snapshot.License);
    }

    /// <summary>True only for entitlement modes this unit enforces (Personal/Frozen); Legacy/Shadow/missing pass through.</summary>
    internal static bool IsEnforcedMode(string? mode) =>
        string.Equals(mode, SchoolSessionEntitlementModes.Personal, StringComparison.Ordinal) || IsFrozen(mode);

    private static bool IsFrozen(string? mode) =>
        string.Equals(mode, SchoolSessionEntitlementModes.Frozen, StringComparison.Ordinal);

    private static bool IsVerifiedAccount(SchoolSessionAccountSnapshot? account) =>
        account is not null
        && account.Verified
        && string.Equals(account.Status, "Active", StringComparison.Ordinal);

    private static SchoolSessionDecision CheckAssignmentWindow(DateTimeOffset now, SchoolSessionAssignmentSnapshot assignment)
    {
        if (string.Equals(assignment.Status, SchoolSessionAssignmentStatuses.Ended, StringComparison.Ordinal))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentEnded);
        }

        if (!string.Equals(assignment.Status, SchoolSessionAssignmentStatuses.Active, StringComparison.Ordinal)
            && !string.Equals(assignment.Status, SchoolSessionAssignmentStatuses.Ending, StringComparison.Ordinal))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentNotActive);
        }

        if (assignment.StartsAtUtc is { } startsAt && now < startsAt.ToUniversalTime())
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentNotStarted);
        }

        // Ending assignments keep conditional access strictly until the
        // proven cutoff instant; at the cutoff itself access is already over
        // even if the lifecycle worker has not run yet.
        if (assignment.EndsAtUtc is { } endsAt && now >= endsAt.ToUniversalTime())
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.AssignmentCutoffPassed);
        }

        return SchoolSessionDecision.Allow();
    }

    private static bool IsBlockingArchiveForOpen(SchoolSessionArchiveSnapshot? archive) =>
        archive is not null
        && !string.Equals(archive.Status, "Restored", StringComparison.Ordinal)
        && !(IsDeletedArchiveStatus(archive.Status) && archive.ReplacementAccessGeneration is > 0);

    private static bool IsBlockingArchiveForAccess(SchoolSessionArchiveSnapshot? archive, long accessGeneration)
    {
        if (archive is null || string.Equals(archive.Status, "Restored", StringComparison.Ordinal))
        {
            return false;
        }

        if (IsDeletedArchiveStatus(archive.Status))
        {
            return archive.ReplacementAccessGeneration is not > 0
                || accessGeneration < archive.ReplacementAccessGeneration.Value;
        }

        return true;
    }

    private static bool IsDeletedArchiveStatus(string status) =>
        string.Equals(status, "OperationallyDeleted", StringComparison.Ordinal)
        || string.Equals(status, "BackupExpiryVerified", StringComparison.Ordinal);

    private static SchoolSessionDecision CheckLicenseForOpen(DateTimeOffset now, SchoolSessionLicenseSnapshot? license)
    {
        if (license is null)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseMissing);
        }

        if (string.Equals(license.Kind, SchoolSessionLicenseKinds.Trial, StringComparison.Ordinal))
        {
            // A trial licence opens the isolated trial workspace (stage 12A),
            // never the original school (and never its archive).
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseTrialWorkspaceRequired);
        }

        if (!IsSchoolLicenseKind(license.Kind))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseNotEnabled);
        }

        if (now < license.StartsAtUtc.ToUniversalTime())
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseNotStarted);
        }

        if (now >= license.EndsAtUtc.ToUniversalTime())
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseExpired);
        }

        return SchoolSessionDecision.Allow();
    }

    private static SchoolSessionDecision CheckLicenseForAccess(DateTimeOffset now, SchoolSessionLicenseSnapshot? license)
    {
        if (license is null)
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseMissing);
        }

        if (!IsSchoolLicenseKind(license.Kind))
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseNotEnabled);
        }

        if (now < license.StartsAtUtc.ToUniversalTime())
        {
            return SchoolSessionDecision.Deny(SchoolSessionReasonCodes.LicenseNotStarted);
        }

        if (now >= license.EndsAtUtc.ToUniversalTime())
        {
            // Assignment still valid, licence expired: reads/exports may
            // continue (spec section 7); gated writes are refused upstream
            // via SubscriptionWritePolicy classification.
            return SchoolSessionDecision.ReadOnlyExpired();
        }

        return SchoolSessionDecision.Allow();
    }

    private static bool IsSchoolLicenseKind(string? kind) =>
        string.Equals(kind, SchoolSessionLicenseKinds.Paid, StringComparison.Ordinal)
        || string.Equals(kind, SchoolSessionLicenseKinds.Grant, StringComparison.Ordinal);
}
