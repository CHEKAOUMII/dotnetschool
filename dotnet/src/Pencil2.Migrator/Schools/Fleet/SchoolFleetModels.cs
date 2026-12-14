namespace Pencil2.Migrator.Schools.Fleet;

/// <summary>Terminal outcome of one school (tenant database) in a fleet migration run.</summary>
public enum SchoolFleetOutcomeKind
{
    /// <summary>Pending migrations were applied in this run and the actual head was verified afterwards.</summary>
    Migrated = 0,

    /// <summary>The database already matched the expected head; nothing was applied in this run.</summary>
    AlreadyCurrent = 1,

    /// <summary>Applying or probing failed. The school is isolated until the cause is fixed and the run is resumed.</summary>
    Failed = 2,

    /// <summary>Drift, unknown history, an out-of-range schema, or an unverified restore point blocks the school.</summary>
    Blocked = 3,

    /// <summary>Not started in this run because an earlier failure or the rollback window stopped the batch. Resumable.</summary>
    Pending = 4,

    /// <summary>Dry run only: inspected and migratable, but nothing was written.</summary>
    Planned = 5,
}

/// <summary>Overall status of a fleet migration run.</summary>
public enum SchoolFleetRunStatus
{
    /// <summary>Every school completed (migrated, already current, or planned under a dry run).</summary>
    Completed = 0,

    /// <summary>The run stopped early after a failure, a block, or rollback-window exhaustion; remaining schools are pending.</summary>
    StoppedEarly = 1,

    /// <summary>All schools were attempted (continue-after-failure) but at least one failed or was blocked.</summary>
    CompletedWithFailures = 2,
}

/// <summary>One recorded step of actual progress for a school. Entries describe inspected reality, not assumptions.</summary>
public enum SchoolFleetStep
{
    /// <summary>The actual database state was inspected.</summary>
    Inspected = 0,

    /// <summary>Compatibility and drift checks passed for the inspected state.</summary>
    Verified = 1,

    /// <summary>A restorable restore point taken before this school's change was verified.</summary>
    BackupVerified = 2,

    /// <summary>A transactional read/write probe ran (detail says pre-migration or post-migration).</summary>
    Probing = 3,

    /// <summary>Migration application started for this school.</summary>
    Applying = 4,

    /// <summary>The database was re-inspected after application; the recorded head is the actual head.</summary>
    AppliedActual = 5,

    /// <summary>The school reached its terminal completed state in this run.</summary>
    Completed = 6,

    /// <summary>The school failed in this run.</summary>
    Failed = 7,

    /// <summary>The school was blocked before any migration was attempted (or after detecting post-apply drift).</summary>
    Blocked = 8,

    /// <summary>The school was already at the expected head, so application was skipped.</summary>
    SkippedAlreadyCurrent = 9,

    /// <summary>The school was not started in this run.</summary>
    NotStarted = 10,
}

/// <summary>Stable machine codes for fleet failures and blocks. Safe to log; they never carry connection data.</summary>
public static class SchoolFleetFailureCodes
{
    /// <summary>The catalog does not match the objects its applied migrations require.</summary>
    public const string Drift = "schema-drift";

    /// <summary>History contains a migration this build does not know.</summary>
    public const string UnknownHistory = "unknown-history";

    /// <summary>History skips an expected migration (applied set is not a prefix of the known list).</summary>
    public const string HistoryNotPrefix = "history-not-prefix";

    /// <summary>The actual schema is outside the tested serving range of this build.</summary>
    public const string OutsideCompatibilityRange = "outside-compatibility-range";

    /// <summary>No verified restore point exists for this school before its schema change.</summary>
    public const string BackupNotVerified = "backup-not-verified";

    /// <summary>Applying migrations failed; earlier steps of this school may still have committed.</summary>
    public const string ApplyFailed = "apply-failed";

    /// <summary>The post-change (or pre-change) read/write probe failed.</summary>
    public const string ProbeFailed = "probe-failed";

    /// <summary>Inspecting the actual database state failed.</summary>
    public const string InspectionFailed = "inspection-failed";

    /// <summary>Not enough of the maintenance window remains to start another school and still roll back.</summary>
    public const string RollbackWindowExhausted = "rollback-window-exhausted";

    /// <summary>Recording progress failed. The runner surfaces store errors instead of proceeding unaudited.</summary>
    public const string ProgressStoreFailed = "progress-store-failed";
}

/// <summary>
/// One school database targeted by a fleet run. <see cref="TenantId"/> is the stable platform identity (spec §1.1);
/// the connection string stays inside the migrator and is never copied into results or progress entries.
/// </summary>
public sealed record SchoolFleetTarget(
    Guid TenantId,
    string ClusterId,
    string DatabaseName,
    string ConnectionString)
{
    public override string ToString() => $"SchoolFleetTarget({TenantId:N})";
}

