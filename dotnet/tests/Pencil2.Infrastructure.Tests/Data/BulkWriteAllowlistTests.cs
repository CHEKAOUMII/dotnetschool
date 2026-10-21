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

    private static readonly Regex BulkWrite = new(
        @"\.\s*Execute(?:Delete|Update)(?:Async)?\s*(?:<[^>]+>)?\s*\(",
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
            List<string> calls = BulkWriteCalls(file);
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
    public void EveryAllowlistEntryNamesADecisionAndAnExistingFile()
    {
        string solutionRoot = FindSolutionRoot();
        Assert.All(Allowlist, entry =>
        {
            Assert.True(
                entry.Value.Decision.StartsWith("D-HP", StringComparison.Ordinal),
                $"{entry.Key} must name a D-HP decision.");
            Assert.True(
                File.Exists(Path.Combine(solutionRoot, entry.Key.Replace('/', Path.DirectorySeparatorChar))),
                $"{entry.Key} does not exist.");
        });
    }

    [Theory]
    [InlineData("db.Rows.ExecuteDeleteAsync(ct);", true)]
    [InlineData("db.Rows.ExecuteUpdateAsync(row => row.SetProperty(x => x.Value, 1));", true)]
    [InlineData("db.Rows.Remove(row);", false)]
    [InlineData("// db.Rows.ExecuteDeleteAsync(ct);", false)]
    public void BulkWriteMatcherSeesOnlyCode(string line, bool expected) =>
        Assert.Equal(expected, IsBulkWrite(line));

    private static List<string> BulkWriteCalls(string file)
    {
        var calls = new List<string>();
        string[] lines = File.ReadAllLines(file);
        for (int index = 0; index < lines.Length; index++)
        {
            if (IsBulkWrite(lines[index]))
            {
                calls.Add($"{index + 1}: {lines[index].Trim()}");
            }
        }

        return calls;
    }

    private static bool IsBulkWrite(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith('*')
            || trimmed.StartsWith("/*", StringComparison.Ordinal))
        {
            return false;
        }

        return BulkWrite.IsMatch(line);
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
