using System.Globalization;
using Npgsql;
using Pencil2.Infrastructure.PostgreSql.Registry;

namespace Pencil2.Migrator.Schools.Registry;

/// <summary>
/// Operator-side school registry service built on the existing
/// <see cref="RegistrySchema"/> plus the provisioning tables from
/// <see cref="SchoolRegistrySchema"/> (spec §3.1–§3.3, batch 10). It owns only
/// registry facts — reservation, conflict checks, step progress/attempts,
/// sanitized errors, audit receipts, safe resume, and the
/// Provisioning → Active / Suspended transitions — never school rows,
/// passwords or credential secrets. The integrator wires these calls into the
/// <c>school plan/provision/resume/verify/suspend/reactivate</c> commands and
/// executes the physical steps (CREATE DATABASE, schema apply, first
/// Directeur) between the step calls recorded here.
/// </summary>
/// <remarks>
/// Concurrency and idempotency contract:
/// <list type="bullet">
/// <item>Every mutating call runs in one registry transaction that first takes
/// <c>pg_advisory_xact_lock</c> on the normalized login code, serializing
/// competing calls for the same code across processes; the unique indexes on
/// <c>registry.tenants</c> remain the backstop for cross-code destination
/// races.</item>
/// <item>Every mutating call carries a caller-generated stable operation id.
/// Replaying it with the same payload returns the stored receipt without a
/// second side effect; replaying it with a different payload is a conflict.
/// Rejections are recorded (failed operation row when the id is still free,
/// plus an append-only audit event) before the exception is thrown.</item>
/// <item>Arguments are validated before any connection is opened, and stored
/// error text is always a slug plus sanitized detail (see
/// <see cref="SchoolRegistryErrors"/>).</item>
/// <item>One short-lived connection is opened per call from the supplied
/// registry connection string, so a single instance is safe to share across
/// threads.</item>
/// </list>
/// </remarks>
public sealed class SchoolRegistry
{
    private const string StatusProvisioning = "Provisioning";
    private const string StatusActive = "Active";
    private const string StatusSuspended = "Suspended";
    private const string StatusMaintenance = "Maintenance";
    private const string StatusAwaitingActivation = "AwaitingActivation";

    private const string ActionReserve = "Reserve";
    private const string ActionActivate = "Activate";
    private const string ActionSuspend = "Suspend";
    private const string ActionReactivate = "Reactivate";
    private const string ActionResume = "Resume";
    private const string AuditAdoptPreWriteRollback = "AdoptPreWriteRollback";
    private const string AuditRotateCredential = "RotateCredential";

    private const string AuditStepBegin = "StepBegin";
    private const string AuditStepComplete = "StepComplete";
    private const string AuditStepFail = "StepFail";

    private const string OutcomeSucceeded = "Succeeded";
    private const string OutcomeFailed = "Failed";

    private const string SqlStateUniqueViolation = "23505";
    private const string SqlStateCheckViolation = "23514";

    private readonly string _registryConnectionString;

