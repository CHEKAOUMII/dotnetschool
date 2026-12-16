using System.Runtime.CompilerServices;
using Pencil2.Migrator.Schools.DirectorLicenses.Cutover;
using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic typed cases for unit 17B planning (verification V21/V24/V25):
/// ambiguous 17A states never convert, freezes and rollbacks claim no owner,
/// stale fingerprints reject, and only an explicit reviewed mapping may link
/// a proven director. No PostgreSQL is involved; the pure planner is
/// exercised directly. The PostgreSQL scenarios live in
/// <see cref="DirectorLicenseCutoverPostgresTests"/>.
/// </summary>
public sealed class DirectorLicenseCutoverPlannerTests
{
    private static readonly string Fingerprint = new('a', 64);
    private static readonly DateTimeOffset Start = new(2026, 9, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = new(2027, 9, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReadyPersonalValidMappingProducesPaidPreservationPlanWithActiveAssignment()
    {
        Guid tenantId = Guid.NewGuid();
        Guid directorId = Guid.NewGuid();
        DirectorLicenseCutoverPlanResult result = DirectorLicenseCutoverPlanner.Plan(
            Report(ReadyRow(tenantId)),
            Request(tenantId, DirectorLicenseEntitlementMode.Personal,
                new DirectorLicenseCutoverMapping(directorId, LocalUserId: 42)));

        Assert.True(result.IsValid, string.Join(",", result.Reasons));
        DirectorLicenseCutoverPlan plan = result.Plan!;
        Assert.Equal(tenantId, plan.TenantId);
        Assert.Equal(DirectorLicenseEntitlementMode.Personal, plan.TargetMode);
        Assert.Equal(directorId, plan.DirectorId);
        Assert.Equal(42L, plan.LocalUserId);
        Assert.Equal(DirectorLicenseCutoverAssignmentStatuses.Active, plan.AssignmentStatus);
        Assert.Equal(Start, plan.PeriodStartUtc);
        Assert.Equal(End, plan.PeriodEndUtc);
        Assert.True(plan.PreserveLegacyBalanceAsPaid);
        Assert.Equal(Fingerprint, plan.SnapshotFingerprint);
    }

    [Fact]
    public void ReadyPersonalDisabledDirectorProducesVerifiedAssignmentPlan()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryInstitution row = ReadyRow(tenantId) with { DisabledDirectorCount = 1 };
        DirectorLicenseCutoverPlanResult result = DirectorLicenseCutoverPlanner.Plan(
            Report(row),
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping()));

        Assert.True(result.IsValid, string.Join(",", result.Reasons));
        Assert.Equal(DirectorLicenseCutoverAssignmentStatuses.Verified, result.Plan!.AssignmentStatus);
    }

    [Fact]
    public void ReadyShadowCarriesPeriodForComparisonButPreservesNothing()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseCutoverPlanResult result = DirectorLicenseCutoverPlanner.Plan(
            Report(ReadyRow(tenantId)),
            Request(tenantId, DirectorLicenseEntitlementMode.Shadow, Mapping()));

