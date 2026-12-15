using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;

namespace Pencil2.Migrator.Schools.Adoption;

/// <summary>Stable refusal codes of <see cref="SchoolAdoptionService"/>.</summary>
public static class SchoolAdoptionErrorCodes
{
    public const string InvalidRequest = "adopt-invalid-request";
    public const string DatabaseMismatch = "adopt-database-mismatch";
    public const string OwnerMismatch = "adopt-owner-mismatch";
    public const string IdentityConflict = "adopt-identity-conflict";
    public const string SchemaEmptyHistory = "adopt-schema-empty-history";
    public const string SchemaUnknownHistory = "adopt-schema-unknown-history";
    public const string SchemaDiverged = "adopt-schema-diverged";
    public const string SchemaUpgradeFailed = "adopt-schema-upgrade-failed";
    public const string DirecteurMissing = "adopt-directeur-missing";
    public const string RegistryConflict = "adopt-registry-conflict";
    public const string NotProvisioning = "adopt-not-provisioning";
    public const string PayloadConflict = "adopt-operation-payload-conflict";
    public const string AlreadyRegisteredOtherOperation = "adopt-already-registered-other-operation";
    public const string IdentityFailed = "adopt-identity-failed";
    public const string BaselineUnavailable = "adopt-baseline-unavailable";
    public const string ConnectionFailed = "adopt-connection-failed";
    public const string RegistryUnavailable = "adopt-registry-unavailable";
    public const string VerifyFailed = "adopt-verify-failed";

    /// <summary>
    /// The destination is quarantined: its registry row sits in
    /// <c>Maintenance</c> status (named reason recorded in the registry
    /// audit), so routing and activation stay blocked until the same
    /// adoption operation resumes and clears the quarantine.
    /// </summary>
    public const string Quarantined = "adopt-quarantined";

    public const string DraftInstitutionMissing = "adopt-draft-institution-missing";
    public const string DraftInstitutionMismatch = "adopt-draft-institution-mismatch";
    public const string SchoolCodeMissing = "adopt-school-code-missing";
    public const string SchoolCodeConflict = "adopt-school-code-conflict";
    public const string PreviewRequired = "adopt-preview-required";
    public const string PreviewMismatch = "adopt-preview-mismatch";
    public const string GrantsVerifyFailed = "adopt-grants-verify-failed";
    public const string BackupVerifyFailed = "adopt-backup-verify-failed";
    public const string StorageInvalid = "adopt-storage-invalid";
    public const string RollbackWritesAlreadyOpened = "adopt-rollback-writes-already-opened";
    public const string ProductionDisabled = "adopt-production-disabled";
    public const string ProductionModeMismatch = "adopt-production-mode-mismatch";
    public const string RoleSeparationViolation = "adopt-role-separation-violation";
}

/// <summary>
/// Operator request to adopt one existing synthetic school database
/// (multi-school spec §4.1–4.2, batch 12 rehearsal completion): stamp the
/// fixed tenant identity inside the database and register its destination
/// in the central registry as <c>Provisioning</c>, exactly once per
/// <see cref="OperationId"/>. The database name is an explicit destination
/// fact supplied by the operator; it is never derived from the login code.
/// No connection string, password or credential secret belongs in this
/// record (the credential is referenced by <see cref="CredentialRef"/> only).
/// </summary>
public sealed record SchoolAdoptionRequest
{
    /// <summary>Stable idempotency identity of this adoption; a safe resume reuses it.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Fixed tenant identity to stamp into the school database.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Login (routing) code in any accepted spelling; normalized before use.</summary>
    public required string LoginCode { get; init; }

    /// <summary>Tenant kind. Production requires a verified official school code.</summary>
    public required SchoolTenantKind TenantKind { get; init; }

    /// <summary>Official school code (required, with <see cref="SchoolCodeVerifiedAtUtc"/>, for Production).</summary>
    public string? SchoolCode { get; init; }

    /// <summary>When the official school code was verified (required for Production).</summary>
    public DateTimeOffset? SchoolCodeVerifiedAtUtc { get; init; }

    /// <summary>Short display name recorded in the registry.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Hosting cluster identifier of the destination.</summary>
    public required string ClusterId { get; init; }

    /// <summary>Physical destination database name (unique together with the cluster).</summary>
    public required string DatabaseName { get; init; }

    /// <summary>Reference to the protected credential store (never the secret itself).</summary>
    public required string CredentialRef { get; init; }

    /// <summary>Operator identity recorded in the registry operation and audit rows.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the registry operation and audit rows.</summary>
    public required string Reason { get; init; }

    /// <summary>Expected database owner role; when supplied, a different owner refuses the plan.</summary>
    public string? ExpectedOwnerRole { get; init; }

    /// <summary>
    /// Operator storage root carried into the schema-upgrade step plan. Adoption
    /// creates no file roots (the existing school keeps its own files); the
    /// value is only format-validated by that step.
    /// </summary>
    public string? StorageRoot { get; init; }

    /// <summary>School year (<c>YYYY/YYYY</c>) carried into the schema-upgrade step plan.</summary>
    public string? SchoolYear { get; init; }

    /// <summary>
    /// Explicit declaration of whether client/server drafts (<c>InputProtection:InstitutionId</c>)
    /// were used on the legacy server. Required in strict production mode.
    /// </summary>
    public bool? DraftsUsed { get; init; }

    /// <summary>
    /// Legacy <c>InputProtection:InstitutionId</c> when drafts were used; must
    /// match <see cref="TenantId"/> exactly (never auto-generated).
    /// </summary>
    public Guid? LegacyDraftInstitutionId { get; init; }

    /// <summary>
    /// Expected username of an existing active <c>directeur</c> with a password
    /// credential inside the school database. When supplied, adoption refuses
    /// if that active directeur does not exist.
    /// </summary>
    public string? ExpectedDirectorUsername { get; init; }

    /// <summary>
    /// Expected restricted runtime role name; must differ from
    /// <see cref="ExpectedOwnerRole"/> (owner/runtime separation).
    /// </summary>
    public string? ExpectedRuntimeRole { get; init; }

    /// <summary>
    /// When true, <see cref="DraftsUsed"/> must be explicitly supplied (true/false),
    /// and when true <see cref="LegacyDraftInstitutionId"/> must equal <see cref="TenantId"/>.
    /// </summary>
    public bool RequireExplicitDraftIdentityCheck { get; init; }

    /// <summary>
    /// When true, enforces strict production preconditions (Production kind,
    /// verified official school code, non-synthetic cluster, separated owner/runtime
    /// roles, explicit drafts declaration, and named existing directeur).
    /// </summary>
    public bool RequireStrictProductionChecks { get; init; }
}

/// <summary>Schema position of the candidate database relative to this build.</summary>
public enum SchoolAdoptionSchemaState
{
    /// <summary>Applied history equals the compiled head.</summary>
    AtHead = 0,

    /// <summary>Applied history is a strict prefix of the compiled list; only pending migrations may run.</summary>
    OlderPrefix = 1,

    /// <summary>No migration history is recorded although the schema is populated; never guess a version.</summary>
    EmptyHistory = 2,

    /// <summary>History contains an id this build does not know.</summary>
    UnknownHistory = 3,

