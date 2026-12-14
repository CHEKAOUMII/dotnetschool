// Wave-10 subscription contract seeder (feature 15): an explicitly
// SYNTHETIC, test/lab-only component that establishes subscription contract
// rows in the registry with caller-supplied synthetic dates. It exists so
// the wave-9 ledger migration can be applied and exercised on a live
// registry (seed -> advance -> restart-resume) without inventing any real
// commercial value: no price, no real period/grace/retention length and no
// default date is assumed anywhere here. Every date comes from the caller
// (in tests: offsets relative to an injected clock anchor), and the seed is
// repeat-safe: re-running the same spec returns AlreadySeeded without a
// second row, a second ledger entry or a broken fingerprint chain.
//
// Safety rails, all fail-closed and checked before any store access:
//   * the spec must be explicitly tagged synthetic (IsSynthetic);
//   * the actor and the reason must both carry the "synthetic" marker;
//   * an existing contract with different dates is never overwritten — the
//     seeder reports Conflict instead of clobbering an operator contract.
//
// This file registers nothing and is called by nothing in production
// composition (Program.cs / TenantHosting.cs are coordinator territory).
// Enabling the ledger commercially still requires the coordinator to apply
// RegistrySchema.MigrateAsync, wire ledgerEnabled, and supply real contract
// values through the operator paths (PlatformAdminService) — never this
// seeder.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// One explicitly synthetic subscription contract to seed. Dates are
/// absolute instants already resolved by the caller (see
/// <see cref="Relative"/>); they are test/lab parameters, never a claim
/// about a real commercial term. <see cref="IsSynthetic"/> must be true —
/// the seeder refuses untagged specs before touching the store.
/// </summary>
public sealed record SyntheticSubscriptionContractSpec(
    Guid TenantId,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    bool IsSynthetic)
{
    /// <summary>
    /// Builds a synthetic spec from offsets relative to a caller-supplied
    /// anchor (in tests: the injected clock's fixed instant). Offsets are
    /// explicit synthetic parameters; no offset defaults to a real term.
    /// </summary>
    public static SyntheticSubscriptionContractSpec Relative(
        Guid tenantId,
        DateTimeOffset anchorUtc,
        TimeSpan periodStartOffset,
        TimeSpan periodEndOffset,
        TimeSpan? graceEndOffset,
        TimeSpan? retentionEndOffset)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        DateTimeOffset anchor = anchorUtc.ToUniversalTime();
        return new SyntheticSubscriptionContractSpec(
            tenantId,
            anchor + periodStartOffset,
            anchor + periodEndOffset,
            graceEndOffset.HasValue ? anchor + graceEndOffset.Value : null,
            retentionEndOffset.HasValue ? anchor + retentionEndOffset.Value : null,
            IsSynthetic: true);
    }
}

/// <summary>Outcome kind of one synthetic seed attempt.</summary>
public enum SubscriptionSeedStatus
{
    /// <summary>The contract row + audit row + ledger entry were inserted once.</summary>
    Seeded,

    /// <summary>
    /// The exact contract was already stored (repeat run or concurrent
    /// winner with identical dates); nothing was written again.
    /// </summary>
    AlreadySeeded,

    /// <summary>
    /// A different contract already exists for this tenant. The seeder
    /// never overwrites it; an operator path must decide explicitly.
    /// </summary>
    Conflict,

    /// <summary>The attempt failed before any write (per-spec isolation in batches).</summary>
    Failed,
}

/// <summary>
/// Result of one synthetic seed attempt. <see cref="OperationId"/> is the
/// deterministic seed operation id (tenant + contract dates), stable across
/// repeats and restarts for the same spec.
/// </summary>
public sealed record SubscriptionContractSeedResult(
    Guid TenantId,
    Guid OperationId,
    SubscriptionSeedStatus Status,
    RegistrySubscriptionRecord? Record,
    string ReasonCode)
{
    /// <summary>Always true: this component only ever writes synthetic contracts.</summary>
    public bool IsSynthetic => true;

    /// <summary>True when the desired contract is stored without a new write.</summary>
    public bool IsSeeded => Status is SubscriptionSeedStatus.Seeded or SubscriptionSeedStatus.AlreadySeeded;
}

