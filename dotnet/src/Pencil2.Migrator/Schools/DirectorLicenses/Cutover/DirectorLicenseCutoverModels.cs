namespace Pencil2.Migrator.Schools.DirectorLicenses.Cutover;

/// <summary>
/// Effective entitlement source for one tenant, stored verbatim in
/// <c>director.entitlement_sources.mode</c> (case-sensitive, shared SQL
/// contract in <c>Schema/00-core.sql</c>). Cutover progresses
/// <c>Legacy → Shadow → Personal</c>, or freezes to <c>Frozen</c> at any
/// point; <c>Frozen</c> is terminal for this API (settlement is a separate
/// documented owner procedure).
/// </summary>
public enum DirectorLicenseEntitlementMode
{
    /// <summary>The legacy institutional subscription decides.</summary>
    Legacy,

    /// <summary>The personal entitlement is computed and compared; it grants nothing.</summary>
    Shadow,

    /// <summary>Only the director personal licence decides; legacy commercial writes are locked.</summary>
    Personal,

    /// <summary>Access is stopped until differences are settled; legacy commercial writes are locked.</summary>
    Frozen,
}

/// <summary>Storage text mapping for <see cref="DirectorLicenseEntitlementMode"/> (case-sensitive).</summary>
public static class DirectorLicenseEntitlementModes
{
    /// <summary>Returns the stored <c>entitlement_sources.mode</c> text for <paramref name="mode"/>.</summary>
    public static string ToStorage(DirectorLicenseEntitlementMode mode) => mode switch
    {
        DirectorLicenseEntitlementMode.Legacy => "Legacy",
        DirectorLicenseEntitlementMode.Shadow => "Shadow",
        DirectorLicenseEntitlementMode.Personal => "Personal",
        DirectorLicenseEntitlementMode.Frozen => "Frozen",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown entitlement mode."),
    };

    /// <summary>
    /// Parses stored mode text. Matching is case-sensitive because the shared
    /// contract vocabulary is case-sensitive; anything else is not a mode.
    /// </summary>
    public static bool TryParseStorage(string? value, out DirectorLicenseEntitlementMode mode)
    {
        switch (value)
        {
            case "Legacy":
                mode = DirectorLicenseEntitlementMode.Legacy;
                return true;
            case "Shadow":
                mode = DirectorLicenseEntitlementMode.Shadow;
                return true;
            case "Personal":
                mode = DirectorLicenseEntitlementMode.Personal;
                return true;
            case "Frozen":
                mode = DirectorLicenseEntitlementMode.Frozen;
                return true;
            default:
                mode = default;
                return false;
        }
    }
}

/// <summary>Outcome of one per-tenant cutover call.</summary>
public enum DirectorLicenseCutoverOutcome
{
    /// <summary>The transition was applied in the call's single transaction.</summary>
    Applied,

    /// <summary>
    /// The tenant is already in the target mode (exact operation replay, or an
    /// earlier different operation already reached it). Nothing was written.
    /// </summary>
    AlreadyApplied,

    /// <summary>The request was rejected before any write; see <c>Reasons</c>.</summary>
    Rejected,
}

/// <summary>Stable machine-readable rejection codes returned by cutover planning and execution.</summary>
public static class DirectorLicenseCutoverRejectReasons
{
    /// <summary>The expected snapshot fingerprint is not 64 lowercase hex characters.</summary>
    public const string InvalidSnapshotFingerprint = "invalid-snapshot-fingerprint";

    /// <summary>The expected fingerprint does not equal the supplied 17A report fingerprint.</summary>
    public const string SnapshotFingerprintMismatch = "snapshot-fingerprint-mismatch";

    /// <summary>A fresh snapshot was supplied whose recomputed fingerprint differs from the report.</summary>
    public const string StaleSnapshotFingerprint = "stale-snapshot-fingerprint";

    /// <summary>The legacy registry rows (status, period, ledger shape) changed since discovery.</summary>
    public const string StaleLegacyState = "stale-legacy-state";

    /// <summary>The tenant is not classified in the supplied report.</summary>
    public const string TenantNotInReport = "tenant-not-in-report";

    /// <summary>The tenant is classified more than once in the supplied report.</summary>
    public const string DuplicateTenantInReport = "duplicate-tenant-in-report";

    /// <summary>The registry tenant row does not exist.</summary>
    public const string TenantNotFound = "tenant-not-found";