    /// <summary>Known ids but neither head nor a prefix (gap, reorder or duplicate).</summary>
    DivergedHistory = 4,
}

/// <summary>Result of <see cref="SchoolAdoptionService.ClassifySchema"/>.</summary>
/// <param name="State">Classification.</param>
/// <param name="PendingMigrationIds">Migrations after the applied prefix (all compiled ids for an empty history).</param>
/// <param name="ExpectedHeadMigrationId">Compiled head (ordinal-last), or empty for an empty compiled list.</param>
public sealed record SchoolAdoptionSchemaClassification(
    SchoolAdoptionSchemaState State,
    IReadOnlyList<string> PendingMigrationIds,
    string ExpectedHeadMigrationId);

/// <summary>
/// Read-only adoption preview (spec §4.2 step 3): identity, owner, schema,
/// intended destination and registry conflicts confirmed without writing.
/// <see cref="CanAdopt"/> is true only when <see cref="Blockers"/> is empty.
/// Carries no secrets: the baseline part is the secret-free
/// <see cref="SchoolBaselineSnapshot"/> by design.
/// </summary>
public sealed record SchoolAdoptionPlanResult(
    Guid TenantId,
    Guid OperationId,
    string LoginCodeNormalized,
    string DatabaseName,
    string ActualDatabaseName,
    string DatabaseOwner,
    string CurrentUser,
    string SessionUser,
    IReadOnlyList<Guid> IdentityIds,
    string IdentityDecision,
    SchoolAdoptionSchemaState SchemaState,
    IReadOnlyList<string> AppliedMigrationIds,
    IReadOnlyList<string> PendingMigrationIds,
    string ExpectedHeadMigrationId,
    long ActiveDirecteurs,
    bool DirecteurCheckDeferred,
    long TotalUsers,
    SchoolBaselineSnapshot Baseline,
    IReadOnlyList<SchoolTargetConflict> RegistryConflicts,
    SchoolTenantSnapshot? ExistingTenant,
    Guid? RegisteredOperationId,
    bool AlreadyRegistered,
    bool IsQuarantined,
    bool CanAdopt,
    IReadOnlyList<string> Blockers)
{
    /// <summary>Whether legacy drafts were declared as used for this adoption.</summary>
    public bool DraftsUsed { get; init; }

    /// <summary>Verified legacy drafts InstitutionId when supplied.</summary>
    public Guid? LegacyDraftInstitutionId { get; init; }

    /// <summary>Expected active directeur username verified in the database, when supplied.</summary>
    public string? ExpectedDirectorUsername { get; init; }

    /// <summary>Expected runtime role name, when supplied.</summary>
    public string? ExpectedRuntimeRole { get; init; }

    /// <summary>Official school code read from <c>public.school_identity</c>, if present.</summary>
    public string? SchoolIdentityCode { get; init; }

    /// <summary>Normalized official school code from the request, if present.</summary>
    public string? SchoolCodeNormalized { get; init; }

    /// <summary>Tenant kind from the request.</summary>
    public string? TenantKind { get; init; }

    /// <summary>Cluster identifier from the request.</summary>
    public string? ClusterId { get; init; }

    /// <summary>Display name from the request.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Secret-free credential reference from the request.</summary>
    public string? CredentialRef { get; init; }

    /// <summary>Expected owner role from the request, when supplied.</summary>
    public string? ExpectedOwnerRole { get; init; }

    /// <summary>SHA-256 hex digest binding immutable target/manifest/identity/draft facts.</summary>
    public string TargetBindingDigest { get; init; } = string.Empty;

    /// <summary>SHA-256 hex digest binding the full read-only preview state before writing.</summary>
    public string PreviewDigest { get; init; } = string.Empty;
}

/// <summary>Outcome of one successful adoption (or its idempotent replay/resume).</summary>
public sealed record SchoolAdoptionResult(
    Guid TenantId,
    Guid OperationId,
    string LoginCodeNormalized,
    string Status,
    bool IsReplay,
    SchoolTenantIdentityOutcome IdentityOutcome,
    SchoolAdoptionSchemaState SchemaStateBefore,
    IReadOnlyList<string> AppliedThisRunMigrationIds,
    SchoolBaselineSnapshot BaselineBefore,
    SchoolBaselineSnapshot BaselineAfter,
    long RegistryRevision,
    bool WasQuarantined);

/// <summary>
/// An adoption refusal. <see cref="ErrorCode"/> is a stable
/// <see cref="SchoolAdoptionErrorCodes"/> slug (or the registry slug for a
/// registry rejection); the message never contains connection data, secrets
/// or row values.
/// </summary>
public sealed class SchoolAdoptionException(
    string errorCode,
    string message,
    IReadOnlyList<string>? blockers = null) : Exception(message)
{
    /// <summary>Stable slug naming the refusal.</summary>
    public string ErrorCode { get; } = errorCode;

    /// <summary>Every plan blocker found, when the refusal came from a blocked plan.</summary>
    public IReadOnlyList<string> Blockers { get; } = blockers ?? [];
}

