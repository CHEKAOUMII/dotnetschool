// Wave-10 path 5 (support durable audit): the permanent append-only audit
// sink the wave-9 support-access service was waiting for. Rows land in the
// existing registry.audit_events table through the INSERT-only audit
// appender role (RegistrySchema.GrantAsync grants that role INSERT and no
// SELECT/UPDATE/DELETE; the table's append-only triggers raise 42501 on
// UPDATE/DELETE/TRUNCATE for every role). This file adds no new table and
// changes no schema: registry schema changes are coordinator-owned.
//
// Tamper evidence and its documented limits (read before enabling):
//   * Each row embeds a per-row SHA-256 fingerprint (SupportAccessAuditFingerprint)
//     over the row's own fields inside the reason column. Editing a stored
//     field without recomputing that fingerprint is detectable by recomputing
//     it from the row. The fingerprint is NOT a prev-linked hash chain:
//     registry.audit_events has no sequence/primary-key column and the
//     appender role cannot SELECT the previous row, so a true chain needs a
//     coordinator schema decision (a dedicated ledger-shaped table like
//     registry.subscription_ledger). The table owner can also disable/drop
//     the append-only triggers; append-only here means INSERT-only privilege
//     plus triggers, not WORM storage. Both gaps are recorded, not hidden.
//   * Occurred/expiry instants are truncated to PostgreSQL timestamptz
//     (microsecond) precision before fingerprinting so a row read back from
//     the database recomputes the same fingerprint.
//   * This sink makes the AUDIT durable; support sessions themselves remain
//     process-local in SupportAccessService (a restart loses them and every
//     token must be re-issued under a fresh dual approval - fail-closed).
//
// Failure policy: Append throws on any database failure (PostgresException
// propagates unwrapped). Callers fail closed: SupportAccessService discards
// the token when the Granted append fails. Nothing is queued, buffered or
// silently dropped here.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>
/// Marker that a sink persists its rows (as opposed to the development-only
/// in-memory sink). The registration helper in
/// <see cref="SupportAccessServiceCollectionExtensions"/> refuses to compose
/// the support-access service over a non-durable sink.
/// </summary>
public interface IDurableSupportAccessAuditSink : ISupportAccessAuditSink;

/// <summary>
/// Per-row fingerprint for support-access audit rows. The fingerprint covers
/// the row fields plus the session id / edit flag / expiry / free-text detail
/// carried in the reason column, so a verifier can recompute it from a stored
/// row (see <see cref="TryParseReason"/>) and detect field edits that did not
/// recompute the fingerprint. It is deliberately not a prev-linked chain;
/// see the file header for the documented gap.
/// </summary>
public static class SupportAccessAuditFingerprint
{
    /// <summary>Truncates to PostgreSQL timestamptz (microsecond) precision.</summary>
    public static DateTimeOffset ToPostgresPrecision(DateTimeOffset value)
    {
        long ticks = value.ToUniversalTime().Ticks;
        return new DateTimeOffset(ticks - (ticks % 10), TimeSpan.Zero);
    }

