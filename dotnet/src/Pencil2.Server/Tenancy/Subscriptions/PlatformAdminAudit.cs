// Wave-9 platform-administration audit (feature 15 completion): one
// append-only audit sink for every platform-operator action, including the
// ones that never reach the subscription store — denied panel attempts,
// subscription views, dual-control request/approve/reject/expire events and
// MFA login/logout outcomes. Applied subscription mutations keep their
// existing atomic audit row inside RegistrySubscriptionStore (written in the
// same transaction as the contract row, actor = the executing operator);
// this sink adds the complementary rows around them so no admin action is
// unaudited. Rows land in the existing registry.audit_events table (no
// second audit table); tenant-less operator events (MFA login/logout,
// not-found approvals) use Guid.Empty as the tenant id, the same sentinel
// the migrator already uses for unknown-tenant audit rows
// (SchoolRegistry audit path). Failure policy is the caller's: the panel
// and dual-control services fail closed (deny before any store access) when
// an audit append fails on a path that has not executed yet.
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>Stable audit action names for platform-administration events.</summary>
public static class PlatformAdminAuditActions
{
    public const string SubscriptionView = "subscription.view";
    public const string SubscriptionRenew = "subscription.renew";
    public const string SubscriptionExtend = "subscription.extend";
    public const string SubscriptionSuspend = "subscription.suspend";
    public const string PlatformAuthLogin = "platform.auth.login";
    public const string PlatformAuthLogout = "platform.auth.logout";
    public const string DualControlRequested = "platform.dualcontrol.requested";
    public const string DualControlApproved = "platform.dualcontrol.approved";
    public const string DualControlRejected = "platform.dualcontrol.rejected";
    public const string DualControlExpired = "platform.dualcontrol.expired";
    public const string DualControlExecuted = "platform.dualcontrol.executed";
    public const string DualControlExecutionFailed = "platform.dualcontrol.execution_failed";
    public const string DualControlDenied = "platform.dualcontrol.denied";
}

/// <summary>Stable audit outcome names for platform-administration events.</summary>
public static class PlatformAdminAuditOutcomes
{
    public const string Applied = "Applied";
    public const string Denied = "Denied";
    public const string Viewed = "Viewed";
    public const string Requested = "Requested";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Expired = "Expired";
    public const string Failed = "Failed";
    public const string Authenticated = "Authenticated";
    public const string LoggedOut = "LoggedOut";
}

/// <summary>Actor rendering for audit rows. Never carries a supplied username.</summary>
public static class PlatformAdminAuditActors
{
    public const string Unauthenticated = "unauthenticated";

    public static string ForOperator(Guid operatorId) =>
        operatorId == Guid.Empty ? Unauthenticated : "platform-operator:" + operatorId.ToString("D");
}

/// <summary>
/// One append-only audit event. <see cref="TenantId"/> is Guid.Empty only for
/// tenant-less operator events (MFA login/logout, unknown-operation denies);
/// the audit table's tenant_id column is NOT NULL and carries no foreign key.
/// </summary>
public sealed class PlatformAdminAuditEvent
{
    public PlatformAdminAuditEvent(
        Guid operationId,
        Guid tenantId,
        string actor,
        string action,
        string reason,
        string outcome,
        string? errorCode = null)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Audit operation id must not be empty.", nameof(operationId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);
        if (actor.Trim().Length > 256 || action.Trim().Length > 128 || reason.Trim().Length > 500
            || outcome.Trim().Length > 64 || (errorCode?.Trim().Length ?? 0) > 64)
        {
            throw new ArgumentException("Audit actor, action, reason, outcome or error code exceeds its length limit.");
        }

        if (ContainsControlCharacters(actor) || ContainsControlCharacters(action)
            || ContainsControlCharacters(reason) || ContainsControlCharacters(outcome)
            || (errorCode is not null && ContainsControlCharacters(errorCode)))
        {
            throw new ArgumentException("Audit actor, action, reason, outcome and error code must not contain control characters.");
        }

        OperationId = operationId;
        TenantId = tenantId;
        Actor = actor.Trim();
        Action = action.Trim();
        Reason = reason.Trim();
        Outcome = outcome.Trim();
        ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? null : errorCode.Trim();
    }

    public Guid OperationId { get; init; }

    public Guid TenantId { get; init; }

    public string Actor { get; init; }

    public string Action { get; init; }

    public string Reason { get; init; }

    public string Outcome { get; init; }

    public string? ErrorCode { get; init; }

    private static bool ContainsControlCharacters(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Append-only audit sink for platform-administration events.</summary>
public interface IPlatformAdminAuditSink
{
    Task AppendAsync(PlatformAdminAuditEvent auditEvent, CancellationToken ct = default);
}

/// <summary>
/// PostgreSQL sink over the existing <c>registry.audit_events</c> table on the
/// registry data source. The data source is caller-owned and never disposed
/// here; the caller role must hold INSERT on the audit table (the existing
/// audit-appender grant) and nothing wider is requested.
/// </summary>
public sealed class RegistryPlatformAdminAuditSink : IPlatformAdminAuditSink
{
    private readonly NpgsqlDataSource _registry;

    public RegistryPlatformAdminAuditSink(NpgsqlDataSource registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        _registry = registry;
    }

    public async Task AppendAsync(PlatformAdminAuditEvent auditEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        ct.ThrowIfCancellationRequested();
        await using NpgsqlConnection connection = await _registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO registry.audit_events (operation_id, tenant_id, actor, action, reason, outcome, error_code)
            VALUES (@operation_id, @tenant_id, @actor, @action, @reason, @outcome, @error_code)
            """,
            connection);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = auditEvent.OperationId });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = auditEvent.TenantId });
        command.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = auditEvent.Actor });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = auditEvent.Action });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = auditEvent.Reason });
        command.Parameters.Add(new NpgsqlParameter("outcome", NpgsqlDbType.Text) { Value = auditEvent.Outcome });
        command.Parameters.Add(new NpgsqlParameter("error_code", NpgsqlDbType.Text)
        {
            Value = (object?)auditEvent.ErrorCode ?? DBNull.Value,
        });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>
/// In-memory audit sink for tests and coordinator composition seams. Not a
/// production audit store: rows do not survive a process restart.
/// </summary>
public sealed class InMemoryPlatformAdminAuditSink : IPlatformAdminAuditSink
{
    private readonly object _gate = new();
    private readonly List<PlatformAdminAuditEvent> _events = [];

    public Task AppendAsync(PlatformAdminAuditEvent auditEvent, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            _events.Add(auditEvent);
        }

        return Task.CompletedTask;
    }

    /// <summary>Point-in-time copy of every appended event, in append order.</summary>
    public IReadOnlyList<PlatformAdminAuditEvent> Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _events.ToArray();
            }
        }
    }
}