/// <summary>
/// Seeds synthetic subscription contracts for tests/labs only, through
/// <see cref="RegistrySubscriptionStore"/> with the wave-9 ledger entry in
/// the same transaction. Repeat-safe by construction: the operation id is
/// deterministic over (tenant, period/grace/retention dates), re-runs of
/// the same spec are detected by exact date/state match and written zero
/// times, and a conflicting existing contract is reported — never replaced.
/// </summary>
public sealed class SubscriptionContractSeeder
{
    /// <summary>Marker that actor and reason must both carry (case-insensitive).</summary>
    public const string SyntheticMarker = "synthetic";

    /// <summary>Audit action recorded for a synthetic seed.</summary>
    public const string SeedAuditAction = "subscription.synthetic-seed";

    /// <summary>Reason code when the stored contract already matches the spec exactly.</summary>
    public const string AlreadySeededCode = "SyntheticContractAlreadySeeded";

    /// <summary>Reason code when a different contract already exists (never overwritten).</summary>
    public const string SeedConflictCode = "SyntheticContractConflict";

    /// <summary>Reason code for a per-spec failure inside a batch.</summary>
    public const string SeedFailedCode = "SyntheticSeedFailed";

    private readonly RegistrySubscriptionStore _store;
    private readonly TimeProvider _clock;

