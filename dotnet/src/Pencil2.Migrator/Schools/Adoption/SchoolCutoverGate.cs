namespace Pencil2.Migrator.Schools.Adoption;

/// <summary>
/// One missing or unsafe piece of cutover evidence (spec §4.1–§4.3). A decision
/// carries every blocker that applies, so a reviewer sees all gaps at once
/// instead of fixing them one run at a time.
/// </summary>
public enum SchoolCutoverBlocker
{
    /// <summary>No active Directeur exists (§4.1).</summary>
    ActiveDirecteurMissing = 0,

    /// <summary>The school login code was not made available to authorized users (§4.1).</summary>
    LoginCodeNotAvailableToAuthorizedUsers = 1,

    /// <summary>No office was inventoried, so "all offices" cannot be shown (§4.1, §4.2 step 1).</summary>
    OfficeInventoryMissing = 2,

    /// <summary>At least one office has no compatible client prepared before the minimum version is enforced (§4.1).</summary>
    OfficesWithoutCompatibleClient = 3,

    /// <summary>Import operations are still open (§4.1).</summary>
    OpenImportOperationsRemain = 4,

    /// <summary>Open imports were not completed or cancelled by explicit agreement before writes stopped (§4.1).</summary>
    ImportDispositionNotRecorded = 5,

    /// <summary>The legacy InstitutionId / draft settings were not matched to the permanent tenant id (§4.1).</summary>
    LegacyInstitutionIdentityNotMatched = 6,

    /// <summary>Restoring a draft created before the cutover was not verified (§4.1, T14).</summary>
    PreCutoverDraftRestoreNotVerified = 7,

    /// <summary>No recorded time at which writes were stopped (§4.2 step 1).</summary>
    WritesNotStopped = 8,

    /// <summary>In-flight requests were not drained after writes stopped (§4.2 step 1).</summary>
    InFlightRequestsNotDrained = 9,

    /// <summary>The completion time of the last finished operation was not recorded (§4.2 step 1).</summary>
    LastCompletedWriteNotRecorded = 10,

    /// <summary>The state of background tasks was not recorded (§4.2 step 1).</summary>
    BackgroundTaskStatesNotRecorded = 11,

    /// <summary>No fingerprint of the database identity and schema was recorded (§4.1, §4.2 step 2).</summary>
    ComparisonFingerprintNotRecorded = 12,

    /// <summary>Baseline counts (users by role, students, teachers, sections, grades, absences per year and cycle) were not recorded (§4.1).</summary>
    BaselineCountsNotRecorded = 13,

    /// <summary>The adopt preview did not confirm that the target is the current school database itself (§4.2 step 3).</summary>
    AdoptTargetNotConfirmed = 14,

    /// <summary>Comparison differences remain that nobody explained (§4.2 step 6, §4.3).</summary>
    UnexplainedComparisonDifferences = 15,

    /// <summary>No decision owner for opening or stopping writes was appointed (§4.1, D03).</summary>
    DecisionOwnerMissing = 16,

    /// <summary>Rollback was not rehearsed in practice (§4.1).</summary>
    RollbackNotRehearsed = 17,

    /// <summary>The rehearsed rollback duration was not recorded (§4.1).</summary>
    RollbackTimingNotRecorded = 18,

    /// <summary>The last point at which rollback is possible without losing new writes was not determined (§4.1).</summary>
    LastSafeRollbackPointNotRecorded = 19,

    /// <summary>No rollback window end was recorded before the window (§0.2, D03).</summary>
    RollbackWindowNotRecorded = 20,

    /// <summary>The rollback no longer fits inside the remaining window (§0.2, §3.3 step 1).</summary>
    RollbackWindowExhausted = 21,

    /// <summary>Evidence counts are negative or internally inconsistent; they are never repaired by guessing.</summary>
    InvalidEvidenceCounts = 22,

    /// <summary>The rollback destination was not verified (§4.3).</summary>
    RollbackDestinationNotVerified = 23,

