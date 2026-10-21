// Task 14 guard: MVVM plumbing is centralized. New source must use the toolkit,
// must not introduce async void/fire-and-forget, and every temporary allowance
// names the D-HP decision that will remove it.

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Pencil2.App.Tests.Architecture;

public sealed class MvvmArchitectureTests
{
    private static readonly Regex CommandImplementation = new(
        @"\b(?:class|record|struct)\s+(\w+)[^:\r\n{]*:\s*[^\r\n{]*\bICommand\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AsyncVoidMethod = new(
        @"\basync\s+void\s+(\w+)\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FireAndForgetCall = new(
        @"\b_ =\s*[A-Za-z0-9_\.]*Async\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Hand-written ICommand types. Empty since Task 17 removed the last kits.</summary>
    private static readonly Dictionary<string, Allowance> CommandAllowlist = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>`async void` sites that are not WPF event handlers yet.</summary>
    private static readonly Dictionary<string, Allowance> AsyncVoidAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.App/App.xaml.cs::OnStartup"] =
            new(1, "D-HP11: WPF startup override; the body catches and reports failures."),
    };

    /// <summary>Event handlers that are allowed to stay `async void` at the end of the pass.</summary>
    private static readonly HashSet<string> WpfEventHandlers = new(StringComparer.OrdinalIgnoreCase)
    {
        "src/Pencil2.App/Startup/LoginWindow.xaml.cs::Login_Click",
        "src/Pencil2.App/Students/Views/StudentCardDialog.xaml.cs::OnDataContextChanged",
        "src/Pencil2.App/Shell/ShellWindow.xaml.cs::OnClosing",
    };

    /// <summary>Unobserved fire-and-forget calls. Empty since Task 17 converted ImportCenter.</summary>
    private static readonly Dictionary<string, Allowance> FireAndForgetAllowlist = new(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void NoCommandImplementationOutsideTheToolkit()
    {
        List<string> offenders = Scan("command type", CommandImplementation, CommandAllowlist, match => match.Groups[1].Value);
        Assert.True(offenders.Count == 0, Describe("ICommand implementations", offenders));
    }

    [Fact]
    public void NoAsyncVoidOutsideTheEventHandlerAllowlist()
    {
        Dictionary<string, Allowance> allowlist = new(AsyncVoidAllowlist, StringComparer.OrdinalIgnoreCase);
        foreach (string handler in WpfEventHandlers)
        {
            allowlist[handler] = new(1, "WPF event handler (allowed permanently).");
        }

        List<string> offenders = Scan(
            "async void",
            AsyncVoidMethod,
            allowlist,
            match => match.Groups[1].Value,
            keySuffixSeparator: "::");
        Assert.True(offenders.Count == 0, Describe("async void methods", offenders));
    }

    [Fact]
    public void NoUnobservedFireAndForgetAsyncCalls()
    {
        List<string> offenders = Scan(
            "fire-and-forget",
            FireAndForgetCall,
            FireAndForgetAllowlist,
            _ => string.Empty);
        Assert.True(offenders.Count == 0, Describe("fire-and-forget calls", offenders));
    }

    [Fact]
    public void EveryAllowanceNamesADecisionAndStillMatchesTheSource()
    {
        AssertDecisions(CommandAllowlist);
        AssertDecisions(AsyncVoidAllowlist);
        AssertDecisions(FireAndForgetAllowlist);
        Assert.All(WpfEventHandlers, handler =>
            Assert.Contains(handler, ScanKeys(AsyncVoidMethod, match => match.Groups[1].Value, "::").Keys,
                StringComparer.OrdinalIgnoreCase));
    }

    private static List<string> Scan(
        string label,
        Regex pattern,
        IReadOnlyDictionary<string, Allowance> allowlist,
        Func<Match, string> keyPart,
        string keySuffixSeparator = "")
    {
        Dictionary<string, int> actual = ScanKeys(pattern, keyPart, keySuffixSeparator);
        var offenders = new List<string>();

        foreach ((string key, int count) in actual.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!allowlist.TryGetValue(key, out Allowance? allowance))
            {
                offenders.Add($"{key}: {count} unapproved {label}(s)");
            }
            else if (count != allowance.Count)
            {
                offenders.Add($"{key}: {count} {label}(s), allowlist expects {allowance.Count}");
            }
        }

        foreach ((string key, Allowance allowance) in allowlist.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (!actual.TryGetValue(key, out int count) || count == 0)
            {
                offenders.Add($"{key}: stale allowlist entry (no {label} remains)");
            }
        }

        return offenders;
    }

    private static Dictionary<string, int> ScanKeys(
        Regex pattern, Func<Match, string> keyPart, string keySuffixSeparator)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (SourceFile file in SourceFiles())
        {
            foreach (Match match in pattern.Matches(file.Text).Cast<Match>())
            {
                string key = file.RelativePath
                    + (keySuffixSeparator.Length == 0 ? string.Empty : keySuffixSeparator + keyPart(match));
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        return counts;
    }

    private static void AssertDecisions(IReadOnlyDictionary<string, Allowance> allowlist) =>
        Assert.All(allowlist, entry =>
            Assert.StartsWith("D-HP", entry.Value.Decision, StringComparison.Ordinal));

    private static string Describe(string label, List<string> offenders) =>
        $"Unapproved {label}. Convert them to the toolkit/guarded commands or add a D-HP allowance:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders);

    private static IEnumerable<SourceFile> SourceFiles()
    {
        string solutionRoot = FindSolutionRoot();
        string sourceRoot = Path.Combine(solutionRoot, "src", "Pencil2.App");
        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relativeToSource = Path.GetRelativePath(sourceRoot, file);
            if (relativeToSource.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || relativeToSource.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            string text = string.Join(
                "\n",
                lines.Where(line =>
                {
                    string trimmed = line.TrimStart();
                    return !trimmed.StartsWith("//", StringComparison.Ordinal)
                        && !trimmed.StartsWith('*')
                        && !trimmed.StartsWith("/*", StringComparison.Ordinal);
                }));
            yield return new SourceFile(
                Path.GetRelativePath(solutionRoot, file).Replace('\\', '/'), text);
        }
    }

    private static string FindSolutionRoot([CallerFilePath] string callerFile = "")
    {
        DirectoryInfo? directory = new(Path.GetDirectoryName(callerFile)!);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pencil2.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException($"Could not find Pencil2.sln above {callerFile}.");
    }

    private sealed record SourceFile(string RelativePath, string Text);

    private sealed record Allowance(int Count, string Decision);
}