    public SubscriptionContractSeeder(RegistrySubscriptionStore store, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Deterministic operation id for one synthetic spec: SHA-256 over the
    /// tenant and the resolved contract dates, truncated to a Guid. The
    /// same spec always yields the same id (repeat-safe across restarts);
    /// changing any date yields a different id, which the conflict check
    /// then refuses to apply over an existing contract.
    /// </summary>
    public static Guid DeterministicOperationId(SyntheticSubscriptionContractSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var builder = new StringBuilder(256);
        builder.Append("synthetic-subscription-seed-v1|tenant=")
            .Append(spec.TenantId.ToString("D", CultureInfo.InvariantCulture));
        builder.Append("|start=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(spec.PeriodStartUtc));
        builder.Append("|end=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(spec.PeriodEndUtc));
        builder.Append("|grace=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(spec.GraceEndUtc));
        builder.Append("|retention=").Append(SubscriptionLedgerFingerprint.FormatTimestamp(spec.RetentionEndUtc));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        return new Guid(guidBytes);
    }

    /// <summary>
    /// Seeds one synthetic contract. Validation (synthetic tag, actor/reason
    /// markers, date order) fails before any store access. When no contract
    /// exists, the row + audit + ContractEstablished ledger entry commit in
    /// one transaction. When the exact contract already exists, nothing is
    /// written. When a different contract exists, nothing is overwritten.
    /// </summary>
    public async Task<SubscriptionContractSeedResult> SeedAsync(
        SyntheticSubscriptionContractSpec spec,
        string actor,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ValidateSynthetic(spec, actor, reason);
        Guid operationId = DeterministicOperationId(spec);
        ct.ThrowIfCancellationRequested();

        RegistrySubscriptionRecord? current = await _store.GetAsync(spec.TenantId, ct).ConfigureAwait(false);
        if (current is not null)
        {
            return Describe(existing: current, spec, operationId);
        }

        var audit = new RegistrySubscriptionAudit(
            operationId, actor.Trim(), SeedAuditAction, reason.Trim(), "Applied");
        var write = new RegistrySubscriptionWrite(
            spec.TenantId,
            SubscriptionState.Active,
            spec.PeriodStartUtc.ToUniversalTime(),
            spec.PeriodEndUtc.ToUniversalTime(),
            spec.GraceEndUtc?.ToUniversalTime(),
            spec.RetentionEndUtc?.ToUniversalTime(),
            operationId.ToString("D", CultureInfo.InvariantCulture),
            LastSuspensionOperationId: null);
        var ledger = new SubscriptionLedgerWrite(
            spec.TenantId,
            operationId,
            SubscriptionLedgerKind.ContractEstablished,
            SubscriptionState.Unknown,
            SubscriptionState.Active,
            write.PeriodStartUtc,
            write.PeriodEndUtc,
            write.GraceEndUtc,
            write.RetentionEndUtc,
            actor.Trim(),
            reason.Trim(),
            _clock.GetUtcNow());

        RegistrySubscriptionRecord? inserted = await _store.InsertAsync(
            write, audit, ledger, ct).ConfigureAwait(false);
        if (inserted is not null)
        {
            return new SubscriptionContractSeedResult(
                spec.TenantId, operationId, SubscriptionSeedStatus.Seeded,
                inserted, "SyntheticContractSeeded");
        }

        // Insert lost a race (or the deterministic operation was already
        // applied): re-read live and describe what is actually stored.
        RegistrySubscriptionRecord? raced = await _store.GetAsync(spec.TenantId, ct).ConfigureAwait(false);
        return raced is null
            ? new SubscriptionContractSeedResult(
                spec.TenantId, operationId, SubscriptionSeedStatus.Failed,
                null, SeedFailedCode)
            : Describe(raced, spec, operationId);
    }

    /// <summary>
    /// Seeds many synthetic contracts with per-spec isolation: one spec's
    /// conflict or failure never stops the remaining specs, and no spec is
    /// applied twice within the batch beyond the store's own idempotency.
    /// </summary>
    public async Task<IReadOnlyList<SubscriptionContractSeedResult>> SeedManyAsync(
        IEnumerable<SyntheticSubscriptionContractSpec> specs,
        string actor,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(specs);
        // Batch-level synthetic tagging is validated up front for actor/reason;
        // each spec's own tag is validated inside SeedAsync before its write.
        RequireSyntheticText(actor, nameof(actor));
        RequireSyntheticText(reason, nameof(reason));

        var results = new List<SubscriptionContractSeedResult>();
        foreach (SyntheticSubscriptionContractSpec spec in specs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                results.Add(await SeedAsync(spec, actor, reason, ct).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Report a code only: exception text is never propagated
                // into results that a caller might log or persist.
                Guid operationId = Guid.Empty;
                try
                {
                    operationId = DeterministicOperationId(spec);
                }
                catch (ArgumentException)
                {
                    // Untaggable spec (e.g. empty tenant): id stays Empty.
                }

                results.Add(new SubscriptionContractSeedResult(
                    spec.TenantId, operationId, SubscriptionSeedStatus.Failed,
                    null, SeedFailedCode));
            }
        }

        return results;
    }

    private static SubscriptionContractSeedResult Describe(
        RegistrySubscriptionRecord existing,
        SyntheticSubscriptionContractSpec spec,
        Guid operationId)
    {
        bool matches = existing.StoredState == SubscriptionState.Active
            && existing.PeriodStartUtc == spec.PeriodStartUtc.ToUniversalTime()
            && existing.PeriodEndUtc == spec.PeriodEndUtc.ToUniversalTime()
            && existing.GraceEndUtc == spec.GraceEndUtc?.ToUniversalTime()
            && existing.RetentionEndUtc == spec.RetentionEndUtc?.ToUniversalTime();
        return matches
            ? new SubscriptionContractSeedResult(
                spec.TenantId, operationId, SubscriptionSeedStatus.AlreadySeeded,
                existing, AlreadySeededCode)
            : new SubscriptionContractSeedResult(
                spec.TenantId, operationId, SubscriptionSeedStatus.Conflict,
                existing, SeedConflictCode);
    }

    private static void ValidateSynthetic(
        SyntheticSubscriptionContractSpec spec,
        string actor,
        string reason)
    {
        if (spec.TenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(spec));
        }

        if (!spec.IsSynthetic)
        {
            throw new ArgumentException(
                "SubscriptionContractSeeder only accepts specs explicitly tagged synthetic (IsSynthetic).",
                nameof(spec));
        }

        RequireSyntheticText(actor, nameof(actor));
        RequireSyntheticText(reason, nameof(reason));

        DateTimeOffset start = spec.PeriodStartUtc.ToUniversalTime();
        DateTimeOffset end = spec.PeriodEndUtc.ToUniversalTime();
        if (end <= start)
        {
            throw new ArgumentException("Synthetic period end must be after its start.", nameof(spec));
        }

        if (spec.GraceEndUtc.HasValue && spec.GraceEndUtc.Value.ToUniversalTime() <= end)
        {
            throw new ArgumentException("Synthetic grace end must be after the period end.", nameof(spec));
        }

        if (spec.RetentionEndUtc.HasValue && spec.RetentionEndUtc.Value.ToUniversalTime() < start)
        {
            throw new ArgumentException("Synthetic retention end must not precede the period start.", nameof(spec));
        }

        if (SubscriptionSensitiveContentScan.AnyForbidden(actor, reason))
        {
            throw new ArgumentException("Synthetic seed actor/reason must not contain sensitive markers.");
        }
    }

    private static void RequireSyntheticText(string? value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (!value.Contains(SyntheticMarker, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"Synthetic seed {paramName} must carry the explicit '{SyntheticMarker}' marker.",
                paramName);
        }
    }
}
