using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic-only evidence for the independent external revocation/purge
/// ledger (contracts §9; verification V19/V31): contiguous authenticated
/// sequence, generation-specific entries, idempotent replay by event id,
/// and tamper/gap detection. No archive, database or production ledger is
/// touched; all keys, tenants and generations are invented here.
/// </summary>
public sealed class DirectorLicenseRecoveryLedgerTests
{
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(static value => (byte)value).ToArray();
    private static readonly byte[] WrongKey = Enumerable.Range(101, 32).Select(static value => (byte)value).ToArray();

    [Fact]
    public void AppendAssignsContiguousSequenceChainAndAuthentication()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();
        Guid archive = Guid.NewGuid();

        DirectorLicenseExternalLedgerEntry revocation = ledger.Append(Revocation(tenant, generation: 4));
        DirectorLicenseExternalLedgerEntry purge = ledger.Append(PurgeDecision(tenant, archive, generation: 4));

        Assert.Equal(1, revocation.Seq);
        Assert.Equal(DirectorLicenseExternalLedger.GenesisFingerprint, revocation.PreviousFingerprint);
        Assert.Equal(2, purge.Seq);
        Assert.Equal(revocation.Fingerprint, purge.PreviousFingerprint);
        Assert.Matches("^[0-9a-f]{64}$", revocation.Fingerprint);
        Assert.Matches("^[0-9a-f]{64}$", purge.AuthenticationTag);
        Assert.Equal(2, ledger.LastSequence);
        Assert.Equal(purge.Fingerprint, ledger.LastFingerprint);

