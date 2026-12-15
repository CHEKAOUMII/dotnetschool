using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pencil2.Migrator.Schools.Database;
using Pencil2.Migrator.Schools.Invitations;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;

namespace Pencil2.Migrator.Schools;

/// <summary>Stable refusal codes for the production new-school workflow.</summary>
public static class SchoolProvisionErrorCodes
{
    public const string InvalidRequest = "provision-invalid-request";
    public const string PreviewRequired = "provision-preview-required";
    public const string PreviewMismatch = "provision-preview-mismatch";
    public const string ExistingSchool = "provision-existing-school";
    public const string UsersPresent = "provision-users-present";
    public const string BackupVerifyFailed = "provision-backup-verify-failed";
    public const string GrantsVerifyFailed = "provision-grants-verify-failed";
    public const string NotEmpty = "provision-not-empty";
    public const string NotAwaiting = "provision-not-awaiting";
    public const string ResumeWithoutReservation = "provision-resume-without-reservation";
    public const string DeliveryUnavailable = "provision-delivery-unavailable";
    public const string RoleSeparation = "provision-role-separation";
    public const string MaintenanceTarget = "provision-maintenance-target";
    public const string OfficialCode = "provision-official-code";
    public const string StepFailed = "provision-step-failed";
    public const string InvitationConsumed = "provision-invitation-consumed";
}

/// <summary>Refusal of the production new-school workflow. The message is safe to log; it never carries a secret.</summary>
public sealed class SchoolProvisionException : Exception
{
    public SchoolProvisionException(string errorCode, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

/// <summary>
/// Operator request for a new production school. No director username and no
/// secret belong here. <c>DraftsUsed</c> is always false: legacy drafts are
/// an existing-school adoption fact.
/// </summary>
public sealed record SchoolProvisionRequest
{
    public required Guid OperationId { get; init; }
    public required Guid TenantId { get; init; }
    public required string LoginCode { get; init; }
    public required string SchoolCode { get; init; }
    public required DateTimeOffset SchoolCodeVerifiedAtUtc { get; init; }
    public required string DisplayName { get; init; }
    public required string SchoolYear { get; init; }
    public required string ClusterId { get; init; }
    public required string DatabaseName { get; init; }
    public required string OwnerRole { get; init; }
    public required string RuntimeRole { get; init; }
    public required string CredentialRef { get; init; }
    public required string Actor { get; init; }
    public required string Reason { get; init; }
}

/// <summary>
/// Read-only preview of a new-school provision. Digests bind the operator
/// approval to the destination, roles, and official code. The report contains
/// no connection string and no secret.
/// </summary>
public sealed record SchoolProvisionPlanResult(
    string Kind,
    Guid TenantId,
    Guid OperationId,
    string LoginCodeNormalized,
    string SchoolCodeNormalized,
    DateTimeOffset SchoolCodeVerifiedAtUtc,
    string DisplayName,
    string ClusterId,
    string DatabaseName,
    string OwnerRole,
    string RuntimeRole,
    string CredentialRef,
    string SchoolYear,
    bool DraftsUsed,
    bool DatabaseExists,
    bool ProvenanceMatches,
    long UserCount,
    long StudentCount,
    string RegistryStatus,
    IReadOnlyList<string> CompletedSteps,
    bool BackupVerified,
    bool GrantsVerified,
    bool CanProvision,
    IReadOnlyList<string> Blockers,
    string TargetBindingDigest,
    string PreviewDigest);

/// <summary>Secret-free outcome of <c>provision-awaiting</c> or <c>resume-awaiting</c>.</summary>
public sealed record SchoolProvisionResult(
    Guid TenantId,
    Guid OperationId,
    string Status,
    bool IsReplay,
    string DatabaseName,
    string SchoolCode,
    long UserCount,
    bool BackupVerified,
    bool GrantsVerified);

/// <summary>
/// Production workflow for a brand-new school: preview, create an empty
/// database, stop in <c>AwaitingActivation</c> without a user, then issue or
/// reissue a one-time invitation through a protected file. It never calls
/// the existing-school adoption service and never creates an account.
/// </summary>
public sealed class SchoolProductionProvisionService
{
    public const string PreviewKind = "new-school-provision";

    private static readonly SchoolProvisioningStep[] StepsBeforeAwaiting =
    [
        SchoolProvisioningStep.CreateDatabase,
        SchoolProvisioningStep.ApplySchema,
        SchoolProvisioningStep.StampIdentity,
        SchoolProvisioningStep.SeedReferenceData,
    ];

    private readonly string _registryConnectionString;
    private readonly string _maintenanceConnectionString;
    private readonly string? _runtimePassword;
    private readonly string _storageRoot;
    private readonly string? _backupEvidencePath;
    private readonly string? _runtimeConnectionString;
    private readonly TimeProvider _clock;
    private readonly Action<SchoolProvisioningStep>? _checkpoint;
    private readonly SchoolRegistry _registry;

    public SchoolProductionProvisionService(
        string registryConnectionString,
        string maintenanceConnectionString,
        string? runtimePassword,
        string storageRoot,
        string? backupEvidencePath,
        string? runtimeConnectionString,
        TimeProvider? clock = null,
        Action<SchoolProvisioningStep>? checkpoint = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(maintenanceConnectionString);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        _registryConnectionString = registryConnectionString;
        _maintenanceConnectionString = maintenanceConnectionString;
        _runtimePassword = runtimePassword;
        _storageRoot = storageRoot;
        _backupEvidencePath = string.IsNullOrWhiteSpace(backupEvidencePath) ? null : backupEvidencePath.Trim();
        _runtimeConnectionString = string.IsNullOrWhiteSpace(runtimeConnectionString) ? null : runtimeConnectionString.Trim();
        _clock = clock ?? TimeProvider.System;
        _checkpoint = checkpoint;
        _registry = new SchoolRegistry(registryConnectionString);
    }

    public static string ComputeTargetBindingDigest(SchoolProvisionPlanResult plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string canonical = string.Join(
            "\u001f",
            plan.Kind,
            plan.TenantId.ToString("N"),
            plan.OperationId.ToString("N"),
            plan.LoginCodeNormalized,
            plan.SchoolCodeNormalized,
            plan.SchoolCodeVerifiedAtUtc.ToUniversalTime().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            plan.DisplayName,
            plan.ClusterId,
            plan.DatabaseName,
            plan.OwnerRole,
            plan.RuntimeRole,
            plan.CredentialRef,
            plan.SchoolYear,
            plan.DraftsUsed.ToString(CultureInfo.InvariantCulture));
        return Sha256Hex(canonical);
    }

    public static string ComputePreviewDigest(SchoolProvisionPlanResult plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string canonical = string.Join(
            "\u001f",
            ComputeTargetBindingDigest(plan),
            plan.DatabaseExists.ToString(CultureInfo.InvariantCulture),
            plan.ProvenanceMatches.ToString(CultureInfo.InvariantCulture),
            plan.UserCount.ToString(CultureInfo.InvariantCulture),
            plan.StudentCount.ToString(CultureInfo.InvariantCulture),
            plan.RegistryStatus,
            string.Join(",", plan.CompletedSteps),
            plan.BackupVerified.ToString(CultureInfo.InvariantCulture),
            plan.GrantsVerified.ToString(CultureInfo.InvariantCulture),
            plan.CanProvision.ToString(CultureInfo.InvariantCulture),
            string.Join(",", plan.Blockers));
        return Sha256Hex(canonical);
    }

    public async Task<SchoolProvisionPlanResult> PreviewAsync(
        SchoolProvisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        EnsureMaintenanceDoesNotTargetSchool(request);
        return await BuildPlanAsync(request, ct).ConfigureAwait(false);
    }

    public Task<SchoolProvisionResult> ProvisionAwaitingAsync(
        SchoolProvisionRequest request,
        SchoolProvisionPlanResult approvedPreview,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approvedPreview);
        return ExecuteAsync(request, approvedPreview, resumeOnly: false, ct);
    }

    public Task<SchoolProvisionResult> ResumeAwaitingAsync(
        SchoolProvisionRequest request,
        SchoolProvisionPlanResult approvedPreview,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approvedPreview);
        return ExecuteAsync(request, approvedPreview, resumeOnly: true, ct);
    }

