using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pencil2.Migrator.Schools.Database;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;

namespace Pencil2.Migrator.Schools.Adoption;

/// <summary>
/// Deterministic secret-free digest binding for <c>adopt --plan</c> previews
/// and execution/resume checks. Ensures that an operator-approved preview
/// matches the live target database, owner, runtime role, codes, drafts
/// institution id, and existing directeur before any adoption write runs.
/// </summary>
public static class SchoolAdoptionPreviewBinding
{
    /// <summary>
    /// Computes the SHA-256 hex digest of the immutable target/identity/draft
    /// fields from <paramref name="plan"/>.
    /// </summary>
    public static string ComputeTargetBindingDigest(SchoolAdoptionPlanResult plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string canonical = string.Join(
            "\u001f",
            plan.TenantId.ToString("N"),
            plan.OperationId.ToString("N"),
            plan.LoginCodeNormalized,
            plan.TenantKind ?? string.Empty,
            plan.SchoolCodeNormalized ?? string.Empty,
            plan.DisplayName ?? string.Empty,
            plan.ClusterId ?? string.Empty,
            plan.DatabaseName,
            plan.ActualDatabaseName,
            plan.DatabaseOwner,
            plan.ExpectedOwnerRole ?? string.Empty,
            plan.ExpectedRuntimeRole ?? string.Empty,
            plan.CredentialRef ?? string.Empty,
            plan.DraftsUsed.ToString(),
            plan.LegacyDraftInstitutionId?.ToString("N") ?? string.Empty,
            plan.ExpectedDirectorUsername ?? string.Empty,
            plan.SchoolIdentityCode ?? string.Empty);
        return Sha256Hex(canonical);
    }

    /// <summary>
    /// Computes the SHA-256 hex digest of the full read-only preview snapshot.
    /// </summary>
    public static string ComputePreviewDigest(SchoolAdoptionPlanResult plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string canonical = string.Join(
            "\u001f",
            ComputeTargetBindingDigest(plan),
            plan.SchemaState.ToString(),
            plan.ExpectedHeadMigrationId,
            plan.Baseline.SchemaFingerprint,
            string.Join(",", plan.AppliedMigrationIds),
            string.Join(",", plan.PendingMigrationIds),
            plan.IdentityDecision,
            string.Join(",", plan.IdentityIds.Select(static id => id.ToString("N"))),
            plan.ActiveDirecteurs.ToString(CultureInfo.InvariantCulture),
            plan.TotalUsers.ToString(CultureInfo.InvariantCulture),
            plan.CanAdopt.ToString());
        return Sha256Hex(canonical);
    }

    /// <summary>
    /// Verifies that <paramref name="approvedPreview"/> is internally
    /// consistent, passed readiness (<c>CanAdopt</c>), and matches
    /// <paramref name="livePlan"/> (allowing only deterministic resume
    /// progression for the same <see cref="SchoolAdoptionRequest.OperationId"/>).
    /// Throws <see cref="SchoolAdoptionException"/> with
    /// <see cref="SchoolAdoptionErrorCodes.PreviewMismatch"/> before any write.
    /// </summary>
    public static void VerifyPreviewMatches(
        SchoolAdoptionPlanResult approvedPreview,
        SchoolAdoptionPlanResult livePlan,
        SchoolAdoptionRequest request)
    {
        ArgumentNullException.ThrowIfNull(approvedPreview);
        ArgumentNullException.ThrowIfNull(livePlan);
        ArgumentNullException.ThrowIfNull(request);

        string expectedTargetDigest = ComputeTargetBindingDigest(approvedPreview);
        string expectedPreviewDigest = ComputePreviewDigest(approvedPreview);
        if (string.IsNullOrWhiteSpace(approvedPreview.TargetBindingDigest)
            || string.IsNullOrWhiteSpace(approvedPreview.PreviewDigest)
            || !string.Equals(approvedPreview.TargetBindingDigest, expectedTargetDigest, StringComparison.Ordinal)
            || !string.Equals(approvedPreview.PreviewDigest, expectedPreviewDigest, StringComparison.Ordinal))
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.PreviewMismatch,
                "The supplied adoption preview report failed self-integrity verification; re-run adopt --plan.");
        }

        if (!approvedPreview.CanAdopt)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.PreviewMismatch,
                "The supplied adoption preview report was blocked (CanAdopt=false) and cannot authorize writes.");
        }

        if (!string.Equals(livePlan.TargetBindingDigest, approvedPreview.TargetBindingDigest, StringComparison.Ordinal))
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.PreviewMismatch,
                "Live destination, owner, code, drafts identity, or manifest facts no longer match the approved preview.");
        }

        bool identityStampedOnResume = livePlan.IdentityIds.Count == 1
            && livePlan.IdentityIds[0] == request.TenantId
            && approvedPreview.IdentityIds.Count == 0;
        bool reservedOnResume = livePlan.RegisteredOperationId == request.OperationId
            && approvedPreview.RegisteredOperationId is null;
        bool schemaUpgradedOnResume = approvedPreview.SchemaState == SchoolAdoptionSchemaState.OlderPrefix
            && livePlan.SchemaState == SchoolAdoptionSchemaState.AtHead;
        bool isResumeState = identityStampedOnResume || reservedOnResume || schemaUpgradedOnResume;

        if (!isResumeState)
        {
            if (!string.Equals(livePlan.PreviewDigest, approvedPreview.PreviewDigest, StringComparison.Ordinal))
            {
                throw new SchoolAdoptionException(
                    SchoolAdoptionErrorCodes.PreviewMismatch,
                    "Live database state changed after the approved adoption preview; re-run adopt --plan before executing.");
            }

            return;
        }

        if (livePlan.SchemaState != approvedPreview.SchemaState && !schemaUpgradedOnResume)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.PreviewMismatch,
                "Live schema state diverged unexpectedly since the approved preview.");
        }

        if (!schemaUpgradedOnResume
            && !string.Equals(livePlan.Baseline.SchemaFingerprint, approvedPreview.Baseline.SchemaFingerprint, StringComparison.Ordinal))
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.PreviewMismatch,
                "Live schema fingerprint changed since the approved preview without an authorized schema upgrade.");
        }

        if (!SchoolAdoptionService.CountsPreserved(approvedPreview.Baseline, livePlan.Baseline))
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.PreviewMismatch,
                "Live business or user counts changed since the approved preview.");
        }

        if (livePlan.ActiveDirecteurs < 1)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.DirecteurMissing,
                "No active directeur remains in the school database during resume.");
        }
    }

    private static string Sha256Hex(string canonical) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
}