        DirectorLicenseExternalLedgerVerification verification =
            DirectorLicenseExternalLedger.Verify(ledger.Entries, Key);
        Assert.True(verification.IsValid, string.Join(",", verification.Blockers));
        Assert.Empty(verification.Blockers);
    }

    [Fact]
    public void ReplayWithSameEventAndPayloadReturnsOriginalEntryOnce()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();
        Guid eventId = Guid.NewGuid();

        DirectorLicenseExternalLedgerEntry first = ledger.Append(Revocation(tenant, generation: 3, eventId: eventId));
        DirectorLicenseExternalLedgerEntry replay = ledger.Append(Revocation(tenant, generation: 3, eventId: eventId));

        Assert.Equal(first, replay);
        Assert.Single(ledger.Entries);
        Assert.Equal(1, ledger.LastSequence);
    }

    [Fact]
    public void SameEventWithDifferentPayloadIsRefused()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();
        Guid eventId = Guid.NewGuid();
        ledger.Append(Revocation(tenant, generation: 3, eventId: eventId));

        Assert.Throws<InvalidOperationException>(
            () => ledger.Append(Revocation(tenant, generation: 4, eventId: eventId)));
        Assert.Single(ledger.Entries);
    }

    [Fact]
    public void PurgeDeadlineMustEqualCutoffPlusNinetyDays()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();

        DirectorLicenseExternalLedgerEntry entry = ledger.Append(PurgeDecision(
            tenant, Guid.NewGuid(), generation: 2, purgeAt: Cutoff.AddDays(90)));
        Assert.Equal(Cutoff.AddDays(90), entry.PurgeAtUtc);

        Assert.Throws<ArgumentException>(() => ledger.Append(PurgeDecision(
            tenant, Guid.NewGuid(), generation: 2, purgeAt: Cutoff.AddDays(89))));
        Assert.Single(ledger.Entries);
    }

    [Fact]
    public void PurgeEvidenceWithoutArchiveIdIsMalformed()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            EventId: Guid.NewGuid(),
            Kind: DirectorLicenseExternalEventKind.OperationallyDeleted,
            TenantId: tenant,
            Generation: 2,
            ArchiveId: null,
            OccurredAtUtc: Cutoff.AddDays(91))));
    }

    [Theory]
    [InlineData("tampered-generation")]
    [InlineData("missing-middle-entry")]
    [InlineData("reordered-entries")]
    [InlineData("duplicate-event")]
    [InlineData("wrong-key-verification")]
    public void TamperedGappedOrUnauthenticatedChainFailsVerification(string defect)
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();
        Guid archive = Guid.NewGuid();
        DirectorLicenseExternalLedgerEntry first = ledger.Append(Revocation(tenant, generation: 4));
        DirectorLicenseExternalLedgerEntry second = ledger.Append(PurgeDecision(tenant, archive, generation: 4));
        DirectorLicenseExternalLedgerEntry third = ledger.Append(OperationallyDeleted(tenant, archive, generation: 4));

        IReadOnlyList<DirectorLicenseExternalLedgerEntry> tampered = defect switch
        {
            "tampered-generation" => ledger.Entries
                .Select((entry, index) => index == 1 ? entry with { Generation = 99 } : entry)
                .ToArray(),
            "missing-middle-entry" => [first, third],
            "reordered-entries" => [second, first, third],
            "duplicate-event" => [first, first with { Seq = 2, PreviousFingerprint = first.Fingerprint }, third],
            _ => ledger.Entries,
        };
        byte[]? verifyKey = defect == "wrong-key-verification" ? WrongKey : Key;

        DirectorLicenseExternalLedgerVerification verification =
            DirectorLicenseExternalLedger.Verify(tampered, verifyKey);

        Assert.False(verification.IsValid);
        Assert.NotEmpty(verification.Blockers);
    }

    [Fact]
    public void UnavailableLedgerIsDistinctFromVerifiedEmptyLedger()
    {
        DirectorLicenseExternalLedgerVerification unavailable =
            DirectorLicenseExternalLedger.Verify(null, Key);
        Assert.False(unavailable.IsValid);
        Assert.Contains(DirectorLicenseRecoveryBlockers.ExternalLedgerUnavailable, unavailable.Blockers);

        DirectorLicenseExternalLedgerVerification empty =
            DirectorLicenseExternalLedger.Verify([], Key);
        Assert.True(empty.IsValid);
        Assert.Equal(0, empty.LastSequence);
        Assert.Equal(DirectorLicenseExternalLedger.GenesisFingerprint, empty.LastFingerprint);
    }

    [Fact]
    public void ExportImportRoundTripPreservesAuthenticatedChainAndRefusesTamperedLine()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();
        Guid archive = Guid.NewGuid();
        ledger.Append(Revocation(tenant, generation: 4));
        ledger.Append(OperationallyDeleted(tenant, archive, generation: 4));

        IReadOnlyList<string> lines = ledger.ExportLines();
        Assert.Equal(2, lines.Count);
        Assert.Contains("\"seq\":1", lines[0]);
        Assert.Contains("\"kind\":\"Revocation\"", lines[0]);
        Assert.Contains("\"kind\":\"OperationallyDeleted\"", lines[1]);

        DirectorLicenseExternalLedger imported = DirectorLicenseExternalLedger.ImportLines(lines, Key);
        Assert.Equal(ledger.Entries, imported.Entries);
        Assert.Equal(ledger.LastFingerprint, imported.LastFingerprint);

        string[] tampered = lines.ToArray();
        tampered[1] = tampered[1].Replace("\"generation\":4", "\"generation\":9", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => DirectorLicenseExternalLedger.ImportLines(tampered, Key));

        Assert.Throws<InvalidDataException>(() => DirectorLicenseExternalLedger.ImportLines(
            ["{not-json"], Key));
    }

    [Fact]
    public void ProvenPurgeLookupIsTenantAndGenerationSpecific()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid tenant = Guid.NewGuid();
        Guid otherTenant = Guid.NewGuid();
        Guid archive = Guid.NewGuid();
        ledger.Append(OperationallyDeleted(tenant, archive, generation: 4));

        Assert.True(DirectorLicenseExternalLedger.HasProvenPurge(ledger.Entries, tenant, 4));
        Assert.False(DirectorLicenseExternalLedger.HasProvenPurge(ledger.Entries, tenant, 5));
        Assert.False(DirectorLicenseExternalLedger.HasProvenPurge(ledger.Entries, otherTenant, 4));
    }

    private static DirectorLicenseExternalLedgerAppendRequest Revocation(
        Guid tenantId,
        long generation,
        Guid? eventId = null) => new(
        EventId: eventId ?? Guid.NewGuid(),
        Kind: DirectorLicenseExternalEventKind.Revocation,
        TenantId: tenantId,
        Generation: generation,
        ArchiveId: null,
        OccurredAtUtc: Cutoff);

    private static DirectorLicenseExternalLedgerAppendRequest PurgeDecision(
        Guid tenantId,
        Guid archiveId,
        long generation,
        DateTimeOffset? purgeAt = null) => new(
        EventId: Guid.NewGuid(),
        Kind: DirectorLicenseExternalEventKind.PurgeDecision,
        TenantId: tenantId,
        Generation: generation,
        ArchiveId: archiveId,
        OccurredAtUtc: Cutoff.AddDays(90),
        CutoffAtUtc: Cutoff,
        PurgeAtUtc: purgeAt ?? Cutoff.AddDays(90));

    private static DirectorLicenseExternalLedgerAppendRequest OperationallyDeleted(
        Guid tenantId,
        Guid archiveId,
        long generation) => new(
        EventId: Guid.NewGuid(),
        Kind: DirectorLicenseExternalEventKind.OperationallyDeleted,
        TenantId: tenantId,
        Generation: generation,
        ArchiveId: archiveId,
        OccurredAtUtc: Cutoff.AddDays(91),
        CutoffAtUtc: Cutoff,
        PurgeAtUtc: Cutoff.AddDays(90));
}
