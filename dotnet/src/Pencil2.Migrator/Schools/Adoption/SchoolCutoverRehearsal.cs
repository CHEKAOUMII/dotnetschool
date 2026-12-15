using System.Diagnostics;
using System.Globalization;
using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Adoption;

/// <summary>
/// Disposition of one synthetic import operation at write-stop time
/// (spec §4.1: complete or cancel open imports by explicit agreement
/// before writes are stopped). Anything other than an explicit terminal
/// disposition keeps the operation open and blocks the rehearsal.
/// </summary>
public enum SchoolImportDisposition
{
    /// <summary>Still open: neither completed nor cancelled. Blocks.</summary>
    Unresolved = 0,

    /// <summary>Completed explicitly before writes stopped.</summary>
    Completed = 1,

    /// <summary>Cancelled explicitly before writes stopped.</summary>
    CancelledExplicitly = 2,
}

/// <summary>
/// One synthetic office and whether a compatible client was prepared on it
/// before the minimum client version is enforced (spec §4.1, §4.2 step 1).
/// Every office needs its own compatible client; a count alone proves nothing.
/// </summary>
/// <param name="OfficeId">Stable synthetic office identifier (never a secret or personal datum).</param>
/// <param name="CompatibleClientPrepared">A compatible client is installed and ready on this office.</param>
public sealed record SchoolCutoverRehearsalOffice(string OfficeId, bool CompatibleClientPrepared);

/// <summary>One synthetic import operation and its explicit disposition (§4.1).</summary>
/// <param name="ImportId">Stable synthetic operation identifier.</param>
/// <param name="Disposition">Terminal disposition, or still open.</param>
public sealed record SchoolCutoverRehearsalImport(string ImportId, SchoolImportDisposition Disposition);

/// <summary>
/// Scoped session-invalidation proof (spec §4.2 step 5, §4.3): measured
/// before/after access generations and live-session counts for the target
/// school and for one other school that must remain untouched. Counts are
/// of sessions still valid under the current generation; the proof is valid
/// only when the target was invalidated (generation raised, or its live
/// sessions revoked to zero) while the other school's generation and live
/// count are exactly unchanged. Tenant identifiers are synthetic rehearsal
/// labels, never tokens or credentials.
/// </summary>
/// <param name="TargetTenantId">Synthetic label of the school being cut over.</param>
/// <param name="OtherTenantId">Synthetic label of a second, untouched school.</param>
/// <param name="TargetAccessGenerationBefore">Target access generation before invalidation.</param>
/// <param name="TargetAccessGenerationAfter">Target access generation after invalidation.</param>
/// <param name="TargetLiveSessionsBefore">Valid target sessions before.</param>
/// <param name="TargetLiveSessionsAfter">Valid target sessions after; must be zero.</param>
/// <param name="OtherAccessGenerationBefore">Other school generation before.</param>
/// <param name="OtherAccessGenerationAfter">Other school generation after; must equal before.</param>
/// <param name="OtherLiveSessionsBefore">Valid other-school sessions before.</param>
/// <param name="OtherLiveSessionsAfter">Valid other-school sessions after; must equal before.</param>
public sealed record SchoolCutoverRehearsalSessionProof(
    string TargetTenantId,
    string OtherTenantId,
    long TargetAccessGenerationBefore,
    long TargetAccessGenerationAfter,
    long TargetLiveSessionsBefore,
    long TargetLiveSessionsAfter,
    long OtherAccessGenerationBefore,
    long OtherAccessGenerationAfter,
    long OtherLiveSessionsBefore,
    long OtherLiveSessionsAfter);

/// <summary>
/// Facts about one proposed rollback, as measured or recorded by the
/// rehearsal operator (spec §4.3). Session invalidation is deliberately not
/// a fact here: it is derived from the scoped
/// <see cref="SchoolCutoverRehearsalSessionProof"/> so a bare boolean can
/// never claim the other school was left alone.
/// </summary>
public sealed record SchoolCutoverRehearsalRollbackFacts
{
    /// <summary>General writing has already been opened on the new pair.</summary>
    public bool WritesOpened { get; init; }

    /// <summary>The rollback destination was verified before reverting (§4.3).</summary>
    public bool DestinationVerified { get; init; }

    /// <summary>A compatible previous server/client pair is available (§4.3, D04).</summary>
    public bool PreviousServerClientPairAvailable { get; init; }

    /// <summary>The rollback needs a schema restore (§4.3).</summary>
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

