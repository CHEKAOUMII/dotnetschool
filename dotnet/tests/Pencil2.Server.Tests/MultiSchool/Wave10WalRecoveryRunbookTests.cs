using System.Diagnostics;
using System.Runtime.CompilerServices;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 path 7: static + guard-invocation contract for the protected
/// PITR runbook (<c>deploy/postgresql/scripts/pitr-restore.ps1</c>),
/// the Arabic runbook (<c>deploy/postgresql/recovery-runbook.ar.md</c>),
/// and the extended physical WAL experiment
/// (<see cref="Wave9WalRecoveryExperimentTests"/>).
/// <para>
/// The invocation cases run the script itself with argument combinations
/// that must be refused BEFORE any PostgreSQL tool runs (default no-op,
/// missing typed confirmation, non-loopback host, lab root outside the
/// controlled operations root) and assert the lab directory was never
/// created. They need pwsh/powershell on PATH; absence fails explicitly
/// (lab-host requirement, same conscious-exclusion pattern as the
/// age/PG-tool labs — CI wiring is the coordinator's, see the agent
/// report). The pure phase-comparison cases record arithmetic deltas
/// against the PROPOSED D03 values only; acceptance is false by
/// construction and no D03 judgement is made. Synthetic text only; no
/// environment secret is read or printed.
/// </para>
/// </summary>
public sealed class Wave10WalRecoveryRunbookTests
{
    private const string SyntheticConfirmation = "SYNTHETIC-LAB-ONLY-CONFIRMED";

    // ------------------------------------------------------------ guards

    [Fact]
    public async Task DefaultModePerformsNoOperationAndCreatesNothing()
    {
        string lab = Path.Combine(Path.GetTempPath(), "pencil2-w10-guard-" + Guid.NewGuid().ToString("N"));
        (int exit, string output) = await RunPitrScriptAsync(["-LabRoot", lab]);

        Assert.Equal(2, exit);
        Assert.Contains("No operation performed", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(lab));
    }

    [Fact]
    public async Task MutatingModeWithoutConfirmationIsRefusedBeforeCreatingLab()
    {
        string lab = Path.Combine(Path.GetTempPath(), "pencil2-w10-guard-" + Guid.NewGuid().ToString("N"));
        (int exit, string output) = await RunPitrScriptAsync(
            ["-Mode", "InitSource", "-LabRoot", lab, "-SourcePort", "55463"]);

        Assert.Equal(2, exit);
        Assert.Contains("ConfirmSyntheticLab", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(lab));
    }

    [Fact]
    public async Task NonLoopbackHostIsRefusedInLabContext()
    {
        string lab = Path.Combine(Path.GetTempPath(), "pencil2-w10-guard-" + Guid.NewGuid().ToString("N"));
        (int exit, string output) = await RunPitrScriptAsync(
            ["-Mode", "None", "-LabHost", "203.0.113.7", "-LabRoot", lab]);

        Assert.Equal(2, exit);
        Assert.Contains("Non-loopback host refused", output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(lab));
    }

    [Fact]
    public async Task LabRootOutsideOperationsRootIsRefused()
    {
        string outside = Path.Combine(RepoRoot(), "pencil2-w10-outside-" + Guid.NewGuid().ToString("N"));
        try
        {
            (int exit, string output) = await RunPitrScriptAsync(
                ["-Mode", "InitSource", "-ConfirmSyntheticLab", SyntheticConfirmation,
                 "-LabRoot", outside, "-SourcePort", "55464"]);

            Assert.Equal(2, exit);
            Assert.Contains("controlled operations root", output, StringComparison.Ordinal);
            Assert.False(Directory.Exists(outside));
        }
        finally
        {
            if (Directory.Exists(outside))
            {
                Directory.Delete(outside, recursive: true);
            }
        }
    }

    // ------------------------------------------------------- script pins

    [Fact]
    public void PitrScriptDefaultsToNoneAndRequiresExplicitConfirmations()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/pitr-restore.ps1");

