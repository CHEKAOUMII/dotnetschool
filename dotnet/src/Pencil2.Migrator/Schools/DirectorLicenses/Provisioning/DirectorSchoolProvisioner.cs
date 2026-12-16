using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Migrator.Schools.Invitations;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;

/// <summary>
/// Trusted, resumable school-provisioning workflow for unit 07, executed
/// outside HTTP on a caller-supplied registry <see cref="NpgsqlDataSource"/>.
/// It consumes <c>Approved</c> new-school rows from
/// <c>director.school_requests</c> (unit 06), reserves the school profile,
/// delegates tenant-database creation to the separated
/// <see cref="IDirectorTenantDatabaseProvisioner"/> (the web server holds no
/// DDL privilege), verifies the tenant database identity, and only then
/// issues a fingerprint-only invitation bound to the expected verified
/// director and to this request/operation. Every step is persisted in
/// <c>director.provisioning_steps</c> before the next begins, so an
/// interruption after the tenant database exists resumes at the next step
/// with the same operation instead of creating a second school or code.
/// When the trusted credential reference/destination is absent the request
/// parks in <c>WaitingForCredential</c> and no invitation is issued.
/// </summary>
public sealed class DirectorSchoolProvisioner
{
    private static readonly TimeSpan StaleRunningAfter = TimeSpan.FromMinutes(10);

    private readonly NpgsqlDataSource _registry;
    private readonly TimeProvider _clock;
    private readonly IDirectorTenantDatabaseProvisioner? _tenantProvisioner;
    private readonly Action<string>? _stepCheckpoint;

    public DirectorSchoolProvisioner(
        NpgsqlDataSource registry,
        TimeProvider? clock = null,
        IDirectorTenantDatabaseProvisioner? tenantProvisioner = null,
        Action<string>? stepCheckpoint = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
        _clock = clock ?? TimeProvider.System;
        _tenantProvisioner = tenantProvisioner;
        _stepCheckpoint = stepCheckpoint;
    }

    /// <summary>Runs or resumes provisioning for one Approved new-school request.</summary>
    public async Task<DirectorSchoolProvisioningResult> ProvisionAsync(
        DirectorSchoolProvisioningRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);
        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();

        ReserveOutcome reserve = await ReserveIdentityAsync(request, now, ct).ConfigureAwait(false);
        if (reserve.CompletedResult is not null)
        {
            return reserve.CompletedResult;
        }

        OperationRow operation = reserve.Operation;
        _stepCheckpoint?.Invoke(DirectorProvisioningSteps.ReserveIdentity);

        if (!reserve.TenantAlreadyVerified)
        {
            string? parkCode = ParkReason(operation);
            if (parkCode is not null || _tenantProvisioner is null)
            {
                parkCode ??= DirectorProvisioningErrorCodes.TenantProvisionerNotConfigured;
                await ParkWaitingForCredentialAsync(operation, parkCode, now, ct).ConfigureAwait(false);
                return ResultFor(operation, DirectorProvisioningStatuses.WaitingForCredential,
                    DirectorProvisioningSteps.EnsureTenantDatabase, invitation: null);
            }

            DirectorTenantProvisioningContext context = new(
                operation.TenantId,
                operation.SchoolRequestId,
                operation.SchoolCode,
                operation.ClusterId!,
                operation.DatabaseName!,
                operation.CredentialRef!);

            if (await RunEnsureStepAsync(operation, context, now, ct).ConfigureAwait(false))
            {
                _stepCheckpoint?.Invoke(DirectorProvisioningSteps.EnsureTenantDatabase);
            }

            if (await RunVerifyStepAsync(operation, context, now, ct).ConfigureAwait(false))
            {
                _stepCheckpoint?.Invoke(DirectorProvisioningSteps.VerifyTenantDatabaseIdentity);
            }
        }

        DirectorSchoolProvisioningResult issued = await IssueInvitationAsync(request, operation, now, ct)
            .ConfigureAwait(false);
        if (issued.PlaintextCode is not null)
        {
            _stepCheckpoint?.Invoke(DirectorProvisioningSteps.IssueInvitation);
        }

