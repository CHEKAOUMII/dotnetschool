// Wave-9 track 6 (security S2 / P12A-02, P12A-03 support half, O11);
// wave-10 path 5 adds the injected TimeProvider clock overloads, the
// per-tenant bulk revocation (RevokeAllForTenant) and moves DI registration
// to SupportAccessServiceCollectionExtensions.cs, which fails closed
// unless a DurableSupportAccessAuditSink is registered (the wave-9 helper
// silently fell back to the in-memory sink and is gone):
// stateful limited support-access path built on the wave-8 pure gate
// (PlatformSupportSessionGate). This is the service the wave-7/8 reports
// recorded as missing: a platform operator may obtain access to ONE tenant
// only after dual approval (Directeur of that tenant + an independent second
// platform approver), a fresh MFA assertion supplied by the caller's
// verifier, a stated problem, and a bounded window bound to the live
// registry access generation. Access is read-only by default; editing needs
// the separate edit approval (its own dual approval + rollback point) AND a
// live allowing TenantWriteAdmissionDecision. Every issue, authorization,
// revocation and expiry is appended to the ISupportAccessAuditSink.
//
// Hard boundaries (unchanged from wave-8):
//   * DISABLED BY DEFAULT. PlatformSupportSessionOptions.Enabled defaults to
//     false and nothing registers this service; gate-off denies issue and
//     every authorization check.
//   * Isolation priority: operational non-Active, generation mismatch,
//     expiry and revocation all deny regardless of approvals; approvals can
//     never override suspension. Authorization re-evaluates the pure gate
//     against LIVE state/generation on every check (approvals and MFA age
//     out under the same proposed bounds as issue time).
//   * No credential material: the raw token is returned once at issue and
//     only its SHA-256 hash is retained; school sessions are never issued or
//     upgraded here, and the standing registry support database role is not
//     consulted or widened by this service (see the role-narrowing proposal
//     next to this file and the wave-9 agent-6 report).
//   * Delegate approvers remain undefined (open D08 decision) and are denied
//     by the gate rather than guessed; durations are proposed parameters,
//     not approved D08 values. Batch 13 and any production enablement stay
//     closed pending those decisions; this service is unwired in every host.
using System.Security.Cryptography;
using System.Text;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>Lifecycle state of one issued support-access session.</summary>
public enum SupportAccessSessionState
{
    /// <summary>Issued and not yet revoked or expired.</summary>
    Active,

    /// <summary>Explicitly revoked; authorization is denied permanently.</summary>
    Revoked,

    /// <summary>Reached its expiry instant; authorization is denied permanently.</summary>
    Expired,
}

/// <summary>Result of an issue attempt. <see cref="Token"/> is present only on allow and is never stored raw.</summary>
public sealed record SupportAccessIssueResult(
    bool Allowed,
    string ReasonCode,
    Guid? SessionId,
    string? Token,
    Guid TenantId,
    DateTimeOffset ExpiresAtUtc,
    bool CanEdit);

/// <summary>Result of one read or write authorization check.</summary>
public sealed record SupportAccessAuthorization(
    bool Allowed,
    string ReasonCode,
    Guid? SessionId,
    Guid TenantId,
    bool CanEdit,
    bool IsReadOnly);

/// <summary>Result of a revocation attempt.</summary>
public sealed record SupportAccessRevocation(
    bool Revoked,
    bool AlreadyRevoked,
    string ReasonCode,
    Guid? SessionId,
    Guid TenantId);

/// <summary>
/// Result of a per-tenant bulk revocation: how many live sessions were
/// revoked now, how many were closed as already-expired at that instant,
/// and how many were skipped (already revoked before this call). Every
/// revoked/expired session is individually audited.
/// </summary>
public sealed record SupportAccessBulkRevocation(
    Guid TenantId,
    int RevokedCount,
    int ExpiredCount,
    int SkippedCount,
    IReadOnlyList<SupportAccessRevocation> Results);