        Assert.True(result.IsValid, string.Join(",", result.Reasons));
        Assert.False(result.Plan!.PreserveLegacyBalanceAsPaid);
        Assert.Null(result.Plan.AssignmentStatus);
        Assert.Equal(Start, result.Plan.PeriodStartUtc);
        Assert.Equal(End, result.Plan.PeriodEndUtc);
    }

    [Fact]
    public void SingleDirectorWithoutLegacyBalancePersonalAllowedWithoutPeriod()
    {
        Guid tenantId = Guid.NewGuid();
        var row = new DirectorLicenseDiscoveryInstitution(
            TenantId: tenantId,
            TenantStatus: "Active",
            MatchState: DirectorLicenseMatchState.SingleDirectorNoLegacyBalance,
            DirectorCount: 1,
            DisabledDirectorCount: 0,
            BalanceSource: DirectorLicenseBalanceSource.None,
            PeriodStartUtc: null,
            PeriodEndUtc: null,
            Conflicts: [],
            Notes: [],
            Destination: DirectorLicenseTreatmentDestination.NoLegacyBalanceToConvert);

        DirectorLicenseCutoverPlanResult result = DirectorLicenseCutoverPlanner.Plan(
            Report(row),
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping()));

        Assert.True(result.IsValid, string.Join(",", result.Reasons));
        Assert.False(result.Plan!.PreserveLegacyBalanceAsPaid);
        Assert.Null(result.Plan.PeriodStartUtc);
        Assert.Null(result.Plan.PeriodEndUtc);
        Assert.Equal(DirectorLicenseCutoverAssignmentStatuses.Active, result.Plan.AssignmentStatus);
    }

    [Theory]
    [InlineData(DirectorLicenseMatchState.MultipleDirectors)]
    [InlineData(DirectorLicenseMatchState.DirectorInMultipleInstitutions)]
    [InlineData(DirectorLicenseMatchState.InstitutionalBalanceNoDirector)]
    [InlineData(DirectorLicenseMatchState.ConflictingDates)]
    [InlineData(DirectorLicenseMatchState.LedgerWithoutContract)]
    [InlineData(DirectorLicenseMatchState.NeedsManualReview)]
    [InlineData(DirectorLicenseMatchState.DirectorIdentityUnproven)]
    [InlineData(DirectorLicenseMatchState.NoDirector)]
    public void AmbiguousStatesNeverEnterShadowOrPersonal(DirectorLicenseMatchState state)
    {
        Guid tenantId = Guid.NewGuid();
        int directors = state switch
        {
            DirectorLicenseMatchState.MultipleDirectors => 2,
            DirectorLicenseMatchState.InstitutionalBalanceNoDirector => 0,
            DirectorLicenseMatchState.NoDirector => 0,
            _ => 1,
        };
        var row = new DirectorLicenseDiscoveryInstitution(
            TenantId: tenantId,
            TenantStatus: "Active",
            MatchState: state,
            DirectorCount: directors,
            DisabledDirectorCount: 0,
            BalanceSource: DirectorLicenseBalanceSource.InstitutionalSubscription,
            PeriodStartUtc: Start,
            PeriodEndUtc: End,
            Conflicts: [],
            Notes: [],
            Destination: DirectorLicenseTreatmentDestination.ManualReviewBeforeConversion);

        foreach (DirectorLicenseEntitlementMode target in new[]
        {
            DirectorLicenseEntitlementMode.Shadow,
            DirectorLicenseEntitlementMode.Personal,
        })
        {
            DirectorLicenseCutoverPlanResult result = DirectorLicenseCutoverPlanner.Plan(
                Report(row),
                Request(tenantId, target, Mapping()));
            Assert.False(result.IsValid);
            Assert.Contains(DirectorLicenseCutoverRejectReasons.AmbiguousMatchState, result.Reasons);
        }
    }

    [Fact]
    public void FreezeForAmbiguousTenantIsValidWithoutMappingAndMappingIsRejected()
    {
        Guid tenantId = Guid.NewGuid();
        var row = new DirectorLicenseDiscoveryInstitution(
            TenantId: tenantId,
            TenantStatus: "Active",
            MatchState: DirectorLicenseMatchState.MultipleDirectors,
            DirectorCount: 2,
            DisabledDirectorCount: 0,
            BalanceSource: DirectorLicenseBalanceSource.InstitutionalSubscription,
            PeriodStartUtc: Start,
            PeriodEndUtc: End,
            Conflicts: [DirectorLicenseDiscoveryConflicts.MultipleDirectors],
            Notes: [],
            Destination: DirectorLicenseTreatmentDestination.PreserveInstitutionalBalancePendingOwnership);

        DirectorLicenseCutoverPlanResult freeze = DirectorLicenseCutoverPlanner.Plan(
            Report(row),
            Request(tenantId, DirectorLicenseEntitlementMode.Frozen, mapping: null));
        Assert.True(freeze.IsValid, string.Join(",", freeze.Reasons));
        Assert.Null(freeze.Plan!.DirectorId);
        Assert.False(freeze.Plan.PreserveLegacyBalanceAsPaid);

        DirectorLicenseCutoverPlanResult withMapping = DirectorLicenseCutoverPlanner.Plan(
            Report(row),
            Request(tenantId, DirectorLicenseEntitlementMode.Frozen, Mapping()));
        Assert.False(withMapping.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.MappingForbiddenForFreeze, withMapping.Reasons);
    }

    [Fact]
    public void RollbackToLegacyWithoutMappingIsValidWithMappingIsRejected()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = Report(ReadyRow(tenantId));

        DirectorLicenseCutoverPlanResult rollback = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Legacy, mapping: null));
        Assert.True(rollback.IsValid, string.Join(",", rollback.Reasons));

        DirectorLicenseCutoverPlanResult withMapping = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Legacy, Mapping()));
        Assert.False(withMapping.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.MappingForbiddenForRollback, withMapping.Reasons);
    }

    [Fact]
    public void StaleOrMalformedFingerprintIsRejected()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = Report(ReadyRow(tenantId));

        DirectorLicenseCutoverPlanResult mismatched = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping(),
                fingerprint: new string('b', 64)));
        Assert.False(mismatched.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.SnapshotFingerprintMismatch, mismatched.Reasons);

        DirectorLicenseCutoverPlanResult malformed = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping(),
                fingerprint: "not-a-fingerprint"));
        Assert.False(malformed.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.InvalidSnapshotFingerprint, malformed.Reasons);
    }

    [Fact]
    public void TenantMissingFromReportAndDuplicateTenantRowsAreRejected()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = Report(ReadyRow(Guid.NewGuid()));

        DirectorLicenseCutoverPlanResult missing = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping()));
        Assert.False(missing.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.TenantNotInReport, missing.Reasons);

        DirectorLicenseDiscoveryReport duplicated = Report(ReadyRow(tenantId), ReadyRow(tenantId));
        DirectorLicenseCutoverPlanResult duplicate = DirectorLicenseCutoverPlanner.Plan(
            duplicated,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping()));
        Assert.False(duplicate.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.DuplicateTenantInReport, duplicate.Reasons);
    }

    [Fact]
    public void ReadyPersonalMissingOrIncompleteMappingIsRejected()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = Report(ReadyRow(tenantId));

        DirectorLicenseCutoverPlanResult missing = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, mapping: null));
        Assert.False(missing.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.MappingRequired, missing.Reasons);

        DirectorLicenseCutoverPlanResult emptyDirector = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal,
                new DirectorLicenseCutoverMapping(Guid.Empty, LocalUserId: 7)));
        Assert.False(emptyDirector.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.MappingIncomplete, emptyDirector.Reasons);

        DirectorLicenseCutoverPlanResult noLocal = DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal,
                new DirectorLicenseCutoverMapping(Guid.NewGuid(), LocalUserId: null)));
        Assert.False(noLocal.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.MappingIncomplete, noLocal.Reasons);
    }

    [Fact]
    public void InconsistentReadyRowIsRejected()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryInstitution row = ReadyRow(tenantId) with
        {
            Destination = DirectorLicenseTreatmentDestination.NoLegacyBalanceToConvert,
        };
        DirectorLicenseCutoverPlanResult result = DirectorLicenseCutoverPlanner.Plan(
            Report(row),
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping()));

        Assert.False(result.IsValid);
        Assert.Contains(DirectorLicenseCutoverRejectReasons.InconsistentDiscoveryReport, result.Reasons);
    }

    [Fact]
    public void ProgrammerErrorsThrow()
    {
        Guid tenantId = Guid.NewGuid();
        DirectorLicenseDiscoveryReport report = Report(ReadyRow(tenantId));

        Assert.Throws<ArgumentException>(() => DirectorLicenseCutoverPlanner.Plan(
            report,
            Request(tenantId, DirectorLicenseEntitlementMode.Personal, Mapping(), operationId: Guid.Empty)));
        Assert.Throws<ArgumentException>(() => DirectorLicenseCutoverPlanner.Plan(
            report,
            new DirectorLicenseCutoverRequest(
                Guid.NewGuid(), Guid.Empty, Fingerprint, Mapping(),
                DirectorLicenseEntitlementMode.Personal, "owner", "synthetic")));
        Assert.Throws<ArgumentException>(() => DirectorLicenseCutoverPlanner.Plan(
            report,
            new DirectorLicenseCutoverRequest(
                Guid.NewGuid(), tenantId, Fingerprint, Mapping(),
                DirectorLicenseEntitlementMode.Personal, "  ", "synthetic")));
        Assert.Throws<ArgumentNullException>(() => DirectorLicenseCutoverPlanner.Plan(null!, Request(
            tenantId, DirectorLicenseEntitlementMode.Personal, Mapping())));
    }

    [Fact]
    public void GuardsSqlFileMirrorsCutoverSchemaBlocks()
    {
        // The packaged Schema/17-guards.sql must carry the exact SQL blocks
        // the Migrator consts define; drift here would silently ship
        // different database enforcement than the cutover service expects.
        string path = LocateGuardsFile();
        string fileSql = NormalizeBlock(File.ReadAllText(path));
        Assert.Contains(NormalizeBlock(DirectorLicenseCutoverSchema.MarkerSchemaSql), fileSql);
        Assert.Contains(NormalizeBlock(DirectorLicenseCutoverSchema.LegacyWriteGuardsSql), fileSql);
        Assert.Contains("pg_advisory_xact_lock(134546, 3021)", fileSql);
    }

    private static string LocateGuardsFile([CallerFilePath] string callerFilePath = "")
    {
        string relative = Path.Combine(
            "dotnet", "src", "Pencil2.Server", "DirectorLicensing", "Schema", "17-guards.sql");
        foreach (string start in new[]
        {
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        })
        {
            if (string.IsNullOrEmpty(start))
            {
                continue;
            }

            var directory = new DirectoryInfo(start);
            for (int depth = 0; depth < 10 && directory is not null; depth++)
            {
                string candidate = Path.Combine(directory.FullName, relative);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            $"Could not locate {relative} above the test output directory; the guards mirror test requires the repository layout.");
    }

    private static string NormalizeBlock(string sql) =>
        string.Join(" ", sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    [Fact]
    public void EntitlementModeStorageRoundTripsCaseSensitively()
    {
        foreach (DirectorLicenseEntitlementMode mode in Enum.GetValues<DirectorLicenseEntitlementMode>())
        {
            string stored = DirectorLicenseEntitlementModes.ToStorage(mode);
            Assert.True(DirectorLicenseEntitlementModes.TryParseStorage(stored, out DirectorLicenseEntitlementMode parsed));
            Assert.Equal(mode, parsed);
        }

        Assert.False(DirectorLicenseEntitlementModes.TryParseStorage("personal", out _));
        Assert.False(DirectorLicenseEntitlementModes.TryParseStorage("PERSONAL", out _));
        Assert.False(DirectorLicenseEntitlementModes.TryParseStorage(null, out _));
        Assert.False(DirectorLicenseEntitlementModes.TryParseStorage(string.Empty, out _));
    }

    private static DirectorLicenseCutoverMapping Mapping() =>
        new(Guid.NewGuid(), LocalUserId: 42);

    private static DirectorLicenseDiscoveryReport Report(
        params DirectorLicenseDiscoveryInstitution[] rows) =>
        new(Fingerprint, rows);

    private static DirectorLicenseDiscoveryInstitution ReadyRow(Guid tenantId) =>
        new(
            TenantId: tenantId,
            TenantStatus: "Active",
            MatchState: DirectorLicenseMatchState.ReadySingleDirector,
            DirectorCount: 1,
            DisabledDirectorCount: 0,
            BalanceSource: DirectorLicenseBalanceSource.InstitutionalSubscription,
            PeriodStartUtc: Start,
            PeriodEndUtc: End,
            Conflicts: [],
            Notes: [],
            Destination: DirectorLicenseTreatmentDestination.LinkDirectorAndPreserveBalance);

    private static DirectorLicenseCutoverRequest Request(
        Guid tenantId,
        DirectorLicenseEntitlementMode target,
        DirectorLicenseCutoverMapping? mapping,
        string? fingerprint = null,
        Guid? operationId = null) =>
        new(
            OperationId: operationId ?? Guid.NewGuid(),
            TenantId: tenantId,
            ExpectedSnapshotFingerprint: fingerprint ?? Fingerprint,
            Mapping: mapping,
            TargetMode: target,
            Actor: "synthetic-owner",
            Reason: "synthetic-cutover-fixture");
}