/// <summary>
/// Request inputs for the production adoption lifecycle (preview, adopt,
/// verify, activate, pre-write rollback, suspend, reactivate, credential rotation).
/// </summary>
public sealed record SchoolProductionAdoptionRequest
{
    /// <summary>Core adoption request (must have strict production &amp; draft checks enabled).</summary>
    public required SchoolAdoptionRequest Adoption { get; init; }

    /// <summary>
    /// Restricted runtime-role connection string for <c>verify</c>/<c>activate</c>/<c>reactivate</c>.
    /// Optional during <c>adopt --plan</c>, <c>adopt</c>, <c>rollback</c>, <c>suspend</c>, and <c>rotate-credential</c>.
    /// </summary>
    public string? RuntimeConnectionString { get; init; }

    /// <summary>Fully qualified path to backup evidence (<c>backup.sh</c> directory or <c>.dump.age.meta.json</c>).</summary>
    public string? BackupEvidencePath { get; init; }

    /// <summary>Optional clock for deterministic tests; defaults to <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider? Clock { get; init; }
}

/// <summary>One independent check from adoption readiness verification.</summary>
public sealed record SchoolAdoptionVerificationCheck(string Name, bool Passed, string Detail);

/// <summary>Outcome of verifying an adopted destination prior to activation.</summary>
public sealed record SchoolAdoptionVerifyResult(
    Guid TenantId,
    Guid OperationId,
    bool Passed,
    string Status,
    IReadOnlyList<SchoolAdoptionVerificationCheck> Checks,
    IReadOnlyList<string> Errors,
    SchoolBaselineSnapshot? Baseline,
    long TotalUsers,
    long ActiveDirecteurs);

/// <summary>Outcome of activating an adopted destination with its existing directeur.</summary>
public sealed record SchoolAdoptionActivateResult(
    Guid TenantId,
    Guid OperationId,
    string Status,
    bool IsReplay,
    long RegistryRevision,
    long AccessGeneration,
    string SchemaVersion,
    DateTimeOffset VerifiedAtUtc,
    long TotalUsers,
    long ActiveDirecteurs);

/// <summary>Outcome of disabling the registry destination on pre-write rollback.</summary>
public sealed record SchoolAdoptionRollbackResult(
    Guid TenantId,
    Guid OperationId,
    bool RegistryDestinationFound,
    bool RoutingActive,
    string? RegistryStatus,
    long? AccessGeneration,
    bool IdentityPreserved,
    long TotalUsers,
    long ActiveDirecteurs,
    bool IsReplay);