    /// <summary>
    /// The 17A match state is ambiguous (multiple directors, shared director,
    /// unproven identity, institutional-only balance, conflicting dates,
    /// ledger-only balance, no director, manual review): conversion would
    /// guess ownership, so the tenant is frozen for review instead.
    /// </summary>
    public const string AmbiguousMatchState = "ambiguous-match-state";

    /// <summary>The report row contradicts its own match state (defensive consistency check).</summary>
    public const string InconsistentDiscoveryReport = "inconsistent-discovery-report";

    /// <summary>A Shadow/Personal transition requires an explicit director mapping.</summary>
    public const string MappingRequired = "mapping-required";

    /// <summary>The mapping lacks a director id or the local school user id.</summary>
    public const string MappingIncomplete = "mapping-incomplete";

    /// <summary>A freeze must not claim an owner; supplying a mapping is rejected.</summary>
    public const string MappingForbiddenForFreeze = "mapping-forbidden-for-freeze";

    /// <summary>A rollback to Legacy must not claim an owner; supplying a mapping is rejected.</summary>
    public const string MappingForbiddenForRollback = "mapping-forbidden-for-rollback";

    /// <summary>A direct Legacy → Personal jump skips the Shadow comparison step.</summary>
    public const string ShadowStepRequired = "shadow-step-required";

    /// <summary>After the final Personal cutover there is no regression to Shadow/Legacy.</summary>
    public const string FinalCutoverCannotRegress = "final-cutover-cannot-regress";

    /// <summary>Frozen is terminal for cutover; unfreezing is a separate documented settlement.</summary>
    public const string FrozenTenantTerminal = "frozen-tenant-terminal";

    /// <summary>The from → to mode transition is not in the allowed matrix.</summary>
    public const string TransitionNotAllowed = "transition-not-allowed";

    /// <summary>The operation id was already consumed with different business inputs.</summary>
    public const string OperationIdReusedWithDifferentInput = "operation-id-reused-with-different-input";

    /// <summary>The mapped director account does not exist in <c>director.accounts</c>.</summary>
    public const string DirectorAccountNotFound = "director-account-not-found";

    /// <summary>The mapped director account is closed and cannot receive a preserved balance.</summary>
    public const string DirectorAccountClosed = "director-account-closed";

    /// <summary>The mapped director account has no verified contact; linking requires verification.</summary>
    public const string DirectorAccountUnverified = "director-account-unverified";

    /// <summary>
    /// The director already carries a personal licence that is not the exact
    /// legacy period being preserved (for example a Trial). Cutover never
    /// overwrites or converts an existing personal balance silently.
    /// </summary>
    public const string ExistingPersonalLicenseConflict = "existing-personal-license-conflict";

    /// <summary>
    /// An assignment for this director/tenant already exists with a different
    /// local user, an ended status, or another director already leads the school.
    /// </summary>
    public const string ExistingAssignmentConflict = "existing-assignment-conflict";
}

/// <summary>Assignment statuses written by the cutover link (contracts section 7 vocabulary).</summary>
public static class DirectorLicenseCutoverAssignmentStatuses
{
    /// <summary>
    /// The assignment is proven and linked but grants no school access yet.
    /// Used when the sole local director account is disabled, so linking
    /// preserves (never reactivates) the disabled state.
    /// </summary>
    public const string Verified = "Verified";

    /// <summary>The proven assignment for an enabled director of a converted school.</summary>
    public const string Active = "Active";
}

/// <summary>
/// Explicit, owner-reviewed link between one legacy tenant and one personal
/// director account, produced by the documented manual matching step. The
/// 17A report deliberately carries no director identity, so cutover never
/// invents this mapping from discovery data.
/// </summary>
/// <param name="DirectorId"><c>director.accounts.id</c> of the proven director.</param>
/// <param name="LocalUserId"><c>public.users.id</c> inside the school database, when linked.</param>
public sealed record DirectorLicenseCutoverMapping(Guid DirectorId, long? LocalUserId);