    /// <summary>Of those, the writes already recovered by the plan.</summary>
    public int NewWritesRecovered { get; init; }

    /// <summary>The loss of the unrecovered remainder is documented (§4.3).</summary>
    public bool DocumentedLossRecorded { get; init; }

    /// <summary>Identifier of whoever approved the documented loss; counts only when it matches the decision owner.</summary>
    public string? LossApproverId { get; init; }

    /// <summary>Synthetic schools currently active; more than one forbids a legacy single-destination pair.</summary>
    public int ActiveTenantCount { get; init; }

    /// <summary>The rollback target routes every client to a single school database.</summary>
    public bool TargetsSingleDestinationLegacyPair { get; init; }
}

/// <summary>
/// One synthetic rehearsal evidence package (spec §4.1–§4.3). Every fact
/// defaults to the missing value, so an empty instance blocks everything
/// downstream instead of being treated as approved. Counts that the gate
/// consumes (offices prepared, open imports) are derived from the per-item
/// lists below — never supplied as free numbers — so a single unprepared
/// office or unresolved import cannot be averaged away.
/// </summary>
public sealed record SchoolCutoverRehearsalInput
{
    /// <summary>Number of active Directeur accounts (§4.1). Zero blocks at the gate.</summary>
    public int ActiveDirecteurCount { get; init; }

    /// <summary>The school login code was made available to authorized users (§4.1).</summary>
    public bool LoginCodeAvailableToAuthorizedUsers { get; init; }

    /// <summary>Every synthetic office that must receive the compatible client, with its own readiness (§4.1).</summary>
    public IReadOnlyList<SchoolCutoverRehearsalOffice> Offices { get; init; } = [];

    /// <summary>Every synthetic import operation with its explicit disposition (§4.1).</summary>
    public IReadOnlyList<SchoolCutoverRehearsalImport> Imports { get; init; } = [];

    /// <summary>
    /// The operator recorded that open imports were completed or cancelled
    /// by explicit agreement. Derived evidence keeps this only when no
    /// import actually remains unresolved.
    /// </summary>
    public bool OpenImportsResolvedByExplicitAgreement { get; init; }

    /// <summary>Legacy InstitutionId and old draft settings match the permanent tenant id (§4.1).</summary>
    public bool LegacyInstitutionIdMatchesPermanentId { get; init; }

    /// <summary>A draft created before the cutover was restored after matching (§4.1).</summary>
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

    /// <summary>Differences with a recorded explanation; must not exceed the total.</summary>
    public int ExplainedComparisonDifferenceCount { get; init; }

    /// <summary>An encrypted backup whose restore passed verification (§4.2 step 2, §4.3).</summary>
    public bool BackupRestoreVerified { get; init; }

    /// <summary>Appointed owner of the stop/open decision (§4.1, D03), as a stable identifier. Never invented here.</summary>
    public string? DecisionOwnerId { get; init; }

    /// <summary>Rollback was executed in practice during the rehearsal (§4.1).</summary>
    public bool RollbackRehearsed { get; init; }

    /// <summary>
    /// Measured pair-rollback duration from this rehearsal run (Stopwatch
    /// around a real retrieve/re-route of a small synthetic database; see
    /// <see cref="SchoolCutoverRehearsal.MeasureSmallDatabaseRetrieveAsync"/>).
    /// Zero blocks at the gate. This type never fabricates a duration and
    /// never compares it against any D03 target: targets are recorded
    /// measurements for a human decision, not rehearsal pass/fail lines.
    /// </summary>
    public TimeSpan MeasuredRollbackDuration { get; init; }

    /// <summary>Last point where rollback still loses no new write (§4.1); null blocks.</summary>
    public DateTimeOffset? LastSafeRollbackPointUtc { get; init; }

    /// <summary>End of the approved maintenance window, rollback time included (§0.2, D03).</summary>
    public DateTimeOffset? RollbackWindowEndsAtUtc { get; init; }

    /// <summary>
    /// Scoped session-invalidation proof (§4.2 step 5). Null means nobody
    /// recorded it: the rehearsal report is then not ready even if the gate
    /// over the remaining evidence would pass.
    /// </summary>
    public SchoolCutoverRehearsalSessionProof? SessionProof { get; init; }
}

