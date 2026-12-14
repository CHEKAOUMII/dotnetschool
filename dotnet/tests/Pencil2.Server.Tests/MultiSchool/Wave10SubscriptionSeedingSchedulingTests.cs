using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 track-3 tests (feature 15, scheduling/ledger disabled by
/// default): the synthetic-only contract seeder, live application of the
/// registry subscription migration twice via the current
/// <see cref="RegistrySchema"/> path (including the optional fourth
/// subscriptions role), and tenant-isolated scheduling rounds with
/// restart-resume. Synthetic data only; every contract date is an explicit
/// test parameter expressed as an offset from a fixed anchor, never an
/// assumed commercial term.
/// </summary>
public sealed class Wave10SubscriptionSeedingSchedulingTests(
    DisposableCluster cluster,
    ITestOutputHelper output) : IClassFixture<DisposableCluster>
{
    private static readonly DateTimeOffset Anchor = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private const string SeedActor = "synthetic-seeder:wave10-tests";
    private const string SeedReason = "synthetic wave10 seed";

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static SyntheticSubscriptionContractSpec Spec(
        Guid tenantId,
        double periodEndDays,
        double graceEndDays,
        double retentionDays) =>
        SyntheticSubscriptionContractSpec.Relative(
            tenantId,
            Anchor,
            TimeSpan.FromDays(-30),
            TimeSpan.FromDays(periodEndDays),
            TimeSpan.FromDays(graceEndDays),
            TimeSpan.FromDays(retentionDays));

    private static SyntheticSubscriptionContractSpec ShortSpec(Guid tenantId) => Spec(tenantId, 10, 20, 90);

    private static SyntheticSubscriptionContractSpec LongSpec(Guid tenantId) => Spec(tenantId, 60, 70, 120);

    private static SubscriptionSchedulingOptions EnabledOptions() => new()
    {
        Enabled = true,
        LedgerEnabled = true,
        Interval = TimeSpan.FromMinutes(5),
    };

    private static async Task<(RegistrySubscriptionStore Store, NpgsqlDataSource Source)>
        CreateDisposedStoreAsync()
    {
        // A disposed source throws on any query attempt, so a code path
        // that returns normally against it provably never touched the store.
        NpgsqlDataSource source = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Username=synthetic;Password=synthetic;Database=synthetic_never").Build();
        await source.DisposeAsync();
        return (new RegistrySubscriptionStore(source), source);
    }

    // ------------------------------------------------------------ seeder pure

    [Fact]
    public void SpecRelativeResolvesOffsetsAgainstCallerAnchor()
    {
        SyntheticSubscriptionContractSpec spec = ShortSpec(
            Guid.Parse("55555555-5555-5555-5555-555555555555"));
        Assert.True(spec.IsSynthetic);
        Assert.Equal(new DateTimeOffset(2025, 12, 2, 0, 0, 0, TimeSpan.Zero), spec.PeriodStartUtc);
        Assert.Equal(new DateTimeOffset(2026, 1, 11, 0, 0, 0, TimeSpan.Zero), spec.PeriodEndUtc);
        Assert.Equal(new DateTimeOffset(2026, 1, 21, 0, 0, 0, TimeSpan.Zero), spec.GraceEndUtc);
        Assert.Equal(new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero), spec.RetentionEndUtc);
    }

    [Fact]
    public void SeederDeterministicOperationIdIsStableAndDateSensitive()
    {
        Guid tenant = Guid.Parse("66666666-6666-6666-6666-666666666666");
        Guid first = SubscriptionContractSeeder.DeterministicOperationId(ShortSpec(tenant));
        Guid second = SubscriptionContractSeeder.DeterministicOperationId(ShortSpec(tenant));
        Assert.Equal(first, second);
        Assert.NotEqual(Guid.Empty, first);
        Assert.NotEqual(
            first,
            SubscriptionContractSeeder.DeterministicOperationId(
                Spec(tenant, 11, 20, 90)));
        Assert.NotEqual(
            first,
            SubscriptionContractSeeder.DeterministicOperationId(
                ShortSpec(Guid.Parse("77777777-7777-7777-7777-777777777777"))));
    }

    [Fact]
    public async Task SeederRejectsUntaggedOrUnmarkedInputBeforeAnyStoreAccess()
    {
        (RegistrySubscriptionStore store, _) = await CreateDisposedStoreAsync();
        var seeder = new SubscriptionContractSeeder(store, new FakeClock(Anchor));
        Guid tenant = Guid.Parse("88888888-8888-8888-8888-888888888888");

        // Untagged spec: refused before the (disposed) store is consulted.
        SyntheticSubscriptionContractSpec untagged = ShortSpec(tenant) with { IsSynthetic = false };
        await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(untagged, SeedActor, SeedReason));

        // Actor without the explicit synthetic marker.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(ShortSpec(tenant), "wave10-tests", SeedReason));

        // Reason without the explicit synthetic marker.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(ShortSpec(tenant), SeedActor, "seed without marker"));

        // Sensitive marker in the reason: refused, and the offending value
        // is never echoed into the exception message.
        ArgumentException sensitive = await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(ShortSpec(tenant), SeedActor, "synthetic password=abc123"));
        Assert.DoesNotContain("abc123", sensitive.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SeederRejectsInvalidSyntheticDateOrderBeforeAnyStoreAccess()
    {
        (RegistrySubscriptionStore store, _) = await CreateDisposedStoreAsync();
        var seeder = new SubscriptionContractSeeder(store, new FakeClock(Anchor));
        Guid tenant = Guid.Parse("99999999-9999-9999-9999-999999999999");

        // Period end not after start.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(Spec(tenant, -30, 20, 90), SeedActor, SeedReason));

        // Grace end not after period end.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(Spec(tenant, 10, 10, 90), SeedActor, SeedReason));

        // Retention end before period start.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            seeder.SeedAsync(Spec(tenant, 10, 20, -31), SeedActor, SeedReason));
    }

    // -------------------------------------------------------- scheduling pure

    [Fact]
    public void SchedulingOptionsDefaultDisabledAndRequireExplicitIntervalWhenEnabled()
    {
        var defaults = new SubscriptionSchedulingOptions();
        Assert.False(defaults.Enabled);
        Assert.False(defaults.LedgerEnabled);
        Assert.False(defaults.IsEffectivelyEnabled);
        Assert.Null(defaults.Interval);
        defaults.ValidateForRegistration();

        var enabledWithoutInterval = new SubscriptionSchedulingOptions
        {
            Enabled = true,
            LedgerEnabled = true,
        };
        Assert.Throws<ArgumentException>(() => enabledWithoutInterval.ValidateForRegistration());

        EnabledOptions().ValidateForRegistration();
    }

    [Fact]
    public async Task SchedulerDisabledVariantsReturnWithoutStoreOrResolverAccess()
    {
        (RegistrySubscriptionStore store, _) = await CreateDisposedStoreAsync();
        var clock = new FakeClock(Anchor);
        var gateOnAdvance = new SubscriptionStateAdvanceService(store, clock, gateEnabled: true);
        var gateOffAdvance = new SubscriptionStateAdvanceService(store, clock, gateEnabled: false);

        // Scheduling switch off.
        var schedulingOff = new SubscriptionStateAdvanceScheduler(
            store, gateOnAdvance,
            new SubscriptionSchedulingOptions { Enabled = false, LedgerEnabled = true, Interval = TimeSpan.FromMinutes(5) });
        SubscriptionAdvanceBatchSummary offSummary = await schedulingOff.RunOnceAsync(null);
        Assert.False(offSummary.GateEnabled);
        Assert.Equal(SubscriptionStateAdvanceScheduler.SchedulingDisabledCode, offSummary.ReasonCode);
        Assert.Empty(offSummary.Outcomes);

        // Scheduling on but ledger disabled: refuses, still zero queries.
        var ledgerOff = new SubscriptionStateAdvanceScheduler(
            store, gateOnAdvance,
            new SubscriptionSchedulingOptions { Enabled = true, LedgerEnabled = false, Interval = TimeSpan.FromMinutes(5) });
        SubscriptionAdvanceBatchSummary ledgerSummary = await ledgerOff.RunOnceAsync(null);
        Assert.False(ledgerSummary.GateEnabled);
        Assert.Equal(SubscriptionStateAdvanceScheduler.LedgerDisabledCode, ledgerSummary.ReasonCode);
        Assert.Empty(ledgerSummary.Outcomes);

        // Both switches on but the advance gate itself off.
        var gateOff = new SubscriptionStateAdvanceScheduler(
            store, gateOffAdvance, EnabledOptions());
        SubscriptionAdvanceBatchSummary gateSummary = await gateOff.RunOnceAsync(null);
        Assert.False(gateSummary.GateEnabled);
        Assert.Equal(SubscriptionStateAdvanceService.GateDisabledCode, gateSummary.ReasonCode);
        Assert.Empty(gateSummary.Outcomes);
    }

    [Fact]
    public async Task RegistrationIsInertWhenDisabledAndAddsHostedServiceOnlyWhenEnabled()
    {
        NpgsqlDataSource source = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Username=synthetic;Password=synthetic;Database=synthetic_never").Build();
        try
        {
            var store = new RegistrySubscriptionStore(source);

            // Disabled (the default): scheduler registers, no hosted service.
            var disabledServices = new ServiceCollection();
            disabledServices.AddSingleton(store);
            disabledServices.AddSubscriptionStateAdvanceScheduling(new SubscriptionSchedulingOptions());
            using ServiceProvider disabledProvider = disabledServices.BuildServiceProvider();
            Assert.NotNull(disabledProvider.GetService<SubscriptionStateAdvanceScheduler>());
            Assert.Empty(disabledProvider.GetServices<IHostedService>());

            // Effectively enabled without an interval: registration fails fast.
            var noIntervalServices = new ServiceCollection();
            noIntervalServices.AddSingleton(store);
            Assert.Throws<ArgumentException>(() =>
                noIntervalServices.AddSubscriptionStateAdvanceScheduling(
                    new SubscriptionSchedulingOptions { Enabled = true, LedgerEnabled = true }));

            // Effectively enabled without a live resolver: also fails fast.
            var noResolverServices = new ServiceCollection();
            noResolverServices.AddSingleton(store);
            Assert.Throws<ArgumentException>(() =>
                noResolverServices.AddSubscriptionStateAdvanceScheduling(EnabledOptions()));

            // Fully enabled: exactly one hosted service of the runner type.
            var enabledServices = new ServiceCollection();
            enabledServices.AddSingleton(store);
            enabledServices.AddSubscriptionStateAdvanceScheduling(
                EnabledOptions(),
                _ => Task.FromResult(TenantOperationalState.Active));
            using ServiceProvider enabledProvider = enabledServices.BuildServiceProvider();
            IHostedService hosted = Assert.Single(enabledProvider.GetServices<IHostedService>());
            Assert.IsType<SubscriptionStateAdvanceHostedService>(hosted);
        }
        finally
        {
            await source.DisposeAsync();
        }
    }

    [Fact]
    public async Task HostedServiceDisabledExitsImmediatelyWithoutStoreAccess()
    {
        (RegistrySubscriptionStore store, _) = await CreateDisposedStoreAsync();
        var clock = new FakeClock(Anchor);
        var scheduler = new SubscriptionStateAdvanceScheduler(
            store,
            new SubscriptionStateAdvanceService(store, clock, gateEnabled: true),
            new SubscriptionSchedulingOptions());
        var hosted = new SubscriptionStateAdvanceHostedService(
            scheduler,
            new SubscriptionSchedulingOptions(),
            operationalResolver: null);

        await hosted.StartAsync(CancellationToken.None);
        await hosted.StopAsync(CancellationToken.None);
    }

    // ------------------------------------------------------------- live SCRAM

    [MultiSchoolPostgreSqlFact]
    public async Task SeedAdvanceAndRestartResumeOverLiveRegistryWithNonDueTenantStable()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyRegistrySchemaTwiceAsync(db.RegistryAdmin);

        Guid tenantDue = await InsertTenantAsync(db.RegistryAdmin, "W10A");
        Guid tenantNotDue = await InsertTenantAsync(db.RegistryAdmin, "W10B");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var clock = new FakeClock(Anchor);
        var store = new RegistrySubscriptionStore(source);
        var seeder = new SubscriptionContractSeeder(store, clock);

        // Seed once: one contract row, one ledger entry, one audit row each.
        SubscriptionContractSeedResult seedDue = await seeder.SeedAsync(
            ShortSpec(tenantDue), SeedActor, SeedReason);
        SubscriptionContractSeedResult seedNotDue = await seeder.SeedAsync(
            LongSpec(tenantNotDue), SeedActor, SeedReason);
        Assert.Equal(SubscriptionSeedStatus.Seeded, seedDue.Status);
        Assert.Equal(SubscriptionSeedStatus.Seeded, seedNotDue.Status);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantNotDue));
        string dueTipAfterSeed = (await store.GetLedgerAsync(tenantDue))[0].EntryFingerprint;
        string notDueTipAfterSeed = (await store.GetLedgerAsync(tenantNotDue))[0].EntryFingerprint;

        // Repeat the identical seeds: no new rows, chain tip unchanged.
        SubscriptionContractSeedResult repeatDue = await seeder.SeedAsync(
            ShortSpec(tenantDue), SeedActor, SeedReason);
        SubscriptionContractSeedResult repeatNotDue = await seeder.SeedAsync(
            LongSpec(tenantNotDue), SeedActor, SeedReason);
        Assert.Equal(SubscriptionSeedStatus.AlreadySeeded, repeatDue.Status);
        Assert.Equal(SubscriptionSeedStatus.AlreadySeeded, repeatNotDue.Status);
        Assert.Equal(seedDue.OperationId, repeatDue.OperationId);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantNotDue));
        Assert.Equal(dueTipAfterSeed, (await store.GetLedgerAsync(tenantDue))[0].EntryFingerprint);
        Assert.Equal(notDueTipAfterSeed, (await store.GetLedgerAsync(tenantNotDue))[0].EntryFingerprint);
        Assert.Equal(1, await AuditCountAsync(db.RegistryAdmin, tenantDue, seedDue.OperationId));
        Assert.True(SubscriptionLedgerChain.Verify(await store.GetLedgerAsync(tenantDue)).IsValid);

        // A conflicting spec (different period end) never overwrites.
        SubscriptionContractSeedResult conflict = await seeder.SeedAsync(
            Spec(tenantDue, 11, 20, 90), SeedActor, SeedReason);
        Assert.Equal(SubscriptionSeedStatus.Conflict, conflict.Status);
        Assert.Equal(SubscriptionContractSeeder.SeedConflictCode, conflict.ReasonCode);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        RegistrySubscriptionRecord? storedDue = await store.GetAsync(tenantDue);
        Assert.NotNull(storedDue);
        Assert.Equal(1L, storedDue.Revision);
        Assert.Equal(Anchor.AddDays(10), storedDue.PeriodEndUtc);

        var advance = new SubscriptionStateAdvanceService(store, clock, gateEnabled: true);
        var enabledScheduler = new SubscriptionStateAdvanceScheduler(store, advance, EnabledOptions());

        // Clock reaches the due tenant's grace window; refused schedulers
        // (scheduling off / ledger off) must change nothing.
        clock.Now = Anchor.AddDays(15);
        var ledgerOffScheduler = new SubscriptionStateAdvanceScheduler(
            store, advance,
            new SubscriptionSchedulingOptions { Enabled = true, LedgerEnabled = false, Interval = TimeSpan.FromMinutes(5) });
        SubscriptionAdvanceBatchSummary ledgerOff = await ledgerOffScheduler.RunOnceAsync(
            _ => Task.FromResult(TenantOperationalState.Active));
        Assert.Equal(SubscriptionStateAdvanceScheduler.LedgerDisabledCode, ledgerOff.ReasonCode);
        Assert.Empty(ledgerOff.Outcomes);
        Assert.Equal(SubscriptionState.Active, (await store.GetAsync(tenantDue))!.StoredState);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantDue));

        // Enabled tick: due tenant advances Active->Grace, not-due stable.
        SubscriptionAdvanceBatchSummary tick = await enabledScheduler.RunOnceAsync(
            _ => Task.FromResult(TenantOperationalState.Active));
        Assert.True(tick.GateEnabled);
        Assert.Contains(tick.Outcomes, o => o.TenantId == tenantDue
            && o.Decision == SubscriptionAdvanceDecisionKind.Advance);
        Assert.Contains(tick.Outcomes, o => o.TenantId == tenantNotDue
            && o.Decision == SubscriptionAdvanceDecisionKind.NoOp);
        Assert.Equal(SubscriptionState.Grace, (await store.GetAsync(tenantDue))!.StoredState);
        Assert.Equal(SubscriptionState.Active, (await store.GetAsync(tenantNotDue))!.StoredState);
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantNotDue));
        Assert.True(SubscriptionLedgerChain.Verify(await store.GetLedgerAsync(tenantDue)).IsValid);
        string dueTipAfterGrace = (await store.GetLedgerAsync(tenantDue))[^1].EntryFingerprint;

        // Immediate re-tick: no-op, no duplicate ledger entries.
        SubscriptionAdvanceBatchSummary retick = await enabledScheduler.RunOnceAsync(
            _ => Task.FromResult(TenantOperationalState.Active));
        Assert.Contains(retick.Outcomes, o => o.TenantId == tenantDue
            && o.Decision == SubscriptionAdvanceDecisionKind.NoOp);
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(dueTipAfterGrace, (await store.GetLedgerAsync(tenantDue))[^1].EntryFingerprint);

        // Simulated restart: brand-new source/store/services over the same
        // registry resume without appending anything.
        await using NpgsqlDataSource restartedSource =
            new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var restartedStore = new RegistrySubscriptionStore(restartedSource);
        var restartedScheduler = new SubscriptionStateAdvanceScheduler(
            restartedStore,
            new SubscriptionStateAdvanceService(restartedStore, clock, gateEnabled: true),
            EnabledOptions());
        await restartedScheduler.RunOnceAsync(_ => Task.FromResult(TenantOperationalState.Active));
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantNotDue));
        Assert.Equal(dueTipAfterGrace, (await restartedStore.GetLedgerAsync(tenantDue))[^1].EntryFingerprint);
        Assert.True(SubscriptionLedgerChain.Verify(await restartedStore.GetLedgerAsync(tenantDue)).IsValid);

        // Past the grace end: Grace->ReadOnly exactly once; the not-due
        // tenant remains Active with its single seed entry throughout.
        clock.Now = Anchor.AddDays(25);
        await restartedScheduler.RunOnceAsync(_ => Task.FromResult(TenantOperationalState.Active));
        Assert.Equal(SubscriptionState.ReadOnly, (await restartedStore.GetAsync(tenantDue))!.StoredState);
        Assert.Equal(3, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(SubscriptionState.Active, (await restartedStore.GetAsync(tenantNotDue))!.StoredState);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantNotDue));
        Assert.True(SubscriptionLedgerChain.Verify(await restartedStore.GetLedgerAsync(tenantDue)).IsValid);
        string dueTipAfterReadOnly = (await restartedStore.GetLedgerAsync(tenantDue))[^1].EntryFingerprint;

        // Second restart + tick: still no duplicates.
        await using NpgsqlDataSource restarted2Source =
            new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var restarted2Store = new RegistrySubscriptionStore(restarted2Source);
        var restarted2Scheduler = new SubscriptionStateAdvanceScheduler(
            restarted2Store,
            new SubscriptionStateAdvanceService(restarted2Store, clock, gateEnabled: true),
            EnabledOptions());
        await restarted2Scheduler.RunOnceAsync(_ => Task.FromResult(TenantOperationalState.Active));
        Assert.Equal(3, await LedgerCountAsync(db.RegistryAdmin, tenantDue));
        Assert.Equal(dueTipAfterReadOnly, (await restarted2Store.GetLedgerAsync(tenantDue))[^1].EntryFingerprint);
        Assert.True(SubscriptionLedgerChain.Verify(await restarted2Store.GetLedgerAsync(tenantDue)).IsValid);
        output.WriteLine("Seed -> advance -> restart-resume completed with stable non-due tenant.");
    }

    [MultiSchoolPostgreSqlFact]
    public async Task SchedulerIsolatesOneTenantResolverFailureAndResumesAfterRestart()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyRegistrySchemaTwiceAsync(db.RegistryAdmin);

        Guid tenantD = await InsertTenantAsync(db.RegistryAdmin, "W10D");
        Guid tenantE = await InsertTenantAsync(db.RegistryAdmin, "W10E");
        Guid tenantF = await InsertTenantAsync(db.RegistryAdmin, "W10F");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var clock = new FakeClock(Anchor);
        var store = new RegistrySubscriptionStore(source);
        var seeder = new SubscriptionContractSeeder(store, clock);
        await seeder.SeedAsync(ShortSpec(tenantD), SeedActor, SeedReason);
        await seeder.SeedAsync(ShortSpec(tenantE), SeedActor, SeedReason);
        await seeder.SeedAsync(LongSpec(tenantF), SeedActor, SeedReason);

        // All three are past or near their bounds at +25d: D and E due
        // (ReadOnly), F stable. The resolver fails for E only.
        clock.Now = Anchor.AddDays(25);
        var scheduler = new SubscriptionStateAdvanceScheduler(
            store,
            new SubscriptionStateAdvanceService(store, clock, gateEnabled: true),
            EnabledOptions());
        SubscriptionAdvanceBatchSummary tick = await scheduler.RunOnceAsync(tenantId =>
            tenantId == tenantE
                ? Task.FromException<TenantOperationalState>(
                    new InvalidOperationException("synthetic resolver failure for one tenant"))
                : Task.FromResult(TenantOperationalState.Active));

        Assert.Contains(tick.Outcomes, o => o.TenantId == tenantD
            && o.Decision == SubscriptionAdvanceDecisionKind.Advance);
        Assert.Contains(tick.Outcomes, o => o.TenantId == tenantE
            && o.ReasonCode == SubscriptionStateAdvanceScheduler.AdvanceFailedCode);
        Assert.Contains(tick.Outcomes, o => o.TenantId == tenantF
            && o.Decision == SubscriptionAdvanceDecisionKind.NoOp);
        Assert.Equal(SubscriptionState.ReadOnly, (await store.GetAsync(tenantD))!.StoredState);
        Assert.Equal(SubscriptionState.Active, (await store.GetAsync(tenantE))!.StoredState);
        Assert.Equal(SubscriptionState.Active, (await store.GetAsync(tenantF))!.StoredState);
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantD));
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantE));
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantF));
        string tipD = (await store.GetLedgerAsync(tenantD))[^1].EntryFingerprint;

        // Restart with a healthy resolver: E resumes and advances once;
        // D is not re-appended; F stays stable.
        await using NpgsqlDataSource restartedSource =
            new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        var restartedStore = new RegistrySubscriptionStore(restartedSource);
        var restartedScheduler = new SubscriptionStateAdvanceScheduler(
            restartedStore,
            new SubscriptionStateAdvanceService(restartedStore, clock, gateEnabled: true),
            EnabledOptions());
        SubscriptionAdvanceBatchSummary resumed = await restartedScheduler.RunOnceAsync(
            _ => Task.FromResult(TenantOperationalState.Active));
        Assert.Contains(resumed.Outcomes, o => o.TenantId == tenantE
            && o.Decision == SubscriptionAdvanceDecisionKind.Advance);
        Assert.Equal(SubscriptionState.ReadOnly, (await restartedStore.GetAsync(tenantE))!.StoredState);
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantE));
        Assert.Equal(2, await LedgerCountAsync(db.RegistryAdmin, tenantD));
        Assert.Equal(tipD, (await restartedStore.GetLedgerAsync(tenantD))[^1].EntryFingerprint);
        Assert.Equal(1, await LedgerCountAsync(db.RegistryAdmin, tenantF));
        Assert.Equal(SubscriptionState.Active, (await restartedStore.GetAsync(tenantF))!.StoredState);
        Assert.True(SubscriptionLedgerChain.Verify(await restartedStore.GetLedgerAsync(tenantD)).IsValid);
        Assert.True(SubscriptionLedgerChain.Verify(await restartedStore.GetLedgerAsync(tenantE)).IsValid);
        Assert.True(SubscriptionLedgerChain.Verify(await restartedStore.GetLedgerAsync(tenantF)).IsValid);
    }

    [MultiSchoolPostgreSqlFact]
    public async Task RegistrySchemaMigrationIsRepeatableAndFourthSubscriptionsRoleIsLeastPrivilege()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        long contractsBefore = await TotalContractsAsync(db.RegistryAdmin);

        // The current coordinator-owned path, applied twice in a row on
        // the live registry: idempotent and data-preserving.
        await ApplyRegistrySchemaTwiceAsync(db.RegistryAdmin);
        Assert.Equal(contractsBefore, await TotalContractsAsync(db.RegistryAdmin));

        string suffix = Guid.NewGuid().ToString("N")[..8].ToLowerInvariant();
        string routerRole = "p2w10rtr_" + suffix;
        string appenderRole = "p2w10app_" + suffix;
        string supportRole = "p2w10sup_" + suffix;
        string subscriptionsRole = "p2w10sub_" + suffix;
        string subscriptionsPassword = "Synthetic-" + Guid.NewGuid().ToString("N") + "!9a";
        string[] roles = [routerRole, appenderRole, supportRole, subscriptionsRole];
        try
        {
            foreach (string role in roles)
            {
                string password = role == subscriptionsRole
                    ? subscriptionsPassword
                    : "Synthetic-" + Guid.NewGuid().ToString("N") + "!9a";
                await ExecuteAsync(
                    db.RegistryAdmin,
                    $"CREATE ROLE {QuoteIdentifier(role)} LOGIN PASSWORD {QuoteLiteral(password)}");
            }

            await ExecuteAsync(
                db.RegistryAdmin,
                $"GRANT CONNECT ON DATABASE {QuoteIdentifier(db.RegistryDatabaseName)} TO {QuoteIdentifier(subscriptionsRole)}");

            await using (var connection = new NpgsqlConnection(db.RegistryAdmin))
            {
                await connection.OpenAsync();
                await RegistrySchema.GrantAsync(
                    connection, routerRole, appenderRole, supportRole,
                    subscriptions: subscriptionsRole);
            }

            Assert.True(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.tenant_subscriptions", "SELECT"));
            Assert.True(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.tenant_subscriptions", "INSERT"));
            Assert.True(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.tenant_subscriptions", "UPDATE"));
            Assert.False(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.tenant_subscriptions", "DELETE"));
            Assert.True(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.subscription_ledger", "SELECT"));
            Assert.True(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.subscription_ledger", "INSERT"));
            Assert.False(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.subscription_ledger", "UPDATE"));
            Assert.False(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.subscription_ledger", "DELETE"));
            Assert.False(await HasTablePrivilegeAsync(db.RegistryAdmin, subscriptionsRole, "registry.tenants", "SELECT"));

            // Live connection as the fourth role: ledger/contracts readable,
            // tenants routing table refused by PostgreSQL itself.
            var builder = new NpgsqlConnectionStringBuilder(db.RegistryAdmin)
            {
                Username = subscriptionsRole,
                Password = subscriptionsPassword,
                Pooling = false,
            };
            await using var roleConnection = new NpgsqlConnection(builder.ConnectionString);
            await roleConnection.OpenAsync();
            await using var countCommand = roleConnection.CreateCommand();
            countCommand.CommandText = "SELECT count(*) FROM registry.tenant_subscriptions";
            object? count = await countCommand.ExecuteScalarAsync();
            Assert.NotNull(count);

            await using var tenantsCommand = roleConnection.CreateCommand();
            tenantsCommand.CommandText = "SELECT tenant_id FROM registry.tenants LIMIT 1";
            PostgresException denied = await Assert.ThrowsAsync<PostgresException>(
                () => tenantsCommand.ExecuteScalarAsync());
            Assert.Equal("42501", denied.SqlState);
        }
        finally
        {
            // Best-effort role cleanup; the disposable lab cluster is also
            // destroyed wholesale by the fixture, but roles are cluster-wide.
            foreach (string role in roles)
            {
                try
                {
                    await ExecuteAsync(db.RegistryAdmin, $"DROP ROLE IF EXISTS {QuoteIdentifier(role)}");
                }
                catch (PostgresException)
                {
                    // Lab is disposable; a leftover synthetic role dies with it.
                }
            }
        }
    }

    // ------------------------------------------------------------ PG helpers

    private static async Task ApplyRegistrySchemaTwiceAsync(string registryConnectionString)
    {
        await using var connection = new NpgsqlConnection(registryConnectionString);
        await connection.OpenAsync();
        await RegistrySchema.MigrateAsync(connection);
        await RegistrySchema.MigrateAsync(connection);
    }

    private static async Task<Guid> InsertTenantAsync(string connectionString, string loginCodePrefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic wave10 school', 'Active',
                    @cluster_id, @database_name, 'vault://synthetic-wave10')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "w10-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "w10_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

    private static async Task<long> LedgerCountAsync(string connectionString, Guid tenantId) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.subscription_ledger WHERE tenant_id = @tenant_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId }), CultureInfo.InvariantCulture);

    private static async Task<long> AuditCountAsync(string connectionString, Guid tenantId, Guid operationId) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND operation_id = @operation_id",
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId }), CultureInfo.InvariantCulture);

    private static async Task<long> TotalContractsAsync(string connectionString) =>
        Convert.ToInt64(await ExecuteScalarAsync(
            connectionString,
            "SELECT count(*) FROM registry.tenant_subscriptions"), CultureInfo.InvariantCulture);

    private static async Task<bool> HasTablePrivilegeAsync(
        string connectionString, string role, string table, string privilege) =>
        (bool)(await ExecuteScalarAsync(
            connectionString,
            "SELECT has_table_privilege(@role, @table, @privilege)",
            new NpgsqlParameter("role", NpgsqlDbType.Text) { Value = role },
            new NpgsqlParameter("table", NpgsqlDbType.Text) { Value = table },
            new NpgsqlParameter("privilege", NpgsqlDbType.Text) { Value = privilege }))!;

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string QuoteLiteral(string literal) =>
        "'" + literal.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static async Task<object?> ExecuteScalarAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        return await command.ExecuteScalarAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only synthetic DDL with fixture-generated quoted identifiers/literals; values are parameterized elsewhere.")]
    private static async Task ExecuteAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }
}