/// <summary>
/// One controlled per-tenant cutover request. <paramref name="OperationId"/>
/// is the idempotency key: it is recorded in
/// <c>director.entitlement_sources.migration_operation_id</c>, in the
/// append-only rollover marker, and (for a preserved balance) as the
/// <c>director.licenses</c>/<c>director.license_ledger</c> operation.
/// </summary>
/// <param name="OperationId">Unique operation reference for this transition.</param>
/// <param name="TenantId">Tenant being converted (<c>registry.tenants.tenant_id</c>).</param>
/// <param name="ExpectedSnapshotFingerprint">
/// Fingerprint of the 17A discovery snapshot this request was reviewed
/// against; must equal the supplied report fingerprint.
/// </param>
/// <param name="Mapping">Reviewed director link; required for Shadow/Personal, forbidden for Frozen/rollback.</param>
/// <param name="TargetMode">Mode to reach: Shadow, Personal, Frozen, or Legacy (Shadow rollback only).</param>
/// <param name="Actor">Operator/owner reference recorded in the rollover marker (never a secret).</param>
/// <param name="Reason">Documented reason recorded in the rollover marker.</param>
public sealed record DirectorLicenseCutoverRequest(
    Guid OperationId,
    Guid TenantId,
    string ExpectedSnapshotFingerprint,
    DirectorLicenseCutoverMapping? Mapping,
    DirectorLicenseEntitlementMode TargetMode,
    string Actor,
    string Reason);

/// <summary>
/// Result of one cutover call. Business rejections are returned, not thrown;
/// infrastructure failures (closed connection, wrong PostgreSQL major,
/// missing core tables) throw.
/// </summary>
/// <param name="OperationId">Operation reference from the request.</param>
/// <param name="TenantId">Tenant from the request.</param>
/// <param name="Outcome">Applied, AlreadyApplied, or Rejected.</param>
/// <param name="EffectiveModeAfter">
/// Mode in effect after the call, when known. Null when planning rejects
/// before the database is read.
/// </param>
/// <param name="Reasons">Stable rejection codes; empty on Applied/AlreadyApplied.</param>
/// <param name="LicensePreserved">True when this call inserted the preserved Paid licence and ledger row.</param>
/// <param name="AssignmentLinked">True when this call inserted the director assignment link.</param>
/// <param name="PeriodStartUtc">Preserved legacy period start (inclusive), when a balance was preserved.</param>
/// <param name="PeriodEndUtc">Preserved legacy period end (exclusive), when a balance was preserved.</param>
public sealed record DirectorLicenseCutoverResult(
    Guid OperationId,
    Guid TenantId,
    DirectorLicenseCutoverOutcome Outcome,
    DirectorLicenseEntitlementMode? EffectiveModeAfter,
    IReadOnlyList<string> Reasons,
    bool LicensePreserved,
    bool AssignmentLinked,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc);

/// <summary>
/// Validated, state-independent part of a cutover: everything that depends
/// only on the 17A report row and the request. The PostgreSQL service
/// revalidates under locks before writing; this plan never writes.
/// </summary>
/// <param name="TenantId">Tenant being converted.</param>
/// <param name="TargetMode">Validated target mode.</param>
/// <param name="DirectorId">Mapped director for Shadow/Personal; null for freeze/rollback.</param>
/// <param name="LocalUserId">Mapped local school user for Shadow/Personal; null for freeze/rollback.</param>
/// <param name="AssignmentStatus">
/// Assignment status to link on Personal (<c>Active</c>, or <c>Verified</c>
/// when the sole local director is disabled); null when no assignment is written.
/// </param>
/// <param name="PeriodStartUtc">Legacy period to preserve, for a dated ready tenant.</param>
/// <param name="PeriodEndUtc">Legacy period end (exclusive), for a dated ready tenant.</param>
/// <param name="PreserveLegacyBalanceAsPaid">
/// True only for Personal with a dated balance: insert the Paid licence once.
/// </param>
/// <param name="SnapshotFingerprint">Normalized fingerprint of the consumed discovery report.</param>
public sealed record DirectorLicenseCutoverPlan(
    Guid TenantId,
    DirectorLicenseEntitlementMode TargetMode,
    Guid? DirectorId,
    long? LocalUserId,
    string? AssignmentStatus,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    bool PreserveLegacyBalanceAsPaid,
    string SnapshotFingerprint);

/// <summary>Outcome of pure planning: a plan, or the rejection codes that forbid one.</summary>
/// <param name="IsValid">True when <paramref name="Plan"/> may be executed.</param>
/// <param name="Plan">The validated plan, or null when rejected.</param>
/// <param name="Reasons">Stable rejection codes; empty when valid.</param>
public sealed record DirectorLicenseCutoverPlanResult(
    bool IsValid,
    DirectorLicenseCutoverPlan? Plan,
    IReadOnlyList<string> Reasons);
