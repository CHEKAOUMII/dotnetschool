using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>
/// Append-only external ledger for director cutoff revocations and archive
/// purge decisions (contracts §9, verification V19/V22/V31). The ledger is
/// deliberately independent of any registry database copy: entries are
/// hash-chained by a contiguous sequence and, when a key is configured,
/// HMAC-authenticated, contain no school data, and are never edited or
/// removed. Replaying an append with the same event id and payload returns
/// the original entry (idempotent retry from an outbox); the same event id
/// with a different payload is a conflict. This type records evidence only -
/// it performs no archival, deletion or activation itself.
/// </summary>
public sealed class DirectorLicenseExternalLedger
{
    /// <summary>Fingerprint/linkage value before sequence 1.</summary>
    public const string GenesisFingerprint =
        "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>Archive retention window between a proven cutoff and purge eligibility.</summary>
    public static readonly TimeSpan PurgeWindow = TimeSpan.FromDays(90);

    private const string PayloadDomain = "pencil2.director-license.external-ledger.v1";
    private const string AuthenticationDomain = "pencil2.director-license.external-ledger-auth.v1";

    private readonly object _gate = new();
    private readonly List<DirectorLicenseExternalLedgerEntry> _entries = [];
    private readonly byte[]? _authenticationKey;

    /// <summary>
    /// Opens an empty ledger. When <paramref name="authenticationKey"/> is
    /// supplied (at least 16 bytes) every entry is HMAC-authenticated;
    /// verification with a key then requires a valid tag on every entry.
    /// </summary>
    public DirectorLicenseExternalLedger(byte[]? authenticationKey = null)
    {
        if (authenticationKey is { Length: > 0 } && authenticationKey.Length < 16)
        {
            throw new ArgumentException(
                "The external ledger authentication key must be at least 16 bytes.", nameof(authenticationKey));
        }

        _authenticationKey = authenticationKey is { Length: > 0 } ? authenticationKey.ToArray() : null;
    }