    /// <summary>No compatible previous server/client pair is available for the rollback (§4.3, D04).</summary>
    PreviousPairUnavailable = 24,

    /// <summary>Old sessions were not invalidated before reverting the pair (§4.3).</summary>
    OldSessionsNotInvalidated = 25,

    /// <summary>The schema needs a restore, but no rehearsal-verified backup exists (§4.3).</summary>
    VerifiedBackupRequiredForSchemaRestore = 26,

    /// <summary>Affected writes were not stopped after writes had been opened (§4.3).</summary>
    AffectedWritesNotStopped = 27,

    /// <summary>The post-cutover state was not preserved (§4.3).</summary>
    PostCutoverStateNotPreserved = 28,

    /// <summary>Operations since the cutover point were not confined and inventoried (§4.3).</summary>
    PostCutoverOperationsNotInventoried = 29,

    /// <summary>No reconciliation plan exists for rolling back after writes opened (§4.3).</summary>
    ReconciliationPlanNotRecorded = 30,

    /// <summary>Unrecovered new writes exist without a recorded loss (§4.3).</summary>
    DocumentedLossNotRecorded = 31,

    /// <summary>The documented loss was not approved by the appointed decision owner (§4.3, D03).</summary>
    LossApprovalByDecisionOwnerMissing = 32,

    /// <summary>More than one tenant is active, so reverting to a single-destination server is forbidden (§4.3).</summary>
    LegacySingleSchoolRollbackForbidden = 33,
    SafeRollbackPointPassed = 34,
    BackupRestoreNotVerified = 35,
    FutureWriteTimestamp = 36,
}

/// <summary>
/// Evidence recorded by a cutover rehearsal on an isolated environment (batch 12,
/// spec §4.1; the window order itself is §4.2). Every property defaults to the
/// missing value, so an empty instance blocks everything: the gate assumes no
/// approval, no preparation and no measurement that nobody recorded. The gate
/// only judges this evidence; producing it (counts, fingerprints, timings)
/// stays with the rehearsal report.
/// </summary>
public sealed record SchoolCutoverEvidence
{
    /// <summary>Number of active Directeur accounts (§4.1). Zero blocks.</summary>
    public int ActiveDirecteurCount { get; init; }

    /// <summary>The school login code was made available to authorized users (§4.1).</summary>
    public bool LoginCodeAvailableToAuthorizedUsers { get; init; }

    /// <summary>Offices that must receive the compatible client (§4.1, §4.2 step 1).</summary>
    public int OfficeCount { get; init; }

    /// <summary>Offices with a compatible client already prepared (§4.1).</summary>
    public int OfficesWithCompatibleClientPrepared { get; init; }

    /// <summary>Import operations still open at write-stop time (§4.1).</summary>
    public int OpenImportCount { get; init; }

    /// <summary>Open imports were completed or cancelled by explicit agreement (§4.1).</summary>
    public bool OpenImportsResolvedByExplicitAgreement { get; init; }

    /// <summary>Legacy InstitutionId and old draft settings match the permanent tenant id (§4.1).</summary>
    public bool LegacyInstitutionIdMatchesPermanentId { get; init; }

    /// <summary>A draft created before the cutover was restored and documented after matching (§4.1, T14).</summary>
    public bool PreCutoverDraftRestoreVerified { get; init; }

    /// <summary>When writes were stopped (§4.2 step 1); null blocks.</summary>
    public DateTimeOffset? WritesStoppedAtUtc { get; init; }

    /// <summary>Completion time of the last finished operation (§4.2 step 1); null blocks.</summary>
    public DateTimeOffset? LastCompletedWriteAtUtc { get; init; }

    /// <summary>In-flight requests drained after the stop (§4.2 step 1).</summary>
    public bool InFlightRequestsDrained { get; init; }

    /// <summary>Background task states recorded at the stop (§4.2 step 1).</summary>
    public bool BackgroundTaskStatesRecorded { get; init; }

    /// <summary>Fingerprint of database identity and schema recorded (§4.1).</summary>
    public bool ComparisonFingerprintRecorded { get; init; }

