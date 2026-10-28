// Task 8: EF bulk writes bypass both soft delete and the audit interceptor.
// Infrastructure must use tracked changes instead; an EF ExecuteDelete/ExecuteUpdate
// is only allowed when this list records the file and a D-HP decision for it.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class BulkWriteAllowlistTests
{
    /// <summary>
    /// Relative to the solution directory (`dotnet/`). Each entry permits up to
    /// <see cref="BulkWriteAllowance.MaxCalls"/> matches in that file and names the
    /// decision that justifies them.
    /// </summary>
    private static readonly Dictionary<string, BulkWriteAllowance> Allowlist = new(StringComparer.OrdinalIgnoreCase)
    {
    };

    /// <summary>
    /// Raw SQL also bypasses tracked soft-delete/audit. Every call needs a D-RF
    /// decision; the table identifier may be interpolated, so the scan treats all
    /// raw SQL as suspect rather than trying to resolve the target textually.
    /// </summary>
    private static readonly Dictionary<string, BulkWriteAllowance> RawSqlAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.Infrastructure/Importer/LookupResolve/UnresolvedReferenceStore.cs"] =
            new(
                3,
                "D-RF14: unresolved_reference is not an IAudited entity; its status-preserving upsert, "
                    + "withdraw and review transitions stay set-based inside the leased unit."),
        ["src/Pencil2.Infrastructure/Importer/LookupResolve/EfUnresolvedEntityWriter.cs"] =
            new(
                1,
                "D-RF14: the raw fallback only runs for bound tables with no EF mapping (and therefore no "
                    + "IAudited entity); EF-mapped tables go through the tracked, audited path."),
        ["src/Pencil2.Infrastructure/Audit/AuditRetentionService.cs"] =
            new(
                1,
                "D-RF9: the retention purge is the one allowlisted audit_log bulk delete; it runs chunked "
                    + "in one transaction and records itself as a single Purged audit row."),
        ["src/Pencil2.Infrastructure/Importer/ElectronDbImporter.cs"] =
            new(
                1,
                "D-RF32 (absence D2): BackfillAbsenceDaysSql backfills legacy dated absences into absence_days after import (best-effort, idempotent)."),
    };

    private static readonly Regex BulkWrite = new(
        @"\.\s*Execute(?:Delete|Update)(?:Async)?\s*(?:<[^>]+>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RawSql = new(
        @"\.\s*ExecuteSql(?:Raw|Interpolated)?(?:Async)?\s*(?:<[^>]+>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void InfrastructureHasNoUnapprovedBulkDeleteOrUpdateCalls()
    {
        string solutionRoot = FindSolutionRoot();
        string sourceRoot = Path.Combine(solutionRoot, "src", "Pencil2.Infrastructure");
        var offenders = new List<string>();

        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relativeToSource = Path.GetRelativePath(sourceRoot, file);
            if (relativeToSource.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || relativeToSource.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relative = Path.GetRelativePath(solutionRoot, file).Replace('\\', '/');
            int allowed = Allowlist.TryGetValue(relative, out BulkWriteAllowance? allowance)
                ? allowance.MaxCalls
                : 0;
            List<string> calls = Matches(file, BulkWrite);
            if (calls.Count > allowed)
            {
                offenders.Add($"{relative}: {calls.Count} call(s) (allowed {allowed})");
                offenders.AddRange(calls.Select(call => "  " + call));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "EF bulk writes bypass soft delete and audit. Convert them to tracked changes or "
                + "allowlist them with a D-HP decision:" + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void InfrastructureHasNoUnapprovedRawSqlCalls()
    {
        string solutionRoot = FindSolutionRoot();
        string sourceRoot = Path.Combine(solutionRoot, "src", "Pencil2.Infrastructure");
        var offenders = new List<string>();

        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relativeToSource = Path.GetRelativePath(sourceRoot, file);
            if (relativeToSource.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || relativeToSource.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string relative = Path.GetRelativePath(solutionRoot, file).Replace('\\', '/');
            int allowed = RawSqlAllowlist.TryGetValue(relative, out BulkWriteAllowance? allowance)
                ? allowance.MaxCalls
                : 0;
            List<string> calls = Matches(file, RawSql);
            if (calls.Count > allowed)
            {
                offenders.Add($"{relative}: {calls.Count} call(s) (allowed {allowed})");
                offenders.AddRange(calls.Select(call => "  " + call));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Raw SQL bypasses the audit interceptor on tables mapped to IAudited entities. Convert them "
                + "to tracked changes or allowlist them with a D-RF decision:" + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryAllowlistEntryNamesADecisionAndAnExistingFile()
    {
        string solutionRoot = FindSolutionRoot();
        Assert.All(Allowlist, entry => AssertAllowlisted(solutionRoot, entry));
        Assert.All(RawSqlAllowlist, entry => AssertAllowlisted(solutionRoot, entry));
    }

    [Fact]
    public void EveryRawSqlAllowlistEntryNamesADrfDecision()
    {
        Assert.All(RawSqlAllowlist, entry =>
            Assert.True(
                entry.Value.Decision.StartsWith("D-RF", StringComparison.Ordinal),
                $"{entry.Key} must name a D-RF decision."));
    }

    private static void AssertAllowlisted(string solutionRoot, KeyValuePair<string, BulkWriteAllowance> entry)
    {
        Assert.True(
            entry.Value.Decision.StartsWith("D-HP", StringComparison.Ordinal)
                || entry.Value.Decision.StartsWith("D-RF", StringComparison.Ordinal),
            $"{entry.Key} must name a D-HP or D-RF decision.");
        Assert.True(
            File.Exists(Path.Combine(solutionRoot, entry.Key.Replace('/', Path.DirectorySeparatorChar))),
            $"{entry.Key} does not exist.");
    }

    [Theory]
    [InlineData("db.Rows.ExecuteDeleteAsync(ct);", true)]
    [InlineData("db.Rows.ExecuteUpdateAsync(row => row.SetProperty(x => x.Value, 1));", true)]
    [InlineData("db.Rows.Remove(row);", false)]
    [InlineData("// db.Rows.ExecuteDeleteAsync(ct);", false)]
    public void BulkWriteMatcherSeesOnlyCode(string line, bool expected) =>
        Assert.Equal(expected, IsBulkWrite(line));

    [Theory]
    [InlineData("db.Database.ExecuteSqlRawAsync(\"UPDATE students SET level = {0}\", [x], ct);", true)]
    [InlineData("db.Database.ExecuteSqlInterpolatedAsync($\"UPDATE students SET level = {x}\", ct);", true)]
    [InlineData("db.Database.ExecuteSql(\"UPDATE students SET level = 'x'\");", true)]
    [InlineData("db.Students.Remove(row);", false)]
    [InlineData("// db.Database.ExecuteSqlRawAsync(\"UPDATE students SET level = 'x'\");", false)]
    public void RawSqlMatcherSeesOnlyCode(string line, bool expected) =>
        Assert.Equal(expected, !IsComment(line) && RawSql.IsMatch(line));

    private static List<string> Matches(string file, Regex pattern)
    {
        var calls = new List<string>();
        string[] lines = File.ReadAllLines(file);
        for (int index = 0; index < lines.Length; index++)
        {
            if (!IsComment(lines[index]) && pattern.IsMatch(lines[index]))
            {
                calls.Add($"{index + 1}: {lines[index].Trim()}");
            }
        }

        return calls;
    }

    private static bool IsBulkWrite(string line) =>
        !IsComment(line) && BulkWrite.IsMatch(line);

    private static bool IsComment(string line)
    {
        string trimmed = line.TrimStart();
        return trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith('*')
            || trimmed.StartsWith("/*", StringComparison.Ordinal);
    }

    private static string FindSolutionRoot([CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(callerFile)!);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "Pencil2.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find Pencil2.sln above {callerFile}.");
    }

    private sealed record BulkWriteAllowance(int MaxCalls, string Decision);
}