        Assert.Contains("[string]$Mode = 'None'", script, StringComparison.Ordinal);
        Assert.Contains("SYNTHETIC-LAB-ONLY-CONFIRMED", script, StringComparison.Ordinal);
        Assert.Contains("DELETE-OWN-LAB-CONFIRMED", script, StringComparison.Ordinal);
        Assert.Contains("-ConfirmSyntheticLab", script, StringComparison.Ordinal);
        Assert.Contains("-ConfirmDestructiveCleanup", script, StringComparison.Ordinal);
        Assert.Contains("Refused: mutating lab modes require explicit confirmation", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PitrScriptEnforcesLoopbackOpsRootVerifyBackupAndClusterIdentity()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/pitr-restore.ps1");

        Assert.Contains("Non-loopback host refused", script, StringComparison.Ordinal);
        Assert.Contains("Assert-UnderOpsRoot", script, StringComparison.Ordinal);
        Assert.Contains("controlled operations root", script, StringComparison.Ordinal);
        Assert.Contains("pg_verifybackup.exe", script, StringComparison.Ordinal);
        Assert.Contains("Invoke-VerifiedBackup", script, StringComparison.Ordinal);
        Assert.Contains("pg_control_system", script, StringComparison.Ordinal);
        Assert.Contains("cluster-identity-mismatch", script, StringComparison.Ordinal);
        Assert.Contains("restoreUntilReadyMs", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PitrScriptStopsAndDeletesOnlyOwnedClustersAfterPidVerification()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/pitr-restore.ps1");

        Assert.Contains("postmaster.pid data directory does not match", script, StringComparison.Ordinal);
        Assert.Contains("Refusing to delete", script, StringComparison.Ordinal);
        Assert.Contains("ownership check failed", script, StringComparison.Ordinal);
        Assert.Contains("$script:MarkerFileName", script, StringComparison.Ordinal);
    }

    [Fact]
    public void PitrScriptNeverClaimsOperationalAcceptanceOrProductionTargets()
    {
        string script = ReadRepoFile("deploy/postgresql/scripts/pitr-restore.ps1");

        Assert.Contains("simulationOnly", script, StringComparison.Ordinal);
        Assert.Contains("acceptedForOperations = $false", script, StringComparison.Ordinal);
        Assert.DoesNotContain("acceptedForOperations = $true", script, StringComparison.OrdinalIgnoreCase);
        foreach (string forbidden in new[] { "appsettings", "ServerPilot.Enabled", "nibras.flashhub.net" })
        {
            Assert.DoesNotContain(forbidden, script, StringComparison.OrdinalIgnoreCase);
        }
    }

    // --------------------------------------------------------- runbook

    [Fact]
    public void RunbookDocumentsMoroccoStorageRotationExtractionSessionInvalidationAndD03Gaps()
    {
        string runbook = ReadRepoFile("deploy/postgresql/recovery-runbook.ar.md");

        Assert.Contains("داخل المغرب", runbook, StringComparison.Ordinal);
        Assert.Contains("التدوير", runbook, StringComparison.Ordinal);
        Assert.Contains("مدرسة واحدة", runbook, StringComparison.Ordinal);
        Assert.Contains("إبطال الجلسات", runbook, StringComparison.Ordinal);
        Assert.Contains("D03", runbook, StringComparison.Ordinal);
        Assert.Contains("غير معتمدة", runbook, StringComparison.Ordinal);
        Assert.Contains("15 دقيقة", runbook, StringComparison.Ordinal);
        Assert.Contains("30 دقيقة", runbook, StringComparison.Ordinal);
        Assert.Contains("ساعتين", runbook, StringComparison.Ordinal);
        Assert.Contains("pg_verifybackup", runbook, StringComparison.Ordinal);
        Assert.Contains("AccessGeneration", runbook, StringComparison.Ordinal);
        Assert.Contains("401", runbook, StringComparison.Ordinal);
        Assert.Contains("simulationOnly=true", runbook, StringComparison.Ordinal);
        Assert.Contains("acceptedForOperations=false", runbook, StringComparison.Ordinal);
    }

    [Fact]
    public void Wave9ExperimentRecordsPhaseDurationsAndFileManifestProof()
    {
        string experiment = ReadRepoFile(
            "dotnet/tests/Pencil2.Server.Tests/MultiSchool/Wave9WalRecoveryExperimentTests.cs");

        Assert.Contains("restoreUntilReadyMs", experiment, StringComparison.Ordinal);
        Assert.Contains("pgVerifyBackupMs", experiment, StringComparison.Ordinal);
        Assert.Contains("invalidateMs", experiment, StringComparison.Ordinal);
        Assert.Contains("filesVerifyMs", experiment, StringComparison.Ordinal);
        Assert.Contains("ComputeTreeManifest", experiment, StringComparison.Ordinal);
        Assert.Contains("registry-before.txt", experiment, StringComparison.Ordinal);
        Assert.Contains("evidence-before.bin", experiment, StringComparison.Ordinal);
        Assert.Contains("HttpStatusCode.Unauthorized", experiment, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_WAVE10_WORK_DIR", experiment, StringComparison.Ordinal);
    }

    [Fact]
    public void Wave9DriverSetsWave10AliasesAndPreservesWave9DefaultLabPrefix()
    {
        string driver = ReadRepoFile(
            ".scratch/multi-school/wave-9/recovery-experiment/run-wal-recovery-experiment.ps1");

        Assert.Contains("PENCIL2_WAVE10_WORK_DIR", driver, StringComparison.Ordinal);
        Assert.Contains("PENCIL2_WAVE10_ARCHIVE_DIR", driver, StringComparison.Ordinal);
        Assert.Contains("$LabPrefix", driver, StringComparison.Ordinal);
        Assert.Contains("'pencil2-wave9-wal-lab-'", driver, StringComparison.Ordinal);
    }

    // ------------------------------------------- pure phase comparison

    private sealed record PhaseComparison(
        bool WithinProposedTargets,
        bool AcceptedForOperations,
        double? RpoDeltaMinutes,
        double? RtoDeltaMinutes,
        long RestoreTotalMs,
        IReadOnlyList<string> RejectionReasons);

    // Deltas are arithmetic against the PROPOSED D03 values only
    // (RPO 15 min each target; school RTO 120 min; registry RTO 30 min).
    // The base-backup phase precedes any fault and has no proposed
    // target, so it is excluded from the restore total. Acceptance is
    // false by construction: a delta is a measurement, never a judgement.
    private static PhaseComparison ComparePhases(
        string targetKind, long rpoSeconds, long backupMs,
        long restoreUntilReadyMs, long verifyMs, long invalidateMs, long filesVerifyMs)
    {
        _ = backupMs;
        var reasons = new List<string>();
        int? rtoLimitMinutes = targetKind switch
        {
            "SchoolB" or "School" => 120,
            "Registry" => 30,
            _ => null,
        };
        if (rtoLimitMinutes is null)
        {
            reasons.Add("unknown-target-kind");
        }

        long restoreTotalMs = restoreUntilReadyMs + verifyMs + invalidateMs + filesVerifyMs;
        double? rtoDeltaMinutes = rtoLimitMinutes is null
            ? null
            : rtoLimitMinutes.Value - (restoreTotalMs / 60000.0);
        double rpoDeltaMinutes = 15.0 - (rpoSeconds / 60.0);
        bool within = reasons.Count == 0
            && rpoSeconds >= 0 && rpoSeconds <= 15 * 60
            && rtoDeltaMinutes is not null && rtoDeltaMinutes.Value >= 0;
        if (rpoSeconds < 0) { reasons.Add("measurement-negative-rpo"); }
        if (rpoSeconds > 15 * 60) { reasons.Add("rpo-exceeds-proposed-target"); }
        if (rtoDeltaMinutes is not null && rtoDeltaMinutes.Value < 0) { reasons.Add("rto-exceeds-proposed-target"); }

        return new PhaseComparison(
            WithinProposedTargets: within,
            AcceptedForOperations: false,
            RpoDeltaMinutes: rpoDeltaMinutes,
            RtoDeltaMinutes: rtoDeltaMinutes,
            RestoreTotalMs: restoreTotalMs,
            RejectionReasons: reasons);
    }

    [Theory]
    [InlineData("SchoolB", 120)]
    [InlineData("Registry", 30)]
    public void MeasuredPhasesWithinProposedValuesAreRecordedAsDeltasWithoutJudgement(string targetKind, int proposedRtoMinutes)
    {
        PhaseComparison result = ComparePhases(
            targetKind, rpoSeconds: 42, backupMs: 28_805,
            restoreUntilReadyMs: 6_106, verifyMs: 1_200, invalidateMs: 800, filesVerifyMs: 300);

        Assert.True(result.WithinProposedTargets);
        Assert.False(result.AcceptedForOperations);
        Assert.Equal(8_406, result.RestoreTotalMs);
        Assert.True(result.RtoDeltaMinutes > proposedRtoMinutes - 1);
        Assert.True(result.RtoDeltaMinutes < proposedRtoMinutes);
        Assert.True(result.RpoDeltaMinutes > 14);
        Assert.True(result.RpoDeltaMinutes < 15);
        Assert.Empty(result.RejectionReasons);
    }

    [Fact]
    public void BackupPhaseIsExcludedFromRestoreTotalAndUnknownKindIsRejected()
    {
        PhaseComparison hugeBackup = ComparePhases(
            "SchoolB", rpoSeconds: 42, backupMs: 999_999_999,
            restoreUntilReadyMs: 6_106, verifyMs: 1_200, invalidateMs: 800, filesVerifyMs: 300);
        Assert.True(hugeBackup.WithinProposedTargets);
        Assert.Equal(8_406, hugeBackup.RestoreTotalMs);

        PhaseComparison unknown = ComparePhases(
            "Unknown", rpoSeconds: 42, backupMs: 1,
            restoreUntilReadyMs: 1, verifyMs: 1, invalidateMs: 1, filesVerifyMs: 1);
        Assert.False(unknown.WithinProposedTargets);
        Assert.False(unknown.AcceptedForOperations);
        Assert.Null(unknown.RtoDeltaMinutes);
        Assert.Contains("unknown-target-kind", unknown.RejectionReasons);
    }

    // ------------------------------------------------------------ helpers

    private static async Task<(int ExitCode, string Output)> RunPitrScriptAsync(string[] arguments)
    {
        string? pwsh = ResolveShell();
        if (pwsh is null)
        {
            Assert.Fail(
                "pwsh/powershell is required for the wave-10 runbook guard tests: "
                + "install PowerShell 7 on the lab host (explicit lab requirement, never a silent pass).");
            throw new InvalidOperationException("pwsh missing.");
        }

        string scriptPath = Path.Combine(
            RepoRoot(), "deploy", "postgresql", "scripts", "pitr-restore.ps1");
        var info = new ProcessStartInfo(pwsh)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-File");
        info.ArgumentList.Add(scriptPath);
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("shell did not start.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + await stderr);
    }

    private static string? ResolveShell()
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        foreach (string tool in new[] { "pwsh", "powershell" })
        {
            string[] candidates = OperatingSystem.IsWindows() ? [tool + ".exe", tool] : [tool];
            foreach (string directory in path.Split(Path.PathSeparator))
            {
                foreach (string candidate in candidates)
                {
                    string full = Path.Combine(directory, candidate);
                    if (File.Exists(full))
                    {
                        return full;
                    }
                }
            }
        }
        return null;
    }

    private static string RepoRoot([CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? dir = new(Directory.Exists(callerFile) ? callerFile : Path.GetDirectoryName(callerFile) ?? ".");
        for (int depth = 0; depth < 12 && dir is not null; depth++)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "deploy"))
                && Directory.Exists(Path.Combine(dir.FullName, ".github")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Repo root not found by walking up from the test source.");
    }

    private static string ReadRepoFile(string relativePath, [CallerFilePath] string callerFile = "") =>
        File.ReadAllText(Path.Combine(RepoRoot(callerFile), relativePath.Replace('/', Path.DirectorySeparatorChar)));
}