/// <summary>
/// Secret-free snapshot of a stored session for coordinator review. Carries
/// no token and no token hash.
/// </summary>
public sealed record SupportAccessSessionInfo(
    Guid SessionId,
    Guid TenantId,
    Guid RequesterOperatorId,
    Guid SchoolApproverUserId,
    Guid OpsApproverOperatorId,
    string ProblemStatement,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    long AccessGeneration,
    bool CanEdit,
    SupportAccessSessionState State,
    DateTimeOffset? RevokedAtUtc,
    Guid? RevokedByOperatorId,
    Guid? RevokedBySchoolUserId,
    string? RevocationReason);

/// <summary>
/// Who may revoke a support session: any verified platform operator (a
/// session may be withdrawn by its requester or any other operator), or the
/// Directeur of the session's own tenant. Everyone else is denied.
/// </summary>
public sealed record SupportAccessRevoker(ActorIdentityIsolated Actor)
{
    /// <summary>A platform-operator revoker.</summary>
    public static SupportAccessRevoker FromPlatformOperator(Guid operatorId) =>
        new(ActorIdentityIsolated.FromPlatformOperator(operatorId));

    /// <summary>A school-side revoker (must be the tenant's Directeur; checked at revocation).</summary>
    public static SupportAccessRevoker FromSchool(Guid tenantId, Guid userId, SchoolRole role) =>
        new(ActorIdentityIsolated.FromSchool(tenantId, userId, role));
}

/// <summary>
/// Limited, expiring, revocable support access to a single tenant. Thread-safe;
/// all state changes and their audit appends happen under one lock, and a
/// throwing audit sink aborts the operation before any token is returned.
/// </summary>
public sealed class SupportAccessService
{
    private sealed class SessionRecord
    {
        internal required Guid SessionId { get; init; }
        internal required PlatformSupportSessionRequest Request { get; init; }
        internal required byte[] TokenHash { get; init; }
        internal required bool CanEdit { get; init; }
        internal required string SanitizedProblem { get; init; }
        internal SupportAccessSessionState State { get; set; } = SupportAccessSessionState.Active;
        internal DateTimeOffset? RevokedAtUtc { get; set; }
        internal Guid? RevokedByOperatorId { get; set; }
        internal Guid? RevokedBySchoolUserId { get; set; }
        internal string? RevocationReason { get; set; }
    }

    private readonly PlatformSupportSessionOptions _options;
    private readonly ISupportAccessAuditSink _audit;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, SessionRecord> _sessions = [];

    /// <summary>Creates the service over the system clock.</summary>
    public SupportAccessService(PlatformSupportSessionOptions options, ISupportAccessAuditSink audit)
        : this(options, audit, TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates the service with an injected clock. The clock-driven
    /// overloads (Issue/AuthorizeRead/AuthorizeWrite/Revoke without an
    /// explicit instant) read <see cref="TimeProvider.GetUtcNow"/> from it,
    /// so expiry is testable at an exact injected instant; the explicit-
    /// instant overloads remain for callers that already hold a <c>now</c>.
    /// Both dependencies are required; a missing sink is never silently
    /// tolerated.
    /// </summary>
    public SupportAccessService(
        PlatformSupportSessionOptions options,
        ISupportAccessAuditSink audit,
        TimeProvider clock)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Stable reason: token unknown to this process.</summary>
    public const string UnknownTokenCode = "SupportAccessUnknownToken";

    /// <summary>Stable reason: token missing/malformed or tenant argument empty.</summary>
    public const string InvalidTokenCode = "SupportAccessInvalidToken";

    /// <summary>Stable reason: session was revoked.</summary>
    public const string RevokedCode = "SupportAccessRevoked";

    /// <summary>Stable reason: session reached expiry.</summary>
    public const string ExpiredCode = "SupportAccessExpired";

    /// <summary>Stable reason: token bound to a different tenant.</summary>
    public const string TenantMismatchCode = "SupportAccessTenantMismatch";

    /// <summary>Stable reason: write attempted without a live write-admission decision.</summary>
    public const string MissingWriteAdmissionCode = "SupportAccessMissingWriteAdmission";

    /// <summary>
    /// Issues a session if the pure gate allows the request against the LIVE
    /// operational state and access generation supplied by the caller. The
    /// raw token is returned exactly once; only its hash is retained.
    /// </summary>
    public SupportAccessIssueResult Issue(
        PlatformSupportSessionRequest request,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        PlatformSupportSessionDecision decision = PlatformSupportSessionGate.Evaluate(
            request, liveOperationalState, liveAccessGeneration, now, _options);

        Guid requesterOperatorId = request.RequestingActor.PlatformOperator?.OperatorId ?? Guid.Empty;
        Guid? schoolApproverId = request.Approval is { SchoolApproverUserId: var id } && id != Guid.Empty ? id : null;
        string sanitizedProblem = Sanitize(request.Approval?.ProblemStatement);

        if (!decision.Allowed)
        {
            lock (_gate)
            {
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.Denied, decision.ReasonCode,
                    request.TenantId == Guid.Empty ? null : request.TenantId, null,
                    requesterOperatorId == Guid.Empty ? null : requesterOperatorId,
                    schoolApproverId, sanitizedProblem.Length == 0 ? null : sanitizedProblem,
                    CanEdit: false, decision.ExpiresAtUtc == default ? null : decision.ExpiresAtUtc));
            }

            return new SupportAccessIssueResult(
                false, decision.ReasonCode, null, null, request.TenantId, default, CanEdit: false);
        }

