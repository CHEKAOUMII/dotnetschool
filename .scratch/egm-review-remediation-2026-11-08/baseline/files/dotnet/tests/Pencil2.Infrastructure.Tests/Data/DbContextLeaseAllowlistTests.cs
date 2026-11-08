// Task 1: inside a unit every repository/store must lease the ambient context.
// A new CreateDbContext(Async) call is only allowed where the file owns the
// context on purpose, and every allowance carries a reason.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class DbContextLeaseAllowlistTests
{
    /// <summary>
    /// Relative to the solution directory (`dotnet/`). Each entry permits context
    /// creation in that file and states why it cannot lease.
    /// </summary>
    private static readonly Dictionary<string, string> Allowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.Infrastructure/Data/AmbientDbScope.cs"] =
            "The scope owns standalone contexts; callers lease through it.",
        ["src/Pencil2.Infrastructure/Importer/SqliteImportTarget.cs"] =
            "The Electron importer target owns its context and transaction by design.",
        ["src/Pencil2.Infrastructure/Migrations/Pencil2DesignTimeDbContextFactory.cs"] =
            "Design-time factory used by EF tooling outside the app's scope.",
        ["src/Pencil2.Infrastructure/Repositories/JsonStaffTimetableReader.cs"] =
            "The interim timetable_data reader loads one read-only JSON copy outside a unit (staff pages 4-6); it never writes.",
        ["src/Pencil2.Infrastructure/Data/StageRules/EfRulePackageService.cs"] =
            "Package preview/publish/export/list own standalone contexts: preview and list/export are read-only outside a unit, and publish wraps its writes in RuleRevisionPublisher.InTransactionAsync on just that context.",
    };

    private static readonly Regex ContextCreation = new(
        @"\.\s*CreateDbContext(?:Async)?\s*(?:<[^>]+>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void InfrastructureCreatesContextsOnlyThroughAllowlistedFiles()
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
            if (Allowlist.ContainsKey(relative))
            {
                continue;
            }

            List<string> calls = ContextCreationCalls(file);
            if (calls.Count > 0)
            {
                offenders.Add($"{relative}: {calls.Count} call(s)");
                offenders.AddRange(calls.Select(call => "  " + call));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Infrastructure must lease contexts through AmbientDbScope inside a unit. "
                + "Convert these calls or allowlist the file with a reason:" + Environment.NewLine
                + string.Join(Environment.NewLine, offenders));
    }

    [Fact]
    public void EveryAllowlistEntryHasAReasonAndAnExistingFile()
    {
        string solutionRoot = FindSolutionRoot();
        Assert.All(Allowlist, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"{entry.Key} must state a reason.");
            Assert.True(
                File.Exists(Path.Combine(solutionRoot, entry.Key.Replace('/', Path.DirectorySeparatorChar))),
                $"{entry.Key} does not exist.");
        });
    }

    [Theory]
    [InlineData("await _factory.CreateDbContextAsync(ct);", true)]
    [InlineData("using var db = factory.CreateDbContext();", true)]
    [InlineData("// await _factory.CreateDbContextAsync(ct);", false)]
    [InlineData("public Pencil2DbContext CreateDbContext() => new();", false)]
    public void MatcherSeesOnlyContextCreationCalls(string line, bool expected) =>
        Assert.Equal(expected, IsContextCreation(line));

    private static List<string> ContextCreationCalls(string file)
    {
        var calls = new List<string>();
        string[] lines = File.ReadAllLines(file);
        for (int index = 0; index < lines.Length; index++)
        {
            if (IsContextCreation(lines[index]))
            {
                calls.Add($"{index + 1}: {lines[index].Trim()}");
            }
        }

        return calls;
    }

    private static bool IsContextCreation(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith('*')
            || trimmed.StartsWith("/*", StringComparison.Ordinal))
        {
            return false;
        }

        return ContextCreation.IsMatch(line);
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
}
