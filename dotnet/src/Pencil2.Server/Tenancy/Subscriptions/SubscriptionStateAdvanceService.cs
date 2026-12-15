// Wave-9 background subscription state cycle (feature 15): materializes the
// date-derived lifecycle transition into the stored contract, once, with a
// ledger entry + audit row in the same transaction.
//
// Scope discipline: this job derives transitions ONLY from the stored
// contract dates (period end / grace end) through the single isolated
// derivation in SubscriptionDecisionIsolated. It invents no commercial
// value: no grace length, retention length, price or limit is assumed, and
// passing the retention date never deletes or archives anything (the job
// only reports it; retention handling stays an operator procedure).
//
// DISABLED BY DEFAULT: with gateEnabled false the batch entry point makes
// zero store queries and returns a GateDisabled summary, mirroring
// SubscriptionWriteGate/TenantRouter parity. The coordinator owns the
// scheduling (TenantBackgroundJobRunner per tenant) and supplies each
// tenant's live operational state; commercial advancement itself does not
// depend on it (a suspended tenant's contract still ages), and advancing
// never touches operational status, sessions or access_generation.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>What the pure planner decided for one stored contract.</summary>
public enum SubscriptionAdvanceDecisionKind
{
    /// <summary>Nothing to materialize (inside period, already restricted, or not due).</summary>
    NoOp,

    /// <summary>Stored state should advance to <see cref="SubscriptionAdvancePlan.ToState"/>.</summary>
    Advance,

    /// <summary>Contract dates are invalid/unknown; fail closed, touch nothing.</summary>
    InvalidContract,
}

/// <summary>
/// Result of planning one tenant's background advance at an injected
/// instant. <see cref="OperationId"/> is deterministic (tenant + transition
/// + contract bounds), so a retried or repeated cycle converges on the same
/// idempotent operation instead of minting new history. It is
/// <see cref="Guid.Empty"/> unless the decision is <see cref="SubscriptionAdvanceDecisionKind.Advance"/>.
/// </summary>
public sealed record SubscriptionAdvancePlan(
    Guid TenantId,
    SubscriptionAdvanceDecisionKind Decision,
    SubscriptionState FromState,
    SubscriptionState? ToState,
    Guid OperationId,
    bool RetentionPassed,
    string ReasonCode)
{
    /// <summary>Always false: advancing (or passing retention) never deletes data.</summary>
    public bool DeletesDataAutomatically => false;
}

