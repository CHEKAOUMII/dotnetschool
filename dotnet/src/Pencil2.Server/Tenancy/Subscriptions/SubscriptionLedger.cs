// Wave-9 subscription ledger (feature 15): append-only, hash-chained history
// of subscription contract changes on top of the current-state row in
// registry.tenant_subscriptions. Each entry is appended by
// RegistrySubscriptionStore in the SAME transaction as the contract write it
// describes, so the current row and its history can never diverge by a
// committed half. Entries chain per tenant: entry_fingerprint covers the
// previous entry's fingerprint for that tenant, making later tampering
// detectable by SubscriptionLedgerChain.Verify.
//
// This ledger is DISABLED BY DEFAULT: PlatformAdminService only supplies
// ledger writes when constructed with ledgerEnabled: true, and the wave-9
// migration must be applied by the coordinator first (see
// wave9-subscription-ledger-migration.sql.txt). Nothing here assumes a
// contractual period, grace length, retention length or price: every date
// is an explicit caller-supplied contract fact, and nulls stay null.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>What kind of subscription change one ledger entry records.</summary>
public enum SubscriptionLedgerKind
{
    /// <summary>First contract row created for the tenant (renew from missing).</summary>
    ContractEstablished,

    /// <summary>Existing contract replaced by a renewal.</summary>
    ContractRenewed,

    /// <summary>Existing contract extended (same start, later end).</summary>
    ContractExtended,

    /// <summary>Commercial subscription-suspend (stored ReadOnly; no operational effect).</summary>
    SubscriptionSuspended,

    /// <summary>
    /// Background state advance: stored state materialized from contract
    /// dates by SubscriptionStateAdvanceService (e.g. Active -> Grace).
    /// </summary>
    StateAdvanced,
}

