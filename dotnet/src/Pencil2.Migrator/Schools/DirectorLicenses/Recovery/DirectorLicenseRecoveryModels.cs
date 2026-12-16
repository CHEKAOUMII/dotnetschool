namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// Kinds of evidence recorded in the independent external ledger
/// (contracts §9): the ledger lives outside the registry database, so a
/// registry restore that predates a cutoff or a purge cannot resurrect
/// access to a revoked or purged generation.
/// </summary>
public enum DirectorLicenseExternalEventKind
{
    /// <summary>
    /// A director cutoff. <see cref="DirectorLicenseExternalLedgerEntry.Generation"/>
    /// is the highest revoked access generation: sessions at or below it are dead.
    /// </summary>
    Revocation,

    /// <summary>
    /// The archive generation became eligible for purge at its deadline
    /// (cutoff + 90 days). The claim on the archive is closed from this
    /// decision on, but nothing is proven deleted yet.
    /// </summary>
    PurgeDecision,

    /// <summary>
    /// Removal of exactly this tenant generation completed and was verified
    /// absent. Only this state (or <see cref="BackupExpiryVerified"/>) may
    /// exclude a backup target.
    /// </summary>
    OperationallyDeleted,

    /// <summary>
    /// Every backup copy of this generation was verified past expiry.
    /// Carries the same exclusion weight as <see cref="OperationallyDeleted"/>.
    /// </summary>
    BackupExpiryVerified,
}

/// <summary>Stable machine-readable blocker codes shared by the ledger, gate and backup planner.</summary>
public static class DirectorLicenseRecoveryBlockers
{
    public const string ExternalLedgerUnavailable = "external-ledger-unavailable";
    public const string ExternalLedgerSequenceGap = "external-ledger-sequence-gap";
    public const string ExternalLedgerFingerprintMismatch = "external-ledger-fingerprint-mismatch";
    public const string ExternalLedgerAuthenticationFailed = "external-ledger-authentication-failed";
    public const string ExternalLedgerDuplicateEvent = "external-ledger-duplicate-event";
    public const string ExternalLedgerPurgeDeadlineMismatch = "external-ledger-purge-deadline-mismatch";
    public const string ExternalLedgerMalformedEntry = "external-ledger-malformed-entry";
    public const string ExternalLedgerSignatureMissing = "external-ledger-signature-missing";
    public const string ExternalLedgerSignatureInvalid = "external-ledger-signature-invalid";
    public const string ExternalLedgerPublicKeyMissing = "external-ledger-public-key-missing";
    public const string ExternalLedgerPublicKeyInvalid = "external-ledger-public-key-invalid";
    public const string RestoreSnapshotAheadOfLedger = "restore-snapshot-ahead-of-ledger";
    public const string RestoreGenerationPurged = "restore-generation-purged";
    public const string RestoreRevocationNotApplied = "restore-revocation-not-applied";
    public const string RestorePurgeNotApplied = "restore-purge-not-applied";
    public const string RestoreOldSessionsNotInvalidated = "restore-old-sessions-not-invalidated";
    public const string RestoreAccessGenerationDecreased = "restore-access-generation-decreased";
    public const string RestoreArchiveGenerationMissing = "restore-archive-generation-missing";
    public const string RestoreTenantNotFound = "restore-tenant-not-found";
    public const string RestoreNoTenants = "restore-no-tenants";
    public const string RestoreRegistryMissing = "restore-registry-missing";
    public const string RestoreSchoolDatabaseUnverified = "restore-school-database-unverified";
    public const string RestoreSchoolIdentityMismatch = "restore-school-identity-mismatch";
}

/// <summary>
/// One append-only entry of the external revocation/purge ledger. Carries
/// only identifiers, a generation, timestamps and integrity data - never
/// school content. <see cref="Fingerprint"/> chains the entry to its
/// predecessor; <see cref="AuthenticationTag"/> is an HMAC over the
/// fingerprint when the ledger was opened with a key.
/// </summary>
public sealed record DirectorLicenseExternalLedgerEntry
{
    /// <summary>Contiguous authenticated sequence number, starting at 1.</summary>
    public required long Seq { get; init; }