/// <summary>
/// Outcome of one synthetic rehearsal: the gate evidence derived from the
/// input, the unchanged gate verdict over it, any session-proof blockers the
/// rehearsal layer adds, and the measured rollback duration echoed back.
/// </summary>
/// <param name="Evidence">Evidence handed to <see cref="SchoolCutoverGate"/>.</param>
/// <param name="GateDecision">Gate verdict over <paramref name="Evidence"/>.</param>
/// <param name="SessionProofBlockers">Stable rehearsal-layer codes; empty only for a valid scoped proof.</param>
/// <param name="MeasuredRollbackDuration">The duration supplied by the caller, echoed — never measured or invented here.</param>
public sealed record SchoolCutoverRehearsalReport(
    SchoolCutoverEvidence Evidence,
    SchoolRehearsalDecision GateDecision,
    IReadOnlyList<string> SessionProofBlockers,
    TimeSpan MeasuredRollbackDuration)
{
    /// <summary>True only when the gate passes and the scoped session proof is valid.</summary>
    public bool IsRehearsalReady => GateDecision.IsReady && SessionProofBlockers.Count == 0;

    /// <summary>
    /// Always false by construction, mirroring
    /// <see cref="SchoolRehearsalDecision.AuthorizesProductionCutover"/>:
    /// a passed synthetic rehearsal is evidence for a human decision
    /// (D01–D08), never a production authorization.
    /// </summary>
    public bool AuthorizesProductionCutover { get; }
}

/// <summary>
/// Links the pure <see cref="SchoolCutoverGate"/> to one synthetic evidence
/// record (spec §4.1–§4.3, batch 12 rehearsal): per-office client
/// distribution, write-stop/drain facts, per-import dispositions, and a
/// scoped session-invalidation proof are folded into a single
/// <see cref="SchoolCutoverEvidence"/> plus derived rollback requests.
/// Missing facts block; structurally malformed lists (blank or duplicate
/// synthetic identifiers) are harness errors and throw instead of being
/// silently counted. This type touches no HTTP route, writes no production
/// state, and grants no approval of any kind.
/// </summary>
public static class SchoolCutoverRehearsal
{
    /// <summary>No session proof was recorded.</summary>
    public const string SessionProofMissingCode = "session-proof-missing";

    /// <summary>The session proof is internally inconsistent (blank/same tenants, negative or growing counts).</summary>
    public const string SessionProofInconsistentCode = "session-proof-inconsistent";

    /// <summary>The target school's sessions were not invalidated.</summary>
    public const string TargetSessionsNotInvalidatedCode = "target-sessions-not-invalidated";

    /// <summary>The other school's generation or live sessions changed.</summary>
    public const string OtherTenantSessionsDisturbedCode = "other-tenant-sessions-disturbed";

    /// <summary>
    /// Builds the single synthetic evidence record from
    /// <paramref name="input"/> and judges it with the unchanged gate at
    /// <paramref name="nowUtc"/>, additionally requiring a valid scoped
    /// session proof for rehearsal readiness.
    /// </summary>
    public static SchoolCutoverRehearsalReport Build(SchoolCutoverRehearsalInput input, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        SchoolCutoverEvidence evidence = BuildEvidence(input);
        SchoolRehearsalDecision gateDecision = SchoolCutoverGate.EvaluateRehearsalReadiness(evidence, nowUtc);
        return new SchoolCutoverRehearsalReport(
            Evidence: evidence,
            GateDecision: gateDecision,
            SessionProofBlockers: ValidateSessionProof(input.SessionProof),
            MeasuredRollbackDuration: input.MeasuredRollbackDuration);
    }

    /// <summary>
    /// Derives the rollback request the gate judges: every fact maps 1:1
    /// from <paramref name="facts"/>, except old-session invalidation, which
    /// is true only when the scoped proof is fully valid. A missing or
    /// invalid proof therefore blocks the before-writes route at the gate
    /// instead of passing on an operator's bare assertion.
    /// </summary>
    public static SchoolRollbackRequest BuildRollbackRequest(
        SchoolCutoverRehearsalSessionProof? sessionProof,
        SchoolCutoverRehearsalRollbackFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return new SchoolRollbackRequest
        {
            WritesOpened = facts.WritesOpened,
            DestinationVerified = facts.DestinationVerified,
            PreviousServerClientPairAvailable = facts.PreviousServerClientPairAvailable,
            OldSessionsInvalidated = ValidateSessionProof(sessionProof).Count == 0,
            SchemaRestoreRequired = facts.SchemaRestoreRequired,
            AffectedWritesStopped = facts.AffectedWritesStopped,
            PostCutoverStatePreserved = facts.PostCutoverStatePreserved,
            PostCutoverOperationsInventoried = facts.PostCutoverOperationsInventoried,
            ReconciliationPlanRecorded = facts.ReconciliationPlanRecorded,
            NewWritesSinceCutover = facts.NewWritesSinceCutover,
            NewWritesRecovered = facts.NewWritesRecovered,
            DocumentedLossRecorded = facts.DocumentedLossRecorded,
            LossApproverId = facts.LossApproverId,
            ActiveTenantCount = facts.ActiveTenantCount,
            TargetsSingleDestinationLegacyPair = facts.TargetsSingleDestinationLegacyPair,
        };
    }

