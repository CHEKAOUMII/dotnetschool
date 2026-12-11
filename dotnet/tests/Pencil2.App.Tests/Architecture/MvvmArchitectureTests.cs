// Task 14 guard: MVVM plumbing is centralized. New source must use the toolkit,
// must not introduce async void/fire-and-forget, and every temporary allowance
// names the D-HP decision that will remove it.

using System.Text.RegularExpressions;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Architecture;

public sealed class MvvmArchitectureTests
{
    private static readonly Regex CommandImplementation = new(
        @"\b(?:class|record|struct)\s+(\w+)[^:\r\n{]*:\s*[^\r\n{]*\bICommand\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RelayCommandAttribute = new(
        @"\[\s*(?:CommunityToolkit\.Mvvm\.Input\.)?RelayCommand(?:Attribute)?(?:\s*\(|\s*\]|\s*,)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex AsyncVoidMethod = new(
        @"\basync\s+void\s+(\w+)\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FireAndForgetCall = new(
        @"\b_ =\s*[A-Za-z0-9_\.]*Async\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DirectToolkitCommandConstruction = new(
        @"\bnew\s+(?:[\w.]+\.)?(?:Async)?RelayCommand\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RawExceptionMessageAccess = new(
        @"\b(?:ex|exception)\.Message\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BclUnauthorizedAccessException = new(
        @"\bnew\s+UnauthorizedAccessException\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RawExceptionMessageInUserFacingRecord = new(
        @"(?:new\s+(?!(?:[\w.]+\.)?RulePackageDiagnostic\b)[A-Za-z0-9_.]*(?:Failure|Result|Diagnostic)\b|\b[A-Za-z0-9_]*(?:Failure|Result|Diagnostic)\.[A-Za-z0-9_]+\s*\(|\bDetails\s*[:=])[^;]*?\b(?:ex|exception|error|err|failure)\.(?:InnerException\?\.)?Message\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex DirectClockAccess = new(
        @"\bDateTime\.(?:Now|UtcNow)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DirectDiagnosticsAccess = new(
        @"\b(?:System\.Diagnostics\.)?Trace\.[A-Za-z0-9_]+\b|\bDebug\.Write(?:Line)?\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, Allowance> DirectClockAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.App/ImportCenter/ImportCenterViewModel.cs"] =
            new(1, "D-HP14: ImportCenter default export CSV file name; separated from clock pass."),
        ["src/Pencil2.App/Diagnostics/PerformanceDiagnostics.cs"] =
            new(1, "D-HP11: process uptime compares the system clock with the OS process start time."),
    };

    private static readonly Dictionary<string, Allowance> DirectDiagnosticsAllowlist =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Hand-written ICommand types. Empty since Task 17 removed the last kits.</summary>
    private static readonly Dictionary<string, Allowance> CommandAllowlist = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Source-generated [RelayCommand] attributes. Empty: use PageViewModel guarded commands (D-EH6).</summary>
    private static readonly Dictionary<string, Allowance> RelayCommandAttributeAllowlist =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Direct CommunityToolkit RelayCommand instantiations.</summary>
    private static readonly Dictionary<string, Allowance> DirectCommandAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.App/Common/Mvvm/PageViewModel.cs"] =
            new(4, "D-EH6: PageViewModel is the single guarded command factory."),
        ["src/Pencil2.App/Grades/GradeSheetOverviewViewModel.cs"] =
            new(3, "D-EH6: the read-only grade sheet retains three disabled compatibility commands."),
    };

    /// <summary>Legacy exception message access sites pending localized error mapping.</summary>
    private static readonly Dictionary<string, Allowance> RawExceptionMessageAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.App/Grades/GradeSheetOverviewViewModel.cs"] =
            new(6, "D-EH7: the server grade-sheet flow still maps authentication and API failures to inline status."),
    };

    /// <summary>Raw exception text flowing into a user-facing failure/result/diagnostic record. Empty by design (D-RF11).</summary>
    private static readonly Dictionary<string, Allowance> RawUserFacingRecordMessageAllowlist =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>BCL UnauthorizedAccessException constructions. Empty: use AuthorizationException (D-RF21).</summary>
    private static readonly Dictionary<string, Allowance> BclUnauthorizedAccessExceptionAllowlist =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] UiAndApplicationProjects =
        ["Pencil2.App", "Pencil2.Application", "Pencil2.Infrastructure"];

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
        "src/Pencil2.App/Startup/LoginWindow.xaml.cs::ChangePassword_Click",
        "src/Pencil2.App/Students/Views/StudentCardDialog.xaml.cs::OnDataContextChanged",
        "src/Pencil2.App/StudentProfile/Views/StudentProfileIssuanceHistoryDialog.xaml.cs::OnDataContextChanged",
        "src/Pencil2.App/Shell/ShellWindow.xaml.cs::OnClosing",
        "src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs::Save_Click",
        "src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs::Retry_Click",
        "src/Pencil2.App/StudentProfile/Prototype/SharedStudentWindow.xaml.cs::LoadRecord",
        "src/Pencil2.App/StudentProfile/Prototype/SharedStudentWindow.xaml.cs::SaveRecord",
    };

    /// <summary>Background loads whose implementations handle cancellation and report failures.</summary>
    private static readonly Dictionary<string, Allowance> FireAndForgetAllowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Pencil2.App/StageRules/StageRulesViewModel.Loading.cs"] =
            new(1, "D-HP11: synchronous section selection starts a tracked load with per-section error state."),
        ["src/Pencil2.App/Students/StudentsListViewModel.cs"] =
            new(1, "D-HP11: age-risk annotations load after the roster and report errors for the current generation."),
    };

    [Fact]
    public void NoCommandImplementationOutsideTheToolkit()
    {
        List<string> offenders = Scan("command type", CommandImplementation, CommandAllowlist, match => match.Groups[1].Value);
        Assert.True(offenders.Count == 0, Describe("ICommand implementations", offenders));
    }

    [Fact]
    public void NoSourceGeneratedRelayCommandAttributes()
    {
        List<string> offenders = Scan(
            "[RelayCommand] attribute",
            RelayCommandAttribute,
            RelayCommandAttributeAllowlist,
            _ => string.Empty);
        Assert.True(offenders.Count == 0, Describe("[RelayCommand] attributes", offenders));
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
    public void NoDirectToolkitCommandConstruction()
    {
        List<string> offenders = Scan(
            "direct command construction",
            DirectToolkitCommandConstruction,
            DirectCommandAllowlist,
            _ => string.Empty);
        Assert.True(offenders.Count == 0, Describe("direct command constructions", offenders));
    }

    [Fact]
    public void NoBclUnauthorizedAccessExceptions()
    {
        List<string> offenders = Scan(
            "BCL UnauthorizedAccessException",
            BclUnauthorizedAccessException,
            BclUnauthorizedAccessExceptionAllowlist,
            _ => string.Empty,
            projects: UiAndApplicationProjects);
        Assert.True(offenders.Count == 0, Describe("BCL UnauthorizedAccessException constructions", offenders));
    }

    [Fact]
    public void NoRawExceptionMessagesInTheUi()
    {
        List<string> offenders = Scan(
            "raw exception message access",
            RawExceptionMessageAccess,
            RawExceptionMessageAllowlist,
            _ => string.Empty);
        Assert.True(offenders.Count == 0, Describe("raw exception message accesses", offenders));
    }

    [Fact]
    public void NoDirectClockAccessInApp()
    {
        List<string> offenders = Scan(
            "direct clock access",
            DirectClockAccess,
            DirectClockAllowlist,
            _ => string.Empty,
            projects: ["Pencil2.App"]);
        Assert.True(offenders.Count == 0, Describe("direct clock accesses (use TimeProvider)", offenders));
    }

    [Fact]
    public void NoDirectDiagnosticsInSource()
    {
        List<string> offenders = Scan(
            "direct diagnostics access",
            DirectDiagnosticsAccess,
            DirectDiagnosticsAllowlist,
            _ => string.Empty,
            projects: ["Pencil2.App", "Pencil2.Application", "Pencil2.Domain", "Pencil2.Infrastructure"]);
        Assert.True(offenders.Count == 0, Describe("Trace/Debug diagnostics accesses (use Serilog/callbacks)", offenders));
    }

    [Fact]
    public void NoRawExceptionMessagesInUserFacingRecords()
    {
        List<string> offenders = Scan(
            "raw exception message in user-facing record",
            RawExceptionMessageInUserFacingRecord,
            RawUserFacingRecordMessageAllowlist,
            _ => string.Empty,
            projects: UiAndApplicationProjects);
        Assert.True(offenders.Count == 0, Describe("raw exception messages in user-facing records", offenders));
    }

    [Fact]
    public void RawMessageScanFlagsAnInjectedViolation()
    {
        var sample = new SourceFile(
            "src/Pencil2.Application/ImportCenter/Sample.cs",
            "return new ImportFailure(\"X\", ImportSaveState.NoneSaved, name, details, ex.Message);");

        List<string> offenders = Scan(
            "raw exception message in user-facing record",
            RawExceptionMessageInUserFacingRecord,
            RawUserFacingRecordMessageAllowlist,
            _ => string.Empty,
            files: [sample]);

        Assert.Single(offenders);
    }

    [Fact]
    public void RawMessageScanFlagsStaticFactoryViolation()
    {
        var sample = new SourceFile(
            "src/Pencil2.Application/Timetable/Sample.cs",
            "return TimetableSaveResult.AuditFailed(ex.InnerException?.Message ?? ex.Message);");

        List<string> offenders = Scan(
            "raw exception message in user-facing record",
            RawExceptionMessageInUserFacingRecord,
            RawUserFacingRecordMessageAllowlist,
            _ => string.Empty,
            files: [sample]);

        Assert.Single(offenders);
    }

    [Fact]
    public void EveryAllowanceNamesADecisionAndStillMatchesTheSource()
    {
        AssertDecisions(CommandAllowlist);
        AssertDecisions(RelayCommandAttributeAllowlist);
        AssertDecisions(AsyncVoidAllowlist);
        AssertDecisions(FireAndForgetAllowlist);
        AssertDecisions(DirectCommandAllowlist);
        AssertDecisions(RawExceptionMessageAllowlist);
        AssertDecisions(RawUserFacingRecordMessageAllowlist);
        AssertDecisions(BclUnauthorizedAccessExceptionAllowlist);
        AssertDecisions(DirectClockAllowlist);
        AssertDecisions(DirectDiagnosticsAllowlist);
        Assert.All(WpfEventHandlers, handler =>
            Assert.Contains(handler, ScanKeys(AsyncVoidMethod, match => match.Groups[1].Value, "::").Keys,
                StringComparer.OrdinalIgnoreCase));
    }

    private static List<string> Scan(
        string label,
        Regex pattern,
        IReadOnlyDictionary<string, Allowance> allowlist,
        Func<Match, string> keyPart,
        string keySuffixSeparator = "",
        IEnumerable<SourceFile>? files = null,
        string[]? projects = null)
    {
        Dictionary<string, int> actual = ScanKeys(
            files ?? SourceFiles(projects ?? []), pattern, keyPart, keySuffixSeparator);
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
        Regex pattern, Func<Match, string> keyPart, string keySuffixSeparator) =>
        ScanKeys(SourceFiles(), pattern, keyPart, keySuffixSeparator);

    private static Dictionary<string, int> ScanKeys(
        IEnumerable<SourceFile> files,
        Regex pattern,
        Func<Match, string> keyPart,
        string keySuffixSeparator)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (SourceFile file in files)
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
            Assert.True(
                entry.Value.Decision.StartsWith("D-HP", StringComparison.Ordinal)
                || entry.Value.Decision.StartsWith("D-EH", StringComparison.Ordinal),
                $"Decision '{entry.Value.Decision}' must start with D-HP or D-EH."));

    private static string Describe(string label, List<string> offenders) =>
        $"Unapproved {label}. Convert them to the toolkit/guarded commands or add a D-HP allowance:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders);

    private static IEnumerable<SourceFile> SourceFiles(params string[] projects)
    {
        string solutionRoot = SolutionPaths.Root;
        string[] selectedProjects = projects.Length == 0 ? ["Pencil2.App"] : projects;
        foreach (string project in selectedProjects)
        {
            string sourceRoot = Path.Combine(solutionRoot, "src", project);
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
    }

    private sealed record SourceFile(string RelativePath, string Text);

    private sealed record Allowance(int Count, string Decision);
}
