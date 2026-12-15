// Batch-15 wired enforcement (feature 15): the single subscription decision
// the coordinator composes into TenantRouter after its operational check.
// DISABLED BY DEFAULT: the proposed gate key below defaults to off, and with
// the gate off this component allows exactly what TenantRouter allows today
// (operational Active) and denies everything else, subscription ignored.
// With the gate on it never widens access beyond the isolated decision in
// SubscriptionDecisionIsolated (period [start,end), grace [end,graceEnd)).
// Wave-7 coordinator alignment (spec section 6.2 + isolated layer): an
// effective Expired subscription has the read-only outcome exactly like an
// effective ReadOnly one (reads and authorized exports continue, writes are
// denied); only Unknown/missing contracts deny reads too.
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>Result of one wired subscription enforcement evaluation.</summary>
public sealed record SubscriptionEnforcementDecision(
    TenantOperationalState OperationalState,
    SubscriptionState EffectiveSubscriptionState,
    bool Allowed,
    bool IsWrite,
    bool GateEnabled,
    bool IsGraceWarningRequired,
    string ReasonCode,
    string Detail)
{
    /// <summary>Always false: expiry never deletes tenant data automatically.</summary>
    public bool DeletesDataAutomatically => false;
}

/// <summary>
/// Wired subscription gate evaluated above tenant routing (spec §6.2). The
/// coordinator integration point is immediately after the operational
/// <c>Active</c> check in <c>TenantRouter.ResolveAsync</c>: resolve +
/// verify the destination as today, then — gate on only — load the
/// subscription by the resolved tenant id and deny here for write-shaped
/// admission. Admission at resolve time is a read-shaped decision
/// (<c>isWrite: false</c>, also used for login so ReadOnly tenants can still
/// authenticate and browse); every write path must re-check with
/// <c>isWrite: true</c> at the server layer before mutating, including
/// side-effect reads (calendar reconciliation on read, recorded issuance),
/// which the coordinator classifies as writes for this binary decision.
/// Audit writes, backups and authorized operator procedures are system
/// continuations and must not be routed through <see cref="Decide"/>.
/// </summary>
public static class SubscriptionEnforcement
{
    /// <summary>
    /// Proposed configuration key for the coordinator to bind (default off /
    /// absent = today's behaviour). This track changes no configuration file.
    /// </summary>
    public const string ProposedGateConfigurationKey = "Tenancy:SubscriptionEnforcementEnabled";

    /// <summary>Stable reason code: gate off, operationally active (today's behaviour).</summary>
    public const string GateDisabledOperationalActiveCode = "Feature15GateDisabledOperationalActive";

    /// <summary>Stable reason code: gate off, operationally inactive (today's denial).</summary>
    public const string GateDisabledOperationalInactiveCode = "Feature15GateDisabledOperationalInactive";

    /// <summary>Stable reason code: gate on but no subscription row is stored.</summary>
    public const string SubscriptionMissingCode = "SubscriptionMissing";

    /// <summary>Stable reason code: stored subscription belongs to another tenant.</summary>
    public const string SubscriptionTenantMismatchCode = "SubscriptionTenantMismatch";

    /// <summary>
    /// Decides one tenant-facing operation. Gate off: allows iff the
    /// operational state is <see cref="TenantOperationalState.Active"/>
    /// (parity with today; the subscription is not consulted). Gate on:
    /// operational state other than Active denies regardless of subscription;
    /// a missing subscription or unknown effective state denies;
    /// effective ReadOnly/Expired allows reads only; effective Grace allows writes
    /// (only reachable with an explicit future grace end, per isolated
    /// derivation) with a director warning. <paramref name="nowUtc"/> is the
    /// injected evaluation instant; boundaries are half-open
    /// [start,end) then [end,graceEnd), exactly as isolated.
    /// </summary>
    public static SubscriptionEnforcementDecision Decide(
        TenantOperationalState operational,
        RegistrySubscriptionRecord? subscription,
        DateTimeOffset nowUtc,
        bool isWrite,
        bool gateEnabled) =>
        DecideCore(operational, subscription, expectedTenantId: null, nowUtc, isWrite, gateEnabled);

    /// <summary>
    /// As <see cref="Decide(TenantOperationalState, RegistrySubscriptionRecord?, DateTimeOffset, bool, bool)"/>
    /// plus a tenant-binding check (gate on): a subscription record stored
    /// for a different tenant never governs this tenant. Tenant A's contract
    /// can therefore never allow, restrict or otherwise affect tenant B when
    /// the coordinator loads by resolved tenant id and passes it here.
    /// </summary>
    public static SubscriptionEnforcementDecision Decide(
        TenantOperationalState operational,
        RegistrySubscriptionRecord? subscription,
        Guid expectedTenantId,
        DateTimeOffset nowUtc,
        bool isWrite,
        bool gateEnabled)
    {
        if (expectedTenantId == Guid.Empty)
        {
            throw new ArgumentException("Expected tenant id must not be empty.", nameof(expectedTenantId));
        }

        return DecideCore(operational, subscription, expectedTenantId, nowUtc, isWrite, gateEnabled);
    }

