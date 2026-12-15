// Wave-10 subscription state-advance scheduling (feature 15): the
// registration + background-runner seam that wave 9 deliberately left
// unwired. SubscriptionStateAdvanceService existed with a batch entry point
// but nothing scheduled it and no live per-tenant operational resolver was
// supplied. This file supplies both pieces, DISABLED BY DEFAULT:
//
//   * SubscriptionSchedulingOptions.Enabled defaults to false (absent
//     configuration key = today's behaviour, zero store queries).
//   * Even with scheduling enabled, LedgerEnabled must also be explicitly
//     true (the wave-9 ledger must be migrated and contracts seeded first);
//     otherwise every run refuses with SubscriptionLedgerDisabled and makes
//     zero store queries. This component never flips ledgerEnabled in any
//     shared composition — that remains a coordinator decision.
//   * The interval is never assumed: an enabled scheduler requires an
//     explicit positive Interval from the coordinator.
//
// One tick enumerates stored contracts, then advances each tenant
// independently with live context: the operational state is resolved fresh
// per tenant (the caller-supplied resolver — coordinator-owned, e.g. backed
// by TenantRouter) and the contract is re-read live inside
// AdvanceTenantAsync. A failure for one tenant (including the resolver
// throwing for that tenant) is reported for that tenant only and never
// stops the rest of the tick; no tenant is assumed to be first or last.
// After a restart the same deterministic operation ids make re-runs
// no-ops, so resume appends no duplicate ledger entries.
//
// Nothing here is registered by this file: AddSubscriptionStateAdvance*
// is called only by the coordinator's composition (TenantHosting/Program),
// which this track must not touch.
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Coordinator-supplied switches for subscription state-advance scheduling.
/// Every flag defaults to off and the interval defaults to null (unset):
/// an absent configuration section therefore changes no behaviour.
/// </summary>
public sealed class SubscriptionSchedulingOptions
{
    /// <summary>
    /// Proposed configuration key for scheduling (coordinator binds it;
    /// absent = disabled). This track changes no configuration file.
    /// </summary>
    public const string ConfigurationKey = "Tenancy:SubscriptionSchedulingEnabled";

    /// <summary>
    /// Proposed configuration key for the ledger prerequisite (absent =
    /// disabled). Scheduling refuses to run while this is false.
    /// </summary>
    public const string LedgerConfigurationKey = "Tenancy:SubscriptionLedgerEnabled";

    /// <summary>Master scheduling switch. Default false.</summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Ledger prerequisite switch. Default false. Scheduling (and therefore
    /// any ledger write by the background cycle) refuses to run until the
    /// coordinator has migrated the ledger, seeded contracts, and set this.
    /// </summary>
    public bool LedgerEnabled { get; init; }

    /// <summary>
    /// Tick interval for the hosted runner. Null = unset; an effectively
    /// enabled scheduler requires an explicit positive value — no cadence
    /// is assumed by this component.
    /// </summary>
    public TimeSpan? Interval { get; init; }

    /// <summary>True only when both switches are explicitly on.</summary>
    public bool IsEffectivelyEnabled => Enabled && LedgerEnabled;

    /// <summary>
    /// Registration-time validation: an effectively enabled scheduler must
    /// carry an explicit positive interval. A disabled scheduler is always
    /// registrable (it refuses at run time without touching the store).
    /// </summary>
    public void ValidateForRegistration()
    {
        if (IsEffectivelyEnabled && (Interval is null || Interval.Value <= TimeSpan.Zero))
        {
            throw new ArgumentException(
                "Subscription scheduling requires an explicit positive Interval when enabled; no cadence is assumed.",
                nameof(Interval));
        }
    }
}

/// <summary>
/// Runs subscription state-advance ticks tenant by tenant. Refuses with
/// zero store queries unless scheduling is enabled, the ledger is enabled,
/// and the underlying advance service gate is on. Per-tenant failures are
/// isolated into that tenant's outcome; cancellation always propagates.
/// </summary>
public sealed class SubscriptionStateAdvanceScheduler
{
    /// <summary>Batch reason code while scheduling itself is disabled.</summary>
    public const string SchedulingDisabledCode = "SubscriptionSchedulingDisabled";

