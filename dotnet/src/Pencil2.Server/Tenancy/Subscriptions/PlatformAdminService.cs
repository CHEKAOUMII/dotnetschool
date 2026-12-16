// Batch-15 wired platform administration (feature 15): subscription renew /
// extend / subscription-suspend for platform operators only, plus full-export
// package verification. Deliberately NOT wired to TenantRouter, sessions or
// any HTTP endpoint yet, and it never touches registry.tenants: operational
// status and access_generation are changed only by the existing separate
// operator reactivation path (coordinator integration), so a subscription
// renewal can neither reactivate a suspended tenant nor revive a session
// (spec section 6.2 / parallel-acceptance P15-S05). Nothing here deletes
// data, and no contractual period/grace/retention value is assumed: renew
// and extend take every date as an explicit required parameter, and a
// contract with unknown dates stays Unknown (fail-closed) until one is
// supplied. Disabled by default with the enforcement gate; registering this
// service alone changes no production behaviour.
using Npgsql;
using Pencil2.Server.DirectorLicensing;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Thrown when a non-platform actor attempts a platform administration
/// operation, or a platform operator attempts an operation reserved to a
/// school actor. Carries no tenant, operator or payload detail.
/// </summary>
public sealed class PlatformSubscriptionAccessDeniedException : UnauthorizedAccessException
{
    public PlatformSubscriptionAccessDeniedException(string operation)
        : base($"Actor is not authorized for platform subscription operation '{operation}'.")
    {
        Operation = operation;
    }

    public string Operation { get; }
}

/// <summary>
/// Thrown when a legacy subscription mutation is attempted for a tenant whose
/// entitlement source has moved past Legacy/Shadow (Personal, Frozen, or Unknown).
/// </summary>
public sealed class LegacySubscriptionFrozenException : InvalidOperationException
{
    public LegacySubscriptionFrozenException(string operation)
        : base($"Legacy subscription operation '{operation}' is frozen after entitlement cutover.")
    {
        Operation = operation;
    }

    public LegacySubscriptionFrozenException(string operation, Exception innerException)
        : base($"Legacy subscription operation '{operation}' is frozen after entitlement cutover.", innerException)
    {
        Operation = operation;
    }

    public string Operation { get; }
}

/// <summary>
/// Result of an applied (or idempotently replayed) subscription mutation.
/// The three negative flags are structural: this service is constructed over
/// the subscription store only, so it cannot touch sessions, raise
/// access_generation, reactivate the tenant or delete data.
/// </summary>
public sealed record PlatformSubscriptionMutationResult(
    RegistrySubscriptionRecord Subscription,
    bool AlreadyApplied,
    bool RevivesExistingSessions,
    bool ReactivatesOperationalState)
{
    public bool DeletesDataAutomatically => false;

    public bool TouchesAccessGeneration => false;
}

/// <summary>
/// Platform-operator subscription administration over
/// <see cref="RegistrySubscriptionStore"/>. Every mutation requires a
/// platform operator identity (<see cref="PlatformSchoolIdentityGateIsolated"/>);
/// school actors — including the Directeur, who administers only his own
/// school's accounts (ADR-0004) — are rejected before any store access, and
/// platform operators hold no school session and read no business rows
/// through this service. Each mutation is idempotent by operation id:
/// replaying the same operation id returns the already-applied record
/// without a second effect or audit row, even if different dates are
/// presented. Renew/extend validate the new contract through
/// <see cref="SubscriptionDecisionIsolated.ApplyRenewal"/> where a stored
/// snapshot exists, so date rules have one implementation.
/// </summary>
public sealed class PlatformAdminService
{
    private const string RenewAction = "subscription.renew";
    private const string ExtendAction = "subscription.extend";
    private const string SuspendAction = "subscription.suspend";
    private const string AppliedOutcome = "Applied";
    private const int MaxAttempts = 3;

    private readonly RegistrySubscriptionStore _store;
    private readonly bool _ledgerEnabled;
    private readonly TimeProvider _clock;
    private readonly ITenantEntitlementEvaluator? _entitlements;
    private readonly Func<Guid, CancellationToken, Task<bool>>? _isLegacyWriteFrozen;

    /// <summary>
    /// Wave-9: <paramref name="ledgerEnabled"/> (default false) makes every
    /// applied mutation also append its hash-chained ledger entry in the
    /// same store transaction. Existing constructions keep the pre-wave-9
    /// behaviour until the coordinator applies the wave-9 migration and
    /// flips the flag; enabling it without the ledger table surfaces the
    /// PostgreSQL error instead of silently skipping history.
    /// </summary>
    public PlatformAdminService(
        RegistrySubscriptionStore store,
        bool ledgerEnabled = false,
        TimeProvider? clock = null)
        : this(store, ledgerEnabled, clock, entitlements: null, isLegacyWriteFrozen: null)
    {
    }

