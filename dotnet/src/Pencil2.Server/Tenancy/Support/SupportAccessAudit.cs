// Wave-9 track 6 (security S2 / P12A-02 + O11): the append-only audit trail
// for the limited support-access path. Every issue decision, authorization
// check, revocation attempt and expiry transition appends exactly one event
// here BEFORE the corresponding token is handed out or the state change is
// relied on, so an audit failure fails closed instead of leaving an
// unaudited session behind.
//
// Events carry no secrets: no raw token, no token hash, no MFA code and no
// connection material ever enter this record. Problem statements and
// revocation reasons are sanitized (control characters stripped, length
// capped) by the service before they reach the sink.
//
// The in-memory sink below is a development/test seam ONLY: it is
// process-local and loses history on restart. Wave-10 adds the durable
// PostgreSQL sink (DurableSupportAccessAuditSink.cs, INSERT-only over
// registry.audit_events via the audit-appender role) and the DI helper in
// SupportAccessServiceCollectionExtensions.cs now FAILS CLOSED instead of
// falling back to this sink: resolving SupportAccessService from DI throws
// unless an IDurableSupportAccessAuditSink is registered. Direct
// construction with this sink stays available for the pure unit tests.
namespace Pencil2.Server.Tenancy.Support;

/// <summary>Stable audit event kinds for the support-access path.</summary>
public static class SupportAccessAuditKinds
{
    /// <summary>A session was issued (gate allowed).</summary>
    public const string Granted = "SupportAccessGranted";

    /// <summary>An issue attempt was denied by the gate.</summary>
    public const string Denied = "SupportAccessDenied";

    /// <summary>An authorization check (read or write) was allowed.</summary>
    public const string Authorized = "SupportAccessAuthorized";

    /// <summary>An authorization check was denied.</summary>
    public const string AccessDenied = "SupportAccessDeniedCheck";

    /// <summary>A live session was revoked.</summary>
    public const string Revoked = "SupportAccessRevoked";

    /// <summary>A revocation attempt was denied or redundant.</summary>
    public const string RevokeDenied = "SupportAccessRevokeDenied";

    /// <summary>A session reached its expiry and was closed.</summary>
    public const string Expired = "SupportAccessExpiredSession";
}

/// <summary>
/// One secret-free audit event. <see cref="ProblemStatement"/> is the
/// sanitized problem statement for grant events and the sanitized revocation
/// reason for revocation events; it is null for routine authorize checks.
/// </summary>
public sealed record SupportAccessAuditEvent(
    DateTimeOffset OccurredAtUtc,
    string Kind,
    string ReasonCode,
    Guid? TenantId,
    Guid? SessionId,
    Guid? ActorOperatorId,
    Guid? SchoolApproverUserId,
    string? ProblemStatement,
    bool CanEdit,
    DateTimeOffset? ExpiresAtUtc);

/// <summary>Append-only audit sink for support-access events. Implementations must not lose events silently.</summary>
public interface ISupportAccessAuditSink
{
    /// <summary>Appends one event. Throwing fails the calling operation closed.</summary>
    void Append(SupportAccessAuditEvent auditEvent);
}

/// <summary>
/// Thread-safe in-memory audit sink (tests/development default only; see the
/// file header for the production persistence requirement before enablement).
/// </summary>
public sealed class InMemorySupportAccessAuditSink : ISupportAccessAuditSink
{
    private readonly object _gate = new();
    private readonly List<SupportAccessAuditEvent> _events = [];

    /// <inheritdoc />
    public void Append(SupportAccessAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        lock (_gate)
        {
            _events.Add(auditEvent);
        }
    }

    /// <summary>Returns a snapshot copy of the recorded events in append order.</summary>
    public IReadOnlyList<SupportAccessAuditEvent> Snapshot()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }
}