        string token = NewToken();
        var record = new SessionRecord
        {
            SessionId = Guid.NewGuid(),
            Request = request,
            TokenHash = HashToken(token),
            CanEdit = decision.CanEdit,
            SanitizedProblem = sanitizedProblem,
        };

        lock (_gate)
        {
            // Audit first: if the sink throws, no session is stored and the
            // token above is simply discarded without ever being returned.
            _audit.Append(new SupportAccessAuditEvent(
                now, SupportAccessAuditKinds.Granted, decision.ReasonCode,
                request.TenantId, record.SessionId,
                requesterOperatorId, schoolApproverId, sanitizedProblem,
                decision.CanEdit, decision.ExpiresAtUtc));
            _sessions.Add(record.SessionId, record);
        }

        return new SupportAccessIssueResult(
            true, decision.ReasonCode, record.SessionId, token,
            request.TenantId, decision.ExpiresAtUtc, decision.CanEdit);
    }

    /// <summary>Clock-driven issue: same rules as the explicit-instant overload, evaluated at the injected clock's now.</summary>
    public SupportAccessIssueResult Issue(
        PlatformSupportSessionRequest request,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration) =>
        Issue(request, liveOperationalState, liveAccessGeneration, _clock.GetUtcNow());

    /// <summary>Clock-driven read authorization at the injected clock's now.</summary>
    public SupportAccessAuthorization AuthorizeRead(
        string? token,
        Guid tenantId,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration) =>
        AuthorizeRead(token, tenantId, liveOperationalState, liveAccessGeneration, _clock.GetUtcNow());

    /// <summary>Clock-driven write authorization at the injected clock's now.</summary>
    public SupportAccessAuthorization AuthorizeWrite(
        string? token,
        Guid tenantId,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration,
        TenantWriteAdmissionDecision? admission) =>
        AuthorizeWrite(token, tenantId, liveOperationalState, liveAccessGeneration, _clock.GetUtcNow(), admission);

    /// <summary>Clock-driven revocation at the injected clock's now.</summary>
    public SupportAccessRevocation Revoke(
        Guid sessionId,
        SupportAccessRevoker revoker,
        string? reason) =>
        Revoke(sessionId, revoker, reason, _clock.GetUtcNow());

    /// <summary>Authorizes one read against a presented token, re-evaluating the gate live.</summary>
    public SupportAccessAuthorization AuthorizeRead(
        string? token,
        Guid tenantId,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration,
        DateTimeOffset nowUtc) =>
        Authorize(token, tenantId, liveOperationalState, liveAccessGeneration, nowUtc, isWrite: false, admission: null);

    /// <summary>
    /// Authorizes one write: the session must be live, tenant-bound and
    /// edit-approved AND the caller-supplied live write admission must allow
    /// the mutation (both layers, never either/or).
    /// </summary>
    public SupportAccessAuthorization AuthorizeWrite(
        string? token,
        Guid tenantId,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration,
        DateTimeOffset nowUtc,
        TenantWriteAdmissionDecision? admission) =>
        Authorize(token, tenantId, liveOperationalState, liveAccessGeneration, nowUtc, isWrite: true, admission);

    private SupportAccessAuthorization Authorize(
        string? token,
        Guid tenantId,
        TenantOperationalState liveOperationalState,
        long liveAccessGeneration,
        DateTimeOffset nowUtc,
        bool isWrite,
        TenantWriteAdmissionDecision? admission)
    {
        DateTimeOffset now = nowUtc.ToUniversalTime();
        bool CanEditOf(SessionRecord? record) => record is { State: SupportAccessSessionState.Active } && record.CanEdit;

        SupportAccessAuthorization Deny(string reason, Guid? sessionId, SessionRecord? record)
        {
            lock (_gate)
            {
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.AccessDenied, reason,
                    tenantId == Guid.Empty ? record?.Request.TenantId : tenantId, sessionId,
                    record is null ? null : record.Request.RequestingActor.PlatformOperator?.OperatorId,
                    record?.Request.Approval?.SchoolApproverUserId,
                    null, CanEdit: CanEditOf(record), record?.Request.ExpiresAtUtc.ToUniversalTime()));
            }

            return new SupportAccessAuthorization(
                false, reason, sessionId, tenantId, CanEdit: false, IsReadOnly: true);
        }

        if (tenantId == Guid.Empty || string.IsNullOrWhiteSpace(token))
        {
            return Deny(InvalidTokenCode, null, null);
        }

        byte[] presentedHash = HashToken(token.Trim());
        SessionRecord? record;
        lock (_gate)
        {
            record = _sessions.Values.FirstOrDefault(candidate =>
                CryptographicOperations.FixedTimeEquals(candidate.TokenHash, presentedHash));
        }

        if (record is null)
        {
            return Deny(UnknownTokenCode, null, null);
        }

        lock (_gate)
        {
            if (record.State == SupportAccessSessionState.Revoked)
            {
                // Audited inside Deny below via the lock-reentrant path: append
                // here directly to keep one consistent ordering under the lock.
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.AccessDenied, RevokedCode,
                    tenantId, record.SessionId,
                    record.Request.RequestingActor.PlatformOperator?.OperatorId,
                    record.Request.Approval?.SchoolApproverUserId,
                    null, CanEdit: false, record.Request.ExpiresAtUtc.ToUniversalTime()));
                return new SupportAccessAuthorization(
                    false, RevokedCode, record.SessionId, tenantId, CanEdit: false, IsReadOnly: true);
            }

            if (record.State == SupportAccessSessionState.Expired || now >= record.Request.ExpiresAtUtc.ToUniversalTime())
            {
                if (record.State == SupportAccessSessionState.Active)
                {
                    record.State = SupportAccessSessionState.Expired;
                    _audit.Append(new SupportAccessAuditEvent(
                        now, SupportAccessAuditKinds.Expired, ExpiredCode,
                        record.Request.TenantId, record.SessionId,
                        record.Request.RequestingActor.PlatformOperator?.OperatorId,
                        record.Request.Approval?.SchoolApproverUserId,
                        null, record.CanEdit, record.Request.ExpiresAtUtc.ToUniversalTime()));
                }

                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.AccessDenied, ExpiredCode,
                    tenantId, record.SessionId,
                    record.Request.RequestingActor.PlatformOperator?.OperatorId,
                    record.Request.Approval?.SchoolApproverUserId,
                    null, CanEdit: false, record.Request.ExpiresAtUtc.ToUniversalTime()));
                return new SupportAccessAuthorization(
                    false, ExpiredCode, record.SessionId, tenantId, CanEdit: false, IsReadOnly: true);
            }

            if (record.Request.TenantId != tenantId)
            {
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.AccessDenied, TenantMismatchCode,
                    tenantId, record.SessionId,
                    record.Request.RequestingActor.PlatformOperator?.OperatorId,
                    record.Request.Approval?.SchoolApproverUserId,
                    null, CanEdit: false, record.Request.ExpiresAtUtc.ToUniversalTime()));
                return new SupportAccessAuthorization(
                    false, TenantMismatchCode, record.SessionId, tenantId, CanEdit: false, IsReadOnly: true);
            }

            PlatformSupportSessionDecision gate = PlatformSupportSessionGate.Evaluate(
                record.Request, liveOperationalState, liveAccessGeneration, now, _options);
            if (!gate.Allowed)
            {
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.AccessDenied, gate.ReasonCode,
                    tenantId, record.SessionId,
                    record.Request.RequestingActor.PlatformOperator?.OperatorId,
                    record.Request.Approval?.SchoolApproverUserId,
                    null, CanEdit: false, record.Request.ExpiresAtUtc.ToUniversalTime()));
                return new SupportAccessAuthorization(
                    false, gate.ReasonCode, record.SessionId, tenantId, CanEdit: false, IsReadOnly: true);
            }

            if (isWrite)
            {
                if (admission is null)
                {
                    _audit.Append(new SupportAccessAuditEvent(
                        now, SupportAccessAuditKinds.AccessDenied, MissingWriteAdmissionCode,
                        tenantId, record.SessionId,
                        record.Request.RequestingActor.PlatformOperator?.OperatorId,
                        record.Request.Approval?.SchoolApproverUserId,
                        null, gate.CanEdit, gate.ExpiresAtUtc));
                    return new SupportAccessAuthorization(
                        false, MissingWriteAdmissionCode, record.SessionId, tenantId,
                        CanEdit: false, IsReadOnly: true);
                }

                TenantWriteAdmissionDecision composed =
                    TenantWriteAdmission.DecideSupportWrite(gate, admission, tenantId, now);
                if (!composed.Allowed)
                {
                    _audit.Append(new SupportAccessAuditEvent(
                        now, SupportAccessAuditKinds.AccessDenied, composed.ReasonCode,
                        tenantId, record.SessionId,
                        record.Request.RequestingActor.PlatformOperator?.OperatorId,
                        record.Request.Approval?.SchoolApproverUserId,
                        null, gate.CanEdit, gate.ExpiresAtUtc));
                    return new SupportAccessAuthorization(
                        false, composed.ReasonCode, record.SessionId, tenantId,
                        CanEdit: false, IsReadOnly: !gate.CanEdit);
                }
            }

            _audit.Append(new SupportAccessAuditEvent(
                now, SupportAccessAuditKinds.Authorized, gate.ReasonCode,
                tenantId, record.SessionId,
                record.Request.RequestingActor.PlatformOperator?.OperatorId,
                record.Request.Approval?.SchoolApproverUserId,
                null, gate.CanEdit, gate.ExpiresAtUtc));
            return new SupportAccessAuthorization(
                true, gate.ReasonCode, record.SessionId, tenantId,
                CanEdit: gate.CanEdit, IsReadOnly: !gate.CanEdit);
        }
    }

    /// <summary>
    /// Revokes a session immediately and permanently. Allowed revokers: any
    /// verified platform operator, or the Directeur of the session's tenant;
    /// a non-empty sanitized reason is mandatory. Revoking an already-revoked
    /// session is redundant (the original revocation is preserved) and
    /// revoking at/after expiry closes the session as expired instead.
    /// </summary>
    public SupportAccessRevocation Revoke(
        Guid sessionId,
        SupportAccessRevoker revoker,
        string? reason,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(revoker);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        string sanitizedReason = Sanitize(reason);

        lock (_gate)
        {
            return RevokeLocked(sessionId, revoker, sanitizedReason, now);
        }
    }

    /// <summary>Clock-driven per-tenant bulk revocation at the injected clock's now.</summary>
    public SupportAccessBulkRevocation RevokeAllForTenant(
        Guid tenantId,
        SupportAccessRevoker revoker,
        string? reason) =>
        RevokeAllForTenant(tenantId, revoker, reason, _clock.GetUtcNow());

    /// <summary>
    /// Revokes every session of ONE tenant immediately (wave-10 O11 bulk
    /// revocation): each live session is revoked through the same per-session
    /// rules and individually audited (<see cref="SupportAccessAuditKinds.Revoked"/>);
    /// sessions already at/past expiry are closed as expired (audited once),
    /// already-revoked sessions are skipped without overwriting the first
    /// revocation, and unauthorized revokers are denied per session (each
    /// denial audited). Sessions of other tenants are never touched.
    /// </summary>
    public SupportAccessBulkRevocation RevokeAllForTenant(
        Guid tenantId,
        SupportAccessRevoker revoker,
        string? reason,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(revoker);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        string sanitizedReason = Sanitize(reason);

        lock (_gate)
        {
            if (tenantId == Guid.Empty)
            {
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.RevokeDenied, "SupportAccessInvalidTenant",
                    null, null, RevokerOperatorId(revoker), RevokerSchoolUserId(revoker),
                    sanitizedReason.Length == 0 ? null : sanitizedReason,
                    CanEdit: false, ExpiresAtUtc: null));
                return new SupportAccessBulkRevocation(
                    Guid.Empty, 0, 0, 0, []);
            }

            Guid[] sessionIds = _sessions.Values
                .Where(record => record.Request.TenantId == tenantId)
                .OrderBy(record => record.Request.IssuedAtUtc)
                .ThenBy(record => record.SessionId)
                .Select(record => record.SessionId)
                .ToArray();
            SupportAccessRevocation[] results = sessionIds
                .Select(id => RevokeLocked(id, revoker, sanitizedReason, now))
                .ToArray();
            int revoked = results.Count(result => result.Revoked);
            int expired = results.Count(result => !result.Revoked && result.ReasonCode == ExpiredCode);
            return new SupportAccessBulkRevocation(
                tenantId, revoked, expired, results.Length - revoked - expired, results);
        }
    }

    // Caller must hold _gate. Former Revoke body, unchanged apart from the
    // extracted lock: state first, audit append second is intentional for
    // revocation (a failed append propagates but the revocation stands);
    // see the wave-10 report for the residual audit gap when the database
    // is unreachable at the revocation instant.
    private SupportAccessRevocation RevokeLocked(
        Guid sessionId,
        SupportAccessRevoker revoker,
        string sanitizedReason,
        DateTimeOffset now)
    {
        SupportAccessRevocation DenyRevoke(string code, SessionRecord? record)
            {
                _audit.Append(new SupportAccessAuditEvent(
                    now, SupportAccessAuditKinds.RevokeDenied, code,
                    record?.Request.TenantId, sessionId == Guid.Empty ? null : sessionId,
                    RevokerOperatorId(revoker), RevokerSchoolUserId(revoker),
                    sanitizedReason.Length == 0 ? null : sanitizedReason,
                    record?.CanEdit ?? false, record?.Request.ExpiresAtUtc.ToUniversalTime()));
                return new SupportAccessRevocation(
                    false, record?.State == SupportAccessSessionState.Revoked, code,
                    sessionId, record?.Request.TenantId ?? Guid.Empty);
            }

            if (sessionId == Guid.Empty || !_sessions.TryGetValue(sessionId, out SessionRecord? record))
            {
                return DenyRevoke("SupportAccessUnknownSession", null);
            }

            if (sanitizedReason.Length == 0)
            {
                return DenyRevoke("SupportAccessMissingRevocationReason", record);
            }

            if (!IsAuthorizedRevoker(revoker, record))
            {
                return DenyRevoke("SupportAccessRevokerNotAuthorized", record);
            }

            if (record.State == SupportAccessSessionState.Revoked)
            {
                return DenyRevoke("SupportAccessAlreadyRevoked", record);
            }

            if (record.State == SupportAccessSessionState.Expired
                || now >= record.Request.ExpiresAtUtc.ToUniversalTime())
            {
                if (record.State == SupportAccessSessionState.Active)
                {
                    record.State = SupportAccessSessionState.Expired;
                    _audit.Append(new SupportAccessAuditEvent(
                        now, SupportAccessAuditKinds.Expired, ExpiredCode,
                        record.Request.TenantId, record.SessionId,
                        RevokerOperatorId(revoker), RevokerSchoolUserId(revoker),
                        sanitizedReason, record.CanEdit, record.Request.ExpiresAtUtc.ToUniversalTime()));
                }

                return new SupportAccessRevocation(
                    false, false, ExpiredCode, record.SessionId, record.Request.TenantId);
            }

            record.State = SupportAccessSessionState.Revoked;
            record.RevokedAtUtc = now;
            record.RevokedByOperatorId = RevokerOperatorId(revoker);
            record.RevokedBySchoolUserId = RevokerSchoolUserId(revoker);
            record.RevocationReason = sanitizedReason;
            _audit.Append(new SupportAccessAuditEvent(
                now, SupportAccessAuditKinds.Revoked, RevokedCode,
                record.Request.TenantId, record.SessionId,
                RevokerOperatorId(revoker), RevokerSchoolUserId(revoker),
                sanitizedReason, record.CanEdit, record.Request.ExpiresAtUtc.ToUniversalTime()));
        return new SupportAccessRevocation(
            true, false, RevokedCode, record.SessionId, record.Request.TenantId);
    }

    /// <summary>Returns the secret-free snapshot of one session, or null if unknown.</summary>
    public SupportAccessSessionInfo? GetSession(Guid sessionId)
    {
        lock (_gate)
        {
            return _sessions.TryGetValue(sessionId, out SessionRecord? record) ? Info(record) : null;
        }
    }

    /// <summary>Returns secret-free snapshots of every session of one tenant (active, revoked and expired).</summary>
    public IReadOnlyList<SupportAccessSessionInfo> ListSessionsForTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            return [];
        }

        lock (_gate)
        {
            return _sessions.Values
                .Where(record => record.Request.TenantId == tenantId)
                .OrderBy(record => record.Request.IssuedAtUtc)
                .ThenBy(record => record.SessionId)
                .Select(Info)
                .ToArray();
        }
    }

    private static SupportAccessSessionInfo Info(SessionRecord record) => new(
        record.SessionId,
        record.Request.TenantId,
        record.Request.RequestingActor.PlatformOperator?.OperatorId ?? Guid.Empty,
        record.Request.Approval?.SchoolApproverUserId ?? Guid.Empty,
        record.Request.Approval?.OpsApproverOperatorId ?? Guid.Empty,
        record.SanitizedProblem,
        record.Request.IssuedAtUtc.ToUniversalTime(),
        record.Request.ExpiresAtUtc.ToUniversalTime(),
        record.Request.AccessGeneration,
        record.CanEdit,
        record.State,
        record.RevokedAtUtc,
        record.RevokedByOperatorId,
        record.RevokedBySchoolUserId,
        record.RevocationReason);

    private static bool IsAuthorizedRevoker(SupportAccessRevoker revoker, SessionRecord record)
    {
        ActorIdentityIsolated actor = revoker.Actor;
        if (actor.Kind == ActorKind.PlatformOperator)
        {
            return actor.PlatformOperator is not null
                && actor.School is null
                && actor.PlatformOperator.OperatorId != Guid.Empty;
        }

        return actor.Kind == ActorKind.School
            && actor.School is not null
            && actor.PlatformOperator is null
            && Enum.IsDefined(actor.School.Role)
            && actor.School.Role == SchoolRole.Directeur
            && actor.School.TenantId == record.Request.TenantId
            && actor.School.UserId != Guid.Empty;
    }

    private static Guid? RevokerOperatorId(SupportAccessRevoker revoker) =>
        revoker.Actor.Kind == ActorKind.PlatformOperator
            && revoker.Actor.PlatformOperator is { OperatorId: var id } && id != Guid.Empty
            ? id
            : null;

    private static Guid? RevokerSchoolUserId(SupportAccessRevoker revoker) =>
        revoker.Actor.Kind == ActorKind.School
            && revoker.Actor.School is { UserId: var id } && id != Guid.Empty
            ? id
            : null;

    private static string NewToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    private static byte[] HashToken(string token) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>Trims, strips control characters and caps free text at 256 characters.</summary>
    internal static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        char[] kept = value.Trim().Where(c => !char.IsControl(c)).ToArray();
        string text = new string(kept).Trim();
        return text.Length <= 256 ? text : text[..256];
    }
}

// DI registration lives in SupportAccessServiceCollectionExtensions.cs
// (wave-10: fail-closed without a durable sink; see that file's header).
