using System.Runtime.CompilerServices;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-8 track 6 (independent verifier): static contract checks for the
/// locally available recovery evidence. These tests read the operator
/// scripts; they never execute a restore and never claim physical WAL
/// replay served over HTTP. In particular they pin the known honest gap:
/// <c>pitr-restore.ps1</c> seeds probe-only databases, while HTTP-after-
/// restore over a fully migrated school schema remains a coordinator/lab
/// drill (logical <c>pg_dump</c>/<c>pg_restore</c> only, wave-7 agent-1).
/// Synthetic text only; no environment value is read or printed.
/// </summary>
public sealed class Wave8RecoveryStaticTests
{
    // ---------------------------------------------------------------- PITR

    [Fact]
    public void PitrScriptIsProbeOnlySimulationAndRejectsOperationalAcceptanceClaims()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/pitr-restore.ps1");

        Assert.Contains("pitr_probe", script, StringComparison.Ordinal);
        Assert.Contains("simulationOnly", script, StringComparison.Ordinal);
        Assert.Contains("acceptedForOperations = $false", script, StringComparison.Ordinal);
        Assert.Contains("report-claims-operational-acceptance", script, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1", script, StringComparison.Ordinal);
        // Honest gap pin: the drill never seeds real school schema tables,
        // so no claim of HTTP-served physical WAL restore can be derived
        // from it. If a future coordinator change seeds full schemas, this
        // assertion must be revisited deliberately, not silently.
        Assert.DoesNotContain("CREATE TABLE school_identity", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CREATE TABLE public.students", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EncryptedRoundtripScriptRejectsCorruptionAndStaysLoopbackOnly()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/encrypted-roundtrip.ps1");

        Assert.Contains("corrupted encrypted archive was accepted by age decryption", script, StringComparison.Ordinal);
        Assert.Contains("simulationOnly", script, StringComparison.Ordinal);
        Assert.Contains("acceptedForOperations    = $false", script, StringComparison.Ordinal);
        Assert.Contains("$script:Loopback = '127.0.0.1'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BackupScriptStreamsAgeEncryptionInsideMoroccoWithRetention()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/backup.sh");

        Assert.Contains("pg_dump -Fc", script, StringComparison.Ordinal);
        Assert.Contains("| age", script, StringComparison.Ordinal);
        Assert.Contains("af-casablanca-1", script, StringComparison.Ordinal);
        Assert.Contains("BACKUP_RETENTION_DAYS", script, StringComparison.Ordinal);
        Assert.Contains("no unencrypted dump ever touches disk", script, StringComparison.Ordinal);
    }

    [Fact]
    public void WalChainCheckerIsReadOnlyEvidenceValidation()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/check-wal-chain.ps1");

        Assert.Contains("never connects to a database", script, StringComparison.Ordinal);
        Assert.Contains("wal-chain-gap", script, StringComparison.Ordinal);
        Assert.Contains("wal-segment-corrupt", script, StringComparison.Ordinal);
    }

    // ------------------------------------------------- explicit age failure

    // The age/PG-tool requirements must stay explicit failures (never a
    // silent pass) in the lab tests; CI excludes those names consciously
    // (see dotnet.yml) instead of weakening them.
    [Fact]
    public void Batch11LabHelpersFailExplicitlyWhenAgeOrPgToolsAreMissing()
    {
        string lab = ReadRepoFile(
            "dotnet/tests/Pencil2.Server.Tests/MultiSchool/Batch11LocalCompletionTests.cs");

        Assert.Contains("age round-trip environment is required for this test: age was not found", lab, StringComparison.Ordinal);
        Assert.Contains("PostgreSQL client tools are required for this restore test", lab, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_TEST_PG_BIN", lab, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_TEST_AGE_BIN", lab, StringComparison.Ordinal);
    }

    // CI conscious-exclusion pin (review #7): the hosted PostgreSQL 19 job
    // now provisions age + the PostgreSQL 19 client and runs the logical
    // backup/restore tests (see CiRunsLogicalRecoveryTestsWithProvisionedTools).
    // Only lab-host cases stay excluded by name in the workflow: the solo
    // Batch11O06 load measurement, the physical WAL restore that needs the
    // pwsh lab driver (PENCIL2_WAVE9/10 dirs + a driver-built cluster), and
    // the Windows-pwsh runbook guard invocations (which run in the Windows
    // build-test job). Those remain mandatory on a lab host, where their
    // commit-matched TRX is the operational evidence; a rename on either
    // side fails here instead of silently changing CI.
    [Theory]
    [InlineData("Batch11O06")]
    [InlineData("HttpLoginReadWriteAfterPhysicalWalRestoreOfSchoolBWhileSchoolAUnaffected")]
    [InlineData("DefaultModePerformsNoOperationAndCreatesNothing")]
    [InlineData("MutatingModeWithoutConfirmationIsRefusedBeforeCreatingLab")]
    [InlineData("NonLoopbackHostIsRefusedInLabContext")]
    [InlineData("LabRootOutsideOperationsRootIsRefused")]
    public void CiExcludesOnlyLabHostRecoveryTestsByName(string testName)
    {
        string workflow = ReadRepoFile(".github/workflows/dotnet.yml");
        Assert.Contains($"FullyQualifiedName!~{testName}", workflow, StringComparison.Ordinal);
    }

    // Review #7: operational (backup/restore) changes are gated by executable
    // CI, not by conscious exclusions. The hosted job provisions the tools
    // and must run the logical recovery tests; verify_required_tests.py pins
    // the same names in DEFAULT_REQUIRED_TESTS so the TRX gate fails when a
    // run listed here is missing, skipped or failed.
    [Fact]
    public void CiRunsLogicalRecoveryTestsWithProvisionedTools()
    {
        string workflow = ReadRepoFile(".github/workflows/dotnet.yml");

        Assert.Contains("postgresql-client-19", workflow, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_TEST_PG_BIN=", workflow, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_TEST_AGE_BIN=", workflow, StringComparison.Ordinal);
        Assert.Contains("age --version", workflow, StringComparison.Ordinal);

        foreach (string requiredName in new[]
        {
            "AgeRoundTripRestoresNonEmptySchoolDatabaseAndPermanentFilesIntoSeparateEmptyDatabase",
            "PointInTimeRestoreInvalidatesPreRestoreSessionByAccessGenerationWhileHealthySchoolKeepsWorking",
            "RestoreMeasurementLargerSyntheticDatasetAgeRoundTripTimingRecordedWithoutAcceptance",
            "RepresentativeSchoolVolumeAgeRoundTripTimingRecordedWithoutAcceptance",
            "HttpLoginReadWriteAfterPointInTimeRestoreOfSchoolBWhileSchoolAUnaffected",
            "O04OneFailingTargetIsIsolatedAndHealthyTargetsStayRecoverable",
        })
        {
            Assert.DoesNotContain($"FullyQualifiedName!~{requiredName}", workflow, StringComparison.Ordinal);
        }
    }

    private static string ReadRepoFile(string relativePath, [CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? dir = new(Directory.Exists(callerFile) ? callerFile : Path.GetDirectoryName(callerFile) ?? ".");
        // callerFile is this source file; walk up to the repo root (the
        // directory holding both deploy/ and .github/).
        for (int depth = 0; depth < 12 && dir is not null; depth++)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate)
                && Directory.Exists(Path.Combine(dir.FullName, "deploy"))
                && Directory.Exists(Path.Combine(dir.FullName, ".github")))
            {
                return File.ReadAllText(candidate);
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException($"Repo file not found by walking up from the test source: {relativePath}");
    }
}
