using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic typed cases for unit 17A (verification V21/V24): a director in
/// two institutions, an institution without a director, an institutional
/// balance, multiple directors, and conflicting or missing dates. No
/// PostgreSQL is involved; the pure matcher is exercised directly.
/// </summary>
public sealed class DirectorLicenseDiscoveryMatcherTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2027, 9, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SingleProvenDirectorWithCoherentBalanceIsReadyToLink()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                tenantId,
                directors: [Director("director-a")],
                subscriptionState: "Active",
                start: Start,
                end: End,
                ledgerCount: 1,
                ledgerStart: Start,
                ledgerEnd: End),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(tenantId, classified.TenantId);
        Assert.Equal(DirectorLicenseMatchState.ReadySingleDirector, classified.MatchState);
        Assert.Equal(DirectorLicenseTreatmentDestination.LinkDirectorAndPreserveBalance, classified.Destination);
        Assert.Equal(DirectorLicenseBalanceSource.InstitutionalSubscription, classified.BalanceSource);
        Assert.Equal(Start, classified.PeriodStartUtc);
        Assert.Equal(End, classified.PeriodEndUtc);
        Assert.Equal(1, classified.DirectorCount);
        Assert.Empty(classified.Conflicts);
        Assert.Equal(1, report.ClassifiedCount);
    }

    [Fact]
    public void DirectorInTwoInstitutionsBothSidesGoToReview()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(first, directors: [Director("shared-director")],
                subscriptionState: "Active", start: Start, end: End),
            Institution(second, directors: [Director("shared-director")],
                subscriptionState: "Active", start: Start, end: End),
        ]);

        Assert.Equal(2, report.ClassifiedCount);
        Assert.All(report.Institutions, classified =>
        {
            Assert.Equal(DirectorLicenseMatchState.DirectorInMultipleInstitutions, classified.MatchState);
            Assert.Equal(
                DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership,
                classified.Destination);
            Assert.Contains(DirectorLicenseDiscoveryConflicts.DirectorInMultipleInstitutions, classified.Conflicts);
            Assert.Contains(
                DirectorLicenseDiscoveryConflicts.InstitutionalBalanceWithoutProvenOwner,
                classified.Conflicts);
        });
        Assert.Equal([first, second], report.Institutions.Select(static item => item.TenantId).ToArray());
    }

    [Fact]
    public void InstitutionWithoutDirectorKeepsInstitutionalBalancePendingOwnership()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [],
                subscriptionState: "Active",
                start: Start,
                end: End),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.InstitutionalBalanceNoDirector, classified.MatchState);
        Assert.Equal(
            DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership,
            classified.Destination);
        Assert.Equal(0, classified.DirectorCount);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.NoDirector, classified.Conflicts);
        Assert.Contains(
            DirectorLicenseDiscoveryConflicts.InstitutionalBalanceWithoutProvenOwner,
            classified.Conflicts);
    }

    [Fact]
    public void InstitutionWithoutDirectorOrBalanceNeedsManualReview()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(Guid.NewGuid(), directors: [], subscriptionState: null),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.NoDirector, classified.MatchState);
        Assert.Equal(DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion, classified.Destination);
        Assert.Equal(DirectorLicenseBalanceSource.None, classified.BalanceSource);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.NoDirector, classified.Conflicts);
    }

    [Fact]
    public void MultipleDirectorsWithBalanceGoToReviewWithoutGuessingOwner()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-one"), Director("director-two")],
                subscriptionState: "Active",
                start: Start,
                end: End),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.MultipleDirectors, classified.MatchState);
        Assert.Equal(
            DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership,
            classified.Destination);
        Assert.Equal(2, classified.DirectorCount);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.MultipleDirectors, classified.Conflicts);
        Assert.Contains(
            DirectorLicenseDiscoveryConflicts.InstitutionalBalanceWithoutProvenOwner,
            classified.Conflicts);
    }

    [Fact]
    public void ConflictingDatesEndBeforeStartPausesConversion()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a")],
                subscriptionState: "Active",
                start: End,
                end: Start),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.ConflictingDates, classified.MatchState);
        Assert.Equal(DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion, classified.Destination);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.ConflictingDates, classified.Conflicts);
    }

    [Fact]
    public void ConflictingDatesLedgerPeriodDisagreesWithContractIsReported()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a")],
                subscriptionState: "Active",
                start: Start,
                end: End,
                ledgerCount: 2,
                ledgerStart: Start,
                ledgerEnd: End.AddDays(30)),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.ConflictingDates, classified.MatchState);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.LedgerPeriodMismatch, classified.Conflicts);
    }

    [Fact]
    public void MissingPeriodDatesActiveStateWithoutPeriodIsReported()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a")],
                subscriptionState: "Active",
                start: null,
                end: null),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.ConflictingDates, classified.MatchState);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.MissingPeriodDates, classified.Conflicts);
    }

    [Fact]
    public void GraceStateWithoutGraceEndIsReportedAsMissingDates()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a")],
                subscriptionState: "Grace",
                start: Start,
                end: End),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.ConflictingDates, classified.MatchState);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.MissingPeriodDates, classified.Conflicts);
    }

    [Fact]
    public void LedgerEntriesWithoutContractPeriodAreNotInventedAsBalance()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a")],
                subscriptionState: null,
                ledgerCount: 3,
                ledgerStart: Start,
                ledgerEnd: End),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.LedgerWithoutContract, classified.MatchState);
        Assert.Equal(DirectorLicenseBalanceSource.LedgerOnly, classified.BalanceSource);
        Assert.Equal(DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion, classified.Destination);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.LedgerWithoutContract, classified.Conflicts);
    }

    [Fact]
    public void SingleDirectorWithoutLegacyBalanceNothingToConvert()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a")],
                subscriptionState: "Unknown"),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.SingleDirectorNoLegacyBalance, classified.MatchState);
        Assert.Equal(DirectorLicenseTreatmentDestination.NoLegacyBalanceToConvert, classified.Destination);
        Assert.Equal(DirectorLicenseBalanceSource.None, classified.BalanceSource);
        Assert.Empty(classified.Conflicts);
    }

    [Fact]
    public void UnprovenDirectorIdentityGoesToReview()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [new DirectorLicenseLegacyDirector(Fingerprint: null)],
                subscriptionState: "Active",
                start: Start,
                end: End),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.DirectorIdentityUnproven, classified.MatchState);
        Assert.Equal(DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion, classified.Destination);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.DirectorIdentityUnproven, classified.Conflicts);
    }

    [Fact]
    public void DisabledDirectorAndSuspendedTenantArePreservedNotReactivated()
    {
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(
                Guid.NewGuid(),
                directors: [Director("director-a", disabled: true)],
                subscriptionState: "Active",
                start: Start,
                end: End,
                tenantStatus: "Suspended"),
        ]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.ReadySingleDirector, classified.MatchState);
        Assert.Equal(1, classified.DisabledDirectorCount);
        Assert.Contains(DirectorLicenseDiscoveryNotes.DisabledDirectorPreserved, classified.Notes);
        Assert.Contains(DirectorLicenseDiscoveryNotes.SuspendedTenantPreserved, classified.Notes);
        Assert.Empty(classified.Conflicts);
    }

    [Fact]
    public void RegistryOnlySnapshotIsNeedsReviewNotNoDirector()
    {
        DirectorLicenseLegacyInstitution registryOnly = Institution(
            Guid.NewGuid(),
            directors: [],
            subscriptionState: "Active",
            start: Start,
            end: End) with
        {
            DirectorObservationProvided = false,
        };

        DirectorLicenseDiscoveryReport report =
            DirectorLicenseDiscoveryMatcher.Match([registryOnly]);

        DirectorLicenseDiscoveryInstitution classified = Assert.Single(report.Institutions);
        Assert.Equal(DirectorLicenseMatchState.NeedsManualReview, classified.MatchState);
        Assert.Contains(DirectorLicenseDiscoveryConflicts.DirectorObservationMissing, classified.Conflicts);
        Assert.DoesNotContain(DirectorLicenseDiscoveryConflicts.NoDirector, classified.Conflicts);
    }

    [Fact]
    public void DuplicateTenantRowsAreFlaggedForReview()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(
        [
            Institution(tenantId, directors: [Director("director-a")],
                subscriptionState: "Active", start: Start, end: End),
            Institution(tenantId, directors: [Director("director-b")],
                subscriptionState: "Active", start: Start, end: End),
        ]);

        Assert.Equal(2, report.ClassifiedCount);
        Assert.All(report.Institutions, classified =>
        {
            Assert.Equal(DirectorLicenseMatchState.NeedsManualReview, classified.MatchState);
            Assert.Contains(DirectorLicenseDiscoveryConflicts.DuplicateTenantRow, classified.Conflicts);
        });
    }

    [Fact]
    public void MixedSampleClassifiesEveryInstitutionOnceAndFingerprintDetectsChange()
    {
        Guid ready = Guid.NewGuid();
        Guid noDirector = Guid.NewGuid();
        Guid multiple = Guid.NewGuid();
        Guid sharedA = Guid.NewGuid();
        Guid sharedB = Guid.NewGuid();
        var sample = new List<DirectorLicenseLegacyInstitution>
        {
            Institution(ready, directors: [Director("ready-director")],
                subscriptionState: "Active", start: Start, end: End),
            Institution(noDirector, directors: [],
                subscriptionState: "Active", start: Start, end: End),
            Institution(multiple, directors: [Director("m1"), Director("m2")],
                subscriptionState: "Active", start: Start, end: End),
            Institution(sharedA, directors: [Director("shared-director")],
                subscriptionState: "Active", start: Start, end: End),
            Institution(sharedB, directors: [Director("shared-director")],
                subscriptionState: "Active", start: Start, end: End),
        };

        DirectorLicenseDiscoveryReport report = DirectorLicenseDiscoveryMatcher.Match(sample);

        Assert.Equal(sample.Count, report.ClassifiedCount);
        Assert.Equal(
            sample.Select(static item => item.TenantId).Order().ToArray(),
            report.Institutions.Select(static item => item.TenantId).Order().ToArray());
        Assert.Equal(
            DirectorLicenseDiscoveryMatcher.Match(sample).SnapshotFingerprint,
            report.SnapshotFingerprint);
        Assert.Matches("^[0-9a-f]{64}$", report.SnapshotFingerprint);

        var tampered = sample
            .Select((item, index) => index == 0
                ? item with { PeriodEndUtc = End.AddDays(1) }
                : item)
            .ToList();
        Assert.NotEqual(
            report.SnapshotFingerprint,
            DirectorLicenseDiscoveryMatcher.Match(tampered).SnapshotFingerprint);
    }

    [Fact]
    public void EmptySampleProducesEmptyReport()
    {
        DirectorLicenseDiscoveryReport report =
            DirectorLicenseDiscoveryMatcher.Match([]);

        Assert.Equal(0, report.ClassifiedCount);
        Assert.Empty(report.Institutions);
        Assert.Matches("^[0-9a-f]{64}$", report.SnapshotFingerprint);
    }

    [Fact]
    public void InvalidSnapshotsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(
            () => DirectorLicenseDiscoveryMatcher.Match(null!));
        Assert.Throws<ArgumentException>(
            () => DirectorLicenseDiscoveryMatcher.Match(
            [
                Institution(Guid.Empty, directors: [Director("director-a")]),
            ]));
    }

    private static DirectorLicenseLegacyDirector Director(string fingerprint, bool disabled = false) =>
        new(Fingerprint: fingerprint, Disabled: disabled);

    private static DirectorLicenseLegacyInstitution Institution(
        Guid tenantId,
        IReadOnlyList<DirectorLicenseLegacyDirector> directors,
        string? subscriptionState = null,
        DateTimeOffset? start = null,
        DateTimeOffset? end = null,
        long ledgerCount = 0,
        DateTimeOffset? ledgerStart = null,
        DateTimeOffset? ledgerEnd = null,
        string? tenantStatus = "Active") =>
        new()
        {
            TenantId = tenantId,
            TenantStatus = tenantStatus,
            TenantKind = "Production",
            SubscriptionState = subscriptionState,
            PeriodStartUtc = start,
            PeriodEndUtc = end,
            LedgerEntryCount = ledgerCount,
            LedgerLatestPeriodStartUtc = ledgerStart,
            LedgerLatestPeriodEndUtc = ledgerEnd,
            Directors = directors,
            DirectorObservationProvided = true,
        };
}
