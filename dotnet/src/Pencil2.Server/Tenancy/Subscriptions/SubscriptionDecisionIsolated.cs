// Isolated batch-15 component: pure subscription decision, not wired to
// TenantRouter, any middleware/endpoint, or the registry schema. Integrating
// it with live routing is a separate coordinator step; nothing here can
// activate a subscription for any user.
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Lifecycle state of a tenant deployment, stored separately from its
/// subscription state (spec §6.2). <see cref="Unknown"/> is the fail-closed
/// value for any unrecognized persisted status.
/// </summary>
public enum TenantOperationalState
{
    Unknown = 0,
    Provisioning,
    AwaitingActivation,
    Active,
    Maintenance,
    Suspended,
    Archived,
}

/// <summary>
/// Subscription state as stored on the contract, plus the states effectively
/// derived from contract dates at evaluation time (see
/// <see cref="SubscriptionDecisionIsolated"/>). <see cref="ReadOnly"/> and
/// <see cref="Expired"/> both map to the read-only access outcome: an expired
/// subscription restricts work instead of deleting data.
/// </summary>
public enum SubscriptionState
{
    Unknown = 0,
    Active,
    Grace,
    ReadOnly,
    Expired,
    NotStarted,
}

/// <summary>
/// The kind of operation a decision is taken for. Future integration must
/// classify every server path into exactly one kind; in particular reads with
/// side effects (calendar reconciliation on read, document issuance recorded
/// in a log) are <see cref="SideEffectRead"/>, not plain reads.
/// </summary>
public enum SubscriptionOperationKind
{
    Read,
    SideEffectRead,
    AuthorizedExport,
    FullExport,
    Authentication,
    BusinessWrite,
    ImportPreview,
    ImportCommit,
    Approval,
    BackgroundWrite,
    AuditWrite,
    Backup,
    OperationalProcedure,
}

/// <summary>Access outcome of a subscription decision.</summary>
public enum SubscriptionAccessOutcome
{
    NormalWork,
    WorkWithGraceWarning,
    ReadOnly,
    FullBlock,
}

/// <summary>Stable machine-readable reason behind a decision.</summary>
public enum SubscriptionDecisionReason
{
    OperationalActiveSubscriptionActive,
    OperationalSuspended,
    OperationalMaintenance,
    OperationalProvisioning,
    OperationalAwaitingActivation,
    OperationalArchived,
    OperationalStateUnknown,
    SubscriptionGracePeriod,
    SubscriptionReadOnly,
    SubscriptionExpired,
    SubscriptionNotStarted,
    SubscriptionStateUnknown,
    SubscriptionContractInvalid,
}

/// <summary>
/// Injectable clock so date crossings (expiry, grace end, retention end) can
/// be tested deterministically. Production wiring would supply a system
/// clock; this isolated component never reads the wall clock itself.
/// </summary>
public interface ISubscriptionClock
{
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// Stored subscription contract dates for one tenant. Dates are stored as
/// supplied (validation of their consistency happens at decision time so a
/// corrupt persisted contract fails closed instead of crashing a mapping);
/// only identity-level programmer errors are rejected here.
/// </summary>
public sealed record SubscriptionSnapshotIsolated
{
    public SubscriptionSnapshotIsolated(
        Guid tenantId,
        SubscriptionState storedState,
        DateTimeOffset periodStartUtc,
        DateTimeOffset periodEndUtc,
        DateTimeOffset? graceEndUtc,
        DateTimeOffset? retentionEndUtc,
        string? lastRenewalOperationId = null)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (!Enum.IsDefined(storedState))
        {
            throw new ArgumentOutOfRangeException(nameof(storedState), storedState, "Unknown subscription state.");
        }

        if (lastRenewalOperationId is not null && string.IsNullOrWhiteSpace(lastRenewalOperationId))
        {
            throw new ArgumentException("Renewal operation id must not be blank when supplied.", nameof(lastRenewalOperationId));
        }

        TenantId = tenantId;
        StoredState = storedState;
        PeriodStartUtc = periodStartUtc.ToUniversalTime();
        PeriodEndUtc = periodEndUtc.ToUniversalTime();
        GraceEndUtc = graceEndUtc?.ToUniversalTime();
        RetentionEndUtc = retentionEndUtc?.ToUniversalTime();
        LastRenewalOperationId = lastRenewalOperationId?.Trim();
    }

    public Guid TenantId { get; init; }

    public SubscriptionState StoredState { get; init; }

