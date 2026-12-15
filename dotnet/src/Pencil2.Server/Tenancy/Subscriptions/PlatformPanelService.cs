// Batch-15 wave-8 platform panel service (feature 15): the authenticated
// operator surface over the registry subscription store. Every operation
// requires a live per-operator MFA session (PlatformOperatorMfaService) and
// the panel itself to be enabled; a school actor — Directeur included — has
// no way to obtain an operator session through this service, and an
// unauthenticated or expired-session caller is rejected before any store
// access. The service delegates mutations to PlatformAdminService untouched:
// commercial renew/extend/suspend only, never operational status,
// access_generation or sessions. DISABLED BY DEFAULT and not registered in
// Program.cs; no HTTP mapping happens until the coordinator integrates
// PlatformPanelEndpoints (see the wave-8 agent-5 report patch notes).
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Thrown when a panel operation lacks a live platform-operator session (or
/// the panel/MFA is disabled). Carries no tenant, operator or payload detail.
/// </summary>
public sealed class PlatformPanelAccessDeniedException : UnauthorizedAccessException
{
    public PlatformPanelAccessDeniedException(string operation)
        : base($"Actor is not authorized for platform panel operation '{operation}'.")
    {
        Operation = operation;
    }

    public string Operation { get; }
}

/// <summary>
/// Read view of one tenant's subscription for the panel: the stored contract
/// plus the effective state derived at the injected instant (operational
/// state is supplied by the coordinator's routing read and never overrides
/// the commercial view here).
/// </summary>
public sealed record PlatformPanelSubscriptionView(
    Guid TenantId,
    RegistrySubscriptionRecord? Subscription,
    SubscriptionState EffectiveSubscriptionState,
    bool IsGraceWarningRequired,
    string ReasonCode);

/// <summary>
/// Authenticated platform-panel operations over
/// <see cref="RegistrySubscriptionStore"/> / <see cref="PlatformAdminService"/>.
/// All dates on renew/extend are explicit caller parameters (no contractual
/// value is assumed); every mutation keeps PlatformAdminService's
/// operation-id idempotency, audit and identity rules.
/// </summary>
public sealed class PlatformPanelService
{
    private readonly RegistrySubscriptionStore _store;
    private readonly PlatformAdminService _admin;
    private readonly PlatformOperatorMfaService? _mfa;
    private readonly IPlatformAdminAuditSink? _audit;
    private readonly TimeProvider _clock;
    private readonly bool _panelEnabled;

    public PlatformPanelService(
        RegistrySubscriptionStore store,
        PlatformAdminService admin,
        PlatformOperatorMfaService? mfa,
        TimeProvider? clock,
        bool panelEnabled,
        IPlatformAdminAuditSink? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(admin);
        _store = store;
        _admin = admin;
        _mfa = mfa;
        _audit = auditSink;
        _clock = clock ?? TimeProvider.System;
        _panelEnabled = panelEnabled;
    }

    /// <summary>True only when the coordinator enabled the panel.</summary>
    public bool PanelEnabled => _panelEnabled;

    /// <summary>
    /// Reads one tenant's subscription view. Requires a live operator
    /// session; <paramref name="operational"/> is the coordinator-resolved
    /// operational state used only to derive the reason code consistently
    /// with the enforcement decision.
    /// </summary>
    public async Task<PlatformPanelSubscriptionView> GetSubscriptionViewAsync(
        Guid operatorId,
        string? sessionToken,
        Guid tenantId,
        TenantOperationalState operational,
        CancellationToken ct = default)
    {
        try
        {
            RequireOperatorSession(operatorId, sessionToken, "subscription.view");
        }
        catch (PlatformPanelAccessDeniedException)
        {
            await AuditDeniedQuietlyAsync(Guid.NewGuid(), tenantId, operatorId,
                PlatformAdminAuditActions.SubscriptionView, "subscription.view", ct).ConfigureAwait(false);
            throw;
        }

        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        RegistrySubscriptionRecord? record = await _store.GetAsync(tenantId, ct).ConfigureAwait(false);
        SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
            operational,
            record,
            tenantId,
            _clock.GetUtcNow(),
            isWrite: false,
            gateEnabled: true);
        var view = new PlatformPanelSubscriptionView(
            tenantId,
            record,
            decision.EffectiveSubscriptionState,
            decision.IsGraceWarningRequired,
            decision.ReasonCode);

        // Audit before returning: a failed append withholds the view
        // (fail closed) rather than handing out an unaudited read.
        await AuditAsync(new PlatformAdminAuditEvent(
            Guid.NewGuid(), tenantId,
            PlatformAdminAuditActors.ForOperator(operatorId),
            PlatformAdminAuditActions.SubscriptionView, "subscription view",
            PlatformAdminAuditOutcomes.Viewed), ct).ConfigureAwait(false);
        return view;
    }

    /// <summary>
    /// Renews (creates/replaces) a subscription contract. See PlatformAdminService.
    /// Wave-9 separation of duties: this direct path is composition-internal
    /// only — the panel endpoints no longer map it; production mutation goes
    /// through PlatformDualControlService (request by one operator, approve
    /// + execute by a second). Denials are audited here; applied mutations
    /// keep PlatformAdminService's atomic store audit row.
    /// </summary>
    public async Task<PlatformSubscriptionMutationResult> RenewAsync(
        Guid operatorId,
        string? sessionToken,
        Guid tenantId,
        Guid operationId,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc,
        DateTimeOffset? newRetentionEndUtc,
        string reason,
        CancellationToken ct = default)
    {
        ActorIdentityIsolated actor;
        try
        {
            actor = RequireOperatorSession(operatorId, sessionToken, "subscription.renew");
        }
        catch (PlatformPanelAccessDeniedException)
        {
            await AuditDeniedQuietlyAsync(operationId, tenantId, operatorId,
                PlatformAdminAuditActions.SubscriptionRenew, reason, ct).ConfigureAwait(false);
            throw;
        }

        return await _admin.RenewAsync(
            actor, tenantId, operationId, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Extends an existing contract (same start, later end). See PlatformAdminService.
    /// Composition-internal only — see the wave-9 note on <see cref="RenewAsync"/>.
    /// </summary>
    public async Task<PlatformSubscriptionMutationResult> ExtendAsync(
        Guid operatorId,
        string? sessionToken,
        Guid tenantId,
        Guid operationId,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc,
        DateTimeOffset? newRetentionEndUtc,
        string reason,
        CancellationToken ct = default)
    {
        ActorIdentityIsolated actor;
        try
        {
            actor = RequireOperatorSession(operatorId, sessionToken, "subscription.extend");
        }
        catch (PlatformPanelAccessDeniedException)
        {
            await AuditDeniedQuietlyAsync(operationId, tenantId, operatorId,
                PlatformAdminAuditActions.SubscriptionExtend, reason, ct).ConfigureAwait(false);
            throw;
        }

        return await _admin.ExtendAsync(
            actor, tenantId, operationId, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Commercial subscription-suspend only (stored ReadOnly; operational
    /// status, sessions and access_generation untouched). See PlatformAdminService.
    /// Composition-internal only — see the wave-9 note on <see cref="RenewAsync"/>.
    /// </summary>
    public async Task<PlatformSubscriptionMutationResult> SuspendSubscriptionAsync(
        Guid operatorId,
        string? sessionToken,
        Guid tenantId,
        Guid operationId,
        string reason,
        CancellationToken ct = default)
    {
        ActorIdentityIsolated actor;
        try
        {
            actor = RequireOperatorSession(operatorId, sessionToken, "subscription.suspend");
        }
        catch (PlatformPanelAccessDeniedException)
        {
            await AuditDeniedQuietlyAsync(operationId, tenantId, operatorId,
                PlatformAdminAuditActions.SubscriptionSuspend, reason, ct).ConfigureAwait(false);
            throw;
        }

        return await _admin.SuspendSubscriptionAsync(actor, tenantId, operationId, reason, ct)
            .ConfigureAwait(false);
    }

    private Task AuditAsync(PlatformAdminAuditEvent auditEvent, CancellationToken ct) =>
        _audit?.AppendAsync(auditEvent, ct) ?? Task.CompletedTask;

    private async Task AuditDeniedQuietlyAsync(
        Guid operationId, Guid tenantId, Guid operatorId, string action, string reason, CancellationToken ct)
    {
        try
        {
            await AuditAsync(new PlatformAdminAuditEvent(
                operationId == Guid.Empty ? Guid.NewGuid() : operationId,
                tenantId,
                PlatformAdminAuditActors.ForOperator(operatorId),
                action, reason, PlatformAdminAuditOutcomes.Denied, "AccessDenied"), ct)
                .ConfigureAwait(false);
        }
        catch
        {
            // The denial being audited stands regardless of sink health.
        }
    }

    private ActorIdentityIsolated RequireOperatorSession(Guid operatorId, string? sessionToken, string operation)
    {
        if (!_panelEnabled || _mfa is null || !_mfa.Enabled
            || operatorId == Guid.Empty
            || !_mfa.IsAuthenticated(operatorId, sessionToken))
        {
            throw new PlatformPanelAccessDeniedException(operation);
        }

        return ActorIdentityIsolated.FromPlatformOperator(operatorId);
    }
}