/// <summary>
/// Adopts one existing school database into the multi-school registry
/// (spec §4.1–4.2): a read-only plan confirms identity, owner, schema and
/// destination and refuses another tenant's database or identity before any
/// write; execution then (1) upgrades an older-prefix schema through the
/// existing gated <see cref="SchoolSetupService.ApplySchemaStepAsync"/>
/// path only, (2) stamps the fixed tenant identity through the existing
/// insert-once <see cref="SchoolTenantIdentity.EnsureAsync"/>, and
/// (3) registers the destination exactly once through
/// <see cref="SchoolRegistry.ReserveAsync"/> in <c>Provisioning</c> status.
/// It never copies school rows, never seeds references into a populated
/// school and never creates or modifies a user account, so an existing
/// directeur credential is preserved byte-for-byte.
///
/// Idempotency and resume: re-running with the same
/// <see cref="SchoolAdoptionRequest.OperationId"/> and payload replays the
/// stamp (<c>AlreadyPresent</c>) and the reservation without a second
/// effect, including after an interruption between stamp and registration.
/// A different operation id against an already-registered tenant, or any
/// payload change under the same operation id, is refused before writes.
/// <see cref="ResumeAsync"/> is therefore the same safe path as
/// <see cref="AdoptAsync"/>. Under a real concurrent race of two different
/// operation ids the registry reservation alone would replay the loser as
/// an identical payload, so the final verification additionally requires
/// the recorded <c>Reserve</c> step attempt to belong to this operation:
/// exactly one operation wins and the loser is refused with
/// <see cref="SchoolAdoptionErrorCodes.AlreadyRegisteredOtherOperation"/>
/// without touching the winner's destination.
///
/// Final-verify failure and quarantine: when the post-adoption verification
/// (registry row, stamped identity, §4.1 counts) does not match the plan,
/// the destination is <b>quarantined</b> — its registry status moves
/// <c>Provisioning → Maintenance</c> under the login-code advisory lock
/// with an append-only audit event naming
/// <see cref="SchoolAdoptionErrorCodes.VerifyFailed"/>. <c>Maintenance</c>
/// is not routable (routing admits only <c>Active</c>) and not activatable
/// (activation requires <c>Provisioning</c>/<c>AwaitingActivation</c>), so
/// the destination stays inert for operator review. There is deliberately
/// no auto-rollback: the stamped identity and the registry row are never
/// deleted by this service. The operator fixes the cause and resumes with
/// the same operation id and payload; a successful resume clears the
/// quarantine back to <c>Provisioning</c> in the same locked transition
/// (audit action <c>AdoptQuarantineCleared</c>) without duplicating the
/// identity stamp, the registry row or any user account. The same
/// transition is available manually through
/// <see cref="QuarantineDestinationAsync"/> when an operator discovers
/// drift after a successful adoption.
///
/// The optional checkpoint hook is a rehearsal fault-injection seam only:
/// it fires after the schema upgrade (<c>AfterSchemaUpgrade</c>), after the
/// identity stamp (<c>AfterIdentityStamp</c>) and after the registry
/// reservation (<c>AfterRegistryReserve</c>); an exception it throws
/// propagates unwrapped, leaving the already-committed prior stage for the
/// resume to reconcile.
/// </summary>
public sealed class SchoolAdoptionService(
    string registryConnectionString,
    string schoolProvisioningConnectionString,
    Action<string>? checkpoint = null,
    SchoolSetupService? setup = null)
{
    public const string CheckpointAfterSchemaUpgrade = "AfterSchemaUpgrade";
    public const string CheckpointAfterIdentityStamp = "AfterIdentityStamp";
    public const string CheckpointAfterRegistryReserve = "AfterRegistryReserve";

    internal const string StatusProvisioning = "Provisioning";
    internal const string StatusMaintenance = "Maintenance";
    internal const string AuditAdoptQuarantine = "AdoptQuarantine";
    internal const string AuditAdoptQuarantineCleared = "AdoptQuarantineCleared";

    private readonly string _registryConnectionString = registryConnectionString;
    private readonly SchoolRegistry _registry = new(registryConnectionString);
    private readonly string _schoolConnectionString = schoolProvisioningConnectionString;
    private readonly Action<string>? _checkpoint = checkpoint;
    private readonly SchoolSetupService _setup = setup ?? new SchoolSetupService();

    /// <summary>
    /// Classifies applied migration history against this build's compiled
    /// PostgreSQL migrations. Ordinal order is the chronological order for
    /// the timestamp-prefixed ids (the same ordering the operator workflow
    /// uses to name the head).
    /// </summary>
    public static SchoolAdoptionSchemaClassification ClassifySchema(
        IReadOnlyList<string> appliedMigrationIds,
        IReadOnlyCollection<string> compiledMigrationIds)
    {
        ArgumentNullException.ThrowIfNull(appliedMigrationIds);
        ArgumentNullException.ThrowIfNull(compiledMigrationIds);

        List<string> compiled = compiledMigrationIds
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (compiled.Count == 0)
        {
            return new SchoolAdoptionSchemaClassification(
                SchoolAdoptionSchemaState.UnknownHistory, [], string.Empty);
        }

        string head = compiled[^1];
        List<string> applied = appliedMigrationIds
            .Order(StringComparer.Ordinal)
            .ToList();
        if (applied.Count != applied.Distinct(StringComparer.Ordinal).Count())
        {
            return new SchoolAdoptionSchemaClassification(
                SchoolAdoptionSchemaState.DivergedHistory, [], head);
        }

        if (applied.Count == compiled.Count
            && applied.SequenceEqual(compiled, StringComparer.Ordinal))
        {
            return new SchoolAdoptionSchemaClassification(
                SchoolAdoptionSchemaState.AtHead, [], head);
        }

        if (applied.Count == 0)
        {
            return new SchoolAdoptionSchemaClassification(
                SchoolAdoptionSchemaState.EmptyHistory, compiled, head);
        }

        HashSet<string> known = new(compiled, StringComparer.Ordinal);
        if (applied.Any(id => !known.Contains(id)))
        {
            return new SchoolAdoptionSchemaClassification(
                SchoolAdoptionSchemaState.UnknownHistory, [], head);
        }

        if (applied.Count < compiled.Count
            && applied.SequenceEqual(compiled.Take(applied.Count), StringComparer.Ordinal))
        {
            return new SchoolAdoptionSchemaClassification(
                SchoolAdoptionSchemaState.OlderPrefix,
                compiled.Skip(applied.Count).ToList(),
                head);
        }

        return new SchoolAdoptionSchemaClassification(
            SchoolAdoptionSchemaState.DivergedHistory, [], head);
    }

    /// <summary>Total account rows of a baseline snapshot (all roles, enabled or disabled).</summary>
    public static long TotalUsers(SchoolBaselineSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.UsersByRole?.Sum(static row => row.Total) ?? 0;
    }

    /// <summary>
    /// Business-count comparison used after a schema upgrade, where the
    /// fingerprint legitimately changes: total users and every §4.1 scope
    /// count (students, teachers, sections, grades, absences, school years)
    /// must be preserved exactly. Role spellings are not compared because
    /// the four-roles migration renames them in place.
    /// </summary>
    public static bool CountsPreserved(SchoolBaselineSnapshot before, SchoolBaselineSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        return TotalUsers(before) == TotalUsers(after)
            && SequenceEqual(before.StudentsByScope, after.StudentsByScope)
            && SequenceEqual(before.TeachersByScope, after.TeachersByScope)
            && SequenceEqual(before.SectionsByScope, after.SectionsByScope)
            && SequenceEqual(before.GradesByScope, after.GradesByScope)
            && SequenceEqual(before.AbsenceDaysByScope, after.AbsenceDaysByScope)
            && SequenceEqual(before.AbsenceTotalsByScope, after.AbsenceTotalsByScope)
            && SequenceEqual(before.SchoolYears, after.SchoolYears);
    }

    /// <summary>
    /// Read-only preview: captures the §4.1 baseline, probes owner/identity/
    /// active directeurs, classifies the schema and checks registry
    /// conflicts. Writes nothing in either database.
    /// </summary>
    public async Task<SchoolAdoptionPlanResult> PlanAsync(
        SchoolAdoptionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (await PlanInternalAsync(request, ct).ConfigureAwait(false)).Plan;
    }

    /// <summary>
    /// Executes the adoption after a fresh internal plan. Refuses with
    /// <see cref="SchoolAdoptionException"/> before any write when the plan
    /// is blocked. Safe to re-call (resume) with the same request after an
    /// interruption at any stage.
    /// </summary>
    public async Task<SchoolAdoptionResult> AdoptAsync(
        SchoolAdoptionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        (SchoolAdoptionRequest req, SchoolAdoptionPlanResult plan) =
            await PlanInternalAsync(request, ct).ConfigureAwait(false);

        if (!plan.CanAdopt)
        {
            string code = plan.Blockers[0];
            throw new SchoolAdoptionException(
                code,
                "Adoption plan is blocked: " + string.Join(", ", plan.Blockers) + ".",
                plan.Blockers);
        }

        IReadOnlyList<string> appliedThisRun = [];
        if (plan.SchemaState == SchoolAdoptionSchemaState.OlderPrefix)
        {
            var setupPlan = new SchoolSetupPlan(
                TenantId: req.TenantId,
                ExpectedDatabaseName: req.DatabaseName,
                ProvisioningConnectionString: _schoolConnectionString,
                SchoolName: req.DisplayName,
                StorageRoot: req.StorageRoot ?? Path.GetTempPath(),
                RuntimeConnectionString: null,
                SchoolOfficialCode: req.SchoolCode,
                SchoolYear: req.SchoolYear,
                TenantKind: req.TenantKind.ToString(),
                LoginCodeNormalized: plan.LoginCodeNormalized);
            SchoolSchemaStepResult schema = await _setup
                .ApplySchemaStepAsync(setupPlan, ct)
                .ConfigureAwait(false);
            if (!schema.Succeeded)
            {
                throw new SchoolAdoptionException(
                    SchoolAdoptionErrorCodes.SchemaUpgradeFailed,
                    "Schema upgrade refused or failed before adoption writes: "
                        + string.Join("; ", schema.Errors),
                    schema.Errors);
            }

            appliedThisRun = schema.AppliedThisRunMigrationIds;
            _checkpoint?.Invoke(CheckpointAfterSchemaUpgrade);

            // The pre-upgrade schema may spell the directeur role in legacy
            // form; the binding active-directeur gate runs now, at head,
            // before stamp and registration.
            long directeurs = await CountActiveDirecteursAsync(req.ExpectedDirectorUsername, ct).ConfigureAwait(false);
            if (directeurs < 1)
            {
                throw new SchoolAdoptionException(
                    SchoolAdoptionErrorCodes.DirecteurMissing,
                    "No active directeur with a password hash exists after the schema upgrade; refusing to stamp or register the destination.");
            }
        }

        SchoolTenantIdentityResult identity;
        try
        {
            identity = await SchoolTenantIdentity
                .EnsureAsync(_schoolConnectionString, req.TenantId, req.DatabaseName, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException or InvalidOperationException or TimeoutException)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.IdentityFailed,
                "Tenant identity stamp could not be completed: " + Sanitize(ex));
        }

        if (!identity.Succeeded)
        {
            throw new SchoolAdoptionException(
                identity.ErrorCode ?? SchoolAdoptionErrorCodes.IdentityFailed,
                identity.Detail ?? "Tenant identity stamp was refused.");
        }

        _checkpoint?.Invoke(CheckpointAfterIdentityStamp);

        SchoolOperationResult reserved;
        try
        {
            reserved = await _registry.ReserveAsync(new SchoolReserveRequest
            {
                OperationId = req.OperationId,
                TenantId = req.TenantId,
                LoginCode = plan.LoginCodeNormalized,
                TenantKind = req.TenantKind,
                SchoolCode = req.SchoolCode,
                SchoolCodeVerifiedAtUtc = req.SchoolCodeVerifiedAtUtc,
                DisplayName = req.DisplayName,
                ClusterId = req.ClusterId,
                DatabaseName = req.DatabaseName,
                CredentialRef = req.CredentialRef,
                Actor = req.Actor,
                Reason = req.Reason,
                ManifestDigest = ManifestDigest(req),
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.RegistryUnavailable,
                "Registry reservation could not be completed: " + Sanitize(ex));
        }

        _checkpoint?.Invoke(CheckpointAfterRegistryReserve);

        SchoolBaselineSnapshot after = await CaptureBaselineAsync(ct).ConfigureAwait(false);
        SchoolProvisioningState state;
        try
        {
            state = await _registry.GetProvisioningStateAsync(req.TenantId, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw await VerifyFailureAsync(req, plan.LoginCodeNormalized,
                "Registry state could not be re-read after reservation: " + ex.Message, ct)
                .ConfigureAwait(false);
        }

        // Concurrent different-operation race: the registry reservation
        // replays an identical payload under a new operation id, so the
        // adoption layer additionally requires the recorded Reserve step
        // attempt to belong to this operation. The loser is named and
        // refused here, before any quarantine action, so it can never
        // quarantine the winner's destination.
        Guid? registeredOperationId = RegisteredOperationId(state);
        if (registeredOperationId is not null && registeredOperationId.Value != req.OperationId)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.AlreadyRegisteredOtherOperation,
                "This destination was already registered by a different adoption operation; "
                + "this operation lost the race and changed nothing further.");
        }

        bool countsOk = appliedThisRun.Count == 0
            ? SchoolBaseline.Matches(plan.Baseline with { TenantId = req.TenantId }, after)
            : CountsPreserved(plan.Baseline, after);
        bool statusOk = state.Tenant.Status is StatusProvisioning or StatusMaintenance;
        if (!statusOk
            || registeredOperationId is null
            || !FieldsMatch(state.Tenant, req, plan.LoginCodeNormalized)
            || after.TenantId != req.TenantId
            || !countsOk)
        {
            throw await VerifyFailureAsync(req, plan.LoginCodeNormalized,
                "Post-adoption verification failed (identity, registry row and §4.1 counts "
                + "do not all match the plan).", ct).ConfigureAwait(false);
        }

        string finalStatus = state.Tenant.Status;
        long finalRevision = state.Tenant.Revision;
        bool wasQuarantined = state.Tenant.Status == StatusMaintenance;
        if (wasQuarantined)
        {
            // Successful resume of a quarantined adoption: the cause was
            // fixed by the operator before this call (the live plan above
            // re-read every fact), so clear the quarantine in the same
            // locked, audited transition family. A clear failure keeps the
            // destination quarantined and is reported as a verify failure.
            bool cleared = await SetQuarantineStatusAsync(
                req, plan.LoginCodeNormalized, StatusProvisioning,
                AuditAdoptQuarantineCleared, "Succeeded", null, ct).ConfigureAwait(false);
            if (!cleared)
            {
                throw await VerifyFailureAsync(req, plan.LoginCodeNormalized,
                    "Post-adoption verification passed but the quarantine could not be cleared; "
                    + "the destination stays quarantined for operator review.", ct)
                    .ConfigureAwait(false);
            }

            SchoolProvisioningState clearedState = await _registry
                .GetProvisioningStateAsync(req.TenantId, ct).ConfigureAwait(false);
            finalStatus = clearedState.Tenant.Status;
            finalRevision = clearedState.Tenant.Revision;
            if (finalStatus != StatusProvisioning)
            {
                throw await VerifyFailureAsync(req, plan.LoginCodeNormalized,
                    "Quarantine clear did not return the destination to Provisioning.", ct)
                    .ConfigureAwait(false);
            }
        }

        return new SchoolAdoptionResult(
            TenantId: req.TenantId,
            OperationId: req.OperationId,
            LoginCodeNormalized: plan.LoginCodeNormalized,
            Status: finalStatus,
            IsReplay: reserved.IsReplay,
            IdentityOutcome: identity.Outcome,
            SchemaStateBefore: plan.SchemaState,
            AppliedThisRunMigrationIds: appliedThisRun,
            BaselineBefore: plan.Baseline,
            BaselineAfter: after,
            RegistryRevision: finalRevision,
            WasQuarantined: wasQuarantined);
    }

    /// <summary>
    /// Builds the <see cref="SchoolAdoptionErrorCodes.VerifyFailed"/>
    /// refusal after first quarantining the destination on a best-effort
    /// basis (registry status <c>Maintenance</c> plus an audit event naming
    /// the failure). The identity stamp and registry row are deliberately
    /// left in place — never auto-rolled-back — so the operator can fix
    /// the cause and resume the same operation. When the quarantine
    /// transition itself cannot be recorded, the message says so and the
    /// destination remains <c>Provisioning</c> (still not routable or
    /// activatable) pending manual quarantine.
    /// </summary>
    private async Task<SchoolAdoptionException> VerifyFailureAsync(
        SchoolAdoptionRequest req, string normalizedLoginCode, string detail, CancellationToken ct)
    {
        bool quarantined;
        try
        {
            quarantined = await SetQuarantineStatusAsync(
                req, normalizedLoginCode, StatusMaintenance,
                AuditAdoptQuarantine, "Failed", SchoolAdoptionErrorCodes.VerifyFailed, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException or InvalidOperationException or TimeoutException)
        {
            quarantined = false;
        }

        string suffix = quarantined
            ? " The destination is quarantined in the registry (status Maintenance) "
                + "for operator review; routing and activation stay blocked. Fix the cause, "
                + "then resume with the same operation id and payload."
            : " Recording the quarantine also failed; the destination stays in Provisioning "
                + "(still not routable or activatable) and must be quarantined manually "
                + "with QuarantineDestinationAsync before any resume.";
        return new SchoolAdoptionException(
            SchoolAdoptionErrorCodes.VerifyFailed,
            detail + suffix,
            quarantined
                ? [SchoolAdoptionErrorCodes.VerifyFailed, SchoolAdoptionErrorCodes.Quarantined]
                : [SchoolAdoptionErrorCodes.VerifyFailed]);
    }

    /// <summary>
    /// Manual quarantine path (operator procedure): after a successful
    /// adoption, an operator who discovers drift quarantines the
    /// destination with this call under the adoption request that
    /// registered it. The registry status moves
    /// <c>Provisioning → Maintenance</c> under the login-code advisory lock
    /// and an append-only audit event (<c>AdoptQuarantine</c>, error
    /// <see cref="SchoolAdoptionErrorCodes.Quarantined"/>) records actor,
    /// reason and operation. While quarantined, routing (only
    /// <c>Active</c> is routable) and activation (requires
    /// <c>Provisioning</c>) stay blocked. The identity stamp and registry
    /// row are never deleted. To release the destination, fix the cause
    /// and call <see cref="ResumeAsync"/> with the same operation id and
    /// payload; a successful resume clears the quarantine back to
    /// <c>Provisioning</c>. Quarantining an already-quarantined destination
    /// is an idempotent no-op with no second audit event.
    /// </summary>
    public async Task QuarantineDestinationAsync(
        SchoolAdoptionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest req = Validate(request);
        string normalized = SchoolRegistryValidation.NormalizeLoginCode(req.LoginCode);

        SchoolProvisioningState? existing = null;
        try
        {
            existing = await _registry.GetProvisioningStateAsync(req.TenantId, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryStateException ex) when (ex.ErrorCode == "tenant-not-found")
        {
            existing = null;
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.RegistryUnavailable,
                "Registry state could not be read for quarantine: " + ex.Message);
        }

        if (existing is null
            || existing.Tenant.Status is not (StatusProvisioning or StatusMaintenance)
            || RegisteredOperationId(existing) != req.OperationId
            || !FieldsMatch(existing.Tenant, req, normalized))
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.NotProvisioning,
                "Only the adoption operation that registered this destination in "
                + "Provisioning (or already-quarantined Maintenance) can quarantine it.");
        }

        if (existing.Tenant.Status == StatusMaintenance)
        {
            return;
        }

        bool quarantined = await SetQuarantineStatusAsync(
            req, normalized, StatusMaintenance,
            AuditAdoptQuarantine, "Failed", SchoolAdoptionErrorCodes.Quarantined, ct)
            .ConfigureAwait(false);
        if (!quarantined)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.RegistryUnavailable,
                "The quarantine transition could not be recorded; the destination was not changed.");
        }
    }

    /// <summary>
    /// Locked <c>Provisioning ⇄ Maintenance</c> transition with its audit
    /// event in one registry transaction. Returns true when the tenant
    /// ends in the target status (fresh transition, or already there with
    /// no second audit event) and false without writing when the tenant
    /// is absent or in any other status.
    /// <see cref="SchoolRegistry"/> exposes no provisioning-to-maintenance
    /// transition, so the adoption layer performs the same advisory-lock,
    /// revision-checked update the registry itself uses; the tenant-row
    /// trigger still bumps <c>revision</c> on every update.
    /// </summary>
    private async Task<bool> SetQuarantineStatusAsync(
        SchoolAdoptionRequest req,
        string normalizedLoginCode,
        string targetStatus,
        string auditAction,
        string outcome,
        string? errorCode,
        CancellationToken ct)
    {
        string sourceStatus = targetStatus == StatusMaintenance ? StatusProvisioning : StatusMaintenance;
        await using NpgsqlConnection connection = SchoolConnections.Create(_registryConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (NpgsqlCommand lockCommand = connection.CreateCommand())
        {
            lockCommand.Transaction = transaction;
            // Same lock key as SchoolRegistry.LockCodeAsync.
            lockCommand.CommandText = "SELECT pg_advisory_xact_lock(20261214, hashtext(@login_code_normalized));";
            lockCommand.Parameters.AddWithValue("login_code_normalized", normalizedLoginCode);
            await lockCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        string? currentStatus = null;
        long revision = 0;
        await using (NpgsqlCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT status, revision FROM registry.tenants WHERE tenant_id = @tenant_id FOR UPDATE;";
            read.Parameters.AddWithValue("tenant_id", req.TenantId);
            await using NpgsqlDataReader reader = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                currentStatus = reader.GetString(0);
                revision = reader.GetInt64(1);
            }
        }

        if (string.Equals(currentStatus, targetStatus, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }

        if (!string.Equals(currentStatus, sourceStatus, StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
            return false;
        }

        await using (NpgsqlCommand update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE registry.tenants SET status = @target_status
                WHERE tenant_id = @tenant_id AND status = @source_status AND revision = @revision;
                """;
            update.Parameters.AddWithValue("target_status", targetStatus);
            update.Parameters.AddWithValue("source_status", sourceStatus);
            update.Parameters.AddWithValue("tenant_id", req.TenantId);
            update.Parameters.AddWithValue("revision", revision);
            int updated = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (updated != 1)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                return false;
            }
        }

        await using (NpgsqlCommand audit = connection.CreateCommand())
        {
            audit.Transaction = transaction;
            audit.CommandText = """
                INSERT INTO registry.audit_events
                    (operation_id, tenant_id, actor, action, reason, outcome, error_code)
                VALUES (@operation_id, @tenant_id, @actor, @action, @reason, @outcome, @error_code);
                """;
            audit.Parameters.AddWithValue("operation_id", req.OperationId);
            audit.Parameters.AddWithValue("tenant_id", req.TenantId);
            audit.Parameters.AddWithValue("actor", req.Actor);
            audit.Parameters.AddWithValue("action", auditAction);
            audit.Parameters.AddWithValue("reason", req.Reason);
            audit.Parameters.AddWithValue("outcome", outcome);
            audit.Parameters.Add(new NpgsqlParameter("error_code", NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = (object?)errorCode ?? DBNull.Value,
            });
            await audit.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static Guid? RegisteredOperationId(SchoolProvisioningState state) =>
        state.Attempts
            .Where(static attempt => attempt.Step == SchoolProvisioningStep.Reserve
                && attempt.State == "Succeeded")
            .OrderByDescending(static attempt => attempt.AttemptNo)
            .Select(static attempt => (Guid?)attempt.OperationId)
            .FirstOrDefault();

    /// <summary>
    /// Resumes an interrupted adoption. Identical to <see cref="AdoptAsync"/>:
    /// live identity, schema history and registry state are re-read first,
    /// completed stages replay without a second effect, and only missing
    /// stages run. The same operation id and payload are required. Resuming
    /// a quarantined destination (<c>Maintenance</c>) with that operation
    /// clears the quarantine on success; the operator must fix the cause
    /// that produced the final-verify failure before resuming, because the
    /// resume re-baselines from the live database.
    /// </summary>
    public Task<SchoolAdoptionResult> ResumeAsync(
        SchoolAdoptionRequest request,
        CancellationToken ct = default) =>
        AdoptAsync(request, ct);

    private async Task<(SchoolAdoptionRequest Request, SchoolAdoptionPlanResult Plan)> PlanInternalAsync(
        SchoolAdoptionRequest request,
        CancellationToken ct)
    {
        SchoolAdoptionRequest req = Validate(request);

        SchoolBaselineSnapshot baseline = await CaptureBaselineAsync(ct).ConfigureAwait(false);
        SchoolProbeFacts probe = await ReadProbeAsync(req.ExpectedDirectorUsername, ct).ConfigureAwait(false);

        SchoolAdoptionSchemaClassification schema = ClassifySchema(
            baseline.AppliedMigrationIds,
            SchoolReadinessVerifier.CompiledMigrationIds);

        SchoolConflictCheckResult conflicts;
        try
        {
            conflicts = await _registry.CheckConflictsAsync(new SchoolConflictProbe
            {
                LoginCode = req.LoginCode,
                TenantId = req.TenantId,
                TenantKind = req.TenantKind,
                SchoolCode = req.SchoolCode,
                ClusterId = req.ClusterId,
                DatabaseName = req.DatabaseName,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.RegistryUnavailable,
                "Registry conflict check could not be completed: " + Sanitize(ex));
        }

        SchoolProvisioningState? existing = null;
        try
        {
            existing = await _registry.GetProvisioningStateAsync(req.TenantId, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryStateException ex) when (ex.ErrorCode == "tenant-not-found")
        {
            existing = null;
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.RegistryUnavailable,
                "Registry state could not be read: " + ex.Message);
        }

        Guid? registeredOperationId = existing is null ? null : RegisteredOperationId(existing);

        SchoolOwnershipRules.Decision decision = SchoolOwnershipRules.Decide(
            probe.DatabaseName,
            req.DatabaseName,
            probe.IdentityIds,
            req.TenantId);

        List<string> blockers = [];
        void Block(string code)
        {
            if (!blockers.Contains(code, StringComparer.Ordinal))
            {
                blockers.Add(code);
            }
        }

        if (decision == SchoolOwnershipRules.Decision.DatabaseMismatch)
        {
            Block(SchoolAdoptionErrorCodes.DatabaseMismatch);
        }
        else if (decision == SchoolOwnershipRules.Decision.Conflict)
        {
            Block(SchoolAdoptionErrorCodes.IdentityConflict);
        }

        if (req.ExpectedOwnerRole is not null
            && !string.Equals(probe.DatabaseOwner, req.ExpectedOwnerRole, StringComparison.Ordinal))
        {
            Block(SchoolAdoptionErrorCodes.OwnerMismatch);
        }

        switch (schema.State)
        {
            case SchoolAdoptionSchemaState.EmptyHistory:
                Block(SchoolAdoptionErrorCodes.SchemaEmptyHistory);
                break;
            case SchoolAdoptionSchemaState.UnknownHistory:
                Block(SchoolAdoptionErrorCodes.SchemaUnknownHistory);
                break;
            case SchoolAdoptionSchemaState.DivergedHistory:
                Block(SchoolAdoptionErrorCodes.SchemaDiverged);
                break;
        }

        bool directeurDeferred = schema.State == SchoolAdoptionSchemaState.OlderPrefix;
        if (!directeurDeferred && (probe.ActiveDirecteurs < 1
            || (req.ExpectedDirectorUsername is not null && probe.ExpectedDirectorCount < 1)))
        {
            Block(SchoolAdoptionErrorCodes.DirecteurMissing);
        }

        if (!string.IsNullOrWhiteSpace(probe.SchoolIdentityCode)
            && req.SchoolCode is not null
            && !string.Equals(probe.SchoolIdentityCode.Trim(), req.SchoolCode, StringComparison.OrdinalIgnoreCase))
        {
            Block(SchoolAdoptionErrorCodes.SchoolCodeConflict);
        }

        bool fieldsMatchExisting = existing is not null
            && FieldsMatch(existing.Tenant, req, SchoolRegistryValidation.NormalizeLoginCode(req.LoginCode));
        foreach (SchoolTargetConflict conflict in conflicts.Conflicts)
        {
            // Every conflict kind points at the tenant row that owns the
            // probed identity; when that row is this tenant with matching
            // fields, the conflict is the already-recorded registration
            // itself (idempotent replay/resume), not a foreign owner.
            bool isSelfRegistration = conflict.ExistingTenantId == req.TenantId
                && fieldsMatchExisting;
            if (!isSelfRegistration)
            {
                Block(SchoolAdoptionErrorCodes.RegistryConflict);
                break;
            }
        }

        bool isQuarantined = existing?.Tenant.Status == StatusMaintenance;
        if (existing is not null)
        {
            if (existing.Tenant.Status is not (StatusProvisioning or StatusMaintenance))
            {
                Block(SchoolAdoptionErrorCodes.NotProvisioning);
            }
            else if (!fieldsMatchExisting)
            {
                Block(SchoolAdoptionErrorCodes.PayloadConflict);
            }
            else if (registeredOperationId is null)
            {
                Block(SchoolAdoptionErrorCodes.RegistryConflict);
            }
            else if (registeredOperationId.Value != req.OperationId)
            {
                Block(SchoolAdoptionErrorCodes.AlreadyRegisteredOtherOperation);
                if (isQuarantined)
                {
                    // A quarantined destination stays blocked for every
                    // operation except the one that registered it (which
                    // resumes and clears the quarantine on success).
                    Block(SchoolAdoptionErrorCodes.Quarantined);
                }
            }
            // Same operation, matching fields, status Maintenance: this is
            // the quarantined-resume path. It is not a blocker; a
            // successful resume clears the quarantine, a failed one
            // leaves the destination quarantined.
        }

        var preliminaryPlan = new SchoolAdoptionPlanResult(
            TenantId: req.TenantId,
            OperationId: req.OperationId,
            LoginCodeNormalized: SchoolRegistryValidation.NormalizeLoginCode(req.LoginCode),
            DatabaseName: req.DatabaseName,
            ActualDatabaseName: probe.DatabaseName,
            DatabaseOwner: probe.DatabaseOwner,
            CurrentUser: probe.CurrentUser,
            SessionUser: probe.SessionUser,
            IdentityIds: probe.IdentityIds,
            IdentityDecision: decision.ToString(),
            SchemaState: schema.State,
            AppliedMigrationIds: baseline.AppliedMigrationIds,
            PendingMigrationIds: schema.PendingMigrationIds,
            ExpectedHeadMigrationId: schema.ExpectedHeadMigrationId,
            ActiveDirecteurs: probe.ActiveDirecteurs,
            DirecteurCheckDeferred: directeurDeferred,
            TotalUsers: TotalUsers(baseline),
            Baseline: baseline,
            RegistryConflicts: conflicts.Conflicts,
            ExistingTenant: existing?.Tenant,
            RegisteredOperationId: registeredOperationId,
            AlreadyRegistered: existing is not null,
            IsQuarantined: isQuarantined,
            CanAdopt: blockers.Count == 0,
            Blockers: blockers)
        {
            DraftsUsed = req.DraftsUsed == true,
            LegacyDraftInstitutionId = req.LegacyDraftInstitutionId,
            ExpectedDirectorUsername = req.ExpectedDirectorUsername,
            ExpectedRuntimeRole = req.ExpectedRuntimeRole,
            SchoolIdentityCode = probe.SchoolIdentityCode,
            SchoolCodeNormalized = req.SchoolCode,
            TenantKind = req.TenantKind.ToString(),
            ClusterId = req.ClusterId,
            DisplayName = req.DisplayName,
            CredentialRef = req.CredentialRef,
            ExpectedOwnerRole = req.ExpectedOwnerRole,
        };
        SchoolAdoptionPlanResult plan = preliminaryPlan with
        {
            TargetBindingDigest = SchoolAdoptionPreviewBinding.ComputeTargetBindingDigest(preliminaryPlan),
            PreviewDigest = SchoolAdoptionPreviewBinding.ComputePreviewDigest(preliminaryPlan),
        };
        return (req, plan);
    }

    private async Task<SchoolBaselineSnapshot> CaptureBaselineAsync(CancellationToken ct)
    {
        try
        {
            return await SchoolBaseline.CaptureAsync(_schoolConnectionString, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            // SchoolBaseline messages already carry only the PostgreSQL state.
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.BaselineUnavailable,
                "School baseline could not be captured read-only: " + ex.Message);
        }
    }

    private sealed record SchoolProbeFacts(
        string DatabaseName,
        string CurrentUser,
        string SessionUser,
        string DatabaseOwner,
        IReadOnlyList<Guid> IdentityIds,
        long ActiveDirecteurs,
        long ExpectedDirectorCount,
        string? SchoolIdentityCode);

    private async Task<SchoolProbeFacts> ReadProbeAsync(string? expectedDirectorUsername, CancellationToken ct)
    {
        try
        {
            await using NpgsqlConnection connection = SchoolConnections.Create(_schoolConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);

            await using NpgsqlCommand facts = connection.CreateCommand();
            facts.CommandText = """
                SELECT current_database(), current_user, session_user,
                       (SELECT r.rolname FROM pg_database d
                         JOIN pg_roles r ON r.oid = d.datdba
                         WHERE d.datname = current_database());
                """;
            await using NpgsqlDataReader reader = await facts.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            string databaseName = reader.GetString(0);
            string currentUser = reader.GetString(1);
            string sessionUser = reader.GetString(2);
            string owner = reader.GetString(3);
            await reader.CloseAsync();

            List<Guid> identityIds = [];
            await using (NpgsqlCommand exists = connection.CreateCommand())
            {
                exists.CommandText = "SELECT to_regclass('school_identity.identity') IS NOT NULL;";
                if (await exists.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
                {
                    identityIds = await SchoolTenantIdentity
                        .ReadIdentityIdsAsync(connection, transaction: null, ct)
                        .ConfigureAwait(false);
                }
            }

            long directeurs = await ScalarLongAsync(
                connection,
                """
                SELECT count(*) FROM public.users
                WHERE role = 'directeur' AND NOT disabled
                  AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                """,
                ct).ConfigureAwait(false);

            long expectedDirectorCount = directeurs;
            if (!string.IsNullOrWhiteSpace(expectedDirectorUsername))
            {
                await using NpgsqlCommand dirCommand = connection.CreateCommand();
                dirCommand.CommandText = """
                    SELECT count(*) FROM public.users
                    WHERE name = @director_name AND role = 'directeur' AND NOT disabled
                      AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                    """;
                dirCommand.Parameters.AddWithValue("director_name", expectedDirectorUsername.Trim());
                expectedDirectorCount = Convert.ToInt64(
                    await dirCommand.ExecuteScalarAsync(ct).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
            }

            string? schoolIdentityCode = null;
            await using (NpgsqlCommand idExists = connection.CreateCommand())
            {
                idExists.CommandText = "SELECT to_regclass('public.school_identity') IS NOT NULL;";
                if (await idExists.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
                {
                    await using NpgsqlCommand codeCommand = connection.CreateCommand();
                    codeCommand.CommandText = "SELECT value FROM public.school_identity WHERE key = 'school_code' LIMIT 1;";
                    object? rawCode = await codeCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    if (rawCode is string text && !string.IsNullOrWhiteSpace(text))
                    {
                        schoolIdentityCode = text.Trim();
                    }
                }
            }

            return new SchoolProbeFacts(
                databaseName, currentUser, sessionUser, owner, identityIds,
                directeurs, expectedDirectorCount, schoolIdentityCode);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.ConnectionFailed,
                "School database probe could not be completed: " + Sanitize(ex));
        }
    }

    private async Task<long> CountActiveDirecteursAsync(string? expectedDirectorUsername, CancellationToken ct)
    {
        try
        {
            await using NpgsqlConnection connection = SchoolConnections.Create(_schoolConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(expectedDirectorUsername))
            {
                await using NpgsqlCommand command = connection.CreateCommand();
                command.CommandText = """
                    SELECT count(*) FROM public.users
                    WHERE name = @director_name AND role = 'directeur' AND NOT disabled
                      AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                    """;
                command.Parameters.AddWithValue("director_name", expectedDirectorUsername.Trim());
                return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            return await ScalarLongAsync(
                connection,
                """
                SELECT count(*) FROM public.users
                WHERE role = 'directeur' AND NOT disabled
                  AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                """,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.ConnectionFailed,
                "Active directeur check could not be completed: " + Sanitize(ex));
        }
    }

    private static async Task<long> ScalarLongAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static bool FieldsMatch(
        SchoolTenantSnapshot tenant,
        SchoolAdoptionRequest req,
        string normalizedLoginCode)
    {
        string? schoolCode = SchoolRegistryValidation.NormalizeSchoolCode(req.SchoolCode);
        return string.Equals(tenant.LoginCodeNormalized, normalizedLoginCode, StringComparison.Ordinal)
            && string.Equals(tenant.TenantKind, req.TenantKind.ToString(), StringComparison.Ordinal)
            && string.Equals(tenant.SchoolCodeNormalized, schoolCode, StringComparison.OrdinalIgnoreCase)
            && string.Equals(tenant.ClusterId, req.ClusterId, StringComparison.Ordinal)
            && string.Equals(tenant.DatabaseName, req.DatabaseName, StringComparison.Ordinal)
            && string.Equals(tenant.DisplayName, req.DisplayName, StringComparison.Ordinal)
            && string.Equals(tenant.CredentialRef, req.CredentialRef, StringComparison.Ordinal);
    }

    private static byte[] ManifestDigest(SchoolAdoptionRequest req)
    {
        string canonical = string.Join(
            "\u001f",
            req.TenantId.ToString("N"),
            req.OperationId.ToString("N"),
            SchoolRegistryValidation.NormalizeLoginCode(req.LoginCode),
            req.TenantKind.ToString(),
            SchoolRegistryValidation.NormalizeSchoolCode(req.SchoolCode) ?? string.Empty,
            req.SchoolCodeVerifiedAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            req.DisplayName,
            req.ClusterId,
            req.DatabaseName,
            req.CredentialRef,
            req.Actor,
            req.Reason,
            req.ExpectedOwnerRole ?? string.Empty,
            req.SchoolYear ?? string.Empty,
            req.DraftsUsed?.ToString() ?? string.Empty,
            req.LegacyDraftInstitutionId?.ToString("N") ?? string.Empty,
            req.ExpectedRuntimeRole ?? string.Empty,
            req.ExpectedDirectorUsername ?? string.Empty);
        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }

    private static SchoolAdoptionRequest Validate(SchoolAdoptionRequest request)
    {
        Guid tenantId;
        try
        {
            Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
            tenantId = SchoolRegistryValidation.RequireId(request.TenantId, "TenantId");
            string loginCode = SchoolRegistryValidation.NormalizeLoginCode(request.LoginCode);
            SchoolRegistryValidation.RequireDefined(request.TenantKind, "TenantKind");
            string? schoolCode = SchoolRegistryValidation.NormalizeSchoolCode(request.SchoolCode);
            if (request.TenantKind == SchoolTenantKind.Production
                && (schoolCode is null || request.SchoolCodeVerifiedAtUtc is null))
            {
                throw new ArgumentException(
                    "A production adoption requires an official school code and its verification moment.");
            }

            if (request.TenantKind == SchoolTenantKind.Production
                && (request.SchoolCodeVerifiedAtUtc == default(DateTimeOffset)
                    || request.SchoolCodeVerifiedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5)))
            {
                throw new ArgumentException(
                    "A production adoption requires a non-future official school code verification timestamp.");
            }

            string displayName = SchoolRegistryValidation.RequireText(request.DisplayName, "DisplayName", "display name");
            string clusterId = SchoolRegistryValidation.RequireText(request.ClusterId, "ClusterId", "cluster");
            string databaseName = SchoolRegistryValidation.RequireText(request.DatabaseName, "DatabaseName", "database");
            if (databaseName.Length > 63
                || databaseName.Any(static ch => !(char.IsAsciiLetterOrDigit(ch) || ch == '_')))
            {
                throw new ArgumentException("DatabaseName must be a plain PostgreSQL identifier of at most 63 characters.");
            }

            string credentialRef = SchoolRegistryValidation.RequireText(request.CredentialRef, "CredentialRef", "credential reference");
            (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
            string? ownerRole = string.IsNullOrWhiteSpace(request.ExpectedOwnerRole)
                ? null
                : request.ExpectedOwnerRole.Trim();
            string? runtimeRole = string.IsNullOrWhiteSpace(request.ExpectedRuntimeRole)
                ? null
                : request.ExpectedRuntimeRole.Trim();
            string? directorUsername = string.IsNullOrWhiteSpace(request.ExpectedDirectorUsername)
                ? null
                : request.ExpectedDirectorUsername.Trim();

            if (request.RequireExplicitDraftIdentityCheck && request.DraftsUsed is null)
            {
                throw new SchoolAdoptionException(
                    SchoolAdoptionErrorCodes.DraftInstitutionMissing,
                    "Explicit declaration of whether legacy drafts (InstitutionId) were used is required.");
            }

            if (request.DraftsUsed == true)
            {
                if (request.LegacyDraftInstitutionId is null || request.LegacyDraftInstitutionId == Guid.Empty)
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.DraftInstitutionMissing,
                        "When legacy drafts are used, LegacyDraftInstitutionId must be supplied and match TenantId; no replacement id is generated.");
                }

                if (request.LegacyDraftInstitutionId.Value != tenantId)
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.DraftInstitutionMismatch,
                        "LegacyDraftInstitutionId does not match the permanent TenantId; refusing adoption.");
                }
            }
            else if (request.LegacyDraftInstitutionId is Guid suppliedDraftId)
            {
                if (suppliedDraftId == Guid.Empty || suppliedDraftId != tenantId)
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.DraftInstitutionMismatch,
                        "Supplied LegacyDraftInstitutionId does not match the permanent TenantId; refusing adoption.");
                }
            }

            if (ownerRole is not null && runtimeRole is not null
                && string.Equals(ownerRole, runtimeRole, StringComparison.OrdinalIgnoreCase))
            {
                throw new SchoolAdoptionException(
                    SchoolAdoptionErrorCodes.RoleSeparationViolation,
                    "Owner role and runtime role must be distinct.");
            }

            if (request.RequireStrictProductionChecks)
            {
                if (request.TenantKind != SchoolTenantKind.Production)
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.InvalidRequest,
                        "Production adoption requires TenantKind = Production.");
                }

                if (string.Equals(clusterId, "local-synthetic", StringComparison.OrdinalIgnoreCase))
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.InvalidRequest,
                        "Production adoption refuses the local-synthetic cluster identifier.");
                }

                if (ownerRole is null || runtimeRole is null)
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.RoleSeparationViolation,
                        "Production adoption requires both ExpectedOwnerRole and ExpectedRuntimeRole.");
                }

                if (directorUsername is null)
                {
                    throw new SchoolAdoptionException(
                        SchoolAdoptionErrorCodes.DirecteurMissing,
                        "Production adoption requires ExpectedDirectorUsername for the existing active directeur.");
                }
            }

            return request with
            {
                OperationId = operationId,
                TenantId = tenantId,
                LoginCode = loginCode,
                SchoolCode = schoolCode,
                DisplayName = displayName,
                ClusterId = clusterId,
                DatabaseName = databaseName,
                CredentialRef = credentialRef,
                Actor = actor,
                Reason = reason,
                ExpectedOwnerRole = ownerRole,
                ExpectedRuntimeRole = runtimeRole,
                ExpectedDirectorUsername = directorUsername,
            };
        }
        catch (SchoolAdoptionException)
        {
            throw;
        }
        catch (ArgumentException ex)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.InvalidRequest,
                "Adoption request is invalid: " + ex.Message);
        }
    }

    private static bool SequenceEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        left is null || right is null
            ? left is null && right is null
            : left.SequenceEqual(right);

    private static string Sanitize(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL error {pg.SqlState}.");
            }

            if (current is NpgsqlException npg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}).");
            }
        }

        return $"{ex.GetType().Name}.";
    }
}