    public DateTimeOffset PeriodStartUtc { get; init; }

    public DateTimeOffset PeriodEndUtc { get; init; }

    public DateTimeOffset? GraceEndUtc { get; init; }

    public DateTimeOffset? RetentionEndUtc { get; init; }

    /// <summary>
    /// Operation id of the last applied renewal. Presenting the same id again
    /// is a no-op (single-effect renewal), never a second extension.
    /// </summary>
    public string? LastRenewalOperationId { get; init; }
}

/// <summary>Result of one pure subscription/access evaluation.</summary>
public sealed record SubscriptionDecisionResultIsolated(
    TenantOperationalState OperationalState,
    SubscriptionState EffectiveSubscriptionState,
    SubscriptionAccessOutcome Outcome,
    SubscriptionDecisionReason Reason,
    SubscriptionOperationKind OperationKind,
    bool CanPerform,
    bool IsGraceWarningRequired)
{
    /// <summary>Stable code for logs/metrics, equal to the reason enum name.</summary>
    public string ReasonCode => Reason.ToString();

    /// <summary>
    /// Always false: subscription expiry (and passing the retention date)
    /// never deletes a tenant automatically in this design (spec §6.2).
    /// </summary>
    public bool DeletesDataAutomatically => false;
}

/// <summary>
/// Result of applying a renewal. The operational state is echoed unchanged:
/// renewing during a security suspension or maintenance makes the
/// subscription active without reactivating the tenant, and a renewal never
/// revives sessions revoked earlier.
/// </summary>
public sealed record SubscriptionRenewalResultIsolated(
    SubscriptionSnapshotIsolated Subscription,
    TenantOperationalState OperationalState,
    bool AlreadyApplied,
    bool RevivesExistingSessions,
    bool ReactivatesOperationalState)
{
    public bool DeletesDataAutomatically => false;
}

/// <summary>
/// Pure batch-15 decision layer evaluated above tenant routing (spec §6.2,
/// parallel-acceptance §6): the operational state decides reachability and
/// the effective subscription state — derived from contract dates at an
/// injected instant — decides the kind of work. Precedence is explicit and
/// fail-closed:
/// <list type="number">
/// <item>Unknown operational state blocks everything tenant-facing.</item>
/// <item>Security suspension, then maintenance, override every subscription
/// state, including a freshly renewed one.</item>
/// <item>Provisioning and awaiting activation admit only the authorized
/// procedure; archived tenants admit only recovery/full export by procedure.</item>
/// <item>Only for <see cref="TenantOperationalState.Active"/> tenants do
/// subscription states apply: active → normal work, grace → work with a
/// director warning, read-only/expired → reads and authorized exports only.</item>
/// </list>
/// Audit writes, backups and authorized operational procedures are system
/// continuations, not tenant work, so they stay classified as performable
/// even under a full block; this concept grants no endpoint by itself.
/// </summary>
public static class SubscriptionDecisionIsolated
{
    /// <summary>Evaluates one operation at <paramref name="nowUtc"/>.</summary>
    public static SubscriptionDecisionResultIsolated Evaluate(
        DateTimeOffset nowUtc,
        TenantOperationalState operationalState,
        SubscriptionSnapshotIsolated subscription,
        SubscriptionOperationKind operationKind)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        if (!Enum.IsDefined(operationKind))
        {
            throw new ArgumentOutOfRangeException(nameof(operationKind), operationKind, "Unknown operation kind.");
        }

        DateTimeOffset now = nowUtc.ToUniversalTime();
        bool contractInvalid = !ContractDatesAreValid(subscription);
        SubscriptionState effective = DeriveEffectiveState(now, subscription, contractInvalid);