    /// <summary>Creates the service over a provisioner registry connection string.</summary>
    /// <param name="registryConnectionString">
    /// Connection to the central registry database (provisioner role). It is
    /// never logged or included in exception messages.
    /// </param>
    public SchoolRegistry(string registryConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnectionString);
        _registryConnectionString = registryConnectionString.Trim();
    }

    /// <summary>
    /// Creates or upgrades the base registry schema and the provisioning
    /// tables. Run once before accepting concurrent operations. Reads never run DDL.
    /// </summary>
    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);
        await SchoolRegistrySchema.MigrateAsync(connection, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Read-only conflict probe (spec §3.1 <c>school plan</c>): reports every
    /// existing tenant owning the probed tenant id, login code, destination
    /// or production school code. Writes nothing.
    /// </summary>
    public async Task<SchoolConflictCheckResult> CheckConflictsAsync(
        SchoolConflictProbe probe,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        string loginCode = SchoolRegistryValidation.NormalizeLoginCode(probe.LoginCode);
        Guid? tenantId = probe.TenantId;
        if (tenantId is Guid probeId)
        {
            SchoolRegistryValidation.RequireId(probeId, nameof(tenantId));
        }

        SchoolRegistryValidation.RequireDefined(probe.TenantKind, "TenantKind");
        string? schoolCode = SchoolRegistryValidation.NormalizeSchoolCode(probe.SchoolCode);
        string? clusterId = null;
        string? databaseName = null;
        if (!string.IsNullOrWhiteSpace(probe.ClusterId) || !string.IsNullOrWhiteSpace(probe.DatabaseName))
        {
            clusterId = SchoolRegistryValidation.RequireText(probe.ClusterId, "ClusterId", "cluster");
            databaseName = SchoolRegistryValidation.RequireText(probe.DatabaseName, "DatabaseName", "database");
        }

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        List<SchoolTargetConflict> conflicts = [];
        if (tenantId is Guid existingId)
        {
            SchoolTenantSnapshot? byId =
                await LoadTenantByIdAsync(connection, transaction, existingId, ct).ConfigureAwait(false);
            if (byId is not null)
            {
                conflicts.Add(new SchoolTargetConflict(
                    "tenant-id",
                    byId.TenantId,
                    "Tenant id is already registered."));
            }
        }

        SchoolTenantSnapshot? byCode =
            await LoadTenantByLoginCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
        if (byCode is not null)
        {
            conflicts.Add(new SchoolTargetConflict(
                "login-code",
                byCode.TenantId,
                $"Login code '{loginCode}' is already registered."));
        }

        if (clusterId is not null && databaseName is not null)
        {
            SchoolTenantSnapshot? byDestination = await LoadTenantByDestinationAsync(
                connection, transaction, clusterId, databaseName, ct).ConfigureAwait(false);
            if (byDestination is not null)
            {
                conflicts.Add(new SchoolTargetConflict(
                    "destination",
                    byDestination.TenantId,
                    $"Destination '{clusterId}/{databaseName}' is already registered."));
            }
        }

        if (probe.TenantKind == SchoolTenantKind.Production && schoolCode is not null)
        {
            SchoolTenantSnapshot? bySchoolCode = await LoadTenantBySchoolCodeAsync(
                connection, transaction, schoolCode, ct).ConfigureAwait(false);
            if (bySchoolCode is not null)
            {
                conflicts.Add(new SchoolTargetConflict(
                    "school-code",
                    bySchoolCode.TenantId,
                    $"Official school code '{schoolCode}' is already registered for another production tenant."));
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new SchoolConflictCheckResult(conflicts.Count == 0, loginCode, conflicts);
    }

    /// <summary>
    /// Reserves a tenant in <c>Provisioning</c> status (spec §3.2 step 1)
    /// under the login-code advisory lock. A retry with the same operation id
    /// and payload returns the existing reservation; a retry with a new
    /// operation id but identical tenant/routing payload is treated as an
    /// already-reserved replay. Any identity mismatch is a recorded conflict.
    /// </summary>
    public async Task<SchoolOperationResult> ReserveAsync(
        SchoolReserveRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        string loginCode = SchoolRegistryValidation.NormalizeLoginCode(request.LoginCode);
        SchoolRegistryValidation.RequireDefined(request.TenantKind, "TenantKind");
        string tenantKind = request.TenantKind.ToString();
        string? schoolCode = SchoolRegistryValidation.NormalizeSchoolCode(request.SchoolCode);
        if (request.TenantKind == SchoolTenantKind.Production
            && (schoolCode is null || request.SchoolCodeVerifiedAtUtc is null))
        {
            throw new ArgumentException(
                "A production tenant requires an official school code and its verification moment.",
                nameof(request));
        }

        string displayName = SchoolRegistryValidation.RequireText(request.DisplayName, "DisplayName", "display name");
        string clusterId = SchoolRegistryValidation.RequireText(request.ClusterId, "ClusterId", "cluster");
        string databaseName = SchoolRegistryValidation.RequireText(request.DatabaseName, "DatabaseName", "database");
        string credentialRef = SchoolRegistryValidation.RequireText(request.CredentialRef, "CredentialRef", "credential reference");
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolOperationResult? result = null;
        SchoolRegistryException? rejection = null;
        OperationWrite? rejectedOperation = new OperationWrite(
            operationId, tenantId, loginCode, ActionReserve, actor, reason,
            OutcomeFailed, null, null, clusterId, databaseName, null, null, null);
        AuditWrite? rejectedAudit = new AuditWrite(
            operationId, tenantId, actor, ActionReserve, reason, OutcomeFailed, null);

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);

                OperationRow? existingOperation =
                    await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                if (existingOperation is not null)
                {
                    if (OperationMatches(existingOperation, tenantId, loginCode, ActionReserve, clusterId, databaseName)
                        && existingOperation.Status != OutcomeSucceeded)
                    {
                        rejection = new SchoolRegistryStateException(
                            existingOperation.ErrorCode ?? "operation-failed",
                            "This reservation operation already failed; use a new operation id to retry.");
                        rejectedOperation = null;
                        rejectedAudit = null;
                    }
                    else if (OperationMatches(existingOperation, tenantId, loginCode, ActionReserve, clusterId, databaseName))
                    {
                        SchoolTenantSnapshot? existingTenant = await LoadTenantByIdAsync(
                            connection, transaction, tenantId, ct).ConfigureAwait(false);
                        if (existingTenant is not null)
                        {
                            result = ToResult(existingOperation, existingTenant, isReplay: true);
                        }
                        else
                        {
                            rejection = new SchoolRegistryStateException(
                                "tenant-not-found",
                                "The recorded reservation has no tenant row.");
                            rejectedOperation = null;
                            rejectedAudit = null;
                        }
                    }
                    else
                    {
                        rejection = PayloadConflict(existingOperation);
                        rejectedOperation = null;
                        rejectedAudit = new AuditWrite(
                            operationId, existingOperation.TenantId, actor, ActionReserve, reason,
                            OutcomeFailed, SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload));
                    }
                }

                if (result is null && rejection is null)
                {
                    SchoolTenantSnapshot? byTenantId = await LoadTenantByIdAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot? byLoginCode = await LoadTenantByLoginCodeAsync(
                        connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot? byDestination = await LoadTenantByDestinationAsync(
                        connection, transaction, clusterId, databaseName, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot? bySchoolCode = schoolCode is not null
                        && request.TenantKind == SchoolTenantKind.Production
                        ? await LoadTenantBySchoolCodeAsync(connection, transaction, schoolCode, ct).ConfigureAwait(false)
                        : null;

                    if (byTenantId is not null
                        && IsSameReservation(byTenantId, loginCode, tenantKind, schoolCode, clusterId, databaseName))
                    {
                        await InsertOperationAsync(connection, transaction, new OperationWrite(
                            operationId, tenantId, loginCode, ActionReserve, actor, reason,
                            OutcomeSucceeded, null, StatusProvisioning, clusterId, databaseName, null, null, null), ct)
                            .ConfigureAwait(false);
                        await InsertAuditAsync(connection, transaction, new AuditWrite(
                            operationId, tenantId, actor, ActionReserve, reason, OutcomeSucceeded, null), ct)
                            .ConfigureAwait(false);
                        result = ToResult(
                            await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false)
                                ?? throw new InvalidOperationException("Reservation receipt was not recorded."),
                            byTenantId,
                            isReplay: true);
                    }
                    else if (byTenantId is not null)
                    {
                        rejection = new SchoolRegistryConflictException(
                            SchoolConflictKind.TenantId,
                            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.TenantId),
                            "Tenant id is already registered with different routing data.",
                            byTenantId.TenantId);
                    }
                    else if (byLoginCode is not null)
                    {
                        rejection = LoginCodeConflict(loginCode, byLoginCode.TenantId);
                    }
                    else if (byDestination is not null)
                    {
                        rejection = DestinationConflict(clusterId, databaseName, byDestination.TenantId);
                    }
                    else if (bySchoolCode is not null)
                    {
                        rejection = SchoolCodeConflict(schoolCode!, bySchoolCode.TenantId);
                    }
                    else
                    {
                        await InsertTenantAsync(
                            connection, transaction, tenantId, loginCode, tenantKind, schoolCode,
                            request.SchoolCodeVerifiedAtUtc, displayName, clusterId, databaseName, credentialRef, ct)
                            .ConfigureAwait(false);
                        await InsertOperationAsync(connection, transaction, new OperationWrite(
                            operationId, tenantId, loginCode, ActionReserve, actor, reason,
                            OutcomeSucceeded, null, StatusProvisioning, clusterId, databaseName, null, null, null), ct)
                            .ConfigureAwait(false);
                        if (request.ManifestDigest is not null)
                        {
                            await using var digest = new NpgsqlCommand(
                                "UPDATE registry.provisioning_operations SET manifest_digest = $1 WHERE operation_id = $2",
                                connection, transaction);
                            digest.Parameters.AddWithValue(request.ManifestDigest);
                            digest.Parameters.AddWithValue(operationId);
                            await digest.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                        }
                        await InsertStepAsync(
                            connection, transaction, tenantId, operationId,
                            SchoolProvisioningStep.Reserve, attemptNo: 1, state: OutcomeSucceeded,
                            errorCode: null, errorDetail: null, actor, finished: true, ct)
                            .ConfigureAwait(false);
                        await InsertAuditAsync(connection, transaction, new AuditWrite(
                            operationId, tenantId, actor, ActionReserve, reason, OutcomeSucceeded, null), ct)
                            .ConfigureAwait(false);
                        SchoolTenantSnapshot created = await LoadTenantByIdAsync(
                            connection, transaction, tenantId, ct).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("Reservation was not recorded.");
                        OperationRow receipt = await FindOperationAsync(connection, transaction, operationId, ct)
                            .ConfigureAwait(false)
                            ?? throw new InvalidOperationException("Reservation receipt was not recorded.");
                        result = ToResult(receipt, created, isReplay: false);
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    string slug = rejection.ErrorCode;
                    rejectedOperation = rejectedOperation is null
                        ? null
                        : rejectedOperation with { ErrorCode = slug };
                    rejectedAudit = rejectedAudit is null
                        ? null
                        : rejectedAudit with { ErrorCode = slug };
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = ConflictFromUnique(postgres, loginCode, clusterId, databaseName, schoolCode);
                result = null;
                string slug = rejection.ErrorCode;
                rejectedOperation = rejectedOperation is null ? null : rejectedOperation with { ErrorCode = slug };
                rejectedAudit = rejectedAudit is null ? null : rejectedAudit with { ErrorCode = slug };
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateCheckViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                (string code, string _) = SchoolRegistryErrors.Sanitize(postgres);
                rejection = new SchoolRegistryStateException(
                    code,
                    "The registry rejected the reservation payload.");
                result = null;
                rejectedOperation = rejectedOperation is null ? null : rejectedOperation with { ErrorCode = code };
                rejectedAudit = rejectedAudit is null ? null : rejectedAudit with { ErrorCode = code };
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, rejectedOperation, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>
    /// Begins the next attempt of a provisioning step. Ordering is enforced:
    /// every earlier step must already have a succeeded attempt, at most one
    /// attempt per step may be running (partial unique index plus the login
    /// code advisory lock), and replaying the begin call for a running or
    /// succeeded attempt returns that attempt instead of duplicating it.
    /// </summary>
    public async Task<SchoolStepAttempt> BeginStepAsync(
        SchoolStepExecutionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        SchoolRegistryValidation.RequireDefined(request.Step, "Step");
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolStepAttempt? result = null;
        SchoolRegistryException? rejection = null;
        AuditWrite? rejectedAudit = new AuditWrite(
            operationId, tenantId, actor, AuditStepBegin, reason, OutcomeFailed, null);

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (loginCode is null)
                {
                    rejection = TenantNotFound(tenantId);
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during step begin.");
                    List<SchoolStepAttempt> attempts =
                        await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);

                    if (!IsProvisioning(tenant.Status))
                    {
                        rejection = new SchoolRegistryStateException(
                            "tenant-not-provisioning",
                            $"Tenant is '{tenant.Status}'; steps can only run while provisioning.");
                    }
                    else if (request.Step == SchoolProvisioningStep.Activate)
                    {
                        rejection = new SchoolRegistryStateException(
                            "use-activation",
                            "The Activate step is recorded by ActivateAsync, not BeginStepAsync.");
                    }
                    else
                    {
                        SchoolStepAttempt? running = attempts.FirstOrDefault(a =>
                            a.Step == request.Step && a.State == "Running");
                        SchoolStepAttempt? succeeded = attempts
                            .Where(a => a.Step == request.Step && a.State == OutcomeSucceeded)
                            .OrderByDescending(a => a.AttemptNo)
                            .FirstOrDefault();
                        if (running is not null && running.OperationId == operationId)
                        {
                            result = running;
                        }
                        else if (succeeded is not null)
                        {
                            result = succeeded;
                        }
                        else if (running is not null)
                        {
                            rejection = new SchoolRegistryStateException(
                                "step-already-running",
                                $"Step '{request.Step}' already has a running attempt.");
                        }
                        else
                        {
                            SchoolProvisioningStep? incompletePrior = null;
                            foreach (SchoolProvisioningStep prior in SchoolProvisioningSteps.Ordered)
                            {
                                if (prior >= request.Step)
                                {
                                    break;
                                }

                                if (!attempts.Any(a => a.Step == prior && a.State == OutcomeSucceeded))
                                {
                                    incompletePrior = prior;
                                    break;
                                }
                            }

                            if (incompletePrior is not null)
                            {
                                rejection = new SchoolRegistryStateException(
                                    "step-order",
                                    $"Step '{incompletePrior.Value}' must succeed before '{request.Step}' can begin.");
                            }
                            else
                            {
                                int nextAttempt = attempts
                                    .Where(a => a.Step == request.Step)
                                    .Select(a => a.AttemptNo)
                                    .DefaultIfEmpty(0)
                                    .Max() + 1;
                                await InsertStepAsync(
                                    connection, transaction, tenantId, operationId, request.Step,
                                    nextAttempt, "Running", null, null, actor, finished: false, ct)
                                    .ConfigureAwait(false);
                                await InsertAuditAsync(connection, transaction, new AuditWrite(
                                    operationId, tenantId, actor, AuditStepBegin, reason, OutcomeSucceeded, null), ct)
                                    .ConfigureAwait(false);
                                result = await LoadStepAsync(
                                    connection, transaction, tenantId, request.Step, nextAttempt, ct)
                                    .ConfigureAwait(false);
                            }
                        }
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    rejectedAudit = rejectedAudit is null
                        ? null
                        : rejectedAudit with { ErrorCode = rejection.ErrorCode };
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryStateException(
                    "step-already-running",
                    $"Step '{request.Step}' already has a running attempt.");
                result = null;
                rejectedAudit = rejectedAudit is null ? null : rejectedAudit with { ErrorCode = rejection.ErrorCode };
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, null, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>Marks the running attempt of a step as succeeded.</summary>
    public async Task<SchoolStepAttempt> CompleteStepAsync(
        SchoolStepExecutionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        SchoolRegistryValidation.RequireDefined(request.Step, "Step");
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        return await FinishStepAsync(
            tenantId, operationId, request.Step, actor, reason,
            succeeded: true, errorCode: null, errorDetail: null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Marks the running attempt of a step as failed, storing only the
    /// validated error slug and sanitized detail.
    /// </summary>
    public async Task<SchoolStepAttempt> FailStepAsync(
        SchoolStepFailureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        SchoolRegistryValidation.RequireDefined(request.Step, "Step");
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        if (!SchoolRegistryErrors.IsValidErrorCode(request.ErrorCode))
        {
            throw new ArgumentException(
                "The error code must be a lowercase slug of at most 64 characters.",
                nameof(request));
        }

        string? detail = SchoolRegistryErrors.SanitizeDetail(request.ErrorDetail);
        return await FinishStepAsync(
            tenantId, operationId, request.Step, actor, reason,
            succeeded: false, errorCode: request.ErrorCode, errorDetail: detail, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the safe-resume plan for a provisioning tenant (spec §3.2):
    /// verifies tenant, operation and destination still match, records the
    /// resume attempt, and returns completed steps, failed attempts and the
    /// next step to run. It never advances a step by itself.
    /// </summary>
    public async Task<SchoolProvisioningState> ResumeAsync(
        SchoolResumeRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        bool hasTenantId = request.TenantId is Guid;
        bool hasLoginCode = !string.IsNullOrWhiteSpace(request.LoginCode);
        if (hasTenantId == hasLoginCode)
        {
            throw new ArgumentException(
                "Exactly one of TenantId or LoginCode must identify the tenant to resume.",
                nameof(request));
        }

        Guid? requestedTenantId = request.TenantId;
        if (requestedTenantId is Guid idValue)
        {
            SchoolRegistryValidation.RequireId(idValue, nameof(request.TenantId));
        }

        string? requestedLoginCode = hasLoginCode
            ? SchoolRegistryValidation.NormalizeLoginCode(request.LoginCode)
            : null;

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolProvisioningState? result = null;
        SchoolRegistryException? rejection = null;
        OperationWrite? rejectedOperation = null;
        AuditWrite? rejectedAudit = null;

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                Guid? tenantId = requestedTenantId
                    ?? await LoadTenantIdByLoginCodeAsync(connection, transaction, requestedLoginCode!, ct)
                        .ConfigureAwait(false);
                string? loginCode = tenantId is Guid foundId
                    ? await LoadTenantLoginCodeAsync(connection, transaction, foundId, ct).ConfigureAwait(false)
                    : null;

                if (tenantId is null || loginCode is null)
                {
                    Guid auditTenantId = requestedTenantId ?? Guid.Empty;
                    rejection = new SchoolRegistryStateException(
                        "tenant-not-found",
                        "No tenant matches the resume identity.");
                    rejectedOperation = new OperationWrite(
                        operationId, auditTenantId, requestedLoginCode, ActionResume, actor, reason,
                        OutcomeFailed, rejection.ErrorCode, null, null, null, null, null, null);
                    rejectedAudit = new AuditWrite(
                        operationId, auditTenantId, actor, ActionResume, reason,
                        OutcomeFailed, rejection.ErrorCode);
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId.Value, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during resume.");
                    OperationRow? existingOperation =
                        await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                    if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId.Value, loginCode, ActionResume, tenant.ClusterId, tenant.DatabaseName)
                        && existingOperation.Status == OutcomeSucceeded)
                    {
                        List<SchoolStepAttempt> attempts =
                            await LoadStepsAsync(connection, transaction, tenantId.Value, ct).ConfigureAwait(false);
                        result = BuildState(tenant, attempts);
                    }
                    else if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId.Value, loginCode, ActionResume, tenant.ClusterId, tenant.DatabaseName))
                    {
                        rejection = new SchoolRegistryStateException(
                            existingOperation.ErrorCode ?? "operation-failed",
                            "This resume operation already failed; use a new operation id to retry.");
                        rejectedOperation = null;
                        rejectedAudit = null;
                    }
                    else if (existingOperation is not null)
                    {
                        rejection = PayloadConflict(existingOperation);
                        rejectedOperation = null;
                        rejectedAudit = new AuditWrite(
                            operationId, existingOperation.TenantId, actor, ActionResume, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else if (!IsProvisioning(tenant.Status))
                    {
                        rejection = new SchoolRegistryStateException(
                            "tenant-not-provisioning",
                            $"Tenant is '{tenant.Status}'; only a provisioning tenant can resume.");
                        rejectedOperation = new OperationWrite(
                            operationId, tenant.TenantId, tenant.LoginCodeNormalized, ActionResume, actor, reason,
                            OutcomeFailed, rejection.ErrorCode, null, tenant.ClusterId, tenant.DatabaseName,
                            null, null, null);
                        rejectedAudit = new AuditWrite(
                            operationId, tenant.TenantId, actor, ActionResume, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else
                    {
                        List<SchoolStepAttempt> attempts =
                            await LoadStepsAsync(connection, transaction, tenantId.Value, ct).ConfigureAwait(false);
                        await InsertOperationAsync(connection, transaction, new OperationWrite(
                            operationId, tenant.TenantId, tenant.LoginCodeNormalized, ActionResume, actor, reason,
                            OutcomeSucceeded, null, tenant.Status, tenant.ClusterId, tenant.DatabaseName,
                            null, null, null), ct).ConfigureAwait(false);
                        await InsertAuditAsync(connection, transaction, new AuditWrite(
                            operationId, tenant.TenantId, actor, ActionResume, reason, OutcomeSucceeded, null), ct)
                            .ConfigureAwait(false);
                        result = BuildState(tenant, attempts);
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryConflictException(
                    SchoolConflictKind.OperationPayload,
                    SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                    "The operation id is already in use with a different payload.");
                result = null;
                rejectedOperation = null;
                rejectedAudit = rejectedAudit is null
                    ? new AuditWrite(operationId, requestedTenantId ?? Guid.Empty, actor, ActionResume, reason,
                        OutcomeFailed, rejection.ErrorCode)
                    : rejectedAudit with { ErrorCode = rejection.ErrorCode };
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, rejectedOperation, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>
    /// Conditionally activates a provisioning tenant (spec §3.2 step 8):
    /// every required step must have a succeeded attempt, no step may be
    /// running, and the first-Directeur delivery must be confirmed. Blocked
    /// attempts are recorded and throw
    /// <see cref="SchoolActivationBlockedException"/> without changing status.
    /// </summary>
    public async Task<SchoolOperationResult> ActivateAsync(
        SchoolActivationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        (string recipient, string channelText, DateTimeOffset deliveredAt) =
            SchoolRegistryValidation.RequireDelivery(request.Delivery);
        string? schemaVersion = string.IsNullOrWhiteSpace(request.SchemaVersion)
            ? null
            : request.SchemaVersion.Trim();
        if ((schemaVersion is null) != (request.VerifiedAtUtc is null))
        {
            throw new ArgumentException(
                "SchemaVersion and VerifiedAtUtc must be supplied together.",
                nameof(request));
        }

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolOperationResult? result = null;
        SchoolRegistryException? rejection = null;
        OperationWrite? rejectedOperation = null;
        AuditWrite? rejectedAudit = null;

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (loginCode is null)
                {
                    rejection = TenantNotFound(tenantId);
                    rejectedOperation = new OperationWrite(
                        operationId, tenantId, null, ActionActivate, actor, reason,
                        OutcomeFailed, rejection.ErrorCode, null, null, null, recipient, channelText, deliveredAt);
                    rejectedAudit = new AuditWrite(
                        operationId, tenantId, actor, ActionActivate, reason, OutcomeFailed, rejection.ErrorCode);
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during activation.");
                    OperationRow? existingOperation =
                        await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                    if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, ActionActivate, tenant.ClusterId, tenant.DatabaseName)
                        && existingOperation.Status == OutcomeSucceeded)
                    {
                        result = ToResult(existingOperation, tenant, isReplay: true);
                    }
                    else if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, ActionActivate, tenant.ClusterId, tenant.DatabaseName))
                    {
                        rejection = new SchoolRegistryStateException(
                            existingOperation.ErrorCode ?? "operation-failed",
                            "This activation operation already failed; use a new operation id to retry.");
                        rejectedOperation = null;
                        rejectedAudit = null;
                    }
                    else if (existingOperation is not null)
                    {
                        rejection = PayloadConflict(existingOperation);
                        rejectedOperation = null;
                        rejectedAudit = new AuditWrite(
                            operationId, existingOperation.TenantId, actor, ActionActivate, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else if (request.ExpectedRevision is long expected
                        && expected != tenant.Revision)
                    {
                        rejection = RevisionConflict(expected, tenant.Revision);
                        rejectedOperation = FailedTransitionWrite(
                            operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode,
                            recipient, channelText, deliveredAt);
                        rejectedAudit = FailedTransitionAudit(
                            operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode);
                    }
                    else
                    {
                        List<SchoolStepAttempt> attempts =
                            await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                        List<string> blockers = ActivationBlockers(tenant, attempts);
                        if (blockers.Count > 0)
                        {
                            rejection = new SchoolActivationBlockedException(blockers);
                            rejectedOperation = FailedTransitionWrite(
                                operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode,
                                recipient, channelText, deliveredAt);
                            rejectedAudit = FailedTransitionAudit(
                                operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode);
                        }
                        else
                        {
                            int updated = await UpdateTenantStatusAsync(
                                connection, transaction, tenantId, tenant.Revision, StatusActive,
                                schemaVersion, request.VerifiedAtUtc, ct).ConfigureAwait(false);
                            if (updated != 1)
                            {
                                rejection = RevisionConflict(tenant.Revision, tenant.Revision);
                                rejectedOperation = FailedTransitionWrite(
                                    operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode,
                                    recipient, channelText, deliveredAt);
                                rejectedAudit = FailedTransitionAudit(
                                    operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode);
                            }
                            else
                            {
                                await InsertStepAsync(
                                    connection, transaction, tenantId, operationId,
                                    SchoolProvisioningStep.Activate, attemptNo: 1, state: OutcomeSucceeded,
                                    errorCode: null, errorDetail: null, actor, finished: true, ct)
                                    .ConfigureAwait(false);
                                await InsertOperationAsync(connection, transaction, new OperationWrite(
                                    operationId, tenantId, loginCode, ActionActivate, actor, reason,
                                    OutcomeSucceeded, null, StatusActive, tenant.ClusterId, tenant.DatabaseName,
                                    recipient, channelText, deliveredAt), ct).ConfigureAwait(false);
                                await InsertAuditAsync(connection, transaction, new AuditWrite(
                                    operationId, tenantId, actor, ActionActivate, reason, OutcomeSucceeded, null), ct)
                                    .ConfigureAwait(false);
                                SchoolTenantSnapshot activated = await LoadTenantByIdAsync(
                                    connection, transaction, tenantId, ct).ConfigureAwait(false)
                                    ?? throw new InvalidOperationException("Tenant was not recorded after activation.");
                                OperationRow receipt = await FindOperationAsync(connection, transaction, operationId, ct)
                                    .ConfigureAwait(false)
                                    ?? throw new InvalidOperationException("Activation receipt was not recorded.");
                                result = ToResult(receipt, activated, isReplay: false);
                            }
                        }
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryConflictException(
                    SchoolConflictKind.OperationPayload,
                    SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                    "The operation id is already in use with a different payload.");
                result = null;
                rejectedOperation = null;
                rejectedAudit = new AuditWrite(
                    operationId, tenantId, actor, ActionActivate, reason, OutcomeFailed, rejection.ErrorCode);
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, rejectedOperation, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>
    /// Suspends an <c>Active</c> tenant. The registry trigger raises
    /// <c>access_generation</c> on suspension, so sessions and subscriptions
    /// issued under the previous generation stop being accepted.
    /// </summary>
    public async Task<SchoolOperationResult> SuspendAsync(
        SchoolSuspendRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        return await TransitionAsync(
            operationId, tenantId, ActionSuspend, StatusActive, StatusSuspended,
            actor, reason, request.ExpectedRevision, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reactivates a <c>Suspended</c> tenant to <c>Active</c>. The access
    /// generation raised at suspension is kept; reactivation never revives
    /// identifiers issued under the pre-suspension generation.
    /// </summary>
    public async Task<SchoolOperationResult> ReactivateAsync(
        SchoolReactivateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        return await TransitionAsync(
            operationId, tenantId, ActionReactivate, StatusSuspended, StatusActive,
            actor, reason, request.ExpectedRevision, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Begins the <see cref="SchoolProvisioningStep.Verify"/> step attempt for
    /// an already-adopted tenant in <c>Provisioning</c> status (where
    /// <c>Reserve</c> succeeded and new-school database/seed/first-directeur
    /// steps were never run). Newly provisioned tenants cannot use this path to
    /// skip steps 2–6.
    /// </summary>
    public async Task<SchoolStepAttempt> BeginAdoptedVerifyAsync(
        SchoolStepExecutionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        if (request.Step != SchoolProvisioningStep.Verify)
        {
            throw new ArgumentException("Adopted verification only records the Verify step.", nameof(request));
        }

        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolStepAttempt? result = null;
        SchoolRegistryException? rejection = null;
        AuditWrite? rejectedAudit = new AuditWrite(
            operationId, tenantId, actor, AuditStepBegin, reason, OutcomeFailed, null);

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (loginCode is null)
                {
                    rejection = TenantNotFound(tenantId);
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during adopted verify begin.");
                    List<SchoolStepAttempt> attempts =
                        await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);

                    if (tenant.Status != StatusProvisioning)
                    {
                        rejection = new SchoolRegistryStateException(
                            "tenant-not-provisioning",
                            $"Tenant is '{tenant.Status}'; adopted verification requires Provisioning status.");
                    }
                    else if (!IsAdoptedTenant(attempts))
                    {
                        rejection = new SchoolRegistryStateException(
                            "not-adopted-tenant",
                            "Tenant is not an adopted destination; standard provisioning steps are required.");
                    }
                    else
                    {
                        SchoolStepAttempt? running = attempts.FirstOrDefault(a =>
                            a.Step == SchoolProvisioningStep.Verify && a.State == "Running");
                        SchoolStepAttempt? sameCompleted = attempts.FirstOrDefault(a =>
                            a.Step == SchoolProvisioningStep.Verify && a.OperationId == operationId
                            && a.State is OutcomeSucceeded or OutcomeFailed);
                        if (running is not null && running.OperationId == operationId)
                        {
                            result = running;
                        }
                        else if (sameCompleted is not null)
                        {
                            result = sameCompleted;
                        }
                        else if (running is not null)
                        {
                            rejection = new SchoolRegistryStateException(
                                "step-already-running",
                                "Step 'Verify' already has a running attempt.");
                        }
                        else
                        {
                            int nextAttempt = attempts
                                .Where(a => a.Step == SchoolProvisioningStep.Verify)
                                .Select(a => a.AttemptNo)
                                .DefaultIfEmpty(0)
                                .Max() + 1;
                            await InsertStepAsync(
                                connection, transaction, tenantId, operationId, SchoolProvisioningStep.Verify,
                                nextAttempt, "Running", null, null, actor, finished: false, ct)
                                .ConfigureAwait(false);
                            await InsertAuditAsync(connection, transaction, new AuditWrite(
                                operationId, tenantId, actor, AuditStepBegin, reason, OutcomeSucceeded, null), ct)
                                .ConfigureAwait(false);
                            result = await LoadStepAsync(
                                connection, transaction, tenantId, SchoolProvisioningStep.Verify, nextAttempt, ct)
                                .ConfigureAwait(false);
                        }
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    rejectedAudit = rejectedAudit is null ? null : rejectedAudit with { ErrorCode = rejection.ErrorCode };
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryStateException(
                    "step-already-running",
                    "Step 'Verify' already has a running attempt.");
                result = null;
                rejectedAudit = rejectedAudit is null ? null : rejectedAudit with { ErrorCode = rejection.ErrorCode };
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, null, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>Marks the running adopted <c>Verify</c> attempt as succeeded.</summary>
    public async Task<SchoolStepAttempt> CompleteAdoptedVerifyAsync(
        SchoolStepExecutionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        if (request.Step != SchoolProvisioningStep.Verify)
        {
            throw new ArgumentException("Adopted verification only records the Verify step.", nameof(request));
        }

        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        return await FinishStepAsync(
            tenantId, operationId, SchoolProvisioningStep.Verify, actor, reason,
            succeeded: true, errorCode: null, errorDetail: null, ct).ConfigureAwait(false);
    }

    /// <summary>Marks the running adopted <c>Verify</c> attempt as failed with sanitized error details.</summary>
    public async Task<SchoolStepAttempt> FailAdoptedVerifyAsync(
        SchoolStepFailureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        if (request.Step != SchoolProvisioningStep.Verify)
        {
            throw new ArgumentException("Adopted verification only records the Verify step.", nameof(request));
        }

        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        if (!SchoolRegistryErrors.IsValidErrorCode(request.ErrorCode))
        {
            throw new ArgumentException(
                "The error code must be a lowercase slug of at most 64 characters.",
                nameof(request));
        }

        string? detail = SchoolRegistryErrors.SanitizeDetail(request.ErrorDetail);
        return await FinishStepAsync(
            tenantId, operationId, SchoolProvisioningStep.Verify, actor, reason,
            succeeded: false, errorCode: request.ErrorCode, errorDetail: detail, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Conditionally activates an adopted school in <c>Provisioning</c> status
    /// with its existing active <c>directeur</c>, without creating, modifying,
    /// or delivering a new director account. Requires a succeeded <c>Reserve</c>
    /// and <c>Verify</c> step, no running steps, and refuses non-adopted
    /// provisioning tenants.
    /// </summary>
    public async Task<SchoolOperationResult> ActivateAdoptedAsync(
        SchoolAdoptedActivationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        string schemaVersion = SchoolRegistryValidation.RequireText(request.SchemaVersion, "SchemaVersion", "schema version");
        if (request.VerifiedAtUtc == default || request.VerifiedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            throw new ArgumentException("VerifiedAtUtc must be a valid non-future verification timestamp.", nameof(request));
        }

        if (!request.ExistingDirecteurVerified || request.ActiveDirecteurCount < 1)
        {
            throw new ArgumentException(
                "Adopted activation requires verification of at least one pre-existing active directeur.",
                nameof(request));
        }

        if (!request.GrantsVerified)
        {
            throw new ArgumentException("Adopted activation requires verified runtime grants.", nameof(request));
        }

        if (!request.BackupVerified)
        {
            throw new ArgumentException("Adopted activation requires verified backup evidence.", nameof(request));
        }

        if (!request.DraftIdentityVerified)
        {
            throw new ArgumentException("Adopted activation requires verified permanent/draft identity.", nameof(request));
        }

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolOperationResult? result = null;
        SchoolRegistryException? rejection = null;
        OperationWrite? rejectedOperation = null;
        AuditWrite? rejectedAudit = null;

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (loginCode is null)
                {
                    rejection = TenantNotFound(tenantId);
                    rejectedOperation = new OperationWrite(
                        operationId, tenantId, null, ActionActivate, actor, reason,
                        OutcomeFailed, rejection.ErrorCode, null, null, null, null, null, null);
                    rejectedAudit = new AuditWrite(
                        operationId, tenantId, actor, ActionActivate, reason, OutcomeFailed, rejection.ErrorCode);
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during adopted activation.");
                    OperationRow? existingOperation =
                        await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                    if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, ActionActivate, tenant.ClusterId, tenant.DatabaseName)
                        && existingOperation.Status == OutcomeSucceeded)
                    {
                        result = ToResult(existingOperation, tenant, isReplay: true);
                    }
                    else if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, ActionActivate, tenant.ClusterId, tenant.DatabaseName))
                    {
                        rejection = new SchoolRegistryStateException(
                            existingOperation.ErrorCode ?? "operation-failed",
                            "This activation operation already failed; use a new operation id to retry.");
                        rejectedOperation = null;
                        rejectedAudit = null;
                    }
                    else if (existingOperation is not null)
                    {
                        rejection = PayloadConflict(existingOperation);
                        rejectedOperation = null;
                        rejectedAudit = new AuditWrite(
                            operationId, existingOperation.TenantId, actor, ActionActivate, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else if (request.ExpectedRevision is long expected
                        && expected != tenant.Revision)
                    {
                        rejection = RevisionConflict(expected, tenant.Revision);
                        rejectedOperation = FailedTransitionWrite(
                            operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode, null, null, null);
                        rejectedAudit = FailedTransitionAudit(
                            operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode);
                    }
                    else
                    {
                        List<SchoolStepAttempt> attempts =
                            await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                        List<string> blockers = AdoptedActivationBlockers(tenant, attempts);
                        if (blockers.Count > 0)
                        {
                            rejection = new SchoolActivationBlockedException(blockers);
                            rejectedOperation = FailedTransitionWrite(
                                operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode, null, null, null);
                            rejectedAudit = FailedTransitionAudit(
                                operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode);
                        }
                        else
                        {
                            int updated = await UpdateTenantStatusAsync(
                                connection, transaction, tenantId, tenant.Revision, StatusActive,
                                schemaVersion, request.VerifiedAtUtc, ct).ConfigureAwait(false);
                            if (updated != 1)
                            {
                                rejection = RevisionConflict(tenant.Revision, tenant.Revision);
                                rejectedOperation = FailedTransitionWrite(
                                    operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode, null, null, null);
                                rejectedAudit = FailedTransitionAudit(
                                    operationId, tenant, ActionActivate, actor, reason, rejection.ErrorCode);
                            }
                            else
                            {
                                await InsertStepAsync(
                                    connection, transaction, tenantId, operationId,
                                    SchoolProvisioningStep.Activate, attemptNo: 1, state: OutcomeSucceeded,
                                    errorCode: null, errorDetail: null, actor, finished: true, ct)
                                    .ConfigureAwait(false);
                                await InsertOperationAsync(connection, transaction, new OperationWrite(
                                    operationId, tenantId, loginCode, ActionActivate, actor, reason,
                                    OutcomeSucceeded, null, StatusActive, tenant.ClusterId, tenant.DatabaseName,
                                    null, null, null), ct).ConfigureAwait(false);
                                await InsertAuditAsync(connection, transaction, new AuditWrite(
                                    operationId, tenantId, actor, ActionActivate, reason, OutcomeSucceeded, null), ct)
                                    .ConfigureAwait(false);
                                SchoolTenantSnapshot activated = await LoadTenantByIdAsync(
                                    connection, transaction, tenantId, ct).ConfigureAwait(false)
                                    ?? throw new InvalidOperationException("Tenant was not recorded after adopted activation.");
                                OperationRow receipt = await FindOperationAsync(connection, transaction, operationId, ct)
                                    .ConfigureAwait(false)
                                    ?? throw new InvalidOperationException("Adopted activation receipt was not recorded.");
                                result = ToResult(receipt, activated, isReplay: false);
                            }
                        }
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryConflictException(
                    SchoolConflictKind.OperationPayload,
                    SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                    "The operation id is already in use with a different payload.");
                result = null;
                rejectedOperation = null;
                rejectedAudit = new AuditWrite(
                    operationId, tenantId, actor, ActionActivate, reason, OutcomeFailed, rejection.ErrorCode);
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, rejectedOperation, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>
    /// Disables the registry destination during a pre-write rollback
    /// (before general writes open): transitions <c>Provisioning</c>,
    /// <c>Maintenance</c>, or <c>Active</c> to <c>Suspended</c> (raising
    /// <c>access_generation</c> via the registry trigger) and verifies
    /// <c>registry.routing</c> is no longer <c>Active</c>. Never deletes the
    /// tenant row, identity, or audit trail. When no tenant row exists yet,
    /// confirms no active routing entry exists and records an audit event.
    /// </summary>
    public async Task<SchoolPreWriteRollbackResult> DisableForPreWriteRollbackAsync(
        SchoolPreWriteRollbackRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        if (request.WritesOpened)
        {
            throw new SchoolRegistryStateException(
                "writes-already-opened",
                "Pre-write rollback is refused after general writes have opened.");
        }

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolPreWriteRollbackResult? result = null;
        SchoolRegistryException? rejection = null;
        OperationWrite? rejectedOperation = null;
        AuditWrite? rejectedAudit = null;

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (loginCode is null)
                {
                    AuditRow? existingAudit = await FindAuditOperationAsync(connection, transaction, operationId, ct)
                        .ConfigureAwait(false);
                    if (existingAudit is not null)
                    {
                        if (existingAudit.TenantId == tenantId
                            && string.Equals(existingAudit.Action, AuditAdoptPreWriteRollback, StringComparison.Ordinal)
                            && string.Equals(existingAudit.Outcome, OutcomeSucceeded, StringComparison.Ordinal))
                        {
                            result = new SchoolPreWriteRollbackResult(
                                operationId, tenantId, RegistryDestinationFound: false,
                                RoutingActive: false, Status: null, AccessGeneration: null,
                                IsReplay: true, Tenant: null);
                        }
                        else
                        {
                            rejection = new SchoolRegistryConflictException(
                                SchoolConflictKind.OperationPayload,
                                SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                                "The operation id was already used with a different payload.",
                                existingAudit.TenantId);
                            rejectedAudit = new AuditWrite(
                                operationId, existingAudit.TenantId, actor, AuditAdoptPreWriteRollback, reason,
                                OutcomeFailed, rejection.ErrorCode);
                        }
                    }
                    else
                    {
                        await InsertAuditAsync(connection, transaction, new AuditWrite(
                            operationId, tenantId, actor, AuditAdoptPreWriteRollback, reason, OutcomeSucceeded, null), ct)
                            .ConfigureAwait(false);
                        result = new SchoolPreWriteRollbackResult(
                            operationId, tenantId, RegistryDestinationFound: false,
                            RoutingActive: false, Status: null, AccessGeneration: null,
                            IsReplay: false, Tenant: null);
                    }
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during pre-write rollback.");
                    List<SchoolStepAttempt> adoptionSteps =
                        await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                    if (!IsAdoptedTenant(adoptionSteps)
                        || !adoptionSteps.Any(step => step.Step == SchoolProvisioningStep.Reserve
                            && step.State == "Succeeded" && step.OperationId == request.AdoptionOperationId)
                        || !string.Equals(tenant.ClusterId, request.ClusterId, StringComparison.Ordinal)
                        || !string.Equals(tenant.DatabaseName, request.DatabaseName, StringComparison.Ordinal))
                    {
                        throw new SchoolRegistryStateException(
                            "rollback-destination-mismatch",
                            "Rollback requires the original adoption operation and destination.");
                    }
                    OperationRow? existingOperation =
                        await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                    if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, ActionSuspend, tenant.ClusterId, tenant.DatabaseName)
                        && existingOperation.Status == OutcomeSucceeded)
                    {
                        (string? routingStatus, _) = await ReadRoutingStatusAsync(connection, transaction, tenantId, ct)
                            .ConfigureAwait(false);
                        result = new SchoolPreWriteRollbackResult(
                            operationId, tenantId, RegistryDestinationFound: true,
                            RoutingActive: string.Equals(routingStatus, StatusActive, StringComparison.Ordinal),
                            Status: tenant.Status, AccessGeneration: tenant.AccessGeneration,
                            IsReplay: true, Tenant: tenant);
                    }
                    else if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, ActionSuspend, tenant.ClusterId, tenant.DatabaseName))
                    {
                        rejection = new SchoolRegistryStateException(
                            existingOperation.ErrorCode ?? "operation-failed",
                            "This rollback operation already failed; use a new operation id to retry.");
                    }
                    else if (existingOperation is not null)
                    {
                        rejection = PayloadConflict(existingOperation);
                        rejectedAudit = new AuditWrite(
                            operationId, existingOperation.TenantId, actor, AuditAdoptPreWriteRollback, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else if (request.ExpectedRevision is long expected && expected != tenant.Revision)
                    {
                        rejection = RevisionConflict(expected, tenant.Revision);
                        rejectedOperation = FailedTransitionWrite(
                            operationId, tenant, ActionSuspend, actor, reason, rejection.ErrorCode, null, null, null);
                        rejectedAudit = new AuditWrite(
                            operationId, tenant.TenantId, actor, AuditAdoptPreWriteRollback, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else if (tenant.Status is not (StatusProvisioning or StatusMaintenance or StatusActive or StatusSuspended))
                    {
                        rejection = new SchoolRegistryStateException(
                            "invalid-status-transition",
                            $"Tenant is '{tenant.Status}'; pre-write rollback cannot disable this status.");
                        rejectedOperation = FailedTransitionWrite(
                            operationId, tenant, ActionSuspend, actor, reason, rejection.ErrorCode, null, null, null);
                        rejectedAudit = new AuditWrite(
                            operationId, tenant.TenantId, actor, AuditAdoptPreWriteRollback, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else
                    {
                        if (tenant.Status != StatusSuspended)
                        {
                            int updated = await UpdateTenantStatusAsync(
                                connection, transaction, tenantId, tenant.Revision, StatusSuspended, null, null, ct)
                                .ConfigureAwait(false);
                            if (updated != 1)
                            {
                                rejection = RevisionConflict(tenant.Revision, tenant.Revision);
                                rejectedOperation = FailedTransitionWrite(
                                    operationId, tenant, ActionSuspend, actor, reason, rejection.ErrorCode, null, null, null);
                                rejectedAudit = new AuditWrite(
                                    operationId, tenant.TenantId, actor, AuditAdoptPreWriteRollback, reason,
                                    OutcomeFailed, rejection.ErrorCode);
                            }
                        }

                        if (rejection is null)
                        {
                            await InsertOperationAsync(connection, transaction, new OperationWrite(
                                operationId, tenantId, loginCode, ActionSuspend, actor, reason,
                                OutcomeSucceeded, null, StatusSuspended, tenant.ClusterId, tenant.DatabaseName,
                                null, null, null), ct).ConfigureAwait(false);
                            await InsertAuditAsync(connection, transaction, new AuditWrite(
                                operationId, tenantId, actor, AuditAdoptPreWriteRollback, reason, OutcomeSucceeded, null), ct)
                                .ConfigureAwait(false);
                            SchoolTenantSnapshot updatedTenant = await LoadTenantByIdAsync(
                                connection, transaction, tenantId, ct).ConfigureAwait(false)
                                ?? throw new InvalidOperationException("Tenant disappeared after pre-write rollback.");
                            (string? routingStatus, long? routingAccessGen) =
                                await ReadRoutingStatusAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                            result = new SchoolPreWriteRollbackResult(
                                operationId, tenantId, RegistryDestinationFound: true,
                                RoutingActive: string.Equals(routingStatus, StatusActive, StringComparison.Ordinal),
                                Status: updatedTenant.Status,
                                AccessGeneration: routingAccessGen ?? updatedTenant.AccessGeneration,
                                IsReplay: false, Tenant: updatedTenant);
                        }
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryConflictException(
                    SchoolConflictKind.OperationPayload,
                    SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                    "The operation id is already in use with a different payload.");
                result = null;
                rejectedOperation = null;
                rejectedAudit = new AuditWrite(
                    operationId, tenantId, actor, AuditAdoptPreWriteRollback, reason, OutcomeFailed, rejection.ErrorCode);
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, rejectedOperation, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>
    /// Rotates the tenant's credential reference and increments
    /// <c>credential_version</c> (raising <c>access_generation</c> via the
    /// registry trigger). Idempotent on <see cref="SchoolRotateCredentialRequest.OperationId"/>.
    /// </summary>
    public async Task<SchoolRotateCredentialResult> RotateCredentialAsync(
        SchoolRotateCredentialRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, "OperationId");
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(tenantId));
        string newCredentialRef = SchoolRegistryValidation.RequireText(
            request.NewCredentialRef, "NewCredentialRef", "new credential reference");
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolRotateCredentialResult? result = null;
        SchoolRegistryException? rejection = null;
        AuditWrite? rejectedAudit = null;

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                .ConfigureAwait(false);
            if (loginCode is null)
            {
                rejection = TenantNotFound(tenantId);
                rejectedAudit = new AuditWrite(
                    operationId, tenantId, actor, AuditRotateCredential, reason, OutcomeFailed, rejection.ErrorCode);
            }
            else
            {
                await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                    connection, transaction, tenantId, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Tenant disappeared during credential rotation.");

                OperationRow? conflictingOp =
                    await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                AuditRow? existingAudit =
                    await FindAuditOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);

                if (conflictingOp is not null)
                {
                    rejection = PayloadConflict(conflictingOp);
                    rejectedAudit = new AuditWrite(
                        operationId, conflictingOp.TenantId, actor, AuditRotateCredential, reason,
                        OutcomeFailed, rejection.ErrorCode);
                }
                else if (existingAudit is not null)
                {
                    if (existingAudit.TenantId == tenantId
                        && string.Equals(existingAudit.Action, AuditRotateCredential, StringComparison.Ordinal)
                        && string.Equals(existingAudit.Outcome, OutcomeSucceeded, StringComparison.Ordinal)
                        && string.Equals(tenant.CredentialRef, newCredentialRef, StringComparison.Ordinal))
                    {
                        result = new SchoolRotateCredentialResult(
                            operationId, tenantId, tenant.CredentialRef, tenant.CredentialVersion,
                            tenant.AccessGeneration, IsReplay: true, tenant);
                    }
                    else
                    {
                        rejection = new SchoolRegistryConflictException(
                            SchoolConflictKind.OperationPayload,
                            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                            "The operation id was already used with a different payload.",
                            existingAudit.TenantId);
                        rejectedAudit = new AuditWrite(
                            operationId, existingAudit.TenantId, actor, AuditRotateCredential, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                }
                else if (tenant.Status is not (StatusActive or StatusProvisioning or StatusSuspended or StatusMaintenance))
                {
                    rejection = new SchoolRegistryStateException(
                        "invalid-status-transition",
                        $"Tenant is '{tenant.Status}'; credential rotation is not allowed in this status.");
                    rejectedAudit = new AuditWrite(
                        operationId, tenantId, actor, AuditRotateCredential, reason, OutcomeFailed, rejection.ErrorCode);
                }
                else if (request.ExpectedRevision is long expectedRev && expectedRev != tenant.Revision)
                {
                    rejection = RevisionConflict(expectedRev, tenant.Revision);
                    rejectedAudit = new AuditWrite(
                        operationId, tenantId, actor, AuditRotateCredential, reason, OutcomeFailed, rejection.ErrorCode);
                }
                else if (request.ExpectedCredentialVersion is long expectedCredVer
                    && expectedCredVer != tenant.CredentialVersion)
                {
                    rejection = new SchoolRegistryConflictException(
                        SchoolConflictKind.RevisionMismatch,
                        SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.RevisionMismatch),
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Credential version mismatch: expected {expectedCredVer} but stored version is {tenant.CredentialVersion}."));
                    rejectedAudit = new AuditWrite(
                        operationId, tenantId, actor, AuditRotateCredential, reason, OutcomeFailed, rejection.ErrorCode);
                }
                else
                {
                    int updated = await RotateTenantCredentialAsync(
                        connection, transaction, tenantId, tenant.Revision, tenant.CredentialVersion, newCredentialRef, ct)
                        .ConfigureAwait(false);
                    if (updated != 1)
                    {
                        rejection = RevisionConflict(tenant.Revision, tenant.Revision);
                        rejectedAudit = new AuditWrite(
                            operationId, tenantId, actor, AuditRotateCredential, reason, OutcomeFailed, rejection.ErrorCode);
                    }
                    else
                    {
                        await InsertAuditAsync(connection, transaction, new AuditWrite(
                            operationId, tenantId, actor, AuditRotateCredential, reason, OutcomeSucceeded, null), ct)
                            .ConfigureAwait(false);
                        SchoolTenantSnapshot rotated = await LoadTenantByIdAsync(
                            connection, transaction, tenantId, ct).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("Tenant was not recorded after credential rotation.");
                        result = new SchoolRotateCredentialResult(
                            operationId, tenantId, rotated.CredentialRef, rotated.CredentialVersion,
                            rotated.AccessGeneration, IsReplay: false, rotated);
                    }
                }
            }

            if (rejection is null)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, null, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    /// <summary>Reads status and access generation directly from <c>registry.routing</c>, or null when absent.</summary>
    public async Task<(string Status, long AccessGeneration)?> GetRoutingStateAsync(
        Guid tenantId, CancellationToken ct = default)
    {
        SchoolRegistryValidation.RequireId(tenantId, nameof(tenantId));
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        (string? status, long? generation) =
            await ReadRoutingStatusAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return status is null || generation is null ? null : (status, generation.Value);
    }

    /// <summary>Loads a tenant snapshot by identity, or <c>null</c> when absent.</summary>
    public async Task<SchoolTenantSnapshot?> GetTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        SchoolRegistryValidation.RequireId(tenantId, nameof(tenantId));
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        SchoolTenantSnapshot? tenant =
            await LoadTenantByIdAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return tenant;
    }

    /// <summary>Loads a tenant snapshot by login code in any accepted spelling, or <c>null</c> when absent.</summary>
    public async Task<SchoolTenantSnapshot?> GetTenantByLoginCodeAsync(string loginCode, CancellationToken ct = default)
    {
        string normalized = SchoolRegistryValidation.NormalizeLoginCode(loginCode);
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        SchoolTenantSnapshot? tenant =
            await LoadTenantByLoginCodeAsync(connection, transaction, normalized, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return tenant;
    }

    /// <summary>
    /// Reads provisioning progress without recording anything: attempts,
    /// completed steps, the next step, any running attempt and failed attempts.
    /// </summary>
    /// <exception cref="SchoolRegistryStateException">The tenant does not exist.</exception>
    public async Task<SchoolProvisioningState> GetProvisioningStateAsync(Guid tenantId, CancellationToken ct = default)
    {
        SchoolRegistryValidation.RequireId(tenantId, nameof(tenantId));
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        SchoolTenantSnapshot tenant =
            await LoadTenantByIdAsync(connection, transaction, tenantId, ct).ConfigureAwait(false)
            ?? throw TenantNotFound(tenantId);
        List<SchoolStepAttempt> attempts =
            await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return BuildState(tenant, attempts);
    }

    private async Task<SchoolStepAttempt> FinishStepAsync(
        Guid tenantId,
        Guid operationId,
        SchoolProvisioningStep step,
        string actor,
        string reason,
        bool succeeded,
        string? errorCode,
        string? errorDetail,
        CancellationToken ct)
    {
        string auditAction = succeeded ? AuditStepComplete : AuditStepFail;
        string targetState = succeeded ? OutcomeSucceeded : OutcomeFailed;

        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolStepAttempt? result = null;
        SchoolRegistryException? rejection = null;
        AuditWrite? rejectedAudit = new AuditWrite(
            operationId, tenantId, actor, auditAction, reason, OutcomeFailed, errorCode);

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                .ConfigureAwait(false);
            if (loginCode is null)
            {
                rejection = TenantNotFound(tenantId);
            }
            else
            {
                await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                _ = await LoadTenantByIdForUpdateAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                List<SchoolStepAttempt> attempts =
                    await LoadStepsAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                SchoolStepAttempt? running = attempts.FirstOrDefault(a =>
                    a.Step == step && a.State == "Running" && a.OperationId == operationId);
                SchoolStepAttempt? finished = attempts.FirstOrDefault(a =>
                    a.Step == step && a.State == targetState && a.OperationId == operationId
                    && (succeeded || a.ErrorCode == errorCode));
                if (running is not null)
                {
                    int updated = await UpdateStepStateAsync(
                        connection, transaction, tenantId, step, running.AttemptNo, targetState,
                        errorCode, errorDetail, ct).ConfigureAwait(false);
                    if (updated != 1)
                    {
                        rejection = new SchoolRegistryStateException(
                            "step-not-running",
                            $"Step '{step}' attempt {running.AttemptNo} is not running.");
                    }
                    else
                    {
                        await InsertAuditAsync(connection, transaction, new AuditWrite(
                            operationId, tenantId, actor, auditAction, reason,
                            succeeded ? OutcomeSucceeded : OutcomeFailed, errorCode), ct)
                            .ConfigureAwait(false);
                        result = await LoadStepAsync(
                            connection, transaction, tenantId, step, running.AttemptNo, ct)
                            .ConfigureAwait(false);
                    }
                }
                else if (finished is not null)
                {
                    result = finished;
                }
                else
                {
                    rejection = new SchoolRegistryStateException(
                        "step-not-running",
                        $"Step '{step}' has no running attempt for this operation.");
                }
            }

            if (rejection is null)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                rejectedAudit = rejectedAudit is null
                    ? null
                    : rejectedAudit with { ErrorCode = rejection.ErrorCode };
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, null, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    private async Task<SchoolOperationResult> TransitionAsync(
        Guid operationId,
        Guid tenantId,
        string action,
        string requiredStatus,
        string targetStatus,
        string actor,
        string reason,
        long? expectedRevision,
        CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await OpenConnectionAsync(ct).ConfigureAwait(false);

        SchoolOperationResult? result = null;
        SchoolRegistryException? rejection = null;
        OperationWrite? rejectedOperation = null;
        AuditWrite? rejectedAudit = null;

        await using (NpgsqlTransaction transaction =
                     await connection.BeginTransactionAsync(ct).ConfigureAwait(false))
        {
            bool ended = false;
            try
            {
                string? loginCode = await LoadTenantLoginCodeAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (loginCode is null)
                {
                    rejection = TenantNotFound(tenantId);
                    rejectedOperation = new OperationWrite(
                        operationId, tenantId, null, action, actor, reason,
                        OutcomeFailed, rejection.ErrorCode, null, null, null, null, null, null);
                    rejectedAudit = new AuditWrite(
                        operationId, tenantId, actor, action, reason, OutcomeFailed, rejection.ErrorCode);
                }
                else
                {
                    await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);
                    SchoolTenantSnapshot tenant = await LoadTenantByIdForUpdateAsync(
                        connection, transaction, tenantId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("Tenant disappeared during transition.");
                    OperationRow? existingOperation =
                        await FindOperationAsync(connection, transaction, operationId, ct).ConfigureAwait(false);
                    if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, action, tenant.ClusterId, tenant.DatabaseName)
                        && existingOperation.Status == OutcomeSucceeded)
                    {
                        result = ToResult(existingOperation, tenant, isReplay: true);
                    }
                    else if (existingOperation is not null
                        && OperationMatches(existingOperation, tenantId, loginCode, action, tenant.ClusterId, tenant.DatabaseName))
                    {
                        rejection = new SchoolRegistryStateException(
                            existingOperation.ErrorCode ?? "operation-failed",
                            "This operation already failed; use a new operation id to retry.");
                        rejectedOperation = null;
                        rejectedAudit = null;
                    }
                    else if (existingOperation is not null)
                    {
                        rejection = PayloadConflict(existingOperation);
                        rejectedOperation = null;
                        rejectedAudit = new AuditWrite(
                            operationId, existingOperation.TenantId, actor, action, reason,
                            OutcomeFailed, rejection.ErrorCode);
                    }
                    else if (tenant.Status != requiredStatus)
                    {
                        rejection = new SchoolRegistryStateException(
                            "invalid-status-transition",
                            $"Tenant is '{tenant.Status}'; '{action}' requires status '{requiredStatus}'.");
                        rejectedOperation = FailedTransitionWrite(
                            operationId, tenant, action, actor, reason, rejection.ErrorCode, null, null, null);
                        rejectedAudit = FailedTransitionAudit(
                            operationId, tenant, action, actor, reason, rejection.ErrorCode);
                    }
                    else if (expectedRevision is long expected && expected != tenant.Revision)
                    {
                        rejection = RevisionConflict(expected, tenant.Revision);
                        rejectedOperation = FailedTransitionWrite(
                            operationId, tenant, action, actor, reason, rejection.ErrorCode, null, null, null);
                        rejectedAudit = FailedTransitionAudit(
                            operationId, tenant, action, actor, reason, rejection.ErrorCode);
                    }
                    else
                    {
                        int updated = await UpdateTenantStatusAsync(
                            connection, transaction, tenantId, tenant.Revision, targetStatus, null, null, ct)
                            .ConfigureAwait(false);
                        if (updated != 1)
                        {
                            rejection = RevisionConflict(tenant.Revision, tenant.Revision);
                            rejectedOperation = FailedTransitionWrite(
                                operationId, tenant, action, actor, reason, rejection.ErrorCode, null, null, null);
                            rejectedAudit = FailedTransitionAudit(
                                operationId, tenant, action, actor, reason, rejection.ErrorCode);
                        }
                        else
                        {
                            await InsertOperationAsync(connection, transaction, new OperationWrite(
                                operationId, tenantId, loginCode, action, actor, reason,
                                OutcomeSucceeded, null, targetStatus, tenant.ClusterId, tenant.DatabaseName,
                                null, null, null), ct).ConfigureAwait(false);
                            await InsertAuditAsync(connection, transaction, new AuditWrite(
                                operationId, tenantId, actor, action, reason, OutcomeSucceeded, null), ct)
                                .ConfigureAwait(false);
                            SchoolTenantSnapshot current = await LoadTenantByIdAsync(
                                connection, transaction, tenantId, ct).ConfigureAwait(false)
                                ?? throw new InvalidOperationException("Tenant was not recorded after transition.");
                            OperationRow receipt = await FindOperationAsync(connection, transaction, operationId, ct)
                                .ConfigureAwait(false)
                                ?? throw new InvalidOperationException("Transition receipt was not recorded.");
                            result = ToResult(receipt, current, isReplay: false);
                        }
                    }
                }

                if (rejection is null)
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                ended = true;
            }
            catch (PostgresException postgres) when (postgres.SqlState == SqlStateUniqueViolation)
            {
                if (!ended)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }

                rejection = new SchoolRegistryConflictException(
                    SchoolConflictKind.OperationPayload,
                    SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
                    "The operation id is already in use with a different payload.");
                result = null;
                rejectedOperation = null;
                rejectedAudit = new AuditWrite(
                    operationId, tenantId, actor, action, reason, OutcomeFailed, rejection.ErrorCode);
            }
        }

        if (rejection is not null)
        {
            await RecordRejectedAsync(connection, rejectedOperation, rejectedAudit, ct).ConfigureAwait(false);
            throw rejection;
        }

        return result!;
    }

    private async Task<NpgsqlConnection> OpenConnectionAsync(CancellationToken ct)
    {
        NpgsqlConnection connection = SchoolConnections.Create(_registryConnectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task LockCodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string loginCodeNormalized,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(20261214, hashtext(@login_code_normalized))",
            connection,
            transaction);
        command.Parameters.AddWithValue("@login_code_normalized", loginCodeNormalized);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private static async Task RecordRejectedAsync(
        NpgsqlConnection connection,
        OperationWrite? operation,
        AuditWrite? audit,
        CancellationToken ct)
    {
        if (operation is null && audit is null)
        {
            return;
        }

        try
        {
            await using NpgsqlTransaction transaction =
                await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            if (operation is not null)
            {
                await InsertOperationAsync(connection, transaction, operation, ct).ConfigureAwait(false);
            }

            if (audit is not null)
            {
                await InsertAuditAsync(connection, transaction, audit, ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Recording a rejection must never mask the rejection itself; the
            // caller still receives the original conflict/state exception.
        }
    }

    private static async Task InsertTenantAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        string loginCodeNormalized,
        string tenantKind,
        string? schoolCodeNormalized,
        DateTimeOffset? schoolCodeVerifiedAtUtc,
        string displayName,
        string clusterId,
        string databaseName,
        string credentialRef,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, school_code_normalized,
                 school_code_verified_at, display_name, status, cluster_id, database_name, credential_ref)
            VALUES
                (@tenant_id, @login_code_normalized, @tenant_kind, @school_code_normalized,
                 @school_code_verified_at, @display_name, @status, @cluster_id, @database_name, @credential_ref)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        command.Parameters.AddWithValue("@login_code_normalized", loginCodeNormalized);
        command.Parameters.AddWithValue("@tenant_kind", tenantKind);
        command.Parameters.AddWithValue("@school_code_normalized", (object?)schoolCodeNormalized ?? DBNull.Value);
        command.Parameters.AddWithValue("@school_code_verified_at", (object?)schoolCodeVerifiedAtUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("@display_name", displayName);
        command.Parameters.AddWithValue("@status", StatusProvisioning);
        command.Parameters.AddWithValue("@cluster_id", clusterId);
        command.Parameters.AddWithValue("@database_name", databaseName);
        command.Parameters.AddWithValue("@credential_ref", credentialRef);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> UpdateTenantStatusAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        long expectedRevision,
        string targetStatus,
        string? schemaVersion,
        DateTimeOffset? verifiedAtUtc,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            UPDATE registry.tenants
            SET status = @status,
                schema_version = COALESCE(@schema_version, schema_version),
                verified_at = COALESCE(@verified_at, verified_at)
            WHERE tenant_id = @tenant_id AND revision = @expected_revision
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@status", targetStatus);
        command.Parameters.AddWithValue("@schema_version", (object?)schemaVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("@verified_at", (object?)verifiedAtUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        command.Parameters.AddWithValue("@expected_revision", expectedRevision);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertOperationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        OperationWrite operation,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            INSERT INTO registry.provisioning_operations
                (operation_id, tenant_id, login_code_normalized, action, actor, reason, status,
                 error_code, result_status, cluster_id, database_name,
                 delivery_recipient, delivery_channel, delivered_at_utc)
            VALUES
                (@operation_id, @tenant_id, @login_code_normalized, @action, @actor, @reason, @status,
                 @error_code, @result_status, @cluster_id, @database_name,
                 @delivery_recipient, @delivery_channel, @delivered_at_utc)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@operation_id", operation.OperationId);
        command.Parameters.AddWithValue("@tenant_id", operation.TenantId);
        command.Parameters.AddWithValue("@login_code_normalized", (object?)operation.LoginCodeNormalized ?? DBNull.Value);
        command.Parameters.AddWithValue("@action", operation.Action);
        command.Parameters.AddWithValue("@actor", operation.Actor);
        command.Parameters.AddWithValue("@reason", operation.Reason);
        command.Parameters.AddWithValue("@status", operation.Status);
        command.Parameters.AddWithValue("@error_code", (object?)operation.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("@result_status", (object?)operation.ResultStatus ?? DBNull.Value);
        command.Parameters.AddWithValue("@cluster_id", (object?)operation.ClusterId ?? DBNull.Value);
        command.Parameters.AddWithValue("@database_name", (object?)operation.DatabaseName ?? DBNull.Value);
        command.Parameters.AddWithValue("@delivery_recipient", (object?)operation.DeliveryRecipient ?? DBNull.Value);
        command.Parameters.AddWithValue("@delivery_channel", (object?)operation.DeliveryChannel ?? DBNull.Value);
        command.Parameters.AddWithValue("@delivered_at_utc", (object?)operation.DeliveredAtUtc ?? DBNull.Value);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        AuditWrite audit,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            INSERT INTO registry.audit_events
                (operation_id, tenant_id, actor, action, reason, outcome, error_code)
            VALUES
                (@operation_id, @tenant_id, @actor, @action, @reason, @outcome, @error_code)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@operation_id", audit.OperationId);
        command.Parameters.AddWithValue("@tenant_id", audit.TenantId);
        command.Parameters.AddWithValue("@actor", audit.Actor);
        command.Parameters.AddWithValue("@action", audit.Action);
        command.Parameters.AddWithValue("@reason", audit.Reason);
        command.Parameters.AddWithValue("@outcome", audit.Outcome);
        command.Parameters.AddWithValue("@error_code", (object?)audit.ErrorCode ?? DBNull.Value);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertStepAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        Guid operationId,
        SchoolProvisioningStep step,
        int attemptNo,
        string state,
        string? errorCode,
        string? errorDetail,
        string actor,
        bool finished,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            INSERT INTO registry.provisioning_steps
                (tenant_id, operation_id, step_key, attempt_no, state, error_code, error_detail,
                 actor, finished_at_utc)
            VALUES
                (@tenant_id, @operation_id, @step_key, @attempt_no, @state, @error_code, @error_detail,
                 @actor, CASE WHEN @finished THEN clock_timestamp() ELSE NULL END)
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        command.Parameters.AddWithValue("@operation_id", operationId);
        command.Parameters.AddWithValue("@step_key", step.ToString());
        command.Parameters.AddWithValue("@attempt_no", attemptNo);
        command.Parameters.AddWithValue("@state", state);
        command.Parameters.AddWithValue("@error_code", (object?)errorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("@error_detail", (object?)errorDetail ?? DBNull.Value);
        command.Parameters.AddWithValue("@actor", actor);
        command.Parameters.AddWithValue("@finished", finished);
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> UpdateStepStateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        SchoolProvisioningStep step,
        int attemptNo,
        string state,
        string? errorCode,
        string? errorDetail,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            UPDATE registry.provisioning_steps
            SET state = @state, error_code = @error_code, error_detail = @error_detail,
                finished_at_utc = clock_timestamp()
            WHERE tenant_id = @tenant_id AND step_key = @step_key AND attempt_no = @attempt_no
              AND state = 'Running'
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@state", state);
        command.Parameters.AddWithValue("@error_code", (object?)errorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("@error_detail", (object?)errorDetail ?? DBNull.Value);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        command.Parameters.AddWithValue("@step_key", step.ToString());
        command.Parameters.AddWithValue("@attempt_no", attemptNo);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<SchoolTenantSnapshot?> LoadTenantByIdAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            TenantSelectSql + " WHERE tenant_id = @tenant_id", connection, transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        return await ReadTenantAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<SchoolTenantSnapshot?> LoadTenantByIdForUpdateAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            TenantSelectSql + " WHERE tenant_id = @tenant_id FOR UPDATE", connection, transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        return await ReadTenantAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<SchoolTenantSnapshot?> LoadTenantByLoginCodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string loginCodeNormalized,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            TenantSelectSql + " WHERE login_code_normalized = @login_code_normalized", connection, transaction);
        command.Parameters.AddWithValue("@login_code_normalized", loginCodeNormalized);
        return await ReadTenantAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<SchoolTenantSnapshot?> LoadTenantByDestinationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string clusterId,
        string databaseName,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            TenantSelectSql + " WHERE cluster_id = @cluster_id AND database_name = @database_name",
            connection,
            transaction);
        command.Parameters.AddWithValue("@cluster_id", clusterId);
        command.Parameters.AddWithValue("@database_name", databaseName);
        return await ReadTenantAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<SchoolTenantSnapshot?> LoadTenantBySchoolCodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string schoolCodeNormalized,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            TenantSelectSql
                + " WHERE tenant_kind = 'Production' AND school_code_normalized = @school_code_normalized",
            connection,
            transaction);
        command.Parameters.AddWithValue("@school_code_normalized", schoolCodeNormalized);
        return await ReadTenantAsync(command, ct).ConfigureAwait(false);
    }

    private static async Task<string?> LoadTenantLoginCodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            "SELECT login_code_normalized FROM registry.tenants WHERE tenant_id = @tenant_id",
            connection,
            transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value as string;
    }

    private static async Task<Guid?> LoadTenantIdByLoginCodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string loginCodeNormalized,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            "SELECT tenant_id FROM registry.tenants WHERE login_code_normalized = @login_code_normalized",
            connection,
            transaction);
        command.Parameters.AddWithValue("@login_code_normalized", loginCodeNormalized);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is Guid id ? id : null;
    }

    private static async Task<OperationRow?> FindOperationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid operationId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            SELECT operation_id, tenant_id, login_code_normalized, action, status, error_code, result_status,
                   cluster_id, database_name
            FROM registry.provisioning_operations
            WHERE operation_id = @operation_id
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@operation_id", operationId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new OperationRow(
            reader.GetGuid(reader.GetOrdinal("operation_id")),
            reader.GetGuid(reader.GetOrdinal("tenant_id")),
            reader.IsDBNull(reader.GetOrdinal("login_code_normalized"))
                ? null
                : reader.GetString(reader.GetOrdinal("login_code_normalized")),
            reader.GetString(reader.GetOrdinal("action")),
            reader.GetString(reader.GetOrdinal("status")),
            reader.IsDBNull(reader.GetOrdinal("error_code"))
                ? null
                : reader.GetString(reader.GetOrdinal("error_code")),
            reader.IsDBNull(reader.GetOrdinal("result_status"))
                ? null
                : reader.GetString(reader.GetOrdinal("result_status")),
            reader.IsDBNull(reader.GetOrdinal("cluster_id"))
                ? null
                : reader.GetString(reader.GetOrdinal("cluster_id")),
            reader.IsDBNull(reader.GetOrdinal("database_name"))
                ? null
                : reader.GetString(reader.GetOrdinal("database_name")));
    }

    private static async Task<List<SchoolStepAttempt>> LoadStepsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            SELECT tenant_id, operation_id, step_key, attempt_no, state, error_code, error_detail,
                   actor, started_at_utc, finished_at_utc
            FROM registry.provisioning_steps
            WHERE tenant_id = @tenant_id
            ORDER BY step_key, attempt_no
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        List<SchoolStepAttempt> attempts = [];
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            attempts.Add(ReadStep(reader));
        }

        return attempts;
    }

    private static async Task<SchoolStepAttempt?> LoadStepAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        SchoolProvisioningStep step,
        int attemptNo,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            SELECT tenant_id, operation_id, step_key, attempt_no, state, error_code, error_detail,
                   actor, started_at_utc, finished_at_utc
            FROM registry.provisioning_steps
            WHERE tenant_id = @tenant_id AND step_key = @step_key AND attempt_no = @attempt_no
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        command.Parameters.AddWithValue("@step_key", step.ToString());
        command.Parameters.AddWithValue("@attempt_no", attemptNo);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadStep(reader) : null;
    }

    private static async Task<SchoolTenantSnapshot?> ReadTenantAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        int verifiedOrdinal = reader.GetOrdinal("verified_at");
        return new SchoolTenantSnapshot(
            reader.GetGuid(reader.GetOrdinal("tenant_id")),
            reader.GetString(reader.GetOrdinal("login_code_normalized")),
            reader.GetString(reader.GetOrdinal("tenant_kind")),
            reader.IsDBNull(reader.GetOrdinal("school_code_normalized"))
                ? null
                : reader.GetString(reader.GetOrdinal("school_code_normalized")),
            reader.GetString(reader.GetOrdinal("display_name")),
            reader.GetString(reader.GetOrdinal("status")),
            reader.GetString(reader.GetOrdinal("cluster_id")),
            reader.GetString(reader.GetOrdinal("database_name")),
            reader.GetString(reader.GetOrdinal("credential_ref")),
            reader.GetInt64(reader.GetOrdinal("credential_version")),
            reader.IsDBNull(reader.GetOrdinal("schema_version"))
                ? null
                : reader.GetString(reader.GetOrdinal("schema_version")),
            reader.IsDBNull(verifiedOrdinal) ? null : reader.GetFieldValue<DateTimeOffset>(verifiedOrdinal),
            reader.GetInt64(reader.GetOrdinal("access_generation")),
            reader.GetInt64(reader.GetOrdinal("revision")),
            reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("created_at_utc")),
            reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("updated_at_utc")));
    }

    private static SchoolStepAttempt ReadStep(NpgsqlDataReader reader)
    {
        int finishedOrdinal = reader.GetOrdinal("finished_at_utc");
        return new SchoolStepAttempt(
            reader.GetGuid(reader.GetOrdinal("tenant_id")),
            reader.GetGuid(reader.GetOrdinal("operation_id")),
            Enum.Parse<SchoolProvisioningStep>(reader.GetString(reader.GetOrdinal("step_key"))),
            reader.GetInt32(reader.GetOrdinal("attempt_no")),
            reader.GetString(reader.GetOrdinal("state")),
            reader.IsDBNull(reader.GetOrdinal("error_code"))
                ? null
                : reader.GetString(reader.GetOrdinal("error_code")),
            reader.IsDBNull(reader.GetOrdinal("error_detail"))
                ? null
                : reader.GetString(reader.GetOrdinal("error_detail")),
            reader.GetString(reader.GetOrdinal("actor")),
            reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal("started_at_utc")),
            reader.IsDBNull(finishedOrdinal) ? null : reader.GetFieldValue<DateTimeOffset>(finishedOrdinal));
    }

    private static SchoolOperationResult ToResult(OperationRow operation, SchoolTenantSnapshot tenant, bool isReplay) =>
        new SchoolOperationResult(
            operation.OperationId,
            operation.TenantId,
            operation.LoginCodeNormalized ?? tenant.LoginCodeNormalized,
            operation.Action,
            operation.Status,
            operation.ErrorCode,
            operation.ResultStatus,
            isReplay,
            tenant);

    private static SchoolProvisioningState BuildState(SchoolTenantSnapshot tenant, List<SchoolStepAttempt> attempts)
    {
        List<SchoolProvisioningStep> completed = SchoolProvisioningSteps.Ordered
            .Where(step => attempts.Any(a => a.Step == step && a.State == OutcomeSucceeded))
            .ToList();
        SchoolProvisioningStep? next = null;
        foreach (SchoolProvisioningStep step in SchoolProvisioningSteps.Ordered)
        {
            if (!attempts.Any(a => a.Step == step && a.State == OutcomeSucceeded))
            {
                next = step;
                break;
            }
        }
        SchoolStepAttempt? running = attempts.FirstOrDefault(a => a.State == "Running");
        List<SchoolStepAttempt> failed = attempts
            .Where(a => a.State == OutcomeFailed)
            .OrderBy(a => a.Step)
            .ThenBy(a => a.AttemptNo)
            .ToList();
        return new SchoolProvisioningState(tenant, attempts, completed, next, running, failed);
    }

    private static bool IsAdoptedTenant(List<SchoolStepAttempt> attempts) =>
        attempts.Any(a => a.Step == SchoolProvisioningStep.Reserve && a.State == OutcomeSucceeded)
        && !attempts.Any(a => a.Step is SchoolProvisioningStep.CreateDatabase
            or SchoolProvisioningStep.SeedReferenceData
            or SchoolProvisioningStep.FirstDirecteur);

    private static List<string> AdoptedActivationBlockers(SchoolTenantSnapshot tenant, List<SchoolStepAttempt> attempts)
    {
        List<string> blockers = [];
        if (tenant.Status != StatusProvisioning)
        {
            blockers.Add($"status:{tenant.Status}");
        }

        if (!attempts.Any(a => a.Step == SchoolProvisioningStep.Reserve && a.State == OutcomeSucceeded))
        {
            blockers.Add("step-not-succeeded:Reserve");
        }

        if (attempts.Any(a => a.Step is SchoolProvisioningStep.CreateDatabase
            or SchoolProvisioningStep.SeedReferenceData
            or SchoolProvisioningStep.FirstDirecteur))
        {
            blockers.Add("not-adopted-tenant");
        }

        if (!attempts.Any(a => a.Step == SchoolProvisioningStep.Verify && a.State == OutcomeSucceeded))
        {
            blockers.Add("step-not-succeeded:Verify");
        }

        foreach (SchoolStepAttempt running in attempts.Where(a => a.State == "Running"))
        {
            blockers.Add($"step-running:{running.Step}");
        }

        return blockers;
    }

    private static async Task<int> RotateTenantCredentialAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        long expectedRevision,
        long expectedCredentialVersion,
        string newCredentialRef,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            UPDATE registry.tenants
            SET credential_ref = @credential_ref,
                credential_version = credential_version + 1
            WHERE tenant_id = @tenant_id
              AND revision = @expected_revision
              AND credential_version = @expected_credential_version
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@credential_ref", newCredentialRef);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        command.Parameters.AddWithValue("@expected_revision", expectedRevision);
        command.Parameters.AddWithValue("@expected_credential_version", expectedCredentialVersion);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<(string? Status, long? AccessGeneration)> ReadRoutingStatusAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            "SELECT status, access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            connection,
            transaction);
        command.Parameters.AddWithValue("@tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return (null, null);
        }

        return (reader.GetString(0), reader.GetInt64(1));
    }

    private static async Task<AuditRow?> FindAuditOperationAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid operationId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new NpgsqlCommand(
            """
            SELECT operation_id, tenant_id, action, outcome
            FROM registry.audit_events
            WHERE operation_id = @operation_id
            ORDER BY occurred_at_utc DESC
            LIMIT 1
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("@operation_id", operationId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new AuditRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3));
    }

    private sealed record AuditRow(Guid OperationId, Guid TenantId, string Action, string Outcome);

    private static List<string> ActivationBlockers(SchoolTenantSnapshot tenant, List<SchoolStepAttempt> attempts)
    {
        List<string> blockers = [];
        if (tenant.Status != StatusProvisioning && tenant.Status != StatusAwaitingActivation)
        {
            blockers.Add($"status:{tenant.Status}");
        }

        foreach (SchoolProvisioningStep required in SchoolProvisioningSteps.RequiredForActivation)
        {
            bool succeeded = attempts.Any(a => a.Step == required && a.State == OutcomeSucceeded);
            if (!succeeded)
            {
                blockers.Add(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"step-not-succeeded:{required}"));
            }
        }

        foreach (SchoolStepAttempt running in attempts.Where(a => a.State == "Running"))
        {
            blockers.Add($"step-running:{running.Step}");
        }

        return blockers;
    }

    private static bool IsProvisioning(string status) =>
        status == StatusProvisioning || status == StatusAwaitingActivation;

    private static bool IsSameReservation(
        SchoolTenantSnapshot tenant,
        string loginCode,
        string tenantKind,
        string? schoolCode,
        string clusterId,
        string databaseName) =>
        string.Equals(tenant.LoginCodeNormalized, loginCode, StringComparison.Ordinal)
        && string.Equals(tenant.TenantKind, tenantKind, StringComparison.Ordinal)
        && string.Equals(tenant.SchoolCodeNormalized, schoolCode, StringComparison.Ordinal)
        && string.Equals(tenant.ClusterId, clusterId, StringComparison.Ordinal)
        && string.Equals(tenant.DatabaseName, databaseName, StringComparison.Ordinal);

    private static bool OperationMatches(
        OperationRow operation,
        Guid tenantId,
        string? loginCode,
        string action,
        string? clusterId,
        string? databaseName) =>
        operation.TenantId == tenantId
        && string.Equals(operation.Action, action, StringComparison.Ordinal)
        && (loginCode is null
            || string.Equals(operation.LoginCodeNormalized, loginCode, StringComparison.Ordinal))
        && (clusterId is null
            || string.Equals(operation.ClusterId, clusterId, StringComparison.Ordinal))
        && (databaseName is null
            || string.Equals(operation.DatabaseName, databaseName, StringComparison.Ordinal));

    private static SchoolRegistryConflictException PayloadConflict(OperationRow existing) =>
        new SchoolRegistryConflictException(
            SchoolConflictKind.OperationPayload,
            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.OperationPayload),
            "The operation id was already used with a different payload.",
            existing.TenantId);

    private static SchoolRegistryConflictException LoginCodeConflict(string loginCode, Guid? existingTenantId) =>
        new SchoolRegistryConflictException(
            SchoolConflictKind.LoginCode,
            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.LoginCode),
            $"Login code '{loginCode}' is already registered to another tenant.",
            existingTenantId);

    private static SchoolRegistryConflictException DestinationConflict(
        string clusterId,
        string databaseName,
        Guid? existingTenantId) =>
        new SchoolRegistryConflictException(
            SchoolConflictKind.Destination,
            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.Destination),
            $"Destination '{clusterId}/{databaseName}' is already registered to another tenant.",
            existingTenantId);

    private static SchoolRegistryConflictException SchoolCodeConflict(string schoolCode, Guid? existingTenantId) =>
        new SchoolRegistryConflictException(
            SchoolConflictKind.SchoolCode,
            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.SchoolCode),
            $"Official school code '{schoolCode}' is already registered to another production tenant.",
            existingTenantId);

    private static SchoolRegistryConflictException RevisionConflict(long expected, long actual) =>
        new SchoolRegistryConflictException(
            SchoolConflictKind.RevisionMismatch,
            SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.RevisionMismatch),
            expected == actual
                ? "Tenant changed concurrently; reload it and retry with a new operation id."
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"Revision mismatch: expected {expected} but the stored revision is {actual}."));

    private static SchoolRegistryStateException TenantNotFound(Guid tenantId) =>
        new SchoolRegistryStateException(
            "tenant-not-found",
            $"Tenant '{tenantId}' was not found in the registry.");

    private static SchoolRegistryConflictException ConflictFromUnique(
        PostgresException postgres,
        string loginCode,
        string clusterId,
        string databaseName,
        string? schoolCode)
    {
        string? constraint = postgres.ConstraintName;
        if (constraint is not null
            && constraint.Contains("login_code", StringComparison.OrdinalIgnoreCase))
        {
            return LoginCodeConflict(loginCode, null);
        }

        if (constraint is not null
            && constraint.Contains("school_code", StringComparison.OrdinalIgnoreCase)
            && schoolCode is not null)
        {
            return SchoolCodeConflict(schoolCode, null);
        }

        return DestinationConflict(clusterId, databaseName, null);
    }

    private static OperationWrite FailedTransitionWrite(
        Guid operationId,
        SchoolTenantSnapshot tenant,
        string action,
        string actor,
        string reason,
        string errorCode,
        string? deliveryRecipient,
        string? deliveryChannel,
        DateTimeOffset? deliveredAtUtc) =>
        new OperationWrite(
            operationId, tenant.TenantId, tenant.LoginCodeNormalized, action, actor, reason,
            OutcomeFailed, errorCode, null, tenant.ClusterId, tenant.DatabaseName,
            deliveryRecipient, deliveryChannel, deliveredAtUtc);

    private static AuditWrite FailedTransitionAudit(
        Guid operationId,
        SchoolTenantSnapshot tenant,
        string action,
        string actor,
        string reason,
        string errorCode) =>
        new AuditWrite(
            operationId, tenant.TenantId, actor, action, reason, OutcomeFailed, errorCode);

    private const string TenantSelectSql = """
        SELECT tenant_id, login_code_normalized, tenant_kind, school_code_normalized, display_name,
               status, cluster_id, database_name, credential_ref, credential_version, schema_version,
               verified_at, access_generation, revision, created_at_utc, updated_at_utc
        FROM registry.tenants
        """;

    private sealed record OperationRow(
        Guid OperationId,
        Guid TenantId,
        string? LoginCodeNormalized,
        string Action,
        string Status,
        string? ErrorCode,
        string? ResultStatus,
        string? ClusterId,
        string? DatabaseName);

    private sealed record OperationWrite(
        Guid OperationId,
        Guid TenantId,
        string? LoginCodeNormalized,
        string Action,
        string Actor,
        string Reason,
        string Status,
        string? ErrorCode,
        string? ResultStatus,
        string? ClusterId,
        string? DatabaseName,
        string? DeliveryRecipient,
        string? DeliveryChannel,
        DateTimeOffset? DeliveredAtUtc);

    private sealed record AuditWrite(
        Guid OperationId,
        Guid TenantId,
        string Actor,
        string Action,
        string Reason,
        string Outcome,
        string? ErrorCode);
}
