using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

internal enum DirectorSignedLedgerEventKind
{
    Revocation,
    PurgeDecision,
    OperationallyDeleted,
    BackupExpiryVerified,
}

internal sealed record DirectorSignedLedgerEntry(
    [property: JsonPropertyName("seq")] long Seq,
    [property: JsonPropertyName("eventId")] Guid EventId,
    [property: JsonPropertyName("kind")] DirectorSignedLedgerEventKind Kind,
    [property: JsonPropertyName("tenantId")] Guid TenantId,
    [property: JsonPropertyName("generation")] long Generation,
    [property: JsonPropertyName("archiveId")] Guid? ArchiveId,
    [property: JsonPropertyName("occurredAtUtc")] DateTimeOffset OccurredAtUtc,
    [property: JsonPropertyName("cutoffAtUtc")] DateTimeOffset? CutoffAtUtc,
    [property: JsonPropertyName("purgeAtUtc")] DateTimeOffset? PurgeAtUtc,
    [property: JsonPropertyName("previousFingerprint")] string PreviousFingerprint,
    [property: JsonPropertyName("fingerprint")] string Fingerprint,
    [property: JsonPropertyName("authenticationTag")] string AuthenticationTag,
    [property: JsonPropertyName("archiveGeneration"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ArchiveGeneration = null,
    [property: JsonPropertyName("accessGeneration"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? AccessGeneration = null);

internal sealed record DirectorSignedLedgerAppendRequest(
    Guid EventId,
    DirectorSignedLedgerEventKind Kind,
    Guid TenantId,
    long Generation,
    Guid? ArchiveId,
    DateTimeOffset OccurredAtUtc,
    DateTimeOffset? CutoffAtUtc = null,
    DateTimeOffset? PurgeAtUtc = null,
    long? ArchiveGeneration = null,
    long? AccessGeneration = null);

/// <summary>
/// Server-side writer/verifier for the OpenSSL-compatible detached-signed
/// JSONL external revocation/purge ledger (contracts §9, A2). Produces the
/// exact canonical format consumed by <c>backup.sh</c> and
/// <c>DirectorLicenseExternalLedgerFileStore</c>.
/// </summary>
internal static class DirectorSignedExternalLedger
{
    internal const string GenesisFingerprint =
        "0000000000000000000000000000000000000000000000000000000000000000";

    private const string PayloadDomain = "pencil2.director-license.external-ledger.v1";
    private static readonly TimeSpan PurgeWindow = TimeSpan.FromDays(90);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        Converters = { new JsonStringEnumConverter() },
    };

    internal static bool TryLoadAndVerify(
        string ledgerPath,
        string publicKeyPemPath,
        out IReadOnlyList<DirectorSignedLedgerEntry> entries,
        out string? errorCode)
    {
        entries = [];
        errorCode = null;

        if (string.IsNullOrWhiteSpace(ledgerPath) || !File.Exists(ledgerPath))
        {
            errorCode = "external-ledger-unavailable";
            return false;
        }

        if (string.IsNullOrWhiteSpace(publicKeyPemPath) || !File.Exists(publicKeyPemPath))
        {
            errorCode = "external-ledger-public-key-missing";
            return false;
        }

        string sigPath = ledgerPath + ".sig";
        if (!File.Exists(sigPath))
        {
            errorCode = "external-ledger-signature-missing";
            return false;
        }

        byte[] data;
        byte[] signature;
        string publicKeyPem;
        try
        {
            data = File.ReadAllBytes(ledgerPath);
            signature = File.ReadAllBytes(sigPath);
            publicKeyPem = File.ReadAllText(publicKeyPemPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errorCode = "external-ledger-unavailable";
            return false;
        }

        if (signature.Length == 0 || !TryVerifySignature(data, signature, publicKeyPem))
        {
            errorCode = "external-ledger-signature-invalid";
            return false;
        }

        string content;
        try
        {
            content = Utf8NoBom.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            errorCode = "external-ledger-malformed-entry";
            return false;
        }

        var parsed = new List<DirectorSignedLedgerEntry>();
        var seenEvents = new HashSet<Guid>();
        string expectedPrev = GenesisFingerprint;
        long expectedSeq = 1;

        foreach (string rawLine in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            DirectorSignedLedgerEntry? entry;
            try
            {
                entry = JsonSerializer.Deserialize<DirectorSignedLedgerEntry>(rawLine, JsonOptions);
            }
            catch (JsonException)
            {
                errorCode = "external-ledger-malformed-entry";
                return false;
            }

            if (entry is null
                || entry.EventId == Guid.Empty
                || entry.TenantId == Guid.Empty
                || entry.Generation < 1
                || entry.ArchiveGeneration is < 1
                || entry.AccessGeneration is < 1
                || (IsPurgeKind(entry.Kind) && entry.ArchiveId is null))
            {
                errorCode = "external-ledger-malformed-entry";
                return false;
            }

            if (entry.Seq != expectedSeq)
            {
                errorCode = "external-ledger-sequence-gap";
                return false;
            }

            if (!seenEvents.Add(entry.EventId))
            {
                errorCode = "external-ledger-duplicate-event";
                return false;
            }

            if (entry.CutoffAtUtc is not null && entry.PurgeAtUtc is not null
                && entry.PurgeAtUtc.Value.ToUniversalTime() != entry.CutoffAtUtc.Value.ToUniversalTime() + PurgeWindow)
            {
                errorCode = "external-ledger-purge-deadline-mismatch";
                return false;
            }

            if (entry.PurgeAtUtc is not null && entry.CutoffAtUtc is null)
            {
                errorCode = "external-ledger-purge-deadline-mismatch";
                return false;
            }

            if (!string.Equals(entry.PreviousFingerprint, expectedPrev, StringComparison.OrdinalIgnoreCase))
            {
                errorCode = "external-ledger-fingerprint-mismatch";
                return false;
            }

            string computed = ComputeFingerprint(entry);
            if (!string.Equals(entry.Fingerprint, computed, StringComparison.OrdinalIgnoreCase))
            {
                errorCode = "external-ledger-fingerprint-mismatch";
                return false;
            }

            parsed.Add(entry);
            expectedPrev = entry.Fingerprint;
            expectedSeq++;
        }

        entries = parsed;
        return true;
    }

    internal static int AppendAndSignAtomic(
        string ledgerPath,
        string privateKeyPemPath,
        string publicKeyPemPath,
        IEnumerable<DirectorSignedLedgerAppendRequest> requests)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(privateKeyPemPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyPemPath);
        ArgumentNullException.ThrowIfNull(requests);

        var entries = new List<DirectorSignedLedgerEntry>();
        if (File.Exists(ledgerPath))
        {
            if (!TryLoadAndVerify(ledgerPath, publicKeyPemPath, out IReadOnlyList<DirectorSignedLedgerEntry> existing, out string? error))
            {
                throw new InvalidDataException($"Existing external ledger failed verification ({error}).");
            }

            entries.AddRange(existing);
        }

        int added = 0;
        foreach (DirectorSignedLedgerAppendRequest req in requests)
        {
            ValidateRequest(req);
            DirectorSignedLedgerEntry? existing = entries.FirstOrDefault(e => e.EventId == req.EventId);
            if (existing is not null)
            {
                if (!MatchesPayload(existing, req))
                {
                    throw new InvalidOperationException("External ledger event id already exists with a different payload.");
                }

                continue;
            }

            long seq = entries.Count + 1L;
            string previous = entries.Count == 0 ? GenesisFingerprint : entries[^1].Fingerprint;
            long? archiveGen = IsPurgeKind(req.Kind) ? req.ArchiveGeneration ?? req.Generation : req.ArchiveGeneration;
            long? accessGen = req.Kind == DirectorSignedLedgerEventKind.Revocation
                ? req.AccessGeneration ?? req.Generation
                : req.AccessGeneration;

            var draft = new DirectorSignedLedgerEntry(
                Seq: seq,
                EventId: req.EventId,
                Kind: req.Kind,
                TenantId: req.TenantId,
                Generation: req.Generation,
                ArchiveId: req.ArchiveId,
                OccurredAtUtc: req.OccurredAtUtc.ToUniversalTime(),
                CutoffAtUtc: req.CutoffAtUtc?.ToUniversalTime(),
                PurgeAtUtc: req.PurgeAtUtc?.ToUniversalTime(),
                PreviousFingerprint: previous,
                Fingerprint: string.Empty,
                AuthenticationTag: string.Empty,
                ArchiveGeneration: archiveGen,
                AccessGeneration: accessGen);
            string fp = ComputeFingerprint(draft);
            entries.Add(draft with { Fingerprint = fp });
            added++;
        }

        if (added == 0 && File.Exists(ledgerPath) && File.Exists(ledgerPath + ".sig"))
        {
            return 0;
        }

        string privateKeyPem = File.ReadAllText(privateKeyPemPath, Encoding.UTF8);
        string publicKeyPem = File.ReadAllText(publicKeyPemPath, Encoding.UTF8);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(ledgerPath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string serialized = entries.Count == 0
            ? string.Empty
            : string.Join('\n', entries.Select(e => JsonSerializer.Serialize(e, JsonOptions))) + "\n";
        byte[] payloadBytes = Utf8NoBom.GetBytes(serialized);
        byte[] signatureBytes = SignBytes(payloadBytes, privateKeyPem);
        if (!TryVerifySignature(payloadBytes, signatureBytes, publicKeyPem))
        {
            throw new InvalidOperationException("Signing key does not match the configured public key.");
        }

        string sigPath = ledgerPath + ".sig";
        string tmpLedger = ledgerPath + ".tmp." + Guid.NewGuid().ToString("N");
        string tmpSig = sigPath + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(tmpLedger, payloadBytes);
            File.WriteAllBytes(tmpSig, signatureBytes);
            File.Move(tmpLedger, ledgerPath, overwrite: true);
            File.Move(tmpSig, sigPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpLedger))
            {
                File.Delete(tmpLedger);
            }

            if (File.Exists(tmpSig))
            {
                File.Delete(tmpSig);
            }
        }

        return added;
    }

    internal static async Task<int> SyncFromRegistryAsync(
        NpgsqlDataSource registry,
        string ledgerPath,
        string privateKeyPemPath,
        string publicKeyPemPath,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var requests = new List<DirectorSignedLedgerAppendRequest>();

        await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var transfers = new NpgsqlCommand(
            """
            SELECT tr.id, tr.source_tenant_id, tr.cutoff, tr.archive_id, tr.archive_generation,
                   tr.cutoff, CASE WHEN to_jsonb(tr) ? 'revoked_access_generation' THEN (to_jsonb(tr)->>'revoked_access_generation')::bigint + 1 ELSE t.access_generation END
            FROM director.transfer_operations tr
            JOIN registry.tenants t ON t.tenant_id = tr.source_tenant_id
            WHERE tr.status IN ('CutoffEffective', 'SourceClosed', 'AwaitingDestination', 'Completed')
              AND tr.cutoff IS NOT NULL
            ORDER BY tr.cutoff, tr.id
            """, connection))
        {
            await using NpgsqlDataReader reader = await transfers.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid transferId = reader.GetGuid(0);
                Guid tenantId = reader.GetGuid(1);
                DateTimeOffset cutoff = reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime();
                Guid? archiveId = reader.IsDBNull(3) ? null : reader.GetGuid(3);
                long? archiveGen = reader.IsDBNull(4) ? null : reader.GetInt64(4);
                DateTimeOffset occurredAt = reader.GetFieldValue<DateTimeOffset>(5).ToUniversalTime();
                long currentAccessGen = reader.GetInt64(6);
                long revokedAccessGen = Math.Max(1L, currentAccessGen - 1L);

                requests.Add(new DirectorSignedLedgerAppendRequest(
                    EventId: DeterministicEventId(tenantId, archiveId.HasValue ? "Revocation" : "Cutoff", transferId),
                    Kind: DirectorSignedLedgerEventKind.Revocation,
                    TenantId: tenantId,
                    Generation: revokedAccessGen,
                    ArchiveId: archiveId,
                    OccurredAtUtc: occurredAt,
                    CutoffAtUtc: cutoff,
                    PurgeAtUtc: cutoff + PurgeWindow,
                    ArchiveGeneration: archiveGen,
                    AccessGeneration: revokedAccessGen));
            }
        }

        await using (var archives = new NpgsqlCommand(
            """
            SELECT a.id, a.tenant_id, a.generation, a.cutoff, a.purge_at, a.status, CASE WHEN to_jsonb(a) ? 'closed_access_generation' THEN (to_jsonb(a)->>'closed_access_generation')::bigint ELSE t.access_generation END
            FROM director.archives a
            JOIN registry.tenants t ON t.tenant_id = a.tenant_id
            WHERE a.status IN ('PurgePending', 'PurgeOverdue', 'Purging', 'OperationallyDeleted', 'BackupExpiryVerified')
            ORDER BY a.cutoff, a.id
            """, connection))
        {
            await using NpgsqlDataReader reader = await archives.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid archiveId = reader.GetGuid(0);
                Guid tenantId = reader.GetGuid(1);
                long archiveGen = reader.GetInt64(2);
                DateTimeOffset cutoff = reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime();
                DateTimeOffset purgeAt = reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime();
                string status = reader.GetString(5);
                long accessGen = reader.GetInt64(6);

                DirectorSignedLedgerEventKind kind = status switch
                {
                    DirectorArchiveStatuses.OperationallyDeleted => DirectorSignedLedgerEventKind.OperationallyDeleted,
                    DirectorArchiveStatuses.BackupExpiryVerified => DirectorSignedLedgerEventKind.BackupExpiryVerified,
                    _ => DirectorSignedLedgerEventKind.PurgeDecision,
                };
                string kindKey = kind.ToString();

                requests.Add(new DirectorSignedLedgerAppendRequest(
                    EventId: DeterministicEventId(tenantId, kindKey, archiveId),
                    Kind: kind,
                    TenantId: tenantId,
                    Generation: archiveGen,
                    ArchiveId: archiveId,
                    OccurredAtUtc: purgeAt,
                    CutoffAtUtc: cutoff,
                    PurgeAtUtc: purgeAt,
                    ArchiveGeneration: archiveGen,
                    AccessGeneration: accessGen));
            }
        }

        return AppendAndSignAtomic(ledgerPath, privateKeyPemPath, publicKeyPemPath, requests);
    }

    internal static bool IsPurgeKind(DirectorSignedLedgerEventKind kind) =>
        kind is DirectorSignedLedgerEventKind.PurgeDecision
            or DirectorSignedLedgerEventKind.OperationallyDeleted
            or DirectorSignedLedgerEventKind.BackupExpiryVerified;

    private static void ValidateRequest(DirectorSignedLedgerAppendRequest request)
    {
        if (request.EventId == Guid.Empty || request.TenantId == Guid.Empty || request.Generation < 1)
        {
            throw new ArgumentException("External ledger append request has invalid identifiers or generation.", nameof(request));
        }

        if (IsPurgeKind(request.Kind) && request.ArchiveId is null)
        {
            throw new ArgumentException("Purge ledger entry requires an archive id.", nameof(request));
        }

        if (request.PurgeAtUtc is not null && request.CutoffAtUtc is null)
        {
            throw new ArgumentException("Purge deadline requires a cutoff timestamp.", nameof(request));
        }

        if (request.CutoffAtUtc is not null && request.PurgeAtUtc is not null
            && request.PurgeAtUtc.Value.ToUniversalTime() != request.CutoffAtUtc.Value.ToUniversalTime() + PurgeWindow)
        {
            throw new ArgumentException("Purge deadline must equal cutoff + 90 days.", nameof(request));
        }
    }

    private static bool MatchesPayload(DirectorSignedLedgerEntry entry, DirectorSignedLedgerAppendRequest req)
    {
        long? expectedArchiveGen = IsPurgeKind(req.Kind) ? req.ArchiveGeneration ?? req.Generation : req.ArchiveGeneration;
        long? expectedAccessGen = req.Kind == DirectorSignedLedgerEventKind.Revocation
            ? req.AccessGeneration ?? req.Generation
            : req.AccessGeneration;

        return entry.Kind == req.Kind
            && entry.TenantId == req.TenantId
            && entry.Generation == req.Generation
            && entry.ArchiveGeneration == expectedArchiveGen
            && entry.AccessGeneration == expectedAccessGen
            && entry.ArchiveId == req.ArchiveId
            && entry.OccurredAtUtc == req.OccurredAtUtc.ToUniversalTime()
            && entry.CutoffAtUtc == req.CutoffAtUtc?.ToUniversalTime()
            && entry.PurgeAtUtc == req.PurgeAtUtc?.ToUniversalTime();
    }

    private static string ComputeFingerprint(DirectorSignedLedgerEntry entry)
    {
        string generationMaterial = entry.ArchiveGeneration is not null || entry.AccessGeneration is not null
            ? $"|ag:{entry.ArchiveGeneration?.ToString(CultureInfo.InvariantCulture) ?? "-"}|xg:{entry.AccessGeneration?.ToString(CultureInfo.InvariantCulture) ?? "-"}"
            : string.Empty;
        string payload = string.Create(
            CultureInfo.InvariantCulture,
            $"{PayloadDomain}|{entry.Seq}|{entry.EventId:D}|{entry.Kind}|{entry.TenantId:D}|{entry.Generation}|{entry.ArchiveId?.ToString("D") ?? "-"}|{entry.OccurredAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}|{entry.CutoffAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "-"}|{entry.PurgeAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "-"}|{entry.PreviousFingerprint}{generationMaterial}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static byte[] SignBytes(byte[] data, string privateKeyPem)
    {
        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(privateKeyPem);
            return rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(privateKeyPem);
            return ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
    }

    private static bool TryVerifySignature(byte[] data, byte[] signature, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem))
        {
            return false;
        }

        try
        {
            using RSA rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            // Try ECDSA below.
        }

        try
        {
            using ECDsa ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    internal static Guid DeterministicEventId(Guid tenantId, string kind, Guid sourceId)
    {
        string input = string.Create(CultureInfo.InvariantCulture, $"pencil2-ledger:{tenantId:D}:{kind}:{sourceId:D}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x40);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        return new Guid(guidBytes);
    }
}

/// <summary>
/// Real <see cref="IDirectorArchiveExternalProof"/> backed by the signed
/// external revocation/purge ledger file (<see cref="DirectorSignedExternalLedger"/>).
/// Fails closed when the file, detached signature, or public key is missing or
/// invalid, or when a purge entry already exists for the archive generation.
/// </summary>
internal sealed class DirectorExternalLedgerArchiveProof(
    string ledgerPath,
    string publicKeyPemPath) : IDirectorArchiveExternalProof
{
    private readonly string _ledgerPath = ledgerPath;
    private readonly string _publicKeyPemPath = publicKeyPemPath;

    public Task<bool> VerifyRevocationCheckpointAsync(Guid tenantId, long generation, string checkpointRef, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(checkpointRef)
            || !DirectorSignedExternalLedger.TryLoadAndVerify(_ledgerPath, _publicKeyPemPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _))
        {
            return Task.FromResult(false);
        }

        bool hasRevocation = entries.Any(e =>
            e.TenantId == tenantId
            && e.Kind == DirectorSignedLedgerEventKind.Revocation
            && e.ArchiveGeneration == generation
            && string.Equals(checkpointRef, BuildCheckpointRef(e), StringComparison.Ordinal));

        bool generationPurged = entries.Any(e =>
            e.TenantId == tenantId
            && (e.ArchiveGeneration ?? e.Generation) == generation
            && DirectorSignedExternalLedger.IsPurgeKind(e.Kind));

        return Task.FromResult(hasRevocation && !generationPurged);
    }

    public Task<bool> VerifyPurgeDecisionAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(proofRef)
            || !DirectorSignedExternalLedger.TryLoadAndVerify(_ledgerPath, _publicKeyPemPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _))
        {
            return Task.FromResult(false);
        }

        bool verified = entries.Any(e =>
            e.TenantId == tenantId
            && e.ArchiveId == archiveId
            && (e.ArchiveGeneration ?? e.Generation) == generation
            && e.Kind == DirectorSignedLedgerEventKind.PurgeDecision
            && string.Equals(proofRef, BuildCheckpointRef(e), StringComparison.Ordinal));
        return Task.FromResult(verified);
    }

    public Task<bool> VerifyBackupExpiryAsync(Guid archiveId, Guid tenantId, long generation, string proofRef, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(proofRef)
            || !DirectorSignedExternalLedger.TryLoadAndVerify(_ledgerPath, _publicKeyPemPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _))
        {
            return Task.FromResult(false);
        }

        bool verified = entries.Any(e =>
            e.TenantId == tenantId
            && e.ArchiveId == archiveId
            && (e.ArchiveGeneration ?? e.Generation) == generation
            && e.Kind == DirectorSignedLedgerEventKind.BackupExpiryVerified
            && string.Equals(proofRef, BuildCheckpointRef(e), StringComparison.Ordinal));
        return Task.FromResult(verified);
    }

    public Task<bool> VerifyDeletionAsync(Guid archiveId, Guid tenantId, long generation, long accessGeneration,
        string proofRef, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DirectorSignedExternalLedger.TryLoadAndVerify(
            _ledgerPath, _publicKeyPemPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out _)
            && entries.Any(e => e.TenantId == tenantId && e.ArchiveId == archiveId
                && e.ArchiveGeneration == generation && e.AccessGeneration == accessGeneration
                && e.Kind is DirectorSignedLedgerEventKind.OperationallyDeleted or DirectorSignedLedgerEventKind.BackupExpiryVerified
                && string.Equals(proofRef, BuildCheckpointRef(e), StringComparison.Ordinal)));
    }

    internal static string BuildCheckpointRef(DirectorSignedLedgerEntry entry) =>
        string.Create(CultureInfo.InvariantCulture, $"ledger-seq:{entry.Seq}:{entry.EventId:D}:{entry.Fingerprint}");
}