    public async Task<ProtectedInvitationDeliveryReceipt> IssueInvitationAsync(
        SchoolProvisionRequest request,
        SchoolProvisionPlanResult approvedPreview,
        int lifetimeHours,
        string deliveryDirectory,
        bool reissue,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approvedPreview);
        if (lifetimeHours is < 1 or > 720)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.InvalidRequest,
                "Invitation lifetime hours must be an integer in [1,720].");
        }

        ProtectedSingleUseInvitationDelivery.RequireDirectory(deliveryDirectory);
        ValidateRequest(request);
        RequireRuntimePassword();
        // Keep issuance, delivery and any compensating revocation together across
        // operator processes. The store's row lock ends before file delivery.
        await using var deliveryConnection = new NpgsqlConnection(_registryConnectionString);
        await deliveryConnection.OpenAsync(ct).ConfigureAwait(false);
        await using var deliveryLock = await deliveryConnection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", deliveryConnection, deliveryLock))
        {
            command.Parameters.AddWithValue("key", $"school.invitation.delivery.{request.TenantId:N}");
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        SchoolProvisionPlanResult live = await BuildPlanAsync(request, ct).ConfigureAwait(false);
        EnsurePreviewAuthorizes(approvedPreview, live, request);
        if (!string.Equals(live.RegistryStatus, "AwaitingActivation", StringComparison.Ordinal))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.NotAwaiting,
                "An invitation can be issued only while the new school is AwaitingActivation.");
        }

        await EnsureEmptyBackedUpAndGrantedAsync(request, ct).ConfigureAwait(false);

        var store = new RegistryInvitationStore(_registryConnectionString);
        await store.MigrateAsync(ct).ConfigureAwait(false);
        RegistryInvitationRecord? current = await store.GetCurrentAsync(request.TenantId, ct).ConfigureAwait(false);
        if (current?.Status == RegistryInvitationStatus.Consumed)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.InvitationConsumed,
                "The current invitation was already consumed; refusing to issue another.");
        }

        if (!reissue && current is not null)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.InvalidRequest,
                "An invitation already exists. Use reissue explicitly to replace it.");
        }

        if (reissue && current is null)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.InvalidRequest,
                "There is no invitation to reissue.");
        }

        bool superseded = current?.Status is RegistryInvitationStatus.Issued or RegistryInvitationStatus.Reserved;
        RegistryInvitationIssuance issuance = await store.IssueAsync(
            request.TenantId,
            request.DisplayName,
            request.Actor,
            "first-director-invitation",
            TimeSpan.FromHours(lifetimeHours),
            _clock.GetUtcNow(),
            Guid.NewGuid().ToString("D"),
            request.Actor,
            ct).ConfigureAwait(false);

        try
        {
            return ProtectedSingleUseInvitationDelivery.DeliverOnce(deliveryDirectory, issuance, superseded);
        }
        catch
        {
            try
            {
                await store.RevokeAsync(
                    request.TenantId,
                    Guid.NewGuid().ToString("D"),
                    request.Actor,
                    _clock.GetUtcNow(),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The token was not delivered. A later reissue supersedes this row.
            }

            throw;
        }
    }

    private async Task<SchoolProvisionResult> ExecuteAsync(
        SchoolProvisionRequest request,
        SchoolProvisionPlanResult approvedPreview,
        bool resumeOnly,
        CancellationToken ct)
    {
        ValidateRequest(request);
        RequireRuntimePassword();
        EnsureMaintenanceDoesNotTargetSchool(request);
        VerifyPreviewIntegrity(approvedPreview, request);

        await using NpgsqlConnection gate = SchoolConnections.Create(new NpgsqlConnectionStringBuilder(_registryConnectionString)
        {
            Pooling = false,
        }.ConnectionString);
        await gate.OpenAsync(ct).ConfigureAwait(false);
        await using (NpgsqlCommand take = gate.CreateCommand())
        {
            take.CommandText = "SELECT pg_advisory_lock(hashtextextended($1, 51000))";
            take.Parameters.AddWithValue(request.TenantId.ToString("N"));
            await take.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        try
        {
            await _registry.MigrateAsync(ct).ConfigureAwait(false);
            SchoolProvisionPlanResult live = await BuildPlanAsync(request, ct).ConfigureAwait(false);
            EnsurePreviewAuthorizes(approvedPreview, live, request);
            if (!live.CanProvision)
            {
                throw new SchoolProvisionException(
                    FirstBlocker(live.Blockers),
                    "The destination is not an empty new school.");
            }

            SchoolProvisioningState? state = await TryLoadStateAsync(request.TenantId, ct).ConfigureAwait(false);
            if (resumeOnly && state is null)
            {
                throw new SchoolProvisionException(
                    SchoolProvisionErrorCodes.ResumeWithoutReservation,
                    "resume-awaiting requires the original provision-awaiting reservation.");
            }

            if (state?.Tenant.Status == "AwaitingActivation")
            {
                await EnsureEmptyBackedUpAndGrantedAsync(request, ct).ConfigureAwait(false);
                return new SchoolProvisionResult(
                    request.TenantId, request.OperationId, "AwaitingActivation", IsReplay: true,
                    request.DatabaseName, request.SchoolCode, UserCount: 0,
                    BackupVerified: true, GrantsVerified: true);
            }

            if (state is not null && state.Tenant.Status != "Provisioning")
            {
                throw new SchoolProvisionException(
                    SchoolProvisionErrorCodes.ExistingSchool,
                    "The registry row is not a new school waiting to be provisioned.");
            }

            byte[] digest = ManifestDigest(request);
            if (state is null)
            {
                await _registry.ReserveAsync(new SchoolReserveRequest
                {
                    OperationId = request.OperationId,
                    TenantId = request.TenantId,
                    LoginCode = request.LoginCode,
                    ManifestDigest = digest,
                    TenantKind = SchoolTenantKind.Production,
                    SchoolCode = request.SchoolCode,
                    SchoolCodeVerifiedAtUtc = request.SchoolCodeVerifiedAtUtc.ToUniversalTime(),
                    DisplayName = request.DisplayName,
                    ClusterId = request.ClusterId,
                    DatabaseName = request.DatabaseName,
                    CredentialRef = request.CredentialRef,
                    Actor = request.Actor,
                    Reason = request.Reason,
                }, ct).ConfigureAwait(false);
            }

            await EnsureDigestMatchesAsync(gate, request, digest, ct).ConfigureAwait(false);
            state = await _registry.GetProvisioningStateAsync(request.TenantId, ct).ConfigureAwait(false);
            EnsureReservedIdentity(state, request);

            foreach (SchoolProvisioningStep step in StepsBeforeAwaiting)
            {
                await RunStepAsync(request, state, step, ct).ConfigureAwait(false);
                _checkpoint?.Invoke(step);
                state = await _registry.GetProvisioningStateAsync(request.TenantId, ct).ConfigureAwait(false);
            }

            await EnsureEmptyBackedUpAndGrantedAsync(request, ct).ConfigureAwait(false);
            long revision = state.Tenant.Revision;
            SchoolAwaitingActivationResult awaiting = await _registry.TransitionToAwaitingActivationAsync(
                _registryConnectionString,
                new SchoolAwaitingActivationRequest
                {
                    OperationId = Guid.NewGuid(),
                    TenantId = request.TenantId,
                    Actor = request.Actor,
                    Reason = request.Reason,
                    SchemaVersion = HeadMigration(),
                    VerifiedAtUtc = _clock.GetUtcNow(),
                    ExpectedRevision = revision,
                },
                ct).ConfigureAwait(false);

            return new SchoolProvisionResult(
                request.TenantId,
                request.OperationId,
                awaiting.Status,
                awaiting.IsReplay,
                request.DatabaseName,
                request.SchoolCode,
                UserCount: 0,
                BackupVerified: true,
                GrantsVerified: true);
        }
        finally
        {
            await using NpgsqlCommand release = gate.CreateCommand();
            release.CommandText = "SELECT pg_advisory_unlock(hashtextextended($1, 51000))";
            release.Parameters.AddWithValue(request.TenantId.ToString("N"));
            await release.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task RunStepAsync(
        SchoolProvisionRequest request,
        SchoolProvisioningState state,
        SchoolProvisioningStep step,
        CancellationToken ct)
    {
        if (state.CompletedSteps.Contains(step))
        {
            return;
        }

        var stepRequest = new SchoolStepExecutionRequest
        {
            OperationId = request.OperationId,
            TenantId = request.TenantId,
            Step = step,
            Actor = request.Actor,
            Reason = request.Reason,
        };
        SchoolStepAttempt attempt = await _registry.BeginStepAsync(stepRequest, ct).ConfigureAwait(false);
        if (string.Equals(attempt.State, "Succeeded", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            switch (step)
            {
                case SchoolProvisioningStep.CreateDatabase:
                    await CreateDatabaseAsync(request, ct).ConfigureAwait(false);
                    break;
                case SchoolProvisioningStep.ApplySchema:
                    await ApplySchemaAsync(request, ct).ConfigureAwait(false);
                    break;
                case SchoolProvisioningStep.StampIdentity:
                    await StampAndGrantAsync(request, ct).ConfigureAwait(false);
                    break;
                case SchoolProvisioningStep.SeedReferenceData:
                    await SeedAsync(request, ct).ConfigureAwait(false);
                    break;
                default:
                    throw new SchoolProvisionException(
                        SchoolProvisionErrorCodes.StepFailed,
                        "The new-school workflow does not run this step.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            (string code, string detail) = SchoolRegistryErrors.Sanitize(ex);
            if (!SchoolRegistryErrors.IsValidErrorCode(code))
            {
                code = SchoolProvisionErrorCodes.StepFailed;
            }

            try
            {
                await _registry.FailStepAsync(new SchoolStepFailureRequest
                {
                    OperationId = request.OperationId,
                    TenantId = request.TenantId,
                    Step = step,
                    Actor = request.Actor,
                    Reason = request.Reason,
                    ErrorCode = code,
                    ErrorDetail = detail,
                }, ct).ConfigureAwait(false);
            }
            catch (SchoolRegistryException)
            {
            }

            throw;
        }

        await _registry.CompleteStepAsync(stepRequest, ct).ConfigureAwait(false);
    }

    private async Task CreateDatabaseAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        SchoolDatabaseProvisionRequest resources = Resources(request);
        try
        {
            await SchoolDatabaseProvisioner.ProvisionAsync(
                resources,
                _ => Task.FromResult<ISchoolDatabaseSqlExecutor>(new NpgsqlSchoolDatabaseSqlExecutor(_maintenanceConnectionString)),
                ct).ConfigureAwait(false);
        }
        catch (SchoolDatabaseAmbiguousResourceException)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.ExistingSchool,
                "The destination already exists and does not belong to this new-school operation.");
        }
        catch (SchoolDatabaseValidationException)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.InvalidRequest,
                "The destination identifiers were refused.");
        }

        string maintenanceUser = new NpgsqlConnectionStringBuilder(_maintenanceConnectionString).Username
            ?? throw new SchoolProvisionException(SchoolProvisionErrorCodes.RoleSeparation, "The maintenance role is missing.");
        await ExecuteMaintenanceAsync(
            $"GRANT {Quote(request.OwnerRole)} TO {Quote(maintenanceUser)}",
            ct).ConfigureAwait(false);
        await ExecuteMaintenanceAsync(
            $"GRANT CONNECT ON DATABASE {Quote(request.DatabaseName)} TO {Quote(maintenanceUser)}",
            ct).ConfigureAwait(false);
    }

    private async Task ApplySchemaAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        SchoolSchemaStepResult schema = await new SchoolSetupService(clock: _clock).ApplySchemaStepAsync(Plan(request), ct)
            .ConfigureAwait(false);
        if (!schema.Succeeded)
        {
            throw new SchoolProvisionException(SchoolProvisionErrorCodes.StepFailed, "Schema check failed.");
        }
    }

    private async Task StampAndGrantAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        SchoolOwnershipStepResult ownership = await new SchoolSetupService(clock: _clock).FixOwnershipStepAsync(Plan(request), ct)
            .ConfigureAwait(false);
        if (!ownership.Succeeded)
        {
            throw new SchoolProvisionException(SchoolProvisionErrorCodes.StepFailed, "Identity stamp failed.");
        }

        SchoolDatabaseProvisionRequest resources = Resources(request);
        string head = HeadMigration();
        await using var maintenance = new NpgsqlSchoolDatabaseSqlExecutor(_maintenanceConnectionString);
        await using var target = new NpgsqlSchoolDatabaseSqlExecutor(OwnerConnection(request));
        try
        {
            await SchoolDatabaseProvisioner.GrantRuntimeAccessAfterSchemaAsync(resources, maintenance, target, head, ct)
                .ConfigureAwait(false);
        }
        catch (SchoolDatabaseProvisionException)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.GrantsVerifyFailed,
                "Runtime grants could not be applied.");
        }
    }

    private async Task SeedAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        SchoolReferenceStepResult seeded = await new SchoolSetupService(clock: _clock)
            .SeedReferencesStepAsync(Plan(request), ct)
            .ConfigureAwait(false);
        if (!seeded.Succeeded)
        {
            throw new SchoolProvisionException(SchoolProvisionErrorCodes.StepFailed, "Reference seeding failed.");
        }
    }

    private async Task EnsureEmptyBackedUpAndGrantedAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        (long users, long students) = await CountSchoolDataAsync(request, ct).ConfigureAwait(false);
        if (users > 0 || students > 0)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.UsersPresent,
                "The new school database already contains users or students.");
        }

        await using var db = PostgresMigrationContext.Create(OwnerConnection(request));
        if (!await SchoolDatabaseEmptinessVerifier.IsDatabaseIdentifiableAndEmptyAsync(
                db, request.TenantId, request.DatabaseName, ct).ConfigureAwait(false))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.NotEmpty,
                "The new school database is not an empty identified destination.");
        }

        string? storedCode = await ScalarAsync(
            OwnerConnection(request),
            "SELECT value FROM public.school_identity WHERE key = 'school_code'",
            ct).ConfigureAwait(false);
        if (!string.Equals(storedCode?.Trim(), request.SchoolCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.OfficialCode,
                "The stamped official school code does not match the verified manifest code.");
        }

        await VerifyGrantsAsync(request, ct).ConfigureAwait(false);
        await VerifyBackupAsync(request, ct).ConfigureAwait(false);
    }

    private async Task VerifyGrantsAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_runtimeConnectionString))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.GrantsVerifyFailed,
                "Runtime connection credentials are required to verify grants.");
        }

        SchoolDatabaseProvisionRequest resources = Resources(request);
        await using var maintenance = new NpgsqlSchoolDatabaseSqlExecutor(_maintenanceConnectionString);
        await using var runtime = new NpgsqlSchoolDatabaseSqlExecutor(_runtimeConnectionString);
        SchoolDatabaseVerificationResult verified;
        try
        {
            verified = await SchoolDatabaseProvisioner.VerifyRuntimeAccessAsync(resources, maintenance, runtime, ct)
                .ConfigureAwait(false);
        }
        catch (SchoolDatabaseProvisionException)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.GrantsVerifyFailed,
                "Runtime grant verification failed.");
        }

        if (!verified.Passed)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.GrantsVerifyFailed,
                "Runtime grant verification failed.");
        }
    }

    private async Task VerifyBackupAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        SchoolBackupEvidence.Result backup = await SchoolBackupEvidence.VerifyAsync(
            _backupEvidencePath,
            request.TenantId,
            request.DatabaseName,
            HeadMigration(),
            _clock.GetUtcNow(),
            ct).ConfigureAwait(false);
        if (!backup.Passed)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.BackupVerifyFailed,
                "Backup evidence for this tenant and destination is missing or does not verify.");
        }
    }

    private async Task<SchoolProvisionPlanResult> BuildPlanAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        ValidateRequest(request);
        EnsureMaintenanceDoesNotTargetSchool(request);
        List<string> blockers = [];
        if (string.Equals(request.ClusterId, "local-synthetic", StringComparison.OrdinalIgnoreCase))
        {
            blockers.Add(SchoolProvisionErrorCodes.InvalidRequest);
        }

        (bool exists, bool provenance, long users, long students) = await InspectDestinationAsync(request, ct)
            .ConfigureAwait(false);
        if (exists && !provenance)
        {
            blockers.Add(SchoolProvisionErrorCodes.ExistingSchool);
        }

        if (users > 0 || students > 0)
        {
            blockers.Add(SchoolProvisionErrorCodes.UsersPresent);
        }

        SchoolProvisioningState? state = await TryLoadStateAsync(request.TenantId, ct).ConfigureAwait(false);
        string status = string.Empty;
        IReadOnlyList<string> completed = [];
        if (state is null)
        {
            SchoolConflictCheckResult conflicts = await _registry.CheckConflictsAsync(new SchoolConflictProbe
            {
                LoginCode = request.LoginCode,
                TenantId = request.TenantId,
                TenantKind = SchoolTenantKind.Production,
                SchoolCode = request.SchoolCode,
                ClusterId = request.ClusterId,
                DatabaseName = request.DatabaseName,
            }, ct).ConfigureAwait(false);
            foreach (SchoolTargetConflict conflict in conflicts.Conflicts)
            {
                blockers.Add("provision-registry-" + conflict.Kind);
            }
        }
        else
        {
            status = state.Tenant.Status;
            completed = state.CompletedSteps.Select(static step => step.ToString()).ToArray();
            if (!IdentityMatches(state.Tenant, request))
            {
                blockers.Add(SchoolProvisionErrorCodes.PreviewMismatch);
            }

            if (state.CompletedSteps.Contains(SchoolProvisioningStep.FirstDirecteur))
            {
                blockers.Add(SchoolProvisionErrorCodes.UsersPresent);
            }

            if (status is not ("Provisioning" or "AwaitingActivation"))
            {
                blockers.Add(SchoolProvisionErrorCodes.ExistingSchool);
            }
        }

        bool backupVerified = false;
        if (!string.IsNullOrWhiteSpace(_backupEvidencePath))
        {
            SchoolBackupEvidence.Result backup = await SchoolBackupEvidence.VerifyAsync(
                _backupEvidencePath, request.TenantId, request.DatabaseName, HeadMigration(), _clock.GetUtcNow(), ct)
                .ConfigureAwait(false);
            backupVerified = backup.Passed;
        }

        var unsigned = new SchoolProvisionPlanResult(
            PreviewKind,
            request.TenantId,
            request.OperationId,
            request.LoginCode,
            request.SchoolCode,
            request.SchoolCodeVerifiedAtUtc.ToUniversalTime(),
            request.DisplayName,
            request.ClusterId,
            request.DatabaseName,
            request.OwnerRole,
            request.RuntimeRole,
            request.CredentialRef,
            request.SchoolYear,
            DraftsUsed: false,
            exists,
            provenance,
            users,
            students,
            status,
            completed,
            backupVerified,
            GrantsVerified: false,
            CanProvision: blockers.Count == 0,
            blockers,
            TargetBindingDigest: string.Empty,
            PreviewDigest: string.Empty);
        return unsigned with
        {
            TargetBindingDigest = ComputeTargetBindingDigest(unsigned),
            PreviewDigest = ComputePreviewDigest(unsigned),
        };
    }

    private async Task<(bool Exists, bool ProvenanceMatches, long Users, long Students)> InspectDestinationAsync(
        SchoolProvisionRequest request,
        CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(_maintenanceConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT datdba::regrole::text, shobj_description(oid, 'pg_database')
            FROM pg_database
            WHERE datname = $1
            """;
        command.Parameters.AddWithValue(request.DatabaseName);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return (false, false, 0, 0);
        }

        string? owner = reader.IsDBNull(0) ? null : reader.GetString(0);
        string? comment = reader.IsDBNull(1) ? null : reader.GetString(1);
        await reader.DisposeAsync().ConfigureAwait(false);

        SchoolDatabaseProvisionRequest resources = Resources(request);
        bool commentMatches = SchoolDatabaseSql.DatabaseProvenanceMatches(comment, resources, out bool commentPresent);
        bool ownerMatches = string.Equals(owner, request.OwnerRole, StringComparison.Ordinal);
        bool roleMatches = await RoleProvenanceMatchesAsync(connection, request, resources, ct).ConfigureAwait(false);
        bool provenance = ownerMatches && (commentMatches || (!commentPresent && roleMatches));
        if (!provenance)
        {
            return (true, false, 0, 0);
        }

        try
        {
            (long users, long students) = await CountSchoolDataAsync(request, ct).ConfigureAwait(false);
            return (true, true, users, students);
        }
        catch (Exception ex) when (ex is NpgsqlException or IOException)
        {
            return (true, true, 0, 0);
        }
    }

    private static async Task<bool> RoleProvenanceMatchesAsync(
        NpgsqlConnection connection,
        SchoolProvisionRequest request,
        SchoolDatabaseProvisionRequest resources,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT shobj_description(oid, 'pg_authid') FROM pg_roles WHERE rolname = $1";
        command.Parameters.AddWithValue(request.OwnerRole);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return SchoolDatabaseSql.RoleProvenanceMatches(value as string, resources, SchoolDatabaseSql.OwnerRoleKind);
    }

    private async Task<(long Users, long Students)> CountSchoolDataAsync(SchoolProvisionRequest request, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(OwnerConnection(request));
        await connection.OpenAsync(ct).ConfigureAwait(false);
        long users = await CountTableIfPresentAsync(connection, "users", ct).ConfigureAwait(false);
        long students = await CountTableIfPresentAsync(connection, "students", ct).ConfigureAwait(false);
        return (users, students);
    }

    private static async Task<long> CountTableIfPresentAsync(NpgsqlConnection connection, string table, CancellationToken ct)
    {
        await using (NpgsqlCommand probe = connection.CreateCommand())
        {
            probe.CommandText = "SELECT to_regclass($1)::text";
            probe.Parameters.AddWithValue("public." + table);
            object? present = await probe.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (present is null or DBNull || string.IsNullOrEmpty(present as string))
            {
                return 0;
            }
        }

        await using NpgsqlCommand count = connection.CreateCommand();
        count.CommandText = table switch
        {
            "users" => "SELECT count(*) FROM public.users",
            "students" => "SELECT count(*) FROM public.students",
            _ => throw new SchoolProvisionException(SchoolProvisionErrorCodes.StepFailed, "Unexpected table probe."),
        };
        object? value = await count.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is long number ? number : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private async Task<SchoolProvisioningState?> TryLoadStateAsync(Guid tenantId, CancellationToken ct)
    {
        try
        {
            return await _registry.GetProvisioningStateAsync(tenantId, ct).ConfigureAwait(false);
        }
        catch (SchoolRegistryException ex) when (ex.ErrorCode == "tenant-not-found")
        {
            return null;
        }
    }

    private static async Task EnsureDigestMatchesAsync(
        NpgsqlConnection gate,
        SchoolProvisionRequest request,
        byte[] digest,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = gate.CreateCommand();
        command.CommandText = """
            SELECT manifest_digest FROM registry.provisioning_operations
            WHERE operation_id = $1 AND tenant_id = $2 AND action = 'Reserve' AND status = 'Succeeded'
            """;
        command.Parameters.AddWithValue(request.OperationId);
        command.Parameters.AddWithValue(request.TenantId);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (value is not byte[] stored || !stored.AsSpan().SequenceEqual(digest))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewMismatch,
                "The reservation is not bound to this manifest.");
        }
    }

    private static void EnsureReservedIdentity(SchoolProvisioningState state, SchoolProvisionRequest request)
    {
        if (!IdentityMatches(state.Tenant, request))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewMismatch,
                "The registry reservation does not match the manifest.");
        }
    }

    private static bool IdentityMatches(SchoolTenantSnapshot tenant, SchoolProvisionRequest request) =>
        tenant.LoginCodeNormalized == request.LoginCode
        && tenant.DatabaseName == request.DatabaseName
        && tenant.ClusterId == request.ClusterId
        && tenant.TenantKind == nameof(SchoolTenantKind.Production)
        && tenant.CredentialRef == request.CredentialRef
        && tenant.DisplayName == request.DisplayName
        && string.Equals(tenant.SchoolCodeNormalized, request.SchoolCode, StringComparison.OrdinalIgnoreCase);

    private static void EnsurePreviewAuthorizes(
        SchoolProvisionPlanResult approvedPreview,
        SchoolProvisionPlanResult live,
        SchoolProvisionRequest request)
    {
        VerifyPreviewIntegrity(approvedPreview, request);
        if (!string.Equals(live.TargetBindingDigest, approvedPreview.TargetBindingDigest, StringComparison.Ordinal))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewMismatch,
                "Live destination, roles, or official code no longer match the approved preview.");
        }

        if (!live.CanProvision)
        {
            throw new SchoolProvisionException(
                FirstBlocker(live.Blockers),
                "The live destination cannot be provisioned as a new school.");
        }
    }

    private static void VerifyPreviewIntegrity(SchoolProvisionPlanResult approvedPreview, SchoolProvisionRequest request)
    {
        if (!string.Equals(approvedPreview.Kind, PreviewKind, StringComparison.Ordinal)
            || approvedPreview.DraftsUsed
            || approvedPreview.TenantId != request.TenantId
            || approvedPreview.OperationId != request.OperationId
            || !string.Equals(approvedPreview.TargetBindingDigest, ComputeTargetBindingDigest(approvedPreview), StringComparison.Ordinal)
            || !string.Equals(approvedPreview.PreviewDigest, ComputePreviewDigest(approvedPreview), StringComparison.Ordinal))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewMismatch,
                "The supplied preview report failed self-integrity verification; re-run provision-awaiting --plan.");
        }

        if (!approvedPreview.CanProvision)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.PreviewMismatch,
                "The supplied preview was blocked and cannot authorize writes.");
        }
    }

    private void EnsureMaintenanceDoesNotTargetSchool(SchoolProvisionRequest request)
    {
        var maintenance = new NpgsqlConnectionStringBuilder(_maintenanceConnectionString);
        if (string.Equals(maintenance.Database, request.DatabaseName, StringComparison.OrdinalIgnoreCase))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.MaintenanceTarget,
                "The maintenance connection must not already target the new school database.");
        }

        if (string.IsNullOrWhiteSpace(maintenance.Username)
            || string.Equals(maintenance.Username, request.OwnerRole, StringComparison.OrdinalIgnoreCase)
            || string.Equals(maintenance.Username, request.RuntimeRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.RoleSeparation,
                "The maintenance role must be distinct from the owner and runtime roles.");
        }
    }

    private void RequireRuntimePassword()
    {
        if (string.IsNullOrWhiteSpace(_runtimePassword) || _runtimePassword.Length < 24)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.GrantsVerifyFailed,
                "Runtime credentials are required before a new school can be prepared.");
        }
    }

    private static void ValidateRequest(SchoolProvisionRequest request)
    {
        if (request.TenantId == Guid.Empty
            || request.OperationId == Guid.Empty
            || string.IsNullOrWhiteSpace(request.SchoolCode)
            || request.SchoolCodeVerifiedAtUtc == default
            || request.SchoolCodeVerifiedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5)
            || string.Equals(request.ClusterId, "local-synthetic", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.OwnerRole, request.RuntimeRole, StringComparison.OrdinalIgnoreCase))
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.OfficialCode,
                "A new production school requires a verified official code and separated roles.");
        }
    }

    private SchoolSetupPlan Plan(SchoolProvisionRequest request) => new(
        request.TenantId,
        request.DatabaseName,
        OwnerConnection(request),
        request.DisplayName,
        _storageRoot,
        _runtimeConnectionString,
        request.SchoolCode,
        request.SchoolYear,
        nameof(SchoolTenantKind.Production),
        request.LoginCode,
        _backupEvidencePath) { DeferDocumentName = true };

    private SchoolDatabaseProvisionRequest Resources(SchoolProvisionRequest request) => new(
        request.TenantId,
        request.ClusterId,
        request.DatabaseName,
        request.OwnerRole,
        request.RuntimeRole,
        request.OperationId.ToString("N"),
        _runtimePassword ?? string.Empty,
        runtimeConnectionLimit: 5);

    private string OwnerConnection(SchoolProvisionRequest request)
    {
        var builder = new NpgsqlConnectionStringBuilder(_maintenanceConnectionString)
        {
            Database = request.DatabaseName,
            Pooling = false,
            Options = $"-c role={request.OwnerRole}",
        };
        return builder.ConnectionString;
    }

    private static byte[] ManifestDigest(SchoolProvisionRequest request)
    {
        string canonical = string.Join(
            "\u001f",
            request.TenantId.ToString("N"),
            request.OperationId.ToString("N"),
            request.LoginCode,
            request.SchoolCode,
            request.SchoolCodeVerifiedAtUtc.ToUniversalTime().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            request.DisplayName,
            request.ClusterId,
            request.DatabaseName,
            request.OwnerRole,
            request.RuntimeRole,
            request.CredentialRef,
            request.SchoolYear);
        return SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
    }

    private async Task ExecuteMaintenanceAsync(string sql, CancellationToken ct)
    {
        try
        {
            await using var connection = new NpgsqlConnection(_maintenanceConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException)
        {
            throw new SchoolProvisionException(
                SchoolProvisionErrorCodes.StepFailed,
                "A maintenance grant could not be applied.");
        }
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value as string;
    }

    private static string HeadMigration() =>
        SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last();

    private static string FirstBlocker(IReadOnlyList<string> blockers) =>
        blockers.Count == 0 ? SchoolProvisionErrorCodes.ExistingSchool : blockers[0];

    private static string Quote(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string Sha256Hex(string canonical) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
}
