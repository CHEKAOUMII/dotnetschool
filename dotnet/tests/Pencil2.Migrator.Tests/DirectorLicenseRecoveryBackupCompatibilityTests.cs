using Pencil2.Migrator.Schools.DirectorLicenses.Recovery;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Synthetic backup-compatibility evidence (contracts §9; verification
/// V19/V31): nightly backup keeps every live target in every status,
/// excludes only a generation proven operationally deleted in the
/// independent external ledger, never excludes a new generation because
/// an older one was purged, and fails discovery when the external ledger
/// is missing or untrustworthy. The static tests pin the matching
/// <c>backup.sh</c> contract and the preserved single-school default;
/// no backup is executed and no production archive is touched.
/// </summary>
public sealed class DirectorLicenseRecoveryBackupCompatibilityTests
{
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(static value => (byte)value).ToArray();

    private readonly Guid _tenantA = Guid.NewGuid();
    private readonly Guid _tenantB = Guid.NewGuid();

    [Fact]
    public void DefaultPlanningWithoutLedgerIncludesEveryRowInEveryStatus()
    {
        DirectorLicenseBackupCompatibilityResult result = DirectorLicenseBackupCompatibility.Plan(
        [
            Row(_tenantA, "p2_school_a", "Active", generation: 3),
            Row(_tenantB, "p2_school_b", "Suspended", generation: 1),
            Row(Guid.NewGuid(), "p2_school_c", "Archiving", generation: 4),
            Row(Guid.NewGuid(), "p2_school_d", "Archived", generation: 4),
            Row(Guid.NewGuid(), "p2_school_e", "Maintenance", generation: 2),
        ]);

        Assert.False(result.DiscoveryFailed);
        Assert.Equal(5, result.Targets.Count);
        Assert.All(result.Targets, plan =>
        {
            Assert.Equal(DirectorLicenseBackupTargetDisposition.Include, plan.Disposition);
            Assert.Equal(DirectorLicenseBackupCompatibility.IncludeLiveTargetReason, plan.ReasonCode);
        });
    }

    [Fact]
    public void ProvenPurgedGenerationIsExcludedButNewGenerationAndOtherTenantsAreNotV19V31()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid archive = Guid.NewGuid();
        ledger.Append(OperationallyDeleted(_tenantA, archive, generation: 4));

        Guid tenantAReloaded = _tenantA; // same institution, new generation below
        Guid unrelatedTenant = Guid.NewGuid();
        DirectorLicenseBackupCompatibilityResult result = DirectorLicenseBackupCompatibility.Plan(
        [
            Row(_tenantB, "p2_school_b", "Active", generation: 4),
            Row(unrelatedTenant, "p2_school_new", "Active", generation: 1),
        ],
        ledger.Entries,
        Key);
        // Another tenant at the same generation number is not excluded by
        // tenant A's purge proof.
        AssertDispositions(
            result,
            (_tenantB, DirectorLicenseBackupTargetDisposition.Include),
            (unrelatedTenant, DirectorLicenseBackupTargetDisposition.Include));

        DirectorLicenseBackupCompatibilityResult purgedRow = DirectorLicenseBackupCompatibility.Plan(
        [
            Row(tenantAReloaded, "p2_school_a", "Archived", generation: 4, archiveGeneration: 4, archiveStatus: "OperationallyDeleted"),
            Row(_tenantB, "p2_school_b", "Active", generation: 4),
        ],
        ledger.Entries,
        Key);
        Assert.False(purgedRow.DiscoveryFailed, string.Join(",", purgedRow.Blockers));
        AssertDispositions(
            purgedRow,
            (_tenantA, DirectorLicenseBackupTargetDisposition.ExcludeProvenPurgedGeneration),
            (_tenantB, DirectorLicenseBackupTargetDisposition.Include));
        Assert.Contains(purgedRow.Targets, plan =>
            plan.Row.TenantId == _tenantA
            && plan.ReasonCode == DirectorLicenseBackupCompatibility.ExcludeProvenPurgedReason);

        // Same institution after a fresh generation: the old purge proof
        // is generation-specific and must not exclude the live target.
        DirectorLicenseBackupCompatibilityResult newGeneration = DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Active", generation: 5, archiveGeneration: 5, archiveStatus: "Restored")],
            ledger.Entries,
            Key);
        AssertThatSingleIncluded(newGeneration);
        AssertThatSingleIncluded(DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Active", generation: 4, archiveGeneration: 4, archiveStatus: "OperationallyDeleted")], ledger.Entries, Key));
    }

    [Fact]
    public void SeparatedAccessGenerationAndArchiveGenerationBindExplicitlyToInstitutionAndArchiveState()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        Guid archive = Guid.NewGuid();
        ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            EventId: Guid.NewGuid(),
            Kind: DirectorLicenseExternalEventKind.OperationallyDeleted,
            TenantId: _tenantA,
            Generation: 1,
            ArchiveId: archive,
            OccurredAtUtc: Cutoff.AddDays(91),
            CutoffAtUtc: Cutoff,
            PurgeAtUtc: Cutoff.AddDays(90),
            ArchiveGeneration: 1,
            AccessGeneration: 3));

        // Real-world case: access_generation=3 while archive_generation=1.
        DirectorLicenseBackupCompatibilityResult matched = DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 3, archiveGeneration: 1, archiveStatus: "OperationallyDeleted")],
            ledger.Entries,
            Key);
        AssertDispositions(matched, (_tenantA, DirectorLicenseBackupTargetDisposition.ExcludeProvenPurgedGeneration));

        // Different archive_generation (2) must NOT be excluded even if access_generation=3.
        AssertThatSingleIncluded(DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 3, archiveGeneration: 2, archiveStatus: "Sealed")],
            ledger.Entries,
            Key));

        // Different access_generation (4) must NOT be excluded.
        AssertThatSingleIncluded(DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 4, archiveGeneration: 1, archiveStatus: "OperationallyDeleted")],
            ledger.Entries,
            Key));

        // Missing archive_generation / non-purged archive status must NOT be excluded.
        AssertThatSingleIncluded(DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 3)],
            ledger.Entries,
            Key));
    }

    [Fact]
    public void PurgeDecisionAloneDoesNotExcludeBackupV31()
    {
        // Deadline passed and purge decided, but removal is not proven:
        // backup still includes the target (no false "deleted" claim).
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            EventId: Guid.NewGuid(),
            Kind: DirectorLicenseExternalEventKind.PurgeDecision,
            TenantId: _tenantA,
            Generation: 4,
            ArchiveId: Guid.NewGuid(),
            OccurredAtUtc: Cutoff.AddDays(90),
            CutoffAtUtc: Cutoff,
            PurgeAtUtc: Cutoff.AddDays(90)));

        DirectorLicenseBackupCompatibilityResult result = DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 4, archiveGeneration: 4, archiveStatus: "PurgePending")],
            ledger.Entries,
            Key);

        Assert.False(result.DiscoveryFailed, string.Join(",", result.Blockers));
        AssertThatSingleIncluded(result);
    }

    [Fact]
    public void BackupExpiryVerifiedAlsoExcludesOnlyThatGeneration()
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        ledger.Append(new DirectorLicenseExternalLedgerAppendRequest(
            EventId: Guid.NewGuid(),
            Kind: DirectorLicenseExternalEventKind.BackupExpiryVerified,
            TenantId: _tenantA,
            Generation: 2,
            ArchiveId: Guid.NewGuid(),
            OccurredAtUtc: Cutoff.AddDays(120),
            CutoffAtUtc: Cutoff,
            PurgeAtUtc: Cutoff.AddDays(90)));

        DirectorLicenseBackupCompatibilityResult result = DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 2, archiveGeneration: 2, archiveStatus: "BackupExpiryVerified")],
            ledger.Entries,
            Key);

        Assert.Single(result.Targets);
        Assert.Equal(
            DirectorLicenseBackupTargetDisposition.ExcludeProvenPurgedGeneration,
            result.Targets[0].Disposition);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("gapped")]
    [InlineData("tampered")]
    public void UntrustworthyLedgerFailsDiscoveryInsteadOfGuessingSkips(string defect)
    {
        var ledger = new DirectorLicenseExternalLedger(Key);
        DirectorLicenseExternalLedgerEntry first = ledger.Append(OperationallyDeleted(
            _tenantA, Guid.NewGuid(), generation: 4));
        DirectorLicenseExternalLedgerEntry second = ledger.Append(OperationallyDeleted(
            _tenantB, Guid.NewGuid(), generation: 1));

        IReadOnlyList<DirectorLicenseExternalLedgerEntry>? entries = defect switch
        {
            "unavailable" => null,
            "gapped" => [second],
            _ => [first with { Generation = 99 }, second],
        };

        DirectorLicenseBackupCompatibilityResult result = DirectorLicenseBackupCompatibility.Plan(
            [Row(_tenantA, "p2_school_a", "Archived", generation: 4)],
            entries,
            Key);

        Assert.True(result.DiscoveryFailed);
        Assert.Empty(result.Targets);
        Assert.NotEmpty(result.Blockers);
    }

    [Fact]
    public void BackupScriptImplementsGenerationSpecificExclusionAndPreservesDefaultDiscovery()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/backup.sh");

        // Opt-in external ledger, preserved caller-export pattern, and a
        // fail-closed readability/sequence check before any discovery.
        Assert.Contains("PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE", script);
        Assert.Contains("CALLER_PENCIL2_EXTERNAL_REVOCATION_LEDGER_FILE", script);
        Assert.Contains("validate_external_ledger", script);
        Assert.Contains("openssl dgst -sha256 -verify", script);
        Assert.Contains("PENCIL2_LEDGER_PUBLIC_KEY_FILE", script);
        Assert.Contains("external revocation ledger sequence gap", script);
        Assert.Contains("OperationallyDeleted", script);
        Assert.Contains("BackupExpiryVerified", script);
        Assert.Contains("exclude-proven-purged-generation", script);

        // Generation-specific proof is consulted before a school target
        // from the registry branch is added, and the registry query in
        // ledger mode selects both access_generation and latest archive_generation/status.
        Assert.Contains("external_generation_proven_purged", script);
        Assert.Contains("t.access_generation", script);
        Assert.Contains("director.archives", script);
        Assert.Contains("command -v openssl", script);
        Assert.Contains("previousFingerprint", script);
        int proofCheck = script.IndexOf(
            "external_generation_proven_purged \"$tenant\" \"$archive_generation\" \"$access_generation\"", StringComparison.Ordinal);
        int registryBranch = script.IndexOf("FROM registry.tenants AS t", StringComparison.Ordinal);
        Assert.True(registryBranch >= 0 && proofCheck > registryBranch,
            "The proven-purge check must run inside registry discovery before add_target for that row.");

        // Preserved single-school/default behaviour: explicit database
        // list and POSTGRES_DB-only fallbacks remain, untouched.
        Assert.Contains("PENCIL2_BACKUP_DATABASES", script);
        Assert.Contains("add_target database \"${POSTGRES_DB}\"", script);
        Assert.Contains("FROM registry.tenants", script);
        Assert.Contains("ORDER BY t.tenant_id", script);
        Assert.DoesNotContain("WHERE t.status =", script);
        Assert.DoesNotContain("status IN ('Active'", script);

        // No secret value may be printed by the new ledger handling.
        string[] lines = script.Split('\n');
        Assert.DoesNotContain(lines, line =>
            (line.Contains("echo", StringComparison.Ordinal)
                || line.Contains("printf", StringComparison.Ordinal))
            && (line.Contains("POSTGRES_PASSWORD", StringComparison.Ordinal)
                || line.Contains("AGE_RECIPIENT", StringComparison.Ordinal)));
    }

    private static void AssertThatSingleIncluded(DirectorLicenseBackupCompatibilityResult result)
    {
        Assert.False(result.DiscoveryFailed, string.Join(",", result.Blockers));
        DirectorLicenseBackupTargetPlan plan = Assert.Single(result.Targets);
        Assert.Equal(DirectorLicenseBackupTargetDisposition.Include, plan.Disposition);
    }

    private static void AssertDispositions(
        DirectorLicenseBackupCompatibilityResult result,
        params (Guid TenantId, DirectorLicenseBackupTargetDisposition Disposition)[] expected)
    {
        Assert.False(result.DiscoveryFailed, string.Join(",", result.Blockers));
        Assert.Equal(expected.Length, result.Targets.Count);
        foreach ((Guid tenantId, DirectorLicenseBackupTargetDisposition disposition) in expected)
        {
            DirectorLicenseBackupTargetPlan plan =
                Assert.Single(result.Targets, candidate => candidate.Row.TenantId == tenantId);
            Assert.Equal(disposition, plan.Disposition);
        }
    }

    private static DirectorLicenseBackupTenantRow Row(
        Guid tenantId,
        string database,
        string status,
        long generation,
        long? archiveGeneration = null,
        string? archiveStatus = null) => new(tenantId, database, status, generation, archiveGeneration, archiveStatus);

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

    private static string ReadRepoFile(
        string relativePath,
        [System.Runtime.CompilerServices.CallerFilePath] string callerPath = "")
    {
        foreach (string start in new[]
        {
            Path.GetDirectoryName(callerPath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        })
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            DirectoryInfo? dir = new(start);
            for (int depth = 0; depth < 12 && dir is not null; depth++)
            {
                string candidate = Path.Combine(dir.FullName, relativePath);
                if (File.Exists(candidate)
                    && Directory.Exists(Path.Combine(dir.FullName, "deploy"))
                    && Directory.Exists(Path.Combine(dir.FullName, "dotnet")))
                {
                    return File.ReadAllText(candidate);
                }

                dir = dir.Parent;
            }
        }

        throw new FileNotFoundException($"Repo file not found by walking up from the test output: {relativePath}");
    }
}