    /// <summary>
    /// Judges one proposed rollback at <paramref name="nowUtc"/>: evidence
    /// derived exactly as in <see cref="Build"/>, request derived by
    /// <see cref="BuildRollbackRequest"/>, verdict by the unchanged gate.
    /// Before writes opened, an invalid session proof blocks; after writes
    /// opened, the gate's reconciliation requirements apply instead.
    /// </summary>
    public static SchoolRollbackDecision EvaluateRollback(
        SchoolCutoverRehearsalInput input,
        SchoolCutoverRehearsalRollbackFacts facts,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(input);
        SchoolCutoverEvidence evidence = BuildEvidence(input);
        SchoolRollbackRequest request = BuildRollbackRequest(input.SessionProof, facts);
        return SchoolCutoverGate.EvaluateRollbackSafety(evidence, request, nowUtc);
    }

    /// <summary>
    /// Measures a real small-database retrieve/re-route with
    /// <see cref="Stopwatch"/>: opens a dedicated connection to the given
    /// synthetic database and reads its name, server version and public
    /// table count. Loopback hosts only (127.0.0.1, localhost, ::1) —
    /// anything else is refused before connecting, so rehearsal timing can
    /// never be taken against a real destination from this type. Failures
    /// surface sanitized (PostgreSQL state only, never connection material).
    /// The returned duration is a measurement of this retrieve alone; it is
    /// not a pair-rollback time and must be recorded as such.
    /// </summary>
    public static async Task<TimeSpan> MeasureSmallDatabaseRetrieveAsync(
        string connectionString,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(connectionString);
        NpgsqlConnectionStringBuilder builder = new(normalized);
        string host = (builder.Host ?? string.Empty).Split(',')[0].Trim();
        if (!IsLoopbackHost(host))
        {
            throw new ArgumentException(
                "Cutover rehearsal timing is restricted to loopback PostgreSQL hosts.",
                nameof(connectionString));
        }

        Stopwatch watch = Stopwatch.StartNew();
        try
        {
            await using NpgsqlConnection connection = SchoolConnections.Create(builder.ConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand command = new(
                """
                SELECT current_database(), current_setting('server_version'),
                       (SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public');
                """,
                connection);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            _ = reader.GetString(0);
            _ = reader.GetString(1);
            _ = reader.GetInt64(2);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PostgresException pg)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"Rehearsal retrieve failed (PostgreSQL error {pg.SqlState})."));
        }
        catch (NpgsqlException npg)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"Rehearsal retrieve failed (PostgreSQL connection or execution failure, state {(npg.SqlState ?? "unknown")})."));
        }
        finally
        {
            watch.Stop();
        }

        return watch.Elapsed;
    }

    /// <summary>
    /// Validates the scoped session proof, returning stable blocker codes
    /// (empty when valid). The target must end with zero live sessions and
    /// show invalidation (generation raised, or live sessions revoked from
    /// a positive count to zero); the other school must be bit-identical
    /// in generation and live count.
    /// </summary>
    public static IReadOnlyList<string> ValidateSessionProof(SchoolCutoverRehearsalSessionProof? proof)
    {
        if (proof is null)
        {
            return [SessionProofMissingCode];
        }

        List<string> blockers = [];
        bool inconsistent =
            string.IsNullOrWhiteSpace(proof.TargetTenantId)
            || string.IsNullOrWhiteSpace(proof.OtherTenantId)
            || string.Equals(proof.TargetTenantId.Trim(), proof.OtherTenantId.Trim(), StringComparison.Ordinal)
            || proof.TargetAccessGenerationBefore < 1
            || proof.TargetAccessGenerationAfter < proof.TargetAccessGenerationBefore
            || proof.OtherAccessGenerationBefore < 1
            || proof.OtherAccessGenerationAfter < proof.OtherAccessGenerationBefore
            || proof.TargetLiveSessionsBefore < 0
            || proof.TargetLiveSessionsAfter < 0
            || proof.TargetLiveSessionsAfter > proof.TargetLiveSessionsBefore
            || proof.OtherLiveSessionsBefore < 0
            || proof.OtherLiveSessionsAfter < 0;
        if (inconsistent)
        {
            blockers.Add(SessionProofInconsistentCode);
        }

        bool generationRaised = proof.TargetAccessGenerationAfter > proof.TargetAccessGenerationBefore;
        bool sessionsRevoked = proof.TargetLiveSessionsBefore > 0 && proof.TargetLiveSessionsAfter == 0;
        if (proof.TargetLiveSessionsAfter != 0 || !(generationRaised || sessionsRevoked))
        {
            blockers.Add(TargetSessionsNotInvalidatedCode);
        }

        if (proof.OtherAccessGenerationAfter != proof.OtherAccessGenerationBefore
            || proof.OtherLiveSessionsAfter != proof.OtherLiveSessionsBefore)
        {
            blockers.Add(OtherTenantSessionsDisturbedCode);
        }

        return blockers;
    }

    private static SchoolCutoverEvidence BuildEvidence(SchoolCutoverRehearsalInput input)
    {
        IReadOnlyList<SchoolCutoverRehearsalOffice> offices = input.Offices ?? throw new ArgumentException(
            "Office list must not be null.", nameof(input));
        IReadOnlyList<SchoolCutoverRehearsalImport> imports = input.Imports ?? throw new ArgumentException(
            "Import list must not be null.", nameof(input));

        HashSet<string> officeIds = [];
        foreach (SchoolCutoverRehearsalOffice office in offices)
        {
            if (office is null || string.IsNullOrWhiteSpace(office.OfficeId) || !officeIds.Add(office.OfficeId.Trim()))
            {
                throw new ArgumentException(
                    "Office identifiers must be non-blank and unique in the rehearsal input.", nameof(input));
            }
        }

        HashSet<string> importIds = [];
        int openImports = 0;
        foreach (SchoolCutoverRehearsalImport import in imports)
        {
            if (import is null || string.IsNullOrWhiteSpace(import.ImportId) || !importIds.Add(import.ImportId.Trim()))
            {
                throw new ArgumentException(
                    "Import identifiers must be non-blank and unique in the rehearsal input.", nameof(input));
            }

            if (import.Disposition == SchoolImportDisposition.Unresolved)
            {
                openImports++;
            }
        }

        int preparedOffices = 0;
        foreach (SchoolCutoverRehearsalOffice office in offices)
        {
            if (office.CompatibleClientPrepared)
            {
                preparedOffices++;
            }
        }

        return new SchoolCutoverEvidence
        {
            ActiveDirecteurCount = input.ActiveDirecteurCount,
            LoginCodeAvailableToAuthorizedUsers = input.LoginCodeAvailableToAuthorizedUsers,
            OfficeCount = offices.Count,
            OfficesWithCompatibleClientPrepared = preparedOffices,
            OpenImportCount = openImports,
            OpenImportsResolvedByExplicitAgreement =
                input.OpenImportsResolvedByExplicitAgreement && openImports == 0,
            LegacyInstitutionIdMatchesPermanentId = input.LegacyInstitutionIdMatchesPermanentId,
            PreCutoverDraftRestoreVerified = input.PreCutoverDraftRestoreVerified,
            WritesStoppedAtUtc = input.WritesStoppedAtUtc,
            LastCompletedWriteAtUtc = input.LastCompletedWriteAtUtc,
            InFlightRequestsDrained = input.InFlightRequestsDrained,
            BackgroundTaskStatesRecorded = input.BackgroundTaskStatesRecorded,
            ComparisonFingerprintRecorded = input.ComparisonFingerprintRecorded,
            BaselineCountsRecorded = input.BaselineCountsRecorded,
            AdoptPreviewTargetConfirmed = input.AdoptPreviewTargetConfirmed,
            ComparisonDifferenceCount = input.ComparisonDifferenceCount,
            ExplainedComparisonDifferenceCount = input.ExplainedComparisonDifferenceCount,
            BackupRestoreVerified = input.BackupRestoreVerified,
            DecisionOwnerId = input.DecisionOwnerId,
            RollbackRehearsed = input.RollbackRehearsed,
            RollbackDuration = input.MeasuredRollbackDuration,
            LastSafeRollbackPointUtc = input.LastSafeRollbackPointUtc,
            RollbackWindowEndsAtUtc = input.RollbackWindowEndsAtUtc,
        };
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
}