    /// <summary>Stable event identity; replaying the same event returns the original entry.</summary>
    public required Guid EventId { get; init; }

    /// <summary>What this evidence records.</summary>
    public required DirectorLicenseExternalEventKind Kind { get; init; }

    /// <summary>Institution the event belongs to.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>
    /// Generation the evidence is specific to: the revoked access
    /// generation for <see cref="DirectorLicenseExternalEventKind.Revocation"/>,
    /// the archive generation for the purge kinds.
    /// </summary>
    public required long Generation { get; init; }

    /// <summary>Explicit archive generation (<c>director.archives.generation</c>) when separated from <see cref="AccessGeneration"/>.</summary>
    public long? ArchiveGeneration { get; init; }

    /// <summary>Explicit tenant access generation (<c>registry.tenants.access_generation</c>) bound to this institution/archiving state.</summary>
    public long? AccessGeneration { get; init; }

    /// <summary>Archive identity for purge kinds; null allowed only for revocations.</summary>
    public Guid? ArchiveId { get; init; }

    /// <summary>When the decision took effect (UTC).</summary>
    public required DateTimeOffset OccurredAtUtc { get; init; }

    /// <summary>Proven cutoff for purge deadlines, when recorded.</summary>
    public DateTimeOffset? CutoffAtUtc { get; init; }

    /// <summary>Purge deadline; when present it must equal cutoff + 90 days.</summary>
    public DateTimeOffset? PurgeAtUtc { get; init; }

    /// <summary>Fingerprint of the previous entry, or the genesis value for seq 1.</summary>
    public required string PreviousFingerprint { get; init; }

    /// <summary>SHA-256 fingerprint over the canonical entry payload.</summary>
    public required string Fingerprint { get; init; }

    /// <summary>HMAC-SHA256 hex tag over the fingerprint, or empty when no key is configured.</summary>
    public string AuthenticationTag { get; init; } = string.Empty;
}

/// <summary>Payload for appending one external evidence entry (sequence and hashes are assigned by the ledger).</summary>
public sealed record DirectorLicenseExternalLedgerAppendRequest(
    Guid EventId,
    DirectorLicenseExternalEventKind Kind,
    Guid TenantId,
    long Generation,
    Guid? ArchiveId,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset? CutoffAtUtc = null,
    DateTimeOffset? PurgeAtUtc = null,
    long? ArchiveGeneration = null,
    long? AccessGeneration = null);

/// <summary>Outcome of verifying an external ledger chain.</summary>
/// <param name="IsValid">True when sequence, linkage, fingerprints and authentication all hold.</param>
/// <param name="Blockers">Stable blocker codes; empty when valid.</param>
/// <param name="LastSequence">Highest sequence present (0 for an empty, verified ledger).</param>
/// <param name="LastFingerprint">Fingerprint of the last entry, or the genesis value when empty.</param>
public sealed record DirectorLicenseExternalLedgerVerification(
    bool IsValid,
    IReadOnlyList<string> Blockers,
    long LastSequence,
    string LastFingerprint);

/// <summary>
/// One restored snapshot presented to the restore gate. The gate never
/// opens a school: it only decides whether user access may be re-enabled
/// for this snapshot in light of the external ledger.
/// </summary>
/// <param name="TenantId">Institution being restored.</param>
/// <param name="ArchiveGeneration">Archive generation contained in the snapshot.</param>
/// <param name="RestoredAccessGeneration">Access generation stored inside the restored snapshot.</param>
/// <param name="EffectiveAccessGeneration">
/// Access generation the restored system would serve with after applying
/// external barriers; must be &gt;= <paramref name="RestoredAccessGeneration"/>.
/// </param>
/// <param name="SnapshotLedgerSequence">
/// Highest external-ledger sequence the snapshot itself reflects (0 = none).
/// </param>
/// <param name="RevocationsApplied">Post-restore application of revocations after the snapshot point is proven.</param>
/// <param name="PurgeDecisionsApplied">Post-restore application of purge decisions after the snapshot point is proven.</param>
/// <param name="SessionsInvalidated">Restored sessions were invalidated; old sessions never reactivate.</param>
public sealed record DirectorLicenseRestoreCandidate(
    Guid TenantId,
    long ArchiveGeneration,
    long RestoredAccessGeneration,
    long EffectiveAccessGeneration,
    long SnapshotLedgerSequence,
    bool RevocationsApplied,
    bool PurgeDecisionsApplied,
    bool SessionsInvalidated,
    long? ReplacementAccessGeneration = null,
    Guid? ReplacedArchiveId = null);