/// <summary>
/// Actual inspected state of one school database. <see cref="DriftProblems"/> holds sanitized descriptions of
/// catalog/history mismatches; it is empty when the database matches what its applied migrations require.
/// </summary>
public sealed record SchoolFleetSchoolState(
    Guid TenantId,
    IReadOnlyList<string> AppliedMigrationIds,
    string? ActualHeadMigrationId,
    int PresentMigrationTableCount,
    IReadOnlyList<string> DriftProblems)
{
    /// <summary>
    /// Machine code when the migration history itself was refused (unknown, non-prefix, or unrecognized
    /// populated schema), kept distinct from catalog drift so an unknown newer version is never misreported
    /// as drift. Null when the history forms a known prefix.
    /// </summary>
    public string? HistoryRefusalCode { get; init; }
}

/// <summary>Outcome of applying migrations to one school. Error texts are sanitized (no connection data).</summary>
public sealed record SchoolFleetApplyOutcome(
    bool Succeeded,
    IReadOnlyList<string> AppliedThisRunMigrationIds,
    IReadOnlyList<string> Errors);

/// <summary>Outcome of a transactional read/write probe. A successful probe commits nothing.</summary>
public sealed record SchoolFleetProbeResult(
    bool Succeeded,
    IReadOnlyList<string> Errors);

/// <summary>Result of verifying that a restorable point exists for one school before its schema change (§3.3 step 4).</summary>
public sealed record SchoolFleetRestorePointResult(
    bool Verified,
    string? RestorePointId,
    string? ErrorCode);

/// <summary>
/// Per-school schema operations used by the fleet runner. Implementations inspect reality before and after applying,
/// so resume always continues from the actual database state rather than from recorded assumptions (§3.2, §3.3).
/// </summary>
public interface ISchoolFleetMigrator
{
    /// <summary>Reads the actual applied migrations, head, and drift of one school database.</summary>
    Task<SchoolFleetSchoolState> InspectAsync(SchoolFleetTarget target, CancellationToken ct = default);

    /// <summary>Applies every pending migration for one school database. Must not create or drop databases.</summary>
    Task<SchoolFleetApplyOutcome> ApplyAsync(SchoolFleetTarget target, CancellationToken ct = default);

    /// <summary>
    /// Proves the schema serves reads and writes with a rolled-back transaction-sized sample.
    /// Used for the Expand–Contract window in which both the old and the expanded schema must work (§3.3 step 3).
    /// </summary>
    Task<SchoolFleetProbeResult> ProbeReadWriteAsync(SchoolFleetTarget target, CancellationToken ct = default);
}

/// <summary>Verifies a restorable point for one school before the fleet runner changes its schema.</summary>
public interface ISchoolFleetRestorePointVerifier
{
    /// <summary>
    /// Returns an opaque, non-secret restore point identifier on success.
    /// Implementations must not return connection strings or credentials.
    /// </summary>
    Task<SchoolFleetRestorePointResult> VerifyAsync(SchoolFleetTarget target, CancellationToken ct = default);
}

/// <summary>
/// One actual-progress record. The runner emits these as steps complete and forwards them to this store;
/// a store failure aborts the run instead of letting progress go unrecorded.
/// </summary>
public sealed record SchoolFleetProgressEntry(
    Guid RunId,
    Guid TenantId,
    int BatchIndex,
    SchoolFleetStep Step,
    string? ActualHeadMigrationId,
    string? FailureCode,
    string? Detail,
    DateTimeOffset RecordedAtUtc);

/// <summary>Append-only sink for <see cref="SchoolFleetProgressEntry"/> records (run registry, audit channel, or tests).</summary>
public interface ISchoolFleetProgressStore
{
    /// <summary>Records one entry. Implementations should throw on failure; the runner does not swallow store errors.</summary>
    Task RecordAsync(SchoolFleetProgressEntry entry, CancellationToken ct = default);
}

/// <summary>Thread-safe in-memory progress store for tests and as a starting point for wiring.</summary>
public sealed class SchoolFleetInMemoryProgressStore : ISchoolFleetProgressStore
{
    private readonly object _gate = new();
    private readonly List<SchoolFleetProgressEntry> _entries = [];

    /// <summary>Snapshot of every recorded entry, in recording order.</summary>
    public IReadOnlyList<SchoolFleetProgressEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public Task RecordAsync(SchoolFleetProgressEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _entries.Add(entry);
        }

        return Task.CompletedTask;
    }
}