/// <summary>
/// Pure planner for the background cycle. Forward-only: it advances a stored
/// Active/Grace contract when the injected instant has reached the period
/// end (into Grace while inside the grace window, into ReadOnly after it),
/// and never widens, reactivates or deletes anything. Invalid contracts
/// (including stored Grace without a grace end — wave-7 S4) yield
/// <see cref="SubscriptionAdvanceDecisionKind.InvalidContract"/> and no
/// mutation. Dates are normalized to UTC; no value is assumed beyond the
/// stored contract itself.
/// </summary>
public static class SubscriptionStateAdvancePlanner
{
    /// <summary>Plans the advance for one stored record at <paramref name="nowUtc"/>.</summary>
    public static SubscriptionAdvancePlan Plan(RegistrySubscriptionRecord record, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(record);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        bool retentionPassed = record.RetentionEndUtc.HasValue && now >= record.RetentionEndUtc.Value;

        SubscriptionSnapshotIsolated? snapshot = record.ToIsolatedSnapshot();
        if (snapshot is null)
        {
            // Dateless contract: Unknown by definition (fail-closed).
            return new SubscriptionAdvancePlan(
                record.TenantId, SubscriptionAdvanceDecisionKind.InvalidContract,
                record.StoredState, ToState: null, OperationId: Guid.Empty,
                retentionPassed, "SubscriptionStateUnknown");
        }

        SubscriptionDecisionResultIsolated evaluated = SubscriptionDecisionIsolated.Evaluate(
            now, TenantOperationalState.Active, snapshot, SubscriptionOperationKind.BackgroundWrite);
        SubscriptionState effective = evaluated.EffectiveSubscriptionState;

        if (effective == SubscriptionState.Unknown)
        {
            // Invalid stored contract (bad date order, Grace without end...).
            return new SubscriptionAdvancePlan(
                record.TenantId, SubscriptionAdvanceDecisionKind.InvalidContract,
                record.StoredState, ToState: null, OperationId: Guid.Empty,
                retentionPassed, "SubscriptionContractInvalid");
        }

        if (now < record.PeriodEndUtc!.Value)
        {
            // Inside the period (or before its start): the stored state is
            // already authoritative; a stored Grace early-warning and a
            // stored restriction both stay as they are.
            return new SubscriptionAdvancePlan(
                record.TenantId, SubscriptionAdvanceDecisionKind.NoOp,
                record.StoredState, ToState: null, OperationId: Guid.Empty,
                retentionPassed, effective == SubscriptionState.NotStarted
                    ? "SubscriptionNotStarted"
                    : "SubscriptionInsidePeriod");
        }

        // At/past the period end the isolated derivation yields Grace
        // (inside the grace window) or ReadOnly (after it, or no grace).
        if (effective is not (SubscriptionState.Grace or SubscriptionState.ReadOnly))
        {
            return new SubscriptionAdvancePlan(
                record.TenantId, SubscriptionAdvanceDecisionKind.NoOp,
                record.StoredState, ToState: null, OperationId: Guid.Empty,
                retentionPassed, "SubscriptionInsidePeriod");
        }

        if (record.StoredState == effective
            || (effective == SubscriptionState.ReadOnly
                && record.StoredState == SubscriptionState.Expired))
        {
            return new SubscriptionAdvancePlan(
                record.TenantId, SubscriptionAdvanceDecisionKind.NoOp,
                record.StoredState, ToState: null, OperationId: Guid.Empty,
                retentionPassed, "SubscriptionAdvanceNotDue");
        }

        return new SubscriptionAdvancePlan(
            record.TenantId, SubscriptionAdvanceDecisionKind.Advance,
            record.StoredState, effective,
            DeterministicOperationId(record, effective),
            retentionPassed, "SubscriptionStateAdvanced");
    }