        (SubscriptionAccessOutcome outcome, SubscriptionDecisionReason reason) = operationalState switch
        {
            TenantOperationalState.Active => ActiveOutcome(effective, contractInvalid),
            TenantOperationalState.Suspended => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.OperationalSuspended),
            TenantOperationalState.Maintenance => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.OperationalMaintenance),
            TenantOperationalState.Provisioning => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.OperationalProvisioning),
            TenantOperationalState.AwaitingActivation => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.OperationalAwaitingActivation),
            TenantOperationalState.Archived => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.OperationalArchived),
            _ => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.OperationalStateUnknown),
        };

        return new SubscriptionDecisionResultIsolated(
            OperationalState: Enum.IsDefined(operationalState) ? operationalState : TenantOperationalState.Unknown,
            EffectiveSubscriptionState: effective,
            Outcome: outcome,
            Reason: reason,
            OperationKind: operationKind,
            CanPerform: CanPerform(operationalState, operationKind, outcome),
            IsGraceWarningRequired: outcome == SubscriptionAccessOutcome.WorkWithGraceWarning);
    }

    /// <summary>Evaluates one operation at the injected clock's instant.</summary>
    public static SubscriptionDecisionResultIsolated Evaluate(
        ISubscriptionClock clock,
        TenantOperationalState operationalState,
        SubscriptionSnapshotIsolated subscription,
        SubscriptionOperationKind operationKind)
    {
        ArgumentNullException.ThrowIfNull(clock);
        return Evaluate(clock.UtcNow, operationalState, subscription, operationKind);
    }

    /// <summary>
    /// Applies a renewal as a pure transformation of the stored contract. The
    /// operational state is returned unchanged and sessions are never revived,
    /// so renewing while suspended or in maintenance still leaves the tenant
    /// blocked until a separate reactivation. Re-applying the same renewal
    /// operation id is a no-op (<see cref="SubscriptionRenewalResultIsolated.AlreadyApplied"/>).
    /// </summary>
    public static SubscriptionRenewalResultIsolated ApplyRenewal(
        SubscriptionSnapshotIsolated subscription,
        TenantOperationalState operationalState,
        string renewalOperationId,
        DateTimeOffset newPeriodStartUtc,
        DateTimeOffset newPeriodEndUtc,
        DateTimeOffset? newGraceEndUtc,
        DateTimeOffset? newRetentionEndUtc)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentException.ThrowIfNullOrWhiteSpace(renewalOperationId);
        string operationId = renewalOperationId.Trim();

        DateTimeOffset start = newPeriodStartUtc.ToUniversalTime();
        DateTimeOffset end = newPeriodEndUtc.ToUniversalTime();
        DateTimeOffset? graceEnd = newGraceEndUtc?.ToUniversalTime();
        DateTimeOffset? retentionEnd = newRetentionEndUtc?.ToUniversalTime();
        if (end <= start)
        {
            throw new ArgumentException("Renewal period end must be after its start.", nameof(newPeriodEndUtc));
        }

        if (graceEnd.HasValue && graceEnd.Value <= end)
        {
            throw new ArgumentException("Renewal grace end must be after the period end.", nameof(newGraceEndUtc));
        }

        if (retentionEnd.HasValue && retentionEnd.Value < start)
        {
            throw new ArgumentException("Renewal retention end must not precede the period start.", nameof(newRetentionEndUtc));
        }

        if (string.Equals(subscription.LastRenewalOperationId, operationId, StringComparison.Ordinal))
        {
            return new SubscriptionRenewalResultIsolated(
                Subscription: subscription,
                OperationalState: operationalState,
                AlreadyApplied: true,
                RevivesExistingSessions: false,
                ReactivatesOperationalState: false);
        }

        SubscriptionSnapshotIsolated renewed = new(
            subscription.TenantId,
            SubscriptionState.Active,
            start,
            end,
            graceEnd,
            retentionEnd,
            operationId);
        return new SubscriptionRenewalResultIsolated(
            Subscription: renewed,
            OperationalState: operationalState,
            AlreadyApplied: false,
            RevivesExistingSessions: false,
            ReactivatesOperationalState: false);
    }

    /// <summary>
    /// Parses a persisted operational status. Only the six exact stored
    /// values are accepted (the router's fail-closed convention); anything
    /// else yields <see cref="TenantOperationalState.Unknown"/>.
    /// </summary>
    public static bool TryParseOperationalState(string? value, out TenantOperationalState state)
    {
        state = TenantOperationalState.Unknown;
        switch (value)
        {
            case "Provisioning":
                state = TenantOperationalState.Provisioning;
                return true;
            case "AwaitingActivation":
                state = TenantOperationalState.AwaitingActivation;
                return true;
            case "Active":
                state = TenantOperationalState.Active;
                return true;
            case "Maintenance":
                state = TenantOperationalState.Maintenance;
                return true;
            case "Suspended":
                state = TenantOperationalState.Suspended;
                return true;
            case "Archived":
                state = TenantOperationalState.Archived;
                return true;
            default:
                return false;
        }
    }

    private static (SubscriptionAccessOutcome Outcome, SubscriptionDecisionReason Reason) ActiveOutcome(
        SubscriptionState effective,
        bool contractInvalid) =>
        effective switch
        {
            SubscriptionState.Active => (SubscriptionAccessOutcome.NormalWork, SubscriptionDecisionReason.OperationalActiveSubscriptionActive),
            SubscriptionState.Grace => (SubscriptionAccessOutcome.WorkWithGraceWarning, SubscriptionDecisionReason.SubscriptionGracePeriod),
            SubscriptionState.ReadOnly => (SubscriptionAccessOutcome.ReadOnly, SubscriptionDecisionReason.SubscriptionReadOnly),
            SubscriptionState.Expired => (SubscriptionAccessOutcome.ReadOnly, SubscriptionDecisionReason.SubscriptionExpired),
            SubscriptionState.NotStarted => (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.SubscriptionNotStarted),
            _ => contractInvalid
                ? (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.SubscriptionContractInvalid)
                : (SubscriptionAccessOutcome.FullBlock, SubscriptionDecisionReason.SubscriptionStateUnknown),
        };

    private static SubscriptionState DeriveEffectiveState(
        DateTimeOffset nowUtc,
        SubscriptionSnapshotIsolated subscription,
        bool contractInvalid)
    {
        if (contractInvalid || subscription.StoredState == SubscriptionState.Unknown)
        {
            return SubscriptionState.Unknown;
        }

        if (nowUtc < subscription.PeriodStartUtc)
        {
            return SubscriptionState.NotStarted;
        }

        // A stored restriction stays in force inside the period: never widen
        // access beyond what the stored contract already grants.
        if (subscription.StoredState is SubscriptionState.ReadOnly or SubscriptionState.Expired)
        {
            return subscription.StoredState;
        }

        if (nowUtc >= subscription.PeriodEndUtc)
        {
            return subscription.GraceEndUtc.HasValue && nowUtc < subscription.GraceEndUtc.Value
                ? SubscriptionState.Grace
                : SubscriptionState.ReadOnly;
        }

        // Inside the period. A stored grace (early warning) remains in force
        // until its grace end; otherwise the subscription is active.
        if (subscription.StoredState == SubscriptionState.Grace
            && subscription.GraceEndUtc.HasValue
            && nowUtc < subscription.GraceEndUtc.Value)
        {
            return SubscriptionState.Grace;
        }

        return SubscriptionState.Active;
    }

    private static bool ContractDatesAreValid(SubscriptionSnapshotIsolated subscription) =>
        subscription.PeriodEndUtc > subscription.PeriodStartUtc
        // Wave-7 security finding S4: a stored Grace without a grace end is an
        // incomplete contract, never a silent Active. Fail closed (Unknown).
        && (subscription.StoredState != SubscriptionState.Grace || subscription.GraceEndUtc.HasValue)
        && (!subscription.GraceEndUtc.HasValue || subscription.GraceEndUtc.Value > subscription.PeriodEndUtc)
        && (!subscription.RetentionEndUtc.HasValue || subscription.RetentionEndUtc.Value >= subscription.PeriodStartUtc);

    private static bool CanPerform(
        TenantOperationalState operationalState,
        SubscriptionOperationKind operationKind,
        SubscriptionAccessOutcome outcome)
    {
        // System continuations and the authorized operator procedure are not
        // tenant work: audit and backup continue even under a full block
        // (spec §6.2 read-only row; backup discovery includes suspended and
        // maintenance tenants), and the operator procedure is the separate
        // reactivation/recovery path. This grants no school session.
        if (operationKind is SubscriptionOperationKind.AuditWrite
            or SubscriptionOperationKind.Backup
            or SubscriptionOperationKind.OperationalProcedure)
        {
            return true;
        }

        // Archived tenants have no school work or login, but recovery and
        // full export through the approved procedure remain available
        // (spec §6.2 archived row). The authorized-party check for that
        // export lives in the platform-operator gate, not here.
        if (operationalState == TenantOperationalState.Archived
            && operationKind == SubscriptionOperationKind.FullExport)
        {
            return true;
        }

        return outcome switch
        {
            SubscriptionAccessOutcome.NormalWork or SubscriptionAccessOutcome.WorkWithGraceWarning => true,
            SubscriptionAccessOutcome.ReadOnly => operationKind is SubscriptionOperationKind.Read
                or SubscriptionOperationKind.AuthorizedExport
                or SubscriptionOperationKind.FullExport
                or SubscriptionOperationKind.Authentication,
            _ => false,
        };
    }
}