    private static SubscriptionEnforcementDecision DecideCore(
        TenantOperationalState operational,
        RegistrySubscriptionRecord? subscription,
        Guid? expectedTenantId,
        DateTimeOffset nowUtc,
        bool isWrite,
        bool gateEnabled)
    {
        TenantOperationalState normalizedOperational =
            Enum.IsDefined(operational) ? operational : TenantOperationalState.Unknown;
        DateTimeOffset now = nowUtc.ToUniversalTime();
        SubscriptionSnapshotIsolated? snapshot = subscription?.ToIsolatedSnapshot();

        // Reuse the isolated decision whenever a contract exists so effective
        // state derivation (boundaries, stored-restriction precedence,
        // invalid-contract detection) has exactly one implementation.
        SubscriptionDecisionResultIsolated? isolated = snapshot is null
            ? null
            : SubscriptionDecisionIsolated.Evaluate(
                now,
                normalizedOperational,
                snapshot,
                isWrite ? SubscriptionOperationKind.BusinessWrite : SubscriptionOperationKind.Read);

        SubscriptionState effective = isolated?.EffectiveSubscriptionState
            ?? EffectiveWithoutSnapshot(subscription);

        if (!gateEnabled)
        {
            bool allowedToday = normalizedOperational == TenantOperationalState.Active;
            return new SubscriptionEnforcementDecision(
                normalizedOperational,
                effective,
                Allowed: allowedToday,
                IsWrite: isWrite,
                GateEnabled: false,
                IsGraceWarningRequired: false,
                ReasonCode: allowedToday ? GateDisabledOperationalActiveCode : GateDisabledOperationalInactiveCode,
                Detail: allowedToday
                    ? "Feature 15 gate is disabled; operationally active tenant proceeds as today."
                    : "Feature 15 gate is disabled; tenant is not operationally active, as today.");
        }

        if (normalizedOperational != TenantOperationalState.Active)
        {
            // Operational suspension/maintenance (and every other non-active
            // state) overrides any subscription state, including a renewed
            // one. The isolated decision already carries the precise reason.
            string reason = isolated?.ReasonCode ?? OperationalReasonCode(normalizedOperational);
            return Deny(normalizedOperational, effective, isWrite, reason,
                "Tenant is not operationally active; subscription state does not override this.");
        }

        if (subscription is null)
        {
            return Deny(normalizedOperational, SubscriptionState.Unknown, isWrite, SubscriptionMissingCode,
                "No subscription is stored for this tenant; failing closed.");
        }

        if (expectedTenantId.HasValue && subscription.TenantId != expectedTenantId.Value)
        {
            return Deny(normalizedOperational, effective, isWrite, SubscriptionTenantMismatchCode,
                "Subscription record belongs to a different tenant; failing closed.");
        }

        if (snapshot is null || isolated is null)
        {
            return Deny(normalizedOperational, SubscriptionState.Unknown, isWrite,
                SubscriptionDecisionReason.SubscriptionStateUnknown.ToString(),
                "Subscription period is not stored; failing closed.");
        }

        return effective switch
        {
            SubscriptionState.Active => Allow(normalizedOperational, effective, isWrite, isolated, graceWarning: false),
            SubscriptionState.Grace => Allow(normalizedOperational, effective, isWrite, isolated, graceWarning: true),
            SubscriptionState.ReadOnly => isWrite
                ? Deny(normalizedOperational, effective, isWrite, isolated.ReasonCode,
                    "Subscription is read-only; writes are denied, reads and authorized exports continue.")
                : Allow(normalizedOperational, effective, isWrite, isolated, graceWarning: false),
            SubscriptionState.Expired => isWrite
                ? Deny(normalizedOperational, effective, isWrite, isolated.ReasonCode,
                    "Subscription is expired; writes are denied, reads and authorized exports continue until a platform renewal is applied.")
                : Allow(normalizedOperational, effective, isWrite, isolated, graceWarning: false),
            _ => Deny(normalizedOperational, effective, isWrite, isolated.ReasonCode,
                "Subscription state does not permit this operation; failing closed."),
        };
    }

    private static SubscriptionState EffectiveWithoutSnapshot(RegistrySubscriptionRecord? subscription)
    {
        if (subscription is null)
        {
            return SubscriptionState.Unknown;
        }

        // No stored period: the contract is Unknown by definition (fail-closed),
        // even if a restrictive stored state was recorded alongside null dates.
        return SubscriptionState.Unknown;
    }

    private static string OperationalReasonCode(TenantOperationalState operational) => operational switch
    {
        TenantOperationalState.Suspended => SubscriptionDecisionReason.OperationalSuspended.ToString(),
        TenantOperationalState.Maintenance => SubscriptionDecisionReason.OperationalMaintenance.ToString(),
        TenantOperationalState.Provisioning => SubscriptionDecisionReason.OperationalProvisioning.ToString(),
        TenantOperationalState.AwaitingActivation => SubscriptionDecisionReason.OperationalAwaitingActivation.ToString(),
        TenantOperationalState.Archived => SubscriptionDecisionReason.OperationalArchived.ToString(),
        _ => SubscriptionDecisionReason.OperationalStateUnknown.ToString(),
    };

    private static SubscriptionEnforcementDecision Allow(
        TenantOperationalState operational,
        SubscriptionState effective,
        bool isWrite,
        SubscriptionDecisionResultIsolated isolated,
        bool graceWarning) =>
        new(
            operational,
            effective,
            Allowed: true,
            IsWrite: isWrite,
            GateEnabled: true,
            IsGraceWarningRequired: graceWarning,
            ReasonCode: isolated.ReasonCode,
            Detail: graceWarning
                ? "Subscription grace period; work continues with a director warning."
                : "Subscription permits this operation.");

    private static SubscriptionEnforcementDecision Deny(
        TenantOperationalState operational,
        SubscriptionState effective,
        bool isWrite,
        string reasonCode,
        string detail) =>
        new(
            operational,
            effective,
            Allowed: false,
            IsWrite: isWrite,
            GateEnabled: true,
            IsGraceWarningRequired: false,
            ReasonCode: reasonCode,
            Detail: detail);
}