    /// <summary>Baseline counts per role, year and cycle recorded (§4.1).</summary>
    public bool BaselineCountsRecorded { get; init; }

    /// <summary>The adopt preview confirmed the target is the current school database (§4.2 step 3).</summary>
    public bool AdoptPreviewTargetConfirmed { get; init; }

    /// <summary>Total comparison differences found (§4.2 step 6).</summary>
    public int ComparisonDifferenceCount { get; init; }

    /// <summary>Differences with a recorded explanation; must not exceed <see cref="ComparisonDifferenceCount"/>.</summary>
    public int ExplainedComparisonDifferenceCount { get; init; }

    /// <summary>An encrypted backup whose restore passed verification (§4.2 step 2, §4.3).</summary>
    public bool BackupRestoreVerified { get; init; }

    /// <summary>
    /// Appointed owner of the decision to stop or open writes (§4.1, D03), as a
    /// stable identifier. Null or whitespace blocks; the gate never invents one.
    /// </summary>
    public string? DecisionOwnerId { get; init; }

    /// <summary>Rollback was executed in practice during the rehearsal (§4.1).</summary>
    public bool RollbackRehearsed { get; init; }

    /// <summary>Measured rehearsal rollback duration (§4.1). Zero or negative blocks.</summary>
    public TimeSpan RollbackDuration { get; init; }

    /// <summary>Last point where rollback still loses no new write (§4.1); null blocks.</summary>
    public DateTimeOffset? LastSafeRollbackPointUtc { get; init; }

    /// <summary>
    /// End of the approved maintenance window, rollback time included (§0.2, D03).
    /// The rollback budget must be fixed before the window starts.
    /// </summary>
    public DateTimeOffset? RollbackWindowEndsAtUtc { get; init; }
}

/// <summary>
/// Rehearsal readiness verdict (spec §4.1). Ready means the rehearsal evidence
/// package is complete on its (synthetic) data — never more than that.
/// Production approval (D01–D08) is an external human decision this gate does
/// not hold, assume or grant.
/// </summary>
/// <param name="IsReady">True only when <paramref name="Blockers"/> is empty.</param>
/// <param name="Blockers">Every missing or unsafe evidence item, in check order.</param>
public sealed record SchoolRehearsalDecision(
    bool IsReady,
    IReadOnlyList<SchoolCutoverBlocker> Blockers)
{
    /// <summary>
    /// Always false by construction: a passed rehearsal is evidence for a human
    /// decision, not a production authorization (wave-1 decision, D01–D08 open).
    /// </summary>
    public bool AuthorizesProductionCutover { get; }
}

/// <summary>How a permitted rollback may be executed (§4.3).</summary>
public enum SchoolRollbackRoute
{
    /// <summary>No rollback is permitted; the blockers say why.</summary>
    None = 0,

    /// <summary>Before writes opened: restore the previous compatible pair (§4.3 first bullet).</summary>
    PreviousPairBeforeWrites = 1,

    /// <summary>After writes opened: roll back only with reconciliation and recovery of new operations (§4.3 second bullet).</summary>
    OlderPairWithReconciliation = 2,
}

/// <summary>
/// Verdict for one proposed rollback (§4.3): which evidence blocks it, or the
/// single route it may take.
/// </summary>
/// <param name="IsRollbackAllowed">True only when <paramref name="Blockers"/> is empty.</param>
/// <param name="Route">The permitted route, or <see cref="SchoolRollbackRoute.None"/> when blocked.</param>
/// <param name="Blockers">Every missing precondition, in check order.</param>
public sealed record SchoolRollbackDecision(
    bool IsRollbackAllowed,
    SchoolRollbackRoute Route,
    IReadOnlyList<SchoolCutoverBlocker> Blockers);

/// <summary>
/// Facts about the specific rollback being proposed now (§4.3). Defaults are
/// the unsafe values, so a partially filled request blocks instead of passing.
/// </summary>
public sealed record SchoolRollbackRequest
{
    /// <summary>General writing has already been opened on the new pair.</summary>
    public bool WritesOpened { get; init; }

