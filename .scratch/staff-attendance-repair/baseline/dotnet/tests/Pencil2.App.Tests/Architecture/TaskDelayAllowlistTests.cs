// Task 22 / P2.5: real-time sleeps make the suite flaky under load. A
// Task.Delay whose delay is a literal is always a smell: deterministic tests
// advance a FakeTimeProvider, await an exposed completion task, or wait on a
// bounded WaitAsync. Each allowance carries the reason it cannot.
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Pencil2.App.Tests.Architecture;

public sealed class TaskDelayAllowlistTests
{
    /// <summary>
    /// Relative to the solution directory (`dotnet/`). Each entry permits a
    /// literal-argument Task.Delay in that test file and states why.
    /// </summary>
    private static readonly Dictionary<string, string> Allowlist = new(StringComparer.OrdinalIgnoreCase)
    {
    };

    private static readonly Regex LiteralDelay = new(
        @"Task\.Delay\s*\(\s*(?:\d|TimeSpan\.From)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void TestProjectsSleepOnlyThroughAllowlistedLiteralDelays()
    {
        string solutionRoot = FindSolutionRoot();
        string testsRoot = Path.Combine(solutionRoot, "tests");
        var offenders = new List<string>();

        foreach (string project in Directory.EnumerateDirectories(testsRoot))
        {
            foreach (string file in Directory.EnumerateFiles(project, "*.cs", SearchOption.AllDirectories))
            {
                string relativeToProject = Path.GetRelativePath(project, file);
                if (relativeToProject.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || relativeToProject.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string relative = Path.GetRelativePath(solutionRoot, file).Replace('\\', '/');
                if (Allowlist.ContainsKey(relative))
                {
                    continue;
                }

                List<string> calls = LiteralDelayCalls(file);
                if (calls.Count > 0)
                {
                    offenders.Add($"{relative}: {calls.Count} call(s)");
                    offenders.AddRange(calls.Select(call => "  " + call));
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Tests must not sleep on a literal Task.Delay; advance a FakeTimeProvider, "
                + "await an exposed completion task, or use a bounded WaitAsync. "
                + "Allowlist the file with a reason if it is truly unavoidable:"
                + Environment.NewLine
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
    [InlineData("await Task.Delay(50);", true)]
    [InlineData("await Task.Delay(TimeSpan.FromMilliseconds(100));", true)]
    [InlineData("await Task.Delay(_delay, ct);", false)]
    [InlineData("await Task.Delay(PollInterval);", false)]
    [InlineData("// await Task.Delay(50);", false)]
    [InlineData("[InlineData(\"await Task.Delay(50);\", true)]", false)]
    public void MatcherSeesOnlyLiteralDelays(string line, bool expected) =>
        Assert.Equal(expected, IsLiteralDelay(line));

    private static List<string> LiteralDelayCalls(string file)
    {
        var calls = new List<string>();
        string[] lines = File.ReadAllLines(file);
        for (int index = 0; index < lines.Length; index++)
        {
            if (IsLiteralDelay(lines[index]))
            {
                calls.Add($"{index + 1}: {lines[index].Trim()}");
            }
        }

        return calls;
    }

    private static bool IsLiteralDelay(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith("//", StringComparison.Ordinal)
            || trimmed.StartsWith('*')
            || trimmed.StartsWith("/*", StringComparison.Ordinal)
            || trimmed.StartsWith('['))
        {
            return false;
        }

        return LiteralDelay.IsMatch(line);
    }

    private static string FindSolutionRoot([CallerFilePath] string? source = null)
    {
        DirectoryInfo? dir = new(Path.GetDirectoryName(source ?? ".") ?? ".");
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Pencil2.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Pencil2.sln not found above the test project.");
    }
}
