// Wave-9 safe subscription-ledger export (feature 15): builds ONE tenant's
// redacted ledger package (canonical JSON payload + isolated-manifest
// fingerprints) for verification and coordinator-owned delivery.
//
// Safety contract:
// * Authorization reuses the existing gate: only actors who may authorize a
//   full export (platform operator, or the Directeur of the same tenant —
//   PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport) reach the
//   builder; everyone else is rejected before any store read.
// * The payload contains ONLY subscription facts: tenant id, contract
//   dates/states, ledger entries (operation ids, kinds, states, dates,
//   revision, actor, reason, fingerprints). It structurally cannot contain
//   credential references, connection strings, session tokens or student /
//   staff data — none of those exist in the subscription record or ledger.
// * Free-text fields (actor, reason) are scanned with
//   SubscriptionSensitiveContentScan; a forbidden marker fails the export
//   closed instead of redacting silently (a scrubbed history would not be
//   the history). The chain is verified before packaging; a broken chain
//   also fails closed.
// * Production delivery is intentionally NOT implemented here: the export
//   destination/mechanism is an undecided contract question (wave-7/8
//   remaining). Wave 10 adds SubscriptionLocalExportDeliveryWriter, an
//   EXPERIMENT-ONLY local-folder writer (explicit operator destination
//   inside an allowed root, atomic publish, per-tenant isolation,
//   integrity-checked reads, opt-in retention) in
//   SubscriptionExportDelivery.cs; it sends nothing over any network and
//   the production destination plus the final separation-of-duties scope
//   for full export remain open human decisions. This service still
//   returns the verified package in memory.
//
// DISABLED BY DEFAULT in the sense that nothing registers or calls this
// service yet; building a package changes no production state.
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Thrown when a ledger export must fail closed. Carries only a stable
/// reason code — never tenant, operator, payload or offending-text detail.
/// </summary>
public sealed class SubscriptionLedgerExportDeniedException : InvalidOperationException
{
    public SubscriptionLedgerExportDeniedException(string reasonCode)
        : base($"Subscription ledger export denied ({reasonCode}).")
    {
        ReasonCode = reasonCode;
    }

    public string ReasonCode { get; }
}

/// <summary>
/// One built export package: the payload files plus their manifest and the
/// manifest sidecar fingerprint. <see cref="Verify"/> re-checks the package
/// through the same isolated manifest rules used for full exports.
/// </summary>
public sealed record SubscriptionLedgerExportPackage(
    Guid TenantId,
    string ExportOperationId,
    DateTimeOffset ExportedAtUtc,
    IReadOnlyList<ExportFileContentIsolated> Files,
    ExportPackageManifestIsolated Manifest,
    string ManifestFingerprintHex)
{
    /// <summary>Verifies files against the manifest for this tenant.</summary>
    public ExportManifestVerificationResultIsolated Verify() =>
        Manifest.Verify(TenantId, Files, ManifestFingerprintHex);
}

/// <summary>
/// Builds redacted, chain-verified subscription-ledger export packages.
/// See the file header for the safety contract; construction and the pure
/// builder are side-effect free, and the store-backed builder only reads.
/// </summary>
public sealed class SubscriptionLedgerExportService
{
    /// <summary>Payload file name inside the package.</summary>
    public const string PayloadFileName = "subscription-ledger.json";

    private readonly RegistrySubscriptionStore _store;
    private readonly TimeProvider _clock;

