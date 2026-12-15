using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Architecture;

/// <summary>
/// Ground Rule 9 & Task 7: Application and Infrastructure code must not write to
/// System.Diagnostics.Trace or Debug.Write. Services inject callbacks wired to Serilog.
/// </summary>
public sealed class LoggingArchitectureTests
{
    private static readonly Regex BannedLogging = new(
        @"\b(?:System\.Diagnostics\.)?(?:Trace\.(?:TraceError|TraceWarning|TraceInformation|Write|WriteLine)|Debug\.(?:Write|WriteLine))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public void NoDirectDiagnosticsTraceOrDebugWriteInSourceTree()
    {
        string solutionRoot = SolutionPaths.Root;
        string srcRoot = Path.Combine(solutionRoot, "src");
        List<string> offenders = [];

        foreach (string file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(solutionRoot, file).Replace('\\', '/');
            if (relative.Contains("/bin/") || relative.Contains("/obj/"))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal)
                    || trimmed.StartsWith('*')
                    || trimmed.StartsWith("/*", StringComparison.Ordinal))
                {
                    continue;
                }

                if (BannedLogging.IsMatch(line))
                {
                    offenders.Add($"{relative}:{i + 1}: {line.Trim()}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "Direct System.Diagnostics.Trace or Debug.Write calls found in src/. "
            + "Use optional callback delegates wired to Serilog instead (Ground Rule 9, D-SF4):"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));
    }
}
