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
    private readonly TimeProvider _clock;
    private readonly bool _panelEnabled;

    public PlatformPanelService(
        RegistrySubscriptionStore store,
        PlatformAdminService admin,
        PlatformOperatorMfaService? mfa,
        TimeProvider? clock,
        bool panelEnabled)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(admin);
        _store = store;
        _admin = admin;
        _mfa = mfa;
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
        RequireOperatorSession(operatorId, sessionToken, "subscription.view");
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
        return new PlatformPanelSubscriptionView(
            tenantId,
            record,
            decision.EffectiveSubscriptionState,
            decision.IsGraceWarningRequired,
            decision.ReasonCode);
    }

    /// <summary>Renews (creates/replaces) a subscription contract. See PlatformAdminService.</summary>
    public Task<PlatformSubscriptionMutationResult> RenewAsync(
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
        ActorIdentityIsolated actor = RequireOperatorSession(operatorId, sessionToken, "subscription.renew");
        return _admin.RenewAsync(
            actor, tenantId, operationId, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ct);
    }

    /// <summary>Extends an existing contract (same start, later end). See PlatformAdminService.</summary>
    public Task<PlatformSubscriptionMutationResult> ExtendAsync(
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
        ActorIdentityIsolated actor = RequireOperatorSession(operatorId, sessionToken, "subscription.extend");
        return _admin.ExtendAsync(
            actor, tenantId, operationId, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ct);
    }

    /// <summary>
    /// Commercial subscription-suspend only (stored ReadOnly; operational
    /// status, sessions and access_generation untouched). See PlatformAdminService.
    /// </summary>
    public Task<PlatformSubscriptionMutationResult> SuspendSubscriptionAsync(
        Guid operatorId,
        string? sessionToken,
        Guid tenantId,
        Guid operationId,
        string reason,
        CancellationToken ct = default)
    {
        ActorIdentityIsolated actor = RequireOperatorSession(operatorId, sessionToken, "subscription.suspend");
        return _admin.SuspendSubscriptionAsync(actor, tenantId, operationId, reason, ct);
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