    /// <summary>The destination was verified before reverting (§4.3).</summary>
    public bool DestinationVerified { get; init; }

    /// <summary>A compatible previous server/client pair is available (§4.3, D04).</summary>
    public bool PreviousServerClientPairAvailable { get; init; }

    /// <summary>Old sessions were invalidated (§4.3, before-writes route).</summary>
    public bool OldSessionsInvalidated { get; init; }

    /// <summary>The rollback needs a schema restore, so only a rehearsal-verified backup may be used (§4.3).</summary>
    public bool SchemaRestoreRequired { get; init; }

    /// <summary>Affected writes were stopped (§4.3, after-writes route).</summary>
    public bool AffectedWritesStopped { get; init; }

    /// <summary>The post-cutover state is preserved before any revert (§4.3).</summary>
    public bool PostCutoverStatePreserved { get; init; }

    /// <summary>Operations since the cutover point are confined and inventoried (§4.3).</summary>
    public bool PostCutoverOperationsInventoried { get; init; }

    /// <summary>A reconciliation plan for the revert is recorded (§4.3).</summary>
    public bool ReconciliationPlanRecorded { get; init; }

    /// <summary>Writes accepted since the cutover opened.</summary>
    public int NewWritesSinceCutover { get; init; }

    /// <summary>Of those, the writes already recovered by the plan; must not exceed the total.</summary>
    public int NewWritesRecovered { get; init; }

    /// <summary>The loss of the unrecovered remainder is documented (§4.3).</summary>
    public bool DocumentedLossRecorded { get; init; }

    /// <summary>
    /// Identifier of whoever approved the documented loss. It counts only when
    /// it matches the appointed decision owner in the evidence (§4.3, D03).
    /// </summary>
    public string? LossApproverId { get; init; }

    /// <summary>Tenants currently active; more than one forbids a legacy single-destination pair (§4.3).</summary>
    public int ActiveTenantCount { get; init; }

    /// <summary>
    /// The rollback target routes every client to a single school database.
    /// Forbidden once a second tenant is active (§4.3, D04 for the trial).
    /// </summary>
    public bool TargetsSingleDestinationLegacyPair { get; init; }
}

