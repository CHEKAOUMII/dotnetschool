namespace Pencil2.Migrator.Schools.DirectorLicenses.Discovery;

/// <summary>
/// How one legacy institution is classified by the read-only 17A matching
/// simulation. Every input institution receives exactly one state; unresolved
/// cases stay separate instead of being guessed into a conversion.
/// </summary>
public enum DirectorLicenseMatchState
{
    /// <summary>One proven director and one coherent dated legacy balance.</summary>
    ReadySingleDirector,

    /// <summary>One proven director and no legacy balance to convert.</summary>
    SingleDirectorNoLegacyBalance,

    /// <summary>A dated balance recorded under the institution alone, with no director account.</summary>
    InstitutionalBalanceNoDirector,

    /// <summary>No director account and no legacy balance.</summary>
    NoDirector,

    /// <summary>More than one director account in the same institution.</summary>
    MultipleDirectors,

    /// <summary>The same director fingerprint appears in more than one institution.</summary>
    DirectorInMultipleInstitutions,

    /// <summary>The single director account carries no identity fingerprint.</summary>
    DirectorIdentityUnproven,

    /// <summary>Missing, incoherent or ledger-contradicting balance dates.</summary>
    ConflictingDates,

    /// <summary>Ledger entries exist but no contract period backs them.</summary>
    LedgerWithoutContract,

    /// <summary>Director observation was not supplied, or the tenant row is duplicated.</summary>
    NeedsManualReview,
}

/// <summary>Where the legacy balance period was read from.</summary>
public enum DirectorLicenseBalanceSource
{
    /// <summary>No dated legacy balance.</summary>
    None,

    /// <summary>The period stored on <c>registry.tenant_subscriptions</c>.</summary>
    InstitutionalSubscription,

    /// <summary>Only <c>registry.subscription_ledger</c> entries exist; no contract period.</summary>
    LedgerOnly,
}

/// <summary>What 17B may do with the institution, per the 17A classification.</summary>
public enum DirectorLicenseTreatmentDestination
{
    /// <summary>Link the single director and preserve the dated balance once.</summary>
    LinkDirectorAndPreserveBalance,

    /// <summary>Nothing to convert; the director starts from the personal-license path.</summary>
    NoLegacyBalanceToConvert,

    /// <summary>Keep the institutional balance frozen at the institution until ownership is decided.</summary>
    PreserveInstitutionalBalancePendingOwnership,

    /// <summary>No automatic treatment; an operator resolves the recorded conflicts first.</summary>
    ManualReviewBeforeConversion,
}

/// <summary>Stable machine-readable conflict codes recorded on a classification.</summary>
public static class DirectorLicenseDiscoveryConflicts
{
    public const string DuplicateTenantRow = "duplicate-tenant-row";
    public const string DirectorObservationMissing = "director-observation-missing";
    public const string NoDirector = "no-director";
    public const string MultipleDirectors = "multiple-directors";
    public const string DirectorInMultipleInstitutions = "director-in-multiple-institutions";
    public const string DirectorIdentityUnproven = "director-identity-unproven";
    public const string InstitutionalBalanceWithoutProvenOwner = "institutional-balance-without-proven-owner";
    public const string ConflictingDates = "conflicting-dates";
    public const string MissingPeriodDates = "missing-period-dates";
    public const string LedgerPeriodMismatch = "ledger-period-mismatch";
    public const string LedgerWithoutContract = "ledger-without-contract";
}

/// <summary>Stable machine-readable note codes (preserved facts, not conflicts).</summary>
public static class DirectorLicenseDiscoveryNotes
{
    public const string DisabledDirectorPreserved = "disabled-director-preserved";
    public const string SuspendedTenantPreserved = "suspended-tenant-preserved";
}