    public SubscriptionLedgerExportService(RegistrySubscriptionStore store, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>
    /// Loads one tenant's contract + ledger and builds its package.
    /// Requires the wave-9 migration (ledger table). Fails closed with
    /// <see cref="SubscriptionLedgerExportDeniedException"/> for
    /// unauthorized actors, missing contracts, broken chains and sensitive
    /// free-text markers.
    /// </summary>
    public async Task<SubscriptionLedgerExportPackage> BuildPackageAsync(
        ActorIdentityIsolated actor,
        Guid tenantId,
        string exportOperationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireAuthorized(actor, tenantId);
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        RegistrySubscriptionRecord? record = await _store.GetAsync(tenantId, ct).ConfigureAwait(false);
        if (record is null)
        {
            throw new SubscriptionLedgerExportDeniedException(
                SubscriptionEnforcement.SubscriptionMissingCode);
        }

        IReadOnlyList<SubscriptionLedgerEntry> entries = await _store.GetLedgerAsync(tenantId, ct).ConfigureAwait(false);
        return BuildPackage(actor, record, entries, exportOperationId, _clock.GetUtcNow());
    }

    /// <summary>
    /// Pure builder over already-loaded facts (also the test surface):
    /// authorization, sensitive scan, chain verification, canonical payload,
    /// manifest. <paramref name="exportOperationId"/> is the coordinator's
    /// export operation label; no delivery semantics are attached here.
    /// </summary>
    public static SubscriptionLedgerExportPackage BuildPackage(
        ActorIdentityIsolated actor,
        RegistrySubscriptionRecord record,
        IReadOnlyList<SubscriptionLedgerEntry> entries,
        string exportOperationId,
        DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrWhiteSpace(exportOperationId);

        RequireAuthorized(actor, record.TenantId);

        foreach (SubscriptionLedgerEntry entry in entries)
        {
            if (entry is null || entry.TenantId != record.TenantId)
            {
                throw new SubscriptionLedgerExportDeniedException("LedgerTenantMismatch");
            }

            if (SubscriptionSensitiveContentScan.AnyForbidden(entry.Actor, entry.Reason))
            {
                throw new SubscriptionLedgerExportDeniedException("SensitiveContentRejected");
            }
        }

        SubscriptionLedgerChainVerification chain = SubscriptionLedgerChain.Verify(entries);
        if (!chain.IsValid)
        {
            throw new SubscriptionLedgerExportDeniedException(chain.ReasonCode);
        }

        DateTimeOffset exportedAt = exportedAtUtc.ToUniversalTime();
        byte[] payload = BuildPayload(record, entries, exportedAt);
        var file = new ExportFileContentIsolated(PayloadFileName, payload);
        var manifest = new ExportPackageManifestIsolated(
            record.TenantId,
            exportOperationId.Trim(),
            exportedAt,
            [new ExportFileEntryIsolated(
                PayloadFileName,
                ExportPackageManifestIsolated.ComputeSha256Hex(payload),
                payload.LongLength)]);
        string fingerprint = ExportPackageManifestIsolated.ComputeManifestFingerprint(manifest);
        return new SubscriptionLedgerExportPackage(
            record.TenantId,
            exportOperationId.Trim(),
            exportedAt,
            [file],
            manifest,
            fingerprint);
    }

    private static void RequireAuthorized(ActorIdentityIsolated actor, Guid tenantId)
    {
        if (tenantId == Guid.Empty
            || !PlatformSchoolIdentityGateIsolated.CanAuthorizeFullExport(actor, tenantId))
        {
            throw new SubscriptionLedgerExportDeniedException("ExportNotAuthorized");
        }
    }

    private static byte[] BuildPayload(
        RegistrySubscriptionRecord record,
        IReadOnlyList<SubscriptionLedgerEntry> entries,
        DateTimeOffset exportedAtUtc)
    {
        var builder = new StringBuilder(1024 + (entries.Count * 384));
        builder.Append("{\n");
        builder.Append("  \"tenant_id\": ").Append(JsonString(record.TenantId.ToString("D", CultureInfo.InvariantCulture))).Append(",\n");
        builder.Append("  \"exported_at_utc\": ").Append(JsonString(Format(exportedAtUtc))).Append(",\n");
        builder.Append("  \"contract\": {\n");
        builder.Append("    \"stored_state\": ").Append(JsonString(record.StoredState.ToString())).Append(",\n");
        builder.Append("    \"period_start_utc\": ").Append(JsonTimestamp(record.PeriodStartUtc)).Append(",\n");
        builder.Append("    \"period_end_utc\": ").Append(JsonTimestamp(record.PeriodEndUtc)).Append(",\n");
        builder.Append("    \"grace_end_utc\": ").Append(JsonTimestamp(record.GraceEndUtc)).Append(",\n");
        builder.Append("    \"retention_end_utc\": ").Append(JsonTimestamp(record.RetentionEndUtc)).Append(",\n");
        builder.Append("    \"last_renewal_operation_id\": ").Append(JsonStringOrNull(record.LastRenewalOperationId)).Append(",\n");
        builder.Append("    \"last_suspension_operation_id\": ").Append(JsonStringOrNull(record.LastSuspensionOperationId)).Append(",\n");
        builder.Append("    \"revision\": ").Append(record.Revision.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("  },\n");
        builder.Append("  \"ledger\": [");
        for (int i = 0; i < entries.Count; i++)
        {
            SubscriptionLedgerEntry e = entries[i];
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append('\n');
            builder.Append("    {\n");
            builder.Append("      \"seq\": ").Append(e.Seq.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            builder.Append("      \"operation_id\": ").Append(JsonString(e.OperationId.ToString("D", CultureInfo.InvariantCulture))).Append(",\n");
            builder.Append("      \"kind\": ").Append(JsonString(e.Kind.ToString())).Append(",\n");
            builder.Append("      \"from_state\": ").Append(JsonString(e.FromState.ToString())).Append(",\n");
            builder.Append("      \"to_state\": ").Append(JsonString(e.ToState.ToString())).Append(",\n");
            builder.Append("      \"period_start_utc\": ").Append(JsonTimestamp(e.PeriodStartUtc)).Append(",\n");
            builder.Append("      \"period_end_utc\": ").Append(JsonTimestamp(e.PeriodEndUtc)).Append(",\n");
            builder.Append("      \"grace_end_utc\": ").Append(JsonTimestamp(e.GraceEndUtc)).Append(",\n");
            builder.Append("      \"retention_end_utc\": ").Append(JsonTimestamp(e.RetentionEndUtc)).Append(",\n");
            builder.Append("      \"revision_after\": ").Append(e.RevisionAfter.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            builder.Append("      \"actor\": ").Append(JsonString(e.Actor)).Append(",\n");
            builder.Append("      \"reason\": ").Append(JsonString(e.Reason)).Append(",\n");
            builder.Append("      \"occurred_at_utc\": ").Append(JsonString(Format(e.OccurredAtUtc))).Append(",\n");
            builder.Append("      \"prev_fingerprint\": ").Append(JsonStringOrNull(e.PrevFingerprint)).Append(",\n");
            builder.Append("      \"entry_fingerprint\": ").Append(JsonString(e.EntryFingerprint)).Append('\n');
            builder.Append("    }");
        }

        if (entries.Count > 0)
        {
            builder.Append('\n');
            builder.Append("  ");
        }

        builder.Append("]\n");
        builder.Append("}\n");
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static string JsonTimestamp(DateTimeOffset? value) =>
        value.HasValue ? JsonString(Format(value.Value)) : "null";

    private static readonly JsonSerializerOptions JsonOptions = new();

    private static string JsonString(string value) =>
        JsonSerializer.Serialize(value, JsonOptions);

    private static string JsonStringOrNull(string? value) =>
        value is null ? "null" : JsonString(value);
}
