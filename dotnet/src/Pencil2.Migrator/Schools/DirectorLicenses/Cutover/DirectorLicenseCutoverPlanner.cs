using System.Text.RegularExpressions;
using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Cutover;

/// <summary>
/// Pure, in-memory validation of one 17B cutover request against its 17A
/// discovery report (unit 17B, verification V21/V24/V25). Planning decides
/// only state-independent questions — fingerprint agreement, ambiguous match
/// states, mapping presence, period coherence — and writes nothing. The
/// PostgreSQL service revalidates the legacy rows under locks before any
/// write, so a stale snapshot can never convert.
/// </summary>
/// <remarks>
/// Conversion matrix enforced here (database mode checks happen in the
/// service): only <c>ReadySingleDirector</c> and
/// <c>SingleDirectorNoLegacyBalance</c> may enter Shadow or Personal, and
/// only with an explicit reviewed mapping. Every other 17A state is frozen
/// for owner review instead of being guessed into a conversion. A freeze
/// or a Shadow → Legacy rollback carries no mapping and claims no owner.
/// Null/empty programming arguments throw; business rule violations are
/// returned as stable rejection codes.
/// </remarks>
public static class DirectorLicenseCutoverPlanner
{
    private static readonly Regex FingerprintPattern =
        new("^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Validates <paramref name="request"/> against <paramref name="report"/>.</summary>
    /// <param name="report">The 17A discovery report the request was reviewed against.</param>
    /// <param name="request">The per-tenant cutover request.</param>
    /// <returns>A validated plan, or rejection codes.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// Operation/tenant ids are empty, or actor/reason/fingerprint is blank.
    /// An empty mapping director id is a mapping rejection, not a throw.
    /// </exception>
    public static DirectorLicenseCutoverPlanResult Plan(
        DirectorLicenseDiscoveryReport report,
        DirectorLicenseCutoverRequest request)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(request);
        if (request.OperationId == Guid.Empty)
        {
            throw new ArgumentException("A cutover request requires a non-empty operation id.", nameof(request));
        }

        if (request.TenantId == Guid.Empty)
        {
            throw new ArgumentException("A cutover request requires a non-empty tenant id.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.Actor, nameof(request));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason, nameof(request));
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ExpectedSnapshotFingerprint, nameof(request));

        var reasons = new List<string>();

        string expectedFingerprint = NormalizeFingerprint(request.ExpectedSnapshotFingerprint);
        string reportFingerprint = NormalizeFingerprint(report.SnapshotFingerprint);
        if (!FingerprintPattern.IsMatch(expectedFingerprint))
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.InvalidSnapshotFingerprint);
        }
        else if (!string.Equals(expectedFingerprint, reportFingerprint, StringComparison.Ordinal))
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.SnapshotFingerprintMismatch);
        }

        List<DirectorLicenseDiscoveryInstitution> rows = report.Institutions
            .Where(institution => institution.TenantId == request.TenantId)
            .ToList();
        if (rows.Count == 0)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.TenantNotInReport);
            return Rejected(reasons);
        }

        if (rows.Count > 1)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.DuplicateTenantInReport);
            return Rejected(reasons);
        }

        DirectorLicenseDiscoveryInstitution row = rows[0];

        // Freeze and rollback claim no ownership and need no period. Both are
        // available for every match state; the service still enforces the
        // database mode matrix (for example Frozen stays terminal).
        if (request.TargetMode == DirectorLicenseEntitlementMode.Frozen)
        {
            if (request.Mapping is not null)
            {
                reasons.Add(DirectorLicenseCutoverRejectReasons.MappingForbiddenForFreeze);
            }

            return reasons.Count == 0
                ? Valid(new DirectorLicenseCutoverPlan(
                    request.TenantId,
                    DirectorLicenseEntitlementMode.Frozen,
                    DirectorId: null,
                    LocalUserId: null,
                    AssignmentStatus: null,
                    PeriodStartUtc: null,
                    PeriodEndUtc: null,
                    PreserveLegacyBalanceAsPaid: false,
                    SnapshotFingerprint: reportFingerprint))
                : Rejected(reasons);
        }

        if (request.TargetMode == DirectorLicenseEntitlementMode.Legacy)
        {
            if (request.Mapping is not null)
            {
                reasons.Add(DirectorLicenseCutoverRejectReasons.MappingForbiddenForRollback);
            }

            return reasons.Count == 0
                ? Valid(new DirectorLicenseCutoverPlan(
                    request.TenantId,
                    DirectorLicenseEntitlementMode.Legacy,
                    DirectorId: null,
                    LocalUserId: null,
                    AssignmentStatus: null,
                    PeriodStartUtc: null,
                    PeriodEndUtc: null,
                    PreserveLegacyBalanceAsPaid: false,
                    SnapshotFingerprint: reportFingerprint))
                : Rejected(reasons);
        }

        // Shadow / Personal from here on.
        bool convertible =
            row.MatchState is DirectorLicenseMatchState.ReadySingleDirector
                or DirectorLicenseMatchState.SingleDirectorNoLegacyBalance;
        if (!convertible || row.Conflicts.Count > 0)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.AmbiguousMatchState);
        }

        if (row.DirectorCount != 1)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.InconsistentDiscoveryReport);
        }

        bool dated = row.PeriodStartUtc is not null && row.PeriodEndUtc is not null;
        bool periodShapeValid = (row.PeriodStartUtc is null) == (row.PeriodEndUtc is null)
            && (!dated || row.PeriodEndUtc!.Value > row.PeriodStartUtc!.Value);
        if (!periodShapeValid)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.InconsistentDiscoveryReport);
        }

        if (row.MatchState == DirectorLicenseMatchState.ReadySingleDirector)
        {
            if (!dated
                || row.Destination != DirectorLicenseTreatmentDestination.LinkDirectorAndPreserveBalance
                || row.BalanceSource != DirectorLicenseBalanceSource.InstitutionalSubscription)
            {
                reasons.Add(DirectorLicenseCutoverRejectReasons.InconsistentDiscoveryReport);
            }
        }
        else if (row.MatchState == DirectorLicenseMatchState.SingleDirectorNoLegacyBalance)
        {
            if (dated
                || row.Destination != DirectorLicenseTreatmentDestination.NoLegacyBalanceToConvert
                || row.BalanceSource != DirectorLicenseBalanceSource.None)
            {
                reasons.Add(DirectorLicenseCutoverRejectReasons.InconsistentDiscoveryReport);
            }
        }

        if (row.DisabledDirectorCount < 0 || row.DisabledDirectorCount > row.DirectorCount)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.InconsistentDiscoveryReport);
        }

        DirectorLicenseCutoverMapping? mapping = request.Mapping;
        if (mapping is null)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.MappingRequired);
        }
        else if (mapping.DirectorId == Guid.Empty
            || mapping.LocalUserId is null
            || mapping.LocalUserId.Value <= 0)
        {
            reasons.Add(DirectorLicenseCutoverRejectReasons.MappingIncomplete);
        }

        if (reasons.Count > 0)
        {
            return Rejected(reasons);
        }

        bool preserveAsPaid = request.TargetMode == DirectorLicenseEntitlementMode.Personal
            && row.MatchState == DirectorLicenseMatchState.ReadySingleDirector;
        string? assignmentStatus = null;
        if (request.TargetMode == DirectorLicenseEntitlementMode.Personal)
        {
            // A sole disabled local director stays linked-but-inactive: the
            // cutover preserves the disabled state and never reactivates it.
            assignmentStatus = row.DisabledDirectorCount == 1
                ? DirectorLicenseCutoverAssignmentStatuses.Verified
                : DirectorLicenseCutoverAssignmentStatuses.Active;
        }

        return Valid(new DirectorLicenseCutoverPlan(
            TenantId: request.TenantId,
            TargetMode: request.TargetMode,
            DirectorId: mapping!.DirectorId,
            LocalUserId: mapping.LocalUserId,
            AssignmentStatus: assignmentStatus,
            PeriodStartUtc: dated ? row.PeriodStartUtc : null,
            PeriodEndUtc: dated ? row.PeriodEndUtc : null,
            PreserveLegacyBalanceAsPaid: preserveAsPaid,
            SnapshotFingerprint: reportFingerprint));
    }

    internal static string NormalizeFingerprint(string? fingerprint) =>
        (fingerprint ?? string.Empty).Trim().ToLowerInvariant();

    private static DirectorLicenseCutoverPlanResult Valid(DirectorLicenseCutoverPlan plan) =>
        new(IsValid: true, Plan: plan, Reasons: []);

    private static DirectorLicenseCutoverPlanResult Rejected(List<string> reasons) =>
        new(IsValid: false, Plan: null, Reasons: reasons.Distinct(StringComparer.Ordinal).ToList());
}