/// <summary>
/// Pure cutover gate for the adoption rehearsal (spec §4.1–§4.3, batch 12).
/// It consumes recorded evidence and the current instant, and decides two
/// questions without touching a database, a file or the clock: is the
/// rehearsal evidence package complete, and is a proposed rollback safe right
/// now. Missing evidence always blocks; nothing is defaulted, guessed or
/// treated as approved.
/// </summary>
public static class SchoolCutoverGate
{
    /// <summary>
    /// Judges rehearsal completeness against §4.1 (and the recorded window
    /// steps of §4.2): active Directeur and login code, every office prepared,
    /// imports resolved by agreement, draft identity matched and restore
    /// verified, writes stopped and drained with last-write and task records,
    /// comparison fingerprint/baseline with no unexplained difference, adopt
    /// target confirmed, a named decision owner, and a rehearsed, timed
    /// rollback with a last safe point inside a recorded window.
    /// </summary>
    /// <param name="evidence">Recorded rehearsal evidence; empty means everything is missing.</param>
    /// <param name="nowUtc">Evaluation instant, supplied by the caller so the gate stays pure.</param>
    public static SchoolRehearsalDecision EvaluateRehearsalReadiness(
        SchoolCutoverEvidence evidence,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        List<SchoolCutoverBlocker> blockers = [];
        bool invalidCounts = false;

        void AddInvalidCounts()
        {
            if (!invalidCounts)
            {
                invalidCounts = true;
                blockers.Add(SchoolCutoverBlocker.InvalidEvidenceCounts);
            }
        }

        // §4.1: an active Directeur exists, the login code reached authorized
        // users, and every office holds a compatible client before the minimum
        // client version is enforced.
        if (evidence.ActiveDirecteurCount < 0)
        {
            AddInvalidCounts();
        }
        else if (evidence.ActiveDirecteurCount == 0)
        {
            blockers.Add(SchoolCutoverBlocker.ActiveDirecteurMissing);
        }

        if (!evidence.LoginCodeAvailableToAuthorizedUsers)
        {
            blockers.Add(SchoolCutoverBlocker.LoginCodeNotAvailableToAuthorizedUsers);
        }

        if (evidence.OfficeCount < 0
            || evidence.OfficesWithCompatibleClientPrepared < 0
            || evidence.OfficesWithCompatibleClientPrepared > evidence.OfficeCount)
        {
            AddInvalidCounts();
        }
        else if (evidence.OfficeCount == 0)
        {
            blockers.Add(SchoolCutoverBlocker.OfficeInventoryMissing);
        }
        else if (evidence.OfficesWithCompatibleClientPrepared < evidence.OfficeCount)
        {
            blockers.Add(SchoolCutoverBlocker.OfficesWithoutCompatibleClient);
        }

        // §4.1: open imports are completed or cancelled by explicit agreement
        // before writes are stopped; identity and drafts survive the adoption.
        if (evidence.OpenImportCount < 0)
        {
            AddInvalidCounts();
        }
        else if (evidence.OpenImportCount > 0)
        {
            blockers.Add(SchoolCutoverBlocker.OpenImportOperationsRemain);
        }

        if (!evidence.OpenImportsResolvedByExplicitAgreement)
        {
            blockers.Add(SchoolCutoverBlocker.ImportDispositionNotRecorded);
        }

        if (!evidence.LegacyInstitutionIdMatchesPermanentId)
        {
            blockers.Add(SchoolCutoverBlocker.LegacyInstitutionIdentityNotMatched);
        }

        if (!evidence.PreCutoverDraftRestoreVerified)
        {
            blockers.Add(SchoolCutoverBlocker.PreCutoverDraftRestoreNotVerified);
        }

        // §4.2 step 1: notify offices, finish operations, stop writes and
        // drain requests, recording the last completed operation and task state.
        if (evidence.WritesStoppedAtUtc is null)
        {
            blockers.Add(SchoolCutoverBlocker.WritesNotStopped);
        }

        if (!evidence.InFlightRequestsDrained)
        {
            blockers.Add(SchoolCutoverBlocker.InFlightRequestsNotDrained);
        }

        if (evidence.LastCompletedWriteAtUtc is null)
        {
            blockers.Add(SchoolCutoverBlocker.LastCompletedWriteNotRecorded);
        }

        if (!evidence.BackgroundTaskStatesRecorded)
        {
            blockers.Add(SchoolCutoverBlocker.BackgroundTaskStatesNotRecorded);
        }

        // §4.1/§4.2 steps 2–3 and 6: fingerprint, baseline counts, confirmed
        // adopt target, and no unexplained comparison difference.
        if (!evidence.ComparisonFingerprintRecorded)
        {
            blockers.Add(SchoolCutoverBlocker.ComparisonFingerprintNotRecorded);
        }

        if (!evidence.BaselineCountsRecorded)
        {
            blockers.Add(SchoolCutoverBlocker.BaselineCountsNotRecorded);
        }

        if (!evidence.AdoptPreviewTargetConfirmed)
        {
            blockers.Add(SchoolCutoverBlocker.AdoptTargetNotConfirmed);
        }

        if (evidence.ComparisonDifferenceCount < 0
            || evidence.ExplainedComparisonDifferenceCount < 0
            || evidence.ExplainedComparisonDifferenceCount > evidence.ComparisonDifferenceCount)
        {
            AddInvalidCounts();
        }
        else if (evidence.ExplainedComparisonDifferenceCount < evidence.ComparisonDifferenceCount)
        {
            blockers.Add(SchoolCutoverBlocker.UnexplainedComparisonDifferences);
        }

        // §4.1: the owner of the open/stop decision is appointed by name.
        if (string.IsNullOrWhiteSpace(evidence.DecisionOwnerId))
        {
            blockers.Add(SchoolCutoverBlocker.DecisionOwnerMissing);
        }

        // §4.1: rollback rehearsed in practice and timed, its last safe point
        // determined, and its budget fixed before the window starts (§0.2, D03).
        if (!evidence.RollbackRehearsed)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackNotRehearsed);
        }

        if (evidence.RollbackDuration <= TimeSpan.Zero)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackTimingNotRecorded);
        }

        if (evidence.LastSafeRollbackPointUtc is null)
        {
            blockers.Add(SchoolCutoverBlocker.LastSafeRollbackPointNotRecorded);
        }

        if (evidence.RollbackWindowEndsAtUtc is null)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackWindowNotRecorded);
        }
        else if (evidence.RollbackWindowEndsAtUtc.Value <= nowUtc
            || evidence.RollbackWindowEndsAtUtc.Value - nowUtc < evidence.RollbackDuration)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackWindowExhausted);
        }

        if (evidence.LastSafeRollbackPointUtc < nowUtc)
        {
            blockers.Add(SchoolCutoverBlocker.SafeRollbackPointPassed);
        }

        if (!evidence.BackupRestoreVerified)
        {
            blockers.Add(SchoolCutoverBlocker.BackupRestoreNotVerified);
        }

        if (evidence.WritesStoppedAtUtc > nowUtc || evidence.LastCompletedWriteAtUtc > nowUtc)
        {
            blockers.Add(SchoolCutoverBlocker.FutureWriteTimestamp);
        }

        return new SchoolRehearsalDecision(
            IsReady: blockers.Count == 0,
            Blockers: blockers);
    }

    /// <summary>
    /// Judges one proposed rollback against §4.3 at <paramref name="nowUtc"/>.
    /// Before writes opened, the previous compatible pair may be restored once
    /// the destination is verified and old sessions are invalidated. After
    /// writes opened, that shortcut is unsafe: affected writes must be stopped,
    /// the new state preserved and its operations inventoried, a reconciliation
    /// plan must exist, every new write must be recovered — or the remaining
    /// documented loss approved by the appointed decision owner. In both cases
    /// the rehearsed rollback must still fit inside the recorded window, and a
    /// legacy single-destination pair is forbidden once more than one tenant
    /// is active.
    /// </summary>
    /// <param name="evidence">Recorded evidence carrying owner, rehearsal timing and window.</param>
    /// <param name="request">Facts about this specific rollback proposal.</param>
    /// <param name="nowUtc">Evaluation instant, supplied by the caller so the gate stays pure.</param>
    public static SchoolRollbackDecision EvaluateRollbackSafety(
        SchoolCutoverEvidence evidence,
        SchoolRollbackRequest request,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(request);
        List<SchoolCutoverBlocker> blockers = [];
        bool invalidCounts = false;

        void AddInvalidCounts()
        {
            if (!invalidCounts)
            {
                invalidCounts = true;
                blockers.Add(SchoolCutoverBlocker.InvalidEvidenceCounts);
            }
        }

        string? owner = string.IsNullOrWhiteSpace(evidence.DecisionOwnerId)
            ? null
            : evidence.DecisionOwnerId.Trim();

        // Core prerequisites of any rollback: a named owner who can order the
        // stop, a rollback that was rehearsed and timed, and enough window
        // left to actually execute it (§4.1, §0.2, §3.3 step 1).
        if (owner is null)
        {
            blockers.Add(SchoolCutoverBlocker.DecisionOwnerMissing);
        }

        if (!evidence.RollbackRehearsed)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackNotRehearsed);
        }

        if (evidence.RollbackDuration <= TimeSpan.Zero)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackTimingNotRecorded);
        }

        if (evidence.RollbackWindowEndsAtUtc is null)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackWindowNotRecorded);
        }
        else if (evidence.RollbackDuration > TimeSpan.Zero
            && evidence.RollbackWindowEndsAtUtc.Value - nowUtc < evidence.RollbackDuration)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackWindowExhausted);
        }

        // §4.3 (both routes): verified destination, compatible previous pair,
        // and a rehearsal-verified backup when the schema itself must be restored.
        if (!request.DestinationVerified)
        {
            blockers.Add(SchoolCutoverBlocker.RollbackDestinationNotVerified);
        }

        if (!request.PreviousServerClientPairAvailable)
        {
            blockers.Add(SchoolCutoverBlocker.PreviousPairUnavailable);
        }

        if (request.SchemaRestoreRequired && !evidence.BackupRestoreVerified)
        {
            blockers.Add(SchoolCutoverBlocker.VerifiedBackupRequiredForSchemaRestore);
        }

        if (request.ActiveTenantCount < 1)
        {
            AddInvalidCounts();
        }
        else if (request.ActiveTenantCount > 1 && request.TargetsSingleDestinationLegacyPair)
        {
            blockers.Add(SchoolCutoverBlocker.LegacySingleSchoolRollbackForbidden);
        }

        SchoolRollbackRoute candidateRoute;
        if (!request.WritesOpened)
        {
            // §4.3 first bullet: reverting is safe only with the destination
            // verified (checked above) and the old sessions invalidated.
            candidateRoute = SchoolRollbackRoute.PreviousPairBeforeWrites;
            if (request.NewWritesSinceCutover != 0 || request.NewWritesRecovered != 0)
            {
                AddInvalidCounts();
            }

            if (evidence.LastSafeRollbackPointUtc is null)
            {
                blockers.Add(SchoolCutoverBlocker.LastSafeRollbackPointNotRecorded);
            }
            else if (evidence.LastSafeRollbackPointUtc < nowUtc)
            {
                blockers.Add(SchoolCutoverBlocker.SafeRollbackPointPassed);
            }

            if (!request.OldSessionsInvalidated)
            {
                blockers.Add(SchoolCutoverBlocker.OldSessionsNotInvalidated);
            }
        }
        else
        {
            // §4.3 second bullet: after opening writes, an older pair may be
            // restored only under a reconciliation plan that recovers the new
            // operations, with any remaining documented loss approved by the
            // decision owner. Anything less is blocked, never executed.
            candidateRoute = SchoolRollbackRoute.OlderPairWithReconciliation;

            if (!request.AffectedWritesStopped)
            {
                blockers.Add(SchoolCutoverBlocker.AffectedWritesNotStopped);
            }

            if (!request.PostCutoverStatePreserved)
            {
                blockers.Add(SchoolCutoverBlocker.PostCutoverStateNotPreserved);
            }

            if (!request.PostCutoverOperationsInventoried)
            {
                blockers.Add(SchoolCutoverBlocker.PostCutoverOperationsNotInventoried);
            }

            if (!request.ReconciliationPlanRecorded)
            {
                blockers.Add(SchoolCutoverBlocker.ReconciliationPlanNotRecorded);
            }

            if (request.NewWritesSinceCutover < 0
                || request.NewWritesRecovered < 0
                || request.NewWritesRecovered > request.NewWritesSinceCutover)
            {
                AddInvalidCounts();
            }
            else if (request.NewWritesRecovered < request.NewWritesSinceCutover)
            {
                if (!request.DocumentedLossRecorded)
                {
                    blockers.Add(SchoolCutoverBlocker.DocumentedLossNotRecorded);
                }

                bool approvedByOwner = owner is not null
                    && !string.IsNullOrWhiteSpace(request.LossApproverId)
                    && string.Equals(
                        request.LossApproverId.Trim(),
                        owner,
                        StringComparison.Ordinal);
                if (!approvedByOwner)
                {
                    blockers.Add(SchoolCutoverBlocker.LossApprovalByDecisionOwnerMissing);
                }
            }
        }

        bool isAllowed = blockers.Count == 0;
        return new SchoolRollbackDecision(
            IsRollbackAllowed: isAllowed,
            Route: isAllowed ? candidateRoute : SchoolRollbackRoute.None,
            Blockers: blockers);
    }
}
