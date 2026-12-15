using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Migrator.Schools.Registry;

/// <summary>
/// Request to transition a provisioned-without-user school from
/// <c>Provisioning</c> to <c>AwaitingActivation</c> so the first director
/// activates it later via a one-time invitation.
/// </summary>
public sealed record SchoolAwaitingActivationRequest
{
    public required Guid OperationId { get; init; }
    public required Guid TenantId { get; init; }
    public required string Actor { get; init; }
    public required string Reason { get; init; }
    public required string SchemaVersion { get; init; }
    public required DateTimeOffset VerifiedAtUtc { get; init; }
    public long? ExpectedRevision { get; init; }
}

/// <summary>Receipt for transitioning a tenant to <c>AwaitingActivation</c>.</summary>
public sealed record SchoolAwaitingActivationResult(
    Guid OperationId,
    Guid TenantId,
    string LoginCodeNormalized,
    string Status,
    bool IsReplay);

/// <summary>
/// Independent registry extensions for the optional <c>AwaitingActivation</c>
/// provisioning path without modifying <see cref="SchoolRegistry"/>.
/// </summary>
public static class SchoolRegistryAwaitingActivationExtensions
{
    private const string AuditActionAwaitingActivation = "tenant.awaiting_activation";

    private static readonly SchoolProvisioningStep[] RequiredStepsBeforeDirector =
    [
        SchoolProvisioningStep.CreateDatabase,
        SchoolProvisioningStep.ApplySchema,
        SchoolProvisioningStep.StampIdentity,
        SchoolProvisioningStep.SeedReferenceData,
    ];

    public static async Task<SchoolAwaitingActivationResult> TransitionToAwaitingActivationAsync(
        this SchoolRegistry registry,
        string registryConnectionString,
        SchoolAwaitingActivationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnectionString);
        ArgumentNullException.ThrowIfNull(request);

        Guid operationId = SchoolRegistryValidation.RequireId(request.OperationId, nameof(request.OperationId));
        Guid tenantId = SchoolRegistryValidation.RequireId(request.TenantId, nameof(request.TenantId));
        (string actor, string reason) = SchoolRegistryValidation.RequireActorReason(request.Actor, request.Reason);
        string schemaVersion = SchoolRegistryValidation.RequireText(
            request.SchemaVersion, nameof(request.SchemaVersion), "schema version");
        DateTimeOffset verifiedAtUtc = request.VerifiedAtUtc.ToUniversalTime();

        await using NpgsqlConnection connection = SchoolConnections.Create(registryConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        string? loginCode = await LoadLoginCodeAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        if (loginCode is null)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new SchoolRegistryStateException(
                "tenant-not-found",
                $"Tenant '{tenantId}' was not found in the registry.");
        }

        await LockCodeAsync(connection, transaction, loginCode, ct).ConfigureAwait(false);

