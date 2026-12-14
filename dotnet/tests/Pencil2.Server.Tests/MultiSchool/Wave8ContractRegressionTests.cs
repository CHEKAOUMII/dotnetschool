using Pencil2.Contracts;
using Pencil2.Server.Tenancy.Invitations;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-8 track 6 (independent verifier): cross-surface contract regressions
/// on synthetic data only. Complements (does not duplicate) the wave-7
/// Batch14/Batch15 wired suites: it pins agreement between the isolated and
/// wired subscription decision layers after the coordinator's S4 fix,
/// tenant-binding and gate-off parity, secret-free decision text, and the
/// structural invariant that invitation response DTOs carry no secret-shaped
/// member. Feature 15 gate remains disabled by default; these pure tests
/// need no database and assert no D01-D08 decision.
/// </summary>
public sealed class Wave8ContractRegressionTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2026, 7, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MidPeriod = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private static RegistrySubscriptionRecord Record(
        Guid tenantId,
        SubscriptionState storedState = SubscriptionState.Active,
        DateTimeOffset? graceEnd = null) =>
        new(tenantId, storedState, PeriodStart, PeriodEnd, graceEnd ?? GraceEnd, RetentionEnd, null, null, 1);

    // S4 (wave-7, coordinator-fixed): a stored Grace with no grace end is an
    // invalid contract. Both layers must fail closed (Unknown), never widen
    // to Active. Isolated-only regression exists in Batch12a; this pins the
    // wired layer on the same input.
    [Fact]
    public void StoredGraceWithoutGraceEndFailsClosedInBothLayers()
    {
        RegistrySubscriptionRecord corrupt = Record(TenantA, SubscriptionState.Grace, graceEnd: null)
            with { GraceEndUtc = null };

        var isolated = SubscriptionDecisionIsolated.Evaluate(
            MidPeriod,
            TenantOperationalState.Active,
            corrupt.ToIsolatedSnapshot()!,
            SubscriptionOperationKind.BusinessWrite);
        Assert.Equal(SubscriptionState.Unknown, isolated.EffectiveSubscriptionState);
        Assert.False(isolated.CanPerform);

        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision wired = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, corrupt, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(wired.Allowed);
            Assert.Equal(SubscriptionState.Unknown, wired.EffectiveSubscriptionState);
        }
    }

    // A dateless stored contract (no period at all) must deny reads and
    // writes alike when the gate is on: Unknown never widens.
    [Fact]
    public void DatelessContractFailsClosedGateOn()
    {
        var dateless = new RegistrySubscriptionRecord(
            TenantA, SubscriptionState.Active, null, null, null, null, null, null, 1);

        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision decision = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, dateless, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(decision.Allowed);
            Assert.Equal(SubscriptionState.Unknown, decision.EffectiveSubscriptionState);
        }
    }

    // Tenant binding: tenant A's contract never governs tenant B (gate on),
    // while the same inputs with the gate off keep today's parity (allowed
    // iff operationally Active, subscription ignored entirely).
    [Fact]
    public void ForeignTenantSubscriptionNeverGovernsGateOnButGateOffParityHolds()
    {
        RegistrySubscriptionRecord foreign = Record(TenantA);

        foreach (bool isWrite in new[] { false, true })
        {
            SubscriptionEnforcementDecision gated = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, foreign, TenantB, MidPeriod, isWrite, gateEnabled: true);
            Assert.False(gated.Allowed);
            Assert.Equal(SubscriptionEnforcement.SubscriptionTenantMismatchCode, gated.ReasonCode);

            SubscriptionEnforcementDecision ungated = SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, foreign, TenantB, MidPeriod, isWrite, gateEnabled: false);
            Assert.True(ungated.Allowed);
            Assert.False(ungated.GateEnabled);
        }
    }

    // Expiry (period and grace both elapsed) is the read-only outcome
    // after the wave-7 alignment: reads continue, writes denied, and
    // expiry never deletes data automatically. Pin both derivations:
    // a stored-Active contract derives effective ReadOnly, while a
    // stored-Expired contract reports effective Expired — same outcome.
    [Fact]
    public void DerivedExpiredIsReadOnlyAndNeverDeletesData()
    {
        DateTimeOffset afterGrace = new(2026, 8, 1, 0, 0, 0, TimeSpan.Zero);

        SubscriptionEnforcementDecision read = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, Record(TenantA), afterGrace, isWrite: false, gateEnabled: true);
        Assert.True(read.Allowed);
        Assert.Equal(SubscriptionState.ReadOnly, read.EffectiveSubscriptionState);
        Assert.False(read.DeletesDataAutomatically);

        SubscriptionEnforcementDecision write = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, Record(TenantA), afterGrace, isWrite: true, gateEnabled: true);
        Assert.False(write.Allowed);
        Assert.False(write.DeletesDataAutomatically);

        SubscriptionEnforcementDecision storedRead = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, Record(TenantA, SubscriptionState.Expired), afterGrace, isWrite: false, gateEnabled: true);
        Assert.True(storedRead.Allowed);
        Assert.Equal(SubscriptionState.Expired, storedRead.EffectiveSubscriptionState);

        SubscriptionEnforcementDecision storedWrite = SubscriptionEnforcement.Decide(
            TenantOperationalState.Active, Record(TenantA, SubscriptionState.Expired), afterGrace, isWrite: true, gateEnabled: true);
        Assert.False(storedWrite.Allowed);
    }

    // An undefined operational enum value normalizes to Unknown and denies
    // in both gate positions (corrupt stored state never becomes Active).
    [Fact]
    public void UndefinedOperationalStateDeniesInBothGatePositions()
    {
        var corrupt = (TenantOperationalState)999;

        Assert.False(SubscriptionEnforcement.Decide(
            corrupt, Record(TenantA), MidPeriod, isWrite: false, gateEnabled: false).Allowed);
        Assert.False(SubscriptionEnforcement.Decide(
            corrupt, Record(TenantA), MidPeriod, isWrite: false, gateEnabled: true).Allowed);
    }

    // Decision text is operator-safe: reason codes and details carry fixed
    // literals only — no tenant id, login code, token or password material.
    [Fact]
    public void DecisionTextNeverCarriesTenantOrSecretMaterial()
    {
        var scenes = new[]
        {
            SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, Record(TenantA, SubscriptionState.Grace, graceEnd: null) with { GraceEndUtc = null },
                MidPeriod, isWrite: true, gateEnabled: true),
            SubscriptionEnforcement.Decide(
                TenantOperationalState.Suspended, Record(TenantA), MidPeriod, isWrite: false, gateEnabled: true),
            SubscriptionEnforcement.Decide(
                TenantOperationalState.Active, null, MidPeriod, isWrite: false, gateEnabled: true),
        };

        foreach (SubscriptionEnforcementDecision decision in scenes)
        {
            Assert.DoesNotContain(TenantA.ToString(), decision.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(TenantA.ToString(), decision.ReasonCode, StringComparison.Ordinal);
            Assert.DoesNotContain("Password", decision.Detail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("INVITE", decision.ReasonCode, StringComparison.OrdinalIgnoreCase);
            Assert.False(decision.DeletesDataAutomatically);
        }
    }

    // Structural secret guard: invitation *response* DTOs must never gain a
    // token/password/session-shaped member (wire regressions are caught at
    // compile-adjacent reflection level, before any endpoint test runs).
    [Theory]
    [InlineData(typeof(InvitationPreviewResponse))]
    [InlineData(typeof(InvitationActivationResponse))]
    public void InvitationResponsesCarryNoSecretShapedMember(Type responseType)
    {
        string[] forbidden = ["Token", "Password", "Session", "Secret", "Fingerprint"];
        foreach (var property in responseType.GetProperties())
        {
            foreach (string fragment in forbidden)
            {
                Assert.DoesNotContain(fragment, property.Name, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // Feature 14 stays off unless explicitly enabled: the options type the
    // coordinator binds defaults to disabled under its stable section name.
    [Fact]
    public void InvitationOptionsDefaultToDisabled()
    {
        Assert.Equal("Invitations", InvitationActivationOptions.SectionName);
        Assert.False(new InvitationActivationOptions().Enabled);
        Assert.Equal("Tenancy:SubscriptionEnforcementEnabled", SubscriptionEnforcement.ProposedGateConfigurationKey);
    }
}
