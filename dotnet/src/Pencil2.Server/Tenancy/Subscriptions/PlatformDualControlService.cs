// Wave-9 platform dual control (feature 15 completion, separation of
// duties): a commercial subscription mutation may no longer be created and
// executed by one operator alone. A live-MFA-session operator REQUESTS the
// mutation (pending only, nothing executes, payload frozen server-side);
// a DIFFERENT live-MFA-session operator APPROVES it, and only that approval
// executes it through PlatformAdminService (whose own atomic audit row then
// names the approver as actor). Self-approval, expired requests, payload
// substitution under a reused operation id, unknown operations and any
// caller without a live per-operator MFA session are denied and audited.
// This service is the only mutation path the panel endpoints map; the
// direct PlatformPanelService mutations remain composition-internal and
// must not be mapped (coordinator note in the wave-9 agent-5 report).
// Pending requests live in an in-memory store (same restart semantics as
// MFA sessions: a restart loses pendings, which then fail closed as
// not-found — never silently executed). A persistent coordinator-owned
// IPlatformDualControlStore remains future integration. The pending
// lifetime is a proposed operational parameter pending a human/D08
// decision; it decides no subscription contract value — every contract
// date stays an explicit request payload.
// Wave-10 fresh-assertion binding (additive): when a per-operator MFA
// provider is composed, approval additionally requires a CURRENT and
// FRESH provider assertion bound to the approving (second, distinct)
// operator — minted moments earlier by IPlatformOperatorMfaProvider and
// invalidated the instant that operator's factor is revoked/re-enrolled.
// When no provider is composed the wave-9 session-only path is unchanged
// (backward compatibility); the coordinator-facing factory in
// PlatformAdminMfaBindingExtensions refuses to build a provider-less
// service, so production composition cannot silently fall back.
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>Dual-control bounds. Disabled-by-default behaviour comes from the panel/MFA gates, not from here.</summary>
public sealed class PlatformDualControlOptions
{
    /// <summary>
    /// Proposed maximum pending-request lifetime (30 minutes). Operational
    /// parameter only — not an approved value and not a contract term.
    /// </summary>
    public TimeSpan PendingLifetime { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>The commercial mutation a dual-control request freezes.</summary>
public enum PlatformDualControlAction
{
    Renew,
    Extend,
    Suspend,
}

/// <summary>Lifecycle of one dual-control request.</summary>
public enum PlatformDualControlStatus
{
    Pending,
    Executing,
    Executed,
    Rejected,
    Expired,
    ExecutionFailed,
}

/// <summary>
/// Thrown when a dual-control step is denied. Carries only a stable reason
/// code; no tenant, operator or payload detail.
/// </summary>
public sealed class PlatformDualControlDeniedException : UnauthorizedAccessException
{
    public const string DisabledCode = "DualControlDisabled";
    public const string NoSessionCode = "DualControlNoSession";
    public const string SelfApprovalCode = "DualControlSelfApproval";
    public const string NotFoundCode = "DualControlNotFound";
    public const string ExpiredCode = "DualControlExpired";
    public const string NotPendingCode = "DualControlNotPending";
    public const string TenantMismatchCode = "DualControlTenantMismatch";
    public const string PayloadConflictCode = "DualControlPayloadConflict";
    public const string InvalidRequestCode = "DualControlInvalidRequest";

    // Wave-10 fresh MFA assertion denials (provider-composed services only).
    public const string AssertionRequiredCode = "DualControlMfaAssertionRequired";
    public const string AssertionOperatorMismatchCode = "DualControlMfaAssertionOperatorMismatch";
    public const string AssertionNotCurrentCode = "DualControlMfaAssertionNotCurrent";
    public const string AssertionStaleCode = "DualControlMfaAssertionStale";
    public const string AssertionVerificationFailedCode = "DualControlMfaVerificationFailed";

    public PlatformDualControlDeniedException(string reasonCode, string operation)
        : base($"Platform dual-control operation '{operation}' denied ({reasonCode}).")
    {
        ReasonCode = reasonCode;
        Operation = operation;
    }

    public string ReasonCode { get; }

    public string Operation { get; }
}

/// <summary>
/// Immutable snapshot of one dual-control request. Payload fields are null
/// for Suspend. No secrets are carried.
/// </summary>
public sealed record PlatformDualControlRequestView(
    Guid OperationId,
    Guid TenantId,
    PlatformDualControlAction Action,
    PlatformDualControlStatus Status,
    Guid RequesterOperatorId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    string Reason);

/// <summary>
/// Coordinator-owned pending-request store seam. The in-memory
/// implementation below is the composition/test default; a persistent
/// implementation must preserve the same single-winner transition rules.
/// </summary>
public interface IPlatformDualControlStore
{
    bool TryCreate(PlatformDualControlPending pending);

    bool TryGet(Guid operationId, out PlatformDualControlPending? pending);

    bool TryRemove(Guid operationId);
}

/// <summary>One mutable pending request plus its single-winner transition gate.</summary>
public sealed class PlatformDualControlPending
{
    internal PlatformDualControlPending(
        Guid operationId,
        Guid tenantId,
        PlatformDualControlAction action,
        Guid requesterOperatorId,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        DateTimeOffset? periodStartUtc,
        DateTimeOffset? periodEndUtc,
        DateTimeOffset? graceEndUtc,
        DateTimeOffset? retentionEndUtc,
        string reason,
        string payloadFingerprintHex)
    {
        OperationId = operationId;
        TenantId = tenantId;
        Action = action;
        RequesterOperatorId = requesterOperatorId;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        PeriodStartUtc = periodStartUtc;
        PeriodEndUtc = periodEndUtc;
        GraceEndUtc = graceEndUtc;
        RetentionEndUtc = retentionEndUtc;
        Reason = reason;
        PayloadFingerprintHex = payloadFingerprintHex;
        Status = PlatformDualControlStatus.Pending;
    }

    internal object Gate { get; } = new();

    public Guid OperationId { get; }

    public Guid TenantId { get; }

    public PlatformDualControlAction Action { get; }

    public Guid RequesterOperatorId { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public DateTimeOffset? PeriodStartUtc { get; }

    public DateTimeOffset? PeriodEndUtc { get; }

    public DateTimeOffset? GraceEndUtc { get; }

    public DateTimeOffset? RetentionEndUtc { get; }

    public string Reason { get; }

    internal string PayloadFingerprintHex { get; }

    /// <summary>Current lifecycle status (read under the transition gate by the service).</summary>
    public PlatformDualControlStatus Status { get; internal set; }

    internal PlatformSubscriptionMutationResult? Result { get; set; }

    internal PlatformDualControlRequestView ToView()
    {
        lock (Gate)
        {
            return new PlatformDualControlRequestView(
                OperationId, TenantId, Action, Status, RequesterOperatorId,
                CreatedAtUtc, ExpiresAtUtc, PeriodStartUtc, PeriodEndUtc,
                GraceEndUtc, RetentionEndUtc, Reason);
        }
    }
}

/// <summary>In-memory pending store. Restart loses pendings (fail-closed not-found, never executed).</summary>
public sealed class InMemoryPlatformDualControlStore : IPlatformDualControlStore
{
    private readonly ConcurrentDictionary<Guid, PlatformDualControlPending> _pending = new();

    public bool TryCreate(PlatformDualControlPending pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return _pending.TryAdd(pending.OperationId, pending);
    }

    public bool TryGet(Guid operationId, out PlatformDualControlPending? pending) =>
        _pending.TryGetValue(operationId, out pending);

    public bool TryRemove(Guid operationId) => _pending.TryRemove(operationId, out _);
}

/// <summary>
/// Separation-of-duties layer over <see cref="PlatformAdminService"/>: the
/// requester creates/froze the payload, a second operator approves, and
/// only then does execution happen (actor = approver in the store audit).
/// </summary>
public sealed class PlatformDualControlService
{
    private readonly PlatformAdminService _admin;
    private readonly PlatformOperatorMfaService? _mfa;
    private readonly IPlatformDualControlStore _store;
    private readonly IPlatformAdminAuditSink? _audit;
    private readonly TimeProvider _clock;
    private readonly bool _panelEnabled;
    private readonly PlatformDualControlOptions _options;
    private readonly IPlatformOperatorMfaProvider? _mfaProvider;
    private readonly TimeSpan _assertionMaxAge;

    /// <summary>
    /// Proposed maximum age of a fresh MFA assertion at approval
    /// (5 minutes, mirroring the support gate's proposed MaxMfaAge).
    /// Operational parameter only — NOT an approved value (D08 open);
    /// it decides no subscription contract term.
    /// </summary>
    public static readonly TimeSpan DefaultAssertionMaxAge = TimeSpan.FromMinutes(5);

    public PlatformDualControlService(
        PlatformAdminService admin,
        PlatformOperatorMfaService? mfa,
        IPlatformDualControlStore? store,
        IPlatformAdminAuditSink? auditSink,
        TimeProvider? clock,
        bool panelEnabled,
        PlatformDualControlOptions? options = null,
        IPlatformOperatorMfaProvider? mfaProvider = null,
        TimeSpan? assertionMaxAge = null)
    {
        ArgumentNullException.ThrowIfNull(admin);
        _admin = admin;
        _mfa = mfa;
        _store = store ?? new InMemoryPlatformDualControlStore();
        _audit = auditSink;
        _clock = clock ?? TimeProvider.System;
        _panelEnabled = panelEnabled;
        _options = options ?? new PlatformDualControlOptions();
        if (_options.PendingLifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Pending lifetime must be positive.");
        }

        _mfaProvider = mfaProvider;
        _assertionMaxAge = assertionMaxAge ?? DefaultAssertionMaxAge;
        if (_assertionMaxAge <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(assertionMaxAge), "Assertion maximum age must be positive.");
        }
    }

    /// <summary>Freeze a renew payload as pending. Executes nothing.</summary>
    public Task<PlatformDualControlRequestView> RequestRenewAsync(
        Guid requesterOperatorId, string? sessionToken, Guid tenantId, Guid operationId,
        DateTimeOffset newPeriodStartUtc, DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc, DateTimeOffset? newRetentionEndUtc,
        string reason, CancellationToken ct = default) =>
        RequestAsync(requesterOperatorId, sessionToken, tenantId, operationId,
            PlatformDualControlAction.Renew, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ct);

    /// <summary>Freeze an extend payload as pending. Executes nothing.</summary>
    public Task<PlatformDualControlRequestView> RequestExtendAsync(
        Guid requesterOperatorId, string? sessionToken, Guid tenantId, Guid operationId,
        DateTimeOffset newPeriodStartUtc, DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc, DateTimeOffset? newRetentionEndUtc,
        string reason, CancellationToken ct = default) =>
        RequestAsync(requesterOperatorId, sessionToken, tenantId, operationId,
            PlatformDualControlAction.Extend, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ct);

    /// <summary>Freeze a commercial suspension as pending. Executes nothing.</summary>
    public Task<PlatformDualControlRequestView> RequestSuspendAsync(
        Guid requesterOperatorId, string? sessionToken, Guid tenantId, Guid operationId,
        string reason, CancellationToken ct = default) =>
        RequestAsync(requesterOperatorId, sessionToken, tenantId, operationId,
            PlatformDualControlAction.Suspend, null, null, null, null, reason, ct);

    /// <summary>
    /// Approves a pending request as a SECOND operator and executes it
    /// exactly once with the frozen payload. Self-approval is denied and
    /// audited before any store access. Replaying an executed approval
    /// returns the stored result without a second effect or audit row.
    /// </summary>
    public Task<PlatformSubscriptionMutationResult> ApproveAndExecuteAsync(
        Guid approverOperatorId, string? sessionToken, Guid tenantId, Guid operationId,
        string approvalReason, CancellationToken ct = default) =>
        ApproveAndExecuteCoreAsync(approverOperatorId, sessionToken, assertion: null,
            assertionProvided: false, tenantId, operationId, approvalReason, ct);

    /// <summary>
    /// Wave-10 approval with a fresh per-operator MFA assertion: on a
    /// provider-composed service the assertion must be current (factor
    /// not revoked/re-enrolled since minting), bound to
    /// <paramref name="approverOperatorId"/> alone, and fresh (age at
    /// most <see cref="DefaultAssertionMaxAge"/> unless overridden).
    /// The approver must still differ from the requester
    /// (<see cref="PlatformDualControlDeniedException.SelfApprovalCode"/>).
    /// On a provider-less service this overload behaves exactly like the
    /// wave-9 session-only approval (backward compatibility).
    /// </summary>
    public Task<PlatformSubscriptionMutationResult> ApproveAndExecuteAsync(
        Guid approverOperatorId, string? sessionToken, PlatformOperatorMfaAssertion? assertion,
        Guid tenantId, Guid operationId, string approvalReason, CancellationToken ct = default) =>
        ApproveAndExecuteCoreAsync(approverOperatorId, sessionToken, assertion,
            assertionProvided: true, tenantId, operationId, approvalReason, ct);

    private async Task<PlatformSubscriptionMutationResult> ApproveAndExecuteCoreAsync(
        Guid approverOperatorId, string? sessionToken, PlatformOperatorMfaAssertion? assertion,
        bool assertionProvided, Guid tenantId, Guid operationId,
        string approvalReason, CancellationToken ct)
    {
        const string operation = "subscription.approve";
        await RequireLiveSessionAsync(approverOperatorId, sessionToken, operation, tenantId, operationId, ct)
            .ConfigureAwait(false);
        ValidateReason(approvalReason, operation);
        await RequireFreshAssertionAsync(approverOperatorId, assertion, assertionProvided,
            tenantId, operationId, approvalReason, ct).ConfigureAwait(false);

        if (!_store.TryGet(operationId, out PlatformDualControlPending? pending) || pending is null)
        {
            await AuditDeniedQuietlyAsync(operationId, Guid.Empty, approverOperatorId,
                PlatformAdminAuditActions.DualControlDenied, approvalReason,
                PlatformDualControlDeniedException.NotFoundCode, ct).ConfigureAwait(false);
            throw new PlatformDualControlDeniedException(PlatformDualControlDeniedException.NotFoundCode, operation);
        }

        string? denialCode = null;
        bool expiredNow = false;
        lock (pending.Gate)
        {
            if (pending.TenantId != tenantId)
            {
                denialCode = PlatformDualControlDeniedException.TenantMismatchCode;
            }
            else if (pending.Status == PlatformDualControlStatus.Executed && pending.Result is not null)
            {
                return pending.Result;
            }
            else if (approverOperatorId == pending.RequesterOperatorId)
            {
                denialCode = PlatformDualControlDeniedException.SelfApprovalCode;
            }
            else if (pending.Status != PlatformDualControlStatus.Pending)
            {
                denialCode = PlatformDualControlDeniedException.NotPendingCode;
            }
            else
            {
                TransitionExpiringLocked(pending, out expiredNow);
                if (expiredNow)
                {
                    denialCode = PlatformDualControlDeniedException.ExpiredCode;
                }
                else
                {
                    pending.Status = PlatformDualControlStatus.Executing;
                }
            }
        }

        if (denialCode is not null)
        {
            if (expiredNow)
            {
                await AuditAsync(new PlatformAdminAuditEvent(
                    pending.OperationId, pending.TenantId,
                    PlatformAdminAuditActors.ForOperator(approverOperatorId),
                    PlatformAdminAuditActions.DualControlExpired, pending.Reason,
                    PlatformAdminAuditOutcomes.Expired), ct).ConfigureAwait(false);
            }
            else
            {
                await AuditDeniedQuietlyAsync(pending.OperationId, pending.TenantId, approverOperatorId,
                    PlatformAdminAuditActions.DualControlDenied, approvalReason,
                    denialCode, ct).ConfigureAwait(false);
            }

            throw new PlatformDualControlDeniedException(denialCode, operation);
        }

        // Audit the approval BEFORE execution; an audit failure returns the
        // request to Pending and nothing executes (fail closed).
        try
        {
            await AuditAsync(new PlatformAdminAuditEvent(
                pending.OperationId, pending.TenantId,
                PlatformAdminAuditActors.ForOperator(approverOperatorId),
                PlatformAdminAuditActions.DualControlApproved, approvalReason,
                PlatformAdminAuditOutcomes.Approved), ct).ConfigureAwait(false);
        }
        catch
        {
            lock (pending.Gate)
            {
                if (pending.Status == PlatformDualControlStatus.Executing)
                {
                    pending.Status = PlatformDualControlStatus.Pending;
                }
            }

            throw;
        }

        try
        {
            ActorIdentityIsolated approver = ActorIdentityIsolated.FromPlatformOperator(approverOperatorId);
            PlatformSubscriptionMutationResult result = pending.Action switch
            {
                PlatformDualControlAction.Renew => await _admin.RenewAsync(
                    approver, pending.TenantId, pending.OperationId,
                    pending.PeriodStartUtc!.Value, pending.PeriodEndUtc!.Value,
                    pending.GraceEndUtc, pending.RetentionEndUtc, pending.Reason, ct).ConfigureAwait(false),
                PlatformDualControlAction.Extend => await _admin.ExtendAsync(
                    approver, pending.TenantId, pending.OperationId,
                    pending.PeriodStartUtc!.Value, pending.PeriodEndUtc!.Value,
                    pending.GraceEndUtc, pending.RetentionEndUtc, pending.Reason, ct).ConfigureAwait(false),
                _ => await _admin.SuspendSubscriptionAsync(
                    approver, pending.TenantId, pending.OperationId, pending.Reason, ct).ConfigureAwait(false),
            };
            lock (pending.Gate)
            {
                pending.Result = result;
                pending.Status = PlatformDualControlStatus.Executed;
            }

            await AuditAsync(new PlatformAdminAuditEvent(
                pending.OperationId, pending.TenantId,
                PlatformAdminAuditActors.ForOperator(approverOperatorId),
                PlatformAdminAuditActions.DualControlExecuted, pending.Reason,
                PlatformAdminAuditOutcomes.Applied), ct).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex) when (ex is not PlatformDualControlDeniedException)
        {
            lock (pending.Gate)
            {
                if (pending.Status == PlatformDualControlStatus.Executing)
                {
                    pending.Status = PlatformDualControlStatus.ExecutionFailed;
                }
            }

            await AuditDeniedQuietlyAsync(pending.OperationId, pending.TenantId, approverOperatorId,
                PlatformAdminAuditActions.DualControlExecutionFailed, approvalReason,
                ex.GetType().Name, ct).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Rejects (or cancels, as requester) a pending request. Terminal.</summary>
    public async Task<PlatformDualControlRequestView> RejectAsync(
        Guid operatorId, string? sessionToken, Guid tenantId, Guid operationId,
        string reason, CancellationToken ct = default)
    {
        const string operation = "subscription.reject";
        await RequireLiveSessionAsync(operatorId, sessionToken, operation, tenantId, operationId, ct)
            .ConfigureAwait(false);
        ValidateReason(reason, operation);

        if (!_store.TryGet(operationId, out PlatformDualControlPending? pending) || pending is null)
        {
            await AuditDeniedQuietlyAsync(operationId, Guid.Empty, operatorId,
                PlatformAdminAuditActions.DualControlDenied, reason,
                PlatformDualControlDeniedException.NotFoundCode, ct).ConfigureAwait(false);
            throw new PlatformDualControlDeniedException(PlatformDualControlDeniedException.NotFoundCode, operation);
        }

        string? denialCode = null;
        bool expired;
        lock (pending.Gate)
        {
            expired = false;
            if (pending.TenantId != tenantId)
            {
                denialCode = PlatformDualControlDeniedException.TenantMismatchCode;
            }
            else if (pending.Status != PlatformDualControlStatus.Pending)
            {
                denialCode = PlatformDualControlDeniedException.NotPendingCode;
            }
            else
            {
                TransitionExpiringLocked(pending, out expired);
                if (expired)
                {
                    denialCode = PlatformDualControlDeniedException.ExpiredCode;
                }
            }

            if (denialCode is null && !expired)
            {
                pending.Status = PlatformDualControlStatus.Rejected;
            }
        }

        if (denialCode is not null)
        {
            if (denialCode == PlatformDualControlDeniedException.ExpiredCode)
            {
                await AuditAsync(new PlatformAdminAuditEvent(
                    pending.OperationId, pending.TenantId,
                    PlatformAdminAuditActors.ForOperator(operatorId),
                    PlatformAdminAuditActions.DualControlExpired, pending.Reason,
                    PlatformAdminAuditOutcomes.Expired), ct).ConfigureAwait(false);
            }
            else
            {
                await AuditDeniedQuietlyAsync(pending.OperationId, pending.TenantId, operatorId,
                    PlatformAdminAuditActions.DualControlDenied, reason, denialCode, ct).ConfigureAwait(false);
            }

            throw new PlatformDualControlDeniedException(denialCode, operation);
        }

        await AuditAsync(new PlatformAdminAuditEvent(
            pending.OperationId, pending.TenantId,
            PlatformAdminAuditActors.ForOperator(operatorId),
            PlatformAdminAuditActions.DualControlRejected, reason,
            PlatformAdminAuditOutcomes.Rejected), ct).ConfigureAwait(false);
        return pending.ToView();
    }

    /// <summary>Reads one request's status (lazily expiring it). Requires a live session.</summary>
    public async Task<PlatformDualControlRequestView> GetStatusAsync(
        Guid operatorId, string? sessionToken, Guid operationId, CancellationToken ct = default)
    {
        const string operation = "subscription.request.view";
        await RequireLiveSessionAsync(operatorId, sessionToken, operation, Guid.Empty, operationId, ct)
            .ConfigureAwait(false);

        if (!_store.TryGet(operationId, out PlatformDualControlPending? pending) || pending is null)
        {
            await AuditDeniedQuietlyAsync(operationId, Guid.Empty, operatorId,
                PlatformAdminAuditActions.DualControlDenied, PlatformDualControlDeniedException.NotFoundCode,
                PlatformDualControlDeniedException.NotFoundCode, ct).ConfigureAwait(false);
            throw new PlatformDualControlDeniedException(PlatformDualControlDeniedException.NotFoundCode, operation);
        }

        bool expired;
        lock (pending.Gate)
        {
            TransitionExpiringLocked(pending, out expired);
        }

        if (expired)
        {
            await AuditAsync(new PlatformAdminAuditEvent(
                pending.OperationId, pending.TenantId,
                PlatformAdminAuditActors.ForOperator(operatorId),
                PlatformAdminAuditActions.DualControlExpired, pending.Reason,
                PlatformAdminAuditOutcomes.Expired), ct).ConfigureAwait(false);
        }

        return pending.ToView();
    }

    private async Task<PlatformDualControlRequestView> RequestAsync(
        Guid requesterOperatorId, string? sessionToken, Guid tenantId, Guid operationId,
        PlatformDualControlAction action,
        DateTimeOffset? periodStartUtc, DateTimeOffset? periodEndUtc,
        DateTimeOffset? graceEndUtc, DateTimeOffset? retentionEndUtc,
        string reason, CancellationToken ct)
    {
        string operation = action switch
        {
            PlatformDualControlAction.Renew => "subscription.renew.request",
            PlatformDualControlAction.Extend => "subscription.extend.request",
            _ => "subscription.suspend.request",
        };
        await RequireLiveSessionAsync(requesterOperatorId, sessionToken, operation, tenantId, operationId, ct)
            .ConfigureAwait(false);
        ValidateReason(reason, operation);
        if (tenantId == Guid.Empty || operationId == Guid.Empty)
        {
            throw new PlatformDualControlDeniedException(
                PlatformDualControlDeniedException.InvalidRequestCode, operation);
        }

        if (action != PlatformDualControlAction.Suspend)
        {
            ValidateContractDates(periodStartUtc!.Value, periodEndUtc!.Value, graceEndUtc, retentionEndUtc, operation);
        }

        string fingerprint = PayloadFingerprint(tenantId, action, periodStartUtc, periodEndUtc, graceEndUtc, retentionEndUtc);
        DateTimeOffset now = _clock.GetUtcNow();
        await _admin.EnsureLegacyWriteAllowedAsync(tenantId, action.ToString(), ct).ConfigureAwait(false);
        var pending = new PlatformDualControlPending(
            operationId, tenantId, action, requesterOperatorId, now,
            now + _options.PendingLifetime,
            periodStartUtc?.ToUniversalTime(), periodEndUtc?.ToUniversalTime(),
            graceEndUtc?.ToUniversalTime(), retentionEndUtc?.ToUniversalTime(),
            reason.Trim(), fingerprint);

        if (!_store.TryCreate(pending))
        {
            // Operation-id replay: same frozen payload returns the existing
            // request; a different payload under the same id is a conflict.
            if (_store.TryGet(operationId, out PlatformDualControlPending? existing) && existing is not null
                && string.Equals(existing.PayloadFingerprintHex, fingerprint, StringComparison.Ordinal)
                && existing.TenantId == tenantId && existing.Action == action)
            {
                return existing.ToView();
            }

            await AuditDeniedQuietlyAsync(operationId, tenantId, requesterOperatorId,
                PlatformAdminAuditActions.DualControlDenied, reason,
                PlatformDualControlDeniedException.PayloadConflictCode, ct).ConfigureAwait(false);
            throw new PlatformDualControlDeniedException(
                PlatformDualControlDeniedException.PayloadConflictCode, operation);
        }

        try
        {
            await AuditAsync(new PlatformAdminAuditEvent(
                operationId, tenantId,
                PlatformAdminAuditActors.ForOperator(requesterOperatorId),
                PlatformAdminAuditActions.DualControlRequested, reason.Trim(),
                PlatformAdminAuditOutcomes.Requested), ct).ConfigureAwait(false);
        }
        catch
        {
            _store.TryRemove(operationId);
            throw;
        }

        return pending.ToView();
    }

    // Wave-10: with a provider composed, NO approval without a current,
    // fresh assertion bound to the approving operator alone. Without a
    // provider this is a no-op (wave-9 session-only path, unchanged).
    // Denials are audited best-effort like every other denial here; the
    // denial itself always stands.
    private async Task RequireFreshAssertionAsync(
        Guid approverOperatorId, PlatformOperatorMfaAssertion? assertion, bool assertionProvided,
        Guid tenantId, Guid operationId, string approvalReason, CancellationToken ct)
    {
        if (_mfaProvider is null)
        {
            return;
        }

        string? code = null;
        if (!_mfaProvider.Enabled)
        {
            code = PlatformDualControlDeniedException.DisabledCode;
        }
        else if (!assertionProvided || assertion is null)
        {
            code = PlatformDualControlDeniedException.AssertionRequiredCode;
        }
        else if (assertion.OperatorId == Guid.Empty || assertion.OperatorId != approverOperatorId)
        {
            code = PlatformDualControlDeniedException.AssertionOperatorMismatchCode;
        }
        else if (!_mfaProvider.IsAssertionCurrent(assertion))
        {
            // Factor revoked or re-enrolled since minting (generation moved).
            code = PlatformDualControlDeniedException.AssertionNotCurrentCode;
        }
        else
        {
            TimeSpan age = _clock.GetUtcNow() - assertion.VerifiedAtUtc.ToUniversalTime();
            if (age < TimeSpan.Zero || age > _assertionMaxAge)
            {
                code = PlatformDualControlDeniedException.AssertionStaleCode;
            }
        }

        if (code is null)
        {
            return;
        }

        await AuditDeniedQuietlyAsync(operationId, tenantId, approverOperatorId,
            PlatformAdminAuditActions.DualControlDenied, approvalReason, code, ct).ConfigureAwait(false);
        throw new PlatformDualControlDeniedException(code, "subscription.approve");
    }

    private async Task RequireLiveSessionAsync(
        Guid operatorId, string? sessionToken, string operation,
        Guid tenantId, Guid operationId, CancellationToken ct)
    {
        bool live = _panelEnabled && _mfa is not null && _mfa.Enabled && operatorId != Guid.Empty
            && _mfa.IsAuthenticated(operatorId, sessionToken);
        if (live)
        {
            return;
        }

        // Best-effort audit on the denial path only: the denial stands even
        // if the sink itself fails. Every non-denial path fails closed on
        // audit errors instead (see ApproveAndExecuteAsync/RequestAsync).
        string code = _panelEnabled && _mfa?.Enabled == true
            ? PlatformDualControlDeniedException.NoSessionCode
            : PlatformDualControlDeniedException.DisabledCode;
        await AuditDeniedQuietlyAsync(operationId, tenantId, operatorId,
            PlatformAdminAuditActions.DualControlDenied, operation, code, ct).ConfigureAwait(false);
        throw new PlatformDualControlDeniedException(code, operation);
    }

    private static void ValidateReason(string? reason, string operation)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 || reason.Any(char.IsControl))
        {
            throw new PlatformDualControlDeniedException(
                PlatformDualControlDeniedException.InvalidRequestCode, operation);
        }
    }

    private static void ValidateContractDates(
        DateTimeOffset start, DateTimeOffset end, DateTimeOffset? graceEnd, DateTimeOffset? retentionEnd,
        string operation)
    {
        // Mirrors PlatformAdminService.ValidateNewContract; revalidated at
        // execution by the admin service itself. No value is assumed.
        if (end <= start
            || (graceEnd.HasValue && graceEnd.Value <= end)
            || (retentionEnd.HasValue && retentionEnd.Value < start))
        {
            throw new PlatformDualControlDeniedException(
                PlatformDualControlDeniedException.InvalidRequestCode, operation);
        }
    }

    /// <summary>Caller must hold pending.Gate. Expires a stale Pending request in place.</summary>
    private void TransitionExpiringLocked(PlatformDualControlPending pending, out bool expired)
    {
        expired = pending.Status == PlatformDualControlStatus.Pending
            && _clock.GetUtcNow() >= pending.ExpiresAtUtc;
        if (expired)
        {
            pending.Status = PlatformDualControlStatus.Expired;
        }
    }

    private static string PayloadFingerprint(
        Guid tenantId, PlatformDualControlAction action,
        DateTimeOffset? start, DateTimeOffset? end, DateTimeOffset? grace, DateTimeOffset? retention)
    {
        static string Tick(DateTimeOffset? value) =>
            value.HasValue ? value.Value.UtcTicks.ToString(CultureInfo.InvariantCulture) : "-";
        string material = string.Join("|",
            tenantId.ToString("D"), action.ToString(), Tick(start), Tick(end), Tick(grace), Tick(retention));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private Task AuditAsync(PlatformAdminAuditEvent auditEvent, CancellationToken ct) =>
        _audit?.AppendAsync(auditEvent, ct) ?? Task.CompletedTask;

    private async Task AuditDeniedQuietlyAsync(
        Guid operationId, Guid tenantId, Guid operatorId,
        string action, string reason, string errorCode, CancellationToken ct)
    {
        try
        {
            await AuditAsync(new PlatformAdminAuditEvent(
                operationId == Guid.Empty ? Guid.NewGuid() : operationId,
                tenantId,
                PlatformAdminAuditActors.ForOperator(operatorId),
                action, reason, PlatformAdminAuditOutcomes.Denied, errorCode), ct).ConfigureAwait(false);
        }
        catch
        {
            // The denial that prompted this row stands regardless.
        }
    }
}