/// <summary>
/// One director account observed in a school database (<c>public.users</c>).
/// The fingerprint is an opaque SHA-256 hex digest of the normalized email;
/// raw names and emails never enter the discovery snapshot or report.
/// </summary>
/// <param name="Fingerprint">Opaque director fingerprint, or null when the account carries no email.</param>
/// <param name="Disabled">Whether the local account is disabled (preserved, never reactivated by matching).</param>
/// <param name="LocalUserId">Local <c>users.id</c> inside that school database, when known.</param>
public sealed record DirectorLicenseLegacyDirector(
    string? Fingerprint,
    bool Disabled = false,
    long? LocalUserId = null);

/// <summary>
/// Typed legacy snapshot of one institution before director-license unit 02:
/// the registry tenant row, its institutional subscription and latest ledger
/// period, plus the director accounts observed in its school database.
/// </summary>
public sealed record DirectorLicenseLegacyInstitution
{
    /// <summary>Internal institution identity (<c>registry.tenants.tenant_id</c>).</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Stored tenant status text (<c>Active</c>, <c>Suspended</c>, ...), when read.</summary>
    public string? TenantStatus { get; init; }

    /// <summary>Stored tenant kind text, when read.</summary>
    public string? TenantKind { get; init; }

    /// <summary>Hosting cluster identifier, when read; used by callers to locate the school database.</summary>
    public string? ClusterId { get; init; }

    /// <summary>School database name, when read; used by callers to locate the school database.</summary>
    public string? DatabaseName { get; init; }

    /// <summary>Protected credential reference (never a secret), when read.</summary>
    public string? CredentialRef { get; init; }

    /// <summary>Stored subscription state text, or null when no contract row exists.</summary>
    public string? SubscriptionState { get; init; }

    /// <summary>Contract period start (inclusive), when stored.</summary>
    public DateTimeOffset? PeriodStartUtc { get; init; }

    /// <summary>Contract period end (exclusive), when stored.</summary>
    public DateTimeOffset? PeriodEndUtc { get; init; }

    /// <summary>Stored grace end, when present.</summary>
    public DateTimeOffset? GraceEndUtc { get; init; }

    /// <summary>Stored retention end, when present.</summary>
    public DateTimeOffset? RetentionEndUtc { get; init; }

    /// <summary>Period start of the latest ledger entry (highest seq), when present.</summary>
    public DateTimeOffset? LedgerLatestPeriodStartUtc { get; init; }

    /// <summary>Period end of the latest ledger entry (highest seq), when present.</summary>
    public DateTimeOffset? LedgerLatestPeriodEndUtc { get; init; }

    /// <summary>Number of ledger entries for the tenant.</summary>
    public long LedgerEntryCount { get; init; }

    /// <summary>
    /// Director accounts observed in the school database. Meaningful only when
    /// <see cref="DirectorObservationProvided"/> is true; an empty list from a
    /// registry-only read must never be read as "no director".
    /// </summary>
    public IReadOnlyList<DirectorLicenseLegacyDirector> Directors { get; init; } = [];

    /// <summary>True when <see cref="Directors"/> was actually observed for this institution.</summary>
    public bool DirectorObservationProvided { get; init; } = true;
}

/// <summary>Classification of one institution in a 17A discovery report.</summary>
public sealed record DirectorLicenseDiscoveryInstitution(
    Guid TenantId,
    string? TenantStatus,
    DirectorLicenseMatchState MatchState,
    int DirectorCount,
    int DisabledDirectorCount,
    DirectorLicenseBalanceSource BalanceSource,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Notes,
    DirectorLicenseTreatmentDestination Destination);

/// <summary>
/// Result of the 17A read-only matching simulation: one classification per
/// input institution plus a fingerprint of the exact snapshot that produced
/// it, so 17B can reject a report whose snapshot has since changed.
/// </summary>
public sealed record DirectorLicenseDiscoveryReport(
    string SnapshotFingerprint,
    IReadOnlyList<DirectorLicenseDiscoveryInstitution> Institutions)
{
    /// <summary>Number of classified institutions; must equal the input institution count.</summary>
    public int ClassifiedCount => Institutions.Count;

    /// <summary>Number of institutions classified into <paramref name="state"/>.</summary>
    public int CountByState(DirectorLicenseMatchState state) =>
        Institutions.Count(institution => institution.MatchState == state);
}