        (string Status, long Revision)? tenant =
            await LoadTenantForUpdateAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        if (tenant is null)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new SchoolRegistryStateException(
                "tenant-not-found",
                $"Tenant '{tenantId}' was not found in the registry.");
        }

        if (string.Equals(tenant.Value.Status, "AwaitingActivation", StringComparison.Ordinal))
        {
            bool replayMatch = await HasSucceededAuditAsync(
                connection, transaction, tenantId, operationId, ct).ConfigureAwait(false);
            if (replayMatch)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return new SchoolAwaitingActivationResult(
                    operationId, tenantId, loginCode, "AwaitingActivation", IsReplay: true);
            }

            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new SchoolRegistryStateException(
                "tenant-already-awaiting-activation",
                "Tenant is already in AwaitingActivation under another operation.");
        }

        if (!string.Equals(tenant.Value.Status, "Provisioning", StringComparison.Ordinal))
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new SchoolRegistryStateException(
                "tenant-not-provisioning",
                $"Tenant is '{tenant.Value.Status}'; only a provisioning tenant can transition to AwaitingActivation.");
        }

        if (request.ExpectedRevision is long expectedRevision && expectedRevision != tenant.Value.Revision)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new SchoolRegistryConflictException(
                SchoolConflictKind.RevisionMismatch,
                SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.RevisionMismatch),
                $"Revision mismatch: expected {expectedRevision} but stored revision is {tenant.Value.Revision}.");
        }

        Dictionary<string, (bool HasSucceeded, bool HasRunning)> stepSummary =
            await LoadStepSummaryAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        List<string> blockers = [];
        foreach (SchoolProvisioningStep step in RequiredStepsBeforeDirector)
        {
            string key = step.ToString();
            if (!stepSummary.TryGetValue(key, out (bool HasSucceeded, bool HasRunning) state)
                || !state.HasSucceeded)
            {
                blockers.Add($"step-not-succeeded:{key}");
            }
        }

        foreach ((string stepKey, (bool _, bool hasRunning)) in stepSummary)
        {
            if (hasRunning)
            {
                blockers.Add($"step-running:{stepKey}");
            }
        }

        if (stepSummary.TryGetValue(SchoolProvisioningStep.FirstDirecteur.ToString(), out var directorState)
            && directorState.HasSucceeded)
        {
            blockers.Add("first-directeur-already-provisioned");
        }

        if (blockers.Count > 0)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new SchoolActivationBlockedException(blockers);
        }

        await using (var update = new NpgsqlCommand("""
            UPDATE registry.tenants
            SET status = 'AwaitingActivation',
                schema_version = COALESCE(@schema_version, schema_version),
                verified_at = COALESCE(@verified_at, verified_at)
            WHERE tenant_id = @tenant_id
              AND status = 'Provisioning'
              AND revision = @expected_revision
            """, connection, transaction))
        {
            update.Parameters.Add(new NpgsqlParameter("schema_version", NpgsqlDbType.Text) { Value = schemaVersion });
            update.Parameters.Add(new NpgsqlParameter("verified_at", NpgsqlDbType.TimestampTz) { Value = verifiedAtUtc });
            update.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            update.Parameters.Add(new NpgsqlParameter("expected_revision", NpgsqlDbType.Bigint) { Value = tenant.Value.Revision });
            int updated = await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            if (updated != 1)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw new SchoolRegistryConflictException(
                    SchoolConflictKind.RevisionMismatch,
                    SchoolRegistryValidation.ErrorCodeFor(SchoolConflictKind.RevisionMismatch),
                    "Tenant changed concurrently during transition to AwaitingActivation.");
            }
        }

        await using (var audit = new NpgsqlCommand("""
            INSERT INTO registry.audit_events
                (operation_id, tenant_id, actor, action, reason, outcome, error_code)
            VALUES
                (@operation_id, @tenant_id, @actor, @action, @reason, 'Succeeded', NULL)
            """, connection, transaction))
        {
            audit.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
            audit.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            audit.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = actor });
            audit.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = AuditActionAwaitingActivation });
            audit.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = reason });
            await audit.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new SchoolAwaitingActivationResult(
            operationId, tenantId, loginCode, "AwaitingActivation", IsReplay: false);
    }

    private static async Task<string?> LoadLoginCodeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT login_code_normalized FROM registry.tenants WHERE tenant_id = @tenant_id",
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private static async Task LockCodeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string loginCodeNormalized, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(20261214, hashtext(@login_code_normalized))",
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("login_code_normalized", NpgsqlDbType.Text) { Value = loginCodeNormalized });
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private static async Task<(string Status, long Revision)?> LoadTenantForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT status, revision FROM registry.tenants WHERE tenant_id = @tenant_id FOR UPDATE",
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetInt64(1))
            : null;
    }

    private static async Task<bool> HasSucceededAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, Guid operationId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM registry.audit_events
                WHERE tenant_id = @tenant_id
                  AND operation_id = @operation_id
                  AND action = @action
                  AND outcome = 'Succeeded')
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = AuditActionAwaitingActivation });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    private static async Task<Dictionary<string, (bool HasSucceeded, bool HasRunning)>> LoadStepSummaryAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        var summary = new Dictionary<string, (bool HasSucceeded, bool HasRunning)>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand("""
            SELECT step_key,
                   bool_or(state = 'Succeeded'),
                   bool_or(state = 'Running')
            FROM registry.provisioning_steps
            WHERE tenant_id = @tenant_id
            GROUP BY step_key
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            summary[reader.GetString(0)] = (reader.GetBoolean(1), reader.GetBoolean(2));
        }

        return summary;
    }
}