/// <summary>Options for one fleet migration run (spec §3.3).</summary>
/// <param name="RunId">
/// Correlates progress across a run and its resumes. Pass the same identifier when resuming; empty generates a new one.
/// </param>
/// <param name="Targets">School databases in migration order. Each tenant and each (cluster, database) destination must be unique.</param>
/// <param name="Compatibility">Known migration order and the oldest schema this build is tested to serve.</param>
/// <param name="BatchSize">Schools per batch after the optional single-school pilot batch.</param>
/// <param name="PilotFirst">Runs the first school alone before the remaining batches (§3.3 step 4).</param>
/// <param name="DryRun">Inspects and plans only; applies nothing and runs no write probe.</param>
/// <param name="RollbackDeadlineUtc">
/// End of the approved maintenance window. No new school starts when the remaining time no longer covers
/// <paramref name="RollbackReserve"/>, so a rollback decision stays executable (§3.3 steps 1 and 6, O09).
/// </param>
/// <param name="RollbackReserve">
/// Time that must remain for the rollback decision. Supplied by the caller from the approved window (D03);
/// this type does not invent a value. Zero still stops at the deadline itself.
/// </param>
/// <param name="RequireRestorePointVerification">When true (default), a school is blocked unless a restore point verifies first.</param>
/// <param name="ContinueAfterFailure">
/// When false (default), a failed or blocked school stops the run: no new batch starts and the rest stay pending (§3.3 step 6).
/// </param>
/// <param name="AllowMigrationFromBelowServingRange">
/// Allows applying to a school older than the tested serving range. Default false: such a destination is blocked for an operator decision.
/// </param>
/// <param name="Migrator">Per-school operations. Null uses <see cref="PostgresSchoolFleetMigrator"/>.</param>
/// <param name="RestorePointVerifier">Restore-point check. Required when <paramref name="RequireRestorePointVerification"/> is true.</param>
/// <param name="ProgressStore">Progress sink. Null keeps progress only in the returned result.</param>
/// <param name="Clock">Injectable clock for deadlines and timestamps. Null uses the system clock.</param>
public sealed record SchoolFleetRunOptions(
    Guid RunId,
    IReadOnlyList<SchoolFleetTarget> Targets,
    SchoolFleetCompatibilityPolicy Compatibility,
    int BatchSize = 10,
    bool PilotFirst = true,
    bool DryRun = false,
    DateTimeOffset? RollbackDeadlineUtc = null,
    TimeSpan RollbackReserve = default,
    bool RequireRestorePointVerification = true,
    bool ContinueAfterFailure = false,
    bool AllowMigrationFromBelowServingRange = false,
    ISchoolFleetMigrator? Migrator = null,
    ISchoolFleetRestorePointVerifier? RestorePointVerifier = null,
    ISchoolFleetProgressStore? ProgressStore = null,
    TimeProvider? Clock = null)
{
    internal TimeProvider EffectiveClock => Clock ?? TimeProvider.System;

    /// <summary>Validates this option set. Throws <see cref="ArgumentException"/> (or a subclass) on any inconsistency.</summary>
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Targets);
        ArgumentNullException.ThrowIfNull(Compatibility);
        Compatibility.Validate();

        if (Targets.Count == 0)
        {
            throw new ArgumentException("A fleet run requires at least one target school.", nameof(Targets));
        }

        if (BatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchSize), BatchSize, "Batch size must be a positive integer.");
        }

        if (RollbackReserve < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(RollbackReserve), RollbackReserve, "Rollback reserve cannot be negative.");
        }

        HashSet<Guid> tenants = [];
        HashSet<string> destinations = new(StringComparer.OrdinalIgnoreCase);
        foreach (SchoolFleetTarget target in Targets)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (target.TenantId == Guid.Empty)
            {
                throw new ArgumentException("A fleet target requires a non-empty tenant identifier.", nameof(Targets));
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(target.ClusterId);
            ArgumentException.ThrowIfNullOrWhiteSpace(target.DatabaseName);
            ArgumentException.ThrowIfNullOrWhiteSpace(target.ConnectionString);

            if (!tenants.Add(target.TenantId))
            {
                throw new ArgumentException("The same tenant appears twice in one fleet run.", nameof(Targets));
            }

            string destination = target.ClusterId + "|" + target.DatabaseName;
            if (!destinations.Add(destination))
            {
                throw new ArgumentException(
                    "Two tenants would migrate the same destination database; one database can belong to one school.",
                    nameof(Targets));
            }
        }
    }
}

/// <summary>Per-school result of a fleet run. Heads are the actual inspected heads before and after this run.</summary>
public sealed record SchoolFleetSchoolResult(
    Guid TenantId,
    string ClusterId,
    string DatabaseName,
    int BatchIndex,
    SchoolFleetOutcomeKind Outcome,
    string? ActualHeadBefore,
    string? ActualHeadAfter,
    IReadOnlyList<string> AppliedThisRunMigrationIds,
    string? FailureCode,
    IReadOnlyList<string> Errors);

/// <summary>Result of one fleet run, including every progress entry emitted during it.</summary>
public sealed record SchoolFleetRunResult(
    Guid RunId,
    bool Succeeded,
    bool WasDryRun,
    SchoolFleetRunStatus Status,
    IReadOnlyList<SchoolFleetSchoolResult> Schools,
    IReadOnlyList<SchoolFleetProgressEntry> Progress,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string? StopReasonCode);