/// <summary>Restore-gate decision. Only <see cref="AllowActivation"/> permits user access.</summary>
public enum DirectorLicenseRestoreDecision
{
    /// <summary>Verified against the external ledger; user access may be re-enabled.</summary>
    AllowActivation,

    /// <summary>Restore may be inspected in isolation only; user paths stay closed.</summary>
    IsolatedOnly,

    /// <summary>Evidence is missing or untrustworthy; nothing may be opened.</summary>
    Blocked,
}

/// <summary>Verdict of the restore gate for one candidate.</summary>
/// <param name="Decision">Gate decision.</param>
/// <param name="Blockers">Stable blocker codes explaining every refusal.</param>
public sealed record DirectorLicenseRestoreVerdict(
    DirectorLicenseRestoreDecision Decision,
    IReadOnlyList<string> Blockers)
{
    /// <summary>True only for <see cref="DirectorLicenseRestoreDecision.AllowActivation"/>.</summary>
    public bool IsUserAccessAllowed => Decision == DirectorLicenseRestoreDecision.AllowActivation;
}

/// <summary>One registry tenant row as seen by backup target discovery.</summary>
/// <param name="TenantId">Institution identity.</param>
/// <param name="DatabaseName">School database name.</param>
/// <param name="Status">Stored registry status text, whatever it is.</param>
/// <param name="AccessGeneration">Current access generation of the tenant row.</param>
/// <param name="ArchiveGeneration">Latest archive generation from <c>director.archives</c>, separated from <paramref name="AccessGeneration"/>.</param>
/// <param name="ArchiveStatus">Latest archive status from <c>director.archives</c>.</param>
public sealed record DirectorLicenseBackupTenantRow(
    Guid TenantId,
    string DatabaseName,
    string? Status,
    long AccessGeneration,
    long? ArchiveGeneration = null,
    string? ArchiveStatus = null);

/// <summary>Whether nightly backup includes one tenant row.</summary>
public enum DirectorLicenseBackupTargetDisposition
{
    /// <summary>Back up this target (the default for every row, in every status).</summary>
    Include,

    /// <summary>
    /// Skip only because the external ledger proves this exact tenant
    /// generation was operationally deleted / backup-expired.
    /// </summary>
    ExcludeProvenPurgedGeneration,
}

/// <summary>Backup plan for one tenant row.</summary>
/// <param name="Row">The discovered row.</param>
/// <param name="Disposition">Include or exclude.</param>
/// <param name="ReasonCode">Stable reason: <c>include-live-target</c> or <c>exclude-proven-purged-generation</c>.</param>
public sealed record DirectorLicenseBackupTargetPlan(
    DirectorLicenseBackupTenantRow Row,
    DirectorLicenseBackupTargetDisposition Disposition,
    string ReasonCode);

/// <summary>
/// Result of backup target planning. When <see cref="DiscoveryFailed"/> is
/// true the caller must abort the run and claim no coverage; a missing
/// live target is never silently turned into an exclusion.
/// </summary>
/// <param name="DiscoveryFailed">True when discovery cannot be trusted.</param>
/// <param name="Blockers">Stable blocker codes when discovery failed.</param>
/// <param name="Targets">Per-row plans; empty when discovery failed.</param>
public sealed record DirectorLicenseBackupCompatibilityResult(
    bool DiscoveryFailed,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<DirectorLicenseBackupTargetPlan> Targets);