        return issued;
    }

    /// <summary>Current persisted state for one school request, without any plaintext code.</summary>
    public async Task<DirectorSchoolProvisioningResult> GetStatusAsync(Guid schoolRequestId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(schoolRequestId, Guid.Empty);
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        OperationRow? operation = await LoadOperationByRequestAsync(connection, null, schoolRequestId, ct)
            .ConfigureAwait(false);
        if (operation is null)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.SchoolRequestNotFound,
                "No provisioning operation exists for this school request.");
        }

        InvitationRow? invitation = await LoadLatestInvitationAsync(connection, null, operation.Id, ct)
            .ConfigureAwait(false);
        return ResultFor(operation, operation.Status, operation.CurrentStep, invitation);
    }

    private sealed record ReserveOutcome(
        OperationRow Operation, bool TenantAlreadyVerified, DirectorSchoolProvisioningResult? CompletedResult);

    private sealed record OperationRow(
        Guid Id,
        Guid SchoolRequestId,
        Guid TenantId,
        Guid DirectorId,
        string SchoolCode,
        string? ClusterId,
        string? DatabaseName,
        string? CredentialRef,
        string Status,
        string CurrentStep);

    private sealed record InvitationRow(
        Guid Id, string Status, DateTimeOffset ExpiresAt, Guid? AssignmentId, DateTimeOffset IssuedAt);

    private sealed record SchoolRequestRow(
        Guid Id,
        Guid DirectorId,
        Guid? TenantId,
        string Kind,
        string SchoolCode,
        string SchoolName,
        string Academy,
        string Directorate,
        string? Commune,
        string[] Cycles,
        string Status);

    private async Task<ReserveOutcome> ReserveIdentityAsync(
        DirectorSchoolProvisioningRequest request, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        SchoolRequestRow schoolRequest = await LoadSchoolRequestForUpdateAsync(connection, transaction, request.SchoolRequestId, ct)
            .ConfigureAwait(false)
            ?? throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.SchoolRequestNotFound,
                "The school request does not exist.");

        // Serialize reserve/creation races for this request; the unique
        // operation indexes remain the final guard.
        await ExecuteAsync(connection, transaction,
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", ct,
            ("key", string.Create(CultureInfo.InvariantCulture,
                $"director.provisioning.{request.SchoolRequestId:N}"))).ConfigureAwait(false);
        if (!IsNewSchoolKind(schoolRequest.Kind))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.NotNewSchool,
                "Only an Approved new-school request enters provisioning; existing-school requests use the handover path.");
        }

        OperationRow? stored = await LoadOperationByRequestAsync(connection, transaction, request.SchoolRequestId, ct)
            .ConfigureAwait(false);

        if (string.Equals(stored?.Status, DirectorProvisioningStatuses.Completed, StringComparison.Ordinal)
            || string.Equals(schoolRequest.Status, DirectorProvisioningStatuses.Completed, StringComparison.Ordinal))
        {
            InvitationRow? consumed = stored is null
                ? null
                : await LoadLatestInvitationAsync(connection, transaction, stored.Id, ct).ConfigureAwait(false);
            DirectorSchoolProvisioningResult completed = stored is null
                ? throw new DirectorProvisioningException(
                    DirectorProvisioningErrorCodes.StepFailed,
                    "The school request is Completed but has no provisioning operation.")
                : ResultFor(stored, DirectorProvisioningStatuses.Completed,
                    DirectorProvisioningSteps.Completed, consumed);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return new ReserveOutcome(stored, TenantAlreadyVerified: true, completed);
        }

        if (schoolRequest.Status is not ("Approved" or "Provisioning" or "WaitingForCredential" or "InvitationReady"))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.SchoolRequestNotApproved,
                "Only an Approved (or already provisioning) new-school request can be provisioned.");
        }

        Guid? reservedTenant = stored?.TenantId ?? schoolRequest.TenantId;
        if (request.TenantId is Guid supplied
            && reservedTenant is Guid reserved
            && supplied != reserved)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.TenantMismatch,
                "The supplied tenant does not match the tenant reserved for this school request.");
        }

        Guid tenantId = request.TenantId ?? reservedTenant ?? Guid.NewGuid();
        string? clusterId = MergeDestination(stored?.ClusterId, TrimOrNull(request.ClusterId), nameof(request.ClusterId));
        string? databaseName = MergeDestination(stored?.DatabaseName, TrimOrNull(request.DatabaseName), nameof(request.DatabaseName));
        string? credentialRef = MergeDestination(stored?.CredentialRef, TrimOrNull(request.CredentialRef), nameof(request.CredentialRef));
        if (stored is not null
            && !string.Equals(stored.SchoolCode, schoolRequest.SchoolCode, StringComparison.Ordinal))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.DestinationMismatch,
                "The provisioning operation is bound to a different school code than the request.");
        }

        await ReserveProfileAsync(connection, transaction, schoolRequest, tenantId, ct).ConfigureAwait(false);

        OperationRow operation;
        if (stored is null)
        {
            operation = new OperationRow(
                Guid.NewGuid(), schoolRequest.Id, tenantId, schoolRequest.DirectorId,
                schoolRequest.SchoolCode, clusterId, databaseName, credentialRef,
                DirectorProvisioningStatuses.Provisioning, DirectorProvisioningSteps.ReserveIdentity);
            await ExecuteAsync(connection, transaction, """
                INSERT INTO director.provisioning_operations
                    (id, school_request_id, tenant_id, director_id, school_code,
                     cluster_id, database_name, credential_ref, status, current_step,
                     attempt_count, last_error_code, revision, created_at, updated_at)
                VALUES
                    (@id, @request_id, @tenant_id, @director_id, @school_code,
                     @cluster_id, @database_name, @credential_ref, 'Provisioning', 'ReserveIdentity',
                     1, NULL, 1, @now, @now)
                """, ct,
                ("id", operation.Id), ("request_id", operation.SchoolRequestId),
                ("tenant_id", tenantId), ("director_id", operation.DirectorId),
                ("school_code", operation.SchoolCode), ("cluster_id", clusterId),
                ("database_name", databaseName), ("credential_ref", credentialRef), ("now", now))
                .ConfigureAwait(false);
        }
        else
        {
            operation = stored with
            {
                ClusterId = clusterId,
                DatabaseName = databaseName,
                CredentialRef = credentialRef,
            };
            await ExecuteAsync(connection, transaction, """
                UPDATE director.provisioning_operations
                SET cluster_id = @cluster_id, database_name = @database_name,
                    credential_ref = @credential_ref, attempt_count = attempt_count + 1,
                    last_error_code = NULL, revision = revision + 1, updated_at = @now
                WHERE id = @id
                """, ct,
                ("cluster_id", clusterId), ("database_name", databaseName),
                ("credential_ref", credentialRef), ("now", now), ("id", operation.Id))
                .ConfigureAwait(false);
        }

        await ExecuteAsync(connection, transaction, """
            UPDATE director.school_requests
            SET tenant_id = @tenant_id
            WHERE id = @request_id AND tenant_id IS NULL
            """, ct, ("tenant_id", tenantId), ("request_id", schoolRequest.Id)).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE director.school_requests
            SET status = 'Provisioning', revision = revision + 1
            WHERE id = @request_id AND status IN ('Approved', 'WaitingForCredential')
            """, ct, ("request_id", schoolRequest.Id)).ConfigureAwait(false);

        foreach (string step in DirectorProvisioningSteps.All)
        {
            await ExecuteAsync(connection, transaction, """
                INSERT INTO director.provisioning_steps
                    (provisioning_operation_id, step, status, attempt_count, updated_at)
                VALUES (@operation_id, @step, 'Pending', 0, @now)
                ON CONFLICT (provisioning_operation_id, step) DO NOTHING
                """, ct, ("operation_id", operation.Id), ("step", step), ("now", now)).ConfigureAwait(false);
        }

        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_steps
            SET status = 'Succeeded', completed_at = @now, attempt_count = attempt_count + 1,
                last_error_code = NULL, updated_at = @now
            WHERE provisioning_operation_id = @operation_id AND step = 'ReserveIdentity'
              AND status <> 'Succeeded'
            """, ct, ("operation_id", operation.Id), ("now", now)).ConfigureAwait(false);

        // Tenant steps are only re-run until the operation first reaches
        // InvitationReady. A reissue after that point goes straight to the
        // issue step and must never regress the operation to Provisioning
        // or WaitingForCredential (which would strand a live invitation).
        bool tenantAlreadyVerified =
            string.Equals(schoolRequest.Status, DirectorProvisioningStatuses.InvitationReady, StringComparison.Ordinal)
            || string.Equals(stored?.Status, DirectorProvisioningStatuses.InvitationReady, StringComparison.Ordinal);
        if (request.ReissueInvitation && stored is not null
            && string.Equals(stored.Status, DirectorProvisioningStatuses.InvitationReady, StringComparison.Ordinal))
        {
            await ExecuteAsync(connection, transaction, """
                UPDATE director.provisioning_steps
                SET status = 'Pending', started_at = NULL, completed_at = NULL,
                    last_error_code = NULL, updated_at = @now
                WHERE provisioning_operation_id = @operation_id AND step = 'IssueInvitation'
                """, ct, ("operation_id", operation.Id), ("now", now)).ConfigureAwait(false);
        }

        string operationStatus = tenantAlreadyVerified
            ? DirectorProvisioningStatuses.InvitationReady
            : DirectorProvisioningStatuses.Provisioning;
        string operationStep = tenantAlreadyVerified
            ? DirectorProvisioningSteps.IssueInvitation
            : DirectorProvisioningSteps.EnsureTenantDatabase;
        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_operations
            SET status = @status, current_step = @step, updated_at = @now
            WHERE id = @id
            """, ct, ("status", operationStatus), ("step", operationStep),
                ("now", now), ("id", operation.Id)).ConfigureAwait(false);
        operation = operation with { Status = operationStatus, CurrentStep = operationStep };

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new ReserveOutcome(operation, tenantAlreadyVerified, CompletedResult: null);
    }

    private static async Task ReserveProfileAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        SchoolRequestRow schoolRequest, Guid tenantId, CancellationToken ct)
    {
        Guid? codeOwner = await ScalarGuidAsync(connection, transaction, """
            SELECT tenant_id FROM director.school_profiles WHERE school_code = @school_code
            """, ct, ("school_code", schoolRequest.SchoolCode)).ConfigureAwait(false);
        if (codeOwner is Guid owner && owner != tenantId)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.SchoolCodeConflict,
                "The approved school code is already reserved by a different tenant profile.");
        }

        string? profileCode = await ScalarStringAsync(connection, transaction, """
            SELECT school_code FROM director.school_profiles WHERE tenant_id = @tenant_id
            """, ct, ("tenant_id", tenantId)).ConfigureAwait(false);
        if (profileCode is not null)
        {
            if (!string.Equals(profileCode, schoolRequest.SchoolCode, StringComparison.Ordinal))
            {
                throw new DirectorProvisioningException(
                    DirectorProvisioningErrorCodes.SchoolCodeConflict,
                    "The tenant profile is bound to a different school code than the request.");
            }

            return;
        }

        await ExecuteAsync(connection, transaction, """
            INSERT INTO director.school_profiles
                (tenant_id, school_code, school_name, academy, directorate, commune, cycles)
            VALUES
                (@tenant_id, @school_code, @school_name, @academy, @directorate, @commune, @cycles)
            """, ct,
            ("tenant_id", tenantId), ("school_code", schoolRequest.SchoolCode),
            ("school_name", schoolRequest.SchoolName), ("academy", schoolRequest.Academy),
            ("directorate", schoolRequest.Directorate), ("commune", schoolRequest.Commune),
            ("cycles", schoolRequest.Cycles)).ConfigureAwait(false);
    }

    private async Task<bool> RunEnsureStepAsync(
        OperationRow operation, DirectorTenantProvisioningContext context, DateTimeOffset now, CancellationToken ct)
    {
        if (!await ClaimStepAsync(operation.Id, DirectorProvisioningSteps.EnsureTenantDatabase, now, ct)
                .ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            await _tenantProvisioner!.EnsureTenantDatabaseAsync(context, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string code = SanitizeErrorCode(ex);
            await FailStepAsync(operation.Id, DirectorProvisioningSteps.EnsureTenantDatabase, code, now, ct)
                .ConfigureAwait(false);
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.StepFailed,
                $"Step {DirectorProvisioningSteps.EnsureTenantDatabase} failed ({ex.GetType().Name}); " +
                "resume with the same school request and trusted destination.");
        }

        await CompleteStepAsync(operation.Id, DirectorProvisioningSteps.EnsureTenantDatabase, now, ct)
            .ConfigureAwait(false);
        return true;
    }

    private async Task<bool> RunVerifyStepAsync(
        OperationRow operation, DirectorTenantProvisioningContext context, DateTimeOffset now, CancellationToken ct)
    {
        if (!await ClaimStepAsync(operation.Id, DirectorProvisioningSteps.VerifyTenantDatabaseIdentity, now, ct)
                .ConfigureAwait(false))
        {
            return false;
        }

        bool verified;
        try
        {
            verified = await _tenantProvisioner!.VerifyTenantDatabaseIdentityAsync(context, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await FailStepAsync(operation.Id, DirectorProvisioningSteps.VerifyTenantDatabaseIdentity,
                DirectorProvisioningErrorCodes.StepFailed, now, ct).ConfigureAwait(false);
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.StepFailed,
                $"Step {DirectorProvisioningSteps.VerifyTenantDatabaseIdentity} failed ({ex.GetType().Name}); " +
                "no invitation is issued until the tenant identity verifies.");
        }

        if (!verified)
        {
            await FailStepAsync(operation.Id, DirectorProvisioningSteps.VerifyTenantDatabaseIdentity,
                DirectorProvisioningErrorCodes.TenantIdentityMismatch, now, ct).ConfigureAwait(false);
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.TenantIdentityMismatch,
                "The tenant database identity does not match this tenant, database and school code; " +
                "no invitation is issued. Resume after correcting the destination.");
        }

        await CompleteStepAsync(operation.Id, DirectorProvisioningSteps.VerifyTenantDatabaseIdentity, now, ct)
            .ConfigureAwait(false);
        return true;
    }

    private async Task<DirectorSchoolProvisioningResult> IssueInvitationAsync(
        DirectorSchoolProvisioningRequest request, OperationRow operation, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        OperationRow current = await LoadOperationForUpdateAsync(connection, transaction, operation.Id, ct)
            .ConfigureAwait(false)
            ?? throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.StepFailed,
                "The provisioning operation disappeared during issuance.");

        InvitationRow? latest = await LoadLatestInvitationForUpdateAsync(connection, transaction, current.Id, ct)
            .ConfigureAwait(false);
        if (latest is not null
            && string.Equals(latest.Status, "Consumed", StringComparison.Ordinal))
        {
            await ExecuteAsync(connection, transaction, """
                UPDATE director.provisioning_operations
                SET status = 'Completed', current_step = 'Completed', updated_at = @now
                WHERE id = @id
                """, ct, ("now", now), ("id", current.Id)).ConfigureAwait(false);
            DirectorSchoolProvisioningResult completed = ResultFor(
                current with { Status = DirectorProvisioningStatuses.Completed, CurrentStep = DirectorProvisioningSteps.Completed },
                DirectorProvisioningStatuses.Completed, DirectorProvisioningSteps.Completed, latest);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return completed;
        }

        bool? directorVerified = await ScalarBoolAsync(connection, transaction, """
            SELECT status = 'Active' AND verified_at IS NOT NULL
            FROM director.accounts WHERE id = @director_id
            """, ct, ("director_id", current.DirectorId)).ConfigureAwait(false);
        if (directorVerified is not true)
        {
            await MarkStepInTransactionAsync(connection, transaction, current.Id,
                DirectorProvisioningSteps.IssueInvitation, "Failed",
                DirectorProvisioningErrorCodes.DirectorNotVerified, now, ct).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, """
                UPDATE director.provisioning_operations
                SET last_error_code = @code, updated_at = @now WHERE id = @id
                """, ct, ("code", DirectorProvisioningErrorCodes.DirectorNotVerified),
                    ("now", now), ("id", current.Id)).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.DirectorNotVerified,
                "The expected director account is missing or not verified; no invitation is issued for it.");
        }

        if (latest is not null
            && string.Equals(latest.Status, "Issued", StringComparison.Ordinal)
            && latest.ExpiresAt > now
            && !request.ReissueInvitation)
        {
            await MarkStepInTransactionAsync(connection, transaction, current.Id,
                DirectorProvisioningSteps.IssueInvitation, "Succeeded", null, now, ct).ConfigureAwait(false);
            await MarkInvitationReadyInTransactionAsync(connection, transaction, current, now, ct)
                .ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return ResultFor(current, DirectorProvisioningStatuses.InvitationReady,
                DirectorProvisioningSteps.IssueInvitation, latest);
        }

        if (latest is not null
            && string.Equals(latest.Status, "Issued", StringComparison.Ordinal))
        {
            await ExecuteAsync(connection, transaction, """
                UPDATE director.invitations SET status = 'Superseded' WHERE id = @id
                """, ct, ("id", latest.Id)).ConfigureAwait(false);
        }

        byte[] tokenBytes = IsolatedInvitationTokenFingerprint.GenerateTokenBytes();
        string plaintext = IsolatedInvitationTokenFingerprint.EncodeTokenText(tokenBytes);
        string fingerprint = IsolatedInvitationTokenFingerprint.ComputeFingerprintHex(tokenBytes);
        DateTimeOffset expiresAt = now.Add(request.InvitationLifetime);
        Guid invitationId = Guid.NewGuid();
        await ExecuteAsync(connection, transaction, """
            INSERT INTO director.invitations
                (id, provisioning_operation_id, school_request_id, tenant_id,
                 expected_director_id, code_fingerprint, status, issued_at, expires_at)
            VALUES
                (@id, @operation_id, @request_id, @tenant_id,
                 @director_id, @fingerprint, 'Issued', @issued_at, @expires_at)
            """, ct,
            ("id", invitationId), ("operation_id", current.Id),
            ("request_id", current.SchoolRequestId), ("tenant_id", current.TenantId),
            ("director_id", current.DirectorId), ("fingerprint", fingerprint),
            ("issued_at", now), ("expires_at", expiresAt)).ConfigureAwait(false);

        await MarkStepInTransactionAsync(connection, transaction, current.Id,
            DirectorProvisioningSteps.IssueInvitation, "Succeeded", null, now, ct).ConfigureAwait(false);
        await MarkInvitationReadyInTransactionAsync(connection, transaction, current, now, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        InvitationRow issuedRow = new(invitationId, "Issued", expiresAt, AssignmentId: null, IssuedAt: now);
        DirectorSchoolProvisioningResult fresh = ResultFor(current,
            DirectorProvisioningStatuses.InvitationReady, DirectorProvisioningSteps.IssueInvitation, issuedRow);
        return fresh with { PlaintextCode = plaintext };
    }

    private static async Task MarkInvitationReadyInTransactionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        OperationRow operation, DateTimeOffset now, CancellationToken ct)
    {
        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_operations
            SET status = 'InvitationReady', current_step = 'IssueInvitation',
                last_error_code = NULL, revision = revision + 1, updated_at = @now
            WHERE id = @id
            """, ct, ("now", now), ("id", operation.Id)).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE director.school_requests
            SET status = 'InvitationReady', revision = revision + 1
            WHERE id = @request_id AND status <> 'Completed'
            """, ct, ("request_id", operation.SchoolRequestId)).ConfigureAwait(false);
    }

    private async Task<bool> ClaimStepAsync(
        Guid operationId, string step, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var load = new NpgsqlCommand("""
            SELECT status, started_at
            FROM director.provisioning_steps
            WHERE provisioning_operation_id = @operation_id AND step = @step
            FOR UPDATE
            """, connection, transaction);
        load.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        load.Parameters.Add(new NpgsqlParameter("step", NpgsqlDbType.Text) { Value = step });
        string? status;
        DateTimeOffset? startedAt;
        await using (NpgsqlDataReader reader = await load.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                throw new DirectorProvisioningException(
                    DirectorProvisioningErrorCodes.StepFailed,
                    "The provisioning step ledger is missing a step row; re-run provisioning to recreate it.");
            }

            status = reader.GetString(0);
            startedAt = reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1);
        }

        if (string.Equals(status, "Succeeded", StringComparison.Ordinal))
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return false;
        }

        if (string.Equals(status, "Running", StringComparison.Ordinal)
            && startedAt is DateTimeOffset started
            && now - started < StaleRunningAfter)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.StepInProgress,
                $"Step {step} is already running for this operation; resume after it finishes or goes stale.");
        }

        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_steps
            SET status = 'Running', started_at = @now, completed_at = NULL,
                attempt_count = attempt_count + 1, last_error_code = NULL, updated_at = @now
            WHERE provisioning_operation_id = @operation_id AND step = @step
            """, ct, ("operation_id", operationId), ("step", step), ("now", now)).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task CompleteStepAsync(Guid operationId, string step, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await MarkStepInTransactionAsync(connection, transaction, operationId, step, "Succeeded", null, now, ct)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_operations
            SET current_step = @next_step, updated_at = @now
            WHERE id = @operation_id
            """, ct,
            ("next_step", NextStep(step)), ("now", now), ("operation_id", operationId)).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task FailStepAsync(
        Guid operationId, string step, string errorCode, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await MarkStepInTransactionAsync(connection, transaction, operationId, step, "Failed", errorCode, now, ct)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_operations
            SET status = 'Provisioning', current_step = @step, last_error_code = @code, updated_at = @now
            WHERE id = @operation_id AND status <> 'Completed'
            """, ct, ("step", step), ("code", errorCode), ("now", now), ("operation_id", operationId))
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private async Task ParkWaitingForCredentialAsync(
        OperationRow operation, string errorCode, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_operations
            SET status = 'WaitingForCredential', current_step = 'EnsureTenantDatabase',
                last_error_code = @code, revision = revision + 1, updated_at = @now
            WHERE id = @id AND status IN ('Provisioning', 'WaitingForCredential')
            """, ct, ("code", errorCode), ("now", now), ("id", operation.Id)).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE director.school_requests
            SET status = 'WaitingForCredential', revision = revision + 1
            WHERE id = @request_id AND status IN ('Approved', 'Provisioning', 'WaitingForCredential')
            """, ct, ("request_id", operation.SchoolRequestId)).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task MarkStepInTransactionAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid operationId, string step, string status, string? errorCode, DateTimeOffset now, CancellationToken ct)
    {
        await ExecuteAsync(connection, transaction, """
            UPDATE director.provisioning_steps
            SET status = @status, last_error_code = @code, updated_at = @now,
                completed_at = CASE WHEN @status = 'Succeeded' THEN @now ELSE completed_at END
            WHERE provisioning_operation_id = @operation_id AND step = @step
            """, ct,
            ("status", status), ("code", errorCode), ("now", now),
            ("operation_id", operationId), ("step", step)).ConfigureAwait(false);
    }

    private static string NextStep(string step) => step switch
    {
        DirectorProvisioningSteps.EnsureTenantDatabase => DirectorProvisioningSteps.VerifyTenantDatabaseIdentity,
        DirectorProvisioningSteps.VerifyTenantDatabaseIdentity => DirectorProvisioningSteps.IssueInvitation,
        _ => step,
    };

    private static string? ParkReason(OperationRow operation)
    {
        if (string.IsNullOrWhiteSpace(operation.CredentialRef))
        {
            return DirectorProvisioningErrorCodes.CredentialMissing;
        }

        if (string.IsNullOrWhiteSpace(operation.ClusterId) || string.IsNullOrWhiteSpace(operation.DatabaseName))
        {
            return DirectorProvisioningErrorCodes.DestinationMissing;
        }

        return null;
    }

    private static DirectorSchoolProvisioningResult ResultFor(
        OperationRow operation, string status, string currentStep, InvitationRow? invitation) => new(
            operation.Id,
            operation.SchoolRequestId,
            operation.TenantId,
            status,
            currentStep,
            invitation is { Status: "Issued" or "Consumed" } ? invitation.Id : null,
            PlaintextCode: null,
            invitation?.ExpiresAt,
            invitation?.AssignmentId);

    private static bool IsNewSchoolKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return false;
        }

        // Canonical unit-06 spelling is "NewSchool"; accept the same client
        // spellings its normalizer accepts, fail closed on anything else
        // (JoinExisting / Transfer must never provision a second database).
        string key = kind.Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);
        return string.Equals(key, "NewSchool", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "New", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "Create", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "CreateSchool", StringComparison.OrdinalIgnoreCase);
    }

    private static string? MergeDestination(string? stored, string? supplied, string field)
    {
        if (stored is not null && supplied is not null
            && !string.Equals(stored, supplied, StringComparison.Ordinal))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.DestinationMismatch,
                string.Create(CultureInfo.InvariantCulture,
                    $"The supplied {field} does not match the destination already bound to this operation."));
        }

        return supplied ?? stored;
    }

    private static void ValidateRequest(DirectorSchoolProvisioningRequest request)
    {
        if (request.SchoolRequestId == Guid.Empty
            || (request.TenantId is Guid tenant && tenant == Guid.Empty)
            || request.InvitationLifetime < TimeSpan.FromHours(1)
            || request.InvitationLifetime > TimeSpan.FromHours(720))
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.InvalidRequest,
                "A school request id, a non-empty tenant and a 1-720 hour invitation lifetime are required.");
        }

        ValidateClusterToken(request.ClusterId);
        ValidateDatabaseName(request.DatabaseName);
    }

    private static void ValidateClusterToken(string? value)
    {
        string? trimmed = TrimOrNull(value);
        if (trimmed is null)
        {
            return;
        }

        bool valid = trimmed.Length is >= 1 and <= 64
            && char.IsAsciiLetterOrDigit(trimmed[0])
            && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
        if (!valid)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.InvalidRequest,
                "The cluster identifier contains unsupported characters.");
        }
    }

    private static void ValidateDatabaseName(string? value)
    {
        string? trimmed = TrimOrNull(value);
        if (trimmed is null)
        {
            return;
        }

        bool valid = trimmed.Length is >= 1 and <= 63
            && (trimmed[0] is (>= 'a' and <= 'z') or '_')
            && trimmed.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
            && trimmed is not ("postgres" or "template0" or "template1" or "public");
        if (!valid)
        {
            throw new DirectorProvisioningException(
                DirectorProvisioningErrorCodes.InvalidRequest,
                "The tenant database name must be a lowercase PostgreSQL identifier and not a reserved name.");
        }
    }

    private static string SanitizeErrorCode(Exception exception)
    {
        if (exception is DirectorProvisioningException provision
            && IsSafeErrorCode(provision.ErrorCode))
        {
            return provision.ErrorCode;
        }

        return DirectorProvisioningErrorCodes.StepFailed;
    }

    private static bool IsSafeErrorCode(string? code) =>
        !string.IsNullOrWhiteSpace(code)
        && code.Length <= 64
        && code.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    private static string? TrimOrNull(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static async Task<SchoolRequestRow?> LoadSchoolRequestForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid requestId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, director_id, tenant_id, kind, school_code, school_name,
                   academy, directorate, commune, cycles, status
            FROM director.school_requests
            WHERE id = @request_id
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("request_id", NpgsqlDbType.Uuid) { Value = requestId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolRequestRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetFieldValue<string[]>(9),
            reader.GetString(10));
    }

    private static async Task<OperationRow?> LoadOperationByRequestAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid schoolRequestId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, school_request_id, tenant_id, director_id, school_code,
                   cluster_id, database_name, credential_ref, status, current_step
            FROM director.provisioning_operations
            WHERE school_request_id = @request_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("request_id", NpgsqlDbType.Uuid) { Value = schoolRequestId });
        return await ReadOperationAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<OperationRow?> LoadOperationForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, school_request_id, tenant_id, director_id, school_code,
                   cluster_id, database_name, credential_ref, status, current_step
            FROM director.provisioning_operations
            WHERE id = @operation_id
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        return await ReadOperationAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<OperationRow?> ReadOperationAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new OperationRow(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8), reader.GetString(9));
    }

    private static async Task<InvitationRow?> LoadLatestInvitationAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, Guid operationId, CancellationToken ct) =>
        await LoadLatestInvitationCoreAsync(connection, transaction, operationId, forUpdate: false, ct)
            .ConfigureAwait(false);

    private static async Task<InvitationRow?> LoadLatestInvitationForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, CancellationToken ct) =>
        await LoadLatestInvitationCoreAsync(connection, transaction, operationId, forUpdate: true, ct)
            .ConfigureAwait(false);

    private static async Task<InvitationRow?> LoadLatestInvitationCoreAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction,
        Guid operationId, bool forUpdate, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT id, status, expires_at, assignment_id, issued_at
            FROM director.invitations
            WHERE provisioning_operation_id = @operation_id
            ORDER BY issued_at DESC, id DESC
            LIMIT 1
            """
            + (forUpdate ? " FOR UPDATE" : string.Empty),
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new InvitationRow(
            reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4));
    }

    private static async Task<Guid?> ScalarGuidAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        object? scalar = await ScalarAsync(connection, transaction, sql, ct, parameters).ConfigureAwait(false);
        return scalar is Guid guid ? guid : null;
    }

    private static async Task<string?> ScalarStringAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        object? scalar = await ScalarAsync(connection, transaction, sql, ct, parameters).ConfigureAwait(false);
        return scalar as string;
    }

    private static async Task<bool?> ScalarBoolAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        object? scalar = await ScalarAsync(connection, transaction, sql, ct, parameters).ConfigureAwait(false);
        return scalar is bool value ? value : null;
    }

    private static async Task<object?> ScalarAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddParameters(command, parameters);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        AddParameters(command, parameters);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static void AddParameters(
        NpgsqlCommand command, IEnumerable<(string Name, object? Value)> parameters)
    {
        foreach ((string name, object? value) in parameters)
        {
            if (value is string[] cycles)
            {
                command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Text)
                {
                    Value = cycles,
                });
            }
            else
            {
                command.Parameters.Add(new NpgsqlParameter(name, value ?? DBNull.Value));
            }
        }
    }
}