    /// <summary>Snapshot of the recorded entries in sequence order.</summary>
    public IReadOnlyList<DirectorLicenseExternalLedgerEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    /// <summary>Highest recorded sequence, or 0 when empty.</summary>
    public long LastSequence
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Fingerprint of the last entry, or the genesis value when empty.</summary>
    public string LastFingerprint
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count == 0 ? GenesisFingerprint : _entries[^1].Fingerprint;
            }
        }
    }

    /// <summary>
    /// Appends one evidence entry, assigning the next sequence number and
    /// chain/authentication values. A replay with the same event id and the
    /// same payload returns the existing entry unchanged.
    /// </summary>
    /// <exception cref="ArgumentException">The request is malformed (empty ids, generation &lt; 1, purge deadline not equal to cutoff + 90 days, missing archive id for purge kinds).</exception>
    /// <exception cref="InvalidOperationException">The event id already exists with a different payload.</exception>
    public DirectorLicenseExternalLedgerEntry Append(DirectorLicenseExternalLedgerAppendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        lock (_gate)
        {
            DirectorLicenseExternalLedgerEntry? existing =
                _entries.FirstOrDefault(entry => entry.EventId == request.EventId);
            if (existing is not null)
            {
                if (!MatchesPayload(existing, request))
                {
                    throw new InvalidOperationException(
                        "The external ledger event id already exists with a different payload; refusing to rewrite evidence.");
                }

                return existing;
            }

            long seq = _entries.Count + 1L;
            string previous = _entries.Count == 0 ? GenesisFingerprint : _entries[^1].Fingerprint;
            long? archiveGeneration = IsPurgeKind(request.Kind)
                ? request.ArchiveGeneration ?? request.Generation
                : request.ArchiveGeneration;
            long? accessGeneration = request.Kind == DirectorLicenseExternalEventKind.Revocation
                ? request.AccessGeneration ?? request.Generation
                : request.AccessGeneration;
            var entry = new DirectorLicenseExternalLedgerEntry
            {
                Seq = seq,
                EventId = request.EventId,
                Kind = request.Kind,
                TenantId = request.TenantId,
                Generation = request.Generation,
                ArchiveGeneration = archiveGeneration,
                AccessGeneration = accessGeneration,
                ArchiveId = request.ArchiveId,
                OccurredAtUtc = request.OccurredAtUtc.ToUniversalTime(),
                CutoffAtUtc = request.CutoffAtUtc?.ToUniversalTime(),
                PurgeAtUtc = request.PurgeAtUtc?.ToUniversalTime(),
                PreviousFingerprint = previous,
                Fingerprint = string.Empty,
                AuthenticationTag = string.Empty,
            };
            string fingerprint = ComputeFingerprint(entry);
            entry = entry with
            {
                Fingerprint = fingerprint,
                AuthenticationTag = ComputeAuthenticationTag(fingerprint, _authenticationKey),
            };
            _entries.Add(entry);
            return entry;
        }
    }

    /// <summary>
    /// Verifies a ledger snapshot: contiguous sequence from 1, predecessor
    /// linkage, recomputed fingerprints, generation-specific fields, the
    /// cutoff+90 purge rule, duplicate event ids, and - when a key is
    /// supplied or any entry carries a tag - HMAC authentication.
    /// An empty snapshot verifies as a valid genesis ledger; callers that
    /// require evidence must treat "unavailable" (null) separately.
    /// </summary>
    public static DirectorLicenseExternalLedgerVerification Verify(
        IReadOnlyList<DirectorLicenseExternalLedgerEntry>? entries,
        byte[]? authenticationKey = null)
    {
        if (entries is null)
        {
            return new DirectorLicenseExternalLedgerVerification(
                IsValid: false,
                Blockers: [DirectorLicenseRecoveryBlockers.ExternalLedgerUnavailable],
                LastSequence: 0,
                LastFingerprint: GenesisFingerprint);
        }

        var blockers = new List<string>();
        void Add(string blocker)
        {
            if (!blockers.Contains(blocker, StringComparer.Ordinal))
            {
                blockers.Add(blocker);
            }
        }

        bool keySupplied = authenticationKey is { Length: > 0 };
        if (keySupplied && authenticationKey!.Length < 16)
        {
            Add(DirectorLicenseRecoveryBlockers.ExternalLedgerAuthenticationFailed);
        }

        var seenEventIds = new HashSet<Guid>();
        string expectedPrevious = GenesisFingerprint;
        long expectedSeq = 1;
        foreach (DirectorLicenseExternalLedgerEntry entry in entries)
        {
            if (entry is null)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
                continue;
            }

            if (entry.Seq != expectedSeq)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerSequenceGap);
            }

            if (!string.Equals(entry.PreviousFingerprint, expectedPrevious, StringComparison.OrdinalIgnoreCase))
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerFingerprintMismatch);
            }

            bool duplicateEvent = entry.EventId != Guid.Empty && !seenEventIds.Add(entry.EventId);
            if (duplicateEvent)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerDuplicateEvent);
            }
            else if (entry.EventId == Guid.Empty
                || entry.TenantId == Guid.Empty
                || entry.Generation < 1)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            if (IsPurgeKind(entry.Kind) && entry.ArchiveId is null)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            if (entry.ArchiveGeneration is < 1 || entry.AccessGeneration is < 1)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            if (entry.Kind == DirectorLicenseExternalEventKind.Revocation
                && entry.AccessGeneration is { } explicitAccessGen
                && explicitAccessGen != entry.Generation)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            if (IsPurgeKind(entry.Kind)
                && entry.ArchiveGeneration is { } explicitArchiveGen
                && explicitArchiveGen != entry.Generation)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
            }

            if (entry.CutoffAtUtc is not null && entry.PurgeAtUtc is not null
                && entry.PurgeAtUtc.Value.ToUniversalTime()
                    != entry.CutoffAtUtc.Value.ToUniversalTime() + PurgeWindow)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerPurgeDeadlineMismatch);
            }

            if (entry.PurgeAtUtc is not null && entry.CutoffAtUtc is null)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerPurgeDeadlineMismatch);
            }

            string expectedFingerprint;
            try
            {
                expectedFingerprint = ComputeFingerprint(entry);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerMalformedEntry);
                expectedPrevious = entry.Fingerprint ?? GenesisFingerprint;
                expectedSeq++;
                continue;
            }

            if (!string.Equals(entry.Fingerprint, expectedFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerFingerprintMismatch);
            }

            bool tagPresent = !string.IsNullOrWhiteSpace(entry.AuthenticationTag);
            if (keySupplied)
            {
                string expectedTag = ComputeAuthenticationTag(expectedFingerprint, authenticationKey);
                if (!tagPresent
                    || !CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(entry.AuthenticationTag),
                        Encoding.ASCII.GetBytes(expectedTag)))
                {
                    Add(DirectorLicenseRecoveryBlockers.ExternalLedgerAuthenticationFailed);
                }
            }
            else if (tagPresent)
            {
                // Entries claim authentication the verifier cannot check.
                Add(DirectorLicenseRecoveryBlockers.ExternalLedgerAuthenticationFailed);
            }

            expectedPrevious = entry.Fingerprint ?? GenesisFingerprint;
            expectedSeq++;
        }

        DirectorLicenseExternalLedgerEntry? lastEntry = entries.Count == 0 ? null : entries[^1];
        long lastSequence = lastEntry?.Seq ?? 0;
        string lastFingerprint = lastEntry?.Fingerprint ?? GenesisFingerprint;
        return new DirectorLicenseExternalLedgerVerification(
            IsValid: blockers.Count == 0,
            Blockers: blockers,
            LastSequence: lastSequence,
            LastFingerprint: lastFingerprint);
    }

    /// <summary>True when the entry proves this exact tenant generation was removed or backup-expired.</summary>
    public static bool IsProvenPurge(DirectorLicenseExternalEventKind kind) =>
        kind is DirectorLicenseExternalEventKind.OperationallyDeleted
            or DirectorLicenseExternalEventKind.BackupExpiryVerified;

    /// <summary>True for every purge-family kind (decision through backup expiry).</summary>
    public static bool IsPurgeKind(DirectorLicenseExternalEventKind kind) =>
        kind is DirectorLicenseExternalEventKind.PurgeDecision
            or DirectorLicenseExternalEventKind.OperationallyDeleted
            or DirectorLicenseExternalEventKind.BackupExpiryVerified;

    /// <summary>
    /// Generation-specific proven-purge lookup used by the restore gate and
    /// backup discovery: only an entry for this tenant <em>and</em> this
    /// archive generation (and matching access generation when bound) counts.
    /// Callers must verify the chain first; this helper does not re-verify.
    /// </summary>
    public static bool HasProvenPurge(
        IReadOnlyList<DirectorLicenseExternalLedgerEntry> entries,
        Guid tenantId,
        long archiveGeneration,
        long? expectedAccessGeneration = null) =>
        entries.Any(entry =>
            entry.TenantId == tenantId
            && (entry.ArchiveGeneration ?? entry.Generation) == archiveGeneration
            && IsProvenPurge(entry.Kind)
            && (expectedAccessGeneration is null
                || entry.AccessGeneration is null
                || entry.AccessGeneration == expectedAccessGeneration));

    /// <summary>Exports the ledger as canonical JSON lines (one entry per line, fixed field order).</summary>
    public IReadOnlyList<string> ExportLines()
    {
        lock (_gate)
        {
            return _entries.Select(ToLine).ToArray();
        }
    }

    /// <summary>
    /// Imports JSON lines produced by <see cref="ExportLines"/> and verifies
    /// the full chain before returning the ledger. Any malformed, gapped or
    /// unauthenticated line throws; nothing is partially trusted.
    /// </summary>
    /// <exception cref="InvalidDataException">A line is malformed or the chain does not verify.</exception>
    public static DirectorLicenseExternalLedger ImportLines(
        IEnumerable<string> lines,
        byte[]? authenticationKey = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var entries = new List<DirectorLicenseExternalLedgerEntry>();
        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            LedgerLine? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<LedgerLine>(line, LineJsonOptions);
            }
            catch (JsonException)
            {
                throw new InvalidDataException("An external ledger line is malformed JSON.");
            }

            if (parsed is null)
            {
                throw new InvalidDataException("An external ledger line is malformed JSON.");
            }

            entries.Add(new DirectorLicenseExternalLedgerEntry
            {
                Seq = parsed.Seq,
                EventId = parsed.EventId,
                Kind = parsed.Kind,
                TenantId = parsed.TenantId,
                Generation = parsed.Generation,
                ArchiveGeneration = parsed.ArchiveGeneration,
                AccessGeneration = parsed.AccessGeneration,
                ArchiveId = parsed.ArchiveId,
                OccurredAtUtc = parsed.OccurredAtUtc,
                CutoffAtUtc = parsed.CutoffAtUtc,
                PurgeAtUtc = parsed.PurgeAtUtc,
                PreviousFingerprint = parsed.PreviousFingerprint,
                Fingerprint = parsed.Fingerprint,
                AuthenticationTag = parsed.AuthenticationTag,
            });
        }

        DirectorLicenseExternalLedgerVerification verification = Verify(entries, authenticationKey);
        if (!verification.IsValid)
        {
            throw new InvalidDataException(
                "The external ledger does not verify ("
                + string.Join(",", verification.Blockers)
                + "); refusing to import it.");
        }

        var ledger = new DirectorLicenseExternalLedger(authenticationKey);
        ledger._entries.AddRange(entries);
        return ledger;
    }

    private static readonly JsonSerializerOptions LineJsonOptions = new()
    {
        PropertyNamingPolicy = null,
        // Kind is written as its name ("Revocation", ...) so backup.sh can
        // match proven-purge evidence textually, generation-specifically.
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record LedgerLine(
        [property: JsonPropertyName("seq")] long Seq,
        [property: JsonPropertyName("eventId")] Guid EventId,
        [property: JsonPropertyName("kind")] DirectorLicenseExternalEventKind Kind,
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

    private static string ToLine(DirectorLicenseExternalLedgerEntry entry) =>
        JsonSerializer.Serialize(
            new LedgerLine(
                entry.Seq,
                entry.EventId,
                entry.Kind,
                entry.TenantId,
                entry.Generation,
                entry.ArchiveId,
                entry.OccurredAtUtc.ToUniversalTime(),
                entry.CutoffAtUtc?.ToUniversalTime(),
                entry.PurgeAtUtc?.ToUniversalTime(),
                entry.PreviousFingerprint,
                entry.Fingerprint,
                entry.AuthenticationTag,
                entry.ArchiveGeneration,
                entry.AccessGeneration),
            LineJsonOptions);

    private static void ValidateRequest(DirectorLicenseExternalLedgerAppendRequest request)
    {
        if (request.EventId == Guid.Empty)
        {
            throw new ArgumentException("An external ledger event requires a non-empty event id.", nameof(request));
        }

        if (request.TenantId == Guid.Empty)
        {
            throw new ArgumentException("An external ledger event requires a non-empty tenant id.", nameof(request));
        }

        if (request.Generation < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Generation, "Generation must be at least 1.");
        }

        if (request.ArchiveGeneration is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.ArchiveGeneration, "Archive generation must be at least 1.");
        }

        if (request.AccessGeneration is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.AccessGeneration, "Access generation must be at least 1.");
        }

        if (request.Kind == DirectorLicenseExternalEventKind.Revocation
            && request.AccessGeneration is { } explicitAccessGen
            && explicitAccessGen != request.Generation)
        {
            throw new ArgumentException("Revocation access generation must match Generation.", nameof(request));
        }

        if (IsPurgeKind(request.Kind)
            && request.ArchiveGeneration is { } explicitArchiveGen
            && explicitArchiveGen != request.Generation)
        {
            throw new ArgumentException("Purge archive generation must match Generation.", nameof(request));
        }

        if (IsPurgeKind(request.Kind) && request.ArchiveId is null)
        {
            throw new ArgumentException("Purge evidence requires an archive id; revocation-only evidence may omit it.", nameof(request));
        }

        if (request.PurgeAtUtc is not null && request.CutoffAtUtc is null)
        {
            throw new ArgumentException("A purge deadline requires its proven cutoff (cutoff + 90 days).", nameof(request));
        }

        if (request.CutoffAtUtc is not null && request.PurgeAtUtc is not null
            && request.PurgeAtUtc.Value.ToUniversalTime()
                != request.CutoffAtUtc.Value.ToUniversalTime() + PurgeWindow)
        {
            throw new ArgumentException("The purge deadline must equal the proven cutoff plus 90 days.", nameof(request));
        }
    }

    private static bool MatchesPayload(
        DirectorLicenseExternalLedgerEntry entry,
        DirectorLicenseExternalLedgerAppendRequest request)
    {
        long? expectedArchiveGen = IsPurgeKind(request.Kind)
            ? request.ArchiveGeneration ?? request.Generation
            : request.ArchiveGeneration;
        long? expectedAccessGen = request.Kind == DirectorLicenseExternalEventKind.Revocation
            ? request.AccessGeneration ?? request.Generation
            : request.AccessGeneration;

        return entry.Kind == request.Kind
            && entry.TenantId == request.TenantId
            && entry.Generation == request.Generation
            && entry.ArchiveGeneration == expectedArchiveGen
            && entry.AccessGeneration == expectedAccessGen
            && entry.ArchiveId == request.ArchiveId
            && entry.OccurredAtUtc == request.OccurredAtUtc.ToUniversalTime()
            && entry.CutoffAtUtc == request.CutoffAtUtc?.ToUniversalTime()
            && entry.PurgeAtUtc == request.PurgeAtUtc?.ToUniversalTime();
    }

    private static string ComputeFingerprint(DirectorLicenseExternalLedgerEntry entry)
    {
        string generationMaterial = entry.ArchiveGeneration is not null || entry.AccessGeneration is not null
            ? $"|ag:{entry.ArchiveGeneration?.ToString(CultureInfo.InvariantCulture) ?? "-"}|xg:{entry.AccessGeneration?.ToString(CultureInfo.InvariantCulture) ?? "-"}"
            : string.Empty;
        string payload = string.Create(
            CultureInfo.InvariantCulture,
            $"{PayloadDomain}|{entry.Seq}|{entry.EventId:D}|{entry.Kind}|{entry.TenantId:D}|{entry.Generation}|{entry.ArchiveId?.ToString("D") ?? "-"}|{Format(entry.OccurredAtUtc)}|{Format(entry.CutoffAtUtc)}|{Format(entry.PurgeAtUtc)}|{entry.PreviousFingerprint}{generationMaterial}");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    private static string ComputeAuthenticationTag(string fingerprint, byte[]? key)
    {
        if (key is not { Length: > 0 })
        {
            return string.Empty;
        }

        byte[] mac = HMACSHA256.HashData(
            key,
            Encoding.UTF8.GetBytes(AuthenticationDomain + "|" + fingerprint));
        return Convert.ToHexStringLower(mac);
    }

    private static string Format(DateTimeOffset? value) =>
        value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? "-";

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