    /// <summary>Batch reason code while the ledger prerequisite is off.</summary>
    public const string LedgerDisabledCode = "SubscriptionLedgerDisabled";

    /// <summary>Batch reason code for a completed tick.</summary>
    public const string TickCompletedCode = "SubscriptionSchedulingTickCompleted";

    /// <summary>Per-tenant reason code when that tenant's advance failed.</summary>
    public const string AdvanceFailedCode = "SubscriptionAdvanceFailed";

    private readonly RegistrySubscriptionStore _store;
    private readonly SubscriptionStateAdvanceService _advance;
    private readonly SubscriptionSchedulingOptions _options;

    public SubscriptionStateAdvanceScheduler(
        RegistrySubscriptionStore store,
        SubscriptionStateAdvanceService advance,
        SubscriptionSchedulingOptions options)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(advance);
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _advance = advance;
        _options = options;
    }

    /// <summary>The options this scheduler runs under.</summary>
    public SubscriptionSchedulingOptions Options => _options;

    /// <summary>
    /// True only when scheduling + ledger are enabled and the advance
    /// service gate is on. Any false input refuses the tick before any
    /// store access.
    /// </summary>
    public bool IsEnabled => _options.IsEffectivelyEnabled && _advance.GateEnabled;

    /// <summary>
    /// One scheduling tick. When disabled (any prerequisite off) this
    /// returns before touching the store or the resolver. When enabled it
    /// enumerates contracts once, then per tenant — in enumeration order,
    /// with no first/last assumption — resolves the live operational state
    /// and advances that tenant from a live re-read. A tenant whose
    /// resolver or advance throws yields a failed outcome for that tenant
    /// only; the remaining tenants still run.
    /// </summary>
    public async Task<SubscriptionAdvanceBatchSummary> RunOnceAsync(
        Func<Guid, Task<TenantOperationalState>>? operationalResolver,
        CancellationToken ct = default)
    {
        if (!_options.Enabled)
        {
            return Disabled(SchedulingDisabledCode);
        }

        if (!_options.LedgerEnabled)
        {
            return Disabled(LedgerDisabledCode);
        }

        if (!_advance.GateEnabled)
        {
            return Disabled(SubscriptionStateAdvanceService.GateDisabledCode);
        }

        ArgumentNullException.ThrowIfNull(operationalResolver);
        ct.ThrowIfCancellationRequested();

        IReadOnlyList<RegistrySubscriptionRecord> contracts =
            await _store.ListContractsAsync(ct).ConfigureAwait(false);
        var outcomes = new List<SubscriptionAdvanceOutcome>(contracts.Count);
        foreach (RegistrySubscriptionRecord record in contracts)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Live per-tenant context: resolved fresh for this tenant
                // on this tick, never cached across tenants or ticks. The
                // commercial advance itself is applied identically for
                // every operational state (it grants nothing by itself).
                _ = await operationalResolver(record.TenantId).ConfigureAwait(false);
                outcomes.Add(await _advance.AdvanceTenantAsync(record.TenantId, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Per-tenant isolation: report and continue with the rest.
                outcomes.Add(new SubscriptionAdvanceOutcome(
                    record.TenantId, SubscriptionAdvanceDecisionKind.NoOp,
                    AlreadyApplied: false, RetentionPassed: false,
                    ReasonCode: AdvanceFailedCode));
            }
        }

        return new SubscriptionAdvanceBatchSummary(
            GateEnabled: true, Outcomes: outcomes, ReasonCode: TickCompletedCode);
    }

    private static SubscriptionAdvanceBatchSummary Disabled(string reasonCode) =>
        new(GateEnabled: false, Outcomes: [], ReasonCode: reasonCode);
}