    public PlatformAdminService(
        RegistrySubscriptionStore store,
        bool ledgerEnabled,
        TimeProvider? clock,
        Func<Guid, CancellationToken, Task<bool>>? isLegacyWriteFrozen)
        : this(store, ledgerEnabled, clock, entitlements: null, isLegacyWriteFrozen)
    {
    }

    internal PlatformAdminService(
        RegistrySubscriptionStore store,
        bool ledgerEnabled,
        TimeProvider? clock,
        ITenantEntitlementEvaluator? entitlements)
        : this(store, ledgerEnabled, clock, entitlements, isLegacyWriteFrozen: null)
    {
    }

    private PlatformAdminService(
        RegistrySubscriptionStore store,
        bool ledgerEnabled,
        TimeProvider? clock,
        ITenantEntitlementEvaluator? entitlements,
        Func<Guid, CancellationToken, Task<bool>>? isLegacyWriteFrozen)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _ledgerEnabled = ledgerEnabled;
        _clock = clock ?? TimeProvider.System;
        _entitlements = entitlements;
        _isLegacyWriteFrozen = isLegacyWriteFrozen;
    }

    /// <summary>
    /// Creates or replaces the tenant's subscription contract with the
    /// explicitly supplied dates (stored state becomes Active). Works from a
    /// missing or date-less (Unknown) record as a fresh contract. Does not
    /// change operational status or sessions.
    /// </summary>
    public Task<PlatformSubscriptionMutationResult> RenewAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        Guid operationId,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc,
        DateTimeOffset? newRetentionEndUtc,
        string reason,
        CancellationToken ct = default) =>
        ApplyContractAsync(
            actor, tenantId, operationId, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, RenewAction, extend: false, ct);

    /// <summary>
    /// Extends an existing contract: same period start as stored, strictly
    /// later period end, grace/retention supplied explicitly as for renew.
    /// Requires an existing dated contract (use renew to establish one).
    /// </summary>
    public Task<PlatformSubscriptionMutationResult> ExtendAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        Guid operationId,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc,
        DateTimeOffset? newRetentionEndUtc,
        string reason,
        CancellationToken ct = default) =>
        ApplyContractAsync(
            actor, tenantId, operationId, newPeriodStartUtc, newPeriodEndUtc,
            newGraceEndUtc, newRetentionEndUtc, reason, ExtendAction, extend: true, ct);

    /// <summary>
    /// Subscription-suspend (commercial restriction only): stored state
    /// becomes ReadOnly while contract dates are kept. This is NOT an
    /// operational suspension — status, sessions and access_generation are
    /// untouched, so reads/authentication continue under the gate and no
    /// session is revoked by this service. Requires an existing contract.
    /// </summary>
    public async Task<PlatformSubscriptionMutationResult> SuspendSubscriptionAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        Guid operationId,
        string reason,
        CancellationToken ct = default)
    {
        string actorText = RequirePlatformOperator(actor, SuspendAction);
        RequireTenantAndOperation(tenantId, operationId);
        await EnsureLegacyWriteAllowedAsync(tenantId, SuspendAction, ct).ConfigureAwait(false);
        var audit = new RegistrySubscriptionAudit(operationId, actorText, SuspendAction, reason, AppliedOutcome);
        string operationText = operationId.ToString("D");

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            RegistrySubscriptionRecord? current = await _store.GetAsync(tenantId, ct).ConfigureAwait(false);
            if (current is null)
            {
                throw new InvalidOperationException("Cannot suspend a subscription that does not exist; use renew to establish one.");
            }

            if (string.Equals(current.LastSuspensionOperationId, operationText, StringComparison.Ordinal))
            {
                return new PlatformSubscriptionMutationResult(current, AlreadyApplied: true, RevivesExistingSessions: false, ReactivatesOperationalState: false);
            }

            var write = new RegistrySubscriptionWrite(
                tenantId,
                SubscriptionState.ReadOnly,
                current.PeriodStartUtc,
                current.PeriodEndUtc,
                current.GraceEndUtc,
                current.RetentionEndUtc,
                current.LastRenewalOperationId,
                operationText);
            SubscriptionLedgerWrite? ledger = _ledgerEnabled
                ? new SubscriptionLedgerWrite(
                    tenantId, operationId, SubscriptionLedgerKind.SubscriptionSuspended,
                    current.StoredState, SubscriptionState.ReadOnly,
                    current.PeriodStartUtc, current.PeriodEndUtc,
                    current.GraceEndUtc, current.RetentionEndUtc,
                    actorText, reason, _clock.GetUtcNow())
                : null;
            RegistrySubscriptionRecord? updated;
            try
            {
                updated = await _store.UpdateAsync(write, current.Revision, audit, ledger, ct).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (IsCutoverFrozenError(ex))
            {
                throw new LegacySubscriptionFrozenException(SuspendAction, ex);
            }

            if (updated is not null)
            {
                return new PlatformSubscriptionMutationResult(updated, AlreadyApplied: false, RevivesExistingSessions: false, ReactivatesOperationalState: false);
            }
        }

        throw new RegistrySubscriptionConcurrencyException();
    }

    /// <summary>
    /// Verifies a full-export package through the isolated manifest rules.
    /// Only actors who may authorize a full export (platform operator, or the
    /// Directeur of the same tenant) reach verification; everyone else is
    /// rejected before any fingerprint work. Verification itself is read-only
    /// and authorizes no delivery (destination/mechanism stay coordinator-
    /// owned and undecided here).
    /// </summary>
    public ExportManifestVerificationResultIsolated VerifyExportPackage(
        ActorIdentityIsolated actor,
        ExportPackageManifestIsolated manifest,
        IReadOnlyList<ExportFileContentIsolated> actualFiles,
        string? expectedManifestFingerprintHex = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(actualFiles);
        if (!PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(actor, manifest.TenantId))
        {
            throw new PlatformSubscriptionAccessDeniedException("export.verify");
        }

        return manifest.Verify(manifest.TenantId, actualFiles, expectedManifestFingerprintHex);
    }

    private async Task<PlatformSubscriptionMutationResult> ApplyContractAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        Guid operationId,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc,
        DateTimeOffset? newRetentionEndUtc,
        string reason,
        string action,
        bool extend,
        CancellationToken ct)
    {
        string actorText = RequirePlatformOperator(actor, action);
        RequireTenantAndOperation(tenantId, operationId);
        await EnsureLegacyWriteAllowedAsync(tenantId, action, ct).ConfigureAwait(false);
        var audit = new RegistrySubscriptionAudit(operationId, actorText, action, reason, AppliedOutcome);
        string operationText = operationId.ToString("D");

        DateTimeOffset start = newPeriodStartUtc.ToUniversalTime();
        DateTimeOffset end = newPeriodEndUtc.ToUniversalTime();
        DateTimeOffset? graceEnd = newGraceEndUtc?.ToUniversalTime();
        DateTimeOffset? retentionEnd = newRetentionEndUtc?.ToUniversalTime();
        ValidateNewContract(start, end, graceEnd, retentionEnd);

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            RegistrySubscriptionRecord? current = await _store.GetAsync(tenantId, ct).ConfigureAwait(false);

            if (current is not null
                && string.Equals(current.LastRenewalOperationId, operationText, StringComparison.Ordinal))
            {
                return new PlatformSubscriptionMutationResult(current, AlreadyApplied: true, RevivesExistingSessions: false, ReactivatesOperationalState: false);
            }

            SubscriptionSnapshotIsolated? renewed = null;
            if (current is not null)
            {
                if (extend)
                {
                    RequireExtendable(current, start, end);
                }

                // Reuse the isolated renewal transform (idempotency check and
                // date rules) whenever the stored contract is dateable; the
                // operational argument is echoed only and is never persisted.
                SubscriptionSnapshotIsolated? snapshot = current.ToIsolatedSnapshot();
                if (snapshot is not null)
                {
                    renewed = SubscriptionDecisionIsolated.ApplyRenewal(
                        snapshot,
                        TenantOperationalState.Active,
                        operationText,
                        start,
                        end,
                        graceEnd,
                        retentionEnd).Subscription;
                }
            }
            else if (extend)
            {
                throw new InvalidOperationException("Cannot extend a subscription that does not exist; use renew to establish one.");
            }

            var write = renewed is null
                ? new RegistrySubscriptionWrite(
                    tenantId, SubscriptionState.Active, start, end, graceEnd, retentionEnd,
                    operationText, current?.LastSuspensionOperationId)
                : new RegistrySubscriptionWrite(
                    tenantId, renewed.StoredState, renewed.PeriodStartUtc, renewed.PeriodEndUtc,
                    renewed.GraceEndUtc, renewed.RetentionEndUtc,
                    renewed.LastRenewalOperationId, current!.LastSuspensionOperationId);

            SubscriptionLedgerWrite? ledger = null;
            if (_ledgerEnabled)
            {
                SubscriptionLedgerKind kind = extend
                    ? SubscriptionLedgerKind.ContractExtended
                    : current is null
                        ? SubscriptionLedgerKind.ContractEstablished
                        : SubscriptionLedgerKind.ContractRenewed;
                ledger = new SubscriptionLedgerWrite(
                    tenantId, operationId, kind,
                    current?.StoredState ?? SubscriptionState.Unknown,
                    write.StoredState,
                    write.PeriodStartUtc, write.PeriodEndUtc,
                    write.GraceEndUtc, write.RetentionEndUtc,
                    actorText, reason, _clock.GetUtcNow());
            }

            RegistrySubscriptionRecord? applied;
            try
            {
                applied = current is null
                    ? await _store.InsertAsync(write, audit, ledger, ct).ConfigureAwait(false)
                    : await _store.UpdateAsync(write, current.Revision, audit, ledger, ct).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (IsCutoverFrozenError(ex))
            {
                throw new LegacySubscriptionFrozenException(action, ex);
            }

            if (applied is not null)
            {
                return new PlatformSubscriptionMutationResult(applied, AlreadyApplied: false, RevivesExistingSessions: false, ReactivatesOperationalState: false);
            }
            // Revision/insert conflict: a concurrent writer won. Re-read and
            // let the idempotency check above turn a same-operation race into
            // a single-effect replay.
        }

        throw new RegistrySubscriptionConcurrencyException();
    }

    private static void RequireExtendable(RegistrySubscriptionRecord current, DateTimeOffset newStart, DateTimeOffset newEnd)
    {
        if (!current.HasContractDates)
        {
            throw new InvalidOperationException("Cannot extend a subscription without contract dates; use renew to establish one.");
        }

        if (newStart != current.PeriodStartUtc!.Value)
        {
            throw new ArgumentException("Extend must keep the stored period start; use renew to replace the contract.", nameof(newStart));
        }

        if (newEnd <= current.PeriodEndUtc!.Value)
        {
            throw new ArgumentException("Extend must move the period end later than the stored period end.", nameof(newEnd));
        }
    }

    private static void ValidateNewContract(
        DateTimeOffset start,
        DateTimeOffset end,
        DateTimeOffset? graceEnd,
        DateTimeOffset? retentionEnd)
    {
        // Same rules SubscriptionDecisionIsolated.ApplyRenewal enforces for a
        // stored snapshot; duplicated here only so a fresh (date-less) contract
        // is validated before any store access. No value is assumed.
        if (end <= start)
        {
            throw new ArgumentException("Subscription period end must be after its start.", nameof(end));
        }

        if (graceEnd.HasValue && graceEnd.Value <= end)
        {
            throw new ArgumentException("Subscription grace end must be after the period end.", nameof(graceEnd));
        }

        if (retentionEnd.HasValue && retentionEnd.Value < start)
        {
            throw new ArgumentException("Subscription retention end must not precede the period start.", nameof(retentionEnd));
        }
    }

    private static string RequirePlatformOperator(ActorIdentityIsolated actor, string operation)
    {
        ArgumentNullException.ThrowIfNull(actor);
        // CanAccessPlatformAdministration checks Kind only; additionally require
        // the operator side to be actually populated (a record built with
        // `with` could otherwise flip Kind) before trusting the identity.
        if (!PlatformSchoolIdentityGateIsolated.CanAccessPlatformAdministration(actor)
            || actor.PlatformOperator is null
            || actor.School is not null)
        {
            throw new PlatformSubscriptionAccessDeniedException(operation);
        }

        return "platform-operator:" + actor.PlatformOperator.OperatorId.ToString("D");
    }

    private static void RequireTenantAndOperation(Guid tenantId, Guid operationId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Operation id must not be empty.", nameof(operationId));
        }
    }

    internal async Task EnsureLegacyWriteAllowedAsync(Guid tenantId, string operation, CancellationToken ct)
    {
        if (_isLegacyWriteFrozen is not null && await _isLegacyWriteFrozen(tenantId, ct).ConfigureAwait(false))
        {
            throw new LegacySubscriptionFrozenException(operation);
        }

        if (_entitlements is not null)
        {
            DirectorEntitlementDecision decision = await _entitlements
                .EvaluateAsync(tenantId, TenantOperationalState.Active, isWrite: true, ct)
                .ConfigureAwait(false);
            if (decision.Mode is not (DirectorEntitlementMode.Legacy or DirectorEntitlementMode.Shadow))
            {
                throw new LegacySubscriptionFrozenException(operation);
            }
        }
    }

    private static bool IsCutoverFrozenError(PostgresException ex) =>
        string.Equals(ex.SqlState, PostgresErrorCodes.InsufficientPrivilege, StringComparison.Ordinal)
        && ((ex.Where?.Contains("cutover_legacy_write_guard", StringComparison.Ordinal) ?? false)
            || ex.MessageText.Contains("frozen for tenant", StringComparison.OrdinalIgnoreCase));
}