/// <summary>
/// One ledger append as requested by a mutation (before the store fills in
/// the resulting revision and the chain fingerprints). Dates are the
/// contract dates AFTER the mutation, copied verbatim; they are explicit
/// caller parameters, never invented here.
/// </summary>
public sealed record SubscriptionLedgerWrite(
    Guid TenantId,
    Guid OperationId,
    SubscriptionLedgerKind Kind,
    SubscriptionState FromState,
    SubscriptionState ToState,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    string Actor,
    string Reason,
    DateTimeOffset OccurredAtUtc)
{
    /// <summary>Validates identity fields and returns a normalized copy.</summary>
    public SubscriptionLedgerWrite Validate()
    {
        if (TenantId == Guid.Empty)
        {
            throw new ArgumentException("Ledger tenant id must not be empty.", nameof(TenantId));
        }

        if (OperationId == Guid.Empty)
        {
            throw new ArgumentException("Ledger operation id must not be empty.", nameof(OperationId));
        }

        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "Unknown ledger kind.");
        }

        if (!Enum.IsDefined(FromState))
        {
            throw new ArgumentOutOfRangeException(nameof(FromState), FromState, "Unknown from-state.");
        }

        if (!Enum.IsDefined(ToState))
        {
            throw new ArgumentOutOfRangeException(nameof(ToState), ToState, "Unknown to-state.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(Reason);
        if (Actor.Trim().Length > 256 || Reason.Trim().Length > 500
            || ContainsControlCharacters(Actor) || ContainsControlCharacters(Reason))
        {
            throw new ArgumentException("Ledger actor/reason exceeds its length limit or contains control characters.");
        }

        return this with
        {
            PeriodStartUtc = PeriodStartUtc?.ToUniversalTime(),
            PeriodEndUtc = PeriodEndUtc?.ToUniversalTime(),
            GraceEndUtc = GraceEndUtc?.ToUniversalTime(),
            RetentionEndUtc = RetentionEndUtc?.ToUniversalTime(),
            Actor = Actor.Trim(),
            Reason = Reason.Trim(),
            OccurredAtUtc = OccurredAtUtc.ToUniversalTime(),
        };
    }

    private static bool ContainsControlCharacters(string value)
    {
        foreach (char c in value)
        {
            if (char.IsControl(c))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// One persisted ledger row: the write fields plus the store-assigned
/// sequence, the revision the contract reached, and the chain fingerprints.
/// </summary>
public sealed record SubscriptionLedgerEntry(
    long Seq,
    Guid TenantId,
    Guid OperationId,
    SubscriptionLedgerKind Kind,
    SubscriptionState FromState,
    SubscriptionState ToState,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    long RevisionAfter,
    string Actor,
    string Reason,
    DateTimeOffset OccurredAtUtc,
    string? PrevFingerprint,
    string EntryFingerprint);

/// <summary>
/// Canonical fingerprint of one ledger entry. The same computation is used
/// when appending (inside the store transaction) and when verifying an
/// exported history, so a stored entry that no longer matches its
/// fingerprint is detectable. Format is versioned ("v1|...") so a future
/// change never silently reinterprets stored fingerprints.
/// </summary>
public static class SubscriptionLedgerFingerprint
{
    /// <summary>Fingerprint of the first entry of a tenant chain is chained to this.</summary>
    public const string GenesisPrevFingerprint = "GENESIS";

    /// <summary>Computes the entry fingerprint for the given field values.</summary>
    public static string Compute(
        Guid tenantId,
        Guid operationId,
        SubscriptionLedgerKind kind,
        SubscriptionState fromState,
        SubscriptionState toState,
        DateTimeOffset? periodStartUtc,
        DateTimeOffset? periodEndUtc,
        DateTimeOffset? graceEndUtc,
        DateTimeOffset? retentionEndUtc,
        long revisionAfter,
        string actor,
        string reason,
        DateTimeOffset occurredAtUtc,
        string? prevFingerprint)
    {
        var builder = new StringBuilder(384);
        builder.Append("v1|tenant=").Append(tenantId.ToString("D", CultureInfo.InvariantCulture));
        builder.Append("|op=").Append(operationId.ToString("D", CultureInfo.InvariantCulture));
        builder.Append("|kind=").Append(kind.ToString());
        builder.Append("|from=").Append(fromState.ToString());
        builder.Append("|to=").Append(toState.ToString());
        builder.Append("|start=").Append(FormatTimestamp(periodStartUtc));
        builder.Append("|end=").Append(FormatTimestamp(periodEndUtc));
        builder.Append("|grace=").Append(FormatTimestamp(graceEndUtc));
        builder.Append("|retention=").Append(FormatTimestamp(retentionEndUtc));
        builder.Append("|rev=").Append(revisionAfter.ToString(CultureInfo.InvariantCulture));
        builder.Append("|actor=").Append(actor);
        builder.Append("|reason=").Append(reason);
        builder.Append("|at=").Append(FormatTimestamp(occurredAtUtc.ToUniversalTime()));
        builder.Append("|prev=").Append(prevFingerprint ?? GenesisPrevFingerprint);
        return Hex(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    /// <summary>Recomputes the fingerprint of a stored entry.</summary>
    public static string Compute(SubscriptionLedgerEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return Compute(
            entry.TenantId,
            entry.OperationId,
            entry.Kind,
            entry.FromState,
            entry.ToState,
            entry.PeriodStartUtc,
            entry.PeriodEndUtc,
            entry.GraceEndUtc,
            entry.RetentionEndUtc,
            entry.RevisionAfter,
            entry.Actor,
            entry.Reason,
            entry.OccurredAtUtc,
            entry.PrevFingerprint);
    }

    internal static string FormatTimestamp(DateTimeOffset? value) =>
        value.HasValue
            ? value.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
            : "-";

    internal static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    internal static string Hex(byte[] bytes) =>
        Convert.ToHexString(bytes).ToLowerInvariant();
}

/// <summary>Outcome of verifying one tenant's ledger chain.</summary>
public sealed record SubscriptionLedgerChainVerification(
    bool IsValid,
    long? BrokenAtSeq,
    string Detail)
{
    /// <summary>Stable machine code for the outcome.</summary>
    public string ReasonCode => IsValid ? "LedgerChainValid" : "LedgerChainBroken";
}

/// <summary>
/// Pure chain verification over stored entries (any source: store reads or a
/// presented export). Entries must be presented in ascending seq order for
/// one tenant; verification fails at the first entry whose stored prev
/// fingerprint does not equal the previous entry's fingerprint, or whose
/// recomputed fingerprint differs from the stored one. An empty history is
/// valid (a tenant may have no ledger entries yet).
/// </summary>
public static class SubscriptionLedgerChain
{
    public static SubscriptionLedgerChainVerification Verify(IReadOnlyList<SubscriptionLedgerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        string? expectedPrev = null;
        Guid? tenant = null;
        long previousSeq = 0;
        foreach (SubscriptionLedgerEntry entry in entries)
        {
            if (entry is null)
            {
                return new SubscriptionLedgerChainVerification(false, null, "Ledger contains a null entry.");
            }

            tenant ??= entry.TenantId;
            if (entry.TenantId != tenant.Value)
            {
                return new SubscriptionLedgerChainVerification(false, entry.Seq, "Ledger mixes tenants.");
            }

            if (entry.Seq <= previousSeq)
            {
                return new SubscriptionLedgerChainVerification(false, entry.Seq, "Ledger sequence is not strictly increasing.");
            }

            previousSeq = entry.Seq;

            if (!string.Equals(entry.PrevFingerprint, expectedPrev, StringComparison.Ordinal))
            {
                return new SubscriptionLedgerChainVerification(false, entry.Seq, "Ledger chain link does not match the previous entry.");
            }

            string recomputed;
            try
            {
                recomputed = SubscriptionLedgerFingerprint.Compute(entry);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return new SubscriptionLedgerChainVerification(false, entry.Seq, "Ledger entry cannot be fingerprinted.");
            }

            if (!string.Equals(recomputed, entry.EntryFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                return new SubscriptionLedgerChainVerification(false, entry.Seq, "Ledger entry fingerprint does not match its content.");
            }

            expectedPrev = entry.EntryFingerprint;
        }

        return new SubscriptionLedgerChainVerification(true, null, "Ledger chain is intact.");
    }
}

/// <summary>
/// Fail-closed scanner for sensitive markers in ledger free-text fields
/// (actor, reason). The subscription store accepts no secrets by
/// construction, but free-text reasons are caller supplied; a marker hit
/// means the text must never leave in an export. Matching is substring,
/// case-insensitive; the scanner returns only a boolean so no offending
/// value is ever echoed into logs or exceptions.
/// </summary>
public static class SubscriptionSensitiveContentScan
{
    private static readonly string[] ForbiddenMarkers =
    [
        "password",
        "passwd",
        "pwd=",
        "secret",
        "token",
        "api_key",
        "apikey",
        "credential_ref",
        "vault://",
        "connectionstring",
        "connection string",
        "host=",
        "database=",
        "username=",
        "user id=",
        "userid=",
    ];

    /// <summary>True when any forbidden marker appears in <paramref name="value"/>.</summary>
    public static bool ContainsForbiddenMarker(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (string marker in ForbiddenMarkers)
        {
            if (value.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when any supplied text carries a forbidden marker.</summary>
    public static bool AnyForbidden(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (ContainsForbiddenMarker(value))
            {
                return true;
            }
        }

        return false;
    }
}
