// Genuine child-process termination around the real import pipeline. The hidden
// probe commits its Started row, writes a marker, and calls Environment.Exit so
// the parent can reopen the encrypted file and inspect the durable state that
// survived the process boundary.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

[Collection(ImportBatchCrashCollectionDefinition.Name)]
public sealed class ImportBatchCrashTests
{
    private const int CrashExitCode = 17;
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";

    [Fact]
    public async Task ChildTerminationBeforeStartedCommitLeavesNoAttemptOrAcademicWrites()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();

        ProbeResult probe = await RunProbeAsync(database, "before-started-commit");
        Assert.Equal(CrashExitCode, probe.ExitCode);
        ProbeMarker marker = ProbeMarker.Parse(probe.Marker);
        Assert.Equal("before-started-commit", marker.Scenario);
        Assert.Equal("started-written", marker.Detail);

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.ImportBatches.CountAsync());
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());
    }

    [Theory]
    [InlineData("after-started", "started")]
    [InlineData("before-data-commit", "status-written")]
    public async Task ChildTerminationBeforeDataCommitLeavesOnlyTheStartedAttempt(string scenario, string detail)
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();

        ProbeResult probe = await RunProbeAsync(database, scenario);
        Assert.Equal(CrashExitCode, probe.ExitCode);

        ProbeMarker marker = ProbeMarker.Parse(probe.Marker);
        Assert.Equal(scenario, marker.Scenario);
        Assert.Equal(detail, marker.Detail);
        Assert.True(marker.BatchId > 0);

        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == marker.BatchId);
        Assert.Equal(ImportBatchStatus.Started, batch.Status);
        Assert.Null(batch.FinishedAtUtc);
        Assert.Equal(0, batch.CommittedCount);
        Assert.Null(batch.CountUnit);
        Assert.Null(batch.ErrorCode);
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());
    }

    [Fact]
    public async Task ChildTerminationAfterOuterCommitLeavesTheCompleteSuccessState()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();

        ProbeResult probe = await RunProbeAsync(database, "after-data-commit");
        Assert.Equal(CrashExitCode, probe.ExitCode);

        ProbeMarker marker = ProbeMarker.Parse(probe.Marker);
        Assert.Equal("after-data-commit", marker.Scenario);
        Assert.Equal("committed", marker.Detail);
        Assert.True(marker.BatchId > 0);

        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == marker.BatchId);
        Assert.Equal(ImportBatchStatus.Succeeded, batch.Status);
        Assert.NotNull(batch.FinishedAtUtc);
        Assert.Equal(1, batch.CommittedCount);
        Assert.Equal(0, batch.SkippedCount);
        Assert.Equal(0, batch.RejectedCount);
        Assert.Equal("student", batch.CountUnit);
        Assert.Null(batch.GradeBatchId);
        Assert.Null(batch.ErrorCode);

        Student student = await verify.Students.SingleAsync();
        Assert.Equal("CRASH-PROBE", student.Code);
        Assert.Equal(Year, student.SchoolYear);
        Assert.Equal(Cycle, student.CycleCode);

        List<AuditLogEntry> imported = await verify.AuditLog
            .AsNoTracking()
            .Where(row => row.Action == AuditAction.Imported)
            .ToListAsync();
        AuditLogEntry audit = Assert.Single(imported);
        Assert.Equal("ImportRun", audit.EntityType);
        Assert.Equal("MassarStudents", audit.EntityId);

        using JsonDocument json = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(marker.BatchId, json.RootElement.GetProperty("importBatchId").GetInt64());
        Assert.Equal(1, json.RootElement.GetProperty("committedRows").GetInt32());
    }

    private static async Task<ProbeResult> RunProbeAsync(
        ImportBatchTestDatabase database,
        string scenario)
    {
        string markerPath = Path.Combine(database.DirectoryPath, $"probe-{scenario}.marker");
        using var process = StartProbe(database, scenario, markerPath);
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();

        await WaitForProbeExitAsync(process, scenario);

        string output = await standardOutput;
        string error = await standardError;
        string marker = await ReadMarkerAsync(markerPath, scenario, output, error);
        return new ProbeResult(process.ExitCode, marker);
    }

    private static Process StartProbe(
        ImportBatchTestDatabase database,
        string scenario,
        string markerPath)
    {
        string probePath = Path.Combine(
            AppContext.BaseDirectory, "ImportBatchCrashProbe", "ImportBatchCrashProbe.exe");
        Assert.True(
            File.Exists(probePath),
            $"The hidden crash probe was not copied to '{probePath}'. Build the test project first.");

        var startInfo = new ProcessStartInfo(probePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = database.DirectoryPath,
        };
        startInfo.ArgumentList.Add("--db");
        startInfo.ArgumentList.Add(database.DbPath);
        startInfo.ArgumentList.Add("--key");
        startInfo.ArgumentList.Add(Convert.ToBase64String(database.Key));
        startInfo.ArgumentList.Add("--scenario");
        startInfo.ArgumentList.Add(scenario);
        startInfo.ArgumentList.Add("--marker");
        startInfo.ArgumentList.Add(markerPath);

        var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("The hidden crash probe could not be started.");
        }

        return process;
    }

    private static async Task WaitForProbeExitAsync(Process process, string scenario)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(cleanup.Token);
            }
            catch (InvalidOperationException)
            {
                // The process exited between the timeout and the kill.
            }
            catch (OperationCanceledException)
            {
                // Preserve the probe timeout if process cleanup also times out.
            }

            throw new TimeoutException(
                $"The crash probe '{scenario}' did not exit within 30 seconds.");
        }
    }

    private static async Task<string> ReadMarkerAsync(
        string markerPath,
        string scenario,
        string output,
        string error)
    {
        Assert.True(
            File.Exists(markerPath),
            $"The crash probe '{scenario}' did not write its marker. stdout: {output} stderr: {error}");
        return await File.ReadAllTextAsync(markerPath);
    }

    private sealed record ProbeResult(int ExitCode, string Marker);

    private sealed record ProbeMarker(string Scenario, long BatchId, string Detail)
    {
        public static ProbeMarker Parse(string text)
        {
            string[] parts = text.Trim().Split('|');
            Assert.Equal(3, parts.Length);
            return new ProbeMarker(
                parts[0],
                long.Parse(parts[1], CultureInfo.InvariantCulture),
                parts[2]);
        }
    }
}

// SQLCipher key derivation in the rest of the suite can starve a new process.
// Keep the bounded crash probe independent of those parallel database fixtures.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ImportBatchCrashCollectionDefinition
{
    public const string Name = "Import batch process termination";
}