/// <summary>
/// Background runner for the scheduler. Registered by
/// <see cref="SubscriptionSchedulingExtensions"/> only when scheduling is
/// effectively enabled; when disabled its ExecuteAsync returns immediately
/// and touches nothing. Tick failures are logged by exception type name
/// only (store errors may embed connection details) and retried next tick.
/// </summary>
public sealed class SubscriptionStateAdvanceHostedService : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogTickFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "SubscriptionAdvanceTickFailed"),
            "Subscription state-advance tick failed ({ErrorType}). Retrying next cycle.");

    private readonly SubscriptionStateAdvanceScheduler _scheduler;
    private readonly SubscriptionSchedulingOptions _options;
    private readonly Func<Guid, Task<TenantOperationalState>>? _operationalResolver;
    private readonly ILogger<SubscriptionStateAdvanceHostedService>? _logger;

    public SubscriptionStateAdvanceHostedService(
        SubscriptionStateAdvanceScheduler scheduler,
        SubscriptionSchedulingOptions options,
        Func<Guid, Task<TenantOperationalState>>? operationalResolver,
        ILogger<SubscriptionStateAdvanceHostedService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(options);
        _scheduler = scheduler;
        _options = options;
        _operationalResolver = operationalResolver;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.IsEffectivelyEnabled)
        {
            return;
        }

        // ValidateForRegistration guarantees a positive interval here when
        // registered through the extension; a directly-constructed hosted
        // service with no interval still refuses to guess a cadence.
        if (_options.Interval is null || _options.Interval.Value <= TimeSpan.Zero
            || _operationalResolver is null)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _scheduler.RunOnceAsync(_operationalResolver, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    LogTickFailure(_logger, ex.GetType().Name, null);
                }
            }

            try
            {
                await Task.Delay(_options.Interval.Value, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}

/// <summary>
/// Coordinator composition seam for subscription scheduling. Registers the
/// options, the advance service (gate mirrors the options, so the hosted
/// cycle can never run ahead of the ledger prerequisite as wired here),
/// and the scheduler. The hosted service is registered only when
/// scheduling is effectively enabled AND an explicit interval and live
/// per-tenant operational resolver are supplied; in every other case
/// registration is inert (RunOnce refuses without store access) and no
/// hosted service is added. This track does not call this extension from
/// any shared composition file.
/// </summary>
public static class SubscriptionSchedulingExtensions
{
    /// <summary>
    /// Registers subscription state-advance scheduling under
    /// <paramref name="options"/>. Requires a
    /// <see cref="RegistrySubscriptionStore"/> in DI (TenantHosting already
    /// registers one). <paramref name="operationalResolver"/> supplies each
    /// tenant's live operational state per tick; it is required only when
    /// scheduling is effectively enabled.
    /// </summary>
    public static IServiceCollection AddSubscriptionStateAdvanceScheduling(
        this IServiceCollection services,
        SubscriptionSchedulingOptions options,
        Func<Guid, Task<TenantOperationalState>>? operationalResolver = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.ValidateForRegistration();
        if (options.IsEffectivelyEnabled && operationalResolver is null)
        {
            throw new ArgumentException(
                "Subscription scheduling requires a live per-tenant operational resolver when enabled.",
                nameof(operationalResolver));
        }

        services.AddSingleton(options);
        services.AddSingleton<SubscriptionStateAdvanceService>(sp => new SubscriptionStateAdvanceService(
            sp.GetRequiredService<RegistrySubscriptionStore>(),
            sp.GetService<TimeProvider>(),
            gateEnabled: options.IsEffectivelyEnabled));
        services.AddSingleton<SubscriptionStateAdvanceScheduler>(sp => new SubscriptionStateAdvanceScheduler(
            sp.GetRequiredService<RegistrySubscriptionStore>(),
            sp.GetRequiredService<SubscriptionStateAdvanceService>(),
            options));

        if (options.IsEffectivelyEnabled)
        {
            services.AddSingleton<IHostedService>(sp => new SubscriptionStateAdvanceHostedService(
                sp.GetRequiredService<SubscriptionStateAdvanceScheduler>(),
                options,
                operationalResolver,
                sp.GetService<ILogger<SubscriptionStateAdvanceHostedService>>()));
        }

        return services;
    }
}