/// <summary>
/// Orchestrates the separate production adoption lifecycle for an existing
/// school database (School A):
/// <list type="number">
/// <item><see cref="PreviewAsync"/> (<c>adopt --plan</c>): strictly read-only preview validating target, owner, runtime role separation, official school code, legacy drafts <c>InstitutionId</c>, existing <c>directeur</c>, schema, and registry conflicts.</item>
/// <item><see cref="AdoptWithPreviewAsync"/> (<c>adopt</c>/<c>resume</c>): requires a matching approved preview before any write, upgrades older schema if needed, stamps permanent <c>TenantId</c>, reserves in <c>Provisioning</c>, and preserves every user account and password hash.</item>
/// <item><see cref="VerifyAdoptedAsync"/> (<c>verify</c>): verifies permanent/draft identity, codes, destination, runtime role grants via a real runtime connection, existing <c>directeur</c>, backup evidence, and storage root, recording the <c>Verify</c> step in the registry.</item>
/// <item><see cref="ActivateAdoptedAsync"/> (<c>activate</c>): re-verifies readiness live and activates <c>Provisioning → Active</c> with the existing <c>directeur</c>, creating or modifying zero accounts.</item>
/// <item><see cref="RollbackBeforeWritesAsync"/> (<c>rollback</c>): before general writes open, disables the registry destination (<c>Suspended</c>, raising <c>access_generation</c>), verifies <c>registry.routing</c> is inactive, and leaves all accounts and <c>school_identity.identity</c> intact.</item>
/// </list>
/// </summary>
public sealed class SchoolProductionAdoptionService(
    string registryConnectionString,
    string schoolProvisioningConnectionString,
    string? maintenanceAdminConnectionString = null,
    Action<string>? checkpoint = null,
    SchoolSetupService? setup = null)
{
    private readonly string _registryConnectionString = registryConnectionString;
    private readonly string _schoolConnectionString = schoolProvisioningConnectionString;
    private readonly string _maintenanceConnectionString = maintenanceAdminConnectionString ?? schoolProvisioningConnectionString;
    private readonly SchoolRegistry _registry = new(registryConnectionString);
    private readonly SchoolAdoptionService _adoption = new(
        registryConnectionString, schoolProvisioningConnectionString, checkpoint, setup);

    /// <summary>Strictly read-only production preview (<c>adopt --plan</c>).</summary>
    public Task<SchoolAdoptionPlanResult> PreviewAsync(
        SchoolProductionAdoptionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        return _adoption.PlanAsync(strict, ct);
    }

    /// <summary>
    /// Executes or resumes adoption after verifying that <paramref name="approvedPreview"/>
    /// matches the live database, destination, codes, drafts id, and director.
    /// </summary>
    public async Task<SchoolAdoptionResult> AdoptWithPreviewAsync(
        SchoolProductionAdoptionRequest request,
        SchoolAdoptionPlanResult approvedPreview,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approvedPreview);

        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        SchoolAdoptionPlanResult livePlan = await _adoption.PlanAsync(strict, ct).ConfigureAwait(false);
        SchoolAdoptionPreviewBinding.VerifyPreviewMatches(approvedPreview, livePlan, strict);
        return await _adoption.AdoptAsync(strict, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies an adopted <c>Provisioning</c> destination across identity,
    /// drafts id, official code, destination, runtime grants, existing
    /// directeur, backup evidence, and storage root, recording the
    /// <see cref="SchoolProvisioningStep.Verify"/> step result in the registry.
    /// </summary>
    public async Task<SchoolAdoptionVerifyResult> VerifyAdoptedAsync(
        SchoolProductionAdoptionRequest request,
        Guid? verifyOperationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        Guid stepOpId = verifyOperationId ?? Guid.NewGuid();
        if (stepOpId == Guid.Empty)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.InvalidRequest,
                "Verify operation id must not be empty.");
        }

        try
        {
            await _registry.BeginAdoptedVerifyAsync(new SchoolStepExecutionRequest
            {
                OperationId = stepOpId,
                TenantId = strict.TenantId,
                Step = SchoolProvisioningStep.Verify,
                Actor = strict.Actor,
                Reason = strict.Reason,
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }

        SchoolAdoptionVerifyResult result;
        try
        {
            result = await VerifyDestinationReadinessAsync(
                request with { Adoption = strict },
                expectedRegistryStatus: "Provisioning",
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var sanitized = SchoolRegistryErrors.Sanitize(ex);
            try
            {
                await _registry.FailAdoptedVerifyAsync(new SchoolStepFailureRequest
                {
                    OperationId = stepOpId,
                    TenantId = strict.TenantId,
                    Step = SchoolProvisioningStep.Verify,
                    Actor = strict.Actor,
                    Reason = strict.Reason,
                    ErrorCode = sanitized.ErrorCode,
                    ErrorDetail = sanitized.Detail,
                }, ct).ConfigureAwait(false);
            }
            catch (SchoolRegistryException)
            {
                // Preserve the primary verification exception.
            }

            throw;
        }

        try
        {
            if (result.Passed)
            {
                await _registry.CompleteAdoptedVerifyAsync(new SchoolStepExecutionRequest
                {
                    OperationId = stepOpId,
                    TenantId = strict.TenantId,
                    Step = SchoolProvisioningStep.Verify,
                    Actor = strict.Actor,
                    Reason = strict.Reason,
                }, ct).ConfigureAwait(false);
            }
            else
            {
                string failureSlug = DetermineVerifyFailureSlug(result.Checks);
                string? detail = SchoolRegistryErrors.SanitizeDetail(string.Join("; ", result.Errors));
                await _registry.FailAdoptedVerifyAsync(new SchoolStepFailureRequest
                {
                    OperationId = stepOpId,
                    TenantId = strict.TenantId,
                    Step = SchoolProvisioningStep.Verify,
                    Actor = strict.Actor,
                    Reason = strict.Reason,
                    ErrorCode = failureSlug,
                    ErrorDetail = detail,
                }, ct).ConfigureAwait(false);
            }
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }

        return result;
    }

    /// <summary>
    /// Activates an already-verified adopted school (<c>Provisioning → Active</c>)
    /// with its existing <c>directeur</c>. Requires a prior succeeded
    /// <see cref="SchoolProvisioningStep.Verify"/> step AND re-verifies all
    /// checks live before updating the registry. Never creates or alters accounts.
    /// </summary>
    public async Task<SchoolAdoptionActivateResult> ActivateAdoptedAsync(
        SchoolProductionAdoptionRequest request,
        Guid? activationOperationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        Guid activateOpId = activationOperationId ?? Guid.NewGuid();
        if (activateOpId == Guid.Empty)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.InvalidRequest,
                "Activation operation id must not be empty.");
        }

        SchoolProvisioningState state;
        try
        {
            state = await _registry.GetProvisioningStateAsync(strict.TenantId, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }

        SchoolStepAttempt? latestVerify = state.Attempts
            .Where(static a => a.Step == SchoolProvisioningStep.Verify)
            .OrderByDescending(static a => a.AttemptNo)
            .FirstOrDefault();
        if (latestVerify is null || latestVerify.State != "Succeeded")
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.VerifyFailed,
                "Adopted activation requires a current succeeded Verify step before activation.");
        }

        SchoolAdoptionVerifyResult liveVerify = await VerifyDestinationReadinessAsync(
            request with { Adoption = strict },
            expectedRegistryStatus: "Provisioning",
            ct).ConfigureAwait(false);
        if (!liveVerify.Passed)
        {
            string slug = DetermineVerifyFailureSlug(liveVerify.Checks);
            throw new SchoolAdoptionException(
                slug,
                "Adopted activation refused because live readiness verification failed: "
                + string.Join("; ", liveVerify.Errors),
                liveVerify.Errors);
        }

        TimeProvider clock = request.Clock ?? TimeProvider.System;
        DateTimeOffset verifiedAtUtc = clock.GetUtcNow();
        string expectedHead = SchoolReadinessVerifier.CompiledMigrationIds
            .Order(StringComparer.Ordinal).Last();

        SchoolOperationResult activated;
        try
        {
            activated = await _registry.ActivateAdoptedAsync(new SchoolAdoptedActivationRequest
            {
                OperationId = activateOpId,
                TenantId = strict.TenantId,
                Actor = strict.Actor,
                Reason = strict.Reason,
                SchemaVersion = expectedHead,
                VerifiedAtUtc = verifiedAtUtc,
                ExistingDirecteurVerified = true,
                ActiveDirecteurCount = checked((int)liveVerify.ActiveDirecteurs),
                GrantsVerified = true,
                BackupVerified = true,
                DraftIdentityVerified = true,
                ExpectedRevision = state.Tenant.Revision,
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }

        return new SchoolAdoptionActivateResult(
            TenantId: activated.TenantId,
            OperationId: activated.OperationId,
            Status: activated.Status is "Succeeded" ? activated.Tenant.Status : activated.Status,
            IsReplay: activated.IsReplay,
            RegistryRevision: activated.Tenant.Revision,
            AccessGeneration: activated.Tenant.AccessGeneration,
            SchemaVersion: activated.Tenant.SchemaVersion ?? expectedHead,
            VerifiedAtUtc: activated.Tenant.VerifiedAtUtc ?? verifiedAtUtc,
            TotalUsers: liveVerify.TotalUsers,
            ActiveDirecteurs: liveVerify.ActiveDirecteurs);
    }

    /// <summary>
    /// Disables the registry destination during a pre-write rollback
    /// (<c>writesOpened == false</c>), raising <c>access_generation</c>,
    /// verifying <c>registry.routing</c> is not <c>Active</c>, and confirming
    /// that existing user accounts and <c>school_identity.identity</c> remain
    /// untouched.
    /// </summary>
    public async Task<SchoolAdoptionRollbackResult> RollbackBeforeWritesAsync(
        SchoolProductionAdoptionRequest request,
        bool writesOpened,
        Guid? rollbackOperationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        if (writesOpened)
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.RollbackWritesAlreadyOpened,
                "Pre-write rollback is forbidden after general writes have opened.");
        }

        Guid rollbackOpId = rollbackOperationId ?? Guid.NewGuid();
        SchoolPreWriteRollbackResult disabled;
        try
        {
            disabled = await _registry.DisableForPreWriteRollbackAsync(new SchoolPreWriteRollbackRequest
            {
                OperationId = rollbackOpId,
                TenantId = strict.TenantId,
                Actor = strict.Actor,
                Reason = strict.Reason,
                WritesOpened = false,
                AdoptionOperationId = strict.OperationId,
                ClusterId = strict.ClusterId,
                DatabaseName = strict.DatabaseName,
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }

        // Confirm directly from the school database (read-only) that identity
        // and user accounts were never deleted by the rollback.
        (bool identityPreserved, long totalUsers, long activeDirecteurs) =
            await ReadPreservationFactsAsync(strict.TenantId, strict.ExpectedDirectorUsername, ct).ConfigureAwait(false);

        return new SchoolAdoptionRollbackResult(
            TenantId: strict.TenantId,
            OperationId: disabled.OperationId,
            RegistryDestinationFound: disabled.RegistryDestinationFound,
            RoutingActive: disabled.RoutingActive,
            RegistryStatus: disabled.Status,
            AccessGeneration: disabled.AccessGeneration,
            IdentityPreserved: identityPreserved,
            TotalUsers: totalUsers,
            ActiveDirecteurs: activeDirecteurs,
            IsReplay: disabled.IsReplay);
    }

    /// <summary>Suspends an <c>Active</c> adopted tenant (raising <c>access_generation</c>).</summary>
    public async Task<SchoolOperationResult> SuspendAdoptedAsync(
        SchoolProductionAdoptionRequest request,
        Guid? suspendOperationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        try
        {
            return await _registry.SuspendAsync(new SchoolSuspendRequest
            {
                OperationId = suspendOperationId ?? Guid.NewGuid(),
                TenantId = strict.TenantId,
                Actor = strict.Actor,
                Reason = strict.Reason,
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }
    }

    /// <summary>
    /// Re-verifies destination readiness (grants, identity, codes, directeur,
    /// backup, storage) and reactivates a <c>Suspended</c> adopted tenant.
    /// </summary>
    public async Task<SchoolOperationResult> ReactivateAdoptedAsync(
        SchoolProductionAdoptionRequest request,
        Guid? reactivateOperationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        SchoolAdoptionVerifyResult liveVerify = await VerifyDestinationReadinessAsync(
            request with { Adoption = strict },
            expectedRegistryStatus: "Suspended",
            ct).ConfigureAwait(false);
        if (!liveVerify.Passed)
        {
            string slug = DetermineVerifyFailureSlug(liveVerify.Checks);
            throw new SchoolAdoptionException(
                slug,
                "Reactivation refused because live verification failed: " + string.Join("; ", liveVerify.Errors),
                liveVerify.Errors);
        }

        try
        {
            return await _registry.ReactivateAsync(new SchoolReactivateRequest
            {
                OperationId = reactivateOperationId ?? Guid.NewGuid(),
                TenantId = strict.TenantId,
                Actor = strict.Actor,
                Reason = strict.Reason,
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }
    }

    /// <summary>Rotates the tenant credential reference and increments <c>credential_version</c>.</summary>
    public async Task<SchoolRotateCredentialResult> RotateCredentialAsync(
        SchoolProductionAdoptionRequest request,
        string newCredentialRef,
        Guid? rotateOperationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        if (string.IsNullOrWhiteSpace(newCredentialRef))
        {
            throw new SchoolAdoptionException(
                SchoolAdoptionErrorCodes.InvalidRequest,
                "NewCredentialRef is required for credential rotation.");
        }

        try
        {
            return await _registry.RotateCredentialAsync(new SchoolRotateCredentialRequest
            {
                OperationId = rotateOperationId ?? Guid.NewGuid(),
                TenantId = strict.TenantId,
                NewCredentialRef = newCredentialRef.Trim(),
                Actor = strict.Actor,
                Reason = strict.Reason,
            }, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex)
        {
            throw new SchoolAdoptionException(ex.ErrorCode, ex.Message);
        }
    }

    /// <summary>
    /// Runs every read-only verification check required before activation or
    /// reactivation without modifying any database or user account.
    /// </summary>
    public async Task<SchoolAdoptionVerifyResult> VerifyDestinationReadinessAsync(
        SchoolProductionAdoptionRequest request,
        string expectedRegistryStatus = "Provisioning",
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        SchoolAdoptionRequest strict = NormalizeStrictRequest(request.Adoption);
        TimeProvider clock = request.Clock ?? TimeProvider.System;
        List<SchoolAdoptionVerificationCheck> checks = [];

        // 1. Registry state & operation provenance
        SchoolProvisioningState? regState = null;
        try
        {
            regState = await _registry.GetProvisioningStateAsync(strict.TenantId, ct).ConfigureAwait(false);
            string normalizedLogin = SchoolRegistryValidation.NormalizeLoginCode(strict.LoginCode);
            string? normalizedSchoolCode = SchoolRegistryValidation.NormalizeSchoolCode(strict.SchoolCode);
            bool statusMatches = string.Equals(regState.Tenant.Status, expectedRegistryStatus, StringComparison.Ordinal);
            bool fieldsMatch = string.Equals(regState.Tenant.LoginCodeNormalized, normalizedLogin, StringComparison.Ordinal)
                && string.Equals(regState.Tenant.TenantKind, strict.TenantKind.ToString(), StringComparison.Ordinal)
                && string.Equals(regState.Tenant.SchoolCodeNormalized, normalizedSchoolCode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(regState.Tenant.ClusterId, strict.ClusterId, StringComparison.Ordinal)
                && string.Equals(regState.Tenant.DatabaseName, strict.DatabaseName, StringComparison.Ordinal)
                && string.Equals(regState.Tenant.DisplayName, strict.DisplayName, StringComparison.Ordinal)
                && string.Equals(regState.Tenant.CredentialRef, strict.CredentialRef, StringComparison.Ordinal);
            Guid? reserveOp = regState.Attempts
                .Where(static a => a.Step == SchoolProvisioningStep.Reserve && a.State == "Succeeded")
                .OrderByDescending(static a => a.AttemptNo)
                .Select(static a => (Guid?)a.OperationId)
                .FirstOrDefault();
            bool reserveMatches = reserveOp == strict.OperationId;
            bool ok = statusMatches && fieldsMatch && reserveMatches;
            checks.Add(new SchoolAdoptionVerificationCheck(
                "registry_state",
                ok,
                ok
                    ? $"Registry tenant is '{regState.Tenant.Status}' and matches the adopted manifest."
                    : $"Registry tenant mismatch (status='{regState.Tenant.Status}', expected='{expectedRegistryStatus}', reserveMatch={reserveMatches}, fieldsMatch={fieldsMatch})."));
        }
        catch (SchoolRegistryException ex)
        {
            checks.Add(new SchoolAdoptionVerificationCheck(
                "registry_state",
                false,
                $"Registry state unavailable ({ex.ErrorCode})."));
        }

        // 2. Draft & permanent identity
        bool draftOk = !strict.DraftsUsed.GetValueOrDefault()
            || (strict.LegacyDraftInstitutionId is Guid dId && dId == strict.TenantId);
        checks.Add(new SchoolAdoptionVerificationCheck(
            "draft_identity",
            draftOk,
            draftOk
                ? (strict.DraftsUsed == true
                    ? "Legacy drafts InstitutionId matches permanent TenantId."
                    : "Drafts explicitly declared unused.")
                : "Legacy drafts InstitutionId is missing or does not match TenantId."));

        // 3. School database read-only baseline, identity, codes, owner, schema, director
        SchoolBaselineSnapshot? baseline = null;
        long totalUsers = 0;
        long activeDirecteurs = 0;
        string expectedHead = SchoolReadinessVerifier.CompiledMigrationIds
            .Order(StringComparer.Ordinal).Last();
        try
        {
            baseline = await SchoolBaseline.CaptureAsync(_schoolConnectionString, ct).ConfigureAwait(false);
            totalUsers = SchoolAdoptionService.TotalUsers(baseline);

            await using NpgsqlConnection conn = SchoolConnections.Create(_schoolConnectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (NpgsqlCommand ro = new("SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;", conn, tx))
            {
                await ro.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            string actualDb = (string)(await ScalarAsync(conn, tx, "SELECT current_database();", ct).ConfigureAwait(false))!;
            string dbOwner = (string)(await ScalarAsync(
                conn, tx,
                "SELECT r.rolname FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba WHERE d.datname = current_database();",
                ct).ConfigureAwait(false))!;

            List<Guid> identityIds = [];
            if (await ScalarAsync(conn, tx, "SELECT to_regclass('school_identity.identity') IS NOT NULL;", ct).ConfigureAwait(false) is true)
            {
                identityIds = await SchoolTenantIdentity.ReadIdentityIdsAsync(conn, tx, ct).ConfigureAwait(false);
            }

            bool idOk = identityIds.Count == 1 && identityIds[0] == strict.TenantId;
            checks.Add(new SchoolAdoptionVerificationCheck(
                "permanent_identity",
                idOk,
                idOk ? "In-database school_identity.identity matches permanent TenantId." : "school_identity.identity is missing or mismatched."));

            bool destOk = string.Equals(actualDb, strict.DatabaseName, StringComparison.Ordinal)
                && string.Equals(dbOwner, strict.ExpectedOwnerRole, StringComparison.Ordinal);
            checks.Add(new SchoolAdoptionVerificationCheck(
                "destination_and_owner",
                destOk,
                destOk ? "Physical database and owner role match the plan." : "Physical database or owner role does not match the plan."));

            SchoolAdoptionSchemaClassification schema = SchoolAdoptionService.ClassifySchema(
                baseline.AppliedMigrationIds, SchoolReadinessVerifier.CompiledMigrationIds);
            bool schemaOk = schema.State == SchoolAdoptionSchemaState.AtHead;
            checks.Add(new SchoolAdoptionVerificationCheck(
                "schema_at_head",
                schemaOk,
                schemaOk ? "Schema migration history equals compiled head." : $"Schema state is {schema.State}; expected AtHead."));

            string? dbSchoolCode = null;
            if (await ScalarAsync(conn, tx, "SELECT to_regclass('public.school_identity') IS NOT NULL;", ct).ConfigureAwait(false) is true)
            {
                dbSchoolCode = await ScalarAsync(
                    conn, tx,
                    "SELECT value FROM public.school_identity WHERE key = 'school_code' LIMIT 1;",
                    ct).ConfigureAwait(false) as string;
            }

            bool codeOk = !string.IsNullOrWhiteSpace(strict.SchoolCode)
                && strict.SchoolCodeVerifiedAtUtc is not null
                && (string.IsNullOrWhiteSpace(dbSchoolCode)
                    || string.Equals(dbSchoolCode.Trim(), strict.SchoolCode.Trim(), StringComparison.OrdinalIgnoreCase));
            checks.Add(new SchoolAdoptionVerificationCheck(
                "official_school_code",
                codeOk,
                codeOk ? "Official school code is verified and consistent with document identity." : "Official school code is missing, unverified, or conflicts with public.school_identity."));

            activeDirecteurs = Convert.ToInt64(
                await ScalarAsync(
                    conn, tx,
                    """
                    SELECT count(*) FROM public.users
                    WHERE role = 'directeur' AND NOT disabled
                      AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                    """,
                    ct).ConfigureAwait(false),
                CultureInfo.InvariantCulture);

            long expectedDirectorCount = activeDirecteurs;
            if (!string.IsNullOrWhiteSpace(strict.ExpectedDirectorUsername))
            {
                await using NpgsqlCommand dirCmd = new(
                    """
                    SELECT count(*) FROM public.users
                    WHERE name = @director_name AND role = 'directeur' AND NOT disabled
                      AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                    """,
                    conn, tx);
                dirCmd.Parameters.AddWithValue("director_name", strict.ExpectedDirectorUsername.Trim());
                expectedDirectorCount = Convert.ToInt64(await dirCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            bool directorOk = activeDirecteurs >= 1 && expectedDirectorCount >= 1;
            checks.Add(new SchoolAdoptionVerificationCheck(
                "existing_directeur",
                directorOk,
                directorOk
                    ? "Pre-existing active directeur with password credential is intact."
                    : "Expected active directeur with password credential is missing or disabled."));

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException or InvalidOperationException)
        {
            checks.Add(new SchoolAdoptionVerificationCheck(
                "school_database_probe",
                false,
                $"School database read-only verification failed ({ex.GetType().Name})."));
        }

        // 4. Runtime role separation & PostgreSQL grants via real runtime connection
        checks.Add(await VerifyRuntimeGrantsAsync(strict, request.RuntimeConnectionString, ct).ConfigureAwait(false));

        // 5. Storage root check
        bool storageOk = IsSafeExistingDirectory(strict.StorageRoot);
        checks.Add(new SchoolAdoptionVerificationCheck(
            "storage_root",
            storageOk,
            storageOk
                ? "Operator storage root exists and has no linked/reparse segments."
                : "Operator storage root is missing, relative, or contains unsafe links."));

        // 6. Backup evidence check (fail-closed)
        SchoolBackupEvidence.Result backup = await SchoolBackupEvidence.VerifyAsync(
            request.BackupEvidencePath,
            strict.TenantId,
            strict.DatabaseName,
            expectedHead,
            clock.GetUtcNow(),
            ct).ConfigureAwait(false);
        checks.Add(new SchoolAdoptionVerificationCheck("backup_evidence", backup.Passed, backup.Detail));

        List<string> errors = checks
            .Where(static c => !c.Passed)
            .Select(static c => $"{c.Name}: {c.Detail}")
            .ToList();

        return new SchoolAdoptionVerifyResult(
            TenantId: strict.TenantId,
            OperationId: strict.OperationId,
            Passed: errors.Count == 0,
            Status: regState?.Tenant.Status ?? "Unknown",
            Checks: checks,
            Errors: errors,
            Baseline: baseline,
            TotalUsers: totalUsers,
            ActiveDirecteurs: activeDirecteurs);
    }

    private async Task<SchoolAdoptionVerificationCheck> VerifyRuntimeGrantsAsync(
        SchoolAdoptionRequest strict,
        string? runtimeConnectionString,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(runtimeConnectionString))
        {
            return new SchoolAdoptionVerificationCheck(
                "runtime_grants",
                false,
                "Runtime connection string is required to verify runtime role grants and separation.");
        }

        NpgsqlConnectionStringBuilder runtimeBuilder;
        try
        {
            runtimeBuilder = new NpgsqlConnectionStringBuilder(runtimeConnectionString) { Pooling = false };
        }
        catch (ArgumentException)
        {
            return new SchoolAdoptionVerificationCheck(
                "runtime_grants",
                false,
                "Runtime connection string is invalid.");
        }

        if (!string.Equals(runtimeBuilder.Username, strict.ExpectedRuntimeRole, StringComparison.Ordinal)
            || !string.Equals(runtimeBuilder.Database, strict.DatabaseName, StringComparison.Ordinal))
        {
            return new SchoolAdoptionVerificationCheck(
                "runtime_grants",
                false,
                "Runtime connection user or database does not match the manifest RuntimeRole/DatabaseName.");
        }

        string passwordForValidation = !string.IsNullOrEmpty(runtimeBuilder.Password) && runtimeBuilder.Password.Length >= 12
            ? runtimeBuilder.Password
            : "synthetic-placeholder-secret";

        SchoolDatabaseProvisionRequest dbRequest;
        try
        {
            dbRequest = new SchoolDatabaseProvisionRequest(
                strict.TenantId,
                strict.ClusterId,
                strict.DatabaseName,
                strict.ExpectedOwnerRole!,
                strict.ExpectedRuntimeRole!,
                strict.OperationId.ToString("N"),
                passwordForValidation);
            dbRequest.Validate();
        }
        catch (SchoolDatabaseValidationException ex)
        {
            return new SchoolAdoptionVerificationCheck(
                "runtime_grants",
                false,
                $"Role or destination identifier validation failed ({ex.Field}).");
        }

        try
        {
            await using var maintenance = new NpgsqlSchoolDatabaseSqlExecutor(_maintenanceConnectionString);
            await using var runtime = new NpgsqlSchoolDatabaseSqlExecutor(runtimeBuilder.ConnectionString);
            SchoolDatabaseVerificationResult result = await SchoolDatabaseProvisioner
                .VerifyRuntimeAccessAsync(dbRequest, maintenance, runtime, ct)
                .ConfigureAwait(false);
            if (!result.Passed)
            {
                string failedNames = string.Join(", ", result.Checks.Where(static c => !c.Passed).Select(static c => c.Name));
                return new SchoolAdoptionVerificationCheck(
                    "runtime_grants",
                    false,
                    $"Runtime grant verification failed: {failedNames}.");
            }

            // Additional adoption checks: runtime role can SELECT school_identity.identity
            // matching TenantId, cannot UPDATE/DELETE school_identity.identity, and cannot
            // INSERT/DELETE __EFMigrationsHistory.
            await using NpgsqlConnection conn = SchoolConnections.Create(runtimeBuilder.ConnectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand extra = conn.CreateCommand();
            extra.CommandText = """
                SELECT (SELECT count(*) FROM school_identity.identity WHERE tenant_id = @tenant_id) = 1
                   AND (SELECT count(*) FROM school_identity.identity) = 1
                   AND NOT has_table_privilege(current_user, 'school_identity.identity', 'UPDATE')
                   AND NOT has_table_privilege(current_user, 'school_identity.identity', 'DELETE')
                   AND NOT has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'INSERT')
                   AND NOT has_table_privilege(current_user, 'public."__EFMigrationsHistory"', 'DELETE');
                """;
            extra.Parameters.AddWithValue("tenant_id", strict.TenantId);
            if (await extra.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
            {
                return new SchoolAdoptionVerificationCheck(
                    "runtime_grants",
                    false,
                    "Runtime role failed immutable school_identity or migration history privilege boundary checks.");
            }

            return new SchoolAdoptionVerificationCheck(
                "runtime_grants",
                true,
                "Owner/runtime separation, PUBLIC revocation, append-only audit_log, and immutable identity grants verified.");
        }
        catch (Exception ex) when (ex is PostgresException or NpgsqlException or SchoolDatabaseSqlException or SchoolDatabaseProvisionException)
        {
            return new SchoolAdoptionVerificationCheck(
                "runtime_grants",
                false,
                $"Runtime grant verification failed ({ex.GetType().Name}).");
        }
    }

    private async Task<(bool IdentityPreserved, long TotalUsers, long ActiveDirecteurs)> ReadPreservationFactsAsync(
        Guid tenantId, string? expectedDirectorUsername, CancellationToken ct)
    {
        await using NpgsqlConnection conn = SchoolConnections.Create(_schoolConnectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);

        bool identityPreserved = true;
        await using (NpgsqlCommand idExists = conn.CreateCommand())
        {
            idExists.CommandText = "SELECT to_regclass('school_identity.identity') IS NOT NULL;";
            if (await idExists.ExecuteScalarAsync(ct).ConfigureAwait(false) is true)
            {
                List<Guid> ids = await SchoolTenantIdentity.ReadIdentityIdsAsync(conn, null, ct).ConfigureAwait(false);
                identityPreserved = ids.Count == 0 || (ids.Count == 1 && ids[0] == tenantId);
            }
        }

        await using NpgsqlCommand totalCmd = conn.CreateCommand();
        totalCmd.CommandText = "SELECT count(*) FROM public.users;";
        long totalUsers = Convert.ToInt64(await totalCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);

        await using NpgsqlCommand dirCmd = conn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(expectedDirectorUsername))
        {
            dirCmd.CommandText = """
                SELECT count(*) FROM public.users
                WHERE name = @director_name AND role = 'directeur' AND NOT disabled
                  AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                """;
            dirCmd.Parameters.AddWithValue("director_name", expectedDirectorUsername.Trim());
        }
        else
        {
            dirCmd.CommandText = """
                SELECT count(*) FROM public.users
                WHERE role = 'directeur' AND NOT disabled
                  AND password_hash IS NOT NULL AND btrim(password_hash) <> '';
                """;
        }

        long activeDirecteurs = Convert.ToInt64(await dirCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        return (identityPreserved, totalUsers, activeDirecteurs);
    }

    private static SchoolAdoptionRequest NormalizeStrictRequest(SchoolAdoptionRequest request) =>
        request with
        {
            RequireExplicitDraftIdentityCheck = true,
            RequireStrictProductionChecks = true,
        };

    private static string DetermineVerifyFailureSlug(IReadOnlyList<SchoolAdoptionVerificationCheck> checks)
    {
        foreach (SchoolAdoptionVerificationCheck check in checks.Where(static c => !c.Passed))
        {
            return check.Name switch
            {
                "backup_evidence" => SchoolAdoptionErrorCodes.BackupVerifyFailed,
                "runtime_grants" => SchoolAdoptionErrorCodes.GrantsVerifyFailed,
                "draft_identity" => SchoolAdoptionErrorCodes.DraftInstitutionMismatch,
                "official_school_code" => SchoolAdoptionErrorCodes.SchoolCodeConflict,
                "existing_directeur" => SchoolAdoptionErrorCodes.DirecteurMissing,
                "storage_root" => SchoolAdoptionErrorCodes.StorageInvalid,
                "permanent_identity" => SchoolAdoptionErrorCodes.IdentityConflict,
                _ => SchoolAdoptionErrorCodes.VerifyFailed,
            };
        }

        return SchoolAdoptionErrorCodes.VerifyFailed;
    }

    private static bool IsSafeExistingDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path.Trim()))
        {
            return false;
        }

        string normalized = Path.GetFullPath(path.Trim());
        if (!Directory.Exists(normalized))
        {
            return false;
        }

        for (DirectoryInfo? current = new(normalized); current is not null; current = current.Parent)
        {
            if (current.LinkTarget is not null
                || (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<object?> ScalarAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new(sql, connection, transaction);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }
}