    /// <summary>
    /// Stable operation id for one materialized transition: SHA-256 over
    /// tenant, from/to states and the period/grace bounds, truncated to a
    /// Guid. Re-running the cycle for the same transition reuses the id, so
    /// the ledger's unique operation constraint turns repeats into replays.
    /// </summary>
    public static Guid DeterministicOperationId(RegistrySubscriptionRecord record, SubscriptionState toState)
    {
        ArgumentNullException.ThrowIfNull(record);
        var builder = new StringBuilder(256);
        builder.Append("subscription-state-advance-v1|tenant=")
            .Append(record.TenantId.ToString("D", CultureInfo.InvariantCulture));
        builder.Append("|from=").Append(record.StoredState.ToString());
        builder.Append("|to=").Append(toState.ToString());
        builder.Append("|start=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(record.PeriodStartUtc));
        builder.Append("|end=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(record.PeriodEndUtc));
        builder.Append("|grace=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(record.GraceEndUtc));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        return new Guid(guidBytes);
    }
}

/// <summary>Per-tenant outcome of one background advance attempt.</summary>
public sealed record SubscriptionAdvanceOutcome(
    Guid TenantId,
    SubscriptionAdvanceDecisionKind Decision,
    bool AlreadyApplied,
    bool RetentionPassed,
    string ReasonCode)
{
    public bool DeletesDataAutomatically => false;
}

/// <summary>
/// Summary of one background batch. When the gate is disabled the summary
/// is the fixed <see cref="SubscriptionStateAdvanceService.GateDisabledCode"/>
/// result with no outcomes and no store queries were made.
/// </summary>
public sealed record SubscriptionAdvanceBatchSummary(
    bool GateEnabled,
    IReadOnlyList<SubscriptionAdvanceOutcome> Outcomes,
    string ReasonCode);

/// <summary>
/// Applies <see cref="SubscriptionStateAdvancePlanner"/> plans to the
/// registry store: per due tenant, one revision-guarded contract update +
/// ledger entry (StateAdvanced) + audit row
/// (<c>subscription.state-advanced</c>) in a single transaction. A tenant
/// whose contract is invalid or not due is reported, never mutated; a
/// per-tenant failure does not stop the rest of the batch. Not registered
/// anywhere by this track — the coordinator schedules it and supplies the
/// operational-state resolver; see the wave-9 agent-4 report.
/// </summary>
public sealed class SubscriptionStateAdvanceService
{
    /// <summary>Batch reason code while the feature-15 gate is off.</summary>
    public const string GateDisabledCode = "Feature15GateDisabled";

    /// <summary>Audit action recorded for a materialized advance.</summary>
    public const string AdvanceAuditAction = "subscription.state-advanced";

    /// <summary>Ledger/audit actor for background advances (system, not a person).</summary>
    public const string AdvanceActor = "system:subscription-state-advance";

    private const string AdvanceReason = "Contract dates reached; stored state advanced by background cycle.";
    private const int MaxAttempts = 3;

    private readonly RegistrySubscriptionStore _store;
    private readonly TimeProvider _clock;
    private readonly bool _gateEnabled;

    public SubscriptionStateAdvanceService(
        RegistrySubscriptionStore store,
        TimeProvider? clock,
        bool gateEnabled)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
        _gateEnabled = gateEnabled;
    }

    /// <summary>True only when the coordinator enabled the feature-15 gate.</summary>
    public bool GateEnabled => _gateEnabled;

    /// <summary>
    /// Advances every stored contract that is due at the injected clock
    /// instant. <paramref name="operationalResolver"/> supplies each
    /// tenant's live operational state (reported in the outcome reason
    /// composition only — commercial advancement never overrides it and is
    /// never blocked by it). Gate off: zero store queries, fixed summary.
    /// Gate on requires the wave-9 migration (ledger table).
    /// </summary>
    public async Task<SubscriptionAdvanceBatchSummary> AdvanceDueAsync(
        Func<Guid, Task<TenantOperationalState>> operationalResolver,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operationalResolver);
        if (!_gateEnabled)
        {
            return new SubscriptionAdvanceBatchSummary(
                GateEnabled: false, Outcomes: [], ReasonCode: GateDisabledCode);
        }

        DateTimeOffset now = _clock.GetUtcNow();
        IReadOnlyList<RegistrySubscriptionRecord> contracts = await _store.ListContractsAsync(ct).ConfigureAwait(false);
        var outcomes = new List<SubscriptionAdvanceOutcome>(contracts.Count);
        foreach (RegistrySubscriptionRecord record in contracts)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Operational state is read for reporting/future policy, but
                // the commercial advance is applied identically for every
                // operational state (it grants nothing by itself).
                _ = await operationalResolver(record.TenantId).ConfigureAwait(false);
                outcomes.Add(await AdvanceRecordAsync(record, now, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Per-tenant isolation: report and continue with the rest.
                outcomes.Add(new SubscriptionAdvanceOutcome(
                    record.TenantId, SubscriptionAdvanceDecisionKind.NoOp,
                    AlreadyApplied: false, RetentionPassed: false,
                    ReasonCode: "SubscriptionAdvanceFailed"));
            }
        }

        return new SubscriptionAdvanceBatchSummary(
            GateEnabled: true, Outcomes: outcomes, ReasonCode: "SubscriptionAdvanceBatchCompleted");
    }

    /// <summary>
    /// Advances one tenant (loads its contract live). Returns the planner
    /// outcome; applies the transition only when the plan says Advance.
    /// </summary>
    public async Task<SubscriptionAdvanceOutcome> AdvanceTenantAsync(
        Guid tenantId,
        CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (!_gateEnabled)
        {
            return new SubscriptionAdvanceOutcome(
                tenantId, SubscriptionAdvanceDecisionKind.NoOp,
                AlreadyApplied: false, RetentionPassed: false,
                ReasonCode: GateDisabledCode);
        }

        RegistrySubscriptionRecord? record = await _store.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (record is null)
        {
            return new SubscriptionAdvanceOutcome(
                tenantId, SubscriptionAdvanceDecisionKind.InvalidContract,
                AlreadyApplied: false, RetentionPassed: false,
                ReasonCode: SubscriptionEnforcement.SubscriptionMissingCode);
        }

        return await AdvanceRecordAsync(record, _clock.GetUtcNow(), ct).ConfigureAwait(false);
    }

    private async Task<SubscriptionAdvanceOutcome> AdvanceRecordAsync(
        RegistrySubscriptionRecord record,
        DateTimeOffset now,
        CancellationToken ct)
    {
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            SubscriptionAdvancePlan plan = SubscriptionStateAdvancePlanner.Plan(record, now);
            if (plan.Decision != SubscriptionAdvanceDecisionKind.Advance)
            {
                return new SubscriptionAdvanceOutcome(
                    plan.TenantId, plan.Decision, AlreadyApplied: false,
                    plan.RetentionPassed, plan.ReasonCode);
            }

            SubscriptionState toState = plan.ToState!.Value;
            var write = new RegistrySubscriptionWrite(
                record.TenantId,
                toState,
                record.PeriodStartUtc,
                record.PeriodEndUtc,
                record.GraceEndUtc,
                record.RetentionEndUtc,
                record.LastRenewalOperationId,
                record.LastSuspensionOperationId);
            var audit = new RegistrySubscriptionAudit(
                plan.OperationId, AdvanceActor, AdvanceAuditAction, AdvanceReason, "Applied");
            var ledger = new SubscriptionLedgerWrite(
                record.TenantId, plan.OperationId, SubscriptionLedgerKind.StateAdvanced,
                record.StoredState, toState,
                record.PeriodStartUtc, record.PeriodEndUtc,
                record.GraceEndUtc, record.RetentionEndUtc,
                AdvanceActor, AdvanceReason, now);

            RegistrySubscriptionRecord? updated = await _store.UpdateAsync(
                write, record.Revision, audit, ledger, ct).ConfigureAwait(false);
            if (updated is not null)
            {
                return new SubscriptionAdvanceOutcome(
                    plan.TenantId, SubscriptionAdvanceDecisionKind.Advance,
                    AlreadyApplied: false, plan.RetentionPassed, plan.ReasonCode);
            }

            // Lost a concurrency/ledger race: re-read. If the stored state
            // already reached the target (or beyond), this advance is a
            // replay; otherwise retry against the fresh revision.
            RegistrySubscriptionRecord? fresh = await _store.GetAsync(record.TenantId, ct).ConfigureAwait(false);
            if (fresh is null)
            {
                return new SubscriptionAdvanceOutcome(
                    plan.TenantId, SubscriptionAdvanceDecisionKind.InvalidContract,
                    AlreadyApplied: false, plan.RetentionPassed,
                    SubscriptionEnforcement.SubscriptionMissingCode);
            }

            SubscriptionAdvancePlan replanned = SubscriptionStateAdvancePlanner.Plan(fresh, now);
            if (replanned.Decision != SubscriptionAdvanceDecisionKind.Advance)
            {
                bool already = fresh.StoredState == toState
                    || (toState == SubscriptionState.ReadOnly
                        && fresh.StoredState == SubscriptionState.Expired);
                return new SubscriptionAdvanceOutcome(
                    plan.TenantId, replanned.Decision, AlreadyApplied: already,
                    replanned.RetentionPassed, replanned.ReasonCode);
            }

            record = fresh;
        }

        throw new RegistrySubscriptionConcurrencyException();
    }
}