    /// <summary>
    /// Computes the lowercase hex SHA-256 fingerprint over the canonical
    /// field tuple. Timestamps are normalized to microsecond precision and
    /// UTC 'o' format before hashing, matching what is stored.
    /// </summary>
    public static string Compute(
        Guid operationId,
        Guid tenantId,
        string actor,
        string action,
        string outcome,
        string errorCode,
        DateTimeOffset occurredAtUtc,
        Guid? sessionId,
        bool canEdit,
        DateTimeOffset? expiresAtUtc,
        string detail)
    {
        string canonical = string.Join(
            "|",
            operationId.ToString("D"),
            tenantId.ToString("D"),
            actor,
            action,
            outcome,
            errorCode,
            FormatInstant(occurredAtUtc),
            sessionId?.ToString("D") ?? "-",
            canEdit ? "true" : "false",
            expiresAtUtc is { } expiry ? FormatInstant(expiry) : "-",
            detail);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    /// <summary>
    /// Parses the reason-column payload written by
    /// <see cref="DurableSupportAccessAuditSink"/>:
    /// <c>fp=&lt;hex&gt;;session=&lt;guid|-&gt;;canEdit=&lt;true|false&gt;;expires=&lt;'o' instant|-&gt;;detail=&lt;text&gt;</c>.
    /// The detail is the remainder of the string (it may itself contain ';').
    /// Returns false on any malformed segment; nothing is echoed.
    /// </summary>
    public static bool TryParseReason(
        string? reason,
        out string fingerprint,
        out Guid? sessionId,
        out bool canEdit,
        out DateTimeOffset? expiresAtUtc,
        out string detail)
    {
        fingerprint = string.Empty;
        sessionId = null;
        canEdit = false;
        expiresAtUtc = null;
        detail = string.Empty;
        if (string.IsNullOrEmpty(reason))
        {
            return false;
        }

        const string fpPrefix = "fp=";
        const string sessionSegment = ";session=";
        const string canEditSegment = ";canEdit=";
        const string expiresSegment = ";expires=";
        const string detailSegment = ";detail=";

        if (!reason.StartsWith(fpPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        int sessionAt = reason.IndexOf(sessionSegment, StringComparison.Ordinal);
        if (sessionAt < 0)
        {
            return false;
        }

        fingerprint = reason[fpPrefix.Length..sessionAt];
        if (fingerprint.Length != 64
            || !fingerprint.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            return false;
        }

        int canEditAt = reason.IndexOf(canEditSegment, sessionAt, StringComparison.Ordinal);
        if (canEditAt < 0)
        {
            return false;
        }

        string sessionText = reason[(sessionAt + sessionSegment.Length)..canEditAt];
        if (sessionText == "-")
        {
            sessionId = null;
        }
        else if (Guid.TryParseExact(sessionText, "D", out Guid parsedSession))
        {
            sessionId = parsedSession;
        }
        else
        {
            return false;
        }

        int expiresAt = reason.IndexOf(expiresSegment, canEditAt, StringComparison.Ordinal);
        if (expiresAt < 0)
        {
            return false;
        }

        string canEditText = reason[(canEditAt + canEditSegment.Length)..expiresAt];
        if (canEditText is not ("true" or "false"))
        {
            return false;
        }

        canEdit = canEditText == "true";

        int detailAt = reason.IndexOf(detailSegment, expiresAt, StringComparison.Ordinal);
        if (detailAt < 0)
        {
            return false;
        }

        string expiresText = reason[(expiresAt + expiresSegment.Length)..detailAt];
        if (expiresText != "-")
        {
            if (!DateTimeOffset.TryParseExact(
                    expiresText, "o", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset parsedExpiry))
            {
                return false;
            }

            expiresAtUtc = parsedExpiry;
        }

        detail = reason[(detailAt + detailSegment.Length)..];
        return true;
    }

    /// <summary>
    /// Recomputes the fingerprint from stored row fields and compares it in
    /// fixed time with the fingerprint embedded in <paramref name="reason"/>.
    /// </summary>
    public static bool Verify(
        Guid operationId,
        Guid tenantId,
        string actor,
        string action,
        string outcome,
        string errorCode,
        DateTimeOffset occurredAtUtc,
        string? reason)
    {
        if (!TryParseReason(reason, out string fingerprint, out Guid? sessionId,
                out bool canEdit, out DateTimeOffset? expiresAtUtc, out string detail))
        {
            return false;
        }

        string recomputed = Compute(
            operationId, tenantId, actor, action, outcome, errorCode,
            occurredAtUtc, sessionId, canEdit, expiresAtUtc, detail);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(recomputed), Encoding.ASCII.GetBytes(fingerprint));
    }

    internal static string FormatInstant(DateTimeOffset value) =>
        ToPostgresPrecision(value).ToString("o", CultureInfo.InvariantCulture);
}

/// <summary>
/// Durable append-only sink over <c>registry.audit_events</c>. The data
/// source's login must hold INSERT on that table (the audit-appender role);
/// it is never asked to read, update or delete. Append is synchronous
/// because <see cref="ISupportAccessAuditSink"/> is synchronous; Npgsql's
/// synchronous APIs are used directly (no sync-over-async). Any failure
/// throws and the calling support operation fails closed.
/// </summary>
public sealed class DurableSupportAccessAuditSink : IDurableSupportAccessAuditSink, IDisposable
{
    private readonly NpgsqlDataSource _registry;
    private readonly bool _ownsSource;
    private bool _disposed;

    /// <summary>Caller-owned data source (disposed by the caller, never here).</summary>
    public DurableSupportAccessAuditSink(NpgsqlDataSource registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>Owns a data source built from the supplied connection string.</summary>
    public DurableSupportAccessAuditSink(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _registry = NpgsqlDataSource.Create(connectionString);
        _ownsSource = true;
    }

    /// <inheritdoc />
    public void Append(SupportAccessAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(auditEvent.Kind) || auditEvent.Kind.Trim().Length > 128)
        {
            throw new ArgumentException("Support audit kind is missing or too long.", nameof(auditEvent));
        }

        if (string.IsNullOrWhiteSpace(auditEvent.ReasonCode) || auditEvent.ReasonCode.Trim().Length > 64)
        {
            throw new ArgumentException("Support audit reason code is missing or too long.", nameof(auditEvent));
        }

        string actor = BuildActor(auditEvent);
        string action = auditEvent.Kind.Trim();
        string outcome = OutcomeFor(action);
        string errorCode = auditEvent.ReasonCode.Trim();
        string detail = SanitizeDetail(auditEvent.ProblemStatement);
        Guid operationId = Guid.NewGuid();
        Guid tenantId = auditEvent.TenantId ?? Guid.Empty;
        DateTimeOffset occurredAt = SupportAccessAuditFingerprint.ToPostgresPrecision(auditEvent.OccurredAtUtc);
        DateTimeOffset? expiresAt = auditEvent.ExpiresAtUtc is { } expiry
            ? SupportAccessAuditFingerprint.ToPostgresPrecision(expiry)
            : null;

        string fingerprint = SupportAccessAuditFingerprint.Compute(
            operationId, tenantId, actor, action, outcome, errorCode,
            occurredAt, auditEvent.SessionId, auditEvent.CanEdit, expiresAt, detail);
        string reason = string.Concat(
            "fp=", fingerprint,
            ";session=", auditEvent.SessionId?.ToString("D") ?? "-",
            ";canEdit=", auditEvent.CanEdit ? "true" : "false",
            ";expires=", expiresAt is { } exp
                ? SupportAccessAuditFingerprint.FormatInstant(exp)
                : "-",
            ";detail=", detail);

        using NpgsqlConnection connection = _registry.OpenConnection();
        using var command = new NpgsqlCommand(
            """
            INSERT INTO registry.audit_events
                (operation_id, tenant_id, actor, action, reason, outcome, error_code, occurred_at_utc)
            VALUES (@operation_id, @tenant_id, @actor, @action, @reason, @outcome, @error_code, @occurred_at_utc)
            """,
            connection);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = actor });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = action });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = reason });
        command.Parameters.Add(new NpgsqlParameter("outcome", NpgsqlDbType.Text) { Value = outcome });
        command.Parameters.Add(new NpgsqlParameter("error_code", NpgsqlDbType.Text) { Value = errorCode });
        command.Parameters.Add(new NpgsqlParameter("occurred_at_utc", NpgsqlDbType.TimestampTz) { Value = occurredAt });
        command.ExecuteNonQuery();
    }

    /// <summary>Disposes the data source only when this sink built it.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsSource)
        {
            _registry.Dispose();
        }
    }

    internal static string BuildActor(SupportAccessAuditEvent auditEvent)
    {
        var parts = new List<string>(capacity: 2);
        if (auditEvent.ActorOperatorId is { } operatorId && operatorId != Guid.Empty)
        {
            parts.Add("platform-operator:" + operatorId.ToString("D"));
        }

        if (auditEvent.SchoolApproverUserId is { } schoolUserId && schoolUserId != Guid.Empty)
        {
            parts.Add("school-approver:" + schoolUserId.ToString("D"));
        }

        return parts.Count == 0 ? "unauthenticated" : string.Join(";", parts);
    }

    internal static string OutcomeFor(string action) => action switch
    {
        SupportAccessAuditKinds.Granted => "Granted",
        SupportAccessAuditKinds.Authorized => "Authorized",
        SupportAccessAuditKinds.Revoked => "Revoked",
        SupportAccessAuditKinds.Expired => "Expired",
        SupportAccessAuditKinds.Denied => "Denied",
        SupportAccessAuditKinds.AccessDenied => "Denied",
        SupportAccessAuditKinds.RevokeDenied => "Denied",
        _ => action.Length <= 64
            ? action
            : throw new ArgumentException("Support audit outcome is too long.", nameof(action)),
    };

    private static string SanitizeDetail(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        char[] kept = value.Trim().Where(c => !char.IsControl(c)).ToArray();
        string text = new string(kept).Trim();
        // Keep the whole reason column bounded while leaving room for the
        // fingerprint payload segments (~140 chars) plus the detail.
        return text.Length <= 400 ? text : text[..400];
    }
}
