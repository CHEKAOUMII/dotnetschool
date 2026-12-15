// Wave-8 track 1 (security S5 / P12A-03): the LIVE write-shaped decision the
// coordinator must re-check on every write path. TenantRouter admission is
// read-shaped only (a read-only tenant may still log in and browse), so a
// suspended/read-only posture decided at resolve time is not sufficient for
// mutations that run later: suspension can land between resolve and commit.
// This component composes the existing SubscriptionEnforcement decision
// (feature-15 owned, not modified here) with isWrite: true and adds the
// support-session edit requirement on top. It is not wired into any endpoint
// by this track — the write-path inventory is coordinator work (wave-7 S5) —
// but the decision semantics are now owned, tested, and fail-closed:
//   * operational state other than Active denies writes even with the
//     subscription gate off (the router already denies resolve; this closes
//     the resolve-to-commit race for paths that hold a destination);
//   * gate off + operationally Active allows (exact parity with today);
//   * gate on delegates to SubscriptionEnforcement, whose Expired semantics
//     are the coordinator-aligned ones (spec section 6.2): expired and
//     read-only subscriptions deny writes and allow reads — never inverted
//     here;
//   * a support session may write only with a valid separate edit approval
//     AND an allowing write admission (both layers, never either/or).
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Tenancy.Support;

/// <summary>Result of one live write admission evaluation.</summary>
public sealed record TenantWriteAdmissionDecision(
    bool Allowed,
    string ReasonCode,
    SubscriptionState EffectiveSubscriptionState,
    bool GateEnabled);

/// <summary>Live write-shaped admission composed over the subscription enforcement decision.</summary>
public static class TenantWriteAdmission
{
    /// <summary>Stable reason: gate off, operationally active (today's parity).</summary>
    public const string GateDisabledOperationalActiveCode = "WriteAdmissionGateDisabledOperationalActive";

    /// <summary>Stable reason: operational state denies regardless of approvals or subscription.</summary>
    public const string OperationalNotActiveCode = "WriteAdmissionOperationalNotActive";

    /// <summary>
    /// Decides one business write at <paramref name="nowUtc"/>. The caller
    /// supplies the LIVE operational state and the tenant's own subscription
    /// record (loaded by resolved tenant id, never cached); a record stored
    /// for another tenant fails closed inside the enforcement layer.
    /// </summary>
    public static TenantWriteAdmissionDecision DecideWrite(
        TenantOperationalState operationalState,
        RegistrySubscriptionRecord? subscription,
        Guid expectedTenantId,
        DateTimeOffset nowUtc,
        bool subscriptionGateEnabled)
    {
        if (expectedTenantId == Guid.Empty)
        {
            throw new ArgumentException("Expected tenant id must not be empty.", nameof(expectedTenantId));
        }

        if (!Enum.IsDefined(operationalState) || operationalState != TenantOperationalState.Active)
        {
            return new TenantWriteAdmissionDecision(
                Allowed: false,
                OperationalNotActiveCode,
                subscription?.StoredState ?? SubscriptionState.Unknown,
                subscriptionGateEnabled);
        }

        if (!subscriptionGateEnabled)
        {
            return new TenantWriteAdmissionDecision(
                Allowed: true,
                GateDisabledOperationalActiveCode,
                subscription?.StoredState ?? SubscriptionState.Unknown,
                GateEnabled: false);
        }

        SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
            operationalState,
            subscription,
            expectedTenantId,
            nowUtc,
            isWrite: true,
            gateEnabled: true);
        return new TenantWriteAdmissionDecision(
            decision.Allowed,
            decision.ReasonCode,
            decision.EffectiveSubscriptionState,
            GateEnabled: true);
    }

    /// <summary>
    /// Support-write combination: a platform support session may perform a
    /// write only when its separate edit approval is live for this tenant
    /// (see <see cref="PlatformSupportSessionGate.CanEditTenant"/>) AND the
    /// live write admission allows the mutation. Session denial is reported
    /// first so a missing edit approval is never masked as a subscription
    /// outcome.
    /// </summary>
    public static TenantWriteAdmissionDecision DecideSupportWrite(
        PlatformSupportSessionDecision session,
        TenantWriteAdmissionDecision admission,
        Guid tenantId,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(admission);
        if (!PlatformSupportSessionGate.CanEditTenant(session, tenantId, nowUtc))
        {
            return new TenantWriteAdmissionDecision(
                Allowed: false,
                "SupportEditNotAuthorized",
                admission.EffectiveSubscriptionState,
                admission.GateEnabled);
        }

        return admission.Allowed
            ? admission
            : new TenantWriteAdmissionDecision(
                Allowed: false,
                admission.ReasonCode,
                admission.EffectiveSubscriptionState,
                admission.GateEnabled);
    }
}
